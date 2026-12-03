using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Interfaces;
using SSeuropa.Application.Services;
using SSeuropa.Domain.Enums;

namespace SSeuropa.Infrastructure.Background;

/// <summary>
/// Weekly live classes: 5 minutes before a class starts, its students (and only them) get a
/// notification (bell, live and phone pop-up). Each student gets it once per class, however often the job
/// runs or however many API instances run it (dedup key "daily-class-{class}-{start}").
/// Checks every <c>Notifications:DailyClassScanSeconds</c> (default 30).
/// </summary>
public sealed class DailyClassReminderService(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<DailyClassReminderService> logger) : BackgroundService
{
    /// <summary>If the API was down at 5 minutes before, the reminder still goes out up to this long after the start.</summary>
    private static readonly TimeSpan LateLimit = TimeSpan.FromMinutes(10);

    private TimeSpan Interval => TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("Notifications:DailyClassScanSeconds", 30), 10, 300));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); }
        catch (OperationCanceledException) { return; }

        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                var sent = await ScanOnceAsync(DateTime.UtcNow, stoppingToken);
                if (sent > 0) logger.LogInformation("Sent {Count} daily class reminder(s)", sent);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Daily class reminder scan failed");
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    /// <summary>One scan. Returns how many classes were reminded.</summary>
    public async Task<int> ScanOnceAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var classes = scope.ServiceProvider.GetRequiredService<IDailyClassRepository>();
        var batches = scope.ServiceProvider.GetRequiredService<IBatchRepository>();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var notifier = scope.ServiceProvider.GetRequiredService<NotificationService>();

        var sent = 0;
        List<Domain.Entities.User>? allUsers = null;
        Dictionary<Guid, Domain.Entities.Batch>? allBatches = null;
        foreach (var item in await classes.GetAllAsync(ct))
        {
            if (DailyClassClock.CurrentOrNext(item, nowUtc) is not { } next) continue;
            if (nowUtc < next.StartUtc - DailyClassClock.OpensBefore || nowUtc > next.StartUtc + LateLimit) continue;

            allBatches ??= (await batches.GetAllAsync(ct)).ToDictionary(b => b.Id);
            if (!allBatches.TryGetValue(item.BatchId, out var batch)) continue;
            allUsers ??= (await users.GetAllAsync(ct)).ToList();
            var students = allUsers.Where(u => u.Role == UserRole.User && !u.IsDeleted && u.IsInBatch(batch.Id)).Select(u => u.Id).ToList();
            if (students.Count == 0) continue;

            await notifier.SendAsync(new NotificationDraft(
                $"Live class at {item.StartTime} (Italy time)",
                $"{item.Title}: your class is {item.StartTime}–{item.EndTime} (Italy time). Open Live classes and tap Join.",
                NotificationType.Class,
                RelatedEntityType: NotificationEvents.ClassEntity, RelatedEntityId: item.Id,
                SenderName: "SS Europa",
                DedupKey: $"daily-class-{item.Id}-{next.StartUtc:yyyyMMddHHmm}"),
                students, ct);
            sent++;
        }
        return sent;
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }
}
