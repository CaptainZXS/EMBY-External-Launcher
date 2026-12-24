using System.Text.Json;
using Emby.ApiClient.Model;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Players;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Single owner of playback for the application. It resolves Emby media,
/// selects either an in-app engine or a legacy external player adapter, and
/// delegates all start/progress/stop reporting to <see cref="PlaybackSessionManager"/>.
/// Only one primary session is active at a time.
/// </summary>
public sealed class PlaybackManager : IDisposable
{
    /// <summary>How long previous/next navigation waits for the new media's duration
    /// and seek capability before starting playback without a percentage seek.</summary>
    private static readonly TimeSpan PercentageSeekTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan UnknownDurationGrace = TimeSpan.FromSeconds(1);

    private readonly EmbyApiClient _api;
    private readonly WebSocketManager _ws;
    private readonly AppLogger _logger;
    private readonly SettingsManager _settings;
    private readonly MediaResolver _resolver;
    private readonly MediaSourceResolver _sourceResolver;

    private IPlayerAdapter? _externalPlayer;
    private IPlaybackEngine? _engine;
    private BaseItemDto? _item;
    private PlaybackSource? _source;
    private readonly List<BaseItemDto> _externalQueue = new();
    private List<BaseItemDto>? _externalSeriesEpisodes;
    private string? _externalSeriesKey;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private volatile bool _acceptEngineStatus;
    private bool _disposed;

    public event EventHandler<PlaybackStateEventArgs>? StateChanged;
    public event EventHandler<string>? Message;

    public PlaybackSessionManager Session { get; }
    public BaseItemDto? CurrentItem => _item;
    public PlaybackSource? ActiveSource => _source;
    /// <summary>Last user-facing external playback failure, cleared on success.</summary>
    public string? LastError { get; private set; }
    /// <summary>True while an external player process is the active playback engine.</summary>
    public bool IsExternalPlayback => _externalPlayer is not null;
    public IReadOnlyList<BaseItemDto> ExternalQueue => _externalQueue;
    public bool IsPlaying
    {
        get
        {
            if (!Session.HasSession) return false;
            if (_externalPlayer is not null) return _externalPlayer.IsRunning;
            return _engine?.IsPlaying ?? false;
        }
    }
    public string ResolutionNote => _source?.DisplayNote ?? string.Empty;
    public bool HasInternalEngine => _engine is not null;

    public PlaybackManager(EmbyApiClient api, WebSocketManager ws, AppLogger logger, SettingsManager settings)
    {
        _api = api;
        _ws = ws;
        _logger = logger;
        _settings = settings;
        _resolver = new MediaResolver(api, settings.Current, logger);
        _sourceResolver = new MediaSourceResolver(api, logger);
        Session = new PlaybackSessionManager(api, logger, settings);
        Session.StateChanged += OnSessionStateChanged;
        ws.CommandReceived += WsOnCommandReceived;
    }

    /// <summary>Register the internal video/audio engine (called by the app at startup).</summary>
    public void RegisterEngine(IPlaybackEngine engine)
    {
        if (_engine is not null)
        {
            _engine.StatusChanged -= OnEngineStatusChanged;
            _engine.Error -= OnEngineError;
        }
        _engine = engine;
        engine.StatusChanged += OnEngineStatusChanged;
        engine.Error += OnEngineError;
        _logger.Info("Playback", $"Internal playback engine registered: {engine.GetType().Name}.");
    }

    public void UnregisterEngine(IPlaybackEngine engine)
    {
        if (!ReferenceEquals(_engine, engine)) return;
        engine.StatusChanged -= OnEngineStatusChanged;
        engine.Error -= OnEngineError;
        _engine = null;
    }

    public Task<bool> StartAsync(BaseItemDto item, CancellationToken ct = default) =>
        StartWithOptionsAsync(item, null, null, null, null, false, ct);

    /// <summary>
    /// Force the configured external player for any media type (video or audio),
    /// used when Media Remote selects an item from the Emby library while the
    /// external player is enabled. Bypasses the internal-engine audio preference.
    /// </summary>
    public Task<bool> StartExternalForcedAsync(BaseItemDto item,
        IReadOnlyList<BaseItemDto>? queue = null, CancellationToken ct = default) =>
        StartExternalAsync(item, null, false, queue, preserveNavigation: false, ct);

    /// <summary>Play an explicitly chosen Emby URL (legacy external transcode path).</summary>
    public Task<bool> StartWithUrlAsync(BaseItemDto item, string url, CancellationToken ct = default) =>
        StartExternalResolvedAsync(item, new MediaResolution
        {
            Kind = MediaResolutionKind.HttpTranscode,
            PathOrUrl = url,
            Display = url,
            CanControlPlayback = false
        }, startTicks: null, queue: null, preserveNavigation: false, ct);

    /// <summary>
    /// Start playback with options supplied by a remote Play command or resume UI.
    /// <paramref name="queue"/> supplies the ordered list used for external-player
    /// next/previous content swapping.
    /// </summary>
    public async Task<bool> StartWithOptionsAsync(
        BaseItemDto item,
        long? startTicks,
        string? mediaSourceId,
        int? audioStreamIndex,
        int? subtitleStreamIndex,
        bool forceTranscode,
        CancellationToken ct = default,
        IReadOnlyList<BaseItemDto>? queue = null,
        double? startFraction = null)
    {
        var engine = _engine;
        if (engine is null || !ShouldUseInternalEngine(item))
            return await StartExternalAsync(item, startTicks, forceTranscode, queue,
                preserveNavigation: false, ct).ConfigureAwait(false);

        // Serialize playback lifecycle changes so rapid Previous/Next requests
        // are applied in order and can never leave two media opening at once.
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _acceptEngineStatus = false;
            await StopCoreAsync(ct, flushReports: false).ConfigureAwait(false);
            // A percentage carry-over starts at zero and seeks once the new
            // media's real duration and seek capability are known, rather than
            // resuming to this item's unrelated saved position.
            var hasStartFraction = startFraction.HasValue;
            var fraction = hasStartFraction ? PlaybackPositionSync.NormalizeFraction(startFraction!.Value) : 0;
            var resume = hasStartFraction ? 0 : startTicks ?? ResumeTicks(item);
            _item = item;

            var source = await _sourceResolver.ResolveAsync(
                item, _settings.Current.Playback, forceTranscode, mediaSourceId, ct,
                startTicks: resume, audioStreamIndex: audioStreamIndex,
                subtitleStreamIndex: subtitleStreamIndex).ConfigureAwait(false);
            if (source is null || string.IsNullOrWhiteSpace(source.Url))
            {
                _item = null;
                _source = null;
                Message?.Invoke(this, _sourceResolver.LastError
                    ?? "No playable source was found for this item.");
                return false;
            }

            _pendingAudio = audioStreamIndex;
            _pendingSubtitle = subtitleStreamIndex;

            _source = source;
            var volume = (int)Math.Round(Math.Clamp(_settings.Current.Playback.DefaultVolume, 0f, 1f) * 100);
            try { await engine.SetVolumeAsync(volume, false, ct).ConfigureAwait(false); }
            catch (Exception ex) { _logger.Warning("Playback", $"Initial volume could not be applied: {ex.Message}"); }

            // Engines that can apply an initial media position (LibVLC
            // start-time option) begin directly at the equivalent percentage,
            // avoiding a blocking wait for the new stream's duration.
            var playStartTicks = resume;
            var appliedInitialPosition = false;
            if (hasStartFraction && fraction > 0 && engine.SupportsInitialPosition &&
                source.RunTimeTicks > 0)
            {
                var target = PlaybackPositionSync.CalculateTargetTicks(fraction, source.RunTimeTicks);
                target = PlaybackPositionSync.ClampSeekTarget(target, source.RunTimeTicks);
                if (target > 0)
                {
                    playStartTicks = target;
                    appliedInitialPosition = true;
                }
            }

            if (!await engine.PlayAsync(source, playStartTicks, ct).ConfigureAwait(false))
            {
                _acceptEngineStatus = false;
                _source = null;
                _item = null;
                Message?.Invoke(this, "The internal player could not open the media stream. " +
                                      "The codec may be unsupported or the server stream may be unavailable.");
                return false;
            }
            _acceptEngineStatus = true;

            var sessionStartTicks = playStartTicks;
            if (hasStartFraction && fraction > 0 && !appliedInitialPosition)
            {
                var seekedPosition = await SeekToFractionWhenReadyAsync(engine, fraction, ct).ConfigureAwait(false);
                if (seekedPosition > 0) sessionStartTicks = seekedPosition;
            }

            // Queue the start report and return control to the player without
            // waiting for Emby HTTP delivery; the durable outbox flushes in the
            // background so Previous/Next switching is never held by network
            // latency or a slow stop report from the previous item.
            await Session.StartAsync(item, source, sessionStartTicks, null, ct, volume, false,
                flushReports: false).ConfigureAwait(false);
            _logger.Info("Playback", $"Started '{item.Name}' internally ({source.Method}, session {Session.PlaySessionId}).");
            ApplyPendingTracks();
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _acceptEngineStatus = false;
            return false;
        }
        catch (Exception ex)
        {
            _acceptEngineStatus = false;
            _logger.Error("Playback", "Could not start playback.", ex);
            Message?.Invoke(this, "Playback failed: " + ex.Message);
            return false;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>
    /// Wait for the newly opened media to expose its duration and seek
    /// capability, then seek to the equivalent percentage. Any unknown
    /// duration, non-seekable stream or rejected seek falls back to position 0
    /// instead of reporting a position that was never reached.
    /// </summary>
    private async Task<long> SeekToFractionWhenReadyAsync(IPlaybackEngine engine, double fraction,
        CancellationToken ct)
    {
        var startedUtc = DateTime.UtcNow;
        var deadline = startedUtc + PercentageSeekTimeout;
        var sawMediaStarting = false;
        DateTime? unknownDurationSince = null;
        PlaybackStatusSnapshot? snapshot = null;

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            snapshot = engine.Snapshot();
            if (snapshot.State == PlaybackStateKind.Failed ||
                snapshot.State == PlaybackStateKind.Completed)
            {
                _logger.Info("Playback",
                    $"Percentage seek skipped: the new media stopped while opening ({snapshot.State}).");
                return 0;
            }

            // LibVLC can briefly report Stopped/NothingSpecial immediately
            // after Play() before the opening transition is processed. Only
            // treat Stopped as final once the media started or after a short
            // startup grace period.
            if (snapshot.State == PlaybackStateKind.Stopped)
            {
                if (sawMediaStarting || DateTime.UtcNow - startedUtc > TimeSpan.FromMilliseconds(1200))
                {
                    _logger.Info("Playback",
                        "Percentage seek skipped: the new media stopped while opening (Stopped).");
                    return 0;
                }
            }
            else if (snapshot.State is PlaybackStateKind.Opening or PlaybackStateKind.Playing
                     or PlaybackStateKind.Paused || snapshot.DurationTicks > 0)
            {
                sawMediaStarting = true;
            }

            if (snapshot.DurationTicks > 0 && snapshot.CanSeek) break;

            if (snapshot.DurationTicks > 0 && snapshot.State == PlaybackStateKind.Playing && !snapshot.CanSeek)
            {
                _logger.Info("Playback", "Percentage seek skipped: the new media is not seekable.");
                return 0;
            }

            if (snapshot.DurationTicks <= 0 &&
                (snapshot.State is PlaybackStateKind.Playing or PlaybackStateKind.Paused))
            {
                unknownDurationSince ??= DateTime.UtcNow;
                if (DateTime.UtcNow - unknownDurationSince > UnknownDurationGrace)
                {
                    _logger.Info("Playback", "Percentage seek skipped: the new media duration is unknown.");
                    return 0;
                }
            }

            await Task.Delay(100, ct).ConfigureAwait(false);
        }

        if (snapshot is null || snapshot.DurationTicks <= 0)
        {
            _logger.Info("Playback", "Percentage seek skipped: the new media duration is unknown.");
            return 0;
        }
        if (!snapshot.CanSeek)
        {
            _logger.Info("Playback", "Percentage seek skipped: the new media is not seekable.");
            return 0;
        }

        var target = PlaybackPositionSync.ClampSeekTarget(
            PlaybackPositionSync.CalculateTargetTicks(fraction, snapshot.DurationTicks),
            snapshot.DurationTicks);
        if (target <= 0) return 0;

        bool accepted;
        try
        {
            accepted = await engine.TrySeekAsync(target, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warning("Playback", $"Percentage seek failed: {ex.Message}");
            return 0;
        }

        if (!accepted)
        {
            _logger.Warning("Playback",
                $"Percentage seek to {TimeSpan.FromTicks(target):hh\\:mm\\:ss} was rejected by the engine.");
            return 0;
        }

        // A synchronous seek request only proves LibVLC accepted the new time.
        // Confirm the position the engine actually reached before it is used as
        // the session start position reported to Emby.
        var reached = await ConfirmSeekReachedAsync(engine, target, snapshot.DurationTicks, ct)
            .ConfigureAwait(false);
        if (reached <= 0)
        {
            _logger.Warning("Playback",
                $"Percentage seek to {TimeSpan.FromTicks(target):hh\\:mm\\:ss} was accepted but no position was confirmed.");
            return 0;
        }

        _logger.Info("Playback",
            $"Preserved playback position at {fraction:P0}: {TimeSpan.FromTicks(reached):hh\\:mm\\:ss} " +
            $"of {TimeSpan.FromTicks(snapshot.DurationTicks):hh\\:mm\\:ss} (target {TimeSpan.FromTicks(target):hh\\:mm\\:ss}).");
        return reached;
    }

    /// <summary>
    /// Poll the engine after an accepted seek and return only a position the
    /// player actually reports reaching. Never returns an unconfirmed target.
    /// </summary>
    private async Task<long> ConfirmSeekReachedAsync(IPlaybackEngine engine, long target,
        long durationTicks, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(1800);
        var tolerance = Math.Max(TimeSpan.FromSeconds(1.5).Ticks, durationTicks / 200);
        long lastObserved = 0;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var current = engine.Snapshot();
            lastObserved = Math.Max(0, current.PositionTicks);
            if (Math.Abs(lastObserved - target) <= tolerance) return lastObserved;
            if (current.State is PlaybackStateKind.Failed or PlaybackStateKind.Completed or PlaybackStateKind.Stopped)
                break;
            await Task.Delay(75, ct).ConfigureAwait(false);
        }
        if (lastObserved > 0)
        {
            _logger.Info("Playback",
                $"Percentage seek reached {TimeSpan.FromTicks(lastObserved):hh\\:mm\\:ss} " +
                $"(requested {TimeSpan.FromTicks(target):hh\\:mm\\:ss}); reporting the observed position.");
        }
        return lastObserved;
    }

    /// <summary>
    /// Video plays through the internal engine unless the user opted into an
    /// external player; audio always uses the internal engine when available.
    /// </summary>
    private bool ShouldUseInternalEngine(BaseItemDto item)
    {
        if (_engine is null) return false;
        var isAudio = string.Equals(item.MediaType, "Audio", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(item.Type, "Audio", StringComparison.OrdinalIgnoreCase);
        return isAudio || _settings.Current.Playback.UseInternalVideoPlayer;
    }

    private int? _pendingAudio;
    private int? _pendingSubtitle;

    private void ApplyPendingTracks()
    {
        if (_engine is null) return;
        if (_pendingAudio is not null) _ = _engine.SelectAudioTrackAsync(_pendingAudio.Value);
        if (_pendingSubtitle is not null) _ = _engine.SelectSubtitleTrackAsync(_pendingSubtitle.Value);
        _pendingAudio = null;
        _pendingSubtitle = null;
    }

    private async Task<bool> StartExternalAsync(
        BaseItemDto item, long? startTicks, bool forceTranscode,
        IReadOnlyList<BaseItemDto>? queue, bool preserveNavigation, CancellationToken ct)
    {
        var full = await EnrichForExternalAsync(item, ct).ConfigureAwait(false);
        var mode = forceTranscode ? PlaybackMode.HttpStream : _settings.Current.Players.PlaybackMode;
        var resolution = _resolver.Resolve(full, mode);
        return await StartExternalResolvedAsync(full, resolution, startTicks, queue, preserveNavigation, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// External players resolve direct files / path mappings from media source
    /// metadata. List tiles may omit it, so load the full item when needed.
    /// </summary>
    private async Task<BaseItemDto> EnrichForExternalAsync(BaseItemDto item, CancellationToken ct)
    {
        var hasSourceInfo = item.MediaSources is { Count: > 0 } || !string.IsNullOrWhiteSpace(item.Path);
        if (hasSourceInfo || string.IsNullOrWhiteSpace(item.Id)) return item;
        try
        {
            return await _api.GetItemWithFieldsAsync(item.Id, null, ct).ConfigureAwait(false) ?? item;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Debug("Playback", $"Full item details unavailable for external playback of '{item.Name}': {ex.Message}");
            return item;
        }
    }

    private async Task<bool> StartExternalResolvedAsync(
        BaseItemDto item, MediaResolution resolution, long? startTicks,
        IReadOnlyList<BaseItemDto>? queue, bool preserveNavigation, CancellationToken ct)
    {
        LastError = null;
        if (string.IsNullOrWhiteSpace(resolution.PathOrUrl))
        {
            LastError = resolution.Error ?? "No playable source was found for this item.";
            Message?.Invoke(this, LastError);
            return false;
        }

        var resume = startTicks ?? ResumeTicks(item);
        var kind = ResolveKind(_settings.Current.Players.DefaultPlayer);
        var existing = _externalPlayer;

        if (existing is not null && existing.IsRunning && existing.Kind == kind)
        {
            // Next/previous content swap: keep the running external player and
            // load the new item into it through its control interface.
            var swapSource = BuildExternalSource(item, resolution, existing.CanSeek);
            var previousPosition = Session.PositionTicks;
            try
            {
                var snapshot = await PollExternalAsync(existing).ConfigureAwait(false);
                if (snapshot is not null)
                    previousPosition = Math.Max(previousPosition, snapshot.PositionTicks);
            }
            catch { /* keep the session position */ }

            try
            {
                await Session.StopAsync(previousPosition, false, ct).ConfigureAwait(false);
                if (!await existing.ReplaceAsync(resolution.PathOrUrl, resume, ct).ConfigureAwait(false))
                {
                    _item = null;
                    _source = null;
                    LastError = "The external player could not switch to the new item.";
                    Message?.Invoke(this, LastError);
                    return false;
                }
            }
            catch (Exception ex)
            {
                _item = null;
                _source = null;
                _logger.Warning("Playback", $"External player content swap failed: {ex.Message}");
                LastError = "The external player could not switch to the new item: " + ex.Message;
                Message?.Invoke(this, LastError);
                return false;
            }

            _item = item;
            _source = swapSource;
            ApplyExternalNavigation(queue, preserveNavigation);
            await Session.StartAsync(item, swapSource, resume, _ => PollExternalAsync(existing), ct)
                .ConfigureAwait(false);
            LastError = null;
            _logger.Info("Playback",
                $"Switched external player to '{item.Name}' via {PlayerFactory.DisplayName(kind)} ({resolution.Kind}).");
            return true;
        }

        // Fresh launch: keep the queue/series snapshot across StopAsync so a
        // relaunch triggered by next/previous still knows its neighbours.
        var savedQueue = preserveNavigation ? _externalQueue.ToList() : null;
        var savedSeries = preserveNavigation ? _externalSeriesEpisodes : null;
        var savedSeriesKey = preserveNavigation ? _externalSeriesKey : null;
        await StopAsync(ct).ConfigureAwait(false);

        var adapter = PlayerFactory.Create(kind, _settings.Current.Players);
        bool started;
        try
        {
            started = await adapter.PlayAsync(resolution.PathOrUrl, resume, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            adapter.Dispose();
            _logger.Warning("Playback", $"External player launch failed: {ex.Message}");
            LastError = ex.Message;
            Message?.Invoke(this, "Playback failed: " + ex.Message);
            return false;
        }
        if (!started)
        {
            adapter.Dispose();
            LastError = "The external player could not be started.";
            Message?.Invoke(this, LastError);
            return false;
        }

        _externalPlayer = adapter;
        _item = item;
        _source = BuildExternalSource(item, resolution, adapter.CanSeek);
        if (preserveNavigation)
        {
            _externalQueue.Clear();
            if (savedQueue is not null) _externalQueue.AddRange(savedQueue);
            _externalSeriesEpisodes = savedSeries;
            _externalSeriesKey = savedSeriesKey;
        }
        else
        {
            ApplyExternalNavigation(queue, preserveNavigation: false);
        }

        adapter.Exited += (_, _) =>
        {
            // Ignore exits of a player instance that was already replaced.
            if (!ReferenceEquals(_externalPlayer, adapter)) return;
            _ = Task.Run(async () =>
            {
                var position = Session.PositionTicks;
                try
                {
                    // Capture the external player's final observed position
                    // rather than relying only on the last periodic poll.
                    var snapshot = await PollExternalAsync(adapter).ConfigureAwait(false);
                    if (snapshot is not null && snapshot.PositionTicks > position)
                        position = snapshot.PositionTicks;
                }
                catch { /* keep last polled position */ }
                await Session.PushStatusAsync(new PlaybackStatusSnapshot
                {
                    State = PlaybackStateKind.Stopped,
                    PositionTicks = position
                }).ConfigureAwait(false);
            });
        };

        await Session.StartAsync(item, _source, resume, _ => PollExternalAsync(adapter), ct).ConfigureAwait(false);
        LastError = null;
        _logger.Info("Playback", $"Started '{item.Name}' via {PlayerFactory.DisplayName(kind)} ({resolution.Kind}).");
        return true;
    }

    private static PlaybackSource BuildExternalSource(BaseItemDto item, MediaResolution resolution, bool canSeek) => new()
    {
        Url = resolution.PathOrUrl,
        ItemId = item.Id ?? string.Empty,
        MediaSourceId = item.MediaSources?.FirstOrDefault()?.Id ?? string.Empty,
        CanSeek = canSeek,
        Method = resolution.Kind is MediaResolutionKind.DirectFile or MediaResolutionKind.NetworkShare
            ? PlayMethod.DirectPlay
            : PlayMethod.DirectStream,
        DisplayNote = resolution.Error ?? resolution.Display,
        RunTimeTicks = item.RunTimeTicks ?? item.MediaSources?.FirstOrDefault()?.RunTimeTicks ?? 0
    };

    private void ApplyExternalNavigation(IReadOnlyList<BaseItemDto>? queue, bool preserveNavigation)
    {
        if (preserveNavigation) return;
        _externalQueue.Clear();
        if (queue is not null)
            _externalQueue.AddRange(queue.Where(q => !string.IsNullOrWhiteSpace(q.Id)));
        _externalSeriesEpisodes = null;
        _externalSeriesKey = null;
    }

    private async Task<BaseItemDto?> FindAdjacentAsync(int delta, CancellationToken ct)
    {
        if (_item is null) return null;

        if (string.Equals(_item.Type, "Episode", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(_item.SeriesId))
        {
            try
            {
                if (_externalSeriesEpisodes is null || _externalSeriesKey != _item.SeriesId)
                {
                    var result = await _api.GetSeriesEpisodesAsync(_item.SeriesId!, ct).ConfigureAwait(false);
                    _externalSeriesEpisodes = result?.Items ?? new List<BaseItemDto>();
                    _externalSeriesKey = _item.SeriesId;
                }
                var index = _externalSeriesEpisodes.FindIndex(e => e.Id == _item.Id);
                if (index >= 0)
                    return PlaybackQueueNavigator.Adjacent(_externalSeriesEpisodes, _item.Id, delta);
            }
            catch (Exception ex)
            {
                _logger.Warning("Playback", $"Episode navigation could not load series episodes: {ex.Message}");
            }
        }

        return PlaybackQueueNavigator.Adjacent(_externalQueue, _item.Id, delta);
    }

    /// <summary>True when the active external playback has a previous/next item.</summary>
    public async Task<bool> CanGoAdjacentAsync(int delta, CancellationToken ct = default)
    {
        if (_externalPlayer is null || _item is null) return false;
        return await FindAdjacentAsync(delta, ct).ConfigureAwait(false) is not null;
    }

    /// <summary>
    /// Swap the external player to the previous (-1) or next (+1) item in the
    /// playback queue or the current series, preserving the running player
    /// window where the adapter supports in-place loading.
    /// </summary>
    public async Task<bool> GoAdjacentAsync(int delta, CancellationToken ct = default)
    {
        if (_externalPlayer is null || _item is null) return false;
        try
        {
            var target = await FindAdjacentAsync(delta, ct).ConfigureAwait(false);
            if (target is null) return false;
            return await StartExternalAsync(target, null, false, null, preserveNavigation: true, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Error("Playback", "Could not change the external player item.", ex);
            LastError = "Playback failed: " + ex.Message;
            Message?.Invoke(this, LastError);
            return false;
        }
    }

    private async Task<PlaybackStatusSnapshot?> PollExternalAsync(IPlayerAdapter adapter)
    {
        var status = await adapter.GetStatusAsync(CancellationToken.None).ConfigureAwait(false);
        var state = status.State switch
        {
            PlayerState.Playing => PlaybackStateKind.Playing,
            PlayerState.Paused => PlaybackStateKind.Paused,
            PlayerState.Stopped => PlaybackStateKind.Stopped,
            _ => PlaybackStateKind.None
        };
        return new PlaybackStatusSnapshot
        {
            State = state,
            PositionTicks = status.PositionTicks,
            DurationTicks = status.DurationTicks,
            VolumeLevel = status.VolumeLevel,
            IsMuted = status.Muted,
            CanSeek = adapter.CanSeek
        };
    }

    private long ResumeTicks(BaseItemDto item) =>
        _settings.Current.Playback.ResumePlayback ? item.UserData?.PlaybackPositionTicks ?? 0 : 0;

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(ct, flushReports: true).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>
    /// Stop the active player and end the Emby session. The session stop is
    /// durably queued before the native engine is stopped; network flushing is
    /// performed after the engine stops (and can be deferred to the background
    /// for Previous/Next switches) so switching never blocks on HTTP latency.
    /// </summary>
    private async Task StopCoreAsync(CancellationToken ct, bool flushReports)
    {
        _acceptEngineStatus = false;
        var engine = _engine;
        var external = _externalPlayer;
        var position = Session.PositionTicks;
        if (engine is not null)
        {
            try
            {
                var snapshot = engine.Snapshot();
                if (snapshot.PositionTicks > 0) position = snapshot.PositionTicks;
            }
            catch (Exception ex) { _logger.Debug("Playback", $"Final position snapshot unavailable: {ex.Message}"); }
        }
        else if (external is not null)
        {
            try
            {
                var snapshot = await PollExternalAsync(external).ConfigureAwait(false);
                if (snapshot is not null) position = Math.Max(position, snapshot.PositionTicks);
            }
            catch { /* keep the session position */ }
        }

        // Queue the final stop with the position captured above and clear the
        // session ownership before touching the engine, so stale engine events
        // cannot be attributed to the new playback.
        await Session.StopAsync(position, false, ct, flushReports: false).ConfigureAwait(false);

        if (engine is not null)
        {
            try { await engine.StopAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) { _logger.Warning("Playback", $"Engine stop failed: {ex.Message}"); }
        }
        if (external is not null)
        {
            try { await external.StopAsync(ct).ConfigureAwait(false); }
            catch { /* player may already have exited */ }
            external.Dispose();
        }

        _externalPlayer = null;
        _source = null;
        _item = null;
        _externalQueue.Clear();
        _externalSeriesEpisodes = null;
        _externalSeriesKey = null;

        if (flushReports)
        {
            try { await Session.FlushPendingReportsAsync(dueOnly: false, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { _logger.Debug("Playback", $"Stop report flush: {ex.Message}"); }
        }
    }

    public async Task SeekAsync(long ticks, CancellationToken ct = default)
    {
        bool accepted;
        if (_externalPlayer is not null)
            accepted = await _externalPlayer.SeekAsync(ticks, ct).ConfigureAwait(false);
        else if (_engine is not null)
            accepted = await _engine.TrySeekAsync(ticks, ct).ConfigureAwait(false);
        else return;
        // Only tell Emby about a seek the playback engine actually accepted.
        if (accepted) await Session.SeekAsync(ticks, ct).ConfigureAwait(false);
    }

    public async Task SetPausedAsync(bool paused, CancellationToken ct = default)
    {
        if (_externalPlayer is not null)
        {
            if (paused) await _externalPlayer.PauseAsync(ct).ConfigureAwait(false);
            else await _externalPlayer.UnpauseAsync(ct).ConfigureAwait(false);
        }
        else if (_engine is not null)
        {
            if (paused) await _engine.PauseAsync(ct).ConfigureAwait(false);
            else await _engine.ResumeAsync(ct).ConfigureAwait(false);
        }
        else return;
        await Session.SetPausedAsync(paused, ct).ConfigureAwait(false);
    }

    public async Task SetVolumeAsync(int level, bool muted, CancellationToken ct = default)
    {
        if (_externalPlayer is not null)
        {
            await _externalPlayer.SetVolumeAsync(level, ct).ConfigureAwait(false);
            await _externalPlayer.SetMutedAsync(muted, ct).ConfigureAwait(false);
        }
        else if (_engine is not null) await _engine.SetVolumeAsync(level, muted, ct).ConfigureAwait(false);
        else return;
        await Session.SetVolumeAsync(level, muted, ct).ConfigureAwait(false);
    }

    /// <summary>Apply volume to the engine immediately without a server report (slider drag).</summary>
    public async Task SetVolumeLiveAsync(int level, bool muted, CancellationToken ct = default)
    {
        if (_externalPlayer is not null)
            await _externalPlayer.SetVolumeAsync(level, ct).ConfigureAwait(false);
        else if (_engine is not null)
            await _engine.SetVolumeAsync(level, muted, ct).ConfigureAwait(false);
    }

    public async Task<bool> SetRateAsync(float rate, CancellationToken ct = default)
    {
        if (_externalPlayer is not null || _engine is null) return false;
        var ok = await _engine.SetRateAsync(rate, ct).ConfigureAwait(false);
        if (ok)
        {
            _logger.Info("Playback", $"Playback rate set to {rate:0.##}x.");
            if (Session.HasSession)
            {
                // Report the new rate as an immediate progress update where supported.
                try
                {
                    var snapshot = _engine.Snapshot();
                    await Session.PushStatusAsync(snapshot, ct).ConfigureAwait(false);
                }
                catch { /* rate reporting is best effort */ }
            }
        }
        return ok;
    }

    public async Task SelectAudioTrackAsync(int index, CancellationToken ct = default)
    {
        if (_externalPlayer is null && _engine is not null)
            await _engine.SelectAudioTrackAsync(index, ct).ConfigureAwait(false);
        await Session.SetAudioStreamIndexAsync(index < 0 ? null : index, ct).ConfigureAwait(false);
    }

    public async Task SelectSubtitleTrackAsync(int index, CancellationToken ct = default)
    {
        if (_externalPlayer is null && _engine is not null)
            await _engine.SelectSubtitleTrackAsync(index, ct).ConfigureAwait(false);
        await Session.SetSubtitleStreamIndexAsync(index < 0 ? null : index, ct).ConfigureAwait(false);
    }

    private void OnEngineStatusChanged(object? sender, PlaybackStatusSnapshot status)
    {
        if (!_acceptEngineStatus) return;
        _ = Session.PushStatusAsync(status);
    }

    private void OnEngineError(object? sender, string message) => Message?.Invoke(this, message);

    private void OnSessionStateChanged(object? sender, PlaybackSessionEventArgs e) =>
        StateChanged?.Invoke(this, new PlaybackStateEventArgs
        {
            Item = e.Item,
            State = e.State.ToString(),
            PositionTicks = e.PositionTicks
        });

    private async void WsOnCommandReceived(object? sender, WsCommandEventArgs e)
    {
        if (!_settings.Current.Keyboard.RemoteControlEnabled) return;
        try
        {
            switch (e.MessageType)
            {
                case "Play":
                    var play = e.Data.Deserialize<PlayRequestDto>();
                    var id = play?.ItemIds?.FirstOrDefault();
                    if (id is not null)
                    {
                        var item = await _api.GetItemAsync(id).ConfigureAwait(false);
                        if (item is not null)
                            await StartWithOptionsAsync(item, play?.StartPositionTicks, play?.MediaSourceId,
                                play?.AudioStreamIndex, play?.SubtitleStreamIndex, false).ConfigureAwait(false);
                    }
                    break;

                case "Playstate":
                    var state = e.Data.Deserialize<PlaystateRequestDto>();
                    switch (state?.Command?.ToLowerInvariant())
                    {
                        case "pause": await SetPausedAsync(true).ConfigureAwait(false); break;
                        case "unpause": await SetPausedAsync(false).ConfigureAwait(false); break;
                        case "playpause": await SetPausedAsync(!Session.IsPaused).ConfigureAwait(false); break;
                        case "stop": await StopAsync().ConfigureAwait(false); break;
                        case "seek":
                            if (state.SeekPositionTicks.HasValue)
                                await SeekAsync(state.SeekPositionTicks.Value).ConfigureAwait(false);
                            break;
                    }
                    break;

                case "GeneralCommand":
                    var command = e.Data.Deserialize<GeneralCommandDto>();
                    if (command?.Name is "VolumeUp" or "VolumeDown" or "Mute" or "Unmute" or "ToggleMute")
                    {
                        var level = Math.Clamp(Session.VolumeLevel + (command.Name == "VolumeUp" ? 5 : -5), 0, 100);
                        var muted = command.Name is "Mute" or "ToggleMute" ? !Session.IsMuted :
                            command.Name == "Unmute" ? false : Session.IsMuted;
                        await SetVolumeAsync(level, muted).ConfigureAwait(false);
                    }
                    break;

                case "SetVolume":
                    if (e.Data.ValueKind == JsonValueKind.Number)
                        await SetVolumeAsync(e.Data.GetInt32(), Session.IsMuted).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("Playback", $"Remote command '{e.MessageType}' failed: {ex.Message}");
        }
    }

    private PlayerKind ResolveKind(PreferredPlayer preferred)
    {
        if (preferred != PreferredPlayer.Automatic)
        {
            var kind = preferred switch
            {
                PreferredPlayer.MpcHc => PlayerKind.MpcHc,
                PreferredPlayer.Vlc => PlayerKind.Vlc,
                PreferredPlayer.Mpv => PlayerKind.Mpv,
                PreferredPlayer.PotPlayer => PlayerKind.PotPlayer,
                _ => PlayerKind.Custom
            };
            EnsureExecutable(kind);
            return kind;
        }

        var players = _settings.Current.Players;
        bool Available(PlayerKind kind) => !string.IsNullOrWhiteSpace(ConfiguredExecutable(kind))
                                           || PlayerFactory.DetectExecutable(kind) is not null;
        // PotPlayer is the preferred player; the remaining controllable players
        // keep their previous priority order as fallbacks.
        var order = new[] { PlayerKind.PotPlayer, PlayerKind.Vlc, PlayerKind.Mpv, PlayerKind.MpcHc, PlayerKind.Custom };
        var chosen = order.FirstOrDefault(Available);
        if (chosen == PlayerKind.Custom && string.IsNullOrWhiteSpace(players.CustomExecutable))
            return PlayerKind.PotPlayer;
        EnsureExecutable(chosen);
        return chosen;
    }

    private string? ConfiguredExecutable(PlayerKind kind)
    {
        var p = _settings.Current.Players;
        return kind switch
        {
            PlayerKind.MpcHc => p.MpcHcExecutable,
            PlayerKind.Vlc => p.VlcExecutable,
            PlayerKind.Mpv => p.MpvExecutable,
            PlayerKind.PotPlayer => p.PotPlayerExecutable,
            _ => p.CustomExecutable
        };
    }

    private void EnsureExecutable(PlayerKind kind)
    {
        if (!string.IsNullOrWhiteSpace(ConfiguredExecutable(kind))) return;
        var detected = PlayerFactory.DetectExecutable(kind);
        if (detected is null) return;
        var p = _settings.Current.Players;
        switch (kind)
        {
            case PlayerKind.MpcHc: p.MpcHcExecutable = detected; break;
            case PlayerKind.Vlc: p.VlcExecutable = detected; break;
            case PlayerKind.Mpv: p.MpvExecutable = detected; break;
            case PlayerKind.PotPlayer: p.PotPlayerExecutable = detected; break;
        }
        var saved = _settings.Save();
        if (!saved.Success)
            _logger.Warning("Players", "Auto-detected player could not be saved: " + saved.Error);
        else
            _logger.Info("Players", $"Auto-detected {PlayerFactory.DisplayName(kind)} at {detected}");
    }

    /// <summary>
    /// Give queued playback reports a bounded opportunity to reach Emby
    /// (typically during shutdown). Unacknowledged rows stay in SQLite.
    /// </summary>
    public async Task<bool> FlushPendingReportsAsync(TimeSpan timeout)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeout);
            return await Session.FlushPendingReportsAsync(dueOnly: false, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _logger.Debug("Playback", "Pending playback report flush was interrupted: " + ex.Message);
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ws.CommandReceived -= WsOnCommandReceived;
        Session.StateChanged -= OnSessionStateChanged;
        if (_engine is not null)
        {
            _engine.StatusChanged -= OnEngineStatusChanged;
            _engine.Error -= OnEngineError;
        }
        Session.Dispose();
        _externalPlayer?.Dispose();
        _externalPlayer = null;
    }
}
