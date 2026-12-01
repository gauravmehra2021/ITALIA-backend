using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace SSeuropa.Tests.Api;

/// <summary>
/// "My profile": a signed-in person changes their own password and login email.
/// Both need the current password; a new email needs the code sent to it; afterwards the account is signed out everywhere.
/// (These run in Development, where the demo code 123456 stands in for the emailed code.)
/// </summary>
public class AccountTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.WithWebHostBuilder(b => b.UseSetting("Database:Provider", "InMemory")).CreateClient();
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task ChangePassword_NeedsCurrentPassword_AndSignsOutEverywhere()
    {
        var (email, token) = await NewMemberAsync();

        var wrong = await SendAsync(HttpMethod.Post, "/api/account/password", token, new { currentPassword = "Nope@1234", newPassword = "Brand@New2026" });
        wrong.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var weak = await SendAsync(HttpMethod.Post, "/api/account/password", token, new { currentPassword = "Team@12345", newPassword = "short" });
        weak.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await Task.Delay(1100); // sign-in tokens are stamped in whole seconds
        var ok = await SendAsync(HttpMethod.Post, "/api/account/password", token, new { currentPassword = "Team@12345", newPassword = "Brand@New2026" });
        ok.StatusCode.Should().Be(HttpStatusCode.OK);

        (await SendAsync(HttpMethod.Get, "/api/auth/me", token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await LoginRawAsync(email, "Team@12345")).StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await LoginRawAsync(email, "Brand@New2026")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ChangeEmail_NeedsPassword_AndTheCodeFromTheNewAddress()
    {
        var (oldEmail, token) = await NewMemberAsync();
        var newEmail = $"renamed-{Guid.NewGuid():N}@example.com";

        (await SendAsync(HttpMethod.Post, "/api/account/email/request", token, new { newEmail, currentPassword = "Wrong@1234" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Post, "/api/account/email/request", token, new { newEmail = "admin@sseuropa.demo", currentPassword = "Team@12345" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        var challenge = await ReadAsync<Challenge>(await SendAsync(HttpMethod.Post, "/api/account/email/request", token, new { newEmail, currentPassword = "Team@12345" }));
        challenge.NewEmail.Should().Be(newEmail);

        // Asking again straight away is refused (no flooding someone's inbox).
        (await SendAsync(HttpMethod.Post, "/api/account/email/request", token, new { newEmail, currentPassword = "Team@12345" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var wrongCode = await SendAsync(HttpMethod.Post, "/api/account/email/confirm", token, new { challengeId = challenge.ChallengeId, code = "000000" });
        wrongCode.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await wrongCode.Content.ReadAsStringAsync()).Should().Contain("4 tries left");

        await Task.Delay(1100);
        var confirm = await SendAsync(HttpMethod.Post, "/api/account/email/confirm", token, new { challengeId = challenge.ChallengeId, code = "123456" });
        confirm.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadAsync<UserRecord>(confirm)).Email.Should().Be(newEmail);

        (await SendAsync(HttpMethod.Get, "/api/auth/me", token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await LoginRawAsync(oldEmail, "Team@12345")).StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await LoginRawAsync(newEmail, "Team@12345")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task EmailCode_StopsWorking_AfterFiveWrongTries()
    {
        var (_, token) = await NewMemberAsync();
        var challenge = await ReadAsync<Challenge>(await SendAsync(HttpMethod.Post, "/api/account/email/request", token,
            new { newEmail = $"x-{Guid.NewGuid():N}@example.com", currentPassword = "Team@12345" }));

        for (var i = 0; i < 5; i++)
            await SendAsync(HttpMethod.Post, "/api/account/email/confirm", token, new { challengeId = challenge.ChallengeId, code = "000000" });

        var late = await SendAsync(HttpMethod.Post, "/api/account/email/confirm", token, new { challengeId = challenge.ChallengeId, code = "123456" });
        late.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Profile_UpdatesNameAndPhone_ButNotSomeoneElse()
    {
        var (_, token) = await NewMemberAsync();
        var res = await SendAsync(HttpMethod.Put, "/api/account/profile", token, new { firstName = "Giulia", lastName = "Rossi", phoneNumber = "+39 333 111 2222" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var me = await ReadAsync<UserRecord>(res);
        me.FullName.Should().Be("Giulia Rossi");
        // Stored as "+code number" so a WhatsApp link opens the right chat.
        me.PhoneNumber.Should().Be("+39 3331112222");

        (await SendAsync(HttpMethod.Put, "/api/account/profile", token, new { firstName = "", lastName = "x", phoneNumber = (string?)null }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ── helpers ──

    private async Task<(string Email, string Token)> NewMemberAsync()
    {
        var super = await DemoLoginAsync("superadmin@sseuropa.demo");
        var email = $"me-{Guid.NewGuid():N}@example.com";
        var created = await SendAsync(HttpMethod.Post, "/api/users", super, new { email, password = "Team@12345", firstName = "Test", lastName = "Member", role = "Staff" });
        created.StatusCode.Should().Be(HttpStatusCode.OK);
        var login = await LoginRawAsync(email, "Team@12345");
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        return (email, (await login.Content.ReadFromJsonAsync<Envelope<AuthData>>(JsonOptions))!.Data!.AccessToken);
    }

    private Task<HttpResponseMessage> LoginRawAsync(string email, string password) =>
        _client.PostAsJsonAsync("/api/auth/login", new { email, password, deviceId = $"d-{Guid.NewGuid():N}", deviceName = "Test" });

    private async Task<string> DemoLoginAsync(string email)
    {
        var res = await _client.PostAsJsonAsync("/api/auth/demo-login", new { email, deviceId = $"t-{email}", deviceName = "Test" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<Envelope<AuthData>>(JsonOptions))!.Data!.AccessToken;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null)
    {
        using var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = JsonContent.Create(body);
        return await _client.SendAsync(req);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<Envelope<T>>(JsonOptions))!.Data!;

    private sealed record Envelope<T>(bool Success, string? Message, T? Data);
    private sealed record AuthData(string AccessToken);
    private sealed record Challenge(Guid ChallengeId, string NewEmail);
    private sealed record UserRecord(string Email, string FullName, string? PhoneNumber);
}

/// <summary>The Super Admin can change their own login email and stays the Super Admin (own database so other tests keep the demo email).</summary>
public class SuperAdminOwnEmailTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task SuperAdmin_ChangesOwnEmail_AndKeepsTheRole()
    {
        var client = factory.WithWebHostBuilder(b => b.UseSetting("Database:Provider", "InMemory")).CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/demo-login", new { email = "superadmin@sseuropa.demo", deviceId = "sa", deviceName = "Test" });
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("data").GetProperty("accessToken").GetString()!;
        var newEmail = $"owner-{Guid.NewGuid():N}@example.com";

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/account/email/request") { Content = JsonContent.Create(new { newEmail, currentPassword = "Demo@12345" }) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await client.SendAsync(req);
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var challengeId = (await res.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("data").GetProperty("challengeId").GetGuid();

        await Task.Delay(1100); // sign-in tokens are stamped in whole seconds
        var confirm = new HttpRequestMessage(HttpMethod.Post, "/api/account/email/confirm") { Content = JsonContent.Create(new { challengeId, code = "123456" }) };
        confirm.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var done = await client.SendAsync(confirm);
        done.StatusCode.Should().Be(HttpStatusCode.OK);
        var user = (await done.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("data");
        user.GetProperty("email").GetString().Should().Be(newEmail);
        user.GetProperty("role").GetString().Should().Be("SuperAdmin");

        var again = await client.PostAsJsonAsync("/api/auth/login", new { email = newEmail, password = "Demo@12345", deviceId = "sa2", deviceName = "Test" });
        again.StatusCode.Should().Be(HttpStatusCode.OK);

        // The old sign-in no longer works, even for the Super Admin.
        var old = new HttpRequestMessage(HttpMethod.Get, "/api/users/team");
        old.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await client.SendAsync(old)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
