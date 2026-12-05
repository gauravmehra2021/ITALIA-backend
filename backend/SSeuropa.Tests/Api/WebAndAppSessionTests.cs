using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace SSeuropa.Tests.Api;

/// <summary>
/// A student may be signed in on the website and in the phone app at the same time.
/// A new sign-in only replaces the older session of the same kind (web replaces web, app replaces app).
/// </summary>
public class WebAndAppSessionTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.WithWebHostBuilder(b => b.UseSetting("Database:Provider", "InMemory")).CreateClient();
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task WebAndApp_StaySignedInTogether_SameKindReplacesOlder()
    {
        var web = await LoginAsync("web-browser-1");
        var app = await LoginAsync("app-phone-1");

        // Both sessions are still alive: each refresh token still works.
        var webRefreshed = await RefreshAsync(web.RefreshToken);
        webRefreshed.StatusCode.Should().Be(HttpStatusCode.OK);
        var appRefreshed = await RefreshAsync(app.RefreshToken);
        appRefreshed.StatusCode.Should().Be(HttpStatusCode.OK);
        var appTokens = (await appRefreshed.Content.ReadFromJsonAsync<Tokens>(JsonOptions))!;
        var webTokens = (await webRefreshed.Content.ReadFromJsonAsync<Tokens>(JsonOptions))!;

        // A second phone replaces the first phone only; the website stays signed in.
        await LoginAsync("app-phone-2");
        (await RefreshAsync(appTokens.RefreshToken)).IsSuccessStatusCode.Should().BeFalse();
        var webStill = await RefreshAsync(webTokens.RefreshToken);
        webStill.StatusCode.Should().Be(HttpStatusCode.OK);
        webTokens = (await webStill.Content.ReadFromJsonAsync<Tokens>(JsonOptions))!;

        // A second browser replaces the first browser only.
        var phone2 = await LoginAsync("app-phone-3");
        await LoginAsync("web-browser-2");
        (await RefreshAsync(webTokens.RefreshToken)).IsSuccessStatusCode.Should().BeFalse();
        (await RefreshAsync(phone2.RefreshToken)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task SigningOut_OnlyEndsThatKind_PasswordChangeEndsBoth()
    {
        var web = await LoginAsync("web-signout-1");
        var app = await LoginAsync("app-signout-1");
        await Task.Delay(1100); // sign-in tokens are stamped in whole seconds

        // Signing out on the website: the app keeps working (token and refresh).
        (await SendAsync(HttpMethod.Post, "/api/auth/logout", web.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Get, "/api/auth/me", web.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await SendAsync(HttpMethod.Get, "/api/auth/me", app.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await RefreshAsync(web.RefreshToken)).IsSuccessStatusCode.Should().BeFalse();
        var appRefreshed = await RefreshAsync(app.RefreshToken);
        appRefreshed.StatusCode.Should().Be(HttpStatusCode.OK);
        app = (await appRefreshed.Content.ReadFromJsonAsync<Tokens>(JsonOptions))!;

        // Signing out in the app: a website signed in again keeps working.
        var web2 = await LoginAsync("web-signout-2");
        await Task.Delay(1100);
        (await SendAsync(HttpMethod.Post, "/api/auth/logout", app.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Get, "/api/auth/me", app.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await SendAsync(HttpMethod.Get, "/api/auth/me", web2.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await RefreshAsync(app.RefreshToken)).IsSuccessStatusCode.Should().BeFalse();

        // A password change still signs out everywhere else.
        var app2 = await LoginAsync("app-signout-2");
        await Task.Delay(1100);
        (await SendAsync(HttpMethod.Post, "/api/auth/change-password", web2.AccessToken, new { currentPassword = "Demo@12345", newPassword = "Demo@123456" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Get, "/api/auth/me", app2.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await RefreshAsync(app2.RefreshToken)).IsSuccessStatusCode.Should().BeFalse();
        (await SendAsync(HttpMethod.Post, "/api/auth/change-password", web2.AccessToken, new { currentPassword = "Demo@123456", newPassword = "Demo@12345" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    private async Task<Tokens> LoginAsync(string deviceId)
    {
        var res = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            email = "student@sseuropa.demo",
            password = "Demo@12345",
            deviceId,
            deviceName = deviceId,
        });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var envelope = await res.Content.ReadFromJsonAsync<Envelope>(JsonOptions);
        return envelope!.Data!;
    }

    private Task<HttpResponseMessage> RefreshAsync(string refreshToken) =>
        _client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken });

    private sealed record Tokens(string AccessToken, string RefreshToken);
    private sealed record Envelope(bool Success, Tokens? Data);
}
