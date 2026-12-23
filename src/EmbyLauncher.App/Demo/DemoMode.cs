#if DEV_BUILD
using System.IO;

namespace EmbyLauncher.App.Demo;

/// <summary>
/// Development-only Demo Mode entry. It is compiled only into Debug builds
/// (DEV_BUILD) and activates only when the EMBY_DEMO_MODE=1 environment
/// variable is explicitly set for the process. Normal launches are entirely
/// unaffected and keep the production authentication flow.
/// </summary>
public static class DemoMode
{
    public const string EnvironmentVariable = "EMBY_DEMO_MODE";

    public static bool IsRequested =>
        string.Equals(Environment.GetEnvironmentVariable(EnvironmentVariable), "1", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Environment.GetEnvironmentVariable(EnvironmentVariable), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Isolated temporary data directory for Demo Mode. Redirecting the storage
    /// root keeps demo settings, logs, artwork cache and the playback report
    /// database away from the user's real Emby launcher data.
    /// </summary>
    public static string DataDirectory =>
        Path.Combine(Path.GetTempPath(), "EmbyLauncher-DemoData");

    /// <summary>Redirects this process's storage to the isolated Demo Mode directory.</summary>
    public static void PrepareIsolatedStorage()
    {
        Directory.CreateDirectory(DataDirectory);
        Environment.SetEnvironmentVariable("EMBY_LAUNCHER_DATA_DIR", DataDirectory);
    }
}
#endif
