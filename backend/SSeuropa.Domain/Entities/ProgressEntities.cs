using SSeuropa.Domain.Common;
using SSeuropa.Domain.Enums;

namespace SSeuropa.Domain.Entities;

public class AttendanceRecord : EntityBase
{
    public Guid ClassSessionId { get; set; }
    public Guid UserId { get; set; }
    public bool Present { get; set; }
    public DateTime? MarkedAtUtc { get; set; }
}

public class LearningProgress : EntityBase
{
    public Guid UserId { get; set; }
    public Guid CourseId { get; set; }
    public decimal CompletionPercent { get; set; }
    public int StreakDays { get; set; }
    public decimal GrammarScore { get; set; }
    public decimal VocabularyScore { get; set; }
    public decimal SpeakingScore { get; set; }
    public DateTime? LastActivityAtUtc { get; set; }
}

public class Subscription : EntityBase
{
    public Guid UserId { get; set; }
    public Guid CourseId { get; set; }
    public string PlanName { get; set; } = string.Empty;
    public SubscriptionStatus Status { get; set; } = SubscriptionStatus.Pending;
    public string? PayPalSubscriptionId { get; set; }
    public DateTime? StartsAtUtc { get; set; }
    public DateTime? EndsAtUtc { get; set; }
}

public class Payment : EntityBase
{
    public Guid UserId { get; set; }
    public Guid? SubscriptionId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "EUR";
    public PaymentStatus Status { get; set; } = PaymentStatus.Pending;
    public string? PayPalReference { get; set; }
    public string Description { get; set; } = string.Empty;
}

public class Certificate : EntityBase
{
    public Guid UserId { get; set; }
    public Guid CourseId { get; set; }
    public string CertificateCode { get; set; } = string.Empty;
    public DateTime IssuedAtUtc { get; set; } = DateTime.UtcNow;
    public string QrVerificationToken { get; set; } = string.Empty;
}

/// <summary>
/// One notification for one person. Saved before it is sent live, so it is still there when the
/// person was offline. Deleting only hides it (IsDeleted) so the sender's read statistics stay right.
/// </summary>
public class Notification : EntityBase
{
    /// <summary>The recipient. Every notification belongs to exactly one person (older rows may have none: they are ignored).</summary>
    public Guid? UserId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public NotificationType Type { get; set; } = NotificationType.System;
    public bool IsRead { get; set; }
    public DateTime? ReadAtUtc { get; set; }

    /// <summary>Who caused it (a team member), or null for notifications the system sends by itself.</summary>
    public Guid? SenderUserId { get; set; }
    public string? SenderName { get; set; }

    /// <summary>What the notification is about, so apps can open it: "Course", "Lesson", "Assignment", "Material", "Class".</summary>
    public string? RelatedEntityType { get; set; }
    public Guid? RelatedEntityId { get; set; }
    /// <summary>The course the related item belongs to (lets apps open a lesson's or assignment's course).</summary>
    public Guid? CourseId { get; set; }

    /// <summary>The announcement (send) this notification is part of, for delivery and read statistics.</summary>
    public Guid? BroadcastId { get; set; }

    /// <summary>
    /// Prevents the same event notifying the same person twice (e.g. "lesson:{id}" when a lesson is
    /// published, unpublished and published again). Unique per recipient.
    /// </summary>
    public string? DedupKey { get; set; }

    /// <summary>Optional extra values for apps (small, non-sensitive).</summary>
    public Dictionary<string, string>? Metadata { get; set; }
}

/// <summary>An announcement a team member sent: one row per send, the copies per student are Notifications with its BroadcastId.</summary>
public class NotificationBroadcast : EntityBase
{
    public Guid SenderUserId { get; set; }
    public string SenderName { get; set; } = string.Empty;
    public UserRole SenderRole { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public NotificationType Type { get; set; } = NotificationType.Announcement;
    public NotificationAudience Audience { get; set; }
    /// <summary>Readable description, e.g. "Students of Capitolo 1".</summary>
    public string AudienceDescription { get; set; } = string.Empty;
    public Guid? CourseId { get; set; }
    public Guid? BatchId { get; set; }
    public UserRole? TargetRole { get; set; }
    public int RecipientCount { get; set; }
    /// <summary>Sent by the client so a double click or a retry does not send the announcement twice.</summary>
    public string? ClientRequestId { get; set; }
}

public class Announcement : EntityBase
{
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public Guid CreatedByUserId { get; set; }
    public bool IsPublished { get; set; } = true;
}

public class SupportTicket : EntityBase
{
    public Guid UserId { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public SupportTicketStatus Status { get; set; } = SupportTicketStatus.Open;
    public string? AdminResponse { get; set; }
}

public class AuditLog : EntityBase
{
    public Guid? ActorUserId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string Resource { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public string? IpAddress { get; set; }
}

public class AiSession : EntityBase
{
    public Guid UserId { get; set; }
    public string Mode { get; set; } = "tutor";
    public string Prompt { get; set; } = string.Empty;
    public string Response { get; set; } = string.Empty;
    public int TokensUsed { get; set; }
}
