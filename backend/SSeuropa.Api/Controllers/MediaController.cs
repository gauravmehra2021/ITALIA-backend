using SSeuropa.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SSeuropa.Application.Common;
using SSeuropa.Application.DTOs;
using SSeuropa.Application.Interfaces;
using SSeuropa.Application.Services;
using SSeuropa.Api.Storage;
using SSeuropa.Domain.Enums;

namespace SSeuropa.Api.Controllers;

[ApiController]
[Route("api/media")]
public class MediaController(
    IWebHostEnvironment env,
    IConfiguration config,
    IAwsS3Service s3,
    UploadFileSigner files,
    ICurrentUserService currentUser,
    ILearningResourceRepository resourceRepo,
    CourseAccessService access) : ControllerBase
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".mov", ".mkv",
        ".mp3", ".wav", ".m4a", ".aac", ".ogg",
        ".pdf", ".docx", ".pptx", ".zip",
        ".jpg", ".jpeg", ".png", ".webp", ".gif"
    };

    [HttpPost("upload")]
    [Authorize(Roles = "SuperAdmin,Admin,Staff,Mentor")]
    [TeamModule(TeamPermissions.Courses, RequireFull = true)]
    [RequestSizeLimit(UploadStorage.MaxUploadBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = UploadStorage.MaxUploadBytes)]
    public async Task<ActionResult<ApiResponse<FileUploadResponse>>> Upload(
        [FromForm] IFormFile? file,
        [FromForm] string? category,
        CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(ApiResponse<FileUploadResponse>.Fail("No file was uploaded."));

        var ext = Path.GetExtension(file.FileName);
        if (string.IsNullOrEmpty(ext) || !AllowedExtensions.Contains(ext))
            return BadRequest(ApiResponse<FileUploadResponse>.Fail("This file type is not allowed."));
        if (!string.IsNullOrWhiteSpace(file.ContentType)
            && !file.ContentType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase)
            && !MediaLinks.AllowedMimeTypes.Contains(file.ContentType))
            return BadRequest(ApiResponse<FileUploadResponse>.Fail("This file type is not allowed."));

        var sanitizedCategory = string.IsNullOrWhiteSpace(category) ? "general" : category.Trim().ToLowerInvariant();
        sanitizedCategory = new string(sanitizedCategory.Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
        if (string.IsNullOrEmpty(sanitizedCategory)) sanitizedCategory = "general";
        var uploadsRoot = Path.Combine(UploadStorage.Root(config, env), sanitizedCategory);
        Directory.CreateDirectory(uploadsRoot);

        var cleanFileName = Path.GetFileNameWithoutExtension(file.FileName);
        cleanFileName = new string(cleanFileName.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());
        if (string.IsNullOrEmpty(cleanFileName)) cleanFileName = "file";

        var storedFileName = $"{Guid.NewGuid():N}_{cleanFileName}{ext.ToLowerInvariant()}";

        if (s3.IsConfigured)
        {
            var objectKey = $"courses/library/{sanitizedCategory}/{storedFileName}";
            await using (var stream = file.OpenReadStream())
                await s3.UploadAsync(objectKey, stream, string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType, ct);

            var previewUrl = await s3.GeneratePresignedDownloadUrlAsync(objectKey, TimeSpan.FromHours(2), ct);
            return Ok(ApiResponse<FileUploadResponse>.Ok(new FileUploadResponse(
                Url: MediaLinks.ToRef(objectKey),
                FileName: file.FileName,
                FileSize: file.Length,
                ContentType: file.ContentType,
                ObjectKey: objectKey,
                AccessUrl: string.IsNullOrWhiteSpace(previewUrl) ? null : previewUrl), "File stored."));
        }

        var fullPath = Path.Combine(uploadsRoot, storedFileName);
        await using (var stream = new FileStream(fullPath, FileMode.Create))
            await file.CopyToAsync(stream, ct);

        var relativeUrl = $"/uploads/{sanitizedCategory}/{storedFileName}";
        var absoluteUrl = UploadStorage.PublicUrl(config, HttpContext.Request, relativeUrl);

        return Ok(ApiResponse<FileUploadResponse>.Ok(new FileUploadResponse(
            Url: absoluteUrl,
            FileName: file.FileName,
            FileSize: file.Length,
            ContentType: file.ContentType), "File uploaded successfully. Ready for playback and download."));
    }

  /// <summary>Streams a private <c>courses/…</c> object for signed-in staff or enrolled students.</summary>
    [HttpGet("object")]
    [Authorize]
    [ResponseCache(NoStore = true, Duration = 0)]
    public async Task<IActionResult> Object([FromQuery] string objectKey, CancellationToken ct)
    {
        if (!MediaLinks.IsSafeKey(objectKey))
            return BadRequest(ApiResponse<object>.Fail("Invalid media key."));
        if (!await CanReadObjectAsync(objectKey, ct))
            return NotFound();
        if (!await s3.DoesObjectExistAsync(objectKey, ct))
            return NotFound();

        var opened = await s3.TryOpenReadAsync(objectKey, ct);
        if (opened is null) return NotFound();

        Response.Headers.CacheControl = "private, max-age=300";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(opened.Value.Stream, opened.Value.ContentType, enableRangeProcessing: true);
    }

    public sealed record MediaLinkRequest(string Url);
    public sealed record MediaLinkResponse(string Url, DateTime ExpiresAtUtc);

    [HttpPost("link")]
    [Authorize(Roles = "SuperAdmin,Admin,Staff,Mentor")]
    [TeamModule(TeamPermissions.Courses, AllowView = true)]
    public ActionResult<ApiResponse<MediaLinkResponse>> Link([FromBody] MediaLinkRequest request)
    {
        var path = UploadFileSigner.Normalize(request.Url);
        if (path is null || files.FileFor(path, env) is null)
            return NotFound(ApiResponse<MediaLinkResponse>.Fail("File not found."));
        return Ok(ApiResponse<MediaLinkResponse>.Ok(new MediaLinkResponse(files.Sign(path)!, DateTime.UtcNow.Add(UploadFileSigner.Lifetime))));
    }

    [HttpGet("file")]
    [AllowAnonymous]
    public IActionResult File([FromQuery] string p, [FromQuery] long e, [FromQuery] string s)
    {
        if (!files.IsValid(p, e, s)) return NotFound();
        var file = files.FileFor(p, env);
        if (file is null) return NotFound();
        Response.Headers.CacheControl = "private, max-age=300";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return PhysicalFile(file, UploadFileSigner.ContentType(file), enableRangeProcessing: true);
    }

    private async Task<bool> CanReadObjectAsync(string objectKey, CancellationToken ct)
    {
        if (currentUser.Role is not UserRole.User)
            return currentUser.IsAuthenticated;

        var resource = await resourceRepo.GetByObjectKeyAsync(objectKey, ct);
        return resource is not null
               && currentUser.UserId is { } userId
               && await access.CanSeeAsync(userId, resource.CourseId, ct);
    }
}