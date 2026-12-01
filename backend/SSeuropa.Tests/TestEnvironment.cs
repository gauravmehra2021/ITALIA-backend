using System.Runtime.CompilerServices;

namespace SSeuropa.Tests;

/// <summary>
/// Runs before any test. The API project's appsettings.Local.json may hold the real AWS keys;
/// tests must never write to the live S3 bucket, so storage stays on local disk.
/// </summary>
internal static class TestEnvironment
{
    [ModuleInitializer]
    internal static void Init() => Environment.SetEnvironmentVariable("Aws__Enabled", "false");
}
