namespace SSeuropa.Application.Common;

/// <summary>Sign-in settings (section "Auth").</summary>
public sealed class AuthOptions
{
    /// <summary>
    /// Accept the demo code 123456 for every verification step (OTP sign-in, password reset).
    /// Local development and tests only — it lets anyone reset any account, so it is off unless
    /// "Auth:AllowDemoOtp" is true (set only in appsettings.Development.json).
    /// </summary>
    public bool AllowDemoOtp { get; init; }

    public const string DemoCode = "123456";
}
