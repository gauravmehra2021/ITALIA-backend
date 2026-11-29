using SSeuropa.Application.Common;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Interfaces;
using SSeuropa.Domain.Entities;
using SSeuropa.Domain.Enums;
using SSeuropa.Domain.Exceptions;

namespace SSeuropa.Application.Services;

/// <summary>
/// Announcements sent from the admin panel's Notifications page.
///
/// Who can reach whom:
///   • Super Admin, Admin and Staff (with Notifications access): every student, chosen students, the
///     students of a course or of a batch. Admins and the Super Admin can also message a team role.
///   • Teachers: only their own students — the students of the batches they lead and of the courses
///     assigned to them — unless the Super Admin gave them full Students access.
/// The sender is always the signed-in person. Each send is saved as a <see cref="NotificationBroadcast"/>
/// so the page can show the history with how many people received and read it.
/// </summary>
public class AnnouncementService(
    NotificationService notifier,
    NotificationAudienceService audience,
    INotificationBroadcastRepository broadcasts,
    INotificationRepository notifications,
    IUserRepository users,
    IAuditLogRepository audit,
    ICurrentUserService current)
{
    public const int MaxSelectedStudents = 1000;

    private static readonly UserRole[] Senders = [UserRole.SuperAdmin, UserRole.Admin, UserRole.Staff, UserRole.Mentor];

    public async Task<SendAnnouncementResultDto> SendAsync(SendAnnouncementRequest request, CancellationToken ct = default)
    {
        var (senderId, role) = RequireSender();

        var clientRequestId = string.IsNullOrWhiteSpace(request.ClientRequestId) ? null : request.ClientRequestId.Trim();
        if (clientRequestId is not null && await broadcasts.GetByClientRequestIdAsync(senderId, clientRequestId, ct) is { } previous)
            return new SendAnnouncementResultDto(previous.Id, previous.RecipientCount, previous.AudienceDescription, AlreadySent: true);

        var title = (request.Title ?? "").Trim();
        var message = (request.Message ?? "").Trim();
        if (title.Length == 0 || message.Length == 0) throw new ValidationDomainException("Title and message are required.");
        if (!Enum.IsDefined(request.Type)) throw new ValidationDomainException("Unknown notification type.");

        var sender = await users.GetByIdAsync(senderId, ct) ?? throw new UnauthorizedAccessDomainException();
        var snapshot = await audience.LoadAsync(ct);
        var (recipients, description) = Resolve(request, snapshot, senderId, role);
        recipients.Remove(senderId);
        if (recipients.Count == 0)
            throw new ValidationDomainException($"Nobody to send to: {description.ToLowerInvariant()} has no active accounts yet.");

        var broadcast = new NotificationBroadcast
        {
            SenderUserId = senderId,
            SenderName = sender.FullName,
            SenderRole = role,
            Title = title,
            Message = message,
            Type = request.Type,
            Audience = request.Audience,
            AudienceDescription = description,
            CourseId = request.Audience == NotificationAudience.Course ? request.CourseId : null,
            BatchId = request.Audience == NotificationAudience.Batch ? request.BatchId : null,
            TargetRole = request.Audience == NotificationAudience.Role ? request.TargetRole : null,
            RecipientCount = recipients.Count,
            ClientRequestId = clientRequestId
        };
        await broadcasts.AddAsync(broadcast, ct);

        var courseId = request.Audience == NotificationAudience.Course ? request.CourseId : null;
        var saved = await notifier.SendAsync(new NotificationDraft(
            title, message, request.Type,
            RelatedEntityType: courseId is null ? null : NotificationEvents.CourseEntity,
            RelatedEntityId: courseId,
            CourseId: courseId,
            SenderUserId: senderId,
            SenderName: sender.FullName,
            DedupKey: $"broadcast:{broadcast.Id}",
            BroadcastId: broadcast.Id), recipients, ct);

        if (saved.Count != broadcast.RecipientCount)
        {
            broadcast.RecipientCount = saved.Count;
            await broadcasts.UpdateAsync(broadcast, ct);
        }

        await audit.AddAsync(new AuditLog
        {
            ActorUserId = senderId,
            Action = "dispatch_notification",
            Resource = "notification",
            Details = $"Sent '{title}' to {saved.Count} recipient(s) ({description})"
        }, ct);

        return new SendAnnouncementResultDto(broadcast.Id, saved.Count, description);
    }

    public async Task<PagedResult<NotificationBroadcastDto>> GetHistoryAsync(int page, int pageSize, CancellationToken ct = default)
    {
        var (senderId, role) = RequireSender();
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 50);

        // Admins and the Super Admin see every announcement; Staff and Teachers see their own.
        Guid? onlySender = role is UserRole.Admin or UserRole.SuperAdmin ? null : senderId;
        var (items, total) = await broadcasts.GetPageAsync(onlySender, (page - 1) * pageSize, pageSize, ct);
        var stats = await notifications.GetBroadcastStatsAsync(items.Select(b => b.Id).ToList(), ct);

        return new PagedResult<NotificationBroadcastDto>
        {
            Items = items.Select(b =>
            {
                var (delivered, read) = stats.GetValueOrDefault(b.Id);
                return new NotificationBroadcastDto(b.Id, b.Title, b.Message, b.Type, b.Audience, b.AudienceDescription,
                    b.SenderName, TeamPermissions.RoleLabel(b.SenderRole), b.RecipientCount, delivered, read, b.CreatedAtUtc);
            }).ToList(),
            Page = page,
            PageSize = pageSize,
            TotalCount = total
        };
    }

    /// <summary>
    /// Deletes a sent announcement: it disappears from every recipient's notifications (also live) and from
    /// the history. Admins and the Super Admin can delete any announcement; others only their own.
    /// </summary>
    public async Task<int> DeleteAsync(Guid broadcastId, CancellationToken ct = default)
    {
        var (senderId, role) = RequireSender();
        var broadcast = await broadcasts.GetByIdAsync(broadcastId, ct) ?? throw new NotFoundException("Announcement", broadcastId);
        if (broadcast.SenderUserId != senderId && role is not (UserRole.Admin or UserRole.SuperAdmin))
            throw new UnauthorizedAccessDomainException("You can only delete announcements you sent.");

        var removed = await notifier.RemoveBroadcastCopiesAsync(broadcast.Id, ct);
        broadcast.IsDeleted = true;
        broadcast.DeletedAtUtc = DateTime.UtcNow;
        await broadcasts.UpdateAsync(broadcast, ct);

        await audit.AddAsync(new AuditLog
        {
            ActorUserId = senderId,
            Action = "delete_notification",
            Resource = "notification",
            Details = $"Deleted announcement '{broadcast.Title}' ({removed} copies removed)"
        }, ct);
        return removed;
    }

    /// <summary>The students, courses, batches and roles the signed-in member may send to (for the compose form).</summary>
    public async Task<NotificationAudienceOptionsDto> GetAudienceOptionsAsync(CancellationToken ct = default)
    {
        var (senderId, role) = RequireSender();
        var snapshot = await audience.LoadAsync(ct);
        var limited = IsLimitedToOwnStudents(role);
        var mine = limited ? snapshot.TeacherStudentIds(senderId) : null;
        var batchNames = snapshot.Batches.ToDictionary(b => b.Id, b => b.Name);

        var students = snapshot.Students
            .Where(s => mine is null || mine.Contains(s.Id))
            .OrderBy(s => s.FullName)
            .Select(s => new AudienceStudentDto(s.Id, s.FullName, s.Email,
                s.AllBatchIds().Where(batchNames.ContainsKey).Select(id => batchNames[id]).ToList()))
            .ToList();

        var teacherCourses = limited ? snapshot.TeacherCourseIds(senderId) : null;
        var courseRows = snapshot.Courses
            .Where(c => teacherCourses is null || teacherCourses.Contains(c.Id))
            .OrderBy(c => c.DisplayOrder).ThenBy(c => c.Title)
            .Select(c => new AudienceCourseDto(c.Id, c.Title, snapshot.CourseStudents(c.Id).Count(s => mine is null || mine.Contains(s.Id))))
            .ToList();

        var batchRows = snapshot.Batches
            .Where(b => !limited || b.MentorId == senderId)
            .OrderBy(b => b.Name)
            .Select(b => new AudienceBatchDto(b.Id, b.Name, snapshot.BatchStudents(b.Id).Count))
            .ToList();

        return new NotificationAudienceOptionsDto(students, courseRows, batchRows, TargetableRoles(role), limited);
    }

    // ══════════════════════════════════════════════════════════════════════

    private (HashSet<Guid> Recipients, string Description) Resolve(SendAnnouncementRequest r, AudienceSnapshot s, Guid senderId, UserRole role)
    {
        var limited = IsLimitedToOwnStudents(role);
        var mine = limited ? s.TeacherStudentIds(senderId) : null;
        IEnumerable<User> Allowed(IEnumerable<User> students) => mine is null ? students : students.Where(u => mine.Contains(u.Id));

        switch (r.Audience)
        {
            case NotificationAudience.AllStudents:
                return (Allowed(s.Students).Select(u => u.Id).ToHashSet(), limited ? "All your students" : "All students");

            case NotificationAudience.Students:
            {
                var ids = (r.StudentIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList();
                if (ids.Count == 0) throw new ValidationDomainException("Choose at least one student.");
                if (ids.Count > MaxSelectedStudents) throw new ValidationDomainException($"Choose at most {MaxSelectedStudents} students, or send to a course or batch instead.");
                var chosen = new List<User>();
                foreach (var id in ids)
                {
                    var student = s.User(id);
                    if (student is null || !AudienceSnapshot.IsReachableStudent(student))
                        throw new ValidationDomainException("One of the chosen students no longer has an active account.");
                    if (mine is not null && !mine.Contains(id))
                        throw new UnauthorizedAccessDomainException("Teachers can only notify their own students.");
                    chosen.Add(student);
                }
                return (chosen.Select(u => u.Id).ToHashSet(), chosen.Count == 1 ? chosen[0].FullName : $"{chosen.Count} selected students");
            }

            case NotificationAudience.Course:
            {
                var course = r.CourseId is { } cid ? s.Course(cid) : null;
                if (course is null) throw new ValidationDomainException("Choose a course.");
                if (limited && !s.TeacherCourseIds(senderId).Contains(course.Id))
                    throw new UnauthorizedAccessDomainException("Teachers can only notify the students of the courses they teach.");
                return (Allowed(s.CourseStudents(course.Id)).Select(u => u.Id).ToHashSet(), $"Students of {course.Title}");
            }

            case NotificationAudience.Batch:
            {
                var batch = r.BatchId is { } bid ? s.Batch(bid) : null;
                if (batch is null) throw new ValidationDomainException("Choose a batch.");
                if (limited && batch.MentorId != senderId)
                    throw new UnauthorizedAccessDomainException("Teachers can only notify the batches they lead.");
                return (s.BatchStudents(batch.Id).Select(u => u.Id).ToHashSet(), $"Batch {batch.Name}");
            }

            case NotificationAudience.Role:
            {
                if (r.TargetRole is not { } target) throw new ValidationDomainException("Choose who should receive it.");
                if (!TargetableRoles(role).Contains(target))
                    throw new UnauthorizedAccessDomainException(role is UserRole.Admin or UserRole.SuperAdmin
                        ? "You can't send notifications to that group."
                        : "Only Admins can send notifications to the team.");
                var ids = target == UserRole.User
                    ? Allowed(s.Students).Select(u => u.Id).ToHashSet()
                    : s.Users.Where(u => u.Role == target && !u.IsDeleted && u.Status is not (AccountStatus.Suspended or AccountStatus.Disabled)).Select(u => u.Id).ToHashSet();
                return (ids, target == UserRole.User ? "All students" : $"All {TeamPermissions.RoleLabel(target)} accounts");
            }

            default:
                throw new ValidationDomainException("Choose who should receive it.");
        }
    }

    /// <summary>Teachers reach only their own students, unless they were given full Students access.</summary>
    private bool IsLimitedToOwnStudents(UserRole role) =>
        role == UserRole.Mentor && current.ModuleAccess(TeamPermissions.Students) != AccessLevel.Full;

    /// <summary>Same rules as before: the Super Admin reaches every role, Admins reach Teachers, Staff and students.</summary>
    private static IReadOnlyList<UserRole> TargetableRoles(UserRole role) => role switch
    {
        UserRole.SuperAdmin => [UserRole.User, UserRole.Mentor, UserRole.Staff, UserRole.Admin],
        UserRole.Admin => [UserRole.User, UserRole.Mentor, UserRole.Staff],
        _ => []
    };

    private (Guid UserId, UserRole Role) RequireSender()
    {
        if (current.UserId is not { } id || current.Role is not { } role || !Senders.Contains(role))
            throw new UnauthorizedAccessDomainException("Only the SS Europa team can send notifications.");
        return (id, role);
    }
}
