using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace SSeuropa.Tests.Api;

/// <summary>Lesson files must not be readable from the old public /uploads address or with a bad signed link.</summary>
public class MediaSecurityTests : IClassFixture<WebApplicationFactory<Program>>, IDisposable
{
    private readonly HttpClient _client;
    private readonly string _uploads = Path.Combine(Path.GetTempPath(), "sseuropa-media-sec-" + Guid.NewGuid().ToString("N"));

    public MediaSecurityTests(WebApplicationFactory<Program> factory)
    {
        _client = factory.WithWebHostBuilder(b => b
            .UseSetting("Database:Provider", "InMemory")
            .UseSetting("Storage:UploadsPath", _uploads)
            .UseSetting("Aws:Enabled", "false")).CreateClient();
    }

    public void Dispose()
    {
        if (Directory.Exists(_uploads)) Directory.Delete(_uploads, recursive: true);
    }

    [Fact]
    public async Task SignedMedia_RejectsMissingOrTamperedLinks()
    {
        (await _client.GetAsync("/api/media/file?p=%2Fuploads%2Fx.png&e=1&s=bad")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.GetAsync("/api/media/file")).StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task S3AccessUrl_RequiresAuthentication()
    {
        var res = await _client.GetAsync("/api/uploads/s3/access-url?objectKey=courses%2Fdemo%2Ffile.mp4");
        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task S3AccessUrl_RejectsUnsafeKeys()
    {
        var token = await LoginAsync("student@sseuropa.demo");
        foreach (var key in new[] { "../../../etc/passwd", "notcourses/x.mp4", "" })
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/uploads/s3/access-url?objectKey={Uri.EscapeDataString(key)}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            (await _client.SendAsync(req)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
    }

    private async Task<string> LoginAsync(string email)
    {
        var res = await _client.PostAsJsonAsync("/api/auth/demo-login", new { email, deviceId = $"m-{email}", deviceName = "Test" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var doc = await res.Content.ReadFromJsonAsync<Envelope<Auth>>();
        return doc!.Data!.AccessToken;
    }

    private sealed record Envelope<T>(bool Success, T? Data);
    private sealed record Auth(string AccessToken);
}