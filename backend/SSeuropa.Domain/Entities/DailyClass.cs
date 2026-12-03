using SSeuropa.Domain.Common;

namespace SSeuropa.Domain.Entities;

/// <summary>
/// A live class that repeats every week: a name, the batch it is for, week days, a time (Italy time) and its
/// own meeting link. No dates. A batch can have more than one. Only that batch's students see it, get its
/// reminder 5 minutes before and can join from then until the end.
/// </summary>
public class DailyClass : EntityBase
{
    public string Title { get; set; } = string.Empty;
    public Guid BatchId { get; set; }
    /// <summary>Teacher of the class (defaults to the batch's teacher).</summary>
    public Guid? MentorId { get; set; }
    public List<DayOfWeek> Days { get; set; } = [];
    /// <summary>"HH:mm", Italy time.</summary>
    public string StartTime { get; set; } = "11:00";
    /// <summary>"HH:mm", Italy time, after StartTime.</summary>
    public string EndTime { get; set; } = "12:00";
    public string MeetingUrl { get; set; } = string.Empty;
}
