using System.Text.RegularExpressions;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

public enum MediaResolutionKind
{
    Unavailable,
    DirectFile,
    NetworkShare,
    HttpDirectStream,
    HttpTranscode
}

public sealed class MediaResolution
{
    public MediaResolutionKind Kind { get; set; }
    public string PathOrUrl { get; set; } = string.Empty;
    public string Display { get; set; } = string.Empty;
    public bool CanControlPlayback { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// API access does not imply filesystem access. This resolver checks locally
/// reachable file paths / network shares first, then falls back to Emby HTTP
/// streaming. A server-side path is never assumed to exist on this machine.
/// </summary>
public sealed class MediaResolver
{
    private readonly EmbyApiClient _api;
    private readonly AppSettings _settings;
    private readonly AppLogger _logger;

    public MediaResolver(EmbyApiClient api, AppSettings settings, AppLogger logger)
    {
        _api = api;
        _settings = settings;
        _logger = logger;
    }

    public MediaResolution Resolve(BaseItemDto item, PlaybackMode mode = PlaybackMode.Auto)
    {
        var source = item.MediaSources?.FirstOrDefault();
        var serverPath = !string.IsNullOrWhiteSpace(source?.Path) ? source.Path : item.Path;
        var mediaSourceId = source?.Id;

        if (mode != PlaybackMode.HttpStream && !string.IsNullOrWhiteSpace(serverPath))
        {
            var mapped = ApplyMappings(serverPath!);
            if (File.Exists(mapped))
            {
                _logger.Info("Media", $"Resolved '{item.Name}' to a local file.");
                return new MediaResolution
                {
                    Kind = MediaResolutionKind.DirectFile,
                    PathOrUrl = mapped,
                    Display = mapped,
                    CanControlPlayback = true
                };
            }

            if (IsNetworkPath(mapped))
            {
                // A UNC path may exist but be unreachable; try a cheap metadata
                // probe rather than assuming it works.
                try
                {
                    var exists = File.Exists(mapped) || Directory.Exists(Path.GetPathRoot(mapped) ?? string.Empty);
                    if (exists)
                    {
                        _logger.Info("Media", $"Resolved '{item.Name}' to a network share.");
                        return new MediaResolution
                        {
                            Kind = MediaResolutionKind.NetworkShare,
                            PathOrUrl = mapped,
                            Display = mapped,
                            CanControlPlayback = true
                        };
                    }
                }
                catch (Exception ex)
                {
                    _logger.Warning("Media", $"Network share not accessible: {ex.Message}");
                }
            }
        }

        var mediaType = item.MediaType ?? "Video";
        var url = _api.GetDirectStreamUrl(item.Id!, mediaSourceId);
        _logger.Info("Media", $"Resolved '{item.Name}' to HTTP direct stream ({mediaType}).");
        return new MediaResolution
        {
            Kind = MediaResolutionKind.HttpDirectStream,
            PathOrUrl = url,
            Display = url,
            CanControlPlayback = false,
            Error = !string.IsNullOrWhiteSpace(serverPath) && mode == PlaybackMode.Auto
                ? "Server file path is not accessible on this client; streaming over HTTP."
                : null
        };
    }

    public string GetTranscodeUrl(BaseItemDto item)
    {
        var source = item.MediaSources?.FirstOrDefault();
        return _api.GetTranscodeUrl(item.Id!, source?.Id);
    }

    public string ApplyMappings(string serverPath)
    {
        var result = Normalize(serverPath);
        foreach (var mapping in _settings.PathMappings.Where(m => m.Enabled))
        {
            var from = Normalize(mapping.ServerPrefix);
            var to = Normalize(mapping.ClientPrefix);
            if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)) continue;

            if (result.StartsWith(from, StringComparison.OrdinalIgnoreCase))
            {
                var remainder = result[from.Length..].TrimStart('/', '\\');
                return to + Path.DirectorySeparatorChar + remainder.Replace('/', Path.DirectorySeparatorChar);
            }
        }
        return result;
    }

    private static string Normalize(string path)
    {
        var value = path.Trim();
        var unc = value.StartsWith("\\\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal);
        return unc ? value.Replace('/', '\\') : value.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
    }

    private static bool IsNetworkPath(string path) =>
        path.StartsWith("\\\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal);
}
