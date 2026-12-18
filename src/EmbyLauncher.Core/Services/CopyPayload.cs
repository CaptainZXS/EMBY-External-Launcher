using System.Globalization;
using System.Text;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Builds the strings that the UI places on the Windows clipboard for
/// "copy" context-menu actions. This class is deliberately free of any UI
/// dependency so the payloads can be verified in tests.
///
/// SECURITY: no password, API key or access token is ever added to a payload.
/// Media URLs are generated WITHOUT the token query parameter (the user can
/// still authenticate in the player); server summaries contain only identity
/// and endpoint information.
/// </summary>
public static class CopyPayload
{
    /// <summary>Normalized, user-entered server address (scheme://host[:port][/path]).</summary>
    public static string Address(string? url) =>
        string.IsNullOrWhiteSpace(url) ? string.Empty : EmbyApiClient.NormalizeUrl(url);

    /// <summary>Host name or IP address parsed from a server URL, or null when invalid.</summary>
    public static string? Host(string? url)
    {
        if (!TryParse(url, out var uri) || uri is null) return null;
        return string.IsNullOrWhiteSpace(uri.Host) ? null : uri.Host;
    }

    /// <summary>Port used by a server URL (explicit or the scheme default), or null.</summary>
    public static string? Port(string? url)
    {
        if (!TryParse(url, out var uri) || uri is null) return null;
        return uri.Port > 0 ? uri.Port.ToString(CultureInfo.InvariantCulture) : null;
    }

    /// <summary>
    /// Non-secret summary of a saved connection. Used by "Copy relevant
    /// information". Credential fields are intentionally not part of it.
    /// </summary>
    public static string ConnectionSummary(
        ServerProfile? profile,
        string? serverId,
        string? serverName,
        string? authenticatedUser)
    {
        if (profile is null) return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine("Connection: " + Value(profile.Name));
        sb.AppendLine("Server address: " + Value(Address(profile.Url)));
        sb.AppendLine("IP / hostname: " + Value(Host(profile.Url)));
        sb.AppendLine("Port: " + Value(Port(profile.Url)));
        sb.AppendLine("Server name: " + Value(serverName));
        sb.AppendLine("Server ID: " + Value(serverId));
        sb.AppendLine("Username: " + Value(profile.Username));
        sb.AppendLine("User ID: " + Value(profile.UserId));
        sb.AppendLine("Authentication: " + profile.AuthMethod);
        sb.AppendLine("Device ID: " + Value(profile.DeviceId));
        if (!string.IsNullOrWhiteSpace(authenticatedUser) &&
            !string.Equals(authenticatedUser, profile.Username, StringComparison.Ordinal))
            sb.AppendLine("Authenticated user: " + authenticatedUser);
        return sb.ToString().TrimEnd();
    }

    /// <summary>Human-readable technical information about a library/media item.</summary>
    public static string MediaInfo(BaseItemDto item)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Title: " + Value(item.Name));
        sb.AppendLine("Type: " + Value(item.Type));
        sb.AppendLine("Item ID: " + Value(item.Id));

        var year = item.ProductionYear;
        if (year.HasValue) sb.AppendLine("Year: " + year.Value);
        if (!string.IsNullOrWhiteSpace(item.SeriesName)) sb.AppendLine("Series: " + item.SeriesName);
        if (item.ParentIndexNumber.HasValue && item.IndexNumber.HasValue)
            sb.AppendLine($"Episode: S{item.ParentIndexNumber.Value:00}E{item.IndexNumber.Value:00}");
        if (item.Genres is { Count: > 0 }) sb.AppendLine("Genres: " + string.Join(", ", item.Genres));
        if (item.CommunityRating.HasValue) sb.AppendLine($"Rating: {item.CommunityRating.Value:0.0}/10");
        if (!string.IsNullOrWhiteSpace(item.OfficialRating)) sb.AppendLine("Certificate: " + item.OfficialRating);
        if (item.RunTimeTicks.HasValue)
            sb.AppendLine("Runtime: " + TimeSpan.FromTicks(item.RunTimeTicks.Value).ToString(@"hh\:mm"));

        var path = FilePath(item);
        if (!string.IsNullOrWhiteSpace(path)) sb.AppendLine("File path: " + path);

        var source = item.MediaSources?.FirstOrDefault();
        if (source is not null)
        {
            if (!string.IsNullOrWhiteSpace(source.Container)) sb.AppendLine("Container: " + source.Container);
            if (source.Size.HasValue)
                sb.AppendLine("Size: " + (source.Size.Value / 1024 / 1024) + " MB");

            var streams = source.MediaStreams ?? new List<MediaStream>();
            var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
            if (video is not null)
            {
                var resolution = video.Width.HasValue && video.Height.HasValue
                    ? $" {video.Width.Value}x{video.Height.Value}" : string.Empty;
                var fps = video.AverageFrameRate.HasValue
                    ? $", {video.AverageFrameRate.Value:0.00} fps" : string.Empty;
                sb.AppendLine("Video: " + Value(video.Codec) + resolution + fps);
            }

            var audio = streams.Where(s => s.Type == MediaStreamType.Audio)
                .Select(s => $"#{s.Index} {Value(s.Codec)} ({s.Channels}ch, {Value(s.Language)})");
            var audioList = audio.ToList();
            if (audioList.Count > 0) sb.AppendLine("Audio: " + string.Join("; ", audioList));

            var subtitles = streams.Where(s => s.Type == MediaStreamType.Subtitle)
                .Select(s => $"#{s.Index} {Value(s.DisplayTitle ?? s.Codec)} ({Value(s.Language)})");
            var subtitleList = subtitles.ToList();
            if (subtitleList.Count > 0) sb.AppendLine("Subtitles: " + string.Join("; ", subtitleList));
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Server-reported file path for an item, if present.</summary>
    public static string FilePath(BaseItemDto item)
    {
        var sourcePath = item.MediaSources?.FirstOrDefault()?.Path;
        if (!string.IsNullOrWhiteSpace(sourcePath)) return sourcePath!;
        return string.IsNullOrWhiteSpace(item.Path) ? string.Empty : item.Path!;
    }

    /// <summary>
    /// Direct-stream media URL WITHOUT the api_key/access token. The token is
    /// deliberately excluded so the clipboard never leaks a credential; an
    /// authorized player can supply its own authentication.
    /// </summary>
    public static string SafeMediaUrl(string? baseUrl, string? itemId, string? mediaSourceId = null)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(itemId)) return string.Empty;

        var root = EmbyApiClient.NormalizeUrl(baseUrl).TrimEnd('/');
        var url = $"{root}/Items/{Uri.EscapeDataString(itemId)}/file";
        if (!string.IsNullOrWhiteSpace(mediaSourceId))
            url += "?MediaSourceId=" + Uri.EscapeDataString(mediaSourceId!);
        return url;
    }

    private static bool TryParse(string? url, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(EmbyApiClient.NormalizeUrl(url), UriKind.Absolute, out uri)) return false;
        return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
    }

    private static string Value(string? text) => string.IsNullOrWhiteSpace(text) ? "—" : text;
}
