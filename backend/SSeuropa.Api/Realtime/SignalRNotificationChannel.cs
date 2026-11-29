using Microsoft.AspNetCore.SignalR;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Interfaces;

namespace SSeuropa.Api.Realtime;

/// <summary>
/// Delivers saved notifications live through <see cref="NotificationsHub"/>. Each notification goes to
/// its recipient's own user group only (all their open tabs and devices) — never to a shared group.
/// People who are offline simply get nothing here; they load their notifications from the API later.
/// </summary>
public sealed class SignalRNotificationChannel(
    IHubContext<NotificationsHub, INotificationsClient> hub,
    ILogger<SignalRNotificationChannel> logger) : INotificationChannel
{
    public async Task DeliverAsync(IReadOnlyList<NotificationDto> notifications, CancellationToken ct = default)
    {
        var failed = 0;
        foreach (var n in notifications)
        {
            if (n.UserId is not { } userId) continue;
            try
            {
                await hub.Clients.Group(HubGroups.User(userId)).NotificationReceived(n);
            }
            catch (Exception ex)
            {
                // One person's failed send must not stop the others; their copy is saved anyway.
                failed++;
                if (failed == 1) logger.LogWarning(ex, "Live notification send failed (notification {NotificationId})", n.Id);
            }
        }
        if (failed > 1) logger.LogWarning("{Failed} of {Total} live notification sends failed", failed, notifications.Count);
    }

    public Task UnreadCountChangedAsync(Guid userId, int unreadCount, CancellationToken ct = default) =>
        hub.Clients.Group(HubGroups.User(userId)).UnreadCountChanged(new UnreadCountDto(unreadCount));

    public Task NotificationsRemovedAsync(Guid userId, IReadOnlyList<Guid> notificationIds, int unreadCount, CancellationToken ct = default) =>
        hub.Clients.Group(HubGroups.User(userId)).NotificationsRemoved(new NotificationsRemovedEvent(notificationIds, unreadCount));

    public Task CourseUpdatedAsync(Guid courseId, CancellationToken ct = default) =>
        hub.Clients.Group(HubGroups.Course(courseId)).CourseUpdated(new CourseUpdatedEvent(courseId));
}
