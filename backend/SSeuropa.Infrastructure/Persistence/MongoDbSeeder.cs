using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using SSeuropa.Application.Interfaces;

namespace SSeuropa.Infrastructure.Persistence;

public sealed class MongoDbInitializer(
    MongoDbContext db,
    MongoDbOptions options,
    IPasswordHasher hasher,
    IConfiguration configuration,
    ILogger<MongoDbInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.EnsureIndexesAsync(cancellationToken);

            if (options.SeedDemoDataOnEmpty)
            {
                await SeedIfEmptyAsync(cancellationToken);
            }

            try
            {
                await EnsureSuperAdminAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not ensure SuperAdmin on startup (transient connection reset).");
            }

            try
            {
                await EnsureDemoStudentAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not ensure DemoStudent on startup (transient connection reset).");
            }

            logger.LogInformation("MongoDB ready on database '{DatabaseName}'.", db.Database.DatabaseNamespace.DatabaseName);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Warning initializing MongoDB on database '{DatabaseName}'. Verify ConnectionStrings:MongoDb.", db.Database.DatabaseNamespace.DatabaseName);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task SeedIfEmptyAsync(CancellationToken ct)
    {
        var userCount = await db.Users.CountDocumentsAsync(FilterDefinition<Domain.Entities.User>.Empty, cancellationToken: ct);
        if (userCount > 0)
        {
            return;
        }

        var seed = InMemoryStore.CreateSeeded(hasher.Hash);

        await InsertIfAnyAsync(db.Users, seed.Users, ct);
        await InsertIfAnyAsync(db.Courses, seed.Courses, ct);
        await InsertIfAnyAsync(db.Classes, seed.Classes, ct);
        await InsertIfAnyAsync(db.Enrollments, seed.Enrollments, ct);
        await InsertIfAnyAsync(db.Materials, seed.Materials, ct);
        await InsertIfAnyAsync(db.Assessments, seed.Assessments, ct);
        await InsertIfAnyAsync(db.Progress, seed.Progress, ct);
        await InsertIfAnyAsync(db.Subscriptions, seed.Subscriptions, ct);
        await InsertIfAnyAsync(db.Payments, seed.Payments, ct);
        await InsertIfAnyAsync(db.Certificates, seed.Certificates, ct);
        await InsertIfAnyAsync(db.Notifications, seed.Notifications, ct);
        await InsertIfAnyAsync(db.Announcements, seed.Announcements, ct);
        await InsertIfAnyAsync(db.Tickets, seed.Tickets, ct);
        await InsertIfAnyAsync(db.AuditLogs, seed.AuditLogs, ct);
        await InsertIfAnyAsync(db.Enquiries, seed.Enquiries, ct);

        logger.LogInformation("Seeded initial SS Europa collections in MongoDB.");
    }

    private const string DefaultRootEmail = "admin@sseuropa.com";

    /// <summary>
    /// There is exactly one Super Admin. Which account it is:
    ///   1. the account named in Seed:SuperAdminEmail (or SUPERADMIN_EMAIL), when set and it exists;
    ///   2. otherwise the account that is already the protected Super Admin in this database — so changing
    ///      its email (in the database or the panel) is respected and never creates a second account;
    ///   3. only a database with no Super Admin at all gets a new one (Seed:SuperAdminEmail or admin@sseuropa.com).
    /// Every other account holding the role is downgraded to Admin.
    /// </summary>
    private async Task EnsureSuperAdminAsync(CancellationToken ct)
    {
        var configuredEmail = (configuration["Seed:SuperAdminEmail"]
            ?? configuration["SUPERADMIN_EMAIL"]
            ?? Environment.GetEnvironmentVariable("SUPERADMIN_EMAIL"))?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(configuredEmail)) configuredEmail = null;

        Domain.Entities.User? mainAdmin = null;
        if (configuredEmail is not null)
            mainAdmin = await db.Users.Find(u => u.Email == configuredEmail).FirstOrDefaultAsync(ct);

        mainAdmin ??= (await db.Users
                .Find(u => u.IsProtectedSuperAdmin && !u.IsDeleted)
                .ToListAsync(ct))
            .OrderBy(u => u.CreatedAtUtc)
            .FirstOrDefault();

        mainAdmin ??= (await db.Users
                .Find(u => u.Role == Domain.Enums.UserRole.SuperAdmin && !u.IsDeleted && u.Email != "superadmin@sseuropa.demo")
                .ToListAsync(ct))
            .OrderBy(u => u.CreatedAtUtc)
            .FirstOrDefault();

        if (mainAdmin is null)
        {
            var adminPassword = configuration["Seed:SuperAdminPassword"]
                ?? configuration["SUPERADMIN_DEFAULT_PASSWORD"]
                ?? Environment.GetEnvironmentVariable("SUPERADMIN_DEFAULT_PASSWORD")
                ?? "Admin@SSEuropa2026!";
            var email = configuredEmail ?? DefaultRootEmail;
            mainAdmin = new Domain.Entities.User
            {
                Id = Guid.NewGuid(),
                Email = email,
                PasswordHash = hasher.Hash(adminPassword),
                FirstName = "SS Europa",
                LastName = "SuperAdmin",
                Role = Domain.Enums.UserRole.SuperAdmin,
                Status = Domain.Enums.AccountStatus.Active,
                EmailVerified = true,
                PreferredLanguage = Domain.Enums.PreferredLanguage.English,
                IsProtectedSuperAdmin = true,
                IsDeleted = false
            };
            await db.Users.InsertOneAsync(mainAdmin, cancellationToken: ct);
            logger.LogInformation("Root SuperAdmin '{Email}' created (the database had no Super Admin).", email);
        }
        else if (mainAdmin.Role != Domain.Enums.UserRole.SuperAdmin || !mainAdmin.IsProtectedSuperAdmin || mainAdmin.IsDeleted
                 || mainAdmin.Status != Domain.Enums.AccountStatus.Active)
        {
            mainAdmin.Role = Domain.Enums.UserRole.SuperAdmin;
            mainAdmin.IsProtectedSuperAdmin = true;
            mainAdmin.IsDeleted = false;
            mainAdmin.Status = Domain.Enums.AccountStatus.Active;
            await db.Users.ReplaceOneAsync(u => u.Id == mainAdmin.Id, mainAdmin, cancellationToken: ct);
            logger.LogInformation("{Email} is the Super Admin.", mainAdmin.Email);
        }

        var otherSuperAdmins = await db.Users
            .Find(u => u.Id != mainAdmin.Id && (u.Role == Domain.Enums.UserRole.SuperAdmin || u.IsProtectedSuperAdmin))
            .ToListAsync(ct);
        foreach (var extra in otherSuperAdmins)
        {
            extra.Role = Domain.Enums.UserRole.Admin;
            extra.IsProtectedSuperAdmin = false;
            // The seeded demo super admin (password in source) and an automatically created root account that
            // was never used (it has the default password) are switched off, not left as working Admins.
            var unusedAutoRoot = string.Equals(extra.Email, DefaultRootEmail, StringComparison.OrdinalIgnoreCase)
                && extra.LastLoginAtUtc is null && extra.FirstName == "SS Europa" && extra.LastName == "SuperAdmin";
            if (string.Equals(extra.Email, "superadmin@sseuropa.demo", StringComparison.OrdinalIgnoreCase))
                extra.Status = Domain.Enums.AccountStatus.Suspended;
            if (unusedAutoRoot)
            {
                extra.IsDeleted = true;
                extra.DeletedAtUtc = DateTime.UtcNow;
                extra.Status = Domain.Enums.AccountStatus.Disabled;
            }
            await db.Users.ReplaceOneAsync(u => u.Id == extra.Id, extra, cancellationToken: ct);
            logger.LogWarning(
                "Removed Super Admin role from {Email} ({What}). {Main} is the only Super Admin.",
                extra.Email,
                unusedAutoRoot ? "unused automatic account, removed" : extra.Status == Domain.Enums.AccountStatus.Suspended ? "now Admin, suspended" : "now Admin",
                mainAdmin.Email);
        }
    }

    private async Task EnsureDemoStudentAsync(CancellationToken ct)
    {
        var studentEmail = "student@sseuropa.demo";
        var demoStudent = await db.Users.Find(u => u.Email == studentEmail).FirstOrDefaultAsync(ct);
        if (demoStudent is null)
        {
            demoStudent = new Domain.Entities.User
            {
                Id = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
                Email = studentEmail,
                PasswordHash = hasher.Hash("Demo@12345"),
                FirstName = "Demo",
                LastName = "Student",
                Role = Domain.Enums.UserRole.User,
                Status = Domain.Enums.AccountStatus.Active,
                EmailVerified = true,
                PreferredLanguage = Domain.Enums.PreferredLanguage.English,
                IsDeleted = false,
                UnlockAllLessons = true
            };
            await db.Users.InsertOneAsync(demoStudent, cancellationToken: ct);
            logger.LogInformation("Permanent Demo Student 'student@sseuropa.demo' created.");
        }
        else
        {
            demoStudent.PasswordHash = hasher.Hash("Demo@12345");
            demoStudent.Status = Domain.Enums.AccountStatus.Active;
            demoStudent.EmailVerified = true;
            demoStudent.IsDeleted = false;
            demoStudent.UnlockAllLessons = true; // the demo account reviews all content
            await db.Users.ReplaceOneAsync(u => u.Id == demoStudent.Id, demoStudent, cancellationToken: ct);
        }

        // Ensure demo student is enrolled in at least one course so mobile features are active immediately
        var firstCourse = await db.Courses.Find(FilterDefinition<Domain.Entities.Course>.Empty).FirstOrDefaultAsync(ct);
        if (firstCourse is not null)
        {
            var enrollment = await db.Enrollments.Find(e => e.UserId == demoStudent.Id && e.CourseId == firstCourse.Id).FirstOrDefaultAsync(ct);
            if (enrollment is null)
            {
                await db.Enrollments.InsertOneAsync(new Domain.Entities.Enrollment
                {
                    Id = Guid.NewGuid(),
                    UserId = demoStudent.Id,
                    CourseId = firstCourse.Id,
                    Status = Domain.Enums.EnrollmentStatus.Active,
                    ActivatedAtUtc = DateTime.UtcNow
                }, cancellationToken: ct);
            }
        }
    }

    private static async Task InsertIfAnyAsync<T>(IMongoCollection<T> collection, IReadOnlyCollection<T> items, CancellationToken ct)
    {
        if (items.Count == 0) return;
        var existing = await collection.CountDocumentsAsync(FilterDefinition<T>.Empty, cancellationToken: ct);
        if (existing == 0)
        {
            await collection.InsertManyAsync(items, cancellationToken: ct);
        }
    }
}


