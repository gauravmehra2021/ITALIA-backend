using SSeuropa.Domain.Common;

namespace SSeuropa.Domain.Entities;

/// <summary>
/// One browser that agreed to show SS Europa notifications as system pop-ups (Web Push).
/// The endpoint is unique: if another person signs in on the same browser, the row moves to them,
/// so a shared computer never shows the previous student's notifications.
/// </summary>
public class WebPushSubscription : EntityBase
{
    public Guid UserId { get; set; }
    /// <summary>The push service URL the browser gave us (Google, Mozilla, Microsoft or Apple).</summary>
    public string Endpoint { get; set; } = string.Empty;
    public string P256dh { get; set; } = string.Empty;
    public string Auth { get; set; } = string.Empty;
    /// <summary>Short browser description, only to help with support ("Chrome on Windows").</summary>
    public string? UserAgent { get; set; }
    public DateTime? LastSuccessAtUtc { get; set; }
}
