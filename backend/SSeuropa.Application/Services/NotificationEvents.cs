using Microsoft.Extensions.Logging;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Interfaces;
using SSeuropa.Domain.Entities;
using SSeuropa.Domain.Enums;

namespace SSeuropa.Application.Services;

/// <summary>
/// Notifications that the platform sends by itself when something changes: a course is published or
/// opened for a student, a lesson / lecture video goes live, an assignment is set or due, material is added.
///
/// Rules:
///   • Only content students can actually open is announced (published course, published unit and lesson,
///     a module video only once it has its video).
///   • Each event reaches each student once (dedup keys such as "lesson:{id}"), so publishing, unpublishing
///     and publishing again does not notify twice.
///   • Saving content never fails because of a notification: errors are logged and the change is kept.
/// </summary>
public class NotificationEvents(
    NotificationService notifier,
    NotificationAudienceService audience,
    ICourseRepository courses,
    ICurriculumRepository curriculum,
    IUserRepository users,
    ICurrentUserService current,
    ILogger<NotificationEvents> logger)
{
    public const string CourseEntity = "Course";
    public const string LessonEntity = "Lesson";
    public const string UnitEntity = "Unit";
    public const string AssignmentEntity = "Assignment";
    public const string MaterialEntity = "Material";
    public const string ClassEntity = "Class";

    // ── Courses ─────────────────────────────────────────────────────────────

    /// <summary>A course became Published: tell the students who can open it.</summary>
    public Task CoursePublishedAsync(Course course, CancellationToken ct = default) => SafeAsync("course published", async () =>
    {
        if (course.Status != CourseStatus.Published || course.IsDeleted) return;
        var recipients = await audience.CourseAudienceAsync(course.Id, ct);
        await notifier.SendAsync(await DraftAsync(
            $"New course: {course.Title}",
            string.IsNullOrWhiteSpace(course.ShortDescription) ? "A new course is ready for you. Open it to start learning." : course.ShortDescription,
            NotificationType.Course, CourseEntity, course.Id, course.Id, $"course-published:{course.Id}", ct), recipients, ct);
        await notifier.SignalCourseUpdatedAsync(course.Id);
    });

    /// <summary>The team edited a course and chose to tell its students.</summary>
    public Task CourseUpdatedAsync(Course course, string? note, CancellationToken ct = default) => SafeAsync("course updated", async () =>
    {
        if (course.Status != CourseStatus.Published || course.IsDeleted) return;
        var recipients = await audience.CourseAudienceAsync(course.Id, ct);
        await notifier.SendAsync(await DraftAsync(
            $"Course updated: {course.Title}",
            string.IsNullOrWhiteSpace(note) ? "Your course has been updated. Take a look at what's new." : note.Trim(),
            NotificationType.Course, CourseEntity, course.Id, course.Id, null, ct), recipients, ct);
        await notifier.SignalCourseUpdatedAsync(course.Id);
    });

    /// <summary>A course was opened for one student (e.g. their batch got the course, or they joined the batch).</summary>
    public Task CourseAvailableAsync(User student, Course course, CancellationToken ct = default) => SafeAsync("course available", async () =>
    {
        if (course.Status != CourseStatus.Published || course.IsDeleted || !AudienceSnapshot.IsReachableStudent(student)) return;
        await notifier.SendAsync(await DraftAsync(
            $"Course available: {course.Title}",
            "This course is now open for you. Start whenever you're ready.",
            NotificationType.Course, CourseEntity, course.Id, course.Id, $"course-available:{course.Id}", ct), [student.Id], ct);
    });

    // ── Lessons / lectures ──────────────────────────────────────────────────

    /// <summary>Whether students can see the lesson now (used before and after a change to spot "it just went live").</summary>
    public static bool IsLive(Course? course, CourseUnit? unit, Lesson lesson) =>
        course is { Status: CourseStatus.Published, IsDeleted: false }
        && unit is { Status: LessonStatus.Published }
        && lesson.Status == LessonStatus.Published
        && !lesson.IsDeleted
        && !ModuleStructure.IsPendingVideo(lesson);

    public async Task<bool> IsLiveAsync(Lesson lesson, CancellationToken ct = default) =>
        IsLive(await courses.GetByIdAsync(lesson.CourseId, ct), await curriculum.GetUnitAsync(lesson.UnitId, ct), lesson);

    /// <summary>A lesson (or a module's lecture video) just became visible to students.</summary>
    public Task LessonPublishedAsync(Lesson lesson, CancellationToken ct = default) => SafeAsync("lesson published", async () =>
    {
        var course = await courses.GetByIdAsync(lesson.CourseId, ct);
        var unit = await curriculum.GetUnitAsync(lesson.UnitId, ct);
        if (!IsLive(course, unit, lesson)) return;

        var isVideo = lesson.IsModuleVideo || lesson.Kind == LessonKind.Video;
        var title = isVideo ? $"New lecture: {lesson.Title}" : $"New lesson: {lesson.Title}";
        var message = $"{course!.Title} · {unit!.Title}. {(isVideo ? "Watch it now in your course." : "Open it now in your course.")}";
        await notifier.SendAsync(await DraftAsync(title, message, NotificationType.Lesson, LessonEntity, lesson.Id, course.Id, $"lesson:{lesson.Id}", ct),
            await audience.CourseAudienceAsync(course.Id, ct), ct);
        await notifier.SignalCourseUpdatedAsync(course.Id);
    });

    /// <summary>A unit (chapter) was published.</summary>
    public Task UnitPublishedAsync(CourseUnit unit, CancellationToken ct = default) => SafeAsync("unit published", async () =>
    {
        var course = await courses.GetByIdAsync(unit.CourseId, ct);
        if (course is not { Status: CourseStatus.Published, IsDeleted: false } || unit.Status != LessonStatus.Published) return;
        await notifier.SendAsync(await DraftAsync(
            $"New chapter: {unit.Title}",
            $"{course.Title} has a new chapter. Open the course to see its lessons.",
            NotificationType.Lesson, UnitEntity, unit.Id, course.Id, $"unit:{unit.Id}", ct),
            await audience.CourseAudienceAsync(course.Id, ct), ct);
        await notifier.SignalCourseUpdatedAsync(course.Id);
    });

    /// <summary>The whole curriculum of a course was published in one go: one notification (at most once a day).</summary>
    public Task CurriculumPublishedAsync(Guid courseId, CancellationToken ct = default) => SafeAsync("curriculum published", async () =>
    {
        var course = await courses.GetByIdAsync(courseId, ct);
        if (course is not { Status: CourseStatus.Published, IsDeleted: false }) return;
        await notifier.SendAsync(await DraftAsync(
            $"New lessons in {course.Title}",
            "New lessons and chapters are ready in your course.",
            NotificationType.Lesson, CourseEntity, course.Id, course.Id, $"course-content:{course.Id}:{DateTime.UtcNow:yyyyMMdd}", ct),
            await audience.CourseAudienceAsync(course.Id, ct), ct);
        await notifier.SignalCourseUpdatedAsync(course.Id);
    });

    // ── Assignments ─────────────────────────────────────────────────────────

    public Task AssignmentPublishedAsync(Assignment assignment, CancellationToken ct = default) => SafeAsync("assignment published", async () =>
    {
        if (!assignment.IsActive || assignment.IsDeleted) return;
        var course = await courses.GetByIdAsync(assignment.CourseId, ct);
        if (course is not { Status: CourseStatus.Published, IsDeleted: false }) return;
        var due = assignment.DueDateUtc is { } d ? $" Due {d:d MMM yyyy}." : string.Empty;
        await notifier.SendAsync(await DraftAsync(
            $"New assignment: {assignment.Title}",
            $"{course.Title}.{due}",
            NotificationType.Assignment, AssignmentEntity, assignment.Id, course.Id, $"assignment:{assignment.Id}", ct, DueMetadata(assignment)),
            await audience.CourseAudienceAsync(course.Id, ct), ct);
    });

    /// <summary>Deadline reminder (scheduled job): students of the course who have not submitted yet, once per assignment.</summary>
    public async Task<int> AssignmentDueSoonAsync(Assignment assignment, IReadOnlySet<Guid> submittedStudentIds, CancellationToken ct = default)
    {
        var sent = 0;
        await SafeAsync("assignment due soon", async () =>
        {
            if (!assignment.IsActive || assignment.IsDeleted || assignment.DueDateUtc is null) return;
            var course = await courses.GetByIdAsync(assignment.CourseId, ct);
            if (course is not { Status: CourseStatus.Published, IsDeleted: false }) return;
            var recipients = (await audience.CourseAudienceAsync(course.Id, ct)).Where(id => !submittedStudentIds.Contains(id)).ToList();
            var saved = await notifier.SendAsync(new NotificationDraft(
                $"Deadline soon: {assignment.Title}",
                $"{course.Title}. Due {assignment.DueDateUtc:d MMM yyyy, HH:mm} UTC — submit it before the deadline.",
                NotificationType.Assignment, AssignmentEntity, assignment.Id, course.Id,
                DedupKey: $"assignment-due:{assignment.Id}", Metadata: DueMetadata(assignment)), recipients, ct);
            sent = saved.Count;
        });
        return sent;
    }

    public Task AssignmentGradedAsync(Assignment assignment, AssignmentSubmission submission, CancellationToken ct = default) => SafeAsync("assignment graded", async () =>
    {
        var marks = submission.MarksObtained is { } m ? $"{m}/{assignment.TotalMarks}" : "graded";
        await notifier.SendAsync(await DraftAsync(
            $"Assignment graded: {assignment.Title}",
            $"Your result: {marks}.{(string.IsNullOrWhiteSpace(submission.TeacherFeedback) ? "" : " Your teacher left feedback.")}",
            NotificationType.Assignment, AssignmentEntity, assignment.Id, assignment.CourseId, null, ct), [submission.StudentId], ct);
    });

    // ── Learning material ───────────────────────────────────────────────────

    public Task MaterialAddedAsync(Material material, CancellationToken ct = default) => SafeAsync("material added", async () =>
    {
        var course = await courses.GetByIdAsync(material.CourseId, ct);
        if (course is not { Status: CourseStatus.Published, IsDeleted: false }) return;
        await notifier.SendAsync(await DraftAsync(
            $"New material: {material.Title}",
            $"{course.Title} has new learning material ({material.Type}).",
            NotificationType.Material, MaterialEntity, material.Id, course.Id, $"material:{material.Id}", ct),
            await audience.CourseAudienceAsync(course.Id, ct), ct);
    });

    // ── helpers ─────────────────────────────────────────────────────────────

    private async Task<NotificationDraft> DraftAsync(
        string title, string message, NotificationType type, string entityType, Guid entityId, Guid? courseId,
        string? dedupKey, CancellationToken ct, IReadOnlyDictionary<string, string>? metadata = null)
    {
        // Events caused by a team member carry their name; scheduled jobs have no sender.
        var sender = current.UserId is { } id ? await users.GetByIdAsync(id, ct) : null;
        return new NotificationDraft(title, message, type, entityType, entityId, courseId,
            sender?.Id, sender?.FullName, dedupKey, null, metadata);
    }

    private static Dictionary<string, string>? DueMetadata(Assignment a) =>
        a.DueDateUtc is { } d ? new() { ["dueAtUtc"] = DateTime.SpecifyKind(d, DateTimeKind.Utc).ToString("o") } : null;

    private async Task SafeAsync(string what, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not send the '{Event}' notification; the change itself was saved", what);
        }
    }
}
