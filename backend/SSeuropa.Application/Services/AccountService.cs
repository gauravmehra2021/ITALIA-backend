using System.Text.RegularExpressions;
using SSeuropa.Application.Common;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Interfaces;
using SSeuropa.Domain.Entities;
using SSeuropa.Domain.Exceptions;

namespace SSeuropa.Application.Services;

/// <summary>
/// "My profile": a signed-in person changes their own name, phone, password and login email.
///
/// Safety rules:
///   • Password and email changes ask for the current password (an unlocked laptop is not enough).
///   • A new email must be confirmed with a code sent to that new address (no typo can lock anyone out),
///     and the old address gets a notice. Codes last 10 minutes and stop working after 5 wrong tries.
///   • After a password or email change the account is signed out everywhere, including this browser,
///     so the person signs in again with the new details.
/// </summary>
public class AccountService(
    IUserRepository users,
    ISessionRepository sessions,
    IOtpRepository otps,
    IPasswordHasher hasher,
    IOtpService otpService,
    IAuditLogRepository audit,
    IEmailService email,
    ICurrentUserService current,
    ITeamAccessCache accessCache,
    AuthOptions? options = null)
{
    public const string EmailChangePurpose = "change_email";
    private const int MaxCodeAttempts = 5;
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ResendWait = TimeSpan.FromSeconds(60);
    private static readonly Regex EmailPattern = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled);
    private readonly AuthOptions _options = options ?? new AuthOptions();

    public async Task<UserDto> GetAsync(CancellationToken ct = default) => AuthService.Map(await MeAsync(ct));

    public async Task<UserDto> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken ct = default)
    {
        var user = await MeAsync(ct);
        var first = Required(request.FirstName, "First name");
        var last = (request.LastName ?? "").Trim();
        if (last.Length > 60) throw new ValidationDomainException("Last name is too long.");
        var phone = CleanPhone(request.PhoneNumber);

        if (user.FirstName == first && user.LastName == last && (user.PhoneNumber ?? "") == (phone ?? ""))
            return AuthService.Map(user);

        user.FirstName = first;
        user.LastName = last;
        user.PhoneNumber = phone;
        user.UpdatedAtUtc = DateTime.UtcNow;
        await users.UpdateAsync(user, ct);
        accessCache.Invalidate(user.Id);
        await LogAsync(user, "profile_updated", "Updated own name / phone", ct);
        return AuthService.Map(user);
    }

    public async Task ChangePasswordAsync(ChangeOwnPasswordRequest request, CancellationToken ct = default)
    {
        var user = await MeAsync(ct);
        EnsureCurrentPassword(user, request.CurrentPassword);

        var next = request.NewPassword ?? "";
        if (next.Length < 8)
            throw new ValidationDomainException("The new password must be at least 8 characters.");
        if (!next.Any(char.IsLetter) || !next.Any(char.IsDigit))
            throw new ValidationDomainException("The new password must contain letters and at least one number.");
        if (hasher.Verify(next, user.PasswordHash))
            throw new ValidationDomainException("The new password must be different from the current one.");

        user.PasswordHash = hasher.Hash(next);
        user.MustChangePassword = false;
        user.UpdatedAtUtc = DateTime.UtcNow;
        await SignOutEverywhereAsync(user, ct);
        await LogAsync(user, "password_changed", "Changed own password from My profile; signed out everywhere", ct);

        Notify(user.Email, user.FullName, "Your password was changed",
            $"The password of your SS Europa account ({user.Email}) was changed on {Stamp()}. You were signed out on every device.");
    }

    /// <summary>Step 1: check the password and send a code to the new address.</summary>
    public async Task<EmailChangeChallengeDto> RequestEmailChangeAsync(RequestEmailChangeRequest request, CancellationToken ct = default)
    {
        var user = await MeAsync(ct);
        EnsureCurrentPassword(user, request.CurrentPassword);

        var newEmail = NormalizeEmail(request.NewEmail);
        if (string.Equals(newEmail, user.Email, StringComparison.OrdinalIgnoreCase))
            throw new ValidationDomainException("That is already your login email.");
        if (await users.GetByEmailAsync(newEmail, ct) is { } other && other.Id != user.Id)
            throw new ConflictException("Another account already uses this email.");

        if (await otps.GetActiveAsync(user.Id, EmailChangePurpose, ct) is { } recent)
        {
            if (DateTime.UtcNow - recent.CreatedAtUtc < ResendWait)
                throw new ValidationDomainException("A code was just sent. Please wait a minute before asking for a new one.");
            recent.IsUsed = true; // only the newest code works
            recent.UsedAtUtc = DateTime.UtcNow;
            await otps.UpdateAsync(recent, ct);
        }

        var challenge = await otps.AddAsync(new OtpChallenge
        {
            UserId = user.Id,
            Code = otpService.GenerateCode(),
            Purpose = EmailChangePurpose,
            Payload = newEmail,
            ExpiresAtUtc = DateTime.UtcNow.Add(CodeLifetime)
        }, ct);

        await email.SendEmailChangeCodeAsync(newEmail, user.FirstName, challenge.Code, ct);
        await LogAsync(user, "email_change_requested", $"Asked to change login email to {newEmail} (code sent to the new address)", ct);
        return new EmailChangeChallengeDto(challenge.Id, newEmail, challenge.ExpiresAtUtc);
    }

    /// <summary>Step 2: the code from the new address changes the login email.</summary>
    public async Task<UserDto> ConfirmEmailChangeAsync(ConfirmEmailChangeRequest request, CancellationToken ct = default)
    {
        var user = await MeAsync(ct);
        var challenge = await otps.GetByIdAsync(request.ChallengeId, ct);
        if (challenge is null || challenge.UserId != user.Id || challenge.Purpose != EmailChangePurpose || string.IsNullOrWhiteSpace(challenge.Payload))
            throw new ValidationDomainException("This code is not valid. Ask for a new one.");
        if (challenge.IsUsed || challenge.ExpiresAtUtc < DateTime.UtcNow)
            throw new ValidationDomainException("This code has expired. Ask for a new one.");

        var code = (request.Code ?? "").Trim();
        var matches = string.Equals(challenge.Code, code, StringComparison.Ordinal)
                      || (_options.AllowDemoOtp && code == AuthOptions.DemoCode);
        if (!matches)
        {
            challenge.FailedAttempts++;
            if (challenge.FailedAttempts >= MaxCodeAttempts)
            {
                challenge.IsUsed = true;
                challenge.UsedAtUtc = DateTime.UtcNow;
            }
            await otps.UpdateAsync(challenge, ct);
            var left = MaxCodeAttempts - challenge.FailedAttempts;
            throw new ValidationDomainException(left > 0
                ? $"Wrong code. {left} tr{(left == 1 ? "y" : "ies")} left."
                : "Too many wrong codes. Ask for a new one.");
        }

        var newEmail = challenge.Payload!;
        if (await users.GetByEmailAsync(newEmail, ct) is { } other && other.Id != user.Id)
            throw new ConflictException("Another account started using this email meanwhile. Choose a different one.");

        challenge.IsUsed = true;
        challenge.UsedAtUtc = DateTime.UtcNow;
        await otps.UpdateAsync(challenge, ct);

        var oldEmail = user.Email;
        user.Email = newEmail;
        user.EmailVerified = true;
        user.UpdatedAtUtc = DateTime.UtcNow;
        await SignOutEverywhereAsync(user, ct);
        await LogAsync(user, "email_changed", $"Login email changed from {oldEmail} to {newEmail}; signed out everywhere", ct);

        Notify(oldEmail, user.FullName, "Your login email was changed",
            $"The login email of your SS Europa account was changed on {Stamp()} from {oldEmail} to {newEmail}. From now on, sign in with {newEmail}.");
        Notify(newEmail, user.FullName, "This is now your login email",
            $"Your SS Europa account now signs in with {newEmail} (changed on {Stamp()}).");

        return AuthService.Map(user);
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private async Task<User> MeAsync(CancellationToken ct)
    {
        if (current.UserId is not { } id) throw new UnauthorizedAccessDomainException("Please sign in.");
        var user = await users.GetByIdAsync(id, ct);
        if (user is null || user.IsDeleted) throw new UnauthorizedAccessDomainException("Please sign in.");
        return user;
    }

    private void EnsureCurrentPassword(User user, string? password)
    {
        if (string.IsNullOrEmpty(password) || !hasher.Verify(password, user.PasswordHash))
            throw new ValidationDomainException("Your current password is not correct.");
    }

    /// <summary>Saves the user and refuses every sign-in token issued before now (this browser included).</summary>
    private async Task SignOutEverywhereAsync(User user, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        user.AccessRevokedAtUtc = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        await users.UpdateAsync(user, ct);
        foreach (var session in await sessions.GetByUserAsync(user.Id, ct))
        {
            if (session.IsRevoked) continue;
            session.IsRevoked = true;
            session.RevokedAtUtc = now;
            await sessions.UpdateAsync(session, ct);
        }
        accessCache.Invalidate(user.Id);
    }

    /// <summary>Security notices go out in the background: the change is already saved, a slow mail server must not hold it up.</summary>
    private void Notify(string to, string name, string subject, string message) =>
        _ = email.SendAccountNoticeAsync(to, name, subject, message, CancellationToken.None);

    private static string Stamp() => DateTime.UtcNow.ToString("d MMM yyyy, HH:mm") + " UTC";

    private Task LogAsync(User user, string action, string details, CancellationToken ct) =>
        audit.AddAsync(new AuditLog { ActorUserId = user.Id, Action = action, Resource = "account", Details = details }, ct);

    private static string NormalizeEmail(string? value)
    {
        var normalized = (value ?? "").Trim().ToLowerInvariant();
        if (normalized.Length == 0) throw new ValidationDomainException("Enter the new email address.");
        if (normalized.Length > 120 || !EmailPattern.IsMatch(normalized)) throw new ValidationDomainException("Please enter a valid email address.");
        return normalized;
    }

    private static string Required(string? value, string label)
    {
        var trimmed = (value ?? "").Trim();
        if (trimmed.Length == 0) throw new ValidationDomainException($"{label} is required.");
        if (trimmed.Length > 60) throw new ValidationDomainException($"{label} is too long.");
        return trimmed;
    }

    private static string? CleanPhone(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        if (trimmed.Length > 25 || !Regex.IsMatch(trimmed, @"^[+\d][\d\s\-()]{5,}$"))
            throw new ValidationDomainException("Please enter a valid phone number (digits, spaces, + - ( ) only).");
        return trimmed;
    }
}
