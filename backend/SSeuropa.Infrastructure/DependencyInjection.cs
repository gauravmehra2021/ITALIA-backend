using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using SSeuropa.Application.Interfaces;
using SSeuropa.Infrastructure.Auth;
using SSeuropa.Infrastructure.External;
using SSeuropa.Infrastructure.Persistence;
using SSeuropa.Infrastructure.Repositories;

namespace SSeuropa.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var hasher = new PasswordHasher();
        services.AddSingleton<IPasswordHasher>(hasher);
        services.AddSingleton<IOtpService, OtpService>();
        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        services.AddSingleton<IStorageService, MockStorageService>();
        services.AddSingleton<IPaymentGateway, MockPaymentGateway>();
        services.AddHttpClient<IAiLearningService, GeminiAiLearningService>();
        // Emails are queued and sent in the background (retries, IPv4 first, timeouts); see EmailDelivery.cs.
        services.AddSingleton<EmailOutbox>();
        services.AddSingleton<EmailDiagnostics>();
        services.AddSingleton<SmtpMailer>();
        services.AddHostedService<EmailOutboxSender>();
        services.AddSingleton<IEmailService, EmailService>();
        services.AddSingleton<IAwsS3Service, AwsS3Service>();

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddSingleton<TeamAccessCache>();
        services.AddSingleton<ITeamAccessCache>(sp => sp.GetRequiredService<TeamAccessCache>());

        RegisterPersistence(services, configuration, hasher);

        // Scheduled assignment deadline reminders (see the class for settings).
        services.AddSingleton<Background.AssignmentDeadlineReminderService>();
        services.AddHostedService(sp => sp.GetRequiredService<Background.AssignmentDeadlineReminderService>());
        // Daily live classes: notification to the batch's students 5 minutes before the start.
        services.AddSingleton<Background.DailyClassReminderService>();
        services.AddHostedService(sp => sp.GetRequiredService<Background.DailyClassReminderService>());

        // Web Push (system pop-ups even when the portal tab is closed). Off until WebPush keys are set.
        services.AddSingleton(configuration.GetSection("WebPush").Get<SSeuropa.Application.Services.WebPushOptions>()
                              ?? new SSeuropa.Application.Services.WebPushOptions());
        services.AddSingleton<WebPush.WebPushQueue>();
        services.AddSingleton<WebPush.WebPushDiagnostics>();
        services.AddSingleton<WebPush.IWebPushSender, WebPush.VapidWebPushSender>();
        services.AddSingleton<INotificationChannel, WebPush.WebPushNotificationChannel>();
        services.AddSingleton<WebPush.WebPushDispatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<WebPush.WebPushDispatcher>());

        var key = configuration["Jwt:Key"] ?? "SSEuropa-Demo-Signing-Key-At-Least-32-Chars!";
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = configuration["Jwt:Issuer"] ?? "SSeuropa",
                    ValidAudience = configuration["Jwt:Audience"] ?? "SSeuropa.Web",
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ClockSkew = TimeSpan.FromMinutes(1),
                    RequireSignedTokens = true,
                    RequireExpirationTime = true
                };
            });

        services.AddAuthorization();
        return services;
    }

    private static void RegisterPersistence(
        IServiceCollection services,
        IConfiguration configuration,
        PasswordHasher hasher)
    {
        var connectionString = configuration.GetConnectionString("MongoDb")
            ?? configuration["MONGODB_URI"]
            ?? Environment.GetEnvironmentVariable("MONGODB_URI")
            ?? configuration["MONGO_URL"]
            ?? Environment.GetEnvironmentVariable("MONGO_URL");
        var provider = configuration["Database:Provider"];
        if (string.IsNullOrWhiteSpace(provider))
        {
            provider = !string.IsNullOrWhiteSpace(connectionString) ? "MongoDb" : "InMemory";
        }

        if (string.Equals(provider, "MongoDb", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    "Database:Provider is set to 'MongoDb', but ConnectionStrings:MongoDb is missing or empty.");
            }

            var options = new MongoDbOptions
            {
                ConnectionString = connectionString,
                DatabaseName = string.IsNullOrWhiteSpace(configuration["Database:DatabaseName"])
                    ? "sseuropa"
                    : configuration["Database:DatabaseName"]!,
                SeedDemoDataOnEmpty = !bool.TryParse(configuration["Database:SeedDemoDataOnEmpty"], out var seed) || seed
            };

            services.AddSingleton(options);
            services.AddSingleton<MongoDbContext>();
            services.AddHostedService<MongoDbInitializer>();
            services.AddHostedService<CourseContentSeeder>();
            services.AddHealthChecks().AddCheck<MongoHealthCheck>("mongodb");

            services.AddScoped<IUserRepository, MongoUserRepository>();
            services.AddScoped<ISessionRepository, MongoSessionRepository>();
            services.AddScoped<IOtpRepository, MongoOtpRepository>();
            services.AddScoped<ICourseRepository, MongoCourseRepository>();
            services.AddScoped<IClassRepository, MongoClassRepository>();
            services.AddScoped<IEnrollmentRepository, MongoEnrollmentRepository>();
            services.AddScoped<IMaterialRepository, MongoMaterialRepository>();
            services.AddScoped<IAssessmentRepository, MongoAssessmentRepository>();
            services.AddScoped<IAttendanceRepository, MongoAttendanceRepository>();
            services.AddScoped<IProgressRepository, MongoProgressRepository>();
            services.AddScoped<ISubscriptionRepository, MongoSubscriptionRepository>();
            services.AddScoped<IPaymentRepository, MongoPaymentRepository>();
            services.AddScoped<ICertificateRepository, MongoCertificateRepository>();
            services.AddScoped<INotificationRepository, MongoNotificationRepository>();
            services.AddScoped<IAnnouncementRepository, MongoAnnouncementRepository>();
            services.AddScoped<INotificationBroadcastRepository, MongoNotificationBroadcastRepository>();
            services.AddScoped<IWebPushSubscriptionRepository, MongoWebPushSubscriptionRepository>();
            services.AddScoped<ISupportTicketRepository, MongoSupportTicketRepository>();
            services.AddScoped<IAuditLogRepository, MongoAuditLogRepository>();
            services.AddScoped<IAiSessionRepository, MongoAiSessionRepository>();
            services.AddScoped<IEnquiryRepository, MongoEnquiryRepository>();
            services.AddScoped<IBatchRepository, MongoBatchRepository>();
            services.AddScoped<IDailyClassRepository, MongoDailyClassRepository>();
            services.AddScoped<IAssignmentRepository, MongoAssignmentRepository>();
            services.AddScoped<ILearningResourceRepository, MongoLearningResourceRepository>();
            services.AddScoped<ICurriculumRepository, MongoCurriculumRepository>();
            services.AddScoped<ITranslationRepository, MongoTranslationRepository>();
            return;
        }

        if (string.Equals(provider, "InMemory", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton(InMemoryStore.CreateSeeded(hasher.Hash));
            services.AddHostedService<CourseContentSeeder>();
            services.AddScoped<IUserRepository, InMemoryUserRepository>();
            services.AddScoped<ISessionRepository, InMemorySessionRepository>();
            services.AddScoped<IOtpRepository, InMemoryOtpRepository>();
            services.AddScoped<ICourseRepository, InMemoryCourseRepository>();
            services.AddScoped<IClassRepository, InMemoryClassRepository>();
            services.AddScoped<IEnrollmentRepository, InMemoryEnrollmentRepository>();
            services.AddScoped<IMaterialRepository, InMemoryMaterialRepository>();
            services.AddScoped<IAssessmentRepository, InMemoryAssessmentRepository>();
            services.AddScoped<IAttendanceRepository, InMemoryAttendanceRepository>();
            services.AddScoped<IProgressRepository, InMemoryProgressRepository>();
            services.AddScoped<ISubscriptionRepository, InMemorySubscriptionRepository>();
            services.AddScoped<IPaymentRepository, InMemoryPaymentRepository>();
            services.AddScoped<ICertificateRepository, InMemoryCertificateRepository>();
            services.AddScoped<INotificationRepository, InMemoryNotificationRepository>();
            services.AddScoped<IAnnouncementRepository, InMemoryAnnouncementRepository>();
            services.AddScoped<INotificationBroadcastRepository, InMemoryNotificationBroadcastRepository>();
            services.AddScoped<IWebPushSubscriptionRepository, InMemoryWebPushSubscriptionRepository>();
            services.AddScoped<ISupportTicketRepository, InMemorySupportTicketRepository>();
            services.AddScoped<IAuditLogRepository, InMemoryAuditLogRepository>();
            services.AddScoped<IAiSessionRepository, InMemoryAiSessionRepository>();
            services.AddScoped<IEnquiryRepository, InMemoryEnquiryRepository>();
            services.AddScoped<IBatchRepository, InMemoryBatchRepository>();
            services.AddScoped<IDailyClassRepository, InMemoryDailyClassRepository>();
            services.AddScoped<IAssignmentRepository, InMemoryAssignmentRepository>();
            services.AddScoped<ILearningResourceRepository, InMemoryLearningResourceRepository>();
            services.AddScoped<ICurriculumRepository, InMemoryCurriculumRepository>();
            services.AddScoped<ITranslationRepository, InMemoryTranslationRepository>();
            return;
        }

        throw new InvalidOperationException(
            $"Unsupported Database:Provider '{provider}'. Expected 'MongoDb' or 'InMemory'.");
    }
}
