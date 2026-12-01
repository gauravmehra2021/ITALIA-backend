using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.StaticFiles;
using SSeuropa.Application.Interfaces;

namespace SSeuropa.Api.Storage;

/// <summary>
/// Files under /uploads are not public. A lesson the student may open receives a link that works for two hours.
/// </summary>
public sealed class UploadFileSigner(IConfiguration config) : IPlaybackUrlSigner
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(2);

    public string? Sign(string? storedUrl)
    {
        var path = Normalize(storedUrl);
        if (path is null) return storedUrl;
        var expires = DateTimeOffset.UtcNow.Add(Lifetime).ToUnixTimeSeconds();
        return $"/api/media/file?p={Uri.EscapeDataString(path)}&e={expires}&s={Signature(path, expires)}";
    }

    public bool IsValid(string path, long expires, string signature)
    {
        var normalized = Normalize(path);
        if (normalized is null || expires < DateTimeOffset.UtcNow.ToUnixTimeSeconds() || string.IsNullOrEmpty(signature))
            return false;
        var expected = Signature(normalized, expires);
        return expected.Length == signature.Length
               && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature));
    }

    /// <summary>Returns /uploads/… for a stored uploads path, or null for YouTube, S3, and other links.</summary>
    public static string? Normalize(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith("s3:", StringComparison.Ordinal)) return null;
        var path = Uri.TryCreate(url, UriKind.Absolute, out var abs) && abs.Scheme.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? abs.AbsolutePath
            : url.Split('?', '#')[0];
        path = "/" + Uri.UnescapeDataString(path).TrimStart('/');
        if (!path.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase)) return null;
        if (path.Contains("..", StringComparison.Ordinal) || path.Contains('\\')) return null;
        var ext = Path.GetExtension(path);
        if (ext is ".svg" or ".html" or ".htm" or ".js" or ".exe" or ".dll") return null;
        return path;
    }

    public string? FileFor(string path, IWebHostEnvironment env)
    {
        var normalized = Normalize(path);
        if (normalized is null) return null;
        var full = UploadStorage.SafePath(UploadStorage.Root(config, env), normalized["/uploads/".Length..]);
        return full is not null && File.Exists(full) ? full : null;
    }

    public static string ContentType(string path)
    {
        var provider = new FileExtensionContentTypeProvider();
        return provider.TryGetContentType(path, out var type) ? type : "application/octet-stream";
    }

    private string Signature(string path, long expires)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes("uploads:" + (config["Jwt:Key"] ?? "sseuropa")));
        var mac = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{path}|{expires}"));
        return Convert.ToBase64String(mac).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
