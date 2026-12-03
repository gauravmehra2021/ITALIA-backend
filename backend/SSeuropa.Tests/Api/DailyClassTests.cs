using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using SSeuropa.Application.Services;
using SSeuropa.Domain.Entities;
using SSeuropa.Infrastructure.Background;

namespace SSeuropa.Tests.Api;

/// <summary>
/// Daily live class: set once per batch (week days + time in Italy time + the batch's link, no dates).
/// The Join link opens 5 minutes before the start until the end, only for that batch's students,
/// and only they get the reminder 5 minutes before.
/// </summary>
public class DailyClassTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public DailyClassTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(b => b.UseSetting("Database:Provider", "InMemory"));
        _client = _factory.CreateClient();
    }

    [Fact]
    public void Clock_UsesItalyTime_SkipsDaysOff_AndOpensFiveMinutesBefore()
    {
        // Every day except Sunday, 11:00–12:00 Italy time.
        var batch = new DailyClass
        {
            StartTime = "11:00", EndTime = "12:00",
            Days = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday]
        };

        // Wed 3 Dec 2026 (winter, Italy = UTC+1): 11:00 Italy = 10:00 UTC.
        var wed = new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);
        var next = DailyClassClock.CurrentOrNext(batch, wed)!.Value;
        next.StartUtc.Should().Be(new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc));
        next.EndUtc.Should().Be(new DateTime(2026, 12, 3, 11, 0, 0, DateTimeKind.Utc));

        DailyClassClock.IsOpen(next, next.StartUtc.AddMinutes(-6)).Should().BeFalse();
        DailyClassClock.IsOpen(next, next.StartUtc.AddMinutes(-5)).Should().BeTrue();
        DailyClassClock.IsOpen(next, next.EndUtc.AddMinutes(-1)).Should().BeTrue();
        DailyClassClock.IsOpen(next, next.EndUtc).Should().BeFalse();

        // After Saturday's class the next one is Monday (Sunday is off).
        var satAfter = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        DailyClassClock.CurrentOrNext(batch, satAfter)!.Value.StartUtc.Should().Be(new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc));

        // Summer (Italy = UTC+2): 11:00 Italy = 09:00 UTC.
        DailyClassClock.CurrentOrNext(batch, new DateTime(2027, 7, 1, 5, 0, 0, DateTimeKind.Utc))!.Value.StartUtc
            .Should().Be(new DateTime(2027, 7, 1, 9, 0, 0, DateTimeKind.Utc));

        // No days = no daily class.
        DailyClassClock.CurrentOrNext(new DailyClass { StartTime = "11:00", EndTime = "12:00" }, wed).Should().BeNull();
    }

    [Fact]
    public async Task OnlyTheBatchSeesTheLink_AndGetsTheReminder()
    {
        var admin = await LoginAsync("admin@sseuropa.demo");
        var priya = await LoginAsync("priya@sseuropa.demo");
        var aarav = await LoginAsync("student@sseuropa.demo");

        var morning = await CreateBatchAsync(admin, "Morning");
        var evening = await CreateBatchAsync(admin, "Evening");
        await PlaceAsync(admin, priya, morning);
        await PlaceAsync(admin, aarav, evening);

        var link = "https://meet.google.com/aaa";
        // Bad input is refused.
        (await RawAsync(HttpMethod.Post, "/api/daily-classes", admin, new { batchId = morning, days = Array.Empty<string>(), startTime = "11:00", endTime = "12:00", meetingUrl = link }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await RawAsync(HttpMethod.Post, "/api/daily-classes", admin, new { batchId = morning, days = new[] { "Monday" }, startTime = "12:00", endTime = "11:00", meetingUrl = link }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await RawAsync(HttpMethod.Post, "/api/daily-classes", admin, new { batchId = morning, days = new[] { "Monday" }, startTime = "11:00", endTime = "12:00", meetingUrl = "javascript:alert(1)" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await RawAsync(HttpMethod.Post, "/api/daily-classes", admin, new { days = new[] { "Monday" }, startTime = "11:00", endTime = "12:00", meetingUrl = link }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        // Students can't add classes.
        (await RawAsync(HttpMethod.Post, "/api/daily-classes", priya, new { batchId = morning, days = new[] { "Monday" }, startTime = "11:00", endTime = "12:00", meetingUrl = link }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Morning batch: two separate classes, each with its own link. Evening: its own class.
        var allButSunday = new[] { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };
        var speaking = await SendAsync(HttpMethod.Post, "/api/daily-classes", admin,
            new { title = "Speaking", batchId = morning, days = allButSunday, startTime = "11:00", endTime = "12:00", meetingUrl = "https://meet.google.com/morning-link" });
        var speakingId = speaking.GetProperty("id").GetString()!;
        speaking.GetProperty("days").GetArrayLength().Should().Be(6);
        speaking.GetProperty("title").GetString().Should().Be("Speaking");
        await SendAsync(HttpMethod.Post, "/api/daily-classes", admin,
            new { title = "Grammar", batchId = morning, days = new[] { "Saturday" }, startTime = "15:00", endTime = "16:00", meetingUrl = "https://meet.google.com/grammar-link" });
        await SendAsync(HttpMethod.Post, "/api/daily-classes", admin,
            new { batchId = evening, days = allButSunday, startTime = "18:00", endTime = "19:00", meetingUrl = "https://meet.google.com/evening-link" });

        // Same batch, overlapping time on a shared day: refused (also when editing). Another time, or another batch at the same time: fine.
        (await RawAsync(HttpMethod.Post, "/api/daily-classes", admin, new { title = "Copy", batchId = morning, days = new[] { "Monday" }, startTime = "11:30", endTime = "12:30", meetingUrl = link }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await RawAsync(HttpMethod.Post, "/api/daily-classes", admin, new { title = "Back to back", batchId = morning, days = new[] { "Monday" }, startTime = "12:00", endTime = "13:00", meetingUrl = link }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await RawAsync(HttpMethod.Post, "/api/daily-classes", admin, new { title = "Same time, other batch", batchId = evening, days = new[] { "Monday" }, startTime = "11:00", endTime = "12:00", meetingUrl = link }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await RawAsync(HttpMethod.Put, $"/api/daily-classes/{speakingId}", admin, new { title = "Speaking", batchId = morning, days = allButSunday, startTime = "11:00", endTime = "12:00", meetingUrl = "https://meet.google.com/morning-link" }))
            .StatusCode.Should().Be(HttpStatusCode.OK); // saving a class doesn't clash with itself
        foreach (var extra in (await SendAsync(HttpMethod.Get, "/api/daily-classes", admin)).EnumerateArray()
                     .Where(d => d.GetProperty("title").GetString() is "Back to back" or "Same time, other batch"))
            await SendAsync(HttpMethod.Delete, $"/api/daily-classes/{extra.GetProperty("id").GetString()}", admin);

        // Each student sees only their own batch's classes; never another batch's link.
        (await SendAsync(HttpMethod.Get, "/api/daily-classes/mine", priya)).EnumerateArray()
            .Select(d => d.GetProperty("batchId").GetString()).Should().AllBe(morning).And.HaveCount(2);
        var aaravText = (await SendAsync(HttpMethod.Get, "/api/daily-classes/mine", aarav)).GetRawText();
        aaravText.Should().NotContain("morning-link").And.NotContain("grammar-link");

        // Link only while open: open it now (start a minute ago) when the clock allows it.
        var italyNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, DailyClassClock.Italy);
        if (italyNow.TimeOfDay > TimeSpan.FromMinutes(5) && italyNow.TimeOfDay < TimeSpan.FromHours(22.5))
        {
            var start = italyNow.AddMinutes(-1);
            await SendAsync(HttpMethod.Put, $"/api/daily-classes/{speakingId}", admin,
                new { title = "Speaking", batchId = morning, days = new[] { italyNow.DayOfWeek.ToString() }, startTime = start.ToString("HH:mm"), endTime = start.AddHours(1).ToString("HH:mm"), meetingUrl = "https://meet.google.com/morning-link" });
            var open = (await SendAsync(HttpMethod.Get, "/api/daily-classes/mine", priya)).EnumerateArray().Single(d => d.GetProperty("id").GetString() == speakingId);
            open.GetProperty("isOpen").GetBoolean().Should().BeTrue();
            open.GetProperty("meetingUrl").GetString().Should().Be("https://meet.google.com/morning-link");
        }

        // Closed (tomorrow only): no link for the student, the team still sees it.
        var tomorrow = italyNow.AddDays(1).DayOfWeek.ToString();
        await SendAsync(HttpMethod.Put, $"/api/daily-classes/{speakingId}", admin,
            new { title = "Speaking", batchId = morning, days = new[] { tomorrow }, startTime = "11:00", endTime = "12:00", meetingUrl = "https://meet.google.com/morning-link" });
        var closed = (await SendAsync(HttpMethod.Get, "/api/daily-classes/mine", priya)).EnumerateArray().Single(d => d.GetProperty("id").GetString() == speakingId);
        closed.GetProperty("isOpen").GetBoolean().Should().BeFalse();
        closed.GetProperty("meetingUrl").ValueKind.Should().Be(JsonValueKind.Null);
        (await SendAsync(HttpMethod.Get, "/api/daily-classes", admin)).GetRawText().Should().Contain("morning-link");

        // Reminder 5 minutes before: only the morning batch's students, once.
        var startUtc = closed.GetProperty("nextStartUtc").GetDateTime().ToUniversalTime();
        var reminder = _factory.Services.GetRequiredService<DailyClassReminderService>();
        await reminder.ScanOnceAsync(startUtc.AddMinutes(-6));
        CountReminders(await SendAsync(HttpMethod.Get, "/api/notifications", priya)).Should().Be(0);
        await reminder.ScanOnceAsync(startUtc.AddMinutes(-4));
        await reminder.ScanOnceAsync(startUtc.AddMinutes(-3));
        CountReminders(await SendAsync(HttpMethod.Get, "/api/notifications", priya)).Should().Be(1);
        CountReminders(await SendAsync(HttpMethod.Get, "/api/notifications", aarav)).Should().Be(0);

        // Delete one class: the other class of the batch stays.
        await SendAsync(HttpMethod.Delete, $"/api/daily-classes/{speakingId}", admin);
        (await SendAsync(HttpMethod.Get, "/api/daily-classes/mine", priya)).EnumerateArray()
            .Select(d => d.GetProperty("title").GetString()).Should().Equal("Grammar");
    }

    private static int CountReminders(JsonElement notifications) => notifications.EnumerateArray()
        .Count(n => n.GetProperty("message").GetString()!.StartsWith("Speaking:") && n.GetProperty("title").GetString()!.StartsWith("Live class at"));

    private async Task<string> CreateBatchAsync(string admin, string label)
    {
        var b = await SendAsync(HttpMethod.Post, "/api/batches", admin, new { name = $"{label} {Guid.NewGuid():N}"[..20], level = "A1" });
        return b.GetProperty("id").GetString()!;
    }

    private async Task PlaceAsync(string admin, string studentToken, string batchId)
    {
        var id = (await SendAsync(HttpMethod.Get, "/api/auth/me", studentToken)).GetProperty("id").GetString();
        await SendAsync(HttpMethod.Post, $"/api/students/{id}/give-access", admin, new { batchIds = new[] { batchId } });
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
        var res = await _client.PostAsJsonAsync("/api/auth/demo-login", new { email, deviceId = $"dc-{email}", deviceName = "Test" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("accessToken").GetString()!;
    }
}
