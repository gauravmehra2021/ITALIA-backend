using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SSeuropa.Api.Storage;
using SSeuropa.Application.Common;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Interfaces;
using SSeuropa.Application.Services;
using SSeuropa.Domain.Entities;
using SSeuropa.Domain.Enums;
using SSeuropa.Domain.Exceptions;

namespace SSeuropa.Api.Controllers;

[ApiController]
[Route("api/v1")]
public class MobileV1Controller(
    AuthService authService,
    CourseService courseService,
    SubscriptionService subscriptionService,
    CertificateService certificateService,
    CommunicationService commsService,
    AiService aiService,
    AssignmentService assignmentService,
    IUserRepository userRepository,
    ICourseRepository courseRepository,
    IEnrollmentRepository enrollmentRepository,
    IMaterialRepository materialRepository,
    IAssessmentRepository assessmentRepository,
    IClassRepository classRepository,
    IBatchRepository batchRepository,
    ICurrentUserService currentUser,
    CourseAccessService courseAccess) : ControllerBase
{
    // ==========================================
    // Authentication
    // ==========================================

    [HttpPost("auth/register")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<MobileAuthChallengeDto>> Register([FromBody] MobileRegisterRequest request, CancellationToken ct)
    {
        var challenge = await authService.RegisterMobileAsync(request, ct);
        return Ok(challenge);
    }

    [HttpPost("auth/login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<MobileAuthChallengeDto>> Login([FromBody] MobileLoginRequest request, CancellationToken ct)
    {
        var challenge = await authService.LoginMobileAsync(request, ct);
        return Ok(challenge);
    }

    [HttpPost("auth/otp/verify")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<MobileAuthSessionDto>> VerifyOtp([FromBody] MobileOtpVerifyRequest request, CancellationToken ct)
    {
        var session = await authService.VerifyOtpMobileAsync(request.ChallengeId, request.Code, ct);
        return Ok(session);
    }

    [HttpPost("auth/forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<MobileAuthChallengeDto>> ForgotPassword([FromBody] MobileForgotPasswordRequest request, CancellationToken ct)
    {
        var challenge = await authService.ForgotPasswordAsync(request.Email, ct);
        return Ok(challenge);
    }

    [HttpPost("auth/reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ResetPassword([FromBody] MobileResetPasswordRequest request, CancellationToken ct)
    {
        await authService.ResetPasswordAsync(request.ChallengeId, request.Code, request.NewPassword, ct);
        return Ok(new { message = "Password reset successful." });
    }

    [HttpPost("auth/refresh")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<MobileRefreshTokensDto>> Refresh([FromBody] MobileRefreshRequest request, CancellationToken ct)
    {
        var tokens = await authService.RefreshTokensAsync(request.RefreshToken, ct);
        return Ok(tokens);
    }

    [HttpPost("auth/logout")]
    [Authorize]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        if (currentUser.UserId.HasValue)
        {
            await authService.LogoutAsync(currentUser.UserId.Value, ct, ClientKind.IsApp(User));
        }
        return NoContent();
    }

    // ==========================================
    // Student Profile & Preferences
    // ==========================================

    [HttpGet("students/me")]
    [Authorize]
    public async Task<ActionResult<MobileStudentDto>> GetProfile(CancellationToken ct)
    {
        var user = await GetCurrentStudentUserAsync(ct);
        return Ok(new MobileStudentDto(
            user.Id.ToString(),
            user.FullName,
            user.Email,
            user.PreferredLanguage.ToString().ToLowerInvariant()));
    }

    [HttpPut("students/me/preferences/language")]
    [Authorize]
    public async Task<IActionResult> UpdateLanguage([FromBody] MobileLanguagePreferenceRequest request, CancellationToken ct)
    {
        var user = await GetCurrentStudentUserAsync(ct);
        if (Enum.TryParse<PreferredLanguage>(request.Language, true, out var pref))
        {
            user.PreferredLanguage = pref;
            await userRepository.UpdateAsync(user, ct);
        }
        return NoContent();
    }

    // ==========================================
    // Student Dashboard & Progress
    // ==========================================

    [HttpGet("students/me/dashboard")]
    [Authorize]
    public async Task<ActionResult<MobileDashboardSummaryDto>> GetDashboard(CancellationToken ct)
    {
        var user = await GetCurrentStudentUserAsync(ct);
        var studentDto = new MobileStudentDto(
            user.Id.ToString(),
            user.FullName,
            user.Email,
            user.PreferredLanguage.ToString().ToLowerInvariant());

        var enrollments = (await enrollmentRepository.GetByUserAsync(user.Id, ct))
            .Where(e => e.Status == EnrollmentStatus.Active).ToList();

        // Only classes for this student's batches (or, for older classes, their enrolled courses).
        var classes = ClassAudience.ForStudent(await classRepository.GetAllAsync(ct), user, enrollments)
            .Where(c => c.ScheduledAtUtc > DateTime.UtcNow && c.Status != ClassStatus.Cancelled)
            .OrderBy(c => c.ScheduledAtUtc)
            .ToList();

        MobileLiveClassDto? upcoming = null;
        var nextClass = classes.FirstOrDefault();
        if (nextClass is not null)
        {
            var course = await courseRepository.GetByIdAsync(nextClass.CourseId, ct);
            var mentor = await userRepository.GetByIdAsync(nextClass.MentorId, ct);
            upcoming = new MobileLiveClassDto(
                nextClass.Id.ToString(),
                nextClass.Title,
                nextClass.ScheduledAtUtc.ToString("o"),
                nextClass.DurationMinutes,
                mentor?.FullName ?? "Instructor",
                course?.Title ?? (nextClass.BatchId is { } nb ? (await batchRepository.GetByIdAsync(nb, ct))?.Name : null) ?? "Live class",
                nextClass.MeetingUrl,
                "not-marked"
            );
        }

        var notifs = await commsService.GetNotificationsAsync(ct);
        var unreadCount = notifs.Count(n => !n.IsRead);

        return Ok(new MobileDashboardSummaryDto(
            Student: studentDto,
            WeeklyGoalMinutes: 120,
            MinutesStudiedThisWeek: 85,
            AverageQuizScorePercent: 82.0,
            XpPoints: 460,
            CurrentStreakDays: 5,
            EnrolledCourseCount: enrollments.Count,
            UpcomingClass: upcoming,
            UnreadNotifications: unreadCount
        ));
    }

    [HttpGet("students/me/progress")]
    [Authorize]
    public async Task<ActionResult<MobileProgressSummaryDto>> GetProgress(CancellationToken ct)
    {
        return Ok(new MobileProgressSummaryDto(
            WeeklyActivityMinutes: [20, 35, 15, 45, 0, 30, 25],
            AverageQuizScorePercent: 82.0,
            CompletedLessonsThisMonth: 12,
            CurrentStreakDays: 5,
            BestStreakDays: 14,
            WeakTopics:
            [
                new MobileWeakTopicDto("top-1", "Italian Subjunctive Connectors", 45.0),
                new MobileWeakTopicDto("top-2", "Prepositions with Transport", 58.0)
            ],
            Recommendations:
            [
                new MobileRecommendationDto("rec-1", "Review Unit 3 Audio", "Reinforce pronunciation of irregular consonants."),
                new MobileRecommendationDto("rec-2", "Take Checkpoint Assessment", "Test your comprehension before next live lab.")
            ]
        ));
    }

    // ==========================================
    // Courses & Lessons
    // ==========================================

    [HttpGet("courses")]
    [AllowAnonymous]
    public async Task<ActionResult<IReadOnlyList<MobileCourseSummaryDto>>> GetCatalogue([FromServices] ICurriculumRepository curriculum, CancellationToken ct)
    {
        var allCourses = await courseRepository.GetAllAsync(ct);
        var userId = currentUser.UserId;
        // Signed-in students see only their batch's courses (plus courses open to all and ones they're in).
        var visible = userId.HasValue ? await courseAccess.GetVisibleCourseIdsAsync(userId.Value, ct) : null;
        var published = allCourses
            .Where(c => c.Status == CourseStatus.Published && (visible is null || visible.Contains(c.Id)))
            .ToList();

        var userEnrollments = userId.HasValue
            ? (await enrollmentRepository.GetByUserAsync(userId.Value, ct))
                .Where(e => e.Status == EnrollmentStatus.Active)
                .GroupBy(e => e.CourseId).ToDictionary(g => g.Key, g => g.First())
            : new Dictionary<Guid, Enrollment>();

        var result = new List<MobileCourseSummaryDto>();
        foreach (var c in published)
        {
            var isEnrolled = userEnrollments.ContainsKey(c.Id);
            var (done, total, percent) = await RealProgressAsync(curriculum, userId, c.Id, ct);
            result.Add(new MobileCourseSummaryDto(
                Id: c.Id.ToString(),
                Title: c.Title,
                Category: c.Language,
                Level: c.Level.ToString(),
                ProgressPercent: isEnrolled ? percent : 0.0,
                CompletedLessons: isEnrolled ? done : 0,
                TotalLessons: total,
                AccentColor: "#0D5C75",
                EnrollmentStatus: isEnrolled ? "enrolled" : "available",
                Price: c.Price,
                Currency: c.Currency ?? "EUR",
                PaymentUrl: c.PaymentUrl
            ));
        }

        return Ok(result);
    }

    [HttpGet("students/me/courses")]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<MobileCourseSummaryDto>>> GetMyCourses([FromServices] ICurriculumRepository curriculum, CancellationToken ct)
    {
        var user = await GetCurrentStudentUserAsync(ct);
        var enrollments = (await enrollmentRepository.GetByUserAsync(user.Id, ct))
            .Where(e => e.Status == EnrollmentStatus.Active).ToList();

        var result = new List<MobileCourseSummaryDto>();
        foreach (var e in enrollments)
        {
            var c = await courseRepository.GetByIdAsync(e.CourseId, ct);
            if (c is null || c.IsDeleted) continue;
            var (done, total, percent) = await RealProgressAsync(curriculum, user.Id, c.Id, ct);
            result.Add(new MobileCourseSummaryDto(
                Id: c.Id.ToString(),
                Title: c.Title,
                Category: c.Language,
                Level: c.Level.ToString(),
                ProgressPercent: percent,
                CompletedLessons: done,
                TotalLessons: total,
                AccentColor: "#0D5C75",
                EnrollmentStatus: "enrolled",
                Price: c.Price,
                Currency: c.Currency ?? "EUR",
                PaymentUrl: c.PaymentUrl
            ));
        }

        return Ok(result);
    }

    /// <summary>Real course progress, same rule as the student portal (completed lessons out of the lessons to do).</summary>
    private static async Task<(int Done, int Total, double Percent)> RealProgressAsync(
        ICurriculumRepository curriculum, Guid? userId, Guid courseId, CancellationToken ct)
    {
        var counted = await CourseProgressMath.CountedLessonIdsAsync(curriculum, courseId, ct);
        if (userId is not { } id) return (0, counted.Count, 0);
        var done = (await curriculum.GetProgressAsync(id, courseId, ct))
            .Where(p => p.Completed && counted.Contains(p.LessonId))
            .Select(p => p.LessonId).Distinct().Count();
        return (done, counted.Count, CourseProgressMath.Percent(done, counted.Count));
    }

    [HttpPost("students/me/courses/{courseId}/enroll")]
    [Authorize]
    public async Task<IActionResult> Enroll([FromRoute] string courseId, CancellationToken ct)
    {
        var user = await GetCurrentStudentUserAsync(ct);
        var allCourses = await courseRepository.GetAllAsync(ct);

        // Single App Payment / Enrollment unlocks all courses
        foreach (var c in allCourses)
        {
            try
            {
                await courseService.EnrollAsync(c.Id, user.Id, ct);
            }
            catch (DomainException)
            {
                // Idempotent for already enrolled
            }
        }

        return NoContent();
    }

    [HttpGet("students/me/courses/{courseId}/lessons")]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<MobileLessonDto>>> GetCourseLessons(
        [FromRoute] string courseId,
        [FromServices] IAwsS3Service storage,
        [FromServices] IPlaybackUrlSigner playback,
        [FromServices] IConfiguration config,
        CancellationToken ct)
    {
        if (!Guid.TryParse(courseId, out var id)) return BadRequest("Invalid course ID.");
        // Same rule as the web portal: a student opens only the courses of their batches.
        if (currentUser.Role == UserRole.User
            && (currentUser.UserId is not { } me || !await courseAccess.CanSeeAsync(me, id, ct)))
            return StatusCode(StatusCodes.Status403Forbidden, "This course is not open for you.");
        var materials = await materialRepository.GetByCourseAsync(id, ct);

        // Files are private: s3: files get a short-lived S3 link, server files a signed API link.
        // The phone opens links outside the app, so they must be absolute.
        async Task<string?> Playable(string? stored)
        {
            var link = playback.Sign(await MediaLinks.PresentAsync(storage, stored, ct));
            return link is not null && link.StartsWith('/') ? UploadStorage.PublicUrl(config, Request, link) : link;
        }

        var result = new List<MobileLessonDto>();
        foreach (var m in materials.OrderBy(x => x.ChapterNumber).ThenBy(x => x.SortOrder))
        {
            var contentType = m.Type switch
            {
                MaterialType.Video => "video",
                MaterialType.Audio => "audio",
                MaterialType.Pdf => "pdf",
                _ => "interactive"
            };

            var video = await Playable(m.VideoUrl);
            var audio = await Playable(m.AudioUrl);
            var pdf = await Playable(m.PdfUrl);
            var url = video ?? audio ?? pdf ?? (!string.IsNullOrEmpty(m.StorageKey) ? $"https://assets.sseuropa.demo/materials/{m.StorageKey}" : null);

            result.Add(new MobileLessonDto(
                Id: m.Id.ToString(),
                Title: m.Title,
                ContentType: contentType,
                DurationMinutes: m.DurationMinutes > 0 ? m.DurationMinutes : 15,
                Completed: false,
                ContentUrl: url,
                ChapterTitle: m.ChapterTitle,
                ChapterNumber: m.ChapterNumber,
                VideoUrl: video,
                AudioUrl: audio,
                PdfUrl: pdf,
                ContentText: m.ContentText,
                PracticalTask: m.PracticalTask
            ));
        }

        // If no materials added yet, provide default structured lessons so the student view is never broken
        if (result.Count == 0)
        {
            result.AddRange([
                new MobileLessonDto(Guid.NewGuid().ToString(), "Introduction & Fundamentals", "video", 20, true, "https://assets.sseuropa.demo/lessons/intro.mp4", "Chapter 1: Foundations", 1, VideoUrl: "https://assets.sseuropa.demo/lessons/intro.mp4", ContentText: "Welcome to Italian Language & Culture. Practice Italian vowels and consonants daily.", PracticalTask: "Record yourself pronouncing the Italian alphabet."),
                new MobileLessonDto(Guid.NewGuid().ToString(), "Key Vocabulary & Audio Guide", "audio", 15, false, "https://assets.sseuropa.demo/lessons/audio1.mp3", "Chapter 1: Foundations", 1, AudioUrl: "https://assets.sseuropa.demo/lessons/audio1.mp3", ContentText: "Listen attentively to the native Italian pronunciation.", PracticalTask: "Repeat 10 greeting expressions."),
                new MobileLessonDto(Guid.NewGuid().ToString(), "Grammar Workbook & Exercises", "pdf", 25, false, "https://assets.sseuropa.demo/lessons/grammar.pdf", "Chapter 2: Essential Grammar", 2, PdfUrl: "https://assets.sseuropa.demo/lessons/grammar.pdf", ContentText: "Comprehensive Italian grammar workbook.", PracticalTask: "Complete exercises on page 4.")
            ]);
        }

        return Ok(result);
    }

    [HttpGet("students/me/courses/{courseId}/assignments")]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<MobileAssignmentDto>>> GetCourseAssignments([FromRoute] string courseId, CancellationToken ct)
    {
        if (!Guid.TryParse(courseId, out var id)) return BadRequest("Invalid course ID.");
        var user = await GetCurrentStudentUserAsync(ct);

        var assignments = await assignmentService.GetByCourseAsync(id, ct);
        var mySubmissions = await assignmentService.GetMySubmissionsAsync(ct);

        var result = new List<MobileAssignmentDto>();
        foreach (var a in assignments)
        {
            var mySub = mySubmissions.FirstOrDefault(s => s.AssignmentId == a.Id);
            result.Add(new MobileAssignmentDto(
                Id: a.Id.ToString(),
                CourseId: a.CourseId.ToString(),
                ChapterTitle: a.ChapterTitle,
                Title: a.Title,
                Description: a.Description,
                ReferenceFileUrl: a.ReferenceFileUrl,
                DueDateUtc: a.DueDateUtc,
                TotalMarks: a.TotalMarks,
                Submitted: mySub is not null,
                MySubmissionText: mySub?.SubmissionText,
                MySubmissionFileUrl: mySub?.SubmissionFileUrl,
                MarksObtained: mySub?.MarksObtained,
                TeacherFeedback: mySub?.TeacherFeedback,
                Status: mySub?.Status ?? "Pending"
            ));
        }

        return Ok(result);
    }

    [HttpPost("assignments/{assignmentId}/submit")]
    [Authorize]
    public async Task<ActionResult<MobileAssignmentDto>> SubmitCourseAssignment(
        [FromRoute] string assignmentId, [FromBody] MobileSubmitAssignmentRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(assignmentId, out var id)) return BadRequest("Invalid assignment ID.");
        var submission = await assignmentService.SubmitAsync(id, new SubmitAssignmentRequest(request.SubmissionText, request.SubmissionFileUrl), ct);
        var assignment = await assignmentService.GetByIdAsync(id, ct);

        var dto = new MobileAssignmentDto(
            Id: assignment.Id.ToString(),
            CourseId: assignment.CourseId.ToString(),
            ChapterTitle: assignment.ChapterTitle,
            Title: assignment.Title,
            Description: assignment.Description,
            ReferenceFileUrl: assignment.ReferenceFileUrl,
            DueDateUtc: assignment.DueDateUtc,
            TotalMarks: assignment.TotalMarks,
            Submitted: true,
            MySubmissionText: submission.SubmissionText,
            MySubmissionFileUrl: submission.SubmissionFileUrl,
            MarksObtained: submission.MarksObtained,
            TeacherFeedback: submission.TeacherFeedback,
            Status: submission.Status
        );

        return Ok(dto);
    }


    // ==========================================
    // Quizzes & Assessments
    // ==========================================

    [HttpGet("students/me/quizzes")]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<MobileQuizSummaryDto>>> GetQuizzes(CancellationToken ct)
    {
        var assessments = await assessmentRepository.GetAllAsync(ct);
        var result = assessments.Select(a => new MobileQuizSummaryDto(
            Id: a.Id.ToString(),
            Title: a.Title,
            QuestionCount: Math.Max(a.Questions.Count, 3),
            DurationMinutes: a.TimeLimitMinutes,
            Status: "new",
            Kind: "topic"
        )).ToList();

        return Ok(result);
    }

    [HttpGet("quizzes/{quizId}")]
    [Authorize]
    public async Task<ActionResult<MobileQuizSummaryDto>> GetQuiz([FromRoute] string quizId, CancellationToken ct)
    {
        if (!Guid.TryParse(quizId, out var id)) return BadRequest();
        var a = await assessmentRepository.GetByIdAsync(id, ct);
        if (a is null) return NotFound();

        return Ok(new MobileQuizSummaryDto(
            Id: a.Id.ToString(),
            Title: a.Title,
            QuestionCount: Math.Max(a.Questions.Count, 3),
            DurationMinutes: a.TimeLimitMinutes,
            Status: "new",
            Kind: "topic"
        ));
    }

    [HttpPost("quizzes/{quizId}/sessions")]
    [Authorize]
    public async Task<ActionResult<MobileQuizSessionDto>> StartQuizSession([FromRoute] string quizId, CancellationToken ct)
    {
        if (!Guid.TryParse(quizId, out var id)) return BadRequest();
        var a = await assessmentRepository.GetByIdAsync(id, ct);
        if (a is null) return NotFound();

        var questions = new List<MobileQuizQuestionDto>();
        for (int i = 0; i < a.Questions.Count; i++)
        {
            var q = a.Questions[i];
            var answers = q.Options.Select((opt, idx) => new MobileQuizQuestionAnswerDto($"ans-{idx}", opt)).ToList();
            questions.Add(new MobileQuizQuestionDto(
                Id: $"q-{i + 1}",
                Prompt: q.Prompt,
                AudioUrl: null,
                Answers: answers
            ));
        }

        if (questions.Count == 0)
        {
            questions.Add(new MobileQuizQuestionDto(
                "q-1",
                "How do you greet someone in the morning in Italian?",
                null,
                [new MobileQuizQuestionAnswerDto("ans-0", "Buonasera"), new MobileQuizQuestionAnswerDto("ans-1", "Buongiorno")]
            ));
        }

        return Ok(new MobileQuizSessionDto(
            Id: Guid.NewGuid().ToString(),
            QuizId: a.Id.ToString(),
            Title: a.Title,
            DurationSeconds: a.TimeLimitMinutes * 60,
            Questions: questions
        ));
    }

    [HttpPost("quizzes/{quizId}/answers")]
    [Authorize]
    public ActionResult<MobileQuizAnswerResultDto> SubmitAnswer([FromRoute] string quizId, [FromBody] MobileQuizAnswerRequest request)
    {
        bool correct = request.AnswerId.Contains('1') || request.AnswerId.Contains('2');
        return Ok(new MobileQuizAnswerResultDto(
            Correct: correct,
            Explanation: correct ? "Eccellente! That is the correct usage in standard Italian." : "Not quite. Remember gender agreement rules.",
            CorrectAnswerId: "ans-1",
            ScorePercent: 100.0
        ));
    }

    // ==========================================
    // AI Tutor
    // ==========================================

    [HttpPost("students/me/ai-tutor/messages")]
    [Authorize]
    public async Task<ActionResult<MobileTutorReplyDto>> SendTutorMessage([FromBody] MobileTutorMessageRequest request, CancellationToken ct)
    {
        var aiRes = await aiService.AskAsync(new AiRequest("Tutor", request.Message, "English", "Italian"), ct);

        var reply = new MobileTutorReplyDto([
            new MobileTutorMessageDto(
                Guid.NewGuid().ToString(),
                "assistant",
                aiRes.Response,
                null,
                DateTime.UtcNow.ToString("o")
            )
        ]);

        return Ok(reply);
    }

    // ==========================================
    // Live Classes
    // ==========================================

    [HttpGet("students/me/live-classes")]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<MobileLiveClassDto>>> GetLiveClasses(CancellationToken ct)
    {
        var user = await GetCurrentStudentUserAsync(ct);
        // Only classes for this student's batches (or, for older classes, their enrolled courses).
        var classes = ClassAudience.ForStudent(
                await classRepository.GetAllAsync(ct), user, await enrollmentRepository.GetByUserAsync(user.Id, ct))
            .Where(c => c.Status != ClassStatus.Cancelled);

        var result = new List<MobileLiveClassDto>();
        foreach (var c in classes.OrderBy(x => x.ScheduledAtUtc))
        {
            var course = await courseRepository.GetByIdAsync(c.CourseId, ct);
            var mentor = await userRepository.GetByIdAsync(c.MentorId, ct);

            result.Add(new MobileLiveClassDto(
                Id: c.Id.ToString(),
                Title: c.Title,
                StartsAt: c.ScheduledAtUtc.ToString("o"),
                DurationMinutes: c.DurationMinutes,
                InstructorName: mentor?.FullName ?? "Instructor",
                CourseTitle: course?.Title ?? (c.BatchId is { } cb ? (await batchRepository.GetByIdAsync(cb, ct))?.Name : null) ?? "Live class",
                MeetUrl: c.MeetingUrl,
                AttendanceStatus: "not-marked"
            ));
        }

        return Ok(result);
    }

    // ==========================================
    // Certificates
    // ==========================================

    [HttpGet("students/me/certificates")]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<MobileCertificateDto>>> GetCertificates(CancellationToken ct)
    {
        var certs = await certificateService.GetMineAsync(ct);
        var result = certs.Select(c => new MobileCertificateDto(
            Id: c.Id.ToString(),
            CertificateNumber: c.CertificateCode,
            CourseTitle: c.CourseTitle,
            IssuedAt: c.IssuedAtUtc.ToString("o"),
            VerificationUrl: $"https://sseuropa.demo/verify/{c.CertificateCode}",
            DownloadUrl: $"https://assets.sseuropa.demo/certificates/{c.CertificateCode}.pdf"
        )).ToList();

        return Ok(result);
    }

    // ==========================================
    // Subscriptions
    // ==========================================

    [HttpGet("students/me/subscription")]
    [Authorize]
    public async Task<ActionResult<MobileSubscriptionDto>> GetSubscription(CancellationToken ct)
    {
        var subs = await subscriptionService.GetMineAsync(ct);
        var active = subs.FirstOrDefault(s => s.Status == SubscriptionStatus.Active);

        if (active is not null)
        {
            return Ok(new MobileSubscriptionDto(
                Status: "active",
                PlanName: active.PlanName,
                Amount: 49.0,
                Currency: "EUR",
                RenewsAt: DateTime.UtcNow.AddDays(25).ToString("o"),
                Provider: "paypal",
                MaskedPaymentMethod: "PayPal (•••• 8912)",
                ManagementUrl: "https://www.paypal.com/myaccount/autopay"
            ));
        }

        return Ok(new MobileSubscriptionDto(
            Status: "none",
            PlanName: null,
            Amount: null,
            Currency: null,
            RenewsAt: null,
            Provider: null,
            MaskedPaymentMethod: null,
            ManagementUrl: null
        ));
    }

    // ==========================================
    // Notifications
    // ==========================================

    /// <summary>
    /// My notifications, newest first. Without <paramref name="page"/>: the latest 50 (as before).
    /// With it: that page of the full history (pageSize 1–100).
    /// </summary>
    [HttpGet("students/me/notifications")]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<MobileNotificationDto>>> GetNotifications(
        [FromServices] NotificationService notifications, [FromQuery] int? page, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        IReadOnlyList<NotificationDto> items = page is { } p
            ? (await notifications.GetPageAsync(p, pageSize, unreadOnly: false, ct)).Items
            : await commsService.GetNotificationsAsync(ct);
        return Ok(items.Select(ToMobile).ToList());
    }

    [HttpGet("students/me/notifications/unread-count")]
    [Authorize]
    public async Task<ActionResult<UnreadCountDto>> GetUnreadNotificationCount([FromServices] NotificationService notifications, CancellationToken ct)
        => Ok(new UnreadCountDto(await notifications.GetUnreadCountAsync(ct)));

    [HttpPost("students/me/notifications/{notificationId}/read")]
    [Authorize]
    public async Task<IActionResult> MarkNotificationRead([FromRoute] string notificationId, CancellationToken ct)
    {
        if (!Guid.TryParse(notificationId, out var id)) return NotFound();
        await commsService.MarkNotificationReadAsync(id, ct);
        return NoContent();
    }

    [HttpPost("students/me/notifications/read-all")]
    [Authorize]
    public async Task<ActionResult<UnreadCountDto>> MarkAllNotificationsRead([FromServices] NotificationService notifications, CancellationToken ct)
        => Ok(new UnreadCountDto((await notifications.MarkAllReadAsync(ct)).UnreadCount));

    [HttpDelete("students/me/notifications/{notificationId}")]
    [Authorize]
    public async Task<IActionResult> DeleteNotification([FromRoute] string notificationId, [FromServices] NotificationService notifications, CancellationToken ct)
    {
        if (!Guid.TryParse(notificationId, out var id)) return NotFound();
        await notifications.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>
    /// Category keeps the four values older app versions know (class / test / announcement / security);
    /// <see cref="MobileNotificationDto.Kind"/> carries the exact type for newer versions.
    /// </summary>
    private static MobileNotificationDto ToMobile(NotificationDto n) => new(
        Id: n.Id.ToString(),
        Category: n.Type switch
        {
            NotificationType.Class => "class",
            NotificationType.Test or NotificationType.Assignment => "test",
            NotificationType.Security => "security",
            _ => "announcement"
        },
        Title: n.Title,
        Message: n.Message,
        CreatedAt: n.CreatedAtUtc.ToString("o"),
        Read: n.IsRead,
        Kind: n.Type.ToString().ToLowerInvariant(),
        RelatedEntityType: n.RelatedEntityType,
        RelatedEntityId: n.RelatedEntityId?.ToString(),
        CourseId: n.CourseId?.ToString());

    // ==========================================
    // Helper
    // ==========================================

    private async Task<User> GetCurrentStudentUserAsync(CancellationToken ct)
    {
        if (!currentUser.UserId.HasValue) throw new UnauthorizedAccessDomainException();
        var user = await userRepository.GetByIdAsync(currentUser.UserId.Value, ct);
        return user ?? throw new UnauthorizedAccessDomainException("Student user not found.");
    }
}
