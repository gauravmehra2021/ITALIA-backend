using System.Threading.Channels;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace SSeuropa.Infrastructure.External;

/// <summary>SMTP settings, read fresh for every email (so a fixed password in the config works without a code change).</summary>
public sealed record EmailSettings(
    bool Enabled, string? Host, int Port, string? User, string? Password, string FromAddress, string FromName, string Security = "auto")
{
    public bool PasswordSet => !string.IsNullOrWhiteSpace(Password) && !Password.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase);

    public bool IsConfigured => Enabled && !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(User) && PasswordSet;

    public string? WhyNotConfigured =>
        !Enabled ? "Email is switched off (Email:Enabled=false)."
        : string.IsNullOrWhiteSpace(Host) ? "No SMTP host is set (Email__SmtpHost)."
        : string.IsNullOrWhiteSpace(User) ? "No SMTP user is set (Email__SmtpUser)."
        : !PasswordSet ? "No SMTP password is set (Email__SmtpPassword)."
        : null;

    public static EmailSettings From(IConfiguration config)
    {
        static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        string? Pick(string key, string legacy) => Clean(config[key]) ?? Clean(config[legacy]) ?? Clean(Environment.GetEnvironmentVariable(legacy));

        var host = Pick("Email:SmtpHost", "SMTP_HOST");
        var port = int.TryParse(Pick("Email:SmtpPort", "SMTP_PORT"), out var p) && p > 0 ? p : 587;
        var user = Pick("Email:SmtpUser", "SMTP_USER");
        var password = Pick("Email:SmtpPassword", "SMTP_PASSWORD");
        // The mailbox we sign in with is the safest sender (Hostinger refuses other "From" addresses).
        var from = Pick("Email:FromAddress", "SMTP_FROM_ADDRESS") ?? user ?? "noreply@sseuropa.com";
        var fromName = Pick("Email:FromName", "SMTP_FROM_NAME") ?? "SS Europa";
        var enabled = !string.Equals(Clean(config["Email:Enabled"]), "false", StringComparison.OrdinalIgnoreCase);
        // auto (default): TLS on 465, STARTTLS otherwise. "none" is only for a local test mail server.
        var security = (Clean(config["Email:Security"]) ?? "auto").ToLowerInvariant();
        return new EmailSettings(enabled, host, port, user, password, from, fromName, security);
    }
}

public sealed record OutgoingEmail(string To, string Subject, string Body)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public int Attempt { get; init; } = 1;
}

/// <summary>Emails waiting to be sent. Bounded so a burst can never use unlimited memory.</summary>
public sealed class EmailOutbox
{
    private readonly Channel<OutgoingEmail> _channel =
        Channel.CreateBounded<OutgoingEmail>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.Wait });

    public bool TryEnqueue(OutgoingEmail email) => _channel.Writer.TryWrite(email);
    public ChannelReader<OutgoingEmail> Reader => _channel.Reader;
}

public enum EmailDeliveryStatus { Queued, Sent, Retrying, Failed, Simulated }

public sealed record EmailAttemptDto(Guid Id, DateTime AtUtc, string To, string Subject, string Status, int Attempt, string? Error);

/// <summary>The last emails and what happened to them, for the Super Admin's System check (memory only).</summary>
public sealed class EmailDiagnostics
{
    private const int Keep = 40;
    private readonly object _gate = new();
    private readonly LinkedList<EmailAttemptDto> _items = new();

    public DateTime? LastSentAtUtc { get; private set; }
    public DateTime? LastFailedAtUtc { get; private set; }
    public string? LastError { get; private set; }

    public void Record(string to, string subject, EmailDeliveryStatus status, string? error, int attempt, Guid? id = null)
    {
        var entry = new EmailAttemptDto(id ?? Guid.NewGuid(), DateTime.UtcNow, to, subject, status.ToString(), attempt, error);
        lock (_gate)
        {
            // One row per email: a later status replaces the earlier one.
            if (id is not null)
            {
                for (var node = _items.First; node is not null; node = node.Next)
                    if (node.Value.Id == id) { _items.Remove(node); break; }
            }
            _items.AddFirst(entry);
            while (_items.Count > Keep) _items.RemoveLast();
            if (status == EmailDeliveryStatus.Sent) LastSentAtUtc = entry.AtUtc;
            if (status is EmailDeliveryStatus.Failed or EmailDeliveryStatus.Retrying) { LastFailedAtUtc = entry.AtUtc; LastError = error; }
        }
    }

    public IReadOnlyList<EmailAttemptDto> Recent()
    {
        lock (_gate) return _items.ToList();
    }
}

/// <summary>Sends one email over SMTP (MailKit): IPv4 first, STARTTLS on 587 or TLS on 465, with timeouts.</summary>
public sealed class SmtpMailer
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(25);

    public async Task SendAsync(EmailSettings settings, OutgoingEmail email, CancellationToken ct)
    {
        if (!settings.IsConfigured) throw new InvalidOperationException(settings.WhyNotConfigured);

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(settings.FromName, settings.FromAddress));
        message.To.Add(MailboxAddress.Parse(email.To));
        message.Subject = email.Subject;
        message.Body = new BodyBuilder { TextBody = email.Body, HtmlBody = Html(email.Body) }.ToMessageBody();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            // The certificate is still fully validated; only the online revocation lookup is skipped (as the old
            // System.Net.Mail sender did): that lookup is often blocked and would fail every email.
            using var client = new SmtpClient { Timeout = (int)Timeout.TotalMilliseconds, CheckCertificateRevocation = false };
            var socket = await NetConnect.ConnectAsync(settings.Host!, settings.Port, limit.Token);
            var security = settings.Security switch
            {
                "none" => SecureSocketOptions.None,
                "ssl" => SecureSocketOptions.SslOnConnect,
                "starttls" => SecureSocketOptions.StartTls,
                _ => settings.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls,
            };
            try
            {
                await client.ConnectAsync(socket, settings.Host!, settings.Port, security, limit.Token);
            }
            catch
            {
                socket.Dispose(); // MailKit only owns the socket once connected
                throw;
            }
            await client.AuthenticateAsync(settings.User!, settings.Password!, limit.Token);
            await client.SendAsync(message, limit.Token);
            await client.DisconnectAsync(true, limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"The mail server {settings.Host}:{settings.Port} did not answer within {Timeout.TotalSeconds:0} seconds.");
        }
    }

    /// <summary>Plain words for the Super Admin: what went wrong and what to check.</summary>
    public static string Explain(Exception ex) => ex switch
    {
        AuthenticationException => $"The mail server refused the login (wrong SMTP user or password). Server said: {ex.Message}",
        SmtpCommandException sc => $"The mail server refused the email ({(int)sc.StatusCode} {sc.ErrorCode}): {sc.Message}",
        SmtpProtocolException => $"The mail server closed the conversation: {ex.Message}",
        SslHandshakeException => $"Secure connection (TLS) to the mail server failed: {ex.Message}",
        TimeoutException => ex.Message,
        System.Net.Sockets.SocketException se => $"Could not reach the mail server ({se.SocketErrorCode}): {se.Message}",
        InvalidOperationException => ex.Message,
        _ => $"{ex.GetType().Name}: {ex.Message}",
    };

    private static string Html(string body) => $@"
<div style=""font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif; max-width: 600px; margin: 0 auto; background: #ffffff; border: 1px solid #e2e8f0; border-radius: 10px; overflow: hidden;"">
  <div style=""background: #0D5C75; padding: 24px; text-align: center;"">
    <h1 style=""color: #ffffff; margin: 0; font-size: 24px; letter-spacing: 1px;"">SS EUROPA</h1>
    <p style=""color: #dbeafe; margin: 4px 0 0; font-size: 13px;"">Academic & Student Learning Platform</p>
  </div>
  <div style=""padding: 28px; color: #1e293b; line-height: 1.6; font-size: 15px;"">
    {System.Net.WebUtility.HtmlEncode(body).Replace("\r\n", "<br/>").Replace("\n", "<br/>")}
  </div>
  <div style=""background: #f8fafc; padding: 16px; text-align: center; font-size: 12px; color: #64748b; border-top: 1px solid #e2e8f0;"">
    © {DateTime.UtcNow.Year} SS Europa. All rights reserved. • <a href=""https://sseuropa.com"" style=""color: #0D5C75; text-decoration: none;"">sseuropa.com</a>
  </div>
</div>";
}

/// <summary>
/// Sends queued emails one at a time. A failed email is tried again after 30 seconds and after 3 minutes
/// (not when the server refused the login: that needs the password fixed). Every result is logged and kept
/// in <see cref="EmailDiagnostics"/> for the Super Admin's System check.
/// </summary>
public sealed class EmailOutboxSender(
    EmailOutbox outbox,
    SmtpMailer mailer,
    EmailDiagnostics diagnostics,
    IConfiguration config,
    ILogger<EmailOutboxSender> logger) : BackgroundService
{
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(3)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var s = EmailSettings.From(config);
        if (s.IsConfigured)
            logger.LogInformation("Email is ON: SMTP {Host}:{Port}, user {User}, from {From}.", s.Host, s.Port, s.User, s.FromAddress);
        else
            logger.LogWarning("Email is OFF, emails are only written to this log: {Reason}", s.WhyNotConfigured);

        try
        {
            await foreach (var email in outbox.Reader.ReadAllAsync(stoppingToken))
                await SendOneAsync(email, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    private async Task SendOneAsync(OutgoingEmail email, CancellationToken stoppingToken)
    {
        try
        {
            await mailer.SendAsync(EmailSettings.From(config), email, stoppingToken);
            diagnostics.Record(email.To, email.Subject, EmailDeliveryStatus.Sent, null, email.Attempt, email.Id);
            logger.LogInformation("Sent live email to {ToEmail} with subject '{Subject}' (attempt {Attempt}).", email.To, email.Subject, email.Attempt);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            var reason = SmtpMailer.Explain(ex);
            // No retry when it can't help: wrong login, or the server refused this email for good (5xx, e.g. bad address).
            var permanent = ex is AuthenticationException || (ex is SmtpCommandException sc && (int)sc.StatusCode >= 500);
            var retry = !permanent && email.Attempt <= RetryDelays.Length;
            diagnostics.Record(email.To, email.Subject, retry ? EmailDeliveryStatus.Retrying : EmailDeliveryStatus.Failed, reason, email.Attempt, email.Id);
            logger.LogError("Failed to send email to {ToEmail} ('{Subject}', attempt {Attempt}): {Reason}", email.To, email.Subject, email.Attempt, reason);

            if (retry)
            {
                var delay = RetryDelays[email.Attempt - 1];
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(delay, stoppingToken);
                        outbox.TryEnqueue(email with { Attempt = email.Attempt + 1 });
                    }
                    catch (OperationCanceledException) { /* shutting down */ }
                }, CancellationToken.None);
            }
        }
    }
}
