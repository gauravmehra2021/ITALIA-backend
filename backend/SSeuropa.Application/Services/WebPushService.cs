using SSeuropa.Application.Interfaces;
using SSeuropa.Domain.Entities;
using SSeuropa.Domain.Exceptions;

namespace SSeuropa.Application.Services;

/// <summary>
/// Web Push settings (VAPID keys). Without both keys, Web Push is off: everything else keeps working and
/// the apps simply don't offer system pop-ups for a closed tab.
/// Generate keys once (e.g. <c>npx web-push generate-vapid-keys</c>) and set
/// <c>WebPush__PublicKey</c>, <c>WebPush__PrivateKey</c>, <c>WebPush__Subject</c> (mailto:…).
/// </summary>
public sealed class WebPushOptions
{
    public string? PublicKey { get; set; }
    public string? PrivateKey { get; set; }
    public string Subject { get; set; } = "mailto:info@sseuropa.com";
    public bool Enabled => !string.IsNullOrWhiteSpace(PublicKey) && !string.IsNullOrWhiteSpace(PrivateKey);
}

public record WebPushConfigDto(bool Enabled, string? PublicKey);
public record WebPushKeysDto(string P256dh, string Auth);
public record WebPushSubscribeRequest(string Endpoint, WebPushKeysDto Keys, string? UserAgent = null);
public record WebPushUnsubscribeRequest(string Endpoint);

/// <summary>
/// Lets a signed-in person turn system pop-ups on or off for one browser.
/// Only endpoints of the real browser push services are accepted, so the API never sends requests to
/// an address someone made up.
/// </summary>
public class WebPushService(IWebPushSubscriptionRepository subscriptions, WebPushOptions options, ICurrentUserService current)
{
    private static readonly string[] PushHosts =
    [
        "fcm.googleapis.com",              // Chrome, Opera, Samsung Internet
        "android.googleapis.com",
        "updates.push.services.mozilla.com", // Firefox
        "notify.windows.com",              // Edge (*.notify.windows.com)
        "push.apple.com",                  // Safari (web.push.apple.com)
    ];

    public WebPushConfigDto GetConfig() => new(options.Enabled, options.Enabled ? options.PublicKey : null);

    public async Task SubscribeAsync(WebPushSubscribeRequest request, CancellationToken ct = default)
    {
        var userId = current.UserId ?? throw new UnauthorizedAccessDomainException();
        if (!options.Enabled) throw new ValidationDomainException("Pop-up notifications are not set up on the server yet.");

        var endpoint = (request.Endpoint ?? "").Trim();
        if (!IsPushServiceEndpoint(endpoint)) throw new ValidationDomainException("This browser's push address is not supported.");
        var p256dh = (request.Keys?.P256dh ?? "").Trim();
        var auth = (request.Keys?.Auth ?? "").Trim();
        if (p256dh.Length is < 20 or > 200 || auth.Length is < 8 or > 100)
            throw new ValidationDomainException("The browser sent incomplete push keys.");

        var ua = request.UserAgent?.Trim();
        await subscriptions.UpsertAsync(new WebPushSubscription
        {
            UserId = userId,
            Endpoint = endpoint,
            P256dh = p256dh,
            Auth = auth,
            UserAgent = string.IsNullOrEmpty(ua) ? null : ua[..Math.Min(ua.Length, 120)],
        }, ct);
    }

    public async Task UnsubscribeAsync(WebPushUnsubscribeRequest request, CancellationToken ct = default)
    {
        var userId = current.UserId ?? throw new UnauthorizedAccessDomainException();
        if (!string.IsNullOrWhiteSpace(request.Endpoint))
            await subscriptions.DeleteForUserAsync(userId, request.Endpoint.Trim(), ct);
    }

    public static bool IsPushServiceEndpoint(string endpoint)
    {
        if (endpoint.Length > 1000 || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)) return false;
        var host = uri.Host.ToLowerInvariant();
        return PushHosts.Any(h => host == h || host.EndsWith("." + h, StringComparison.Ordinal));
    }
}
