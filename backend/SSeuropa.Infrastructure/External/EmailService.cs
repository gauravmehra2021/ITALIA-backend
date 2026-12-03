using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SSeuropa.Application.Interfaces;

namespace SSeuropa.Infrastructure.External;

public class EmailService : IEmailService
{
    private readonly IConfiguration _config;
    private readonly ILogger<EmailService> _logger;
    private readonly EmailOutbox _outbox;
    private readonly EmailDiagnostics _diagnostics;

    public EmailService(IConfiguration config, ILogger<EmailService> logger, EmailOutbox outbox, EmailDiagnostics diagnostics)
    {
        _config = config;
        _logger = logger;
        _outbox = outbox;
        _diagnostics = diagnostics;
    }

    public async Task SendStaffInvitationAsync(string toEmail, string recipientName, string role, string temporaryPassword, CancellationToken ct = default)
    {
        var subject = $"Welcome to SS Europa Management – Your {role} Account";
        var body = $@"Hello {recipientName},

You have been granted access to the SS Europa Management Portal (https://admin.sseuropa.com) as a {role}.

Your Login Credentials:
Email: {toEmail}
Temporary Password: {temporaryPassword}
Login URL: https://admin.sseuropa.com/login

Please sign in and change your password immediately upon your first login.

Best regards,
The SS Europa Academic & Technical Team
https://sseuropa.com";

        await SendEmailAsync(toEmail, subject, body, ct);
    }

    public async Task SendEmailChangeCodeAsync(string toEmail, string name, string code, CancellationToken ct = default)
    {
        var subject = "SS Europa – Confirm your new login email";
        var body = $@"Hello {name},

You asked to use this address as your SS Europa login email.

Your 6-digit confirmation code is: {code}

The code expires in 10 minutes. If you did not ask for this, you can ignore this email — nothing changes.

SS Europa Security Team";

        await SendEmailAsync(toEmail, subject, body, ct);
    }

    public async Task SendAccountNoticeAsync(string toEmail, string name, string subject, string message, CancellationToken ct = default)
    {
        var body = $@"Hello {name},

{message}

If this was you, no action is needed. If it was NOT you, contact the SS Europa Super Admin straight away.

SS Europa Security Team";

        await SendEmailAsync(toEmail, $"SS Europa – {subject}", body, ct);
    }

    public async Task SendPasswordResetCodeAsync(string toEmail, string code, CancellationToken ct = default)
    {
        var subject = "SS Europa – Password Reset Verification Code";
        var body = $@"Hello,

A request was received to reset your password for your SS Europa account.

Your 6-digit verification code is: {code}

This code will expire in 15 minutes. If you did not make this request, please ignore this email.

SS Europa Security Team";

        await SendEmailAsync(toEmail, subject, body, ct);
    }

    public async Task SendVerificationOtpAsync(string toEmail, string studentName, string code, CancellationToken ct = default)
    {
        var subject = "Your Verification Code – SS Europa";
        var body = $@"Hello {studentName},

Your 6-digit verification code for SS Europa is:

{code}

This code will expire in 10 minutes. If you did not make this request, please ignore this email.

SS Europa Security Team";

        await SendEmailAsync(toEmail, subject, body, ct);
    }

    public async Task SendAssignmentFeedbackAsync(string toEmail, string studentName, string assignmentTitle, int marks, string? feedback, CancellationToken ct = default)
    {
        var subject = $"Assignment Graded: {assignmentTitle} – SS Europa";
        var body = $@"Hello {studentName},

Your assignment '{assignmentTitle}' has been reviewed by your mentor.

Marks Awarded: {marks} / 100
Mentor Feedback: {feedback ?? "Good work!"}

You can view details in your SS Europa Mobile App.

SS Europa Academic Team";

        await SendEmailAsync(toEmail, subject, body, ct);
    }

    public async Task SendStudentWelcomeAsync(string toEmail, string studentName, string temporaryPassword, string? batchName, bool isReset, CancellationToken ct = default)
    {
        var portalUrl = _config["Email:StudentPortalUrl"] ?? "https://student.sseuropa.com";
        var subject = isReset
            ? "SS Europa – Your new temporary password"
            : "Welcome to SS Europa – Your student account is ready";
        var intro = isReset
            ? "Your SS Europa team has reset your password. Use the temporary password below to sign in."
            : "Welcome to SS Europa! Your team has created a student account for you so you can start learning Italian.";
        var batchLine = string.IsNullOrWhiteSpace(batchName) ? "" : $"\nYour batch: {batchName}\n";
        var body = $@"Hello {studentName},

{intro}
{batchLine}
Your login details:
Email: {toEmail}
Temporary password: {temporaryPassword}
Sign in here: {portalUrl}/login

When you sign in for the first time you will be asked to choose your own new password.
Please do not share this password with anyone.

Buono studio!
The SS Europa Team
https://sseuropa.com";

        await SendEmailAsync(toEmail, subject, body, ct);
    }

    /// <summary>
    /// Queues the email and returns at once: the request that triggered it (create student, reset password,
    /// sign-up code …) never waits for the mail server, so a slow or broken server can't make the admin
    /// time out after the change was already saved. <see cref="EmailOutboxSender"/> sends it with retries.
    /// </summary>
    private Task SendEmailAsync(string toEmail, string subject, string body, CancellationToken ct)
    {
        var settings = EmailSettings.From(_config);
        if (!settings.IsConfigured)
        {
            _diagnostics.Record(toEmail, subject, EmailDeliveryStatus.Simulated, settings.WhyNotConfigured, 0);
            LogSimulated(toEmail, subject, body);
            return Task.CompletedTask;
        }

        var email = new OutgoingEmail(toEmail.Trim(), subject, body);
        if (_outbox.TryEnqueue(email))
        {
            _diagnostics.Record(email.To, subject, EmailDeliveryStatus.Queued, null, 1, email.Id);
        }
        else
        {
            _diagnostics.Record(email.To, subject, EmailDeliveryStatus.Failed, "Email queue is full or closed.", 1, email.Id);
            _logger.LogError("Email queue is full or closed; email to {ToEmail} ('{Subject}') was not sent.", email.To, subject);
        }
        return Task.CompletedTask;
    }

    private void LogSimulated(string toEmail, string subject, string body) =>
        _logger.LogInformation("==================================================\n" +
                               "[SIMULATED EMAIL DISPATCH]\n" +
                               "To: {ToEmail}\n" +
                               "Subject: {Subject}\n" +
                               "Body:\n{Body}\n" +
                               "==================================================",
                               toEmail, subject, body);
}
