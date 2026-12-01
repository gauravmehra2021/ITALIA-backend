using FluentValidation;
using SSeuropa.Application.DTOs;

namespace SSeuropa.Application.Validation;

public class RegisterRequestValidator : AbstractValidator<RegisterRequest>
{
    public RegisterRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress();
        RuleFor(x => x.Password).NotEmpty().MinimumLength(8);
        RuleFor(x => x.FirstName).NotEmpty().MaximumLength(80);
        RuleFor(x => x.LastName).NotEmpty().MaximumLength(80);
        RuleFor(x => x.PhoneNumber)
            .NotEmpty().WithMessage("Enter your mobile number (WhatsApp) with its country code.")
            .Must(IsInternationalNumber).WithMessage("Enter a valid mobile number with its country code, for example +39 333 1234567.");
    }

    private static bool IsInternationalNumber(string? value)
    {
        try { return Common.PhoneNumbers.Clean(value, requireCountryCode: true) is not null; }
        catch (Domain.Exceptions.ValidationDomainException) { return false; }
    }
}

public class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress();
        RuleFor(x => x.Password).NotEmpty();
        RuleFor(x => x.DeviceId).NotEmpty();
        RuleFor(x => x.DeviceName).NotEmpty();
    }
}

public class CreateCourseRequestValidator : AbstractValidator<CreateCourseRequest>
{
    public CreateCourseRequestValidator()
    {
        RuleFor(x => x.Title).MaximumLength(200);
        RuleFor(x => x.Description).NotEmpty().MaximumLength(2000);
    }
}

public class CreateClassRequestValidator : AbstractValidator<CreateClassRequest>
{
    public CreateClassRequestValidator()
    {
        RuleFor(x => x.Title).MaximumLength(200);
        RuleFor(x => x.BatchId).NotEmpty().WithMessage("Choose the batch this class is for.");
        RuleFor(x => x.DurationMinutes).InclusiveBetween(15, 240);
    }
}

public class CreateSupportTicketRequestValidator : AbstractValidator<CreateSupportTicketRequest>
{
    public CreateSupportTicketRequestValidator()
    {
        RuleFor(x => x.Subject).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).NotEmpty().MaximumLength(4000);
    }
}

public class AiRequestValidator : AbstractValidator<AiRequest>
{
    public AiRequestValidator()
    {
        RuleFor(x => x.Mode).NotEmpty();
        RuleFor(x => x.Prompt).NotEmpty().MaximumLength(4000);
    }
}

public class CreateSubscriptionRequestValidator : AbstractValidator<CreateSubscriptionRequest>
{
    public CreateSubscriptionRequestValidator()
    {
        RuleFor(x => x.CourseId).NotEmpty();
        RuleFor(x => x.PlanName).NotEmpty().MaximumLength(100);
    }
}

public class CreateEnquiryRequestValidator : AbstractValidator<CreateEnquiryRequest>
{
    public CreateEnquiryRequestValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(160);
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(40);
        RuleFor(x => x.InterestedCourse).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Message).NotEmpty().MaximumLength(2000);
    }
}

public class UpdateEnquiryStatusRequestValidator : AbstractValidator<UpdateEnquiryStatusRequest>
{
    public UpdateEnquiryStatusRequestValidator()
    {
        RuleFor(x => x.Status).IsInEnum();
        RuleFor(x => x.StaffNotes).MaximumLength(2000);
    }
}

public class SendAnnouncementRequestValidator : AbstractValidator<SendAnnouncementRequest>
{
    public SendAnnouncementRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().WithMessage("Give the notification a title.")
            .MaximumLength(Services.NotificationService.TitleMaxLength);
        RuleFor(x => x.Message).NotEmpty().WithMessage("Write a message.")
            .MaximumLength(Services.NotificationService.MessageMaxLength);
        RuleFor(x => x.Audience).IsInEnum();
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.StudentIds).NotEmpty().WithMessage("Choose at least one student.")
            .When(x => x.Audience == Domain.Enums.NotificationAudience.Students);
        RuleFor(x => x.StudentIds!.Count).LessThanOrEqualTo(Services.AnnouncementService.MaxSelectedStudents)
            .When(x => x.StudentIds is not null);
        RuleFor(x => x.CourseId).NotEmpty().WithMessage("Choose a course.")
            .When(x => x.Audience == Domain.Enums.NotificationAudience.Course);
        RuleFor(x => x.BatchId).NotEmpty().WithMessage("Choose a batch.")
            .When(x => x.Audience == Domain.Enums.NotificationAudience.Batch);
        RuleFor(x => x.TargetRole).NotNull().IsInEnum().WithMessage("Choose who should receive it.")
            .When(x => x.Audience == Domain.Enums.NotificationAudience.Role);
        RuleFor(x => x.ClientRequestId).MaximumLength(100);
    }
}
