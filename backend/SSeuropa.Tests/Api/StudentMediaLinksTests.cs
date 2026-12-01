using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace SSeuropa.Tests.Api;

/// <summary>
/// Files are private now (no public /uploads folder). Students must still open everything:
/// study-sheet PDFs through the protected viewer, and lesson files in the phone app through absolute links.
/// </summary>
public class StudentMediaLinksTests : IClassFixture<WebApplicationFactory<Program>>, IDisposable
{
    private readonly HttpClient _client;
    private readonly string _uploads = Path.Combine(Path.GetTempPath(), "sseuropa-student-media-" + Guid.NewGuid().ToString("N"));

    public StudentMediaLinksTests(WebApplicationFactory<Program> factory)
    {
        _client = factory.WithWebHostBuilder(b => b
            .UseSetting("Database:Provider", "InMemory")
            .UseSetting("Storage:UploadsPath", _uploads)
            .UseSetting("Storage:PublicBaseUrl", "https://api.example.test")
            .UseSetting("Aws:Enabled", "false")).CreateClient();
    }

    public void Dispose()
    {
        if (Directory.Exists(_uploads)) Directory.Delete(_uploads, recursive: true);
    }

    [Fact]
    public async Task UploadedStudySheet_OpensForAStudentOfTheCourse_ThroughTheProtectedViewer()
    {
        var admin = await LoginAsync("admin@sseuropa.demo");
        var student = await LoginAsync("priya@sseuropa.demo");
        var (courseId, _) = await GiveStudentACourseAsync(admin, student);

        var pdfBytes = "%PDF-1.4 test"u8.ToArray();
        var pdfUrl = await UploadAsync(admin, pdfBytes, "sheet.pdf", "application/pdf", "documents");

        var unit = (await SendAsync<JsonElement>(HttpMethod.Get, $"/api/curriculum/courses/{courseId}", admin)).GetProperty("units")[0];
        await SendAsync<JsonElement>(HttpMethod.Put, $"/api/curriculum/units/{unit.GetProperty("id").GetString()}", admin, new
        {
            title = unit.GetProperty("title").GetString(),
            description = unit.GetProperty("description").GetString(),
            pdfUrl,
            status = unit.GetProperty("status").GetString()
        });

        // The student gets the stored address (not a media link) and opens it via /api/documents/link.
        var studentUnit = (await SendAsync<JsonElement>(HttpMethod.Get, $"/api/learn/courses/{courseId}", student)).GetProperty("units")[0];
        studentUnit.GetProperty("pdfUrl").GetString().Should().Be(pdfUrl);

        var link = await SendAsync<JsonElement>(HttpMethod.Post, "/api/documents/link", student, new { url = pdfUrl });
        var view = await _client.GetAsync(link.GetProperty("url").GetString());
        view.StatusCode.Should().Be(HttpStatusCode.OK);
        (await view.Content.ReadAsByteArrayAsync()).Should().Equal(pdfBytes);
    }

    [Fact]
    public async Task PhoneApp_GetsAbsoluteWorkingLinks_OnlyForItsOwnCourses()
    {
        var admin = await LoginAsync("admin@sseuropa.demo");
        var student = await LoginAsync("priya@sseuropa.demo");
        var outsider = await LoginAsync("student@sseuropa.demo");
        var (courseId, _) = await GiveStudentACourseAsync(admin, student);

        var videoBytes = new byte[] { 0, 0, 0, 0x18, 0x66, 0x74, 0x79, 0x70 };
        var videoUrl = await UploadAsync(admin, videoBytes, "lesson.mp4", "video/mp4", "videos");
        await SendAsync<JsonElement>(HttpMethod.Post, "/api/materials", admin, new
        {
            courseId,
            title = "Video lesson",
            description = "test",
            type = "Video",
            sortOrder = 1,
            videoUrl
        });

        var lessons = await RawAsync(HttpMethod.Get, $"/api/v1/students/me/courses/{courseId}/lessons", student);
        lessons.StatusCode.Should().Be(HttpStatusCode.OK);
        var list = await lessons.Content.ReadFromJsonAsync<JsonElement>();
        var lesson = list.EnumerateArray().First(l => l.GetProperty("title").GetString() == "Video lesson");
        var link = lesson.GetProperty("videoUrl").GetString()!;
        link.Should().StartWith("https://api.example.test/api/media/file?");
        lesson.GetProperty("contentUrl").GetString().Should().Be(link);

        var served = await _client.GetAsync(new Uri(link).PathAndQuery);
        served.StatusCode.Should().Be(HttpStatusCode.OK);
        (await served.Content.ReadAsByteArrayAsync()).Should().Equal(videoBytes);

        // A student without this course in a batch gets nothing.
        (await RawAsync(HttpMethod.Get, $"/api/v1/students/me/courses/{courseId}/lessons", outsider)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
    }

    private async Task<(Guid CourseId, Guid BatchId)> GiveStudentACourseAsync(string admin, string student)
    {
        var courses = await SendAsync<JsonElement>(HttpMethod.Get, "/api/courses?pageSize=100", admin);
        var course = courses.GetProperty("items").EnumerateArray().First(c => c.GetProperty("title").GetString()!.StartsWith("Italian A1"));
        var courseId = course.GetProperty("id").GetGuid();
        var batch = await SendAsync<JsonElement>(HttpMethod.Post, "/api/batches", admin, new { name = $"Media {Guid.NewGuid():N}", level = "A1", courseIds = new[] { courseId } });
        var batchId = batch.GetProperty("id").GetGuid();
        var me = await SendAsync<JsonElement>(HttpMethod.Get, "/api/auth/me", student);
        await SendAsync<JsonElement>(HttpMethod.Post, $"/api/students/{me.GetProperty("id").GetString()}/give-access", admin, new { batchIds = new[] { batchId } });
        return (courseId, batchId);
    }

    private async Task<string> UploadAsync(string token, byte[] bytes, string name, string contentType, string category)
    {
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue(contentType) } }, "file", name },
            { new StringContent(category), "category" },
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/media/upload") { Content = form };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await _client.SendAsync(req);
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<Envelope<JsonElement>>())!.Data.GetProperty("url").GetString()!;
    }

    private async Task<HttpResponseMessage> RawAsync(HttpMethod method, string url, string token, object? body = null)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = JsonContent.Create(body);
        return await _client.SendAsync(req);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, string token, object? body = null)
    {
        var res = await RawAsync(method, url, token, body);
        var text = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue($"{method} {url} returned {(int)res.StatusCode}: {text}");
        return JsonSerializer.Deserialize<Envelope<T>>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Data!;
    }

    private async Task<string> LoginAsync(string email)
    {
        var res = await _client.PostAsJsonAsync("/api/auth/demo-login", new { email, deviceId = $"sm-{email}", deviceName = "Test" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<Envelope<Auth>>())!.Data!.AccessToken;
    }

    private sealed record Envelope<T>(bool Success, T? Data);
    private sealed record Auth(string AccessToken);
}
