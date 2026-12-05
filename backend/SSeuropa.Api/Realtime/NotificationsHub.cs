using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using SSeuropa.Application.Common;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Interfaces;
using SSeuropa.Application.Services;
using SSeuropa.Domain.Entities;
using SSeuropa.Domain.Enums;

namespace SSeuropa.Api.Realtime;

/// <summary>Events the server sends to connected apps (method names are matched case-insensitively by the clients).</summary>
public interface INotificationsClient
{
    /// <summary>A new notification for this person (already saved: the REST API returns it too).</summary>
    Task NotificationReceived(NotificationDto notification);

    /// <summary>The person's unread count changed in another tab or device (read / deleted).</summary>
    Task UnreadCountChanged(UnreadCountDto count);

    /// <summary>Content of a course the person can open changed (no private data).</summary>
    Task CourseUpdated(CourseUpdatedEvent update);

    /// <summary>Notifications taken back by their sender: remove them from open lists.</summary>
    Task NotificationsRemoved(NotificationsRemovedEvent removed);
}

public record CourseUpdatedEvent(Guid CourseId);

public record NotificationsRemovedEvent(IReadOnlyList<Guid> Ids, int UnreadCount);

/// <summary>SignalR group names. Only the server puts connections in groups; clients can't join any group themselves.</summary>
public static class HubGroups
{
    public static string User(Guid userId) => $"user:{userId:N}";
    public static string Role(UserRole role) => $"role:{role}";
    public static string Course(Guid courseId) => $"course:{courseId:N}";
    /// <summary>Every team member (Admin, Staff, Teacher, Super Admin).</summary>
    public const string Team = "role:team";
}

/// <summary>
/// Live notifications: <c>/hubs/notifications</c>.
///
/// Sign-in: the normal JWT access token, as <c>Authorization: Bearer …</c> or, for WebSockets / SSE
/// (browsers can't set headers there), as the <c>access_token</c> query value on this path only.
/// The connection closes when the token expires; clients reconnect with a fresh token.
///
/// On connect the server checks the account is still active and not signed out, then adds the
/// connection to its own groups: the person's user group, their role group, and for students the
/// groups of the courses they can open. There are no "join group" methods: a client can never
/// subscribe to someone else's notifications. Private notifications are only ever sent to user groups.
/// </summary>
[Authorize]
public sealed class NotificationsHub(
    IUserRepository users,
    INotificationRepository notifications,
    CourseAccessService courseAccess,
    ILogger<NotificationsHub> logger) : Hub<INotificationsClient>
{
    public const string Path = "/hubs/notifications";
    private const string CourseGroupsKey = "course-groups";

    public override async Task OnConnectedAsync()
    {
        var user = await GetActiveUserAsync();
        if (user is null)
        {
            logger.LogInformation("Notification hub connection {ConnectionId} refused: account inactive or signed out", Context.ConnectionId);
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, HubGroups.User(user.Id));
        await Groups.AddToGroupAsync(Context.ConnectionId, HubGroups.Role(user.Role));
        if (user.Role != UserRole.User) await Groups.AddToGroupAsync(Context.ConnectionId, HubGroups.Team);
        await SyncCourseGroupsAsync(user);

        logger.LogDebug("Notification hub: user {UserId} connected ({ConnectionId})", user.Id, Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        // SignalR removes the connection from its groups by itself.
        if (exception is not null)
            logger.LogDebug(exception, "Notification hub connection {ConnectionId} dropped", Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    /// <summary>The caller's unread count (handy right after reconnecting).</summary>
    public async Task<UnreadCountDto> GetUnreadCount()
    {
        var userId = RequireUserId();
        return new UnreadCountDto(await notifications.CountUnreadAsync(userId, Context.ConnectionAborted));
    }

    /// <summary>Re-reads which courses the caller can open (e.g. after their batch changed) and updates the course groups.</summary>
    public async Task<int> RefreshSubscriptions()
    {
        var user = await GetActiveUserAsync();
        if (user is null)
        {
            Context.Abort();
            return 0;
        }
        return await SyncCourseGroupsAsync(user);
    }

    private async Task<int> SyncCourseGroupsAsync(User user)
    {
        var wanted = user.Role == UserRole.User
            ? (await courseAccess.GetVisibleCourseIdsAsync(user.Id, Context.ConnectionAborted) ?? []).Select(HubGroups.Course).ToHashSet()
            : [];
        var current = Context.Items.TryGetValue(CourseGroupsKey, out var raw) && raw is HashSet<string> set ? set : [];

        foreach (var group in current.Except(wanted))
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, group);
        foreach (var group in wanted.Except(current))
            await Groups.AddToGroupAsync(Context.ConnectionId, group);

        Context.Items[CourseGroupsKey] = wanted;
        return wanted.Count;
    }

    /// <summary>Same checks as the API's access filter: account exists, is active, still has the token's role and was not signed out.</summary>
    private async Task<User?> GetActiveUserAsync()
    {
        var principal = Context.User;
        if (principal is null || !Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue(JwtRegisteredClaimNames.Sub), out var userId))
            return null;

        var user = await users.GetByIdAsync(userId, Context.ConnectionAborted);
        if (user is null || user.IsDeleted || user.Status is AccountStatus.Suspended or AccountStatus.Disabled) return null;

        var roleValue = principal.FindFirstValue(ClaimTypes.Role) ?? principal.FindFirstValue("role");
        if (!Enum.TryParse<UserRole>(roleValue, out var tokenRole) || tokenRole != user.Role) return null;

        if (user.RevokedBefore(ClientKind.IsApp(principal)) is { } revokedAt
            && long.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Iat), out var iat)
            && DateTimeOffset.FromUnixTimeSeconds(iat).UtcDateTime < revokedAt)
            return null;

        return user;
    }

    private Guid RequireUserId() =>
        Guid.TryParse(Context.User?.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? id
            : throw new HubException("Not signed in.");
}
