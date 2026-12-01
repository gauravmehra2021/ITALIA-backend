using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace SSeuropa.Tests.Api;

/// <summary>
/// Teacher ill or a class moves: the team edits the class (time, substitute teacher, link) or cancels it, and the
/// batch's students are told. Past classes can be deleted by the team (for everyone) or removed by a student
/// from their own list only.
/// </summary>
public class LiveClassChangesTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.WithWebHostBuilder(b => b.UseSetting("Database:Provider", "InMemory")).CreateClient();

    [Fact]
    public async Task EditCancelDeleteAndHide_WorkAsAgreed()
    {
        var admin = await LoginAsync("admin@sseuropa.demo");
        var priya = await LoginAsync("priya@sseuropa.demo");
        var aarav = await LoginAsync("student@sseuropa.demo");

        // Both students in one batch.
        var batch = await SendAsync(HttpMethod.Post, "/api/batches", admin, new { name = $"Evening {Guid.NewGuid():N}", level = "A1" });
        var batchId = batch.GetProperty("id").GetString();
        foreach (var token in new[] { priya, aarav })
        {
            var id = (await SendAsync(HttpMethod.Get, "/api/auth/me", token)).GetProperty("id").GetString();
            await SendAsync(HttpMethod.Post, $"/api/students/{id}/give-access", admin, new { batchIds = new[] { batchId } });
        }

        // ── An upcoming class: change the time and give it a substitute teacher.
        var upcoming = await SendAsync(HttpMethod.Post, "/api/classes", admin, new { batchId, title = "Evening class", scheduledAtUtc = DateTime.UtcNow.AddDays(1), durationMinutes = 60 });
        var upcomingId = upcoming.GetProperty("id").GetString()!;
        var teachers = await SendAsync(HttpMethod.Get, "/api/batches/teachers", admin);
        var substitute = teachers.EnumerateArray().First(t => t.GetProperty("id").GetString() != upcoming.GetProperty("mentorId").GetString()).GetProperty("id").GetString();
        var newTime = DateTime.UtcNow.AddDays(2).Date.AddHours(18);

        var changed = await SendAsync(HttpMethod.Put, $"/api/classes/{upcomingId}", admin, new { scheduledAtUtc = newTime, mentorId = substitute });
        changed.GetProperty("scheduledAtUtc").GetDateTime().ToUniversalTime().Should().Be(newTime);
        changed.GetProperty("mentorId").GetString().Should().Be(substitute);

        var told = await SendAsync(HttpMethod.Get, "/api/notifications", priya);
        told.EnumerateArray().Should().Contain(n => n.GetProperty("title").GetString() == "Class changed: Evening class"
            && n.GetProperty("message").GetString()!.Contains("(Italy time)"));

        // A past time or a bad link is refused.
        (await RawAsync(HttpMethod.Put, $"/api/classes/{upcomingId}", admin, new { scheduledAtUtc = DateTime.UtcNow.AddDays(-1) })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await RawAsync(HttpMethod.Put, $"/api/classes/{upcomingId}", admin, new { meetingUrl = "javascript:alert(1)" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Upcoming classes can't be deleted (cancel them so students are told) or hidden by a student.
        (await RawAsync(HttpMethod.Delete, $"/api/classes/{upcomingId}", admin)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await RawAsync(HttpMethod.Post, $"/api/classes/{upcomingId}/hide", priya)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // ── Cancel: students are told and the class disappears for them.
        await SendAsync(HttpMethod.Post, $"/api/classes/{upcomingId}/cancel", admin);
        (await SendAsync(HttpMethod.Get, "/api/notifications", aarav)).EnumerateArray()
            .Should().Contain(n => n.GetProperty("title").GetString() == "Class cancelled: Evening class");
        (await SendAsync(HttpMethod.Get, "/api/classes", aarav)).EnumerateArray().Should().NotContain(c => c.GetProperty("id").GetString() == upcomingId);

        // ── A past class: a student removes it from their own list only.
        var past = await SendAsync(HttpMethod.Post, "/api/classes", admin, new { batchId, title = "Yesterday", scheduledAtUtc = DateTime.UtcNow.AddDays(-1), durationMinutes = 60 });
        var pastId = past.GetProperty("id").GetString()!;
        await SendAsync(HttpMethod.Post, $"/api/classes/{pastId}/hide", priya);
        (await SendAsync(HttpMethod.Get, "/api/classes", priya)).EnumerateArray().Should().NotContain(c => c.GetProperty("id").GetString() == pastId);
        (await SendAsync(HttpMethod.Get, "/api/classes", aarav)).EnumerateArray().Should().Contain(c => c.GetProperty("id").GetString() == pastId, "the other student still sees it");
        (await SendAsync(HttpMethod.Get, "/api/classes", admin)).EnumerateArray().Should().Contain(c => c.GetProperty("id").GetString() == pastId, "the team still sees it");
        (await RawAsync(HttpMethod.Delete, $"/api/classes/{pastId}", priya)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "students can't delete for everyone");

        // ── The team deletes the past class (and the cancelled one) for everyone.
        await SendAsync(HttpMethod.Delete, $"/api/classes/{pastId}", admin);
        await SendAsync(HttpMethod.Delete, $"/api/classes/{upcomingId}", admin);
        (await SendAsync(HttpMethod.Get, "/api/classes", admin)).EnumerateArray().Should().NotContain(c => c.GetProperty("id").GetString() == pastId || c.GetProperty("id").GetString() == upcomingId);
        (await SendAsync(HttpMethod.Get, "/api/classes", aarav)).EnumerateArray().Should().NotContain(c => c.GetProperty("id").GetString() == pastId);
        (await RawAsync(HttpMethod.Get, $"/api/classes/{pastId}/meeting", aarav)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<HttpResponseMessage> RawAsync(HttpMethod method, string url, string token, object? body = null)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = JsonContent.Create(body);
        return await _client.SendAsync(req);
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string url, string token, object? body = null)
    {
        var res = await RawAsync(method, url, token, body);
        var text = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue($"{method} {url} returned {(int)res.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("data").Clone();
    }

    private async Task<string> LoginAsync(string email)
    {
        var res = await _client.PostAsJsonAsync("/api/auth/demo-login", new { email, deviceId = $"lc-{email}", deviceName = "Test" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("accessToken").GetString()!;
    }
}
