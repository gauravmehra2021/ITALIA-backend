using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace SSeuropa.Tests.Api;

/// <summary>
/// Progress must read the same everywhere: the student's course page, the admin Students list and the
/// course's Students page. Adding the email of a removed student brings that account back.
/// </summary>
public class ProgressAndRestoreTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.WithWebHostBuilder(b => b.UseSetting("Database:Provider", "InMemory")).CreateClient();

    [Fact]
    public async Task Progress_IsTheSameForStudentAndAdmin_AndFollowsNewLessons()
    {
        var admin = await LoginAsync("admin@sseuropa.demo");
        var student = await LoginAsync("priya@sseuropa.demo");
        var studentId = (await SendAsync(HttpMethod.Get, "/api/auth/me", student)).GetProperty("id").GetString()!;

        var courses = (await SendAsync(HttpMethod.Get, "/api/courses?pageSize=100", admin)).GetProperty("items").EnumerateArray().ToList();
        var a1 = courses.First(c => c.GetProperty("title").GetString()!.StartsWith("Italian A1")).GetProperty("id").GetString()!;
        var a2 = courses.First(c => c.GetProperty("title").GetString()!.StartsWith("Italian A2")).GetProperty("id").GetString()!;

        // Two courses in her batch; she finishes the first lesson of A1 only.
        var batch = await SendAsync(HttpMethod.Post, "/api/batches", admin, new { name = $"P {Guid.NewGuid():N}", level = "A1", courseIds = new[] { a1, a2 } });
        await SendAsync(HttpMethod.Post, $"/api/students/{studentId}/give-access", admin, new { batchIds = new[] { batch.GetProperty("id").GetString() } });

        var outline = await SendAsync(HttpMethod.Get, $"/api/learn/courses/{a1}", student);
        var firstLesson = outline.GetProperty("nextLessonId").GetString()!;
        await SendAsync(HttpMethod.Post, $"/api/learn/lessons/{firstLesson}/complete", student, new { scorePercent = 100, correctAnswers = 5, totalQuestions = 5 });

        outline = await SendAsync(HttpMethod.Get, $"/api/learn/courses/{a1}", student);
        var total = outline.GetProperty("totalLessons").GetInt32();
        outline.GetProperty("completedLessons").GetInt32().Should().Be(1);
        var a1Percent = outline.GetProperty("completionPercent").GetInt32();
        a1Percent.Should().Be((int)Math.Round(100.0 / total));

        // Course Students page: same numbers.
        var row = (await SendAsync(HttpMethod.Get, $"/api/curriculum/courses/{a1}/students", admin)).EnumerateArray()
            .First(r => r.GetProperty("userId").GetString() == studentId);
        row.GetProperty("completedLessons").GetInt32().Should().Be(1);
        row.GetProperty("totalLessons").GetInt32().Should().Be(total);
        row.GetProperty("completionPercent").GetInt32().Should().Be(a1Percent);

        // Students list: average of her active courses, a course not started counts as 0%.
        var a2Percent = (await SendAsync(HttpMethod.Get, $"/api/learn/courses/{a2}", student)).GetProperty("completionPercent").GetInt32();
        a2Percent.Should().Be(0);
        var listed = (await SendAsync(HttpMethod.Get, "/api/students", admin)).EnumerateArray().First(s => s.GetProperty("id").GetString() == studentId);
        listed.GetProperty("activeCourses").GetInt32().Should().Be(2);
        listed.GetProperty("progressPercent").GetInt32().Should().Be((int)Math.Round((a1Percent + a2Percent) / 2.0));

        // The team adds lessons: everyone's percentage follows at once (no stale value).
        var adminOutline = await SendAsync(HttpMethod.Get, $"/api/curriculum/courses/{a1}", admin);
        var unitId = adminOutline.GetProperty("units")[0].GetProperty("id").GetString();
        for (var i = 0; i < 3; i++)
            await SendAsync(HttpMethod.Post, $"/api/curriculum/units/{unitId}/lessons", admin, new { title = $"Extra {i}", kind = "Grammar", status = "Published" });

        var after = await SendAsync(HttpMethod.Get, $"/api/learn/courses/{a1}", student);
        after.GetProperty("totalLessons").GetInt32().Should().Be(total + 3);
        var newPercent = after.GetProperty("completionPercent").GetInt32();
        var rowAfter = (await SendAsync(HttpMethod.Get, $"/api/curriculum/courses/{a1}/students", admin)).EnumerateArray()
            .First(r => r.GetProperty("userId").GetString() == studentId);
        rowAfter.GetProperty("completionPercent").GetInt32().Should().Be(newPercent);
        var listedAfter = (await SendAsync(HttpMethod.Get, "/api/students", admin)).EnumerateArray().First(s => s.GetProperty("id").GetString() == studentId);
        listedAfter.GetProperty("progressPercent").GetInt32().Should().Be((int)Math.Round(newPercent / 2.0));
    }

    [Fact]
    public async Task AddingTheEmailOfARemovedStudent_BringsTheAccountBack()
    {
        var admin = await LoginAsync("admin@sseuropa.demo");
        var email = $"back_{Guid.NewGuid():N}@example.test";

        var created = await SendAsync(HttpMethod.Post, "/api/students", admin, new { firstName = "Old", lastName = "Name", email });
        var id = created.GetProperty("student").GetProperty("id").GetString()!;
        (await RawAsync(HttpMethod.Delete, $"/api/students/{id}", admin)).StatusCode.Should().Be(HttpStatusCode.OK);

        var again = await SendAsync(HttpMethod.Post, "/api/students", admin, new { firstName = "Gaurav", lastName = "Mehra", email, phoneNumber = "+91 98765 43210" });
        again.GetProperty("student").GetProperty("id").GetString().Should().Be(id, "the same account comes back, with its history");
        again.GetProperty("student").GetProperty("isDeleted").GetBoolean().Should().BeFalse();
        again.GetProperty("student").GetProperty("fullName").GetString().Should().Be("Gaurav Mehra");
        again.GetProperty("temporaryPassword").GetString().Should().NotBeNullOrWhiteSpace();

        // A live student or a team member's email still can't be added twice.
        var dup = await RawAsync(HttpMethod.Post, "/api/students", admin, new { firstName = "X", lastName = "Y", email });
        dup.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await dup.Content.ReadAsStringAsync()).Should().Contain("Gaurav Mehra");
        var team = await RawAsync(HttpMethod.Post, "/api/students", admin, new { firstName = "X", lastName = "Y", email = "mentor@sseuropa.demo" });
        team.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await team.Content.ReadAsStringAsync()).Should().Contain("team member");
    }

    [Fact]
    public async Task TeamCanMarkASignedUpStudentsEmailVerified()
    {
        var admin = await LoginAsync("admin@sseuropa.demo");
        var email = $"verify_{Guid.NewGuid():N}@sseuropa.demo";
        var reg = await _client.PostAsJsonAsync("/api/auth/register", new { email, password = "Password123", firstName = "Nisha", lastName = "Bawa", phoneNumber = "+39 333 1234567" });
        reg.StatusCode.Should().Be(HttpStatusCode.OK);

        var row = (await SendAsync(HttpMethod.Get, "/api/students", admin)).EnumerateArray().First(s => s.GetProperty("email").GetString() == email);
        row.GetProperty("emailVerified").GetBoolean().Should().BeFalse("a student who signed up starts unverified");
        var id = row.GetProperty("id").GetString();

        // A student can't call it.
        var studentToken = (await (await _client.PostAsJsonAsync("/api/auth/login", new { email, password = "Password123", deviceId = "v", deviceName = "v" }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("accessToken").GetString()!;
        (await RawAsync(HttpMethod.Post, $"/api/students/{id}/verify-email", studentToken)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var verified = await SendAsync(HttpMethod.Post, $"/api/students/{id}/verify-email", admin);
        verified.GetProperty("emailVerified").GetBoolean().Should().BeTrue();
        verified.GetProperty("status").GetString().Should().Be("Active");

        // Pressing it twice is harmless.
        (await SendAsync(HttpMethod.Post, $"/api/students/{id}/verify-email", admin)).GetProperty("emailVerified").GetBoolean().Should().BeTrue();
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
        var res = await _client.PostAsJsonAsync("/api/auth/demo-login", new { email, deviceId = $"pr-{email}", deviceName = "Test" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("accessToken").GetString()!;
    }
}
