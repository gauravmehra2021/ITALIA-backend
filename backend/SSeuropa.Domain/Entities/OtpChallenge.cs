using SSeuropa.Domain.Common;

namespace SSeuropa.Domain.Entities;

public class OtpChallenge : EntityBase
{
    public Guid UserId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Purpose { get; set; } = "login";
    public DateTime ExpiresAtUtc { get; set; }
    public bool IsUsed { get; set; }
    public DateTime? UsedAtUtc { get; set; }
    /// <summary>Extra data for the step the code confirms (e.g. the new email for an email change).</summary>
    public string? Payload { get; set; }
    /// <summary>Wrong codes entered so far; the code stops working after too many.</summary>
    public int FailedAttempts { get; set; }
}
