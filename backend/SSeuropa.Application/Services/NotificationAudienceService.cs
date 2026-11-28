using SSeuropa.Application.Interfaces;
using SSeuropa.Domain.Entities;
using SSeuropa.Domain.Enums;

namespace SSeuropa.Application.Services;

/// <summary>
/// Works out who should receive a notification. Loads users, batches, courses and enrollments once
/// (<see cref="LoadAsync"/>) so one announcement or event costs a handful of queries, not one per student.
///
/// The rules match the rest of the platform:
///   • A course is for the students who can open it: students in a batch that has the course, students
///     actively enrolled in it, and every student when the course is "open to all" (same as CourseAccessService).
///   • A teacher's students are the students of the batches they lead and of the courses they teach.
///   • Suspended, disabled and removed accounts never receive notifications.
/// </summary>
public class NotificationAudienceService(
    IUserRepository users,
    IBatchRepository batches,
    ICourseRepository courses,
    IEnrollmentRepository enrollments)
{
    public async Task<AudienceSnapshot> LoadAsync(CancellationToken ct = default) => new(
        await users.GetAllAsync(ct),
        await batches.GetAllAsync(ct),
        await courses.GetAllAsync(ct),
        await enrollments.GetAllAsync(ct));

    public async Task<IReadOnlyList<Guid>> CourseAudienceAsync(Guid courseId, CancellationToken ct = default) =>
        (await LoadAsync(ct)).CourseStudents(courseId).Select(u => u.Id).ToList();
}

public sealed class AudienceSnapshot
{
    private readonly Dictionary<Guid, Course> _courses;
    private readonly ILookup<Guid, Guid> _activeEnrollmentsByCourse;

    public AudienceSnapshot(IReadOnlyList<User> users, IReadOnlyList<Batch> batches, IReadOnlyList<Course> courses, IReadOnlyList<Enrollment> enrollments)
    {
        Users = users;
        Batches = batches.Where(b => !b.IsDeleted).ToList();
        _courses = courses.Where(c => !c.IsDeleted).ToDictionary(c => c.Id);
        Students = users.Where(IsReachableStudent).ToList();
        _activeEnrollmentsByCourse = enrollments.Where(e => e.Status == EnrollmentStatus.Active && !e.IsDeleted).ToLookup(e => e.CourseId, e => e.UserId);
    }

    public IReadOnlyList<User> Users { get; }
    public IReadOnlyList<Batch> Batches { get; }
    /// <summary>Students who may receive notifications (not removed, suspended or disabled).</summary>
    public IReadOnlyList<User> Students { get; }
    public IEnumerable<Course> Courses => _courses.Values;

    public Course? Course(Guid id) => _courses.GetValueOrDefault(id);
    public Batch? Batch(Guid id) => Batches.FirstOrDefault(b => b.Id == id);
    public User? User(Guid id) => Users.FirstOrDefault(u => u.Id == id);

    public static bool IsReachableStudent(User u) =>
        u.Role == UserRole.User && !u.IsDeleted && u.Status is not (AccountStatus.Suspended or AccountStatus.Disabled);

    /// <summary>Students who can open the course.</summary>
    public List<User> CourseStudents(Guid courseId)
    {
        if (Course(courseId) is not { } course) return [];
        if (course.OpenToAll) return Students.ToList();

        var batchIds = Batches.Where(b => b.CourseIds.Contains(courseId)).Select(b => b.Id).ToHashSet();
        var enrolled = _activeEnrollmentsByCourse[courseId].ToHashSet();
        return Students.Where(s => enrolled.Contains(s.Id) || s.AllBatchIds().Any(batchIds.Contains)).ToList();
    }

    public List<User> BatchStudents(Guid batchId) => Students.Where(s => s.IsInBatch(batchId)).ToList();

    /// <summary>Courses a teacher teaches: courses assigned to them and the courses of the batches they lead.</summary>
    public HashSet<Guid> TeacherCourseIds(Guid teacherId)
    {
        var ids = _courses.Values.Where(c => c.MentorId == teacherId).Select(c => c.Id).ToHashSet();
        foreach (var b in Batches.Where(b => b.MentorId == teacherId))
            ids.UnionWith(b.CourseIds.Where(_courses.ContainsKey));
        return ids;
    }

    /// <summary>The students a teacher may notify: students of the batches they lead and of the courses assigned to them.</summary>
    public HashSet<Guid> TeacherStudentIds(Guid teacherId)
    {
        var batchIds = Batches.Where(b => b.MentorId == teacherId).Select(b => b.Id).ToHashSet();
        var ids = Students.Where(s => s.AllBatchIds().Any(batchIds.Contains)).Select(s => s.Id).ToHashSet();
        foreach (var course in _courses.Values.Where(c => c.MentorId == teacherId))
            ids.UnionWith(CourseStudents(course.Id).Select(s => s.Id));
        return ids;
    }
}
