namespace SSeuropa.Application.Interfaces;

/// <summary>Turns a stored uploads path into a short-lived playback link. Other URLs are left unchanged.</summary>
public interface IPlaybackUrlSigner
{
    string? Sign(string? storedUrl);
}
