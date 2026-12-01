using SSeuropa.Application.Interfaces;
using SSeuropa.Domain.Enums;

namespace SSeuropa.Application.Services;

/// <summary>
/// One rule for "how far is a student in a course", used by the student portal and by the admin
/// (Students list, course Students page): completed lessons out of the lessons the student can do —
/// published lessons in published units, without module videos that have no video yet.
/// </summary>
public static class CourseProgressMath
{
    public static async Task<HashSet<Guid>> CountedLessonIdsAsync(ICurriculumRepository curriculum, Guid courseId, CancellationToken ct = default)
    {
        var unitsTask = curriculum.GetUnitsAsync(courseId, ct);
        var lessonsTask = curriculum.GetLessonOutlinesByCourseAsync(courseId, ct);
        await Task.WhenAll(unitsTask, lessonsTask);
        var publishedUnits = (await unitsTask)
            .Where(u => u.Status == LessonStatus.Published)
            .Select(u => u.Id)
            .ToHashSet();
        return (await lessonsTask)
            .Where(l => l.Status == LessonStatus.Published && publishedUnits.Contains(l.UnitId) && !ModuleStructure.IsPendingVideo(l))
            .Select(l => l.Id)
            .ToHashSet();
    }

    public static int Percent(int part, int total) => total == 0 ? 0 : (int)Math.Round(part * 100.0 / total);
}
