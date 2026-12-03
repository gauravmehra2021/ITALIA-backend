using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SSeuropa.Domain.Entities;
using SSeuropa.Infrastructure.WebPush;

namespace SSeuropa.Tests.Api;

/// <summary>
/// System pop-ups (Web Push): a browser subscribes for the signed-in person only, saved notifications are pushed
/// to that person's browsers only, browsers the push service says are gone are forgotten, and a shared
/// computer moves to whoever signs in next.
/// </summary>
public class WebPushTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;
    private readonly FakeSender _sender = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };

    private const string P256dh = "BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM";
    private const string Auth = "tBHItJI5svbpez7KI4CCXg";

    public WebPushTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Database:Provider", "InMemory");
            b.UseSetting("Notifications:DeadlineRemindersEnabled", "false");
            b.UseSetting("WebPush:PublicKey", "BCHDaw_test_public_key_only_used_by_tests_000000000000000000000000000000000000000");
            b.UseSetting("WebPush:PrivateKey", "test-private-key");
            b.ConfigureTestServices(s => s.AddSingleton<IWebPushSender>(_sender));
        });
        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task Config_ShowsThePublicKey_AndOnlyRealPushServicesAreAccepted()
    {
        var student = await DemoLoginAsync("student@sseuropa.demo");
        var cfg = await SendAsync<JsonElement>(HttpMethod.Get, "/api/notifications/push/config", student);
        cfg.GetProperty("enabled").GetBoolean().Should().BeTrue();
        cfg.GetProperty("publicKey").GetString().Should().StartWith("BCHDaw");

        (await RawAsync(HttpMethod.Post, "/api/notifications/push/subscribe", student, Body("https://evil.example.com/steal"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await RawAsync(HttpMethod.Post, "/api/notifications/push/subscribe", student, Body("http://fcm.googleapis.com/fcm/send/x"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await RawAsync(HttpMethod.Post, "/api/notifications/push/subscribe", student, Body("https://fcm.googleapis.com.evil.com/x"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await RawAsync(HttpMethod.Post, "/api/notifications/push/subscribe", student, Body($"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}"))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await RawAsync(HttpMethod.Post, "/api/notifications/push/subscribe", student, Body($"https://wns2-par02p.notify.windows.com/w/?token={Guid.NewGuid():N}"))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.GetAsync("/api/notifications/push/config")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SavedNotification_IsPushedOnlyToTheRecipientsBrowsers_AndGoneBrowsersAreForgotten()
    {
        var admin = await DemoLoginAsync("admin@sseuropa.demo");
        var batch = await SendAsync<JsonElement>(HttpMethod.Post, "/api/batches", admin, new { name = $"Push {Guid.NewGuid():N}"[..20], level = "A1", courseIds = Array.Empty<Guid>() });
        var batchId = batch.GetProperty("id").GetGuid();
        var (aliceId, alice) = await CreateStudentAsync(admin, batchId);
        var (_, bob) = await CreateStudentAsync(admin, batchId);

        var aliceEndpoint = $"https://fcm.googleapis.com/fcm/send/alice-{Guid.NewGuid():N}";
        var goneEndpoint = $"https://updates.push.services.mozilla.com/wpush/v2/gone-{Guid.NewGuid():N}";
        var bobEndpoint = $"https://fcm.googleapis.com/fcm/send/bob-{Guid.NewGuid():N}";
        await SendAsync<JsonElement>(HttpMethod.Post, "/api/notifications/push/subscribe", alice, Body(aliceEndpoint));
        await SendAsync<JsonElement>(HttpMethod.Post, "/api/notifications/push/subscribe", alice, Body(goneEndpoint));
        await SendAsync<JsonElement>(HttpMethod.Post, "/api/notifications/push/subscribe", bob, Body(bobEndpoint));
        _sender.GoneEndpoints.Add(goneEndpoint);

        await SendAsync<JsonElement>(HttpMethod.Post, "/api/notifications/announcements", admin,
            new { title = "Pop-up test", message = "Only Alice", audience = "Students", studentIds = new[] { aliceId } });

        await WaitUntilAsync(() => _sender.Sent.Any(s => s.Endpoint == aliceEndpoint));
        var pushed = _sender.Sent.Single(s => s.Endpoint == aliceEndpoint);
        var payload = JsonDocument.Parse(pushed.Payload).RootElement;
        payload.GetProperty("title").GetString().Should().Be("Pop-up test");
        payload.GetProperty("body").GetString().Should().Be("Only Alice");
        payload.GetProperty("type").GetString().Should().Be("Announcement");
        _sender.Sent.Should().NotContain(s => s.Endpoint == bobEndpoint);

        // The push service said the second browser is gone: it is removed, so it isn't tried again.
        await WaitUntilAsync(async () => !(await SubscriptionsAsync()).Any(s => s.Endpoint == goneEndpoint));
        (await SubscriptionsAsync()).Should().Contain(s => s.Endpoint == aliceEndpoint);
    }

    [Fact]
    public async Task SharedComputer_MovesToTheNextPerson_AndOthersCantTurnSomeoneElsesOff()
    {
        var alice = await DemoLoginAsync("student@sseuropa.demo");
        var priya = await DemoLoginAsync("priya@sseuropa.demo");
        var endpoint = $"https://fcm.googleapis.com/fcm/send/shared-{Guid.NewGuid():N}";

        await SendAsync<JsonElement>(HttpMethod.Post, "/api/notifications/push/subscribe", alice, Body(endpoint));
        await SendAsync<JsonElement>(HttpMethod.Post, "/api/notifications/push/subscribe", priya, Body(endpoint));
        var rows = (await SubscriptionsAsync()).Where(s => s.Endpoint == endpoint).ToList();
        rows.Should().ContainSingle();
        var priyaId = rows[0].UserId;

        // Alice (no longer the owner) can't remove it; Priya can.
        await SendAsync<JsonElement>(HttpMethod.Post, "/api/notifications/push/unsubscribe", alice, new { endpoint });
        (await SubscriptionsAsync()).Should().Contain(s => s.Endpoint == endpoint && s.UserId == priyaId);
        await SendAsync<JsonElement>(HttpMethod.Post, "/api/notifications/push/unsubscribe", priya, new { endpoint });
        (await SubscriptionsAsync()).Should().NotContain(s => s.Endpoint == endpoint);
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private static object Body(string endpoint) => new { endpoint, keys = new { p256dh = P256dh, auth = Auth }, userAgent = "Test" };

    private async Task<IReadOnlyList<WebPushSubscription>> SubscriptionsAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<SSeuropa.Infrastructure.Persistence.InMemoryStore>();
        return store.WebPushSubscriptions.ToList();
    }

    private static async Task WaitUntilAsync(Func<bool> condition) => await WaitUntilAsync(() => Task.FromResult(condition()));

    [Fact]
    public async Task TestPopUp_GoesOnlyToMyOwnBrowsers_AndSaysWhenNoneIsOn()
    {
        var student = await DemoLoginAsync("priya@sseuropa.demo");
        var none = await SendAsync<JsonElement>(HttpMethod.Post, "/api/system/push-test", student);
        none.GetProperty("browsers").GetInt32().Should().Be(0);
        none.GetProperty("problems")[0].GetString().Should().Contain("Turn them on first");

        var endpoint = $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}";
        (await RawAsync(HttpMethod.Post, "/api/notifications/push/subscribe", student, Body(endpoint))).StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await SendAsync<JsonElement>(HttpMethod.Post, "/api/system/push-test", student);
        result.GetProperty("browsers").GetInt32().Should().Be(1);
        result.GetProperty("sent").GetInt32().Should().Be(1);
        _sender.Sent.Should().ContainSingle(s => s.Endpoint == endpoint && s.Payload.Contains("Test pop-up"));
        (await _client.PostAsync("/api/system/push-test", null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 100; i++)
        {
            if (await condition()) return;
            await Task.Delay(50);
        }
        (await condition()).Should().BeTrue("the background push should have finished within 5 s");
    }

    private sealed class FakeSender : IWebPushSender
    {
        public ConcurrentBag<(string Endpoint, string Payload)> Sent { get; } = [];
        public ConcurrentBag<string> GoneEndpoints { get; } = [];

        public Task<WebPushResult> SendAsync(WebPushSubscription subscription, string payload, CancellationToken ct)
        {
            if (GoneEndpoints.Contains(subscription.Endpoint)) return Task.FromResult(WebPushResult.Gone);
            Sent.Add((subscription.Endpoint, payload));
            return Task.FromResult(WebPushResult.Sent);
        }
    }

    private async Task<(Guid Id, string Token)> CreateStudentAsync(string adminToken, Guid batchId)
    {
        var email = $"p-{Guid.NewGuid():N}@example.com";
        var created = await SendAsync<JsonElement>(HttpMethod.Post, "/api/students", adminToken, new { firstName = "Push", lastName = "Student", email, batchIds = new[] { batchId } });
        var res = await _client.PostAsJsonAsync("/api/auth/login", new { email, password = created.GetProperty("temporaryPassword").GetString(), deviceId = $"t-{email}", deviceName = "Test" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (created.GetProperty("student").GetProperty("id").GetGuid(), (await res.Content.ReadFromJsonAsync<Envelope<AuthData>>(JsonOptions))!.Data!.AccessToken);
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

    private sealed record Envelope<T>(bool Success, string? Message, T? Data);
    private sealed record AuthData(string AccessToken);
}
