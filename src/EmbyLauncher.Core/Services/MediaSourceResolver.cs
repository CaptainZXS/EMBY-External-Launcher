using Emby.ApiClient.Model;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Resolves an Emby item into a concrete <see cref="PlaybackSource"/> using
/// only verified data: the item's MediaSources, the server-provided stream URLs
/// and the documented URL builders in <see cref="EmbyApiClient"/>.
///
/// The internal players never compose their own Emby URLs and never assume a
/// server filesystem path is reachable on this client. Local-file playback for
/// external players remains in <see cref="MediaResolver"/>.
/// </summary>
public sealed class MediaSourceResolver
{
    private readonly EmbyApiClient _api;
    private readonly AppLogger _logger;

    public MediaSourceResolver(EmbyApiClient api, AppLogger logger)
    {
        _api = api;
        _logger = logger;
    }

    public async Task<PlaybackSource?> ResolveAsync(
        BaseItemDto item,
        PlaybackPreferences preferences,
        bool forceTranscode = false,
        string? mediaSourceId = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var full = item;
        if (full.MediaSources is not { Count: > 0 } && !string.IsNullOrWhiteSpace(full.Id))
        {
            // The grid/list DTO intentionally omits MediaSources. Fetch the full
            // item exactly once, only when we actually need stream information.
            full = await _api.GetItemAsync(full.Id!).ConfigureAwait(false) ?? item;
        }

        var source = full.MediaSources?
            .Where(s => string.IsNullOrWhiteSpace(mediaSourceId) ||
                        string.Equals(s.Id, mediaSourceId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.SupportsDirectStream == true)
            .ThenByDescending(s => s.SupportsDirectPlay == true)
            .FirstOrDefault();

        if (source is null || string.IsNullOrWhiteSpace(full.Id))
        {
            _logger.Warning("Media", $"No media source was reported by Emby for '{full.Name}'.");
            return null;
        }

        var transcode = forceTranscode ||
                        preferences.PreferredQuality == "Transcode" ||
                        (preferences.PreferredQuality != "Auto" && source.SupportsDirectStream != true);
        var url = transcode
            ? !string.IsNullOrWhiteSpace(source.TranscodingUrl)
                ? WithToken(source.TranscodingUrl)
                : _api.GetTranscodeUrl(full.Id!, source.Id)
            : !string.IsNullOrWhiteSpace(source.DirectStreamUrl)
                ? WithToken(source.DirectStreamUrl)
                : _api.GetDirectStreamUrl(full.Id!, source.Id);

        var result = new PlaybackSource
        {
            Url = url,
            ItemId = full.Id!,
            MediaSourceId = source.Id ?? string.Empty,
            Method = transcode ? PlayMethod.Transcode : PlayMethod.DirectStream,
            IsTranscode = transcode,
            CanSeek = true,
            RunTimeTicks = source.RunTimeTicks ?? full.RunTimeTicks ?? 0,
            Container = source.Container ?? string.Empty,
            BitrateKbps = source.Bitrate,
            DisplayNote = transcode
                ? $"Transcoding · {source.Container ?? "stream"} · {source.Bitrate?.ToString() ?? "?"} kbps"
                : $"Direct stream · {source.Container ?? "stream"} · {source.Bitrate?.ToString() ?? "?"} kbps"
        };

        foreach (var stream in source.MediaStreams ?? new List<MediaStream>())
        {
            var track = new PlaybackTrack
            {
                Index = stream.Index ?? 0,
                Kind = stream.Type,
                Codec = stream.Codec ?? string.Empty,
                Language = stream.Language ?? string.Empty,
                DisplayTitle = stream.DisplayTitle ?? string.Empty,
                IsDefault = stream.IsDefault ?? false,
                IsExternal = stream.IsExternal ?? false,
                Width = stream.Width,
                Height = stream.Height,
                FrameRate = stream.AverageFrameRate,
                BitRate = stream.BitRate
            };

            if (stream.Type == MediaStreamType.Subtitle && track.IsExternal)
                track.ExternalUrl = _api.GetSubtitleUrl(full.Id!, source.Id, stream.Index ?? 0, stream.Codec);

            switch (stream.Type)
            {
                case MediaStreamType.Audio: result.AudioTracks.Add(track); break;
                case MediaStreamType.Subtitle: result.SubtitleTracks.Add(track); break;
                case MediaStreamType.Video: result.VideoTrack = track; break;
            }
        }

        _logger.Info("Media", $"Resolved '{full.Name}' for internal playback: " +
                              $"{result.Method} ({result.Container}), {result.AudioTracks.Count} audio / " +
                              $"{result.SubtitleTracks.Count} subtitle track(s).");
        return result;
    }

    /// <summary>Server-provided URLs are relative; attach the session token once.</summary>
    private string WithToken(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        if (url.Contains("api_key=", StringComparison.OrdinalIgnoreCase)) return url;
        var separator = url.Contains('?') ? '&' : '?';
        return $"{url}{separator}api_key={_api.TokenForUrl}";
    }
}
