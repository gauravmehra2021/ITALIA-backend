using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SSeuropa.Api.Security;
using SSeuropa.Application.Common;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Services;

namespace SSeuropa.Api.Controllers;

/// <summary>
/// The signed-in person's notifications, and announcements for the team.
///
/// Every "my notifications" endpoint works on the caller's own notifications only: the recipient is the
/// signed-in user from the token, never an id in the request. Another person's notification id
/// answers 404, exactly like an id that does not exist.
/// Live updates arrive through the SignalR hub at /hubs/notifications (see NotificationsHub).
/// </summary>
[ApiController]
[Authorize]
[Route("api/notifications")]
public class NotificationsController(
    NotificationService notifications,
    AnnouncementService announcements,
    CommunicationService communication,
    IValidator<SendAnnouncementRequest> announcementValidator) : ControllerBase
{
    private const string TeamRoles = "SuperAdmin,Admin,Staff,Mentor";

    // ── My notifications ────────────────────────────────────────────────────

    /// <summary>My latest notifications (newest first, at most 50). Use /history for older ones.</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<NotificationDto>>>> Get(CancellationToken ct)
        => Ok(ApiResponse<IReadOnlyList<NotificationDto>>.Ok(await notifications.GetLatestAsync(ct)));

    /// <summary>My notification history, page by page (pageSize 1–100).</summary>
    [HttpGet("history")]
    public async Task<ActionResult<ApiResponse<PagedResult<NotificationDto>>>> History(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] bool unreadOnly = false, CancellationToken ct = default)
        => Ok(ApiResponse<PagedResult<NotificationDto>>.Ok(await notifications.GetPageAsync(page, pageSize, unreadOnly, ct)));

    [HttpGet("unread-count")]
    public async Task<ActionResult<ApiResponse<UnreadCountDto>>> UnreadCount(CancellationToken ct)
        => Ok(ApiResponse<UnreadCountDto>.Ok(new UnreadCountDto(await notifications.GetUnreadCountAsync(ct))));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<NotificationDto>>> GetOne(Guid id, CancellationToken ct)
        => Ok(ApiResponse<NotificationDto>.Ok(await notifications.GetAsync(id, ct)));

    [HttpPost("{id:guid}/read")]
    public async Task<ActionResult<ApiResponse<NotificationBulkResultDto>>> Read(Guid id, CancellationToken ct)
        => Ok(ApiResponse<NotificationBulkResultDto>.Ok(await notifications.MarkReadAsync(id, ct)));

    [HttpPost("read-all")]
    public async Task<ActionResult<ApiResponse<NotificationBulkResultDto>>> ReadAll(CancellationToken ct)
    {
        var result = await notifications.MarkAllReadAsync(ct);
        return Ok(ApiResponse<NotificationBulkResultDto>.Ok(result, $"{result.Affected} notification(s) marked as read."));
    }

    [HttpDelete("{id:guid}")]
    public async Task<ActionResult<ApiResponse<NotificationBulkResultDto>>> Delete(Guid id, CancellationToken ct)
        => Ok(ApiResponse<NotificationBulkResultDto>.Ok(await notifications.DeleteAsync(id, ct), "Notification deleted."));

    /// <summary>Deletes all my read notifications.</summary>
    [HttpDelete("read")]
    public async Task<ActionResult<ApiResponse<NotificationBulkResultDto>>> DeleteRead(CancellationToken ct)
    {
        var result = await notifications.DeleteReadAsync(ct);
        return Ok(ApiResponse<NotificationBulkResultDto>.Ok(result, $"{result.Affected} read notification(s) deleted."));
    }

    // ── System pop-ups (Web Push) for this browser ──────────────────────────

    /// <summary>Whether pop-ups are available, and the public key browsers need to subscribe.</summary>
    [HttpGet("push/config")]
    public ActionResult<ApiResponse<WebPushConfigDto>> PushConfig([FromServices] WebPushService push)
        => Ok(ApiResponse<WebPushConfigDto>.Ok(push.GetConfig()));

    /// <summary>Turn pop-ups on for this browser (the signed-in user's own notifications only).</summary>
    [HttpPost("push/subscribe")]
    public async Task<ActionResult<ApiResponse<object>>> PushSubscribe(WebPushSubscribeRequest request, [FromServices] WebPushService push, CancellationToken ct)
    {
        await push.SubscribeAsync(request, ct);
        return Ok(ApiResponse<object>.Ok(new { }, "Pop-up notifications are on for this browser."));
    }

    /// <summary>Turn pop-ups off for this browser (also called on sign-out).</summary>
    [HttpPost("push/unsubscribe")]
    public async Task<ActionResult<ApiResponse<object>>> PushUnsubscribe(WebPushUnsubscribeRequest request, [FromServices] WebPushService push, CancellationToken ct)
    {
        await push.UnsubscribeAsync(request, ct);
        return Ok(ApiResponse<object>.Ok(new { }, "Pop-up notifications are off for this browser."));
    }

    // ── Announcements (team) ────────────────────────────────────────────────

    /// <summary>
    /// Sends an announcement: to all students, chosen students, a course's or a batch's students, or
    /// (Admins) a team role. Teachers reach only their own students.
    /// </summary>
    [HttpPost("announcements")]
    [Authorize(Roles = TeamRoles)]
    [TeamModule(TeamPermissions.Notifications)]
    public async Task<ActionResult<ApiResponse<SendAnnouncementResultDto>>> SendAnnouncement(SendAnnouncementRequest request, CancellationToken ct)
    {
        await announcementValidator.ValidateAndThrowAsync(request, ct);
        var result = await announcements.SendAsync(request, ct);
        return Ok(ApiResponse<SendAnnouncementResultDto>.Ok(result, result.AlreadySent
            ? "This announcement was already sent."
            : $"Sent to {result.SentCount} {(result.SentCount == 1 ? "person" : "people")} ({result.TargetDescription})."));
    }

    /// <summary>Announcements sent so far with delivery and read counts (Admins: everyone's; others: their own).</summary>
    [HttpGet("announcements")]
    [Authorize(Roles = TeamRoles)]
    [TeamModule(TeamPermissions.Notifications)]
    public async Task<ActionResult<ApiResponse<PagedResult<NotificationBroadcastDto>>>> AnnouncementHistory(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 10, CancellationToken ct = default)
        => Ok(ApiResponse<PagedResult<NotificationBroadcastDto>>.Ok(await announcements.GetHistoryAsync(page, pageSize, ct)));

    /// <summary>Deletes a sent announcement from every recipient (Admins: any; others: their own).</summary>
    [HttpDelete("announcements/{id:guid}")]
    [Authorize(Roles = TeamRoles)]
    [TeamModule(TeamPermissions.Notifications)]
    public async Task<ActionResult<ApiResponse<object>>> DeleteAnnouncement(Guid id, CancellationToken ct)
    {
        var removed = await announcements.DeleteAsync(id, ct);
        return Ok(ApiResponse<object>.Ok(new { removed }, $"Announcement deleted for {removed} {(removed == 1 ? "person" : "people")}."));
    }

    /// <summary>Students, courses, batches and roles the caller may send to (for the compose form).</summary>
    [HttpGet("audience")]
    [Authorize(Roles = TeamRoles)]
    [TeamModule(TeamPermissions.Notifications, RequireFull = true)]
    public async Task<ActionResult<ApiResponse<NotificationAudienceOptionsDto>>> Audience(CancellationToken ct)
        => Ok(ApiResponse<NotificationAudienceOptionsDto>.Ok(await announcements.GetAudienceOptionsAsync(ct)));

    /// <summary>Older send endpoint (one person or one role). Kept for existing clients; new code uses /announcements.</summary>
    [HttpPost("send")]
    [Authorize(Roles = TeamRoles)]
    [TeamModule(TeamPermissions.Notifications)]
    public async Task<ActionResult<ApiResponse<SendNotificationResultDto>>> Send(SendNotificationRequest request, CancellationToken ct)
    {
        var result = await communication.SendNotificationAsync(request, ct);
        return Ok(ApiResponse<SendNotificationResultDto>.Ok(result, $"Notification dispatched to {result.SentCount} recipients ({result.TargetDescription})."));
    }
}
