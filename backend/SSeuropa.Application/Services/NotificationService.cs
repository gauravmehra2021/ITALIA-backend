using Microsoft.Extensions.Logging;
using SSeuropa.Application.Common;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Interfaces;
using SSeuropa.Domain.Entities;
using SSeuropa.Domain.Exceptions;

namespace SSeuropa.Application.Services;

/// <summary>
/// The one place notifications are created and read.
///
/// Creating: <see cref="SendAsync"/> saves one copy per recipient first (skipping people who already got
/// the same event, see <see cref="NotificationDraft.DedupKey"/>), then hands the saved copies to every
/// <see cref="INotificationChannel"/> (SignalR today, push later). A channel failing never loses a
/// notification: it is in the database and shows up the next time the person opens an app.
///
/// Reading and changing: always for the signed-in person only — the recipient is taken from the
/// sign-in token, never from the request, so nobody can read or change someone else's notifications.
/// </summary>
public class NotificationService(
    INotificationRepository notifications,
    IEnumerable<INotificationChannel> channels,
    ICurrentUserService current,
    ILogger<NotificationService> logger)
{
    public const int TitleMaxLength = 120;
    public const int MessageMaxLength = 2000;
    /// <summary>The bell dropdown / "all notifications" list returns at most this many.</summary>
    public const int LatestLimit = 50;
    private const int SaveChunk = 500;

    // ══════════════════════════════════════════════════════════════════════
    //  Sending (used by announcements and by course / lesson / assignment events)
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>Saves the notification for each recipient, then delivers it live. Returns the saved copies.</summary>
    public async Task<IReadOnlyList<Notification>> SendAsync(NotificationDraft draft, IEnumerable<Guid> recipientIds, CancellationToken ct = default)
    {
        var ids = recipientIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (ids.Count == 0) return [];

        if (!string.IsNullOrWhiteSpace(draft.DedupKey))
        {
            var already = await notifications.GetUsersWithDedupKeyAsync(draft.DedupKey, ids, ct);
            if (already.Count > 0) ids = ids.Where(id => !already.Contains(id)).ToList();
            if (ids.Count == 0) return [];
        }

        var title = Clip(draft.Title, TitleMaxLength);
        var message = Clip(draft.Message, MessageMaxLength);
        if (title.Length == 0) throw new ValidationDomainException("A notification needs a title.");

        var now = DateTime.UtcNow;
        var saved = new List<Notification>(ids.Count);
        foreach (var chunk in ids.Chunk(SaveChunk))
        {
            var rows = chunk.Select(userId => new Notification
            {
                UserId = userId,
                Title = title,
                Message = message,
                Type = draft.Type,
                SenderUserId = draft.SenderUserId,
                SenderName = draft.SenderName,
                RelatedEntityType = draft.RelatedEntityType,
                RelatedEntityId = draft.RelatedEntityId,
                CourseId = draft.CourseId,
                BroadcastId = draft.BroadcastId,
                DedupKey = string.IsNullOrWhiteSpace(draft.DedupKey) ? null : draft.DedupKey,
                Metadata = draft.Metadata is null ? null : new Dictionary<string, string>(draft.Metadata),
                CreatedAtUtc = now,
            }).ToList();
            saved.AddRange(await notifications.AddManyAsync(rows, ct));
        }

        await DeliverAsync(saved);
        return saved;
    }

    /// <summary>
    /// Takes an announcement back: hides every recipient's copy and updates their open apps
    /// (the item disappears, the badge drops if it was unread). Returns how many copies were removed.
    /// </summary>
    public async Task<int> RemoveBroadcastCopiesAsync(Guid broadcastId, CancellationToken ct = default)
    {
        var removed = await notifications.DeleteByBroadcastAsync(broadcastId, ct);
        foreach (var group in removed.GroupBy(r => r.UserId))
        {
            var ids = group.Select(r => r.NotificationId).ToList();
            var unread = await notifications.CountUnreadAsync(group.Key, ct);
            foreach (var channel in channels)
            {
                try
                {
                    await channel.NotificationsRemovedAsync(group.Key, ids, unread, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Removal update failed on {Channel}", channel.GetType().Name);
                }
            }
        }
        return removed.Count;
    }

    /// <summary>Tells open pages of a course that its content changed (no private data, no database row).</summary>
    public async Task SignalCourseUpdatedAsync(Guid courseId)
    {
        foreach (var channel in channels)
        {
            try
            {
                await channel.CourseUpdatedAsync(courseId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Course update signal for {CourseId} failed on {Channel}", courseId, channel.GetType().Name);
            }
        }
    }

    private async Task DeliverAsync(IReadOnlyList<Notification> saved)
    {
        if (saved.Count == 0) return;
        var dtos = saved.Select(NotificationDto.From).ToList();
        foreach (var channel in channels)
        {
            try
            {
                // Not the request's token: the notifications are saved, so deliver them even if the caller went away.
                await channel.DeliverAsync(dtos, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Live delivery of {Count} notification(s) failed on {Channel}; they stay saved", dtos.Count, channel.GetType().Name);
            }
        }
    }

    private async Task UnreadChangedAsync(Guid userId, CancellationToken ct)
    {
        var count = await notifications.CountUnreadAsync(userId, ct);
        foreach (var channel in channels)
        {
            try
            {
                await channel.UnreadCountChangedAsync(userId, count, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Unread count update failed on {Channel}", channel.GetType().Name);
            }
        }
    }

    // ══════════════════════════════════════════════════════════════════════
    //  The signed-in person's own notifications
    // ══════════════════════════════════════════════════════════════════════

    public async Task<IReadOnlyList<NotificationDto>> GetLatestAsync(CancellationToken ct = default)
    {
        var items = await notifications.GetByUserAsync(RequireUser(), LatestLimit, ct);
        return items.Select(NotificationDto.From).ToList();
    }

    public async Task<PagedResult<NotificationDto>> GetPageAsync(int page, int pageSize, bool unreadOnly, CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var (items, total) = await notifications.GetPageAsync(RequireUser(), unreadOnly, (page - 1) * pageSize, pageSize, ct);
        return new PagedResult<NotificationDto>
        {
            Items = items.Select(NotificationDto.From).ToList(),
            Page = page,
            PageSize = pageSize,
            TotalCount = total
        };
    }

    public async Task<int> GetUnreadCountAsync(CancellationToken ct = default) =>
        await notifications.CountUnreadAsync(RequireUser(), ct);

    public async Task<NotificationDto> GetAsync(Guid id, CancellationToken ct = default) =>
        NotificationDto.From(await notifications.GetForUserAsync(id, RequireUser(), ct) ?? throw NotFound(id));

    public async Task<NotificationBulkResultDto> MarkReadAsync(Guid id, CancellationToken ct = default)
    {
        var userId = RequireUser();
        var notification = await notifications.GetForUserAsync(id, userId, ct) ?? throw NotFound(id);
        var changed = !notification.IsRead && await notifications.MarkReadAsync(id, userId, ct);
        if (changed) await UnreadChangedAsync(userId, ct);
        return new NotificationBulkResultDto(changed ? 1 : 0, await notifications.CountUnreadAsync(userId, ct));
    }

    public async Task<NotificationBulkResultDto> MarkAllReadAsync(CancellationToken ct = default)
    {
        var userId = RequireUser();
        var changed = await notifications.MarkAllReadAsync(userId, ct);
        if (changed > 0) await UnreadChangedAsync(userId, ct);
        return new NotificationBulkResultDto(changed, await notifications.CountUnreadAsync(userId, ct));
    }

    public async Task<NotificationBulkResultDto> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var userId = RequireUser();
        var notification = await notifications.GetForUserAsync(id, userId, ct) ?? throw NotFound(id);
        await notifications.DeleteAsync(id, userId, ct);
        if (!notification.IsRead) await UnreadChangedAsync(userId, ct);
        return new NotificationBulkResultDto(1, await notifications.CountUnreadAsync(userId, ct));
    }

    public async Task<NotificationBulkResultDto> DeleteReadAsync(CancellationToken ct = default)
    {
        var userId = RequireUser();
        var removed = await notifications.DeleteReadAsync(userId, ct);
        return new NotificationBulkResultDto(removed, await notifications.CountUnreadAsync(userId, ct));
    }

    private Guid RequireUser() => current.UserId ?? throw new UnauthorizedAccessDomainException();

    // Same message for "doesn't exist" and "belongs to someone else": nothing to learn about other people's notifications.
    private static NotFoundException NotFound(Guid id) => new("Notification", id);

    private static string Clip(string? text, int max)
    {
        var t = (text ?? string.Empty).Trim();
        return t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";
    }
}
