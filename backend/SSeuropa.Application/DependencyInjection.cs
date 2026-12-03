using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using SSeuropa.Application.Services;

namespace SSeuropa.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddValidatorsFromAssemblyContaining<Validation.RegisterRequestValidator>();
        services.AddScoped<AuthService>();
        services.AddScoped<CourseService>();
        services.AddScoped<CurriculumService>();
        services.AddScoped<TranslationService>();
        services.AddScoped<ClassService>();
        services.AddScoped<DailyClassService>();
        services.AddScoped<MaterialService>();
        services.AddScoped<AssessmentService>();
        services.AddScoped<AssignmentService>();
        services.AddScoped<ProgressService>();
        services.AddScoped<SubscriptionService>();
        services.AddScoped<CertificateService>();
        services.AddScoped<AiService>();
        services.AddScoped<CommunicationService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<NotificationAudienceService>();
        services.AddScoped<NotificationEvents>();
        services.AddScoped<AnnouncementService>();
        services.AddScoped<WebPushService>();
        services.AddScoped<DashboardService>();
        services.AddScoped<TeamService>();
        services.AddScoped<AccountService>();
        services.AddScoped<EnquiryService>();
        services.AddScoped<CourseAccessService>();
        services.AddScoped<StudentService>();
        return services;
    }
}
