using SSeuropa.Domain.Entities;
using SSeuropa.Domain.Enums;

namespace SSeuropa.Application.DTOs;

/// <summary>
/// One notification as the apps see it (REST and the live "notification" event).
/// Holds nothing private about other people: only the sender's display name.
/// </summary>
public record NotificationDto(
    Guid Id,
    Guid? UserId,
    string Title,
    string Message,
    NotificationType Type,
    bool IsRead,
    DateTime CreatedAtUtc,
    DateTime? ReadAtUtc = null,
    string? RelatedEntityType = null,
    Guid? RelatedEntityId = null,
    Guid? CourseId = null,
    string? SenderName = null,
    IReadOnlyDictionary<string, string>? Metadata = null)
{
    public static NotificationDto From(Notification n) => new(
        n.Id, n.UserId, n.Title, n.Message, n.Type, n.IsRead, n.CreatedAtUtc, n.ReadAtUtc,
        n.RelatedEntityType, n.RelatedEntityId, n.CourseId, n.SenderName, n.Metadata);
}

public record UnreadCountDto(int UnreadCount);

public record NotificationBulkResultDto(int Affected, int UnreadCount);

/// <summary>What the system wants to tell people; <see cref="Services.NotificationService"/> makes one copy per recipient.</summary>
public record NotificationDraft(
    string Title,
    string Message,
    NotificationType Type,
    string? RelatedEntityType = null,
    Guid? RelatedEntityId = null,
    Guid? CourseId = null,
    Guid? SenderUserId = null,
    string? SenderName = null,
    // Same key + same recipient = sent only once.
    string? DedupKey = null,
    Guid? BroadcastId = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

/// <summary>Announcement from the admin panel. The sender always comes from the sign-in, never from the request.</summary>
public record SendAnnouncementRequest(
    string Title,
    string Message,
    NotificationAudience Audience,
    NotificationType Type = NotificationType.Announcement,
    IReadOnlyList<Guid>? StudentIds = null,
    Guid? CourseId = null,
    Guid? BatchId = null,
    UserRole? TargetRole = null,
    // Optional id made by the client per send; repeating it does not send twice.
    string? ClientRequestId = null);

public record SendAnnouncementResultDto(Guid BroadcastId, int SentCount, string TargetDescription, bool AlreadySent = false);

public record NotificationBroadcastDto(
    Guid Id,
    string Title,
    string Message,
    NotificationType Type,
    NotificationAudience Audience,
    string AudienceDescription,
    string SenderName,
    string SenderRole,
    int RecipientCount,
    int DeliveredCount,
    int ReadCount,
    DateTime CreatedAtUtc);

/// <summary>Who the signed-in team member may send announcements to (lists already limited to what they may reach).</summary>
public record NotificationAudienceOptionsDto(
    IReadOnlyList<AudienceStudentDto> Students,
    IReadOnlyList<AudienceCourseDto> Courses,
    IReadOnlyList<AudienceBatchDto> Batches,
    IReadOnlyList<UserRole> Roles,
    bool LimitedToOwnStudents);

public record AudienceStudentDto(Guid Id, string FullName, string Email, IReadOnlyList<string> BatchNames);

public record AudienceCourseDto(Guid Id, string Title, int StudentCount);

public record AudienceBatchDto(Guid Id, string Name, int StudentCount);
