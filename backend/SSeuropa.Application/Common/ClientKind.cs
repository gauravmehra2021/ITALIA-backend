using System.Security.Claims;

namespace SSeuropa.Application.Common;

/// <summary>Which app a sign-in token belongs to: the website ("web") or the phone app ("app").</summary>
public static class ClientKind
{
    public const string ClaimType = "client";
    public const string Web = "web";
    public const string App = "app";

    /// <summary>Tokens issued before this claim existed count as website tokens.</summary>
    public static bool IsApp(ClaimsPrincipal? principal) => principal?.FindFirst(ClaimType)?.Value == App;
}
