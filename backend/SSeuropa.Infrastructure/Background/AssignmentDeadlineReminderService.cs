using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SSeuropa.Application.Interfaces;
using SSeuropa.Application.Services;

namespace SSeuropa.Infrastructure.Background;

/// <summary>
/// Scheduled job: reminds students about assignment deadlines.
///
/// Every <c>Notifications:ReminderScanMinutes</c> (default 30) it looks for active assignments due within
/// the next <c>Notifications:DeadlineReminderHours</c> (default 24) and sends one "Deadline soon" notification
/// to every student of the course who has not submitted yet. Each student gets it once per assignment
/// (dedup key "assignment-due:{id}"), however often the job runs or however many API instances run it.
/// Turn it off with <c>Notifications:DeadlineRemindersEnabled=false</c>.
/// </summary>
public sealed class AssignmentDeadlineReminderService(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<AssignmentDeadlineReminderService> logger) : BackgroundService
{
    private TimeSpan Window => TimeSpan.FromHours(Math.Clamp(configuration.GetValue("Notifications:DeadlineReminderHours", 24), 1, 24 * 14));
    private TimeSpan Interval => TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("Notifications:ReminderScanMinutes", 30), 1, 24 * 60));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Notifications:DeadlineRemindersEnabled", true))
        {
            logger.LogInformation("Assignment deadline reminders are turned off");
            return;
        }

        // Let the API finish starting (database indexes, content seeding) first.
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                var sent = await ScanOnceAsync(DateTime.UtcNow, stoppingToken);
                if (sent > 0) logger.LogInformation("Sent {Count} assignment deadline reminder(s)", sent);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Try again at the next tick; never stop the API.
                logger.LogError(ex, "Assignment deadline reminder scan failed");
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    /// <summary>One scan. Returns how many reminders were sent.</summary>
    public async Task<int> ScanOnceAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var assignments = scope.ServiceProvider.GetRequiredService<IAssignmentRepository>();
        var events = scope.ServiceProvider.GetRequiredService<NotificationEvents>();

        var sent = 0;
        foreach (var assignment in await assignments.GetActiveDueBetweenAsync(nowUtc, nowUtc + Window, ct))
        {
            var submitted = (await assignments.GetSubmissionsByAssignmentAsync(assignment.Id, ct))
                .Select(s => s.StudentId)
                .ToHashSet();
            sent += await events.AssignmentDueSoonAsync(assignment, submitted, ct);
        }
        return sent;
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
