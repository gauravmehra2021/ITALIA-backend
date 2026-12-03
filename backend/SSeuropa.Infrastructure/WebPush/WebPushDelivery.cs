using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Interfaces;
using SSeuropa.Application.Services;
using SSeuropa.Domain.Entities;
using WebPush;

namespace SSeuropa.Infrastructure.WebPush;

/// <summary>Result of one push attempt.</summary>
public enum WebPushResult { Sent, Gone, Failed }

/// <summary>Sends one encrypted push message to one browser (swappable in tests).</summary>
public interface IWebPushSender
{
    Task<WebPushResult> SendAsync(WebPushSubscription subscription, string payload, CancellationToken ct);
}

/// <summary>Real sender: VAPID-signed, encrypted Web Push (RFC 8030/8291/8292) through the browser's push service.</summary>
public sealed class VapidWebPushSender(WebPushOptions options, WebPushDiagnostics diagnostics, ILogger<VapidWebPushSender> logger) : IWebPushSender, IDisposable
{
    // IPv4 first with short timeouts: a broken IPv6 route on the server must not make every pop-up hang.
    private static readonly HttpClient Http = new(SSeuropa.Infrastructure.External.NetConnect.CreateHttpHandler()) { Timeout = TimeSpan.FromSeconds(30) };
    // One client for the whole app; safe for the 8 pop-ups that are sent in parallel.
    private readonly WebPushClient _client = new(Http);

    public async Task<WebPushResult> SendAsync(WebPushSubscription s, string payload, CancellationToken ct)
    {
        var host = SafeHost(s.Endpoint);
        try
        {
            var sendOptions = new Dictionary<string, object>
            {
                ["vapidDetails"] = new VapidDetails(options.Subject, options.PublicKey, options.PrivateKey),
                ["TTL"] = 24 * 3600, // a computer that is off for a day still gets it when it comes back
            };
            await _client.SendNotificationAsync(new PushSubscription(s.Endpoint, s.P256dh, s.Auth), payload, sendOptions, ct);
            diagnostics.Record(s.UserId, host, "Sent", null);
            return WebPushResult.Sent;
        }
        catch (WebPushException ex) when (ex.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
        {
            diagnostics.Record(s.UserId, host, "Gone", "The browser no longer accepts pop-ups (turned off or reset); it was removed.");
            return WebPushResult.Gone; // the student turned pop-ups off or the browser profile is gone
        }
        catch (WebPushException ex)
        {
            var reason = ex.StatusCode == HttpStatusCode.Forbidden
                ? "403: the push service rejected the server key (VAPID keys changed or wrong). The student must turn pop-ups off and on again."
                : $"{(int)ex.StatusCode}: {ex.Message}";
            diagnostics.Record(s.UserId, host, "Failed", reason);
            logger.LogWarning("Web push to {Host} failed: {Reason}", host, reason);
            return WebPushResult.Failed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var reason = ex is TaskCanceledException or TimeoutException
                ? "Timed out reaching the push service."
                : $"{ex.GetType().Name}: {ex.Message}";
            diagnostics.Record(s.UserId, host, "Failed", reason);
            logger.LogWarning("Web push to {Host} failed: {Reason}", host, reason);
            return WebPushResult.Failed;
        }
    }

    private static string SafeHost(string endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out var u) ? u.Host : "?";

    public void Dispose()
    {
        _client.Dispose();
    }
}

public sealed record WebPushAttemptDto(DateTime AtUtc, Guid UserId, string Service, string Status, string? Error);

/// <summary>The last pop-ups and what happened to them, for the Super Admin's System check (memory only).</summary>
public sealed class WebPushDiagnostics
{
    private const int Keep = 40;
    private readonly object _gate = new();
    private readonly LinkedList<WebPushAttemptDto> _items = new();

    public void Record(Guid userId, string service, string status, string? error)
    {
        lock (_gate)
        {
            _items.AddFirst(new WebPushAttemptDto(DateTime.UtcNow, userId, service, status, error));
            while (_items.Count > Keep) _items.RemoveLast();
        }
    }

    public IReadOnlyList<WebPushAttemptDto> Recent()
    {
        lock (_gate) return _items.ToList();
    }
}

/// <summary>Work waiting to be pushed. Bounded, so a burst can never use unlimited memory.</summary>
public sealed class WebPushQueue
{
    private readonly Channel<IReadOnlyList<NotificationDto>> _channel =
        Channel.CreateBounded<IReadOnlyList<NotificationDto>>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropOldest });

    public bool TryEnqueue(IReadOnlyList<NotificationDto> batch) => _channel.Writer.TryWrite(batch);
    public ChannelReader<IReadOnlyList<NotificationDto>> Reader => _channel.Reader;
}

/// <summary>
/// Delivery channel for system pop-ups. Only queues: the actual sending happens in
/// <see cref="WebPushDispatcher"/>, so an announcement to many students returns immediately.
/// </summary>
public sealed class WebPushNotificationChannel(WebPushOptions options, WebPushQueue queue, ILogger<WebPushNotificationChannel> logger) : INotificationChannel
{
    public Task DeliverAsync(IReadOnlyList<NotificationDto> notifications, CancellationToken ct = default)
    {
        if (options.Enabled && notifications.Count > 0 && !queue.TryEnqueue(notifications))
            logger.LogWarning("Web push queue is closed; {Count} pop-up(s) skipped (notifications stay saved)", notifications.Count);
        return Task.CompletedTask;
    }

    // Unread counts and course signals are for open pages only; pop-ups are not needed for them.
    public Task UnreadCountChangedAsync(Guid userId, int unreadCount, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>Sends queued notifications to every browser of each recipient; forgets browsers that are gone.</summary>
public sealed class WebPushDispatcher(
    WebPushQueue queue,
    IServiceScopeFactory scopes,
    IWebPushSender sender,
    ILogger<WebPushDispatcher> logger) : BackgroundService
{
    private const int Parallel = 8;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var batch in queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await DispatchAsync(batch, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Web push batch of {Count} failed", batch.Count);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    public async Task DispatchAsync(IReadOnlyList<NotificationDto> batch, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IWebPushSubscriptionRepository>();
        var userIds = batch.Where(n => n.UserId.HasValue).Select(n => n.UserId!.Value).Distinct().ToList();
        if (userIds.Count == 0) return;

        var byUser = (await repo.GetByUsersAsync(userIds, ct)).GroupBy(s => s.UserId).ToDictionary(g => g.Key, g => g.ToList());
        var work = batch
            .Where(n => n.UserId is { } id && byUser.ContainsKey(id))
            .SelectMany(n => byUser[n.UserId!.Value].Select(s => (Subscription: s, Payload: Payload(n))))
            .ToList();
        if (work.Count == 0) return;

        var gone = new System.Collections.Concurrent.ConcurrentBag<string>();
        var ok = new System.Collections.Concurrent.ConcurrentBag<string>();
        await System.Threading.Tasks.Parallel.ForEachAsync(work, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct }, async (item, token) =>
        {
            switch (await sender.SendAsync(item.Subscription, item.Payload, token))
            {
                case WebPushResult.Gone: gone.Add(item.Subscription.Endpoint); break;
                case WebPushResult.Sent: ok.Add(item.Subscription.Endpoint); break;
            }
        });

        foreach (var endpoint in gone.Distinct()) await repo.DeleteByEndpointAsync(endpoint, ct);
        foreach (var endpoint in ok.Distinct()) await repo.MarkSuccessAsync(endpoint, ct);
        if (!gone.IsEmpty) logger.LogInformation("Removed {Count} browser(s) that no longer accept pop-ups", gone.Distinct().Count());
    }

    /// <summary>What the browser's service worker receives (kept small; push messages are limited to ~4 KB).</summary>
    public static string Payload(NotificationDto n) => JsonSerializer.Serialize(new
    {
        id = n.Id,
        title = n.Title.Length > 120 ? n.Title[..120] : n.Title,
        body = n.Message.Length > 300 ? n.Message[..299] + "…" : n.Message,
        type = n.Type.ToString(),
        relatedEntityType = n.RelatedEntityType,
        relatedEntityId = n.RelatedEntityId,
        courseId = n.CourseId,
        createdAtUtc = n.CreatedAtUtc,
    }, Json);
}
