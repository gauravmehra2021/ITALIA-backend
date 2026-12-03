using SSeuropa.Application.Interfaces;
using SSeuropa.Domain.Entities;
using SSeuropa.Infrastructure.Persistence;

namespace SSeuropa.Infrastructure.Repositories;

public class InMemoryUserRepository(InMemoryStore store) : IUserRepository
{
    public Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.Users.FirstOrDefault(u => u.Id == id));

    public Task<User?> GetByEmailAsync(string email, CancellationToken ct = default) =>
        Task.FromResult(store.Users.FirstOrDefault(u => u.Email.Equals(email, StringComparison.OrdinalIgnoreCase)));

    public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<User>>(store.Users.ToList());

    public Task<User> AddAsync(User user, CancellationToken ct = default)
    {
        store.Users.Add(user);
        return Task.FromResult(user);
    }

    public Task UpdateAsync(User user, CancellationToken ct = default)
    {
        user.UpdatedAtUtc = DateTime.UtcNow;
        return Task.CompletedTask;
    }
}

public class InMemorySessionRepository(InMemoryStore store) : ISessionRepository
{
    public Task<UserSession?> GetByRefreshTokenAsync(string refreshToken, CancellationToken ct = default) =>
        Task.FromResult(store.Sessions.FirstOrDefault(s => s.RefreshToken == refreshToken && !s.IsRevoked));

    public Task<UserSession?> GetActiveByUserAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult(store.Sessions.FirstOrDefault(s => s.UserId == userId && !s.IsRevoked && s.ExpiresAtUtc > DateTime.UtcNow));

    public Task<IReadOnlyList<UserSession>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<UserSession>>(store.Sessions.Where(s => s.UserId == userId).ToList());

    public Task<UserSession> AddAsync(UserSession session, CancellationToken ct = default)
    {
        store.Sessions.Add(session);
        return Task.FromResult(session);
    }

    public Task UpdateAsync(UserSession session, CancellationToken ct = default) => Task.CompletedTask;
}

public class InMemoryOtpRepository(InMemoryStore store) : IOtpRepository
{
    public Task<OtpChallenge> AddAsync(OtpChallenge challenge, CancellationToken ct = default)
    {
        store.Otps.Add(challenge);
        return Task.FromResult(challenge);
    }

    public Task<OtpChallenge?> GetActiveAsync(Guid userId, string purpose, CancellationToken ct = default) =>
        Task.FromResult(store.Otps
            .Where(o => o.UserId == userId && o.Purpose == purpose && !o.IsUsed && o.ExpiresAtUtc > DateTime.UtcNow)
            .OrderByDescending(o => o.CreatedAtUtc)
            .FirstOrDefault());

    public Task<OtpChallenge?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.Otps.FirstOrDefault(o => o.Id == id));

    public Task UpdateAsync(OtpChallenge challenge, CancellationToken ct = default) => Task.CompletedTask;
}

public class InMemoryCourseRepository(InMemoryStore store) : ICourseRepository
{
    public Task<Course?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.Courses.FirstOrDefault(c => c.Id == id));

    public Task<IReadOnlyList<Course>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Course>>(store.Courses.ToList());

    public Task<Course> AddAsync(Course course, CancellationToken ct = default)
    {
        store.Courses.Add(course);
        return Task.FromResult(course);
    }

    public Task UpdateAsync(Course course, CancellationToken ct = default) => Task.CompletedTask;

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        store.Courses.RemoveAll(c => c.Id == id);
        return Task.CompletedTask;
    }
}

public class InMemoryClassRepository(InMemoryStore store) : IClassRepository
{
    public Task<ClassSession?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.Classes.FirstOrDefault(c => c.Id == id));

    public Task<IReadOnlyList<ClassSession>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ClassSession>>(store.Classes.ToList());

    public Task<IReadOnlyList<ClassSession>> GetByCourseAsync(Guid courseId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ClassSession>>(store.Classes.Where(c => c.CourseId == courseId).ToList());

    public Task<IReadOnlyList<ClassSession>> GetByMentorAsync(Guid mentorId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ClassSession>>(store.Classes.Where(c => c.MentorId == mentorId).ToList());

    public Task<ClassSession> AddAsync(ClassSession session, CancellationToken ct = default)
    {
        store.Classes.Add(session);
        return Task.FromResult(session);
    }

    public Task UpdateAsync(ClassSession session, CancellationToken ct = default) => Task.CompletedTask;
}

public class InMemoryEnrollmentRepository(InMemoryStore store) : IEnrollmentRepository
{
    public Task<Enrollment?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.Enrollments.FirstOrDefault(e => e.Id == id));

    public Task<Enrollment?> GetByUserAndCourseAsync(Guid userId, Guid courseId, CancellationToken ct = default) =>
        Task.FromResult(store.Enrollments.FirstOrDefault(e => e.UserId == userId && e.CourseId == courseId));

    public Task<IReadOnlyList<Enrollment>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Enrollment>>(store.Enrollments.Where(e => e.UserId == userId).ToList());

    public Task<IReadOnlyList<Enrollment>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Enrollment>>(store.Enrollments.ToList());

    public Task<Enrollment> AddAsync(Enrollment enrollment, CancellationToken ct = default)
    {
        store.Enrollments.Add(enrollment);
        return Task.FromResult(enrollment);
    }

    public Task UpdateAsync(Enrollment enrollment, CancellationToken ct = default) => Task.CompletedTask;
}

public class InMemoryMaterialRepository(InMemoryStore store) : IMaterialRepository
{
    public Task<Material?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.Materials.FirstOrDefault(m => m.Id == id));

    public Task<IReadOnlyList<Material>> GetByCourseAsync(Guid courseId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Material>>(store.Materials.Where(m => m.CourseId == courseId).ToList());

    public Task<Material> AddAsync(Material material, CancellationToken ct = default)
    {
        store.Materials.Add(material);
        return Task.FromResult(material);
    }

    public Task UpdateAsync(Material material, CancellationToken ct = default)
    {
        material.UpdatedAtUtc = DateTime.UtcNow;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        store.Materials.RemoveAll(m => m.Id == id);
        return Task.CompletedTask;
    }
}

public class InMemoryAssessmentRepository(InMemoryStore store) : IAssessmentRepository
{
    public Task<Assessment?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.Assessments.FirstOrDefault(a => a.Id == id));

    public Task<IReadOnlyList<Assessment>> GetByCourseAsync(Guid courseId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Assessment>>(store.Assessments.Where(a => a.CourseId == courseId).ToList());

    public Task<IReadOnlyList<Assessment>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Assessment>>(store.Assessments.ToList());

    public Task<Assessment> AddAsync(Assessment assessment, CancellationToken ct = default)
    {
        store.Assessments.Add(assessment);
        return Task.FromResult(assessment);
    }

    public Task<TestAttempt> AddAttemptAsync(TestAttempt attempt, CancellationToken ct = default)
    {
        store.Attempts.Add(attempt);
        return Task.FromResult(attempt);
    }

    public Task<IReadOnlyList<TestAttempt>> GetAttemptsByUserAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TestAttempt>>(store.Attempts.Where(a => a.UserId == userId).ToList());
}

public class InMemoryAttendanceRepository(InMemoryStore store) : IAttendanceRepository
{
    public Task<AttendanceRecord?> GetAsync(Guid classSessionId, Guid userId, CancellationToken ct = default) =>
        Task.FromResult(store.Attendance.FirstOrDefault(a => a.ClassSessionId == classSessionId && a.UserId == userId));

    public Task<IReadOnlyList<AttendanceRecord>> GetByClassAsync(Guid classSessionId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AttendanceRecord>>(store.Attendance.Where(a => a.ClassSessionId == classSessionId).ToList());

    public Task<AttendanceRecord> UpsertAsync(AttendanceRecord record, CancellationToken ct = default)
    {
        var existing = store.Attendance.FirstOrDefault(a => a.ClassSessionId == record.ClassSessionId && a.UserId == record.UserId);
        if (existing is null)
        {
            store.Attendance.Add(record);
            return Task.FromResult(record);
        }

        existing.Present = record.Present;
        existing.MarkedAtUtc = record.MarkedAtUtc;
        existing.UpdatedAtUtc = DateTime.UtcNow;
        return Task.FromResult(existing);
    }
}

public class InMemoryProgressRepository(InMemoryStore store) : IProgressRepository
{
    public Task<LearningProgress?> GetAsync(Guid userId, Guid courseId, CancellationToken ct = default) =>
        Task.FromResult(store.Progress.FirstOrDefault(p => p.UserId == userId && p.CourseId == courseId));

    public Task<IReadOnlyList<LearningProgress>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<LearningProgress>>(store.Progress.Where(p => p.UserId == userId).ToList());

    public Task<IReadOnlyList<LearningProgress>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<LearningProgress>>(store.Progress.ToList());

    public Task UpsertAsync(LearningProgress progress, CancellationToken ct = default)
    {
        var existing = store.Progress.FirstOrDefault(p => p.UserId == progress.UserId && p.CourseId == progress.CourseId);
        if (existing is null) store.Progress.Add(progress);
        else
        {
            existing.CompletionPercent = progress.CompletionPercent;
            existing.StreakDays = progress.StreakDays;
            existing.GrammarScore = progress.GrammarScore;
            existing.VocabularyScore = progress.VocabularyScore;
            existing.SpeakingScore = progress.SpeakingScore;
            existing.LastActivityAtUtc = progress.LastActivityAtUtc;
            existing.UpdatedAtUtc = DateTime.UtcNow;
        }
        return Task.CompletedTask;
    }
}

public class InMemorySubscriptionRepository(InMemoryStore store) : ISubscriptionRepository
{
    public Task<Subscription?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.Subscriptions.FirstOrDefault(s => s.Id == id));

    public Task<IReadOnlyList<Subscription>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Subscription>>(store.Subscriptions.Where(s => s.UserId == userId).ToList());

    public Task<IReadOnlyList<Subscription>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Subscription>>(store.Subscriptions.ToList());

    public Task<Subscription> AddAsync(Subscription subscription, CancellationToken ct = default)
    {
        store.Subscriptions.Add(subscription);
        return Task.FromResult(subscription);
    }

    public Task UpdateAsync(Subscription subscription, CancellationToken ct = default) => Task.CompletedTask;
}

public class InMemoryPaymentRepository(InMemoryStore store) : IPaymentRepository
{
    public Task<IReadOnlyList<Payment>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Payment>>(store.Payments.Where(p => p.UserId == userId).ToList());

    public Task<IReadOnlyList<Payment>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Payment>>(store.Payments.ToList());

    public Task<Payment> AddAsync(Payment payment, CancellationToken ct = default)
    {
        store.Payments.Add(payment);
        return Task.FromResult(payment);
    }

    public Task UpdateAsync(Payment payment, CancellationToken ct = default) => Task.CompletedTask;
}

public class InMemoryCertificateRepository(InMemoryStore store) : ICertificateRepository
{
    public Task<Certificate?> GetByCodeAsync(string code, CancellationToken ct = default) =>
        Task.FromResult(store.Certificates.FirstOrDefault(c => c.CertificateCode.Equals(code, StringComparison.OrdinalIgnoreCase)));

    public Task<IReadOnlyList<Certificate>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Certificate>>(store.Certificates.Where(c => c.UserId == userId).ToList());

    public Task<IReadOnlyList<Certificate>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Certificate>>(store.Certificates.ToList());

    public Task<Certificate> AddAsync(Certificate certificate, CancellationToken ct = default)
    {
        store.Certificates.Add(certificate);
        return Task.FromResult(certificate);
    }
}

/// <summary>Same rules as the MongoDB repository (own notifications only, deleted ones hidden, one copy per DedupKey).</summary>
public class InMemoryNotificationRepository(InMemoryStore store) : INotificationRepository
{
    // The store's lists are shared by all requests and the reminder job.
    private static readonly object Gate = new();

    private IEnumerable<Notification> Mine(Guid userId) =>
        store.Notifications.Where(n => n.UserId == userId && !n.IsDeleted);

    private T Locked<T>(Func<T> work)
    {
        lock (Gate) return work();
    }

    public Task<IReadOnlyList<Notification>> GetByUserAsync(Guid userId, int limit = 200, CancellationToken ct = default) =>
        Task.FromResult(Locked<IReadOnlyList<Notification>>(() =>
            Mine(userId).OrderByDescending(n => n.CreatedAtUtc).Take(Math.Clamp(limit, 1, 500)).ToList()));

    public Task<(IReadOnlyList<Notification> Items, int Total)> GetPageAsync(Guid userId, bool unreadOnly, int skip, int take, CancellationToken ct = default) =>
        Task.FromResult(Locked<(IReadOnlyList<Notification>, int)>(() =>
        {
            var all = Mine(userId).Where(n => !unreadOnly || !n.IsRead).OrderByDescending(n => n.CreatedAtUtc).ToList();
            return (all.Skip(Math.Max(skip, 0)).Take(Math.Clamp(take, 1, 100)).ToList(), all.Count);
        }));

    public Task<int> CountUnreadAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult(Locked(() => Mine(userId).Count(n => !n.IsRead)));

    public Task<Notification?> GetForUserAsync(Guid id, Guid userId, CancellationToken ct = default) =>
        Task.FromResult(Locked(() => Mine(userId).FirstOrDefault(n => n.Id == id)));

    public Task<Notification> AddAsync(Notification notification, CancellationToken ct = default)
    {
        lock (Gate) store.Notifications.Add(notification);
        return Task.FromResult(notification);
    }

    public Task<IReadOnlyList<Notification>> AddManyAsync(IReadOnlyList<Notification> notifications, CancellationToken ct = default) =>
        Task.FromResult(Locked<IReadOnlyList<Notification>>(() =>
        {
            var saved = new List<Notification>();
            foreach (var n in notifications)
            {
                if (n.DedupKey is not null && store.Notifications.Any(x => x.UserId == n.UserId && x.DedupKey == n.DedupKey)) continue;
                store.Notifications.Add(n);
                saved.Add(n);
            }
            return saved;
        }));

    public Task<IReadOnlySet<Guid>> GetUsersWithDedupKeyAsync(string dedupKey, IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) =>
        Task.FromResult(Locked<IReadOnlySet<Guid>>(() =>
        {
            var wanted = userIds.ToHashSet();
            return store.Notifications
                .Where(n => n.DedupKey == dedupKey && n.UserId is { } id && wanted.Contains(id))
                .Select(n => n.UserId!.Value)
                .ToHashSet();
        }));

    public Task<bool> MarkReadAsync(Guid id, Guid userId, CancellationToken ct = default) =>
        Task.FromResult(Locked(() =>
        {
            var n = Mine(userId).FirstOrDefault(x => x.Id == id && !x.IsRead);
            if (n is null) return false;
            n.IsRead = true;
            n.ReadAtUtc = n.UpdatedAtUtc = DateTime.UtcNow;
            return true;
        }));

    public Task<int> MarkAllReadAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult(Locked(() =>
        {
            var now = DateTime.UtcNow;
            var unread = Mine(userId).Where(n => !n.IsRead).ToList();
            foreach (var n in unread)
            {
                n.IsRead = true;
                n.ReadAtUtc = n.UpdatedAtUtc = now;
            }
            return unread.Count;
        }));

    public Task<bool> DeleteAsync(Guid id, Guid userId, CancellationToken ct = default) =>
        Task.FromResult(Locked(() =>
        {
            var n = Mine(userId).FirstOrDefault(x => x.Id == id);
            if (n is null) return false;
            n.IsDeleted = true;
            n.DeletedAtUtc = DateTime.UtcNow;
            return true;
        }));

    public Task<int> DeleteReadAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult(Locked(() =>
        {
            var read = Mine(userId).Where(n => n.IsRead).ToList();
            foreach (var n in read)
            {
                n.IsDeleted = true;
                n.DeletedAtUtc = DateTime.UtcNow;
            }
            return read.Count;
        }));

    public Task<IReadOnlyList<(Guid UserId, Guid NotificationId, bool WasUnread)>> DeleteByBroadcastAsync(Guid broadcastId, CancellationToken ct = default) =>
        Task.FromResult(Locked<IReadOnlyList<(Guid, Guid, bool)>>(() =>
        {
            var visible = store.Notifications.Where(n => n.BroadcastId == broadcastId && !n.IsDeleted && n.UserId.HasValue).ToList();
            foreach (var n in visible)
            {
                n.IsDeleted = true;
                n.DeletedAtUtc = DateTime.UtcNow;
            }
            return visible.Select(n => (n.UserId!.Value, n.Id, !n.IsRead)).ToList();
        }));

    public Task<IReadOnlyDictionary<Guid, (int Delivered, int Read)>> GetBroadcastStatsAsync(IReadOnlyCollection<Guid> broadcastIds, CancellationToken ct = default) =>
        Task.FromResult(Locked<IReadOnlyDictionary<Guid, (int, int)>>(() =>
        {
            var wanted = broadcastIds.ToHashSet();
            return store.Notifications
                .Where(n => n.BroadcastId is { } b && wanted.Contains(b))
                .GroupBy(n => n.BroadcastId!.Value)
                .ToDictionary(g => g.Key, g => (g.Count(), g.Count(n => n.IsRead)));
        }));
}

public class InMemoryNotificationBroadcastRepository(InMemoryStore store) : INotificationBroadcastRepository
{
    private static readonly object Gate = new();

    public Task<NotificationBroadcast> AddAsync(NotificationBroadcast broadcast, CancellationToken ct = default)
    {
        lock (Gate) store.NotificationBroadcasts.Add(broadcast);
        return Task.FromResult(broadcast);
    }

    public Task UpdateAsync(NotificationBroadcast broadcast, CancellationToken ct = default)
    {
        broadcast.UpdatedAtUtc = DateTime.UtcNow;
        return Task.CompletedTask;
    }

    public Task<NotificationBroadcast?> GetByClientRequestIdAsync(Guid senderUserId, string clientRequestId, CancellationToken ct = default)
    {
        lock (Gate)
            return Task.FromResult(store.NotificationBroadcasts.FirstOrDefault(b => b.SenderUserId == senderUserId && b.ClientRequestId == clientRequestId));
    }

    public Task<NotificationBroadcast?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        lock (Gate) return Task.FromResult(store.NotificationBroadcasts.FirstOrDefault(b => b.Id == id && !b.IsDeleted));
    }

    public Task<(IReadOnlyList<NotificationBroadcast> Items, int Total)> GetPageAsync(Guid? senderUserId, int skip, int take, CancellationToken ct = default)
    {
        lock (Gate)
        {
            var all = store.NotificationBroadcasts
                .Where(b => !b.IsDeleted && (senderUserId is null || b.SenderUserId == senderUserId))
                .OrderByDescending(b => b.CreatedAtUtc)
                .ToList();
            return Task.FromResult<(IReadOnlyList<NotificationBroadcast>, int)>((all.Skip(Math.Max(skip, 0)).Take(Math.Clamp(take, 1, 100)).ToList(), all.Count));
        }
    }
}

public class InMemoryAnnouncementRepository(InMemoryStore store) : IAnnouncementRepository
{
    public Task<IReadOnlyList<Announcement>> GetPublishedAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Announcement>>(store.Announcements.Where(a => a.IsPublished).OrderByDescending(a => a.CreatedAtUtc).ToList());

    public Task<Announcement> AddAsync(Announcement announcement, CancellationToken ct = default)
    {
        store.Announcements.Add(announcement);
        return Task.FromResult(announcement);
    }
}

public class InMemorySupportTicketRepository(InMemoryStore store) : ISupportTicketRepository
{
    public Task<SupportTicket?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.Tickets.FirstOrDefault(t => t.Id == id));

    public Task<IReadOnlyList<SupportTicket>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SupportTicket>>(store.Tickets.Where(t => t.UserId == userId).ToList());

    public Task<IReadOnlyList<SupportTicket>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SupportTicket>>(store.Tickets.ToList());

    public Task<SupportTicket> AddAsync(SupportTicket ticket, CancellationToken ct = default)
    {
        store.Tickets.Add(ticket);
        return Task.FromResult(ticket);
    }

    public Task UpdateAsync(SupportTicket ticket, CancellationToken ct = default) => Task.CompletedTask;
}

public class InMemoryAuditLogRepository(InMemoryStore store) : IAuditLogRepository
{
    public Task AddAsync(AuditLog log, CancellationToken ct = default)
    {
        store.AuditLogs.Add(log);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AuditLog>> GetRecentAsync(int take = 50, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AuditLog>>(store.AuditLogs.OrderByDescending(a => a.CreatedAtUtc).Take(take).ToList());

    private static bool InRange(AuditLog a, DateTime? from, DateTime? to) =>
        (from is null || a.CreatedAtUtc >= from) && (to is null || a.CreatedAtUtc < to);

    public Task<IReadOnlyList<AuditLog>> GetRangeAsync(DateTime? fromUtc, DateTime? toUtc, int take, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AuditLog>>(store.AuditLogs.Where(a => InRange(a, fromUtc, toUtc))
            .OrderByDescending(a => a.CreatedAtUtc).Take(take).ToList());

    public Task<long> DeleteRangeAsync(DateTime? fromUtc, DateTime? toUtc, CancellationToken ct = default) =>
        Task.FromResult((long)store.AuditLogs.RemoveAll(a => InRange(a, fromUtc, toUtc)));

    public Task<long> DeleteManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        var set = ids.ToHashSet();
        return Task.FromResult((long)store.AuditLogs.RemoveAll(a => set.Contains(a.Id)));
    }
}

public class InMemoryAiSessionRepository(InMemoryStore store) : IAiSessionRepository
{
    public Task<AiSession> AddAsync(AiSession session, CancellationToken ct = default)
    {
        store.AiSessions.Add(session);
        return Task.FromResult(session);
    }

    public Task<IReadOnlyList<AiSession>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AiSession>>(store.AiSessions.Where(s => s.UserId == userId).OrderByDescending(s => s.CreatedAtUtc).ToList());
}

public class InMemoryEnquiryRepository(InMemoryStore store) : IEnquiryRepository
{
    public Task<Enquiry?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.Enquiries.FirstOrDefault(e => e.Id == id));

    public Task<IReadOnlyList<Enquiry>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Enquiry>>(store.Enquiries.ToList());

    public Task<Enquiry> AddAsync(Enquiry enquiry, CancellationToken ct = default)
    {
        store.Enquiries.Add(enquiry);
        return Task.FromResult(enquiry);
    }

    public Task UpdateAsync(Enquiry enquiry, CancellationToken ct = default)
    {
        enquiry.UpdatedAtUtc = DateTime.UtcNow;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        store.Enquiries.RemoveAll(e => e.Id == id);
        return Task.CompletedTask;
    }
}

public class InMemoryAssignmentRepository(InMemoryStore store) : IAssignmentRepository
{
    public Task<Assignment?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.Assignments.FirstOrDefault(a => a.Id == id && !a.IsDeleted));

    public Task<IReadOnlyList<Assignment>> GetByCourseAsync(Guid courseId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Assignment>>(
            store.Assignments.Where(a => a.CourseId == courseId && !a.IsDeleted && a.IsActive).ToList());

    public Task<IReadOnlyList<Assignment>> GetActiveDueBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Assignment>>(
            store.Assignments.Where(a => !a.IsDeleted && a.IsActive && a.DueDateUtc >= fromUtc && a.DueDateUtc < toUtc).ToList());

    public Task<Assignment> AddAsync(Assignment assignment, CancellationToken ct = default)
    {
        store.Assignments.Add(assignment);
        return Task.FromResult(assignment);
    }

    public Task UpdateAsync(Assignment assignment, CancellationToken ct = default)
    {
        assignment.UpdatedAtUtc = DateTime.UtcNow;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var item = store.Assignments.FirstOrDefault(a => a.Id == id);
        if (item is not null)
        {
            item.IsDeleted = true;
            item.DeletedAtUtc = DateTime.UtcNow;
        }
        return Task.CompletedTask;
    }

    public Task<AssignmentSubmission?> GetSubmissionByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.AssignmentSubmissions.FirstOrDefault(s => s.Id == id));

    public Task<IReadOnlyList<AssignmentSubmission>> GetSubmissionsByAssignmentAsync(Guid assignmentId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AssignmentSubmission>>(
            store.AssignmentSubmissions.Where(s => s.AssignmentId == assignmentId).OrderByDescending(s => s.SubmittedAtUtc).ToList());

    public Task<IReadOnlyList<AssignmentSubmission>> GetSubmissionsByStudentAsync(Guid studentId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AssignmentSubmission>>(
            store.AssignmentSubmissions.Where(s => s.StudentId == studentId).OrderByDescending(s => s.SubmittedAtUtc).ToList());

    public Task<AssignmentSubmission?> GetStudentSubmissionForAssignmentAsync(Guid assignmentId, Guid studentId, CancellationToken ct = default) =>
        Task.FromResult(store.AssignmentSubmissions.FirstOrDefault(s => s.AssignmentId == assignmentId && s.StudentId == studentId));

    public Task<AssignmentSubmission> AddSubmissionAsync(AssignmentSubmission submission, CancellationToken ct = default)
    {
        store.AssignmentSubmissions.Add(submission);
        return Task.FromResult(submission);
    }

    public Task UpdateSubmissionAsync(AssignmentSubmission submission, CancellationToken ct = default)
    {
        submission.UpdatedAtUtc = DateTime.UtcNow;
        return Task.CompletedTask;
    }
}

public class InMemoryLearningResourceRepository(InMemoryStore store) : ILearningResourceRepository
{
    public Task<LearningResource?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.LearningResources.FirstOrDefault(r => r.Id == id));

    public Task<LearningResource?> GetByObjectKeyAsync(string objectKey, CancellationToken ct = default) =>
        Task.FromResult(store.LearningResources.FirstOrDefault(r => r.ObjectKey == objectKey));

    public Task<IReadOnlyList<LearningResource>> GetByCourseAsync(Guid courseId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<LearningResource>>(store.LearningResources.Where(r => r.CourseId == courseId).ToList());

    public Task<LearningResource> AddAsync(LearningResource resource, CancellationToken ct = default)
    {
        store.LearningResources.Add(resource);
        return Task.FromResult(resource);
    }

    public Task UpdateAsync(LearningResource resource, CancellationToken ct = default)
    {
        resource.UpdatedAtUtc = DateTime.UtcNow;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        store.LearningResources.RemoveAll(r => r.Id == id);
        return Task.CompletedTask;
    }
}



public class InMemoryTranslationRepository(InMemoryStore store) : ITranslationRepository
{
    public Task<IReadOnlyList<ContentTranslation>> GetAllAsync(CancellationToken ct = default)
    {
        lock (store.Translations) return Task.FromResult<IReadOnlyList<ContentTranslation>>(store.Translations.ToList());
    }

    public Task<IReadOnlyList<ContentTranslation>> GetBySourcesAsync(IReadOnlyCollection<string> sources, CancellationToken ct = default)
    {
        var set = sources as IReadOnlySet<string> ?? sources.ToHashSet(StringComparer.Ordinal);
        lock (store.Translations)
            return Task.FromResult<IReadOnlyList<ContentTranslation>>(store.Translations.Where(t => set.Contains(t.Source)).ToList());
    }

    public Task<ContentTranslation?> GetBySourceAsync(string source, CancellationToken ct = default)
    {
        lock (store.Translations) return Task.FromResult(store.Translations.FirstOrDefault(t => t.Source == source));
    }

    public Task AddRangeAsync(IReadOnlyCollection<ContentTranslation> items, CancellationToken ct = default)
    {
        lock (store.Translations)
        {
            var existing = store.Translations.Select(t => t.Source).ToHashSet(StringComparer.Ordinal);
            store.Translations.AddRange(items.Where(i => existing.Add(i.Source)));
        }
        return Task.CompletedTask;
    }

    public Task UpdateAsync(ContentTranslation item, CancellationToken ct = default)
    {
        item.UpdatedAtUtc = DateTime.UtcNow;
        return Task.CompletedTask;
    }

    public Task UpdateRangeAsync(IReadOnlyCollection<ContentTranslation> items, CancellationToken ct = default)
    {
        foreach (var item in items) item.UpdatedAtUtc = DateTime.UtcNow;
        return Task.CompletedTask;
    }
}

public class InMemoryBatchRepository(InMemoryStore store) : IBatchRepository
{
    public Task<Batch?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(store.Batches.FirstOrDefault(b => b.Id == id && !b.IsDeleted));

    public Task<IReadOnlyList<Batch>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Batch>>(store.Batches.Where(b => !b.IsDeleted).OrderBy(b => b.Name).ToList());

    public Task<Batch> AddAsync(Batch batch, CancellationToken ct = default)
    {
        store.Batches.Add(batch);
        return Task.FromResult(batch);
    }

    public Task UpdateAsync(Batch batch, CancellationToken ct = default)
    {
        batch.UpdatedAtUtc = DateTime.UtcNow;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        store.Batches.RemoveAll(b => b.Id == id);
        return Task.CompletedTask;
    }
}

public class InMemoryWebPushSubscriptionRepository(InMemoryStore store) : IWebPushSubscriptionRepository
{
    private static readonly object Gate = new();

    public Task UpsertAsync(WebPushSubscription s, CancellationToken ct = default)
    {
        lock (Gate)
        {
            var existing = store.WebPushSubscriptions.FirstOrDefault(x => x.Endpoint == s.Endpoint);
            if (existing is null) store.WebPushSubscriptions.Add(s);
            else
            {
                existing.UserId = s.UserId;
                existing.P256dh = s.P256dh;
                existing.Auth = s.Auth;
                existing.UserAgent = s.UserAgent;
                existing.UpdatedAtUtc = DateTime.UtcNow;
            }
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<WebPushSubscription>> GetByUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
    {
        lock (Gate) return Task.FromResult<IReadOnlyList<WebPushSubscription>>(store.WebPushSubscriptions.Where(x => userIds.Contains(x.UserId)).ToList());
    }

    public Task<bool> DeleteForUserAsync(Guid userId, string endpoint, CancellationToken ct = default)
    {
        lock (Gate) return Task.FromResult(store.WebPushSubscriptions.RemoveAll(x => x.UserId == userId && x.Endpoint == endpoint) > 0);
    }

    public Task DeleteByEndpointAsync(string endpoint, CancellationToken ct = default)
    {
        lock (Gate) store.WebPushSubscriptions.RemoveAll(x => x.Endpoint == endpoint);
        return Task.CompletedTask;
    }

    public Task MarkSuccessAsync(string endpoint, CancellationToken ct = default)
    {
        lock (Gate)
            foreach (var s in store.WebPushSubscriptions.Where(x => x.Endpoint == endpoint)) s.LastSuccessAtUtc = DateTime.UtcNow;
        return Task.CompletedTask;
    }
}

public class InMemoryDailyClassRepository(InMemoryStore store) : IDailyClassRepository
{
    public Task<DailyClass?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        lock (store.DailyClasses) return Task.FromResult(store.DailyClasses.FirstOrDefault(c => c.Id == id && !c.IsDeleted));
    }

    public Task<IReadOnlyList<DailyClass>> GetAllAsync(CancellationToken ct = default)
    {
        lock (store.DailyClasses) return Task.FromResult<IReadOnlyList<DailyClass>>(store.DailyClasses.Where(c => !c.IsDeleted).ToList());
    }

    public Task<DailyClass> AddAsync(DailyClass item, CancellationToken ct = default)
    {
        lock (store.DailyClasses) store.DailyClasses.Add(item);
        return Task.FromResult(item);
    }

    public Task UpdateAsync(DailyClass item, CancellationToken ct = default)
    {
        item.UpdatedAtUtc = DateTime.UtcNow;
        return Task.CompletedTask;
    }
}
