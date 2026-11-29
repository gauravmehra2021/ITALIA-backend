using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace SSeuropa.Tests.Api;

/// <summary>
/// Deleting students, enquiries and sent announcements (team only, with the right access), and the
/// student changing their own password from the profile page.
/// </summary>
public class DeleteAndProfileTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };

    public DeleteAndProfileTests(WebApplicationFactory<Program> factory)
    {
        _client = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Database:Provider", "InMemory");
            b.UseSetting("Notifications:DeadlineRemindersEnabled", "false");
        }).CreateClient();
    }

    [Fact]
    public async Task DeletedStudent_IsSignedOutAtOnce_CantSignIn_AndLeavesTheBatch()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var batchId = await NewBatchAsync(admin);
        var (id, email, password, token) = await CreateStudentAsync(admin, batchId);
        (await RawAsync(HttpMethod.Get, "/api/learn/me", token)).StatusCode.Should().Be(HttpStatusCode.OK);

        // A teacher (Students: view only by default) can't delete.
        var teacher = await DemoLoginAsync("mentor@sseuropa.demo");
        (await RawAsync(HttpMethod.Delete, $"/api/students/{id}", teacher)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await SendAsync<JsonElement>(HttpMethod.Delete, $"/api/students/{id}", admin);

        (await RawAsync(HttpMethod.Get, "/api/learn/me", token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var login = await _client.PostAsJsonAsync("/api/auth/login", new { email, password, deviceId = "x", deviceName = "x" });
        login.IsSuccessStatusCode.Should().BeFalse();

        var row = (await SendAsync<List<JsonElement>>(HttpMethod.Get, "/api/students", admin)).Single(s => s.GetProperty("id").GetGuid() == id);
        row.GetProperty("isDeleted").GetBoolean().Should().BeTrue();
        var batch = (await SendAsync<List<JsonElement>>(HttpMethod.Get, "/api/batches", admin)).Single(b => b.GetProperty("id").GetGuid() == batchId);
        batch.GetProperty("studentCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task SuspendedStudent_IsAlsoSignedOutAtOnce()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var (id, _, _, token) = await CreateStudentAsync(admin, await NewBatchAsync(admin));
        await SendAsync<JsonElement>(HttpMethod.Put, $"/api/students/{id}/status", admin, new { isActive = false });
        // The account check caches accounts for a few seconds.
        await Task.Delay(TimeSpan.FromSeconds(21));
        (await RawAsync(HttpMethod.Get, "/api/learn/me", token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Enquiry_CanBeDeletedByTheAdmissionsTeam_NotByATeacher()
    {
        var res = await _client.PostAsJsonAsync("/api/enquiries", new
        {
            fullName = "Spam Test", email = $"spam-{Guid.NewGuid():N}@example.com", phone = "123", interestedCourse = "A1", message = "spam",
        });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var id = (await res.Content.ReadFromJsonAsync<Envelope<JsonElement>>(JsonOptions))!.Data.GetProperty("id").GetGuid();

        var teacher = await DemoLoginAsync("mentor@sseuropa.demo");
        (await RawAsync(HttpMethod.Delete, $"/api/enquiries/{id}", teacher)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        await SendAsync<JsonElement>(HttpMethod.Delete, $"/api/enquiries/{id}", admin);
        (await RawAsync(HttpMethod.Get, $"/api/enquiries/{id}", admin)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await RawAsync(HttpMethod.Delete, $"/api/enquiries/{id}", admin)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeletedAnnouncement_DisappearsForStudents_AndFromHistory()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var batchId = await NewBatchAsync(admin);
        var (_, _, _, student) = await CreateStudentAsync(admin, batchId);

        var sent = await SendAsync<JsonElement>(HttpMethod.Post, "/api/notifications/announcements", admin,
            new { title = "Oops wrong message", message = "ignore", audience = "Batch", batchId });
        var broadcastId = sent.GetProperty("broadcastId").GetGuid();
        var before = (await SendAsync<JsonElement>(HttpMethod.Get, "/api/notifications/unread-count", student)).GetProperty("unreadCount").GetInt32();
        (await TitlesAsync(student)).Should().Contain("Oops wrong message");

        // Another team member who didn't send it (Teacher) can't delete it.
        var teacher = await DemoLoginAsync("mentor@sseuropa.demo");
        (await RawAsync(HttpMethod.Delete, $"/api/notifications/announcements/{broadcastId}", teacher)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await SendAsync<JsonElement>(HttpMethod.Delete, $"/api/notifications/announcements/{broadcastId}", admin);
        (await TitlesAsync(student)).Should().NotContain("Oops wrong message");
        (await SendAsync<JsonElement>(HttpMethod.Get, "/api/notifications/unread-count", student)).GetProperty("unreadCount").GetInt32().Should().Be(before - 1);
        var history = await SendAsync<JsonElement>(HttpMethod.Get, "/api/notifications/announcements?page=1&pageSize=50", admin);
        history.GetProperty("items").EnumerateArray().Should().NotContain(b => b.GetProperty("id").GetGuid() == broadcastId);
    }

    [Fact]
    public async Task Student_ChangesOwnPassword_FromTheProfile()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var (_, email, password, token) = await CreateStudentAsync(admin, await NewBatchAsync(admin));

        (await RawAsync(HttpMethod.Post, "/api/auth/change-password", token, new { currentPassword = "wrong-one-1", newPassword = "NewPass123" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await RawAsync(HttpMethod.Post, "/api/auth/change-password", token, new { currentPassword = password, newPassword = "short" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await SendAsync<JsonElement>(HttpMethod.Post, "/api/auth/change-password", token, new { currentPassword = password, newPassword = "NewPass123" });

        (await _client.PostAsJsonAsync("/api/auth/login", new { email, password, deviceId = "x", deviceName = "x" })).IsSuccessStatusCode.Should().BeFalse();
        (await _client.PostAsJsonAsync("/api/auth/login", new { email, password = "NewPass123", deviceId = "x", deviceName = "x" })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private async Task<List<string>> TitlesAsync(string token) =>
        (await SendAsync<List<JsonElement>>(HttpMethod.Get, "/api/notifications", token)).Select(n => n.GetProperty("title").GetString() ?? "").ToList();

    private async Task<Guid> NewBatchAsync(string admin) =>
        (await SendAsync<JsonElement>(HttpMethod.Post, "/api/batches", admin, new { name = $"Del {Guid.NewGuid():N}"[..20], level = "A1", courseIds = Array.Empty<Guid>() }))
            .GetProperty("id").GetGuid();

    private async Task<(Guid Id, string Email, string Password, string Token)> CreateStudentAsync(string adminToken, Guid batchId)
    {
        var email = $"d-{Guid.NewGuid():N}@example.com";
        var created = await SendAsync<JsonElement>(HttpMethod.Post, "/api/students", adminToken, new { firstName = "Del", lastName = "Student", email, batchIds = new[] { batchId } });
        var password = created.GetProperty("temporaryPassword").GetString()!;
        var res = await _client.PostAsJsonAsync("/api/auth/login", new { email, password, deviceId = $"t-{email}", deviceName = "Test" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (created.GetProperty("student").GetProperty("id").GetGuid(), email, password,
            (await res.Content.ReadFromJsonAsync<Envelope<AuthData>>(JsonOptions))!.Data!.AccessToken);
    }

    private async Task<string> DemoLoginAsync(string email)
    {
        var res = await _client.PostAsJsonAsync("/api/auth/demo-login", new { email, deviceId = $"t-{email}", deviceName = "Test" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<Envelope<AuthData>>(JsonOptions))!.Data!.AccessToken;
    }

    private async Task<HttpResponseMessage> RawAsync(HttpMethod method, string path, string token, object? body = null)
    {
        using var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = JsonContent.Create(body);
        return await _client.SendAsync(req);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, string token, object? body = null)
    {
        var res = await RawAsync(method, path, token, body);
        var text = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue($"{method} {path} returned {(int)res.StatusCode}: {text}");
        return JsonSerializer.Deserialize<Envelope<T>>(text, JsonOptions)!.Data!;
    }

    private sealed record Envelope<T>(bool Success, string? Message, T Data);
    private sealed record AuthData(string AccessToken);
}
