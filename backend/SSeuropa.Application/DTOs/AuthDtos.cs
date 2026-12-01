using SSeuropa.Domain.Enums;

namespace SSeuropa.Application.DTOs;

public record RegisterRequest(
    string Email,
    string Password,
    string FirstName,
    string LastName,
    PreferredLanguage PreferredLanguage = PreferredLanguage.English,
    /// <summary>Mobile / WhatsApp number with country code, e.g. "+39 3331234567". Required to sign up.</summary>
    string? PhoneNumber = null);

public record LoginRequest(string Email, string Password, string DeviceId, string DeviceName);

public record VerifyOtpRequest(Guid UserId, string Code, string DeviceId, string DeviceName);

public record DemoLoginRequest(string Email, string DeviceId = "demo-device", string DeviceName = "Demo Browser");

public record AuthResponse(
    string AccessToken,
    string RefreshToken,
    DateTime ExpiresAtUtc,
    UserDto User,
    bool RequiresOtp,
    Guid? PendingUserId,
    string? DemoOtpHint,
    bool IsDemonstrationOnly);

public record UserDto(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    string FullName,
    UserRole Role,
    AccountStatus Status,
    PreferredLanguage PreferredLanguage,
    bool EmailVerified,
    bool MustChangePassword = false,
    string? PhoneNumber = null,
    DateTime? LastLoginAtUtc = null,
    DateTime? CreatedAtUtc = null,
    bool IsDeleted = false,
    bool IsProtectedSuperAdmin = false,
    /// <summary>Team members: effective access per admin module ("None" / "View" / "Full"). Null for students.</summary>
    IReadOnlyDictionary<string, string>? Permissions = null,
    bool HasCustomPermissions = false);

public record ForgotPasswordRequest(string Email);

public record ResetPasswordRequest(string ChallengeId, string Code, string NewPassword);

// ── My profile (signed-in person, own account) ──────────────────────────────

public record UpdateProfileRequest(string FirstName, string? LastName, string? PhoneNumber);

public record ChangeOwnPasswordRequest(string CurrentPassword, string NewPassword);

public record RequestEmailChangeRequest(string NewEmail, string CurrentPassword);

public record ConfirmEmailChangeRequest(Guid ChallengeId, string Code);

public record EmailChangeChallengeDto(Guid ChallengeId, string NewEmail, DateTime ExpiresAtUtc);
