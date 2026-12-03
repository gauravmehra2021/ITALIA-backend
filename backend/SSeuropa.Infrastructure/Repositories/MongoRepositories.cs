using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using SSeuropa.Application.Interfaces;
using SSeuropa.Domain.Common;
using SSeuropa.Domain.Entities;
using SSeuropa.Infrastructure.Persistence;

namespace SSeuropa.Infrastructure.Repositories;

internal static class MongoRepoHelpers
{
    public static async Task ReplaceAsync<T>(IMongoCollection<T> collection, T entity, CancellationToken ct)
        where T : EntityBase
    {
        entity.UpdatedAtUtc = DateTime.UtcNow;
        await collection.ReplaceOneAsync(x => x.Id == entity.Id, entity, cancellationToken: ct);
    }
}

public class MongoUserRepository(MongoDbContext db) : IUserRepository
{
    public async Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.Users.Find(u => u.Id == id).FirstOrDefaultAsync(ct);

    public async Task<User?> GetByEmailAsync(string email, CancellationToken ct = default)
    {
        var normalized = email.Trim().ToLowerInvariant();
        var exact = await db.Users.Find(u => u.Email == normalized).FirstOrDefaultAsync(ct);
        if (exact is not null) return exact;

        var regex = new BsonRegularExpression($"^{Regex.Escape(email.Trim())}$", "i");
        return await db.Users.Find(Builders<User>.Filter.Regex(u => u.Email, regex)).FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<User>> GetAllAsync(CancellationToken ct = default) =>
        await db.Users.Find(FilterDefinition<User>.Empty).ToListAsync(ct);

    public async Task<User> AddAsync(User user, CancellationToken ct = default)
    {
        user.Email = user.Email.Trim().ToLowerInvariant();
        await db.Users.InsertOneAsync(user, cancellationToken: ct);
        return user;
    }

    public Task UpdateAsync(User user, CancellationToken ct = default)
    {
        user.Email = user.Email.Trim().ToLowerInvariant();
        return MongoRepoHelpers.ReplaceAsync(db.Users, user, ct);
    }
}

public class MongoSessionRepository(MongoDbContext db) : ISessionRepository
{
    public async Task<UserSession?> GetByRefreshTokenAsync(string refreshToken, CancellationToken ct = default) =>
        await db.Sessions.Find(s => s.RefreshToken == refreshToken && !s.IsRevoked).FirstOrDefaultAsync(ct);

    public async Task<UserSession?> GetActiveByUserAsync(Guid userId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        return await db.Sessions
            .Find(s => s.UserId == userId && !s.IsRevoked && s.ExpiresAtUtc > now)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<UserSession>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        await db.Sessions.Find(s => s.UserId == userId).ToListAsync(ct);

    public async Task<UserSession> AddAsync(UserSession session, CancellationToken ct = default)
    {
        await db.Sessions.InsertOneAsync(session, cancellationToken: ct);
        return session;
    }

    public Task UpdateAsync(UserSession session, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.Sessions, session, ct);
}

public class MongoOtpRepository(MongoDbContext db) : IOtpRepository
{
    public async Task<OtpChallenge> AddAsync(OtpChallenge challenge, CancellationToken ct = default)
    {
        await db.Otps.InsertOneAsync(challenge, cancellationToken: ct);
        return challenge;
    }

    public async Task<OtpChallenge?> GetActiveAsync(Guid userId, string purpose, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        return await db.Otps
            .Find(o => o.UserId == userId && o.Purpose == purpose && !o.IsUsed && o.ExpiresAtUtc > now)
            .SortByDescending(o => o.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<OtpChallenge?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.Otps.Find(o => o.Id == id).FirstOrDefaultAsync(ct);

    public Task UpdateAsync(OtpChallenge challenge, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.Otps, challenge, ct);
}

public class MongoCourseRepository(MongoDbContext db) : ICourseRepository
{
    public async Task<Course?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.Courses.Find(c => c.Id == id).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<Course>> GetAllAsync(CancellationToken ct = default) =>
        await db.Courses.Find(FilterDefinition<Course>.Empty).ToListAsync(ct);

    public async Task<Course> AddAsync(Course course, CancellationToken ct = default)
    {
        await db.Courses.InsertOneAsync(course, cancellationToken: ct);
        return course;
    }

    public Task UpdateAsync(Course course, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.Courses, course, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default) =>
        db.Courses.DeleteOneAsync(c => c.Id == id, ct);
}

public class MongoClassRepository(MongoDbContext db) : IClassRepository
{
    public async Task<ClassSession?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.Classes.Find(c => c.Id == id).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<ClassSession>> GetAllAsync(CancellationToken ct = default) =>
        await db.Classes.Find(FilterDefinition<ClassSession>.Empty).ToListAsync(ct);

    public async Task<IReadOnlyList<ClassSession>> GetByCourseAsync(Guid courseId, CancellationToken ct = default) =>
        await db.Classes.Find(c => c.CourseId == courseId).ToListAsync(ct);

    public async Task<IReadOnlyList<ClassSession>> GetByMentorAsync(Guid mentorId, CancellationToken ct = default) =>
        await db.Classes.Find(c => c.MentorId == mentorId).ToListAsync(ct);

    public async Task<ClassSession> AddAsync(ClassSession session, CancellationToken ct = default)
    {
        await db.Classes.InsertOneAsync(session, cancellationToken: ct);
        return session;
    }

    public Task UpdateAsync(ClassSession session, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.Classes, session, ct);
}

public class MongoEnrollmentRepository(MongoDbContext db) : IEnrollmentRepository
{
    public async Task<Enrollment?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.Enrollments.Find(e => e.Id == id).FirstOrDefaultAsync(ct);

    public async Task<Enrollment?> GetByUserAndCourseAsync(Guid userId, Guid courseId, CancellationToken ct = default) =>
        await db.Enrollments.Find(e => e.UserId == userId && e.CourseId == courseId).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<Enrollment>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        await db.Enrollments.Find(e => e.UserId == userId).ToListAsync(ct);

    public async Task<IReadOnlyList<Enrollment>> GetAllAsync(CancellationToken ct = default) =>
        await db.Enrollments.Find(FilterDefinition<Enrollment>.Empty).ToListAsync(ct);

    public async Task<Enrollment> AddAsync(Enrollment enrollment, CancellationToken ct = default)
    {
        await db.Enrollments.InsertOneAsync(enrollment, cancellationToken: ct);
        return enrollment;
    }

    public Task UpdateAsync(Enrollment enrollment, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.Enrollments, enrollment, ct);
}

public class MongoMaterialRepository(MongoDbContext db) : IMaterialRepository
{
    public async Task<Material?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.Materials.Find(m => m.Id == id).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<Material>> GetByCourseAsync(Guid courseId, CancellationToken ct = default) =>
        await db.Materials.Find(m => m.CourseId == courseId).ToListAsync(ct);

    public async Task<Material> AddAsync(Material material, CancellationToken ct = default)
    {
        await db.Materials.InsertOneAsync(material, cancellationToken: ct);
        return material;
    }

    public Task UpdateAsync(Material material, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.Materials, material, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default) =>
        db.Materials.DeleteOneAsync(m => m.Id == id, ct);
}

public class MongoAssessmentRepository(MongoDbContext db) : IAssessmentRepository
{
    public async Task<Assessment?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.Assessments.Find(a => a.Id == id).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<Assessment>> GetByCourseAsync(Guid courseId, CancellationToken ct = default) =>
        await db.Assessments.Find(a => a.CourseId == courseId).ToListAsync(ct);

    public async Task<IReadOnlyList<Assessment>> GetAllAsync(CancellationToken ct = default) =>
        await db.Assessments.Find(FilterDefinition<Assessment>.Empty).ToListAsync(ct);

    public async Task<Assessment> AddAsync(Assessment assessment, CancellationToken ct = default)
    {
        await db.Assessments.InsertOneAsync(assessment, cancellationToken: ct);
        return assessment;
    }

    public async Task<TestAttempt> AddAttemptAsync(TestAttempt attempt, CancellationToken ct = default)
    {
        await db.Attempts.InsertOneAsync(attempt, cancellationToken: ct);
        return attempt;
    }

    public async Task<IReadOnlyList<TestAttempt>> GetAttemptsByUserAsync(Guid userId, CancellationToken ct = default) =>
        await db.Attempts.Find(a => a.UserId == userId).ToListAsync(ct);
}

public class MongoAttendanceRepository(MongoDbContext db) : IAttendanceRepository
{
    public async Task<AttendanceRecord?> GetAsync(Guid classSessionId, Guid userId, CancellationToken ct = default) =>
        await db.Attendance.Find(a => a.ClassSessionId == classSessionId && a.UserId == userId).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<AttendanceRecord>> GetByClassAsync(Guid classSessionId, CancellationToken ct = default) =>
        await db.Attendance.Find(a => a.ClassSessionId == classSessionId).ToListAsync(ct);

    public async Task<AttendanceRecord> UpsertAsync(AttendanceRecord record, CancellationToken ct = default)
    {
        var existing = await GetAsync(record.ClassSessionId, record.UserId, ct);
        if (existing is null)
        {
            await db.Attendance.InsertOneAsync(record, cancellationToken: ct);
            return record;
        }

        existing.Present = record.Present;
        existing.MarkedAtUtc = record.MarkedAtUtc;
        await MongoRepoHelpers.ReplaceAsync(db.Attendance, existing, ct);
        return existing;
    }
}

public class MongoProgressRepository(MongoDbContext db) : IProgressRepository
{
    public async Task<LearningProgress?> GetAsync(Guid userId, Guid courseId, CancellationToken ct = default) =>
        await db.Progress.Find(p => p.UserId == userId && p.CourseId == courseId).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<LearningProgress>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        await db.Progress.Find(p => p.UserId == userId).ToListAsync(ct);

    public async Task<IReadOnlyList<LearningProgress>> GetAllAsync(CancellationToken ct = default) =>
        await db.Progress.Find(FilterDefinition<LearningProgress>.Empty).ToListAsync(ct);

    public async Task UpsertAsync(LearningProgress progress, CancellationToken ct = default)
    {
        var existing = await GetAsync(progress.UserId, progress.CourseId, ct);
        if (existing is null)
        {
            await db.Progress.InsertOneAsync(progress, cancellationToken: ct);
            return;
        }

        existing.CompletionPercent = progress.CompletionPercent;
        existing.StreakDays = progress.StreakDays;
        existing.GrammarScore = progress.GrammarScore;
        existing.VocabularyScore = progress.VocabularyScore;
        existing.SpeakingScore = progress.SpeakingScore;
        existing.LastActivityAtUtc = progress.LastActivityAtUtc;
        await MongoRepoHelpers.ReplaceAsync(db.Progress, existing, ct);
    }
}

public class MongoSubscriptionRepository(MongoDbContext db) : ISubscriptionRepository
{
    public async Task<Subscription?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.Subscriptions.Find(s => s.Id == id).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<Subscription>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        await db.Subscriptions.Find(s => s.UserId == userId).ToListAsync(ct);

    public async Task<IReadOnlyList<Subscription>> GetAllAsync(CancellationToken ct = default) =>
        await db.Subscriptions.Find(FilterDefinition<Subscription>.Empty).ToListAsync(ct);

    public async Task<Subscription> AddAsync(Subscription subscription, CancellationToken ct = default)
    {
        await db.Subscriptions.InsertOneAsync(subscription, cancellationToken: ct);
        return subscription;
    }

    public Task UpdateAsync(Subscription subscription, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.Subscriptions, subscription, ct);
}

public class MongoPaymentRepository(MongoDbContext db) : IPaymentRepository
{
    public async Task<IReadOnlyList<Payment>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        await db.Payments.Find(p => p.UserId == userId).ToListAsync(ct);

    public async Task<IReadOnlyList<Payment>> GetAllAsync(CancellationToken ct = default) =>
        await db.Payments.Find(FilterDefinition<Payment>.Empty).ToListAsync(ct);

    public async Task<Payment> AddAsync(Payment payment, CancellationToken ct = default)
    {
        await db.Payments.InsertOneAsync(payment, cancellationToken: ct);
        return payment;
    }

    public Task UpdateAsync(Payment payment, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.Payments, payment, ct);
}

public class MongoCertificateRepository(MongoDbContext db) : ICertificateRepository
{
    public async Task<Certificate?> GetByCodeAsync(string code, CancellationToken ct = default)
    {
        var regex = new BsonRegularExpression($"^{Regex.Escape(code.Trim())}$", "i");
        return await db.Certificates.Find(Builders<Certificate>.Filter.Regex(c => c.CertificateCode, regex)).FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<Certificate>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        await db.Certificates.Find(c => c.UserId == userId).ToListAsync(ct);

    public async Task<IReadOnlyList<Certificate>> GetAllAsync(CancellationToken ct = default) =>
        await db.Certificates.Find(FilterDefinition<Certificate>.Empty).ToListAsync(ct);

    public async Task<Certificate> AddAsync(Certificate certificate, CancellationToken ct = default)
    {
        await db.Certificates.InsertOneAsync(certificate, cancellationToken: ct);
        return certificate;
    }
}

/// <summary>
/// Every query is filtered by the recipient (UserId) and skips deleted rows; indexes on
/// (UserId, IsDeleted, CreatedAtUtc) and (UserId, IsRead, IsDeleted) keep the bell and lists fast.
/// A unique index on (UserId, DedupKey) makes sure the same event never reaches someone twice, even
/// when two requests race.
/// </summary>
public class MongoNotificationRepository(MongoDbContext db) : INotificationRepository
{
    private static readonly FilterDefinitionBuilder<Notification> F = Builders<Notification>.Filter;

    private static FilterDefinition<Notification> Mine(Guid userId) =>
        F.Eq(n => n.UserId, userId) & F.Eq(n => n.IsDeleted, false);

    public async Task<IReadOnlyList<Notification>> GetByUserAsync(Guid userId, int limit = 200, CancellationToken ct = default) =>
        await db.Notifications.Find(Mine(userId))
            .SortByDescending(n => n.CreatedAtUtc)
            .Limit(Math.Clamp(limit, 1, 500))
            .ToListAsync(ct);

    public async Task<(IReadOnlyList<Notification> Items, int Total)> GetPageAsync(Guid userId, bool unreadOnly, int skip, int take, CancellationToken ct = default)
    {
        var filter = Mine(userId);
        if (unreadOnly) filter &= F.Eq(n => n.IsRead, false);
        var total = await db.Notifications.CountDocumentsAsync(filter, cancellationToken: ct);
        var items = await db.Notifications.Find(filter)
            .SortByDescending(n => n.CreatedAtUtc)
            .Skip(Math.Max(skip, 0))
            .Limit(Math.Clamp(take, 1, 100))
            .ToListAsync(ct);
        return (items, (int)total);
    }

    public async Task<int> CountUnreadAsync(Guid userId, CancellationToken ct = default) =>
        (int)await db.Notifications.CountDocumentsAsync(Mine(userId) & F.Eq(n => n.IsRead, false), cancellationToken: ct);

    public async Task<Notification?> GetForUserAsync(Guid id, Guid userId, CancellationToken ct = default) =>
        await db.Notifications.Find(Mine(userId) & F.Eq(n => n.Id, id)).FirstOrDefaultAsync(ct);

    public async Task<Notification> AddAsync(Notification notification, CancellationToken ct = default)
    {
        await db.Notifications.InsertOneAsync(notification, cancellationToken: ct);
        return notification;
    }

    public async Task<IReadOnlyList<Notification>> AddManyAsync(IReadOnlyList<Notification> notifications, CancellationToken ct = default)
    {
        if (notifications.Count == 0) return [];
        try
        {
            // Unordered: one duplicate (same person, same DedupKey) doesn't stop the others.
            await db.Notifications.InsertManyAsync(notifications, new InsertManyOptions { IsOrdered = false }, ct);
            return notifications;
        }
        catch (MongoBulkWriteException<Notification> ex) when (ex.WriteErrors.All(e => e.Category == ServerErrorCategory.DuplicateKey))
        {
            var skipped = ex.WriteErrors.Select(e => e.Index).ToHashSet();
            return notifications.Where((_, i) => !skipped.Contains(i)).ToList();
        }
    }

    public async Task<IReadOnlySet<Guid>> GetUsersWithDedupKeyAsync(string dedupKey, IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
    {
        if (userIds.Count == 0) return new HashSet<Guid>();
        var ids = userIds.Select(id => (Guid?)id).ToList();
        var found = await db.Notifications
            .Find(F.Eq(n => n.DedupKey, dedupKey) & F.In(n => n.UserId, ids))
            .Project(n => n.UserId)
            .ToListAsync(ct);
        return found.Where(id => id.HasValue).Select(id => id!.Value).ToHashSet();
    }

    public async Task<bool> MarkReadAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var result = await db.Notifications.UpdateOneAsync(
            Mine(userId) & F.Eq(n => n.Id, id) & F.Eq(n => n.IsRead, false),
            Builders<Notification>.Update.Set(n => n.IsRead, true).Set(n => n.ReadAtUtc, now).Set(n => n.UpdatedAtUtc, now),
            cancellationToken: ct);
        return result.ModifiedCount > 0;
    }

    public async Task<int> MarkAllReadAsync(Guid userId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var result = await db.Notifications.UpdateManyAsync(
            Mine(userId) & F.Eq(n => n.IsRead, false),
            Builders<Notification>.Update.Set(n => n.IsRead, true).Set(n => n.ReadAtUtc, now).Set(n => n.UpdatedAtUtc, now),
            cancellationToken: ct);
        return (int)result.ModifiedCount;
    }

    public async Task<bool> DeleteAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var result = await db.Notifications.UpdateOneAsync(
            Mine(userId) & F.Eq(n => n.Id, id),
            Builders<Notification>.Update.Set(n => n.IsDeleted, true).Set(n => n.DeletedAtUtc, now),
            cancellationToken: ct);
        return result.ModifiedCount > 0;
    }

    public async Task<int> DeleteReadAsync(Guid userId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var result = await db.Notifications.UpdateManyAsync(
            Mine(userId) & F.Eq(n => n.IsRead, true),
            Builders<Notification>.Update.Set(n => n.IsDeleted, true).Set(n => n.DeletedAtUtc, now),
            cancellationToken: ct);
        return (int)result.ModifiedCount;
    }

    public async Task<IReadOnlyList<(Guid UserId, Guid NotificationId, bool WasUnread)>> DeleteByBroadcastAsync(Guid broadcastId, CancellationToken ct = default)
    {
        var filter = F.Eq(n => n.BroadcastId, broadcastId) & F.Eq(n => n.IsDeleted, false);
        var visible = await db.Notifications.Find(filter).Project(n => new { n.Id, n.UserId, n.IsRead }).ToListAsync(ct);
        if (visible.Count == 0) return [];
        await db.Notifications.UpdateManyAsync(filter,
            Builders<Notification>.Update.Set(n => n.IsDeleted, true).Set(n => n.DeletedAtUtc, DateTime.UtcNow), cancellationToken: ct);
        return visible.Where(v => v.UserId.HasValue).Select(v => (v.UserId!.Value, v.Id, !v.IsRead)).ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, (int Delivered, int Read)>> GetBroadcastStatsAsync(IReadOnlyCollection<Guid> broadcastIds, CancellationToken ct = default)
    {
        if (broadcastIds.Count == 0) return new Dictionary<Guid, (int, int)>();
        var ids = broadcastIds.Select(id => (Guid?)id).ToList();
        var rows = await db.Notifications.Aggregate()
            .Match(F.In(n => n.BroadcastId, ids))
            .Group(n => n.BroadcastId, g => new { Id = g.Key, Delivered = g.Count(), Read = g.Sum(n => n.IsRead ? 1 : 0) })
            .ToListAsync(ct);
        return rows.Where(r => r.Id.HasValue).ToDictionary(r => r.Id!.Value, r => (r.Delivered, r.Read));
    }
}

public class MongoNotificationBroadcastRepository(MongoDbContext db) : INotificationBroadcastRepository
{
    public async Task<NotificationBroadcast> AddAsync(NotificationBroadcast broadcast, CancellationToken ct = default)
    {
        await db.NotificationBroadcasts.InsertOneAsync(broadcast, cancellationToken: ct);
        return broadcast;
    }

    public Task UpdateAsync(NotificationBroadcast broadcast, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.NotificationBroadcasts, broadcast, ct);

    public async Task<NotificationBroadcast?> GetByClientRequestIdAsync(Guid senderUserId, string clientRequestId, CancellationToken ct = default) =>
        await db.NotificationBroadcasts.Find(b => b.SenderUserId == senderUserId && b.ClientRequestId == clientRequestId).FirstOrDefaultAsync(ct);

    public async Task<NotificationBroadcast?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.NotificationBroadcasts.Find(b => b.Id == id && !b.IsDeleted).FirstOrDefaultAsync(ct);

    public async Task<(IReadOnlyList<NotificationBroadcast> Items, int Total)> GetPageAsync(Guid? senderUserId, int skip, int take, CancellationToken ct = default)
    {
        var filter = senderUserId is { } id
            ? Builders<NotificationBroadcast>.Filter.Eq(b => b.SenderUserId, id)
            : Builders<NotificationBroadcast>.Filter.Empty;
        filter &= Builders<NotificationBroadcast>.Filter.Eq(b => b.IsDeleted, false);
        var total = await db.NotificationBroadcasts.CountDocumentsAsync(filter, cancellationToken: ct);
        var items = await db.NotificationBroadcasts.Find(filter)
            .SortByDescending(b => b.CreatedAtUtc)
            .Skip(Math.Max(skip, 0))
            .Limit(Math.Clamp(take, 1, 100))
            .ToListAsync(ct);
        return (items, (int)total);
    }
}

public class MongoAnnouncementRepository(MongoDbContext db) : IAnnouncementRepository
{
    public async Task<IReadOnlyList<Announcement>> GetPublishedAsync(CancellationToken ct = default) =>
        await db.Announcements
            .Find(a => a.IsPublished)
            .SortByDescending(a => a.CreatedAtUtc)
            .ToListAsync(ct);

    public async Task<Announcement> AddAsync(Announcement announcement, CancellationToken ct = default)
    {
        await db.Announcements.InsertOneAsync(announcement, cancellationToken: ct);
        return announcement;
    }
}

public class MongoSupportTicketRepository(MongoDbContext db) : ISupportTicketRepository
{
    public async Task<SupportTicket?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.Tickets.Find(t => t.Id == id).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<SupportTicket>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        await db.Tickets.Find(t => t.UserId == userId).ToListAsync(ct);

    public async Task<IReadOnlyList<SupportTicket>> GetAllAsync(CancellationToken ct = default) =>
        await db.Tickets.Find(FilterDefinition<SupportTicket>.Empty).ToListAsync(ct);

    public async Task<SupportTicket> AddAsync(SupportTicket ticket, CancellationToken ct = default)
    {
        await db.Tickets.InsertOneAsync(ticket, cancellationToken: ct);
        return ticket;
    }

    public Task UpdateAsync(SupportTicket ticket, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.Tickets, ticket, ct);
}

public class MongoAuditLogRepository(MongoDbContext db) : IAuditLogRepository
{
    public Task AddAsync(AuditLog log, CancellationToken ct = default) =>
        db.AuditLogs.InsertOneAsync(log, cancellationToken: ct);

    public async Task<IReadOnlyList<AuditLog>> GetRecentAsync(int take = 50, CancellationToken ct = default) =>
        await db.AuditLogs
            .Find(FilterDefinition<AuditLog>.Empty)
            .SortByDescending(a => a.CreatedAtUtc)
            .Limit(take)
            .ToListAsync(ct);

    private static FilterDefinition<AuditLog> Range(DateTime? from, DateTime? to)
    {
        var f = Builders<AuditLog>.Filter;
        var filter = f.Empty;
        if (from is not null) filter &= f.Gte(a => a.CreatedAtUtc, from.Value);
        if (to is not null) filter &= f.Lt(a => a.CreatedAtUtc, to.Value);
        return filter;
    }

    public async Task<IReadOnlyList<AuditLog>> GetRangeAsync(DateTime? fromUtc, DateTime? toUtc, int take, CancellationToken ct = default) =>
        await db.AuditLogs
            .Find(Range(fromUtc, toUtc))
            .SortByDescending(a => a.CreatedAtUtc)
            .Limit(take)
            .ToListAsync(ct);

    public async Task<long> DeleteRangeAsync(DateTime? fromUtc, DateTime? toUtc, CancellationToken ct = default) =>
        (await db.AuditLogs.DeleteManyAsync(Range(fromUtc, toUtc), ct)).DeletedCount;

    public async Task<long> DeleteManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default) =>
        (await db.AuditLogs.DeleteManyAsync(Builders<AuditLog>.Filter.In(a => a.Id, ids), ct)).DeletedCount;
}

public class MongoAiSessionRepository(MongoDbContext db) : IAiSessionRepository
{
    public async Task<AiSession> AddAsync(AiSession session, CancellationToken ct = default)
    {
        await db.AiSessions.InsertOneAsync(session, cancellationToken: ct);
        return session;
    }

    public async Task<IReadOnlyList<AiSession>> GetByUserAsync(Guid userId, CancellationToken ct = default) =>
        await db.AiSessions
            .Find(s => s.UserId == userId)
            .SortByDescending(s => s.CreatedAtUtc)
            .ToListAsync(ct);
}

public class MongoEnquiryRepository(MongoDbContext db) : IEnquiryRepository
{
    public async Task<Enquiry?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.Enquiries.Find(e => e.Id == id).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<Enquiry>> GetAllAsync(CancellationToken ct = default) =>
        await db.Enquiries
            .Find(FilterDefinition<Enquiry>.Empty)
            .SortByDescending(e => e.CreatedAtUtc)
            .ToListAsync(ct);

    public async Task<Enquiry> AddAsync(Enquiry enquiry, CancellationToken ct = default)
    {
        await db.Enquiries.InsertOneAsync(enquiry, cancellationToken: ct);
        return enquiry;
    }

    public Task UpdateAsync(Enquiry enquiry, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.Enquiries, enquiry, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default) =>
        db.Enquiries.DeleteOneAsync(e => e.Id == id, ct);
}

public class MongoAssignmentRepository(MongoDbContext db) : IAssignmentRepository
{
    public async Task<Assignment?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.Assignments.Find(a => a.Id == id && !a.IsDeleted).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<Assignment>> GetByCourseAsync(Guid courseId, CancellationToken ct = default) =>
        await db.Assignments.Find(a => a.CourseId == courseId && !a.IsDeleted && a.IsActive).ToListAsync(ct);

    public async Task<IReadOnlyList<Assignment>> GetActiveDueBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct = default) =>
        await db.Assignments.Find(a => !a.IsDeleted && a.IsActive && a.DueDateUtc >= fromUtc && a.DueDateUtc < toUtc).ToListAsync(ct);

    public async Task<Assignment> AddAsync(Assignment assignment, CancellationToken ct = default)
    {
        await db.Assignments.InsertOneAsync(assignment, cancellationToken: ct);
        return assignment;
    }

    public Task UpdateAsync(Assignment assignment, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.Assignments, assignment, ct);

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var assignment = await db.Assignments.Find(a => a.Id == id).FirstOrDefaultAsync(ct);
        if (assignment is not null)
        {
            assignment.IsDeleted = true;
            assignment.DeletedAtUtc = DateTime.UtcNow;
            await MongoRepoHelpers.ReplaceAsync(db.Assignments, assignment, ct);
        }
    }

    public async Task<AssignmentSubmission?> GetSubmissionByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.AssignmentSubmissions.Find(s => s.Id == id).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<AssignmentSubmission>> GetSubmissionsByAssignmentAsync(Guid assignmentId, CancellationToken ct = default) =>
        await db.AssignmentSubmissions.Find(s => s.AssignmentId == assignmentId).SortByDescending(s => s.SubmittedAtUtc).ToListAsync(ct);

    public async Task<IReadOnlyList<AssignmentSubmission>> GetSubmissionsByStudentAsync(Guid studentId, CancellationToken ct = default) =>
        await db.AssignmentSubmissions.Find(s => s.StudentId == studentId).SortByDescending(s => s.SubmittedAtUtc).ToListAsync(ct);

    public async Task<AssignmentSubmission?> GetStudentSubmissionForAssignmentAsync(Guid assignmentId, Guid studentId, CancellationToken ct = default) =>
        await db.AssignmentSubmissions.Find(s => s.AssignmentId == assignmentId && s.StudentId == studentId).FirstOrDefaultAsync(ct);

    public async Task<AssignmentSubmission> AddSubmissionAsync(AssignmentSubmission submission, CancellationToken ct = default)
    {
        await db.AssignmentSubmissions.InsertOneAsync(submission, cancellationToken: ct);
        return submission;
    }

    public Task UpdateSubmissionAsync(AssignmentSubmission submission, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.AssignmentSubmissions, submission, ct);
}

public class MongoLearningResourceRepository(MongoDbContext db) : ILearningResourceRepository
{
    public async Task<LearningResource?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.LearningResources.Find(r => r.Id == id).FirstOrDefaultAsync(ct);

    public async Task<LearningResource?> GetByObjectKeyAsync(string objectKey, CancellationToken ct = default) =>
        await db.LearningResources.Find(r => r.ObjectKey == objectKey).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<LearningResource>> GetByCourseAsync(Guid courseId, CancellationToken ct = default) =>
        await db.LearningResources.Find(r => r.CourseId == courseId).ToListAsync(ct);

    public async Task<LearningResource> AddAsync(LearningResource resource, CancellationToken ct = default)
    {
        await db.LearningResources.InsertOneAsync(resource, cancellationToken: ct);
        return resource;
    }

    public Task UpdateAsync(LearningResource resource, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.LearningResources, resource, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default) =>
        db.LearningResources.DeleteOneAsync(r => r.Id == id, ct);
}




public class MongoTranslationRepository(MongoDbContext db) : ITranslationRepository
{
    public async Task<IReadOnlyList<ContentTranslation>> GetAllAsync(CancellationToken ct = default) =>
        await db.Translations.Find(FilterDefinition<ContentTranslation>.Empty).ToListAsync(ct);

    public async Task<IReadOnlyList<ContentTranslation>> GetBySourcesAsync(IReadOnlyCollection<string> sources, CancellationToken ct = default)
    {
        if (sources.Count == 0) return [];
        return await db.Translations.Find(Builders<ContentTranslation>.Filter.In(t => t.Source, sources)).ToListAsync(ct);
    }

    public async Task<ContentTranslation?> GetBySourceAsync(string source, CancellationToken ct = default) =>
        await db.Translations.Find(t => t.Source == source).FirstOrDefaultAsync(ct);

    public async Task AddRangeAsync(IReadOnlyCollection<ContentTranslation> items, CancellationToken ct = default)
    {
        if (items.Count == 0) return;
        // Unordered: a text added meanwhile by another instance doesn't stop the rest.
        try
        {
            await db.Translations.InsertManyAsync(items, new InsertManyOptions { IsOrdered = false }, ct);
        }
        catch (MongoBulkWriteException<ContentTranslation> ex) when (ex.WriteErrors.All(e => e.Category == ServerErrorCategory.DuplicateKey))
        {
        }
    }

    public Task UpdateAsync(ContentTranslation item, CancellationToken ct = default)
    {
        item.UpdatedAtUtc = DateTime.UtcNow;
        return db.Translations.ReplaceOneAsync(t => t.Id == item.Id, item, cancellationToken: ct);
    }

    public async Task UpdateRangeAsync(IReadOnlyCollection<ContentTranslation> items, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        foreach (var chunk in items.Chunk(500))
        {
            var models = chunk.Select(item =>
            {
                item.UpdatedAtUtc = now;
                return new ReplaceOneModel<ContentTranslation>(Builders<ContentTranslation>.Filter.Eq(t => t.Id, item.Id), item);
            }).ToList();
            await db.Translations.BulkWriteAsync(models, new BulkWriteOptions { IsOrdered = false }, ct);
        }
    }
}

public class MongoBatchRepository(MongoDbContext db) : IBatchRepository
{
    public async Task<Batch?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.Batches.Find(b => b.Id == id && !b.IsDeleted).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<Batch>> GetAllAsync(CancellationToken ct = default) =>
        await db.Batches.Find(b => !b.IsDeleted).SortBy(b => b.Name).ToListAsync(ct);

    public async Task<Batch> AddAsync(Batch batch, CancellationToken ct = default)
    {
        await db.Batches.InsertOneAsync(batch, cancellationToken: ct);
        return batch;
    }

    public Task UpdateAsync(Batch batch, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.Batches, batch, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default) =>
        db.Batches.DeleteOneAsync(b => b.Id == id, ct);
}

public class MongoWebPushSubscriptionRepository(MongoDbContext db) : IWebPushSubscriptionRepository
{
    public Task UpsertAsync(WebPushSubscription s, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var update = Builders<WebPushSubscription>.Update
            .Set(x => x.UserId, s.UserId)
            .Set(x => x.P256dh, s.P256dh)
            .Set(x => x.Auth, s.Auth)
            .Set(x => x.UserAgent, s.UserAgent)
            .Set(x => x.UpdatedAtUtc, now)
            .SetOnInsert(x => x.Id, s.Id)
            .SetOnInsert(x => x.CreatedAtUtc, now)
            .SetOnInsert(x => x.IsDeleted, false);
        return db.WebPushSubscriptions.UpdateOneAsync(x => x.Endpoint == s.Endpoint, update, new UpdateOptions { IsUpsert = true }, ct);
    }

    public async Task<IReadOnlyList<WebPushSubscription>> GetByUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) =>
        userIds.Count == 0 ? [] : await db.WebPushSubscriptions.Find(Builders<WebPushSubscription>.Filter.In(x => x.UserId, userIds)).ToListAsync(ct);

    public async Task<bool> DeleteForUserAsync(Guid userId, string endpoint, CancellationToken ct = default) =>
        (await db.WebPushSubscriptions.DeleteOneAsync(x => x.UserId == userId && x.Endpoint == endpoint, ct)).DeletedCount > 0;

    public Task DeleteByEndpointAsync(string endpoint, CancellationToken ct = default) =>
        db.WebPushSubscriptions.DeleteOneAsync(x => x.Endpoint == endpoint, ct);

    public Task MarkSuccessAsync(string endpoint, CancellationToken ct = default) =>
        db.WebPushSubscriptions.UpdateOneAsync(x => x.Endpoint == endpoint,
            Builders<WebPushSubscription>.Update.Set(x => x.LastSuccessAtUtc, DateTime.UtcNow), cancellationToken: ct);
}

public class MongoDailyClassRepository(MongoDbContext db) : IDailyClassRepository
{
    public async Task<DailyClass?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await db.DailyClasses.Find(c => c.Id == id && !c.IsDeleted).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<DailyClass>> GetAllAsync(CancellationToken ct = default) =>
        await db.DailyClasses.Find(c => !c.IsDeleted).ToListAsync(ct);

    public async Task<DailyClass> AddAsync(DailyClass item, CancellationToken ct = default)
    {
        await db.DailyClasses.InsertOneAsync(item, cancellationToken: ct);
        return item;
    }

    public Task UpdateAsync(DailyClass item, CancellationToken ct = default) =>
        MongoRepoHelpers.ReplaceAsync(db.DailyClasses, item, ct);
}
