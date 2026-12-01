using SSeuropa.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SSeuropa.Api.Storage;
using SSeuropa.Application.Common;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Interfaces;
using SSeuropa.Application.Services;
using SSeuropa.Domain.Entities;
using SSeuropa.Domain.Enums;

namespace SSeuropa.Api.Controllers;

[ApiController]
[Route("api/uploads")]
public class UploadsController(
    IAwsS3Service s3Service,
    ILearningResourceRepository resourceRepo,
    ICourseRepository courseRepo,
    IMaterialRepository materialRepo,
    ICurrentUserService currentUser,
    CourseAccessService access,
    IWebHostEnvironment env,
    ILogger<UploadsController> logger) : ControllerBase
{

    [HttpPost("s3/presigned-url")]
    [Authorize(Roles = "SuperAdmin,Admin,Staff,Mentor")]
    [TeamModule(TeamPermissions.Courses, RequireFull = true)]
    public async Task<ActionResult<ApiResponse<PresignedUploadResponseDto>>> GetPresignedUrl(
        [FromBody] PresignedUploadRequestDto request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.FileName) || !MediaLinks.AllowedExtensions.Contains(Path.GetExtension(request.FileName)))
            return BadRequest(ApiResponse<PresignedUploadResponseDto>.Fail("This file type is not allowed."));

        if (!MediaLinks.AllowedMimeTypes.Contains(request.MimeType))
            return BadRequest(ApiResponse<PresignedUploadResponseDto>.Fail("This file type is not allowed."));

        var maxLimit = request.Category == "videos" ? 500L * 1024 * 1024 : 50L * 1024 * 1024;
        if (request.FileSize <= 0 || request.FileSize > maxLimit)
            return BadRequest(ApiResponse<PresignedUploadResponseDto>.Fail($"File exceeds the maximum size of {maxLimit / (1024 * 1024)} MB."));

        var course = await courseRepo.GetByIdAsync(request.CourseId, ct);
        var courseSlug = !string.IsNullOrWhiteSpace(course?.Slug) ? course.Slug : $"course-{request.CourseId:N}";
        var cleanFileName = SanitizeFileName(request.FileName);

        var subPath = request.Category switch
        {
            "covers" => $"courses/{courseSlug}/covers",
            "videos" => $"courses/{courseSlug}/lessons/video",
            "audios" => $"courses/{courseSlug}/lessons/audio",
            "documents" => $"courses/{courseSlug}/lessons/documents",
            _ => $"courses/{courseSlug}/resources"
        };

        var objectKey = $"{subPath}/{Guid.NewGuid():N}_{cleanFileName}";
        var ttl = TimeSpan.FromHours(1);

        var response = await s3Service.GeneratePresignedUploadUrlAsync(
            objectKey,
            request.MimeType,
            request.FileSize,
            ttl,
            ct);

        logger.LogInformation("Generated S3 presigned upload URL for {ObjectKey} by user {UserId}", objectKey, currentUser.UserId);
        return Ok(ApiResponse<PresignedUploadResponseDto>.Ok(response, "S3 upload authorization granted."));
    }

    [HttpPost("s3/multipart/initiate")]
    [Authorize(Roles = "SuperAdmin,Admin,Staff,Mentor")]
    [TeamModule(TeamPermissions.Courses, RequireFull = true)]
    public async Task<ActionResult<ApiResponse<InitiateMultipartResponseDto>>> InitiateMultipart(
        [FromBody] InitiateMultipartRequestDto request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.FileName) || !MediaLinks.AllowedExtensions.Contains(Path.GetExtension(request.FileName)))
            return BadRequest(ApiResponse<InitiateMultipartResponseDto>.Fail("This file type is not allowed."));
        if (!MediaLinks.AllowedMimeTypes.Contains(request.MimeType))
            return BadRequest(ApiResponse<InitiateMultipartResponseDto>.Fail("This file type is not allowed."));
        if (request.FileSize <= 0 || request.FileSize > UploadStorage.MaxUploadBytes)
            return BadRequest(ApiResponse<InitiateMultipartResponseDto>.Fail("File exceeds the maximum size of 500 MB."));

        var course = await courseRepo.GetByIdAsync(request.CourseId, ct);
        var courseSlug = !string.IsNullOrWhiteSpace(course?.Slug) ? course.Slug : $"course-{request.CourseId:N}";
        var cleanFileName = SanitizeFileName(request.FileName);
        var objectKey = $"courses/{courseSlug}/videos/{Guid.NewGuid():N}_{cleanFileName}";

        var response = await s3Service.InitiateMultipartUploadAsync(objectKey, request.MimeType, request.FileSize, ct);
        return Ok(ApiResponse<InitiateMultipartResponseDto>.Ok(response, "Multipart upload initiated."));
    }

    [HttpPost("s3/multipart/presigned-part")]
    [Authorize(Roles = "SuperAdmin,Admin,Staff,Mentor")]
    [TeamModule(TeamPermissions.Courses, RequireFull = true)]
    public async Task<ActionResult<ApiResponse<string>>> GetPresignedPartUrl(
        [FromQuery] string objectKey,
        [FromQuery] string uploadId,
        [FromQuery] int partNumber,
        CancellationToken ct)
    {
        if (!MediaLinks.IsSafeKey(objectKey) || string.IsNullOrWhiteSpace(uploadId) || uploadId.Length > 200 || partNumber is < 1 or > 10_000)
            return BadRequest(ApiResponse<string>.Fail("Invalid upload part."));

        var url = await s3Service.GeneratePresignedPartUploadUrlAsync(objectKey, uploadId, partNumber, TimeSpan.FromHours(1), ct);
        return Ok(ApiResponse<string>.Ok(url));
    }

    [HttpPost("s3/multipart/complete")]
    [Authorize(Roles = "SuperAdmin,Admin,Staff,Mentor")]
    [TeamModule(TeamPermissions.Courses, RequireFull = true)]
    public async Task<ActionResult<ApiResponse<CompleteMultipartResponseDto>>> CompleteMultipart(
        [FromBody] CompleteMultipartRequestDto request,
        CancellationToken ct)
    {
        if (!MediaLinks.IsSafeKey(request.ObjectKey) || string.IsNullOrWhiteSpace(request.UploadId) || request.Parts is null || request.Parts.Count == 0 || request.Parts.Count > 10_000)
            return BadRequest(ApiResponse<CompleteMultipartResponseDto>.Fail("Invalid upload."));

        var result = await s3Service.CompleteMultipartUploadAsync(request.ObjectKey, request.UploadId, request.Parts, ct);
        return Ok(ApiResponse<CompleteMultipartResponseDto>.Ok(result, "Multipart upload completed."));
    }

    [HttpPost("s3/confirm")]
    [Authorize(Roles = "SuperAdmin,Admin,Staff,Mentor")]
    [TeamModule(TeamPermissions.Courses, RequireFull = true)]
    public async Task<ActionResult<ApiResponse<ConfirmUploadResponseDto>>> ConfirmUpload(
        [FromBody] ConfirmUploadRequestDto request,
        CancellationToken ct)
    {
        var course = await courseRepo.GetByIdAsync(request.CourseId, ct);
        var courseSlug = !string.IsNullOrWhiteSpace(course?.Slug) ? course.Slug : $"course-{request.CourseId:N}";
        if (!MediaLinks.IsSafeKey(request.ObjectKey) || !request.ObjectKey.StartsWith($"courses/{courseSlug}/", StringComparison.Ordinal))
            return BadRequest(ApiResponse<ConfirmUploadResponseDto>.Fail("Invalid upload key."));
        if (!MediaLinks.AllowedMimeTypes.Contains(request.MimeType))
            return BadRequest(ApiResponse<ConfirmUploadResponseDto>.Fail("This file type is not allowed."));

        var exists = await s3Service.DoesObjectExistAsync(request.ObjectKey, ct);
        if (!exists)
        {
            logger.LogWarning("ConfirmUpload failed: Object {ObjectKey} was not found on S3.", request.ObjectKey);
            return BadRequest(ApiResponse<ConfirmUploadResponseDto>.Fail("Uploaded object was not found in S3 storage. Please retry upload."));
        }

        // 2. Persist metadata in LearningResource collection
        var resource = new LearningResource
        {
            CourseId = request.CourseId,
            ModuleId = request.ModuleId,
            ChapterId = request.ChapterId,
            LessonId = request.LessonId,
            FileName = request.FileName,
            OriginalFileName = request.OriginalFileName,
            FileType = request.FileType,
            MimeType = request.MimeType,
            FileSize = request.FileSize,
            BucketName = s3Service.BucketName,
            ObjectKey = request.ObjectKey,
            Region = s3Service.Region,
            UploadedBy = currentUser.UserId,
            DurationSeconds = request.DurationSeconds,
            Status = "Active"
        };

        await resourceRepo.AddAsync(resource, ct);

        // 3. Generate initial playback/view access URL
        var accessUrl = await s3Service.GeneratePresignedDownloadUrlAsync(request.ObjectKey, TimeSpan.FromHours(4), ct);

        // 4. If associated with an existing Material (lesson), link it automatically
        if (request.LessonId.HasValue)
        {
            var material = await materialRepo.GetByIdAsync(request.LessonId.Value, ct);
            if (material is not null)
            {
                material.S3ObjectKey = request.ObjectKey;
                material.MimeType = request.MimeType;
                material.FileSize = request.FileSize;

                var storedRef = MediaLinks.ToRef(request.ObjectKey);
                if (request.FileType.Equals("video", StringComparison.OrdinalIgnoreCase))
                    material.VideoUrl = storedRef;
                else if (request.FileType.Equals("audio", StringComparison.OrdinalIgnoreCase))
                    material.AudioUrl = storedRef;
                else if (request.FileType.Equals("pdf", StringComparison.OrdinalIgnoreCase) || request.FileType.Equals("document", StringComparison.OrdinalIgnoreCase))
                    material.PdfUrl = storedRef;

                await materialRepo.UpdateAsync(material, ct);
            }
        }

        var response = new ConfirmUploadResponseDto(
            ResourceId: resource.Id,
            ObjectKey: request.ObjectKey,
            AccessUrl: accessUrl,
            Message: "Learning resource metadata persisted and ready for student streaming."
        );

        logger.LogInformation("Confirmed S3 upload for resource {ResourceId} (ObjectKey: {ObjectKey})", resource.Id, request.ObjectKey);
        return Ok(ApiResponse<ConfirmUploadResponseDto>.Ok(response, "Resource verified and saved."));
    }

    [HttpGet("s3/access-url")]
    [Authorize]
    public async Task<ActionResult<ApiResponse<S3AccessUrlResponseDto>>> GetAccessUrl(
        [FromQuery] string objectKey,
        CancellationToken ct)
    {
        if (!MediaLinks.IsSafeKey(objectKey))
            return BadRequest(ApiResponse<S3AccessUrlResponseDto>.Fail("Invalid media key."));

        if (!await CanReadObjectAsync(objectKey, ct))
            return NotFound(ApiResponse<S3AccessUrlResponseDto>.Fail("Media was not found."));

        if (!await s3Service.DoesObjectExistAsync(objectKey, ct))
            return NotFound(ApiResponse<S3AccessUrlResponseDto>.Fail("Media was not found."));

        var expiresAt = DateTime.UtcNow.AddHours(2);
        var accessUrl = await s3Service.GeneratePresignedDownloadUrlAsync(objectKey, TimeSpan.FromHours(2), ct);
        if (string.IsNullOrWhiteSpace(accessUrl))
            return NotFound(ApiResponse<S3AccessUrlResponseDto>.Fail("Media was not found."));

        return Ok(ApiResponse<S3AccessUrlResponseDto>.Ok(new S3AccessUrlResponseDto(
            ObjectKey: objectKey,
            AccessUrl: accessUrl,
            ExpiresAtUtc: expiresAt
        )));
    }

    [HttpDelete("s3")]
    [Authorize(Roles = "SuperAdmin,Admin,Staff,Mentor")]
    [TeamModule(TeamPermissions.Courses, RequireFull = true)]
    public async Task<ActionResult<ApiResponse<object>>> DeleteObject([FromQuery] string objectKey, CancellationToken ct)
    {
        if (!MediaLinks.IsSafeKey(objectKey))
            return BadRequest(ApiResponse<object>.Fail("Invalid media key."));

        var removed = await s3Service.DeleteObjectAsync(objectKey, ct);
        if (!removed)
            return StatusCode(StatusCodes.Status502BadGateway, ApiResponse<object>.Fail("The file could not be deleted from storage. Nothing else was changed."));

        var resource = await resourceRepo.GetByObjectKeyAsync(objectKey, ct);
        if (resource is not null)
        {
            var materials = await materialRepo.GetByCourseAsync(resource.CourseId, ct);
            var stored = MediaLinks.ToRef(objectKey);
            foreach (var material in materials)
            {
                var changed = false;
                if (material.S3ObjectKey == objectKey) { material.S3ObjectKey = null; changed = true; }
                if (material.VideoUrl == stored || material.VideoUrl == objectKey) { material.VideoUrl = null; changed = true; }
                if (material.AudioUrl == stored || material.AudioUrl == objectKey) { material.AudioUrl = null; changed = true; }
                if (material.PdfUrl == stored || material.PdfUrl == objectKey) { material.PdfUrl = null; changed = true; }
                if (changed) await materialRepo.UpdateAsync(material, ct);
            }
            await resourceRepo.DeleteAsync(resource.Id, ct);
        }

        logger.LogInformation("Deleted stored media {ObjectKey} by user {UserId}", objectKey, currentUser.UserId);
        return Ok(ApiResponse<object>.Ok(new { }, "File deleted."));
    }

    // Local stand-in for an S3 upload (only used when no AWS keys are set).
    // Staff only, and the key must stay inside the uploads folder: before, anyone could write
    // any file anywhere on the server with a key like "../../appsettings.json".
    [HttpPut("local-direct")]
    [Authorize(Roles = "SuperAdmin,Admin,Staff,Mentor")]
    [TeamModule(TeamPermissions.Courses, RequireFull = true)]
    [RequestSizeLimit(UploadStorage.MaxUploadBytes)]
    public async Task<IActionResult> LocalDirectUpload([FromQuery] string key, [FromServices] IConfiguration config, CancellationToken ct)
    {
        var root = UploadStorage.Root(config, env);
        var fullPath = UploadStorage.SafePath(root, key);
        if (fullPath is null || !key.TrimStart('/').StartsWith("courses/", StringComparison.Ordinal))
        {
            return BadRequest(new { success = false, message = "Invalid upload key." });
        }
        var sanitizedKey = Path.GetRelativePath(root, fullPath).Replace('\\', '/');
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        await using var targetStream = new FileStream(fullPath, FileMode.Create, FileAccess.Write);
        await Request.Body.CopyToAsync(targetStream, ct);

        return Ok(new { success = true, key = sanitizedKey });
    }

    /// <summary>Staff may open course files. Students may open a file only when it is registered on a course they can see.</summary>
    private async Task<bool> CanReadObjectAsync(string objectKey, CancellationToken ct)
    {
        if (currentUser.Role is not UserRole.User)
            return currentUser.IsAuthenticated;

        var resource = await resourceRepo.GetByObjectKeyAsync(objectKey, ct);
        return resource is not null
               && currentUser.UserId is { } userId
               && await access.CanSeeAsync(userId, resource.CourseId, ct);
    }

    private static string SanitizeFileName(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        name = new string(name.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());
        if (string.IsNullOrWhiteSpace(name)) name = "asset";
        return $"{name}{ext}";
    }
}

