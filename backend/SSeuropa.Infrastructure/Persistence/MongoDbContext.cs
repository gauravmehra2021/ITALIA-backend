using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Conventions;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using SSeuropa.Domain.Entities;

namespace SSeuropa.Infrastructure.Persistence;

public sealed class MongoDbOptions
{
    public string ConnectionString { get; set; } = string.Empty;
    public string DatabaseName { get; set; } = "sseuropa";
    public bool SeedDemoDataOnEmpty { get; set; } = true;
}

public sealed class MongoDbContext
{
    private static int _conventionsRegistered;

    public IMongoClient Client { get; }
    public IMongoDatabase Database { get; }

    public MongoDbContext(MongoDbOptions options)
    {
        EnsureBsonConventions();

        var mongoUrl = MongoUrl.Create(options.ConnectionString);
        var settings = MongoClientSettings.FromUrl(mongoUrl);
        settings.RetryReads = true;
        settings.RetryWrites = true;
        settings.ConnectTimeout = TimeSpan.FromSeconds(20);
        settings.SocketTimeout = TimeSpan.FromSeconds(30);
        if (settings.UseTls)
        {
            settings.SslSettings ??= new SslSettings();
            settings.SslSettings.CheckCertificateRevocation = false;
        }

        var dbName = !string.IsNullOrWhiteSpace(mongoUrl.DatabaseName)
            ? mongoUrl.DatabaseName
            : options.DatabaseName;

        Client = new MongoClient(settings);
        Database = Client.GetDatabase(dbName);
    }

    public IMongoCollection<User> Users => Database.GetCollection<User>("users");
    public IMongoCollection<UserSession> Sessions => Database.GetCollection<UserSession>("user_sessions");
    public IMongoCollection<OtpChallenge> Otps => Database.GetCollection<OtpChallenge>("otp_challenges");
    public IMongoCollection<Course> Courses => Database.GetCollection<Course>("courses");
    public IMongoCollection<ClassSession> Classes => Database.GetCollection<ClassSession>("class_sessions");
    public IMongoCollection<Enrollment> Enrollments => Database.GetCollection<Enrollment>("enrollments");
    public IMongoCollection<Material> Materials => Database.GetCollection<Material>("materials");
    public IMongoCollection<CourseUnit> CourseUnits => Database.GetCollection<CourseUnit>("course_units");
    public IMongoCollection<CourseModule> CourseModules => Database.GetCollection<CourseModule>("course_modules");
    public IMongoCollection<Lesson> Lessons => Database.GetCollection<Lesson>("lessons");
    public IMongoCollection<LessonProgress> LessonProgress => Database.GetCollection<LessonProgress>("lesson_progress");
    public IMongoCollection<Assessment> Assessments => Database.GetCollection<Assessment>("assessments");
    public IMongoCollection<TestAttempt> Attempts => Database.GetCollection<TestAttempt>("test_attempts");
    public IMongoCollection<AttendanceRecord> Attendance => Database.GetCollection<AttendanceRecord>("attendance_records");
    public IMongoCollection<LearningProgress> Progress => Database.GetCollection<LearningProgress>("learning_progress");
    public IMongoCollection<Subscription> Subscriptions => Database.GetCollection<Subscription>("subscriptions");
    public IMongoCollection<Payment> Payments => Database.GetCollection<Payment>("payments");
    public IMongoCollection<Certificate> Certificates => Database.GetCollection<Certificate>("certificates");
    public IMongoCollection<Notification> Notifications => Database.GetCollection<Notification>("notifications");
    public IMongoCollection<Announcement> Announcements => Database.GetCollection<Announcement>("announcements");
    public IMongoCollection<NotificationBroadcast> NotificationBroadcasts => Database.GetCollection<NotificationBroadcast>("notification_broadcasts");
    public IMongoCollection<WebPushSubscription> WebPushSubscriptions => Database.GetCollection<WebPushSubscription>("web_push_subscriptions");
    public IMongoCollection<SupportTicket> Tickets => Database.GetCollection<SupportTicket>("support_tickets");
    public IMongoCollection<AuditLog> AuditLogs => Database.GetCollection<AuditLog>("audit_logs");
    public IMongoCollection<AiSession> AiSessions => Database.GetCollection<AiSession>("ai_sessions");
    public IMongoCollection<Enquiry> Enquiries => Database.GetCollection<Enquiry>("enquiries");
    public IMongoCollection<Batch> Batches => Database.GetCollection<Batch>("batches");
    public IMongoCollection<DailyClass> DailyClasses => Database.GetCollection<DailyClass>("daily_classes");
    public IMongoCollection<ContentTranslation> Translations => Database.GetCollection<ContentTranslation>("content_translations");
    public IMongoCollection<Assignment> Assignments => Database.GetCollection<Assignment>("assignments");
    public IMongoCollection<AssignmentSubmission> AssignmentSubmissions => Database.GetCollection<AssignmentSubmission>("assignment_submissions");
    public IMongoCollection<LearningResource> LearningResources => Database.GetCollection<LearningResource>("learning_resources");

    public async Task EnsureIndexesAsync(CancellationToken ct = default)
    {
        await CourseUnits.Indexes.CreateOneAsync(
            new CreateIndexModel<CourseUnit>(Builders<CourseUnit>.IndexKeys.Ascending(u => u.CourseId).Ascending(u => u.Order)),
            cancellationToken: ct);
        await Lessons.Indexes.CreateOneAsync(
            new CreateIndexModel<Lesson>(Builders<Lesson>.IndexKeys.Ascending(l => l.UnitId).Ascending(l => l.Order)),
            cancellationToken: ct);
        await Lessons.Indexes.CreateOneAsync(
            new CreateIndexModel<Lesson>(Builders<Lesson>.IndexKeys.Ascending(l => l.CourseId)),
            cancellationToken: ct);
        await LessonProgress.Indexes.CreateOneAsync(
            new CreateIndexModel<LessonProgress>(
                Builders<LessonProgress>.IndexKeys.Ascending(p => p.UserId).Ascending(p => p.LessonId),
                new CreateIndexOptions { Unique = true }),
            cancellationToken: ct);
        await LessonProgress.Indexes.CreateOneAsync(
            new CreateIndexModel<LessonProgress>(Builders<LessonProgress>.IndexKeys.Ascending(p => p.CourseId)),
            cancellationToken: ct);

        await Users.Indexes.CreateOneAsync(
            new CreateIndexModel<User>(
                Builders<User>.IndexKeys.Ascending(u => u.Email),
                new CreateIndexOptions { Unique = true }),
            cancellationToken: ct);

        await Sessions.Indexes.CreateManyAsync([
            new CreateIndexModel<UserSession>(Builders<UserSession>.IndexKeys.Ascending(s => s.RefreshToken)),
            new CreateIndexModel<UserSession>(Builders<UserSession>.IndexKeys.Ascending(s => s.UserId).Ascending(s => s.IsRevoked))
        ], ct);

        await Otps.Indexes.CreateOneAsync(
            new CreateIndexModel<OtpChallenge>(
                Builders<OtpChallenge>.IndexKeys
                    .Ascending(o => o.UserId)
                    .Ascending(o => o.Purpose)
                    .Ascending(o => o.IsUsed)),
            cancellationToken: ct);

        await Enrollments.Indexes.CreateOneAsync(
            new CreateIndexModel<Enrollment>(
                Builders<Enrollment>.IndexKeys.Ascending(e => e.UserId).Ascending(e => e.CourseId),
                new CreateIndexOptions { Unique = true }),
            cancellationToken: ct);

        await Attendance.Indexes.CreateOneAsync(
            new CreateIndexModel<AttendanceRecord>(
                Builders<AttendanceRecord>.IndexKeys.Ascending(a => a.ClassSessionId).Ascending(a => a.UserId),
                new CreateIndexOptions { Unique = true }),
            cancellationToken: ct);

        await Progress.Indexes.CreateOneAsync(
            new CreateIndexModel<LearningProgress>(
                Builders<LearningProgress>.IndexKeys.Ascending(p => p.UserId).Ascending(p => p.CourseId),
                new CreateIndexOptions { Unique = true }),
            cancellationToken: ct);

        await Certificates.Indexes.CreateOneAsync(
            new CreateIndexModel<Certificate>(
                Builders<Certificate>.IndexKeys.Ascending(c => c.CertificateCode),
                new CreateIndexOptions { Unique = true }),
            cancellationToken: ct);

        await Enquiries.Indexes.CreateManyAsync([
            new CreateIndexModel<Enquiry>(Builders<Enquiry>.IndexKeys.Descending(e => e.CreatedAtUtc)),
            new CreateIndexModel<Enquiry>(Builders<Enquiry>.IndexKeys.Ascending(e => e.Status).Descending(e => e.CreatedAtUtc))
        ], ct);

        await Translations.Indexes.CreateOneAsync(
            new CreateIndexModel<ContentTranslation>(
                Builders<ContentTranslation>.IndexKeys.Ascending(t => t.Source),
                new CreateIndexOptions { Unique = true }),
            cancellationToken: ct);

        await Notifications.Indexes.CreateManyAsync([
            new CreateIndexModel<Notification>(
                Builders<Notification>.IndexKeys.Ascending(n => n.UserId).Descending(n => n.CreatedAtUtc)),
            // A person's list (newest first) and unread count.
            new CreateIndexModel<Notification>(
                Builders<Notification>.IndexKeys.Ascending(n => n.UserId).Ascending(n => n.IsDeleted).Descending(n => n.CreatedAtUtc),
                new CreateIndexOptions { Name = "user_list" }),
            new CreateIndexModel<Notification>(
                Builders<Notification>.IndexKeys.Ascending(n => n.UserId).Ascending(n => n.IsRead).Ascending(n => n.IsDeleted),
                new CreateIndexOptions { Name = "user_unread" }),
            // The same event reaches each person once (rows without a key are not affected).
            new CreateIndexModel<Notification>(
                Builders<Notification>.IndexKeys.Ascending(n => n.UserId).Ascending(n => n.DedupKey),
                new CreateIndexOptions<Notification>
                {
                    Name = "user_dedup",
                    Unique = true,
                    PartialFilterExpression = Builders<Notification>.Filter.Type(n => n.DedupKey, BsonType.String)
                }),
            // Read statistics of an announcement.
            new CreateIndexModel<Notification>(
                Builders<Notification>.IndexKeys.Ascending(n => n.BroadcastId),
                new CreateIndexOptions<Notification>
                {
                    Name = "broadcast",
                    // Guids are stored as binary (GuidRepresentation.Standard); rows without an announcement are left out.
                    PartialFilterExpression = Builders<Notification>.Filter.Type(n => n.BroadcastId, BsonType.Binary)
                })
        ], ct);

        await NotificationBroadcasts.Indexes.CreateManyAsync([
            new CreateIndexModel<NotificationBroadcast>(Builders<NotificationBroadcast>.IndexKeys.Descending(b => b.CreatedAtUtc)),
            new CreateIndexModel<NotificationBroadcast>(
                Builders<NotificationBroadcast>.IndexKeys.Ascending(b => b.SenderUserId).Descending(b => b.CreatedAtUtc)),
            new CreateIndexModel<NotificationBroadcast>(
                Builders<NotificationBroadcast>.IndexKeys.Ascending(b => b.SenderUserId).Ascending(b => b.ClientRequestId),
                new CreateIndexOptions<NotificationBroadcast>
                {
                    Unique = true,
                    PartialFilterExpression = Builders<NotificationBroadcast>.Filter.Type(b => b.ClientRequestId, BsonType.String)
                })
        ], ct);

        await Assignments.Indexes.CreateOneAsync(
            new CreateIndexModel<Assignment>(Builders<Assignment>.IndexKeys.Ascending(a => a.DueDateUtc)),
            cancellationToken: ct);

        await WebPushSubscriptions.Indexes.CreateManyAsync([
            new CreateIndexModel<WebPushSubscription>(Builders<WebPushSubscription>.IndexKeys.Ascending(s => s.Endpoint), new CreateIndexOptions { Unique = true }),
            new CreateIndexModel<WebPushSubscription>(Builders<WebPushSubscription>.IndexKeys.Ascending(s => s.UserId))
        ], ct);

        await AuditLogs.Indexes.CreateOneAsync(
            new CreateIndexModel<AuditLog>(Builders<AuditLog>.IndexKeys.Descending(a => a.CreatedAtUtc)),
            cancellationToken: ct);
    }

    private static void EnsureBsonConventions()
    {
        if (Interlocked.Exchange(ref _conventionsRegistered, 1) == 1)
        {
            return;
        }

        BsonSerializer.TryRegisterSerializer(new GuidSerializer(GuidRepresentation.Standard));

        var pack = new ConventionPack
        {
            new EnumRepresentationConvention(BsonType.String),
            new IgnoreExtraElementsConvention(true)
        };
        ConventionRegistry.Register("SSeuropaConventions", pack, _ => true);
    }
}

