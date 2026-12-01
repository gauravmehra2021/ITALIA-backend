using SSeuropa.Application.Interfaces;

namespace SSeuropa.Application.Common;

/// <summary>
/// Private media is stored as <c>s3:{objectKey}</c>. Playback URLs are created when a lesson is opened.
/// </summary>
public static class MediaLinks
{
    public const string Prefix = "s3:";

    public static readonly HashSet<string> AllowedMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "video/mp4", "video/webm", "video/quicktime", "video/x-matroska",
        "audio/mpeg", "audio/mp3", "audio/wav", "audio/x-m4a", "audio/aac", "audio/ogg", "audio/mp4", "audio/webm",
        "application/pdf", "application/msword",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.ms-powerpoint",
        "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        "application/zip", "application/x-zip-compressed",
        "image/jpeg", "image/png", "image/webp", "image/gif"
    };

    public static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".mov", ".mkv",
        ".mp3", ".wav", ".m4a", ".aac", ".ogg",
        ".pdf", ".docx", ".pptx", ".zip",
        ".jpg", ".jpeg", ".png", ".webp", ".gif"
    };

    public static bool IsObjectRef(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

    public static string ToRef(string objectKey) => Prefix + objectKey.TrimStart('/');

    public static string KeyOf(string value) => value[Prefix.Length..].TrimStart('/');

    public static bool IsSafeKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 512) return false;
        if (!key.StartsWith("courses/", StringComparison.Ordinal)) return false;
        if (key.Contains("..", StringComparison.Ordinal) || key.Contains('\\') || key.Contains("://", StringComparison.Ordinal))
            return false;
        if (key.Any(char.IsControl)) return false;
        return true;
    }

    public static bool IsTemporaryAccessUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && (value.Contains("X-Amz-", StringComparison.Ordinal)
            || value.Contains(".amazonaws.com", StringComparison.OrdinalIgnoreCase)
            || value.Contains("/api/media/file?", StringComparison.OrdinalIgnoreCase));

    /// <summary>Keeps the stored private reference when a form sends back a short-lived playback link.</summary>
    public static string? KeepStored(string? current, string? incoming)
    {
        if (IsTemporaryAccessUrl(incoming)) return current;
        return string.IsNullOrWhiteSpace(incoming) ? null : incoming.Trim();
    }

    public static async Task<string?> PresentAsync(IAwsS3Service? storage, string? value, CancellationToken ct)
    {
        if (!IsObjectRef(value) || storage is null) return value;
        var key = KeyOf(value!);
        if (!IsSafeKey(key)) return null;
        return await storage.GeneratePresignedDownloadUrlAsync(key, TimeSpan.FromHours(2), ct);
    }
}
