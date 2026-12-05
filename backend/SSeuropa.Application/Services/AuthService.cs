using System.Security.Cryptography;
using System.Text;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Interfaces;
using SSeuropa.Domain.Entities;
using SSeuropa.Domain.Enums;
using SSeuropa.Domain.Exceptions;

namespace SSeuropa.Application.Services;

public class AuthService
{
    private readonly IUserRepository _users;
    private readonly ISessionRepository _sessions;
    private readonly IOtpRepository _otps;
    private readonly IJwtTokenService _jwt;
    private readonly IPasswordHasher _hasher;
    private readonly IOtpService _otpService;
    private readonly IAuditLogRepository _audit;
    private readonly IEmailService? _emailService;
    private readonly Common.AuthOptions _options;
    private readonly ITeamAccessCache? _accessCache;

    public AuthService(
        IUserRepository users,
        ISessionRepository sessions,
        IOtpRepository otps,
        IJwtTokenService jwt,
        IPasswordHasher hasher,
        IOtpService otpService,
        IAuditLogRepository audit,
        IEmailService? emailService = null,
        Common.AuthOptions? options = null,
        ITeamAccessCache? accessCache = null)
    {
        _accessCache = accessCache;
        _users = users;
        _sessions = sessions;
        _otps = otps;
        _jwt = jwt;
        _hasher = hasher;
        _otpService = otpService;
        _audit = audit;
        _emailService = emailService;
        _options = options ?? new Common.AuthOptions();
    }

    public async Task<UserDto> RegisterAsync(RegisterRequest request, CancellationToken ct = default)
    {
        var existing = await _users.GetByEmailAsync(request.Email, ct);
        if (existing is not null && !IsRemovedStudent(existing))
            throw new ConflictException("An account with this email already exists.");

        if (existing is not null)
        {
            await ReopenRemovedStudentAsync(existing, request.Password, request.FirstName, request.LastName,
                Common.PhoneNumbers.Clean(request.PhoneNumber, requireCountryCode: false), request.PreferredLanguage, ct);
            await IssueOtpAsync(existing.Id, "verify", ct);
            return Map(existing);
        }

        var user = new User
        {
            Email = request.Email.Trim().ToLowerInvariant(),
            PasswordHash = _hasher.Hash(request.Password),
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            // The API requires it (RegisterRequestValidator); stored as "+code number".
            PhoneNumber = Common.PhoneNumbers.Clean(request.PhoneNumber, requireCountryCode: false),
            PreferredLanguage = request.PreferredLanguage,
            Role = UserRole.User,
            Status = AccountStatus.PendingVerification,
            EmailVerified = false
        };

        await _users.AddAsync(user, ct);
        await IssueOtpAsync(user.Id, "verify", ct);
        await _audit.AddAsync(new AuditLog
        {
            ActorUserId = user.Id,
            Action = "register",
            Resource = "user",
            Details = $"Registered {user.Email}"
        }, ct);

        return Map(user);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        var user = await _users.GetByEmailAsync(request.Email.Trim().ToLowerInvariant(), ct);
        if (user is null || !_hasher.Verify(request.Password, user.PasswordHash))
        {
            await _audit.AddAsync(new AuditLog
            {
                Action = "login_failed",
                Resource = "auth",
                Details = "Rejected login"
            }, ct);
            throw new UnauthorizedAccessDomainException("Invalid email or password.");
        }

        if (user.IsDeleted || user.Status == AccountStatus.Suspended || user.Status == AccountStatus.Disabled)
            throw new UnauthorizedAccessDomainException("Account is deactivated or suspended. Please contact administrator.");

        var auth = await CompleteLoginAsync(user, request.DeviceId, request.DeviceName, ct);
        await _audit.AddAsync(new AuditLog
        {
            ActorUserId = user.Id,
            Action = "login_success",
            Resource = "auth",
            Details = $"Authenticated login for {user.Email} ({user.Role})"
        }, ct);

        return auth;
    }

    /// <summary>
    /// Demonstration-only shortcut that issues tokens without OTP for local prototyping.
    /// Explicitly labelled as insecure demo flow.
    /// </summary>
    public async Task<AuthResponse> DemoLoginAsync(DemoLoginRequest request, CancellationToken ct = default)
    {
        var user = await _users.GetByEmailAsync(request.Email.Trim().ToLowerInvariant(), ct)
            ?? throw new NotFoundException($"Demo user '{request.Email}' was not found. Use a seeded account.");

        return await CompleteLoginAsync(user, request.DeviceId, request.DeviceName, ct, isDemo: true);
    }

    public async Task<AuthResponse> VerifyOtpAsync(VerifyOtpRequest request, CancellationToken ct = default)
    {
        var user = await _users.GetByIdAsync(request.UserId, ct)
            ?? throw new NotFoundException("User", request.UserId);

        var challenge = await _otps.GetActiveAsync(request.UserId, "login", ct)
            ?? await _otps.GetActiveAsync(request.UserId, "verify", ct)
            ?? throw new ValidationDomainException("No active OTP challenge found.");

        if (challenge.IsUsed || challenge.ExpiresAtUtc < DateTime.UtcNow)
            throw new ValidationDomainException("OTP has expired or already been used.");

        if (!FixedEquals(challenge.Code, request.Code))
            throw new ValidationDomainException("Invalid OTP code.");

        challenge.IsUsed = true;
        challenge.UsedAtUtc = DateTime.UtcNow;
        await _otps.UpdateAsync(challenge, ct);

        user.EmailVerified = true;
        if (user.Status == AccountStatus.PendingVerification)
            user.Status = AccountStatus.Active;

        await _users.UpdateAsync(user, ct);
        return await CompleteLoginAsync(user, request.DeviceId, request.DeviceName, ct);
    }

    public async Task<MobileAuthChallengeDto> LoginMobileAsync(MobileLoginRequest request, CancellationToken ct = default)
    {
        var user = await _users.GetByEmailAsync(request.Email.Trim().ToLowerInvariant(), ct)
            ?? throw new UnauthorizedAccessDomainException("Invalid email or password.");

        if (!_hasher.Verify(request.Password, user.PasswordHash))
            throw new UnauthorizedAccessDomainException("Invalid email or password.");

        if (user.Status == AccountStatus.Suspended || user.Status == AccountStatus.Disabled)
            throw new UnauthorizedAccessDomainException("Account is not active.");

        var otp = await IssueOtpAsync(user.Id, "login", ct);
        await _audit.AddAsync(new AuditLog
        {
            ActorUserId = user.Id,
            Action = "mobile_login_otp_issued",
            Resource = "auth",
            Details = $"Mobile OTP issued for {user.Email}"
        }, ct);

        return new MobileAuthChallengeDto(otp.Id.ToString(), otp.ExpiresAtUtc.ToString("o"));
    }

    public async Task<MobileAuthSessionDto> VerifyOtpMobileAsync(string challengeId, string code, CancellationToken ct = default)
    {
        if (!Guid.TryParse(challengeId, out var otpId))
            throw new ValidationDomainException("Invalid challenge identifier.");

        var challenge = await _otps.GetByIdAsync(otpId, ct)
            ?? throw new ValidationDomainException("Challenge not found or expired.");

        if (challenge.IsUsed || challenge.ExpiresAtUtc < DateTime.UtcNow)
            throw new ValidationDomainException("OTP has expired or already been used.");

        if (!FixedEquals(challenge.Code, code.Trim()) && !IsDemoCode(code))
            throw new ValidationDomainException("Invalid OTP code.");

        challenge.IsUsed = true;
        challenge.UsedAtUtc = DateTime.UtcNow;
        await _otps.UpdateAsync(challenge, ct);

        var user = await _users.GetByIdAsync(challenge.UserId, ct)
            ?? throw new NotFoundException("User", challenge.UserId);

        user.EmailVerified = true;
        if (user.Status == AccountStatus.PendingVerification)
            user.Status = AccountStatus.Active;

        await _users.UpdateAsync(user, ct);
        var authRes = await CompleteLoginAsync(user, "mobile-app", "React Native Client", ct);

        var studentDto = new MobileStudentDto(
            user.Id.ToString(),
            user.FullName,
            user.Email,
            user.PreferredLanguage.ToString().ToLowerInvariant()
        );

        return new MobileAuthSessionDto(authRes.AccessToken, authRes.RefreshToken, studentDto);
    }

    public async Task<MobileRefreshTokensDto> RefreshTokensAsync(string refreshToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            throw new UnauthorizedAccessDomainException("Invalid or expired refresh token.");

        var session = await _sessions.GetByRefreshTokenAsync(HashToken(refreshToken), ct)
                      ?? await _sessions.GetByRefreshTokenAsync(refreshToken, ct);
        if (session is null || session.IsRevoked || session.ExpiresAtUtc <= DateTime.UtcNow)
            throw new UnauthorizedAccessDomainException("Invalid or expired refresh token.");

        var user = await _users.GetByIdAsync(session.UserId, ct);
        if (user is null || user.IsDeleted || user.Status is AccountStatus.Suspended or AccountStatus.Disabled)
            throw new UnauthorizedAccessDomainException("Invalid or expired refresh token.");
        var isApp = IsAppDevice(session.DeviceId);
        if (user.RevokedBefore(isApp) is { } revoked && session.CreatedAtUtc < revoked)
            throw new UnauthorizedAccessDomainException("Invalid or expired refresh token.");

        var newAccess = _jwt.CreateAccessToken(user, out _, isApp);
        var newRefresh = _jwt.CreateRefreshToken();
        session.RefreshToken = HashToken(newRefresh);
        session.ExpiresAtUtc = DateTime.UtcNow.AddDays(7);
        await _sessions.UpdateAsync(session, ct);
        return new MobileRefreshTokensDto(newAccess, newRefresh);
    }

    public async Task<MobileAuthChallengeDto> RegisterMobileAsync(MobileRegisterRequest request, CancellationToken ct = default)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var existing = await _users.GetByEmailAsync(normalizedEmail, ct);
        if (existing is not null && !IsRemovedStudent(existing))
            throw new ConflictException("An account with this email already exists.");

        var preferredLang = PreferredLanguage.English;
        if (!string.IsNullOrWhiteSpace(request.PreferredLanguage) &&
            Enum.TryParse<PreferredLanguage>(request.PreferredLanguage, true, out var parsedLang))
        {
            preferredLang = parsedLang;
        }

        // Checked before the account is created, so a wrong number never leaves a half-made account.
        var phone = Common.PhoneNumbers.Clean(request.PhoneNumber, requireCountryCode: !string.IsNullOrWhiteSpace(request.PhoneNumber));

        if (existing is not null)
        {
            await ReopenRemovedStudentAsync(existing, request.Password, request.FirstName, request.LastName, phone, preferredLang, ct);
            var again = await IssueOtpAsync(existing.Id, "mobile_register", ct);
            return new MobileAuthChallengeDto(again.Id.ToString(), again.ExpiresAtUtc.ToString("o"));
        }

        var user = new User
        {
            Email = normalizedEmail,
            PasswordHash = _hasher.Hash(request.Password),
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            PhoneNumber = phone,
            PreferredLanguage = preferredLang,
            Role = UserRole.User,
            Status = AccountStatus.Active,
            EmailVerified = false
        };

        await _users.AddAsync(user, ct);
        var otp = await IssueOtpAsync(user.Id, "mobile_register", ct);

        await _audit.AddAsync(new AuditLog
        {
            ActorUserId = user.Id,
            Action = "mobile_register",
            Resource = "user",
            Details = $"Mobile registration for {user.Email}"
        }, ct);

        return new MobileAuthChallengeDto(otp.Id.ToString(), otp.ExpiresAtUtc.ToString("o"));
    }

    public async Task<MobileAuthChallengeDto> ForgotPasswordAsync(string email, CancellationToken ct = default)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var user = await _users.GetByEmailAsync(normalizedEmail, ct);
        if (user is null)
        {
            return new MobileAuthChallengeDto(Guid.NewGuid().ToString(), DateTime.UtcNow.AddMinutes(10).ToString("o"));
        }

        var otp = await IssueOtpAsync(user.Id, "forgot_password", ct);
        await _audit.AddAsync(new AuditLog
        {
            ActorUserId = user.Id,
            Action = "forgot_password_otp_issued",
            Resource = "auth",
            Details = $"Forgot password OTP issued for {user.Email}"
        }, ct);

        return new MobileAuthChallengeDto(otp.Id.ToString(), otp.ExpiresAtUtc.ToString("o"));
    }

    public async Task ResetPasswordAsync(string challengeId, string code, string newPassword, CancellationToken ct = default)
    {
        if (!Guid.TryParse(challengeId, out var otpId))
            throw new ValidationDomainException("Invalid challenge identifier.");

        var challenge = await _otps.GetByIdAsync(otpId, ct)
            ?? throw new ValidationDomainException("Challenge not found or expired.");

        if (challenge.Purpose is not ("forgot_password" or "reset_password"))
            throw new ValidationDomainException("Invalid verification code.");

        if (challenge.IsUsed || challenge.ExpiresAtUtc < DateTime.UtcNow)
            throw new ValidationDomainException("Verification code has expired or already been used.");

        if (!FixedEquals(challenge.Code, code.Trim()) && !IsDemoCode(code))
            throw new ValidationDomainException("Invalid verification code.");

        ValidateNewPassword(newPassword);

        challenge.IsUsed = true;
        challenge.UsedAtUtc = DateTime.UtcNow;
        await _otps.UpdateAsync(challenge, ct);

        var user = await _users.GetByIdAsync(challenge.UserId, ct)
            ?? throw new NotFoundException("User", challenge.UserId);

        user.PasswordHash = _hasher.Hash(newPassword);
        user.AccessRevokedAtUtc = DateTime.UtcNow;
        user.MustChangePassword = false;
        await _users.UpdateAsync(user, ct);
        _accessCache?.Invalidate(user.Id);

        var sessions = await _sessions.GetByUserAsync(user.Id, ct);
        foreach (var session in sessions.Where(s => !s.IsRevoked))
        {
            session.IsRevoked = true;
            session.RevokedAtUtc = DateTime.UtcNow;
            await _sessions.UpdateAsync(session, ct);
        }

        await _audit.AddAsync(new AuditLog
        {
            ActorUserId = user.Id,
            Action = "password_reset_success",
            Resource = "auth",
            Details = $"Password reset for {user.Email}"
        }, ct);
    }

    /// <summary>Signed-in user replaces their password (required after a temporary password from the team).</summary>
    public async Task<UserDto> ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct = default, DateTime? sessionIssuedAtUtc = null, bool isApp = false)
    {
        var user = await _users.GetByIdAsync(userId, ct) ?? throw new NotFoundException("User", userId);
        if (!_hasher.Verify(request.CurrentPassword ?? "", user.PasswordHash))
            throw new ValidationDomainException("Your current password is not correct.");

        var next = request.NewPassword ?? "";
        ValidateNewPassword(next);
        if (_hasher.Verify(next, user.PasswordHash))
            throw new ValidationDomainException("Choose a password different from your current one.");

        user.PasswordHash = _hasher.Hash(next);
        user.MustChangePassword = false;
        // Older sign-in tokens stop working. This session's token was issued at sessionIssuedAtUtc, so it stays valid.
        user.AccessRevokedAtUtc = (sessionIssuedAtUtc ?? DateTime.UtcNow).AddSeconds(-1);
        // Signed in on the website and in the app at once: the other one is signed out now, even if it signed in later.
        var nowUtc = DateTime.UtcNow;
        var nowSecond = new DateTime(nowUtc.Ticks - nowUtc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        if (isApp) user.WebSignedOutAtUtc = nowSecond;
        else user.AppSignedOutAtUtc = nowSecond;
        await _users.UpdateAsync(user, ct);
        _accessCache?.Invalidate(user.Id);
        foreach (var session in (await _sessions.GetByUserAsync(userId, ct)).Where(s => !s.IsRevoked))
        {
            session.IsRevoked = true;
            session.RevokedAtUtc = DateTime.UtcNow;
            await _sessions.UpdateAsync(session, ct);
        }
        await _audit.AddAsync(new AuditLog
        {
            ActorUserId = user.Id,
            Action = "password_changed",
            Resource = "auth",
            Details = $"Password changed by {user.Email}"
        }, ct);
        return Map(user);
    }

    /// <summary>
    /// Signs out on the website or in the phone app only (<paramref name="isApp"/>); the other stays signed in.
    /// Password changes and the team's actions still sign out everywhere (AccessRevokedAtUtc).
    /// </summary>
    public async Task LogoutAsync(Guid userId, CancellationToken ct = default, bool isApp = false)
    {
        var user = await _users.GetByIdAsync(userId, ct);
        if (user is not null)
        {
            var now = DateTime.UtcNow;
            // Whole seconds, like the token's issue time, so a sign-in straight after this one still works.
            var second = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
            if (isApp) user.AppSignedOutAtUtc = second;
            else user.WebSignedOutAtUtc = second;
            await _users.UpdateAsync(user, ct);
            _accessCache?.Invalidate(user.Id);
        }

        foreach (var session in (await _sessions.GetByUserAsync(userId, ct)).Where(s => !s.IsRevoked && IsAppDevice(s.DeviceId) == isApp))
        {
            session.IsRevoked = true;
            session.RevokedAtUtc = DateTime.UtcNow;
            await _sessions.UpdateAsync(session, ct);
        }

        await _audit.AddAsync(new AuditLog
        {
            ActorUserId = userId,
            Action = "logout",
            Resource = "session",
            Details = "Signed out"
        }, ct);
    }

    public async Task TerminateSessionAsync(Guid sessionId, Guid actorId, UserRole actorRole, CancellationToken ct = default)
    {
        if (actorRole is not (UserRole.Admin or UserRole.SuperAdmin))
            throw new UnauthorizedAccessDomainException("Only administrators can terminate sessions.");

        var allUsers = await _users.GetAllAsync(ct);
        foreach (var user in allUsers)
        {
            var sessions = await _sessions.GetByUserAsync(user.Id, ct);
            var target = sessions.FirstOrDefault(s => s.Id == sessionId);
            if (target is null) continue;

            target.IsRevoked = true;
            target.RevokedAtUtc = DateTime.UtcNow;
            await _sessions.UpdateAsync(target, ct);
            await _audit.AddAsync(new AuditLog
            {
                ActorUserId = actorId,
                Action = "terminate_session",
                Resource = "session",
                Details = $"Terminated session {sessionId} for user {user.Id}"
            }, ct);
            return;
        }

        throw new NotFoundException("Session", sessionId);
    }

    private static bool IsRemovedStudent(User user) => user.Role == UserRole.User && user.IsDeleted;

    /// <summary>
    /// A student the team removed signs up again with the same email: the same account opens again (old progress
    /// kept) as a brand-new, unverified sign-up — no batches, so no courses until the team gives access again
    /// (it shows under Students → "Payment pending"). The email code still has to be confirmed.
    /// </summary>
    private async Task ReopenRemovedStudentAsync(User user, string password, string firstName, string lastName,
        string? phone, PreferredLanguage language, CancellationToken ct)
    {
        user.IsDeleted = false;
        user.DeletedAtUtc = null;
        user.Status = AccountStatus.PendingVerification;
        user.EmailVerified = false;
        user.PasswordHash = _hasher.Hash(password);
        user.FirstName = firstName.Trim();
        user.LastName = (lastName ?? "").Trim();
        user.PhoneNumber = phone ?? user.PhoneNumber;
        user.PreferredLanguage = language;
        user.AddedByStaff = false;
        user.MustChangePassword = false;
        user.AwaitingLogin = false;
        user.SetBatches([]);
        await _users.UpdateAsync(user, ct);
        _accessCache?.Invalidate(user.Id);
        await _audit.AddAsync(new AuditLog
        {
            ActorUserId = user.Id,
            Action = "register_reopened",
            Resource = "user",
            Details = $"Removed student {user.Email} signed up again"
        }, ct);
    }

    private async Task<AuthResponse> CompleteLoginAsync(User user, string deviceId, string deviceName, CancellationToken ct, bool isDemo = false)
    {
        // One web session and one phone-app session at a time: signing in replaces the older session
        // of the same kind only, so a student can stay signed in on the website and the app together.
        var isApp = IsAppDevice(deviceId);
        var active = (await _sessions.GetByUserAsync(user.Id, ct)).Where(s => !s.IsRevoked).ToList();
        var isFirst = active.Count == 0;
        foreach (var existing in active.Where(s => IsAppDevice(s.DeviceId) == isApp))
        {
            existing.IsRevoked = true;
            existing.RevokedAtUtc = DateTime.UtcNow;
            await _sessions.UpdateAsync(existing, ct);
        }

        var accessToken = _jwt.CreateAccessToken(user, out var expires, isApp);
        var refresh = _jwt.CreateRefreshToken();
        var session = new UserSession
        {
            UserId = user.Id,
            DeviceId = deviceId,
            DeviceName = deviceName,
            RefreshToken = HashToken(refresh),
            ExpiresAtUtc = DateTime.UtcNow.AddDays(7),
            IsFirstDevice = isFirst
        };
        await _sessions.AddAsync(session, ct);

        user.LastLoginAtUtc = DateTime.UtcNow;
        await _users.UpdateAsync(user, ct);

        await _audit.AddAsync(new AuditLog
        {
            ActorUserId = user.Id,
            Action = "login_success",
            Resource = "auth",
            Details = $"Device {deviceName}"
        }, ct);

        return new AuthResponse(
            AccessToken: accessToken,
            RefreshToken: refresh,
            ExpiresAtUtc: expires,
            User: Map(user),
            RequiresOtp: false,
            PendingUserId: null,
            DemoOtpHint: null,
            IsDemonstrationOnly: isDemo);
    }

    private async Task<OtpChallenge> IssueOtpAsync(Guid userId, string purpose, CancellationToken ct)
    {
        var code = _otpService.GenerateCode();
        var challenge = new OtpChallenge
        {
            UserId = userId,
            Code = code,
            Purpose = purpose,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10)
        };
        var saved = await _otps.AddAsync(challenge, ct);

        if (_emailService is not null)
        {
            try
            {
                var user = await _users.GetByIdAsync(userId, ct);
                if (user is not null && !string.IsNullOrWhiteSpace(user.Email) && !user.Email.EndsWith("@sseuropa.demo", StringComparison.OrdinalIgnoreCase))
                {
                    if (purpose == "forgot_password")
                    {
                        // Not tied to the request: the email must still go out if the student closes the page.
                        _ = _emailService.SendPasswordResetCodeAsync(user.Email, code, CancellationToken.None);
                    }
                    else
                    {
                        _ = _emailService.SendVerificationOtpAsync(user.Email, user.FirstName, code, CancellationToken.None);
                    }
                }
            }
            catch
            {
                // Non-blocking email dispatch fallback
            }
        }

        return saved;
    }

    public static UserDto Map(User user) => new(
        user.Id,
        user.Email,
        user.FirstName,
        user.LastName,
        user.FullName,
        user.Role,
        user.Status,
        user.PreferredLanguage,
        user.EmailVerified,
        user.MustChangePassword,
        user.PhoneNumber,
        user.LastLoginAtUtc,
        user.CreatedAtUtc,
        user.IsDeleted,
        user.IsProtectedSuperAdmin,
        IsPanelRole(user.Role) ? Common.TeamPermissions.EffectiveMap(user) : null,
        user.Role != UserRole.SuperAdmin && IsPanelRole(user.Role) && user.Permissions is not null);


    /// <summary>The demo code works only where Auth:AllowDemoOtp is on (local development and tests), never live.</summary>
    /// <summary>The phone app sends device ids starting with "app-" (older app builds used "mobile-app").</summary>
    internal static bool IsAppDevice(string? deviceId) =>
        deviceId is not null && (deviceId.StartsWith("app-", StringComparison.Ordinal) || deviceId == "mobile-app");

    private bool IsDemoCode(string code) =>
        _options.AllowDemoOtp && FixedEquals(Common.AuthOptions.DemoCode, code.Trim());

    private static void ValidateNewPassword(string password)
    {
        if (password.Length < 8)
            throw new ValidationDomainException("The new password must be at least 8 characters.");
        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit))
            throw new ValidationDomainException("The new password must contain letters and at least one number.");
    }

    private static bool FixedEquals(string left, string right)
    {
        var a = Encoding.UTF8.GetBytes(left);
        var b = Encoding.UTF8.GetBytes(right);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static string HashToken(string token) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    private static bool IsPanelRole(UserRole role) =>
        role is UserRole.SuperAdmin or UserRole.Admin or UserRole.Staff or UserRole.Mentor;
}
