using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SSeuropa.Infrastructure.Background;

namespace SSeuropa.Tests.Api;

/// <summary>
/// Notifications end to end: saved per student, delivered live over SignalR only to their recipient,
/// private to their owner, counted and paged correctly, sent once per event, and limited to the
/// students a teacher is allowed to reach.
/// </summary>
public class NotificationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public NotificationTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Database:Provider", "InMemory");
            b.UseSetting("Notifications:DeadlineRemindersEnabled", "false"); // tests run the scan themselves
        });
        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task CourseAnnouncement_ReachesOnlyThatCoursesStudents_AndReadsAreCounted()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var (cap1, cap2) = await TwoCoursesAsync(admin);
        var b1 = await NewBatchAsync(admin, "N-A", null, cap1);
        var b2 = await NewBatchAsync(admin, "N-B", null, cap2);
        var (_, inCourse) = await CreateStudentAsync(admin, b1.Id);
        var (_, other) = await CreateStudentAsync(admin, b2.Id);

        var title = $"Course news {Guid.NewGuid():N}"[..24];
        var sent = await SendAsync<SendResult>(HttpMethod.Post, "/api/notifications/announcements", admin,
            new { title, message = "Bring your book.", audience = "Course", courseId = cap1 });
        sent.SentCount.Should().BeGreaterThanOrEqualTo(1);

        var mine = (await LatestAsync(inCourse)).Single(n => n.Title == title);
        mine.IsRead.Should().BeFalse();
        mine.CourseId.Should().Be(cap1);
        mine.SenderName.Should().NotBeNullOrWhiteSpace();
        (await LatestAsync(other)).Should().NotContain(n => n.Title == title);

        var before = (await GetAsync<UnreadCountRow>("/api/notifications/unread-count", inCourse)).UnreadCount;
        var afterRead = await SendAsync<BulkResult>(HttpMethod.Post, $"/api/notifications/{mine.Id}/read", inCourse);
        afterRead.UnreadCount.Should().Be(before - 1);
        (await GetAsync<NotificationRow>($"/api/notifications/{mine.Id}", inCourse)).ReadAtUtc.Should().NotBeNull();

        var history = await GetAsync<Paged<BroadcastRow>>("/api/notifications/announcements?page=1&pageSize=50", admin);
        var row = history.Items.Single(b => b.Id == sent.BroadcastId);
        row.ReadCount.Should().Be(1);
        row.DeliveredCount.Should().Be(sent.SentCount);
        row.AudienceDescription.Should().StartWith("Students of");
    }

    [Fact]
    public async Task Students_CannotSeeReadOrDeleteSomeoneElsesNotification()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var batch = await NewBatchAsync(admin, "N-Priv", null);
        var (aliceId, alice) = await CreateStudentAsync(admin, batch.Id);
        var (_, bob) = await CreateStudentAsync(admin, batch.Id);

        var title = $"Only Alice {Guid.NewGuid():N}"[..22];
        await SendAsync<SendResult>(HttpMethod.Post, "/api/notifications/announcements", admin,
            new { title, message = "Private.", audience = "Students", studentIds = new[] { aliceId } });
        var hers = (await LatestAsync(alice)).Single(n => n.Title == title);

        (await LatestAsync(bob)).Should().NotContain(n => n.Id == hers.Id);
        (await RawAsync(HttpMethod.Get, $"/api/notifications/{hers.Id}", bob)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await RawAsync(HttpMethod.Post, $"/api/notifications/{hers.Id}/read", bob)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await RawAsync(HttpMethod.Delete, $"/api/notifications/{hers.Id}", bob)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await RawAsync(HttpMethod.Post, $"/api/v1/students/me/notifications/{hers.Id}/read", bob)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Still unread for Alice; Bob's "read all" doesn't touch it.
        await SendAsync<BulkResult>(HttpMethod.Post, "/api/notifications/read-all", bob);
        (await LatestAsync(alice)).Single(n => n.Id == hers.Id).IsRead.Should().BeFalse();

        // Students can't send announcements or see the audience list.
        (await RawAsync(HttpMethod.Post, "/api/notifications/announcements", bob, new { title = "x", message = "y", audience = "AllStudents" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RawAsync(HttpMethod.Get, "/api/notifications/audience", bob)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.GetAsync("/api/notifications")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task History_Pages_MarkAll_Delete_AndDeleteRead()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var batch = await NewBatchAsync(admin, "N-Page", null);
        var (id, student) = await CreateStudentAsync(admin, batch.Id);
        for (var i = 1; i <= 5; i++)
            await SendAsync<SendResult>(HttpMethod.Post, "/api/notifications/announcements", admin,
                new { title = $"Page test {i}", message = "m", audience = "Students", studentIds = new[] { id } });

        var page1 = await GetAsync<Paged<NotificationRow>>("/api/notifications/history?page=1&pageSize=2", student);
        var page3 = await GetAsync<Paged<NotificationRow>>("/api/notifications/history?page=3&pageSize=2", student);
        page1.TotalCount.Should().Be(5);
        page1.TotalPages.Should().Be(3);
        page1.Items.Select(n => n.Title).Should().Equal("Page test 5", "Page test 4");
        page3.Items.Should().ContainSingle().Which.Title.Should().Be("Page test 1");

        var unreadOnly = await GetAsync<Paged<NotificationRow>>("/api/notifications/history?page=1&pageSize=50&unreadOnly=true", student);
        unreadOnly.TotalCount.Should().Be(5);

        (await SendAsync<BulkResult>(HttpMethod.Delete, $"/api/notifications/{page1.Items[0].Id}", student)).UnreadCount.Should().Be(4);
        (await SendAsync<BulkResult>(HttpMethod.Post, "/api/notifications/read-all", student)).Should().Be(new BulkResult(4, 0));
        (await SendAsync<BulkResult>(HttpMethod.Delete, "/api/notifications/read", student)).Affected.Should().Be(4);
        (await GetAsync<Paged<NotificationRow>>("/api/notifications/history", student)).TotalCount.Should().Be(0);

        // Mobile API: same data, old category values kept for installed app versions.
        await SendAsync<SendResult>(HttpMethod.Post, "/api/notifications/announcements", admin,
            new { title = "Mobile one", message = "m", audience = "Students", studentIds = new[] { id }, type = "Assignment" });
        var mobile = await RawJsonAsync("/api/v1/students/me/notifications", student);
        var item = mobile.EnumerateArray().Single();
        item.GetProperty("category").GetString().Should().Be("test");
        item.GetProperty("kind").GetString().Should().Be("assignment");
        (await RawJsonAsync("/api/v1/students/me/notifications/unread-count", student)).GetProperty("unreadCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Teacher_CanOnlyNotifyTheirOwnStudents()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var teacher = await DemoLoginAsync("mentor@sseuropa.demo");
        var teacherId = (await GetAsync<List<TeacherOption>>("/api/batches/teachers", admin)).First(t => t.Role == "Mentor").Id;
        var own = await NewBatchAsync(admin, "N-Own", teacherId);
        var notOwn = await NewBatchAsync(admin, "N-NotOwn", null);
        var (ownId, ownStudent) = await CreateStudentAsync(admin, own.Id);
        var (outsiderId, outsider) = await CreateStudentAsync(admin, notOwn.Id);

        var options = await GetAsync<AudienceOptions>("/api/notifications/audience", teacher);
        options.LimitedToOwnStudents.Should().BeTrue();
        options.Students.Select(s => s.Id).Should().Contain(ownId).And.NotContain(outsiderId);
        options.Batches.Select(b => b.Id).Should().Contain(own.Id).And.NotContain(notOwn.Id);
        options.Roles.Should().BeEmpty();

        var title = $"From teacher {Guid.NewGuid():N}"[..24];
        await SendAsync<SendResult>(HttpMethod.Post, "/api/notifications/announcements", teacher,
            new { title, message = "Homework", audience = "AllStudents" });
        (await LatestAsync(ownStudent)).Should().Contain(n => n.Title == title);
        (await LatestAsync(outsider)).Should().NotContain(n => n.Title == title);

        (await RawAsync(HttpMethod.Post, "/api/notifications/announcements", teacher,
            new { title = "x", message = "y", audience = "Students", studentIds = new[] { outsiderId } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RawAsync(HttpMethod.Post, "/api/notifications/announcements", teacher,
            new { title = "x", message = "y", audience = "Batch", batchId = notOwn.Id })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RawAsync(HttpMethod.Post, "/api/notifications/announcements", teacher,
            new { title = "x", message = "y", audience = "Role", targetRole = "Admin" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task SameClientRequestId_SendsOnlyOnce()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var batch = await NewBatchAsync(admin, "N-Once", null);
        var (id, student) = await CreateStudentAsync(admin, batch.Id);
        var body = new { title = "Double click", message = "m", audience = "Students", studentIds = new[] { id }, clientRequestId = Guid.NewGuid().ToString() };

        var first = await SendAsync<SendResult>(HttpMethod.Post, "/api/notifications/announcements", admin, body);
        var second = await SendAsync<SendResult>(HttpMethod.Post, "/api/notifications/announcements", admin, body);
        second.AlreadySent.Should().BeTrue();
        second.BroadcastId.Should().Be(first.BroadcastId);
        (await LatestAsync(student)).Count(n => n.Title == "Double click").Should().Be(1);
    }

    [Fact]
    public async Task PublishingALesson_NotifiesTheCoursesStudentsOnce()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var course = await SendAsync<IdRow>(HttpMethod.Post, "/api/courses", admin, new
        {
            title = $"Notif course {Guid.NewGuid():N}"[..24], description = "d", level = "Beginner", status = "Published",
        });
        var batch = await NewBatchAsync(admin, "N-Lesson", null, course.Id);
        var (_, student) = await CreateStudentAsync(admin, batch.Id);
        var (_, outsider) = await CreateStudentAsync(admin, (await NewBatchAsync(admin, "N-Out", null)).Id);

        // Joining the batch opened the course: "Course available".
        (await LatestAsync(student)).Should().Contain(n => n.Type == "Course" && n.CourseId == course.Id);

        var unit = await SendAsync<IdRow>(HttpMethod.Post, $"/api/curriculum/courses/{course.Id}/units", admin, new { title = "Unit 1", status = "Published" });
        var draft = new
        {
            title = "Ciao ciao", kind = "Vocabulary", status = "Draft",
            blocks = new[] { new { type = "Vocabulary", items = new[] { new { italian = "ciao", english = "hi" } } } },
            exercises = new[] { new { type = "PickTranslation", prompt = "?", italian = "ciao", options = new[] { new { text = "hi" }, new { text = "bye" } }, correctIndex = 0 } },
        };
        var lesson = await SendAsync<IdRow>(HttpMethod.Post, $"/api/curriculum/units/{unit.Id}/lessons", admin, draft);
        (await LatestAsync(student)).Should().NotContain(n => n.RelatedEntityId == lesson.Id);

        await SendAsync<IdRow>(HttpMethod.Put, $"/api/curriculum/lessons/{lesson.Id}", admin, draft with { status = "Published" });
        await SendAsync<IdRow>(HttpMethod.Put, $"/api/curriculum/lessons/{lesson.Id}", admin, draft);
        await SendAsync<IdRow>(HttpMethod.Put, $"/api/curriculum/lessons/{lesson.Id}", admin, draft with { status = "Published" });

        var notes = (await LatestAsync(student)).Where(n => n.RelatedEntityId == lesson.Id).ToList();
        notes.Should().ContainSingle();
        notes[0].Type.Should().Be("Lesson");
        notes[0].RelatedEntityType.Should().Be("Lesson");
        notes[0].Title.Should().Contain("Ciao ciao");
        (await LatestAsync(outsider)).Should().NotContain(n => n.RelatedEntityId == lesson.Id);
    }

    [Fact]
    public async Task NewAssignment_AndDeadlineReminder_ReachStudentsWhoHaventSubmitted_Once()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var course = await SendAsync<IdRow>(HttpMethod.Post, "/api/courses", admin, new
        {
            title = $"Assign course {Guid.NewGuid():N}"[..24], description = "d", level = "Beginner", status = "Published",
        });
        var batch = await NewBatchAsync(admin, "N-Due", null, course.Id);
        var (_, done) = await CreateStudentAsync(admin, batch.Id);
        var (_, late) = await CreateStudentAsync(admin, batch.Id);

        var assignment = await SendAsync<IdRow>(HttpMethod.Post, "/api/assignments", admin, new
        {
            courseId = course.Id, chapterTitle = "Chapter 1", title = "Write 5 sentences", description = "About your family", dueDateUtc = DateTime.UtcNow.AddHours(6), totalMarks = 10,
        });
        (await LatestAsync(late)).Should().Contain(n => n.RelatedEntityId == assignment.Id && n.Title.StartsWith("New assignment"));

        await SendAsync<JsonElement>(HttpMethod.Post, $"/api/assignments/{assignment.Id}/submit", done, new { submissionText = "Mia madre..." });

        var job = _factory.Services.GetRequiredService<AssignmentDeadlineReminderService>();
        await job.ScanOnceAsync(DateTime.UtcNow);
        await job.ScanOnceAsync(DateTime.UtcNow); // runs again: no second reminder

        (await LatestAsync(late)).Count(n => n.Title.StartsWith("Deadline soon") && n.RelatedEntityId == assignment.Id).Should().Be(1);
        (await LatestAsync(done)).Should().NotContain(n => n.Title.StartsWith("Deadline soon"));
    }

    // ── SignalR ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task OnlineStudent_GetsNotificationLive_OtherStudentGetsNothing()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var batch = await NewBatchAsync(admin, "N-Live", null);
        var (aliceId, alice) = await CreateStudentAsync(admin, batch.Id);
        var (_, bob) = await CreateStudentAsync(admin, batch.Id);

        var aliceGot = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var aliceCount = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bobGot = 0;
        await using var aliceHub = await ConnectAsync(alice);
        aliceHub.On<JsonElement>("NotificationReceived", n => aliceGot.TrySetResult(n));
        aliceHub.On<JsonElement>("UnreadCountChanged", c => aliceCount.TrySetResult(c.GetProperty("unreadCount").GetInt32()));
        await using var bobHub = await ConnectAsync(bob);
        bobHub.On<JsonElement>("NotificationReceived", _ => Interlocked.Increment(ref bobGot));

        (await aliceHub.InvokeAsync<JsonElement>("GetUnreadCount")).GetProperty("unreadCount").GetInt32().Should().Be(0);

        await SendAsync<SendResult>(HttpMethod.Post, "/api/notifications/announcements", admin,
            new { title = "Live!", message = "Class moved to 18:00", audience = "Students", studentIds = new[] { aliceId } });

        var live = await aliceGot.Task.WaitAsync(TimeSpan.FromSeconds(10));
        live.GetProperty("title").GetString().Should().Be("Live!");
        live.GetProperty("type").GetString().Should().Be("Announcement");
        live.GetProperty("isRead").GetBoolean().Should().BeFalse();

        // The live copy is the saved one: same id over REST.
        var id = live.GetProperty("id").GetGuid();
        (await LatestAsync(alice)).Should().Contain(n => n.Id == id);

        // Reading it on another device updates this connection's badge.
        await SendAsync<BulkResult>(HttpMethod.Post, $"/api/notifications/{id}/read", alice);
        (await aliceCount.Task.WaitAsync(TimeSpan.FromSeconds(10))).Should().Be(0);

        await Task.Delay(500);
        bobGot.Should().Be(0);
    }

    [Fact]
    public async Task OfflineStudent_FindsTheNotificationAfterReconnecting()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var batch = await NewBatchAsync(admin, "N-Off", null);
        var (id, student) = await CreateStudentAsync(admin, batch.Id);

        await SendAsync<SendResult>(HttpMethod.Post, "/api/notifications/announcements", admin,
            new { title = "While you were away", message = "m", audience = "Batch", batchId = batch.Id });

        await using var hub = await ConnectAsync(student);
        (await hub.InvokeAsync<JsonElement>("GetUnreadCount")).GetProperty("unreadCount").GetInt32().Should().Be(1);
        (await LatestAsync(student)).Should().Contain(n => n.Title == "While you were away");
    }

    [Fact]
    public async Task Hub_RefusesConnectionsWithoutAValidToken_AndAcceptsTheQueryToken()
    {
        var server = _factory.Server;
        var anonymous = await _client.PostAsync("/hubs/notifications/negotiate?negotiateVersion=1", null);
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var bad = await _client.PostAsync("/hubs/notifications/negotiate?negotiateVersion=1&access_token=not-a-token", null);
        bad.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var student = await DemoLoginAsync("student@sseuropa.demo");
        var ok = await _client.PostAsync($"/hubs/notifications/negotiate?negotiateVersion=1&access_token={student}", null);
        ok.StatusCode.Should().Be(HttpStatusCode.OK);

        // The query token is only read on the hub path, not by the rest of the API.
        (await _client.GetAsync($"/api/notifications?access_token={student}")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var connect = () => new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "/hubs/notifications"), o =>
            {
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
            })
            .Build()
            .StartAsync();
        await connect.Should().ThrowAsync<HttpRequestException>();
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private async Task<HubConnection> ConnectAsync(string token)
    {
        var server = _factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "/hubs/notifications"), o =>
            {
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                o.AccessTokenProvider = () => Task.FromResult<string?>(token);
                o.Transports = HttpTransportType.LongPolling;
            })
            .WithAutomaticReconnect()
            .Build();
        await connection.StartAsync();
        return connection;
    }

    private async Task<(Guid Cap1, Guid Cap2)> TwoCoursesAsync(string admin)
    {
        var courses = await GetAsync<List<CourseCard>>("/api/learn/courses", admin);
        return (courses.Single(c => c.Course.Slug == "corso-italiano-capitolo-1").Course.Id,
                courses.Single(c => c.Course.Slug == "corso-italiano-capitolo-2").Course.Id);
    }

    private Task<BatchRow> NewBatchAsync(string admin, string label, Guid? mentorId, params Guid[] courseIds) =>
        SendAsync<BatchRow>(HttpMethod.Post, "/api/batches", admin,
            new { name = $"{label} {Guid.NewGuid():N}"[..20], level = "A1", courseIds, mentorId });

    private Task<List<NotificationRow>> LatestAsync(string token) => GetAsync<List<NotificationRow>>("/api/notifications", token);

    private async Task<(Guid Id, string Token)> CreateStudentAsync(string adminToken, params Guid[] batchIds)
    {
        var email = $"n-{Guid.NewGuid():N}@example.com";
        var created = await SendAsync<JsonElement>(HttpMethod.Post, "/api/students", adminToken, new { firstName = "Note", lastName = "Student", email, batchIds });
        var id = created.GetProperty("student").GetProperty("id").GetGuid();
        var res = await _client.PostAsJsonAsync("/api/auth/login", new { email, password = created.GetProperty("temporaryPassword").GetString(), deviceId = $"t-{email}", deviceName = "Test" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (id, (await res.Content.ReadFromJsonAsync<Envelope<AuthData>>(JsonOptions))!.Data!.AccessToken);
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

    private async Task<JsonElement> RawJsonAsync(string path, string token)
    {
        var res = await RawAsync(HttpMethod.Get, path, token);
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, string token, object? body = null)
    {
        var res = await RawAsync(method, path, token, body);
        var text = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue($"{method} {path} returned {(int)res.StatusCode}: {text}");
        return JsonSerializer.Deserialize<Envelope<T>>(text, JsonOptions)!.Data!;
    }

    private Task<T> GetAsync<T>(string path, string token) => SendAsync<T>(HttpMethod.Get, path, token);

    private sealed record Envelope<T>(bool Success, string? Message, T? Data);
    private sealed record AuthData(string AccessToken);
    private sealed record IdRow(Guid Id);
    private sealed record CourseInfo(Guid Id, string Title, string? Slug);
    private sealed record CourseCard(CourseInfo Course);
    private sealed record BatchRow(Guid Id, string Name);
    private sealed record TeacherOption(Guid Id, string FullName, string Role);
    private sealed record SendResult(Guid BroadcastId, int SentCount, string TargetDescription, bool AlreadySent);
    private sealed record UnreadCountRow(int UnreadCount);
    private sealed record BulkResult(int Affected, int UnreadCount);
    private sealed record Paged<T>(List<T> Items, int Page, int PageSize, int TotalCount, int TotalPages);
    private sealed record NotificationRow(
        Guid Id, string Title, string Message, string Type, bool IsRead, DateTime CreatedAtUtc, DateTime? ReadAtUtc,
        string? RelatedEntityType, Guid? RelatedEntityId, Guid? CourseId, string? SenderName);
    private sealed record BroadcastRow(Guid Id, string Title, string AudienceDescription, int RecipientCount, int DeliveredCount, int ReadCount);
    private sealed record AudienceStudent(Guid Id, string FullName);
    private sealed record AudienceBatch(Guid Id, string Name);
    private sealed record AudienceOptions(List<AudienceStudent> Students, List<AudienceBatch> Batches, List<string> Roles, bool LimitedToOwnStudents);
}
