using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using EmbyLauncher.Server.Models;
using EmbyLauncher.Server.Storage;

namespace EmbyLauncher.Server.Services;

/// <summary>
/// Extracts real technical metadata with ffprobe when available. Unknown values
/// stay null — nothing is invented when probing fails.
/// </summary>
public sealed class MediaProbeService
{
    private readonly string? _ffprobePath;
    private readonly string? _ffmpegPath;

    public string? FfprobePath => _ffprobePath;
    public string? FfmpegPath => _ffmpegPath;

    public MediaProbeService()
    {
        _ffprobePath = FindTool("ffprobe");
        _ffmpegPath = FindTool("ffmpeg");
    }

    public static string? FindTool(string name)
    {
        var exe = name + ".exe";
        var overridePath = Environment.GetEnvironmentVariable("EMBY_SERVER_" + name.ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath)) return overridePath;

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch { /* invalid path entry */ }
        }

        var roots = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"C:\ffmpeg", @"D:\ffmpeg", @"C:\Tools", @"D:\Tools"
        };
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (var found in Directory.EnumerateFiles(root, exe, SearchOption.AllDirectories)
                             .Take(40))
                    return found;
            }
            catch { /* inaccessible root */ }
        }
        return null;
    }

    public ProbeResult Probe(string filePath)
    {
        var result = new ProbeResult();
        if (_ffprobePath is null) return result;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _ffprobePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-print_format");
            psi.ArgumentList.Add("json");
            psi.ArgumentList.Add("-show_format");
            psi.ArgumentList.Add("-show_streams");
            psi.ArgumentList.Add(filePath);

            using var process = Process.Start(psi);
            if (process is null) return result;
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                result.Warning = "ffprobe timed out";
                return result;
            }
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                result.Warning = string.IsNullOrWhiteSpace(stderr) ? "ffprobe failed" : stderr.Trim();
                return result;
            }

            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            if (root.TryGetProperty("format", out var format))
            {
                if (format.TryGetProperty("duration", out var dur) && TryDouble(dur.GetString(), out var d))
                    result.DurationSeconds = d;
                if (format.TryGetProperty("bit_rate", out var br) && TryLong(br.GetString(), out var b))
                    result.Bitrate = b;
                if (format.TryGetProperty("tags", out var tags))
                {
                    result.Title = GetTag(tags, "title");
                    result.Artist = GetTag(tags, "artist");
                    result.Album = GetTag(tags, "album");
                }
            }
            if (root.TryGetProperty("streams", out var streams))
            {
                foreach (var s in streams.EnumerateArray())
                {
                    var type = GetString(s, "codec_type");
                    var codec = GetString(s, "codec_name");
                    if (type == "video" && result.VideoCodec is null)
                    {
                        result.VideoCodec = codec;
                        if (s.TryGetProperty("width", out var w) && w.TryGetInt32(out var width)) result.Width = width;
                        if (s.TryGetProperty("height", out var h) && h.TryGetInt32(out var height)) result.Height = height;
                        if (s.TryGetProperty("avg_frame_rate", out var afr)) result.FrameRate = ParseRate(afr.GetString());
                        if (result.FrameRate is null && s.TryGetProperty("r_frame_rate", out var rfr))
                            result.FrameRate = ParseRate(rfr.GetString());
                        if (s.TryGetProperty("bit_rate", out var vb) && TryLong(vb.GetString(), out var vbr))
                            result.Bitrate ??= vbr;
                    }
                    else if (type == "audio")
                    {
                        result.AudioCodec ??= codec;
                        result.AudioTracks.Add(new TrackDto
                        {
                            Codec = codec,
                            Language = s.TryGetProperty("tags", out var at) ? GetTag(at, "language") : null,
                            Channels = s.TryGetProperty("channels", out var ch) && ch.TryGetInt32(out var channels) ? channels : null,
                            Title = s.TryGetProperty("tags", out var at2) ? GetTag(at2, "title") : null
                        });
                    }
                    else if (type == "subtitle")
                    {
                        result.SubtitleTracks.Add(new TrackDto
                        {
                            Codec = codec,
                            Language = s.TryGetProperty("tags", out var st) ? GetTag(st, "language") : null,
                            Title = s.TryGetProperty("tags", out var st2) ? GetTag(st2, "title") : null
                        });
                    }
                }
            }
            result.Success = true;
        }
        catch (Exception ex)
        {
            result.Warning = "ffprobe error: " + ex.Message;
        }
        return result;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? GetTag(JsonElement tags, string name)
    {
        foreach (var prop in tags.EnumerateObject())
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                return prop.Value.GetString();
        return null;
    }

    private static double? ParseRate(string? rate)
    {
        if (string.IsNullOrWhiteSpace(rate) || rate == "0/0") return null;
        var parts = rate.Split('/');
        if (parts.Length == 2 && TryDouble(parts[0], out var num) && TryDouble(parts[1], out var den) && den != 0)
            return Math.Round(num / den, 3);
        return TryDouble(rate, out var v) ? v : null;
    }

    private static bool TryDouble(string? value, out double result) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result);
    private static bool TryLong(string? value, out long result) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
}

public sealed class ProbeResult
{
    public bool Success { get; set; }
    public string? Warning { get; set; }
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public double? DurationSeconds { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public double? FrameRate { get; set; }
    public string? VideoCodec { get; set; }
    public string? AudioCodec { get; set; }
    public long? Bitrate { get; set; }
    public List<TrackDto> AudioTracks { get; } = new();
    public List<TrackDto> SubtitleTracks { get; } = new();

    public void ApplyTo(MediaItemDto item)
    {
        item.DurationSeconds = DurationSeconds;
        item.Width = Width;
        item.Height = Height;
        item.FrameRate = FrameRate;
        item.VideoCodec = VideoCodec;
        item.AudioCodec = AudioCodec;
        item.Bitrate = Bitrate;
        item.AudioTracks = AudioTracks.Count > 0 ? AudioTracks : null;
        item.SubtitleTracks = SubtitleTracks.Count > 0 ? SubtitleTracks : null;
        item.MetadataProvider = Success ? "local" : "none";
        item.MetadataUpdatedAt = Success ? ServerDatabase.UtcNow() : null;
    }
}
