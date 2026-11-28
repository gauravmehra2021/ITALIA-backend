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
public sealed class VapidWebPushSender(WebPushOptions options, ILogger<VapidWebPushSender> logger) : IWebPushSender, IDisposable
{
    private readonly WebPushClient _client = new();

    public async Task<WebPushResult> SendAsync(WebPushSubscription s, string payload, CancellationToken ct)
    {
        try
        {
            var sendOptions = new Dictionary<string, object>
            {
                ["vapidDetails"] = new VapidDetails(options.Subject, options.PublicKey, options.PrivateKey),
                ["TTL"] = 24 * 3600, // a computer that is off for a day still gets it when it comes back
            };
            await _client.SendNotificationAsync(new PushSubscription(s.Endpoint, s.P256dh, s.Auth), payload, sendOptions, ct);
            return WebPushResult.Sent;
        }
        catch (WebPushException ex) when (ex.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
        {
            return WebPushResult.Gone; // the student turned pop-ups off or the browser profile is gone
        }
        catch (WebPushException ex)
        {
            logger.LogWarning("Web push to {Host} failed: {Status}", SafeHost(s.Endpoint), (int)ex.StatusCode);
            return WebPushResult.Failed;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Web push to {Host} failed: {Message}", SafeHost(s.Endpoint), ex.Message);
            return WebPushResult.Failed;
        }
    }

    private static string SafeHost(string endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out var u) ? u.Host : "?";

    public void Dispose() => _client.Dispose();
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
