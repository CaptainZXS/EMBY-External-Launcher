using Emby.ApiClient.Model;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Resolves an Emby item into a concrete <see cref="PlaybackSource"/>.
///
/// The internal players never compose their own Emby URLs and never assume a
/// server filesystem path is reachable on this client. Negotiation follows the
/// verified Emby flow: POST <c>Items/{id}/PlaybackInfo</c> with a LibVLC device
/// profile, then use the server-selected MediaSource and its DirectStreamUrl /
/// TranscodingUrl / stream endpoint. Local-file playback for external players
/// remains in <see cref="MediaResolver"/>.
/// </summary>
public sealed class MediaSourceResolver
{
    private readonly EmbyApiClient _api;
    private readonly AppLogger _logger;

    /// <summary>Last user-safe failure reason (never contains credentials).</summary>
    public string? LastError { get; private set; }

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
        CancellationToken ct = default,
        long? startTicks = null,
        int? audioStreamIndex = null,
        int? subtitleStreamIndex = null)
    {
        LastError = null;
        ct.ThrowIfCancellationRequested();

        var full = item;
        if (full.MediaSources is not { Count: > 0 } && !string.IsNullOrWhiteSpace(full.Id))
        {
            // Grid/list DTOs intentionally omit MediaSources. Fetch the full
            // item exactly once, only when we actually need stream information.
            try
            {
                full = await _api.GetItemWithFieldsAsync(full.Id!).ConfigureAwait(false) ?? item;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (UnauthorizedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warning("Media", $"Full item details unavailable for '{item.Name}': {ex.Message}");
            }
        }

        if (string.IsNullOrWhiteSpace(full.Id))
        {
            LastError = "The selected item has no Emby identifier.";
            return null;
        }

        var sources = full.MediaSources ?? new List<MediaSourceInfo>();
        PlaybackInfoResponse? playbackInfo = null;

        try
        {
            var request = BuildPlaybackInfoRequest(
                full.Id!, preferences, startTicks, mediaSourceId, audioStreamIndex, subtitleStreamIndex);
            playbackInfo = await _api.GetPostedPlaybackInfoAsync(full.Id!, request, ct).ConfigureAwait(false);
            if (playbackInfo?.MediaSources is { Count: > 0 })
                sources = playbackInfo.MediaSources;
            else if (playbackInfo is not null)
                _logger.Debug("Media",
                    $"PlaybackInfo for '{full.Name}' returned no media sources (error={playbackInfo.ErrorCode}).");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (UnauthorizedException)
        {
            // Let the connection layer turn a 401 into an authentication-required state.
            throw;
        }
        catch (Exception ex)
        {
            // Negotiation failure must not block playback when the item already
            // carries usable MediaSources; fall back to them and keep diagnostics.
            _logger.Warning("Media", $"PlaybackInfo negotiation failed for '{full.Name}': {ex.Message}");
        }

        if (sources.Count == 0)
        {
            LastError = playbackInfo is null
                ? "Playback information could not be negotiated with the Emby server and no media source was reported."
                : "The Emby server reported no playable media source for this item.";
            _logger.Warning("Media", LastError);
            return null;
        }

        var source = SelectSource(sources, preferences, forceTranscode, mediaSourceId);
        if (source is null)
        {
            LastError = "No compatible media source was found for this item.";
            _logger.Warning("Media", LastError);
            return null;
        }

        var wantsTranscode = forceTranscode || preferences.PreferredQuality == "Transcode";
        var canTranscode = source.SupportsTranscoding == true &&
                           (!string.IsNullOrWhiteSpace(source.TranscodingUrl) ||
                            !string.IsNullOrWhiteSpace(source.Container) || source.Path is not null);

        string url;
        PlayMethod method;
        bool isTranscode;

        if (wantsTranscode && canTranscode)
        {
            isTranscode = true;
            method = PlayMethod.Transcode;
            url = BuildTranscodeUrl(full, source);
        }
        else if (source.SupportsDirectStream == true)
        {
            isTranscode = false;
            method = PlayMethod.DirectStream;
            url = BuildDirectStreamUrl(full, source);
        }
        else if (canTranscode)
        {
            isTranscode = true;
            method = PlayMethod.Transcode;
            url = BuildTranscodeUrl(full, source);
        }
        else if (source.SupportsDirectPlay == true && IsHttpPath(source.Path))
        {
            isTranscode = false;
            method = PlayMethod.DirectPlay;
            url = Tokenize(source.Path!);
        }
        else if (source.SupportsDirectPlay == true)
        {
            // The server path is not assumed reachable from this machine; use
            // the documented HTTP direct stream endpoint instead.
            isTranscode = false;
            method = PlayMethod.DirectStream;
            url = BuildDirectStreamUrl(full, source);
        }
        else
        {
            LastError = "The media source does not expose a playable direct or transcoded stream.";
            _logger.Warning("Media", LastError);
            return null;
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            LastError = "The media stream URL could not be constructed.";
            _logger.Warning("Media", LastError);
            return null;
        }

        var result = new PlaybackSource
        {
            Url = url,
            ItemId = full.Id!,
            MediaSourceId = source.Id ?? string.Empty,
            PlaySessionId = string.IsNullOrWhiteSpace(playbackInfo?.PlaySessionId)
                ? null
                : playbackInfo!.PlaySessionId,
            Method = method,
            IsTranscode = isTranscode,
            CanSeek = true,
            RunTimeTicks = source.RunTimeTicks ?? full.RunTimeTicks ?? 0,
            Container = source.Container ?? string.Empty,
            BitrateKbps = source.Bitrate is { } bitrate ? bitrate / 1000 : null,
            DisplayNote = (isTranscode ? "Transcoding" : method == PlayMethod.DirectPlay ? "Direct play" : "Direct stream")
                          + $" · {source.Container ?? "stream"} · " +
                          (source.Bitrate is { } b ? $"{b / 1000} kbps" : "bitrate unknown")
        };

        if (source.RequiredHttpHeaders is { Count: > 0 })
        {
            foreach (var pair in source.RequiredHttpHeaders)
                result.RequiredHttpHeaders[pair.Key] = pair.Value;
        }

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
                IsForced = stream.IsForced ?? false,
                IsTextSubtitle = stream.IsTextSubtitleStream ?? false,
                Width = stream.Width,
                Height = stream.Height,
                FrameRate = stream.AverageFrameRate,
                BitRate = stream.BitRate
            };

            if (stream.Type == MediaStreamType.Subtitle && track.IsExternal)
            {
                if (!string.IsNullOrWhiteSpace(stream.DeliveryUrl))
                {
                    track.ExternalUrl = stream.IsExternalUrl == true
                        ? stream.DeliveryUrl
                        : Tokenize(stream.DeliveryUrl);
                }
                else
                {
                    track.ExternalUrl = _api.GetSubtitleUrl(full.Id!, source.Id, stream.Index ?? 0, stream.Codec);
                }
            }

            switch (stream.Type)
            {
                case MediaStreamType.Audio: result.AudioTracks.Add(track); break;
                case MediaStreamType.Subtitle: result.SubtitleTracks.Add(track); break;
                case MediaStreamType.Video: result.VideoTrack = track; break;
            }
        }

        result.DefaultAudioIndex = source.DefaultAudioStreamIndex
            ?? audioStreamIndex
            ?? result.AudioTracks.FirstOrDefault(t => t.IsDefault)?.Index
            ?? result.AudioTracks.FirstOrDefault()?.Index;
        result.DefaultSubtitleIndex = source.DefaultSubtitleStreamIndex
            ?? subtitleStreamIndex
            ?? result.SubtitleTracks.FirstOrDefault(t => t.IsDefault)?.Index;

        var rawChapters = full.Chapters is { Count: > 0 } ? full.Chapters : source.Chapters;
        if (rawChapters is { Count: > 0 })
        {
            var mapped = rawChapters.Select((chapter, index) => new PlaybackChapter
            {
                Index = chapter.ChapterIndex ?? index,
                Name = chapter.Name ?? string.Empty,
                StartTicks = chapter.StartPositionTicks ?? -1
            });
            result.Chapters.AddRange(PlaybackChapterNavigator.Normalize(mapped));
        }

        _logger.Info("Media", $"Resolved '{full.Name}' for internal playback: " +
                              $"{result.Method} ({source.Container ?? "stream"}), session " +
                              $"{result.PlaySessionId ?? "<generated>"}, " +
                              $"{result.AudioTracks.Count} audio / {result.SubtitleTracks.Count} subtitle track(s), " +
                              $"{result.Chapters.Count} chapter(s). URL: {Redact(url)}");
        return result;
    }

    private PlaybackInfoRequest BuildPlaybackInfoRequest(
        string itemId, PlaybackPreferences preferences, long? startTicks,
        string? mediaSourceId, int? audioStreamIndex, int? subtitleStreamIndex)
    {
        var maxBitrate = preferences.PreferredQuality switch
        {
            "1080p" => 12_000_000L,
            "720p" => 6_000_000L,
            "480p" => 2_000_000L,
            _ => DeviceProfileFactory.DefaultMaxStreamingBitrate
        };

        return new PlaybackInfoRequest
        {
            Id = itemId,
            UserId = _api.UserId,
            MaxStreamingBitrate = maxBitrate,
            StartTimeTicks = startTicks,
            MediaSourceId = string.IsNullOrWhiteSpace(mediaSourceId) ? null : mediaSourceId,
            AudioStreamIndex = audioStreamIndex,
            SubtitleStreamIndex = subtitleStreamIndex,
            EnableDirectPlay = true,
            EnableDirectStream = true,
            EnableTranscoding = true,
            AllowVideoStreamCopy = true,
            AllowAudioStreamCopy = true,
            IsPlayback = true,
            AutoOpenLiveStream = true,
            DeviceProfile = DeviceProfileFactory.CreateLibVlcProfile()
        };
    }

    private static MediaSourceInfo? SelectSource(
        IReadOnlyList<MediaSourceInfo> sources, PlaybackPreferences preferences,
        bool forceTranscode, string? mediaSourceId)
    {
        IReadOnlyList<MediaSourceInfo> candidates = sources;
        if (!string.IsNullOrWhiteSpace(mediaSourceId))
        {
            var filtered = sources
                .Where(s => string.Equals(s.Id, mediaSourceId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (filtered.Count > 0) candidates = filtered;
        }

        if (forceTranscode || preferences.PreferredQuality == "Transcode")
        {
            var transcoded = candidates.FirstOrDefault(s =>
                s.SupportsTranscoding == true && !string.IsNullOrWhiteSpace(s.TranscodingUrl));
            if (transcoded is not null) return transcoded;
        }

        var directStream = candidates.FirstOrDefault(s => s.SupportsDirectStream == true);
        if (directStream is not null) return directStream;

        var transcode = candidates.FirstOrDefault(s => s.SupportsTranscoding == true);
        if (transcode is not null) return transcode;

        var directPlay = candidates.FirstOrDefault(s => s.SupportsDirectPlay == true);
        if (directPlay is not null) return directPlay;

        return candidates.FirstOrDefault();
    }

    private string BuildDirectStreamUrl(BaseItemDto item, MediaSourceInfo source)
    {
        if (!string.IsNullOrWhiteSpace(source.DirectStreamUrl))
            return Tokenize(source.DirectStreamUrl);

        var isAudio = string.Equals(item.MediaType, "Audio", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(item.Type, "Audio", StringComparison.OrdinalIgnoreCase);
        return _api.GetStreamUrl(item.Id!, source.Id, source.Container, item.MediaType, isAudio);
    }

    private string BuildTranscodeUrl(BaseItemDto item, MediaSourceInfo source)
    {
        if (!string.IsNullOrWhiteSpace(source.TranscodingUrl))
            return Tokenize(source.TranscodingUrl);

        // Legacy fallback only when the server marks the source transcode-capable
        // but does not include a transcoding URL in PlaybackInfo.
        return _api.GetTranscodeUrl(item.Id!, source.Id);
    }

    private string Tokenize(string rawUrl)
    {
        var absolute = _api.ResolveServerUrl(rawUrl);
        return _api.ApplyToken(absolute);
    }

    private static bool IsHttpPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
         path.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    private static string Redact(string url)
    {
        var index = url.IndexOf("api_key=", StringComparison.OrdinalIgnoreCase);
        if (index < 0) return url;
        var end = url.IndexOf('&', index);
        return end < 0 ? url[..index] : url[..index] + url[end..];
    }
}
