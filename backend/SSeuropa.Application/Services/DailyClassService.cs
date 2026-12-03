using SSeuropa.Application.Common;
using SSeuropa.Application.Interfaces;
using SSeuropa.Domain.Entities;
using SSeuropa.Domain.Enums;
using SSeuropa.Domain.Exceptions;

namespace SSeuropa.Application.Services;

/// <summary>
/// A weekly live class: name + batch + week days + time (Italy time) + its own link. No dates. The batch, the link
/// and the class are separate: a batch can have several classes. On the class days the Join button opens 5 minutes
/// before the start and closes at the end, only for that batch's students, and they get a notification 5 minutes
/// before (see DailyClassReminderService).
/// </summary>
public record DailyClassDto(
    Guid Id,
    string Title,
    Guid BatchId,
    string BatchName,
    Guid? MentorId,
    string? MentorName,
    IReadOnlyList<DayOfWeek> Days,
    string StartTime,
    string EndTime,
    /// <summary>Team: always. Students: only while the class is open (5 min before start until the end).</summary>
    string? MeetingUrl,
    int StudentCount,
    DateTime? NextStartUtc,
    DateTime? NextEndUtc,
    bool IsOpen);

public record SaveDailyClassRequest(
    string? Title,
    Guid? BatchId,
    List<DayOfWeek>? Days,
    string? StartTime,
    string? EndTime,
    string? MeetingUrl,
    Guid? MentorId = null);

/// <summary>Times of a weekly class. All times are planned in Italy time (summer/winter time handled).</summary>
public static class DailyClassClock
{
    public static readonly TimeSpan OpensBefore = TimeSpan.FromMinutes(5);
    public static readonly TimeZoneInfo Italy = FindItaly();

    private static TimeZoneInfo FindItaly()
    {
        foreach (var id in new[] { "Europe/Rome", "W. Europe Standard Time" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (TimeZoneNotFoundException) { } catch (InvalidTimeZoneException) { }
        return TimeZoneInfo.Utc;
    }

    /// <summary>The class happening now, or else the next one (null when it has no days).</summary>
    public static (DateTime StartUtc, DateTime EndUtc)? CurrentOrNext(DailyClass c, DateTime nowUtc)
    {
        if (c.Days is not { Count: > 0 }
            || !TimeOnly.TryParseExact(c.StartTime ?? "", "HH:mm", out var start)
            || !TimeOnly.TryParseExact(c.EndTime ?? "", "HH:mm", out var end)
            || end <= start) return null;

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), Italy));
        for (var i = 0; i <= 7; i++)
        {
            var day = today.AddDays(i);
            if (!c.Days.Contains(day.DayOfWeek)) continue;
            var endUtc = ToUtc(day, end);
            if (endUtc > nowUtc) return (ToUtc(day, start), endUtc);
        }
        return null;
    }

    public static bool IsOpen((DateTime StartUtc, DateTime EndUtc)? next, DateTime nowUtc) =>
        next is { } n && nowUtc >= n.StartUtc - OpensBefore && nowUtc < n.EndUtc;

    private static DateTime ToUtc(DateOnly day, TimeOnly time)
    {
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        if (Italy.IsInvalidTime(local)) local = local.AddHours(1); // the hour skipped when summer time starts
        return TimeZoneInfo.ConvertTimeToUtc(local, Italy);
    }
}

public class DailyClassService(
    IDailyClassRepository classes,
    IBatchRepository batches,
    IUserRepository users,
    IAuditLogRepository audit,
    ICurrentUserService current)
{
    private bool IsTeam => current.IsInRole(UserRole.Admin, UserRole.SuperAdmin, UserRole.Mentor, UserRole.Staff);

    private bool TeacherLimited =>
        current.Role == UserRole.Mentor && current.ModuleAccess(TeamPermissions.Classes) != AccessLevel.Full;

    /// <summary>Team: every class (teachers without full Live Classes access: the ones they teach or whose batch they lead).</summary>
    public async Task<IReadOnlyList<DailyClassDto>> GetForTeamAsync(CancellationToken ct = default)
    {
        if (!IsTeam || current.UserId is not { } userId) throw new UnauthorizedAccessDomainException();
        var allBatches = (await batches.GetAllAsync(ct)).ToDictionary(b => b.Id);
        var list = (await classes.GetAllAsync(ct)).Where(c => allBatches.ContainsKey(c.BatchId));
        if (TeacherLimited)
            list = list.Where(c => c.MentorId == userId || allBatches[c.BatchId].MentorId == userId);
        var allUsers = await users.GetAllAsync(ct);
        var now = DateTime.UtcNow;
        return list
            .OrderBy(c => c.StartTime).ThenBy(c => c.Title)
            .Select(c => Map(c, allBatches[c.BatchId], allUsers, now, showLink: true))
            .ToList();
    }

    /// <summary>Student: the classes of their own batches only. The link is given only while a class is open.</summary>
    public async Task<IReadOnlyList<DailyClassDto>> GetMineAsync(CancellationToken ct = default)
    {
        if (current.UserId is not { } userId || current.Role != UserRole.User) throw new UnauthorizedAccessDomainException();
        var me = await users.GetByIdAsync(userId, ct) ?? throw new UnauthorizedAccessDomainException();
        var mine = me.AllBatchIds().ToHashSet();
        var allBatches = (await batches.GetAllAsync(ct)).Where(b => mine.Contains(b.Id)).ToDictionary(b => b.Id);
        var allUsers = await users.GetAllAsync(ct);
        var now = DateTime.UtcNow;
        return (await classes.GetAllAsync(ct))
            .Where(c => allBatches.ContainsKey(c.BatchId))
            .Select(c => Map(c, allBatches[c.BatchId], allUsers, now, showLink: false))
            .Where(d => d.NextStartUtc is not null)
            .OrderBy(d => d.NextStartUtc)
            .ToList();
    }

    public async Task<DailyClassDto> CreateAsync(SaveDailyClassRequest request, CancellationToken ct = default)
    {
        if (!IsTeam || current.UserId is not { } userId) throw new UnauthorizedAccessDomainException();
        var item = new DailyClass();
        var batch = await ApplyAsync(item, request, userId, ct);
        await classes.AddAsync(item, ct);
        await LogAsync(userId, "daily_class_created", $"Live class '{item.Title}' for '{batch.Name}': {Describe(item)}", ct);
        return Map(item, batch, await users.GetAllAsync(ct), DateTime.UtcNow, showLink: true);
    }

    public async Task<DailyClassDto> UpdateAsync(Guid id, SaveDailyClassRequest request, CancellationToken ct = default)
    {
        var (item, userId) = await LoadForChangeAsync(id, ct);
        var batch = await ApplyAsync(item, request, userId, ct);
        item.UpdatedAtUtc = DateTime.UtcNow;
        await classes.UpdateAsync(item, ct);
        await LogAsync(userId, "daily_class_changed", $"Live class '{item.Title}' for '{batch.Name}': {Describe(item)}", ct);
        return Map(item, batch, await users.GetAllAsync(ct), DateTime.UtcNow, showLink: true);
    }

    /// <summary>Removes the class for everyone (kept in the database, hidden). The batch and its students stay.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var (item, userId) = await LoadForChangeAsync(id, ct);
        item.IsDeleted = true;
        item.DeletedAtUtc = DateTime.UtcNow;
        await classes.UpdateAsync(item, ct);
        await LogAsync(userId, "daily_class_deleted", $"Removed live class '{item.Title}'", ct);
    }

    private async Task<Batch> ApplyAsync(DailyClass item, SaveDailyClassRequest request, Guid userId, CancellationToken ct)
    {
        if (request.BatchId is not { } batchId || batchId == Guid.Empty)
            throw new ValidationDomainException("Choose the batch this class is for.");
        var batch = await batches.GetByIdAsync(batchId, ct) ?? throw new ValidationDomainException("That batch no longer exists.");
        if (TeacherLimited && batch.MentorId != userId && item.MentorId != userId && request.MentorId != userId)
            throw new UnauthorizedAccessDomainException("Teachers can set classes only for their own batches.");

        var days = (request.Days ?? []).Distinct().OrderBy(d => ((int)d + 6) % 7).ToList(); // Monday first
        if (days.Count == 0) throw new ValidationDomainException("Choose at least one day.");

        static TimeOnly ParseTime(string? value, string label) =>
            TimeOnly.TryParseExact((value ?? "").Trim(), ["HH:mm", "H:mm"], out var t)
                ? t
                : throw new ValidationDomainException($"{label} must be a time like 11:00 or 17:30.");
        var start = ParseTime(request.StartTime, "Start time");
        var end = ParseTime(request.EndTime, "End time");
        if (end <= start) throw new ValidationDomainException("The end time must be after the start time.");

        // The same batch can't have two classes at the same time on the same day.
        var clash = (await classes.GetAllAsync(ct)).FirstOrDefault(o =>
            o.Id != item.Id && o.BatchId == batch.Id && o.Days.Intersect(days).Any()
            && TimeOnly.TryParseExact(o.StartTime, "HH:mm", out var os) && TimeOnly.TryParseExact(o.EndTime, "HH:mm", out var oe)
            && start < oe && os < end);
        if (clash is not null)
        {
            var shared = string.Join(", ", WeekOrder(clash.Days.Intersect(days)).Select(d => d.ToString()[..3]));
            throw new ConflictException(
                $"{batch.Name} already has the class “{clash.Title}” at {clash.StartTime}–{clash.EndTime} on {shared}. Choose another time or other days, or edit that class.");
        }

        var link = (request.MeetingUrl ?? "").Trim();
        if (!Uri.TryCreate(link, UriKind.Absolute, out var parsed) || parsed.Scheme != Uri.UriSchemeHttps)
            throw new ValidationDomainException("Add the class's meeting link (it must start with https://).");

        var mentorId = request.MentorId is { } m && m != Guid.Empty ? m : batch.MentorId;
        if (mentorId is { } mid)
        {
            var mentor = await users.GetByIdAsync(mid, ct);
            if (mentor is null || mentor.IsDeleted || mentor.Role == UserRole.User)
                throw new ValidationDomainException("Choose a teacher from your team.");
        }

        var title = (request.Title ?? "").Trim();
        if (title.Length > 120) throw new ValidationDomainException("The class name can be at most 120 characters.");

        item.Title = title.Length == 0 ? batch.Name : title;
        item.BatchId = batch.Id;
        item.MentorId = mentorId;
        item.Days = days;
        item.StartTime = start.ToString("HH:mm");
        item.EndTime = end.ToString("HH:mm");
        item.MeetingUrl = link;
        return batch;
    }

    private async Task<(DailyClass Item, Guid UserId)> LoadForChangeAsync(Guid id, CancellationToken ct)
    {
        if (!IsTeam || current.UserId is not { } userId) throw new UnauthorizedAccessDomainException();
        var item = await classes.GetByIdAsync(id, ct) ?? throw new NotFoundException("Live class", id);
        if (TeacherLimited)
        {
            var batch = await batches.GetByIdAsync(item.BatchId, ct);
            if (item.MentorId != userId && batch?.MentorId != userId)
                throw new UnauthorizedAccessDomainException("Teachers can change only their own classes.");
        }
        return (item, userId);
    }

    private static IEnumerable<DayOfWeek> WeekOrder(IEnumerable<DayOfWeek> days) => days.OrderBy(d => ((int)d + 6) % 7);

    private static string Describe(DailyClass c) =>
        $"{string.Join(", ", c.Days.Select(d => d.ToString()[..3]))} {c.StartTime}–{c.EndTime} (Italy time)";

    private Task LogAsync(Guid userId, string action, string details, CancellationToken ct) =>
        audit.AddAsync(new AuditLog { ActorUserId = userId, Action = action, Resource = "class", Details = details }, ct);

    private static DailyClassDto Map(DailyClass c, Batch b, IReadOnlyList<User> allUsers, DateTime nowUtc, bool showLink)
    {
        var next = DailyClassClock.CurrentOrNext(c, nowUtc);
        var open = DailyClassClock.IsOpen(next, nowUtc);
        return new DailyClassDto(
            c.Id, c.Title, b.Id, b.Name, c.MentorId,
            c.MentorId is { } m ? allUsers.FirstOrDefault(u => u.Id == m)?.FullName : null,
            c.Days, c.StartTime, c.EndTime,
            showLink || open ? c.MeetingUrl : null,
            allUsers.Count(u => u.Role == UserRole.User && !u.IsDeleted && u.IsInBatch(b.Id)),
            next?.StartUtc, next?.EndUtc, open);
    }
}
