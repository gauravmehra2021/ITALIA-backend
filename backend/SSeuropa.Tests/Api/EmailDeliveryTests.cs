using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace SSeuropa.Tests.Api;

/// <summary>
/// A slow or broken mail server must never break the team's work: "Add student" / "Reset password" answer at
/// once with the temporary password (the email is sent in the background), and the Super Admin can see why
/// email fails. A removed student who is added again signs in with the new temporary password.
/// </summary>
public class EmailDeliveryTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private HttpClient Client(string host, int port) => factory.WithWebHostBuilder(b =>
    {
        b.UseSetting("Database:Provider", "InMemory");
        b.UseSetting("Notifications:DeadlineRemindersEnabled", "false");
        // Added last, so it wins over Email__Enabled=false that the test run sets for every other test.
        b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Email:Enabled"] = "true",
            ["Email:SmtpHost"] = host,
            ["Email:SmtpPort"] = port.ToString(),
            ["Email:SmtpUser"] = "info@sseuropa.test",
            ["Email:SmtpPassword"] = "test-password",
            ["Email:FromAddress"] = "info@sseuropa.test",
        }));
    }).CreateClient();

    [Fact]
    public async Task AMailServerThatHangs_DoesNotSlowDownAddStudent_AndTheNewPasswordWorks()
    {
        // 10.255.255.1 never answers: connecting hangs (like a broken IPv6 route on the live server).
        var client = Client("10.255.255.1", 587);
        var admin = await DemoLoginAsync(client, "admin@sseuropa.demo");
        var email = $"hang_{Guid.NewGuid():N}@example.test";

        var watch = Stopwatch.StartNew();
        var created = await SendAsync(client, HttpMethod.Post, "/api/students", admin, new { firstName = "Gaurav", lastName = "Mehra", email });
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(4), "the email is queued, not sent inside the request");
        var id = created.GetProperty("student").GetProperty("id").GetString()!;
        var first = created.GetProperty("temporaryPassword").GetString()!;
        (await PasswordLoginAsync(client, email, first)).StatusCode.Should().Be(HttpStatusCode.OK);

        // Removed: the old password no longer gets in; reset is refused with a clear message.
        (await RawAsync(client, HttpMethod.Delete, $"/api/students/{id}", admin)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PasswordLoginAsync(client, email, first)).IsSuccessStatusCode.Should().BeFalse();
        var reset = await RawAsync(client, HttpMethod.Post, $"/api/students/{id}/reset-password", admin);
        reset.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await reset.Content.ReadAsStringAsync()).Should().Contain("removed");

        // Added again: same account, new temporary password that signs in at once; the old one doesn't.
        watch.Restart();
        var again = await SendAsync(client, HttpMethod.Post, "/api/students", admin, new { firstName = "Gaurav", lastName = "Mehra", email });
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(4));
        again.GetProperty("student").GetProperty("id").GetString().Should().Be(id);
        var second = again.GetProperty("temporaryPassword").GetString()!;
        second.Should().NotBe(first);
        (await PasswordLoginAsync(client, email, first)).IsSuccessStatusCode.Should().BeFalse();
        var login = await PasswordLoginAsync(client, email.ToUpperInvariant(), second);
        login.StatusCode.Should().Be(HttpStatusCode.OK, "the emailed / shown temporary password must work, whatever the email's case");
        (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("user").GetProperty("mustChangePassword").GetBoolean().Should().BeTrue();

        // The Super Admin sees the emails waiting for the mail server.
        var super = await DemoLoginAsync(client, "superadmin@sseuropa.demo");
        var checks = await SendAsync(client, HttpMethod.Get, "/api/system/checks", super);
        checks.GetProperty("email").GetProperty("on").GetBoolean().Should().BeTrue();
        checks.GetProperty("email").GetProperty("passwordSet").GetBoolean().Should().BeTrue();
        checks.GetRawText().Should().NotContain("test-password", "the password is never shown");
        checks.GetProperty("email").GetProperty("recent").EnumerateArray()
            .Select(e => e.GetProperty("to").GetString()).Should().Contain(email);
    }

    [Fact]
    public async Task ARemovedStudent_CanSignUpAgain_ButGetsNoCoursesUntilTheTeamGivesAccess()
    {
        var client = Client("127.0.0.1", 1);
        var admin = await DemoLoginAsync(client, "admin@sseuropa.demo");
        var email = $"again_{Guid.NewGuid():N}@example.test";
        var created = await SendAsync(client, HttpMethod.Post, "/api/students", admin, new { firstName = "Old", lastName = "One", email });
        var id = created.GetProperty("student").GetProperty("id").GetString()!;
        (await RawAsync(client, HttpMethod.Delete, $"/api/students/{id}", admin)).StatusCode.Should().Be(HttpStatusCode.OK);

        var reg = await client.PostAsJsonAsync("/api/auth/register", new { email, password = "Again12345", firstName = "New", lastName = "Me", phoneNumber = "+39 333 1234567" });
        reg.StatusCode.Should().Be(HttpStatusCode.OK, await reg.Content.ReadAsStringAsync());
        (await reg.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString().Should().Be(id, "the same account opens again");

        var row = (await SendAsync(client, HttpMethod.Get, "/api/students", admin)).EnumerateArray().First(s => s.GetProperty("id").GetString() == id);
        row.GetProperty("isDeleted").GetBoolean().Should().BeFalse();
        row.GetProperty("emailVerified").GetBoolean().Should().BeFalse("the email code must be confirmed again");
        row.GetProperty("addedByStaff").GetBoolean().Should().BeFalse();
        row.GetProperty("batchId").ValueKind.Should().Be(JsonValueKind.Null, "no batch: no courses until the team gives access");

        // An active account or a team member's email still can't be taken over by signing up.
        (await client.PostAsJsonAsync("/api/auth/register", new { email, password = "Other12345", firstName = "X", lastName = "Y", phoneNumber = "+39 333 1234568" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await client.PostAsJsonAsync("/api/auth/register", new { email = "mentor@sseuropa.demo", password = "Other12345", firstName = "X", lastName = "Y", phoneNumber = "+39 333 1234569" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task EmailTest_ShowsTheRealError_AndOnlyTheSuperAdminCanUseIt()
    {
        var client = Client("127.0.0.1", 1); // nothing listens: refused at once
        var super = await DemoLoginAsync(client, "superadmin@sseuropa.demo");
        var admin = await DemoLoginAsync(client, "admin@sseuropa.demo");

        (await RawAsync(client, HttpMethod.Post, "/api/system/email-test", admin, new { to = "x@example.test" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RawAsync(client, HttpMethod.Get, "/api/system/checks", admin)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var result = await SendAsync(client, HttpMethod.Post, "/api/system/email-test", super, new { to = "x@example.test" });
        result.GetProperty("sent").GetBoolean().Should().BeFalse();
        result.GetProperty("message").GetString().Should().Contain("Could not reach the mail server");

        var bad = await RawAsync(client, HttpMethod.Post, "/api/system/email-test", super, new { to = "not-an-email" });
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static async Task<HttpResponseMessage> PasswordLoginAsync(HttpClient client, string email, string password) =>
        await client.PostAsJsonAsync("/api/auth/login", new { email, password, deviceId = $"d-{Guid.NewGuid():N}", deviceName = "Test" });

    private static async Task<HttpResponseMessage> RawAsync(HttpClient client, HttpMethod method, string url, string token, object? body = null)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = JsonContent.Create(body);
        return await client.SendAsync(req);
    }

    private static async Task<JsonElement> SendAsync(HttpClient client, HttpMethod method, string url, string token, object? body = null)
    {
        var res = await RawAsync(client, method, url, token, body);
        var text = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue($"{method} {url} returned {(int)res.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("data").Clone();
    }

    private static async Task<string> DemoLoginAsync(HttpClient client, string email)
    {
        var res = await client.PostAsJsonAsync("/api/auth/demo-login", new { email, deviceId = $"ed-{email}", deviceName = "Test" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("accessToken").GetString()!;
    }
}
