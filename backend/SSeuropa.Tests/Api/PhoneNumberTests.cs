using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using SSeuropa.Application.Common;
using SSeuropa.Domain.Exceptions;

namespace SSeuropa.Tests.Api;

/// <summary>
/// Students' mobile numbers: country code first, saved as "+39 3331234567" so WhatsApp opens the right chat.
/// Signing up needs a number; older numbers without a code are never changed unless someone edits them.
/// </summary>
public class PhoneNumberTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.WithWebHostBuilder(b => b.UseSetting("Database:Provider", "InMemory")).CreateClient();

    [Theory]
    [InlineData("+39 353 376-3911", "+39 3533763911")]
    [InlineData("0039 3533763911", "+39 3533763911")]
    [InlineData("+91 98765 43210", "+91 9876543210")]
    [InlineData("+393533763911", "+393533763911")]
    public void Clean_StoresCodeAndNumber(string typed, string stored) =>
        PhoneNumbers.Clean(typed, requireCountryCode: true).Should().Be(stored);

    [Theory]
    [InlineData("3533763911")]
    [InlineData("+39 12")]
    [InlineData("+39 abc")]
    public void Clean_RefusesNumbersWithoutCodeOrTooShort(string typed) =>
        FluentActions.Invoking(() => PhoneNumbers.Clean(typed, requireCountryCode: true)).Should().Throw<ValidationDomainException>();

    [Fact]
    public void Clean_KeepsOlderNumbersWithoutCode_WhenNotRequired() =>
        PhoneNumbers.Clean("3533763911", requireCountryCode: false).Should().Be("3533763911");

    [Theory]
    [InlineData("[Italy] 3533763911", "+39 3533763911")]
    [InlineData("[India] 09876543210", "+91 9876543210")]
    [InlineData("[Italy] +39 333 1234567", "+39 3331234567")]
    [InlineData("[Atlantis] 12345678", "12345678")]
    [InlineData("-", null)]
    public void FromEnquiry_AddsTheCodeOfTheCountry(string enquiryPhone, string? stored) =>
        PhoneNumbers.FromEnquiry(enquiryPhone).Should().Be(stored);

    [Fact]
    public async Task SignUp_NeedsAMobileNumberWithCountryCode()
    {
        var email = $"phone_{Guid.NewGuid():N}@sseuropa.demo";
        var without = await _client.PostAsJsonAsync("/api/auth/register", new { email, password = "Password123", firstName = "Ravi", lastName = "Kumar" });
        without.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var noCode = await _client.PostAsJsonAsync("/api/auth/register", new { email, password = "Password123", firstName = "Ravi", lastName = "Kumar", phoneNumber = "3331234567" });
        noCode.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var ok = await _client.PostAsJsonAsync("/api/auth/register", new { email, password = "Password123", firstName = "Ravi", lastName = "Kumar", phoneNumber = "+39 333 123 4567" });
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        var user = (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        user.GetProperty("phoneNumber").GetString().Should().Be("+39 3331234567");
    }

    [Fact]
    public async Task AdminEdit_KeepsAnOlderNumberAsIs_AndStoresANewOneWithCode()
    {
        var admin = await LoginAsync("admin@sseuropa.demo");
        var student = await LoginAsync("priya@sseuropa.demo");
        var id = (await SendAsync(HttpMethod.Get, "/api/auth/me", student)).GetProperty("id").GetString();

        // An older number without a code (as saved before this change).
        (await RawAsync(HttpMethod.Put, $"/api/students/{id}", admin, new { firstName = "Priya", lastName = "Sharma", phoneNumber = "3533763911" })).StatusCode.Should().Be(HttpStatusCode.OK);

        // Saving the form without touching the number keeps it exactly.
        var kept = await SendAsync(HttpMethod.Put, $"/api/students/{id}", admin, new { firstName = "Priya", lastName = "Sharma K", phoneNumber = "3533763911" });
        kept.GetProperty("phoneNumber").GetString().Should().Be("3533763911");

        // Choosing the code stores it in the WhatsApp format.
        var fixedNumber = await SendAsync(HttpMethod.Put, $"/api/students/{id}", admin, new { firstName = "Priya", lastName = "Sharma", phoneNumber = "+39 353 376 3911" });
        fixedNumber.GetProperty("phoneNumber").GetString().Should().Be("+39 3533763911");

        // The student can change it from My profile.
        var mine = await SendAsync(HttpMethod.Put, "/api/account/profile", student, new { firstName = "Priya", lastName = "Sharma", phoneNumber = "+91 98765 43210" });
        mine.GetProperty("phoneNumber").GetString().Should().Be("+91 9876543210");

        // Garbage is refused and nothing changes.
        (await RawAsync(HttpMethod.Put, "/api/account/profile", student, new { firstName = "Priya", lastName = "Sharma", phoneNumber = "+91 abc" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Get, "/api/auth/me", student)).GetProperty("phoneNumber").GetString().Should().Be("+91 9876543210");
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
        var res = await _client.PostAsJsonAsync("/api/auth/demo-login", new { email, deviceId = $"ph-{email}", deviceName = "Test" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("accessToken").GetString()!;
    }
}
