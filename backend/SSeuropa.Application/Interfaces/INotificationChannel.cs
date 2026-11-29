using SSeuropa.Application.DTOs;

namespace SSeuropa.Application.Interfaces;

/// <summary>
/// A way of telling people about notifications that are already saved in the database.
///
/// The database is the source of truth: a channel only delivers. If a channel fails or the person is
/// offline, nothing is lost — they see the notification the next time they open an app.
///
/// Today there is one channel: SignalR (live in open web pages and the app while it is open).
/// Push notifications for a closed app (Firebase Cloud Messaging) can be added later as another
/// channel, without changing the code that creates notifications.
/// </summary>
public interface INotificationChannel
{
    /// <summary>New notifications, already saved. Each one goes only to its own recipient.</summary>
    Task DeliverAsync(IReadOnlyList<NotificationDto> notifications, CancellationToken ct = default);

    /// <summary>The person's unread count changed (read / deleted), e.g. to update their other open tabs and devices.</summary>
    Task UnreadCountChangedAsync(Guid userId, int unreadCount, CancellationToken ct = default);

    /// <summary>Some of the person's notifications were taken back (the sender deleted the announcement).</summary>
    Task NotificationsRemovedAsync(Guid userId, IReadOnlyList<Guid> notificationIds, int unreadCount, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>The content of a course changed: open pages of that course may refresh. Carries no private data.</summary>
    Task CourseUpdatedAsync(Guid courseId, CancellationToken ct = default) => Task.CompletedTask;
}
