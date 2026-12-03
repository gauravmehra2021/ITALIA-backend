using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SSeuropa.Application.Common;
using SSeuropa.Application.Interfaces;
using SSeuropa.Application.Services;
using SSeuropa.Domain.Exceptions;
using SSeuropa.Infrastructure.External;
using SSeuropa.Infrastructure.WebPush;

namespace SSeuropa.Api.Controllers;

public record EmailTestRequest(string? To);
public record EmailTestResultDto(bool Sent, string Message, double Seconds);
public record EmailCheckDto(
    bool On, string? WhyOff, string? Host, int Port, string? User, string From, bool PasswordSet,
    DateTime? LastSentAtUtc, DateTime? LastFailedAtUtc, string? LastError, IReadOnlyList<EmailAttemptDto> Recent);
public record PushCheckDto(bool On, string? PublicKeyStart, string Subject, IReadOnlyList<WebPushAttemptDto> Recent);
public record SystemCheckDto(EmailCheckDto Email, PushCheckDto Push, DateTime ServerTimeUtc);
public record PushTestResultDto(int Browsers, int Sent, int Failed, IReadOnlyList<string> Problems);

/// <summary>
/// "Is email / are pop-ups working on the live server?" without logging in to the server.
/// The Super Admin sees the settings in use (never the password), the last emails and pop-ups with the
/// real error, and can send a test email. Anyone signed in can send themselves a test pop-up.
/// </summary>
[ApiController]
[Authorize]
[Route("api/system")]
public class SystemController(ICurrentUserService current) : ControllerBase
{
    [HttpGet("checks")]
    [Authorize(Roles = "SuperAdmin")]
    public ActionResult<ApiResponse<SystemCheckDto>> Checks(
        [FromServices] IConfiguration config,
        [FromServices] EmailDiagnostics emails,
        [FromServices] WebPushOptions push,
        [FromServices] WebPushDiagnostics pushes)
    {
        var s = EmailSettings.From(config);
        var email = new EmailCheckDto(s.IsConfigured, s.WhyNotConfigured, s.Host, s.Port, s.User, s.FromAddress, s.PasswordSet,
            emails.LastSentAtUtc, emails.LastFailedAtUtc, emails.LastError, emails.Recent());
        var pushCheck = new PushCheckDto(push.Enabled, push.Enabled ? push.PublicKey![..Math.Min(12, push.PublicKey!.Length)] + "…" : null,
            push.Subject, pushes.Recent());
        return Ok(ApiResponse<SystemCheckDto>.Ok(new SystemCheckDto(email, pushCheck, DateTime.UtcNow)));
    }

    /// <summary>Sends one email right now (not queued) and answers with the mail server's real error, if any.</summary>
    [HttpPost("email-test")]
    [Authorize(Roles = "SuperAdmin")]
    public async Task<ActionResult<ApiResponse<EmailTestResultDto>>> EmailTest(
        EmailTestRequest request,
        [FromServices] IConfiguration config,
        [FromServices] SmtpMailer mailer,
        [FromServices] EmailDiagnostics diagnostics,
        [FromServices] IUserRepository users,
        CancellationToken ct)
    {
        var to = request.To?.Trim();
        if (string.IsNullOrEmpty(to) && current.UserId is { } me)
            to = (await users.GetByIdAsync(me, ct))?.Email;
        to ??= "";
        if (!to.Contains('@') || to.StartsWith('@') || to.EndsWith('@'))
            throw new ValidationDomainException("Enter a valid email address.");

        const string subject = "SS Europa – test email";
        var email = new OutgoingEmail(to, subject,
            $"Hello,\n\nThis is a test email from the SS Europa server, sent {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC.\nIf you can read this, email works.\n\nSS Europa");
        var started = DateTime.UtcNow;
        try
        {
            await mailer.SendAsync(EmailSettings.From(config), email, ct);
            diagnostics.Record(to, subject, EmailDeliveryStatus.Sent, null, 1, email.Id);
            return Ok(ApiResponse<EmailTestResultDto>.Ok(new EmailTestResultDto(true,
                $"Sent to {to}. Check the inbox (and the spam folder).", (DateTime.UtcNow - started).TotalSeconds)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var reason = SmtpMailer.Explain(ex);
            diagnostics.Record(to, subject, EmailDeliveryStatus.Failed, reason, 1, email.Id);
            return Ok(ApiResponse<EmailTestResultDto>.Ok(new EmailTestResultDto(false, reason, (DateTime.UtcNow - started).TotalSeconds)));
        }
    }

    /// <summary>Sends a test pop-up to every browser where the signed-in person turned pop-ups on.</summary>
    [HttpPost("push-test")]
    public async Task<ActionResult<ApiResponse<PushTestResultDto>>> PushTest(
        [FromServices] WebPushOptions options,
        [FromServices] IWebPushSubscriptionRepository subscriptions,
        [FromServices] IWebPushSender sender,
        CancellationToken ct)
    {
        var userId = current.UserId ?? throw new UnauthorizedAccessDomainException();
        if (!options.Enabled)
            return Ok(ApiResponse<PushTestResultDto>.Ok(new PushTestResultDto(0, 0, 0,
                ["Pop-ups are not set up on the server (WebPush keys missing)."])));

        var mine = await subscriptions.GetByUsersAsync([userId], ct);
        if (mine.Count == 0)
            return Ok(ApiResponse<PushTestResultDto>.Ok(new PushTestResultDto(0, 0, 0,
                ["No browser has pop-ups turned on for this account yet. Turn them on first."])));

        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            id = $"test-{Guid.NewGuid():N}",
            title = "Test pop-up",
            body = "Pop-ups work on this device. You will see new classes, lessons and messages like this.",
            type = "System",
            createdAtUtc = DateTime.UtcNow,
        }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        int sent = 0, failed = 0;
        var problems = new List<string>();
        foreach (var s in mine)
        {
            switch (await sender.SendAsync(s, payload, ct))
            {
                case WebPushResult.Sent: sent++; await subscriptions.MarkSuccessAsync(s.Endpoint, ct); break;
                case WebPushResult.Gone:
                    failed++;
                    await subscriptions.DeleteByEndpointAsync(s.Endpoint, ct);
                    problems.Add("One browser no longer accepts pop-ups and was removed. Turn pop-ups on again there.");
                    break;
                default: failed++; problems.Add("One browser could not be reached. The Super Admin's System check shows why."); break;
            }
        }
        return Ok(ApiResponse<PushTestResultDto>.Ok(new PushTestResultDto(mine.Count, sent, failed, problems.Distinct().ToList())));
    }
}
