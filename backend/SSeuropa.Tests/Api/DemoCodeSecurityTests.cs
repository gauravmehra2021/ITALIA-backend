using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace SSeuropa.Tests.Api;

/// <summary>
/// The demo verification code 123456 must never work outside local development:
/// it would let anyone reset any account's password (including the Super Admin's).
/// </summary>
public class DemoCodeSecurityTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task DemoCode_CannotResetAPassword_WhenTurnedOff()
    {
        using var client = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Database:Provider", "InMemory");
            b.UseSetting("Auth:AllowDemoOtp", "false");
        }).CreateClient();

        var challengeId = await ForgotAsync(client, "student@sseuropa.demo");
        var reset = await client.PostAsJsonAsync("/api/auth/reset-password",
            new { challengeId, code = "123456", newPassword = "Hijacked@2026!" });

        reset.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync("/api/auth/login",
            new { email = "student@sseuropa.demo", password = "Hijacked@2026!", deviceId = "x", deviceName = "x" }))
            .StatusCode.Should().NotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task DemoCode_IsOffInProduction_ByDefault()
    {
        using var client = factory.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("Database:Provider", "InMemory");
            b.UseSetting("Jwt:Key", "test-production-signing-key-not-a-real-secret-0123456789");
        }).CreateClient();

        var challengeId = await ForgotAsync(client, "student@sseuropa.demo");
        var reset = await client.PostAsJsonAsync("/api/auth/reset-password",
            new { challengeId, code = "123456", newPassword = "Hijacked@2026!" });

        reset.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static async Task<string> ForgotAsync(HttpClient client, string email)
    {
        var res = await client.PostAsJsonAsync("/api/auth/forgot-password", new { email });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").GetProperty("challengeId").GetString()!;
    }
}
