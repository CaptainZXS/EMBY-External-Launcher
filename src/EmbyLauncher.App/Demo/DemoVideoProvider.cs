#if DEV_BUILD
using System.Diagnostics;
using System.IO;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App.Demo;

/// <summary>
/// Generates a short, original local test clip with ffmpeg (when available)
/// so the real LibVLC playback surface can be exercised in Demo Mode without
/// streaming any external or copyrighted media. When ffmpeg is unavailable
/// the demo server simply reports no stream and the player UI still works.
/// </summary>
public static class DemoVideoProvider
{
    public static string? EnsureDemoVideo(string mediaDirectory, AppLogger logger)
    {
        try
        {
            Directory.CreateDirectory(mediaDirectory);
            var output = Path.Combine(mediaDirectory, "demo-loop.mp4");
            if (File.Exists(output) && new FileInfo(output).Length > 50_000) return output;

            var ffmpeg = FindFfmpeg();
            if (ffmpeg is null)
            {
                logger.Info("Demo", "ffmpeg not found; Demo Mode playback will use UI state only.");
                return null;
            }

            var args =
                "-y -hide_banner -loglevel error " +
                "-f lavfi -i \"gradients=s=1280x720:r=24:c0=0x0E2233:c1=0x145A4A:c2=0x1C7A5C:c3=0x0A1220:speed=0.012:duration=90\" " +
                "-f lavfi -i \"sine=frequency=220:sample_rate=44100:duration=90\" " +
                "-c:v libx264 -preset veryfast -crf 26 -pix_fmt yuv420p -c:a aac -b:a 64k -movflags +faststart -shortest \"" +
                output + "\"";
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                }
            };
            process.Start();
            if (!process.WaitForExit(45_000))
            {
                try { process.Kill(true); } catch { /* ignore */ }
                logger.Warning("Demo", "Demo clip generation timed out; continuing without a local clip.");
                return null;
            }
            if (process.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length > 50_000)
            {
                logger.Info("Demo", "Generated local demo clip: " + output);
                return output;
            }
            logger.Warning("Demo", "ffmpeg could not generate the demo clip (exit " + process.ExitCode + ").");
            return null;
        }
        catch (Exception ex)
        {
            logger.Warning("Demo", "Demo clip generation failed: " + ex.Message);
            return null;
        }
    }

    private static string? FindFfmpeg()
    {
        var onPath = WhereIs("ffmpeg.exe");
        if (onPath is not null) return onPath;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var wingetPackages = Path.Combine(local, "Microsoft", "WinGet", "Packages");
        if (!Directory.Exists(wingetPackages)) return null;
        try
        {
            var match = Directory.EnumerateFiles(wingetPackages, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault();
            return match;
        }
        catch
        {
            return null;
        }
    }

    private static string? WhereIs(string exe)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch { /* ignore malformed PATH entries */ }
        }
        return null;
    }
}
#endif
