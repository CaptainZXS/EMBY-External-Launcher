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
    private bool _disposed;

    public event EventHandler<PlaybackStateEventArgs>? StateChanged;
    public event EventHandler<string>? Message;

    public PlaybackSessionManager Session { get; }
    public BaseItemDto? CurrentItem => _item;
    public PlaybackSource? ActiveSource => _source;
    public bool IsPlaying => Session.HasSession && (_engine?.IsPlaying ?? _externalPlayer?.IsRunning ?? false);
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

    /// <summary>Play an explicitly chosen Emby URL (legacy external transcode path).</summary>
    public Task<bool> StartWithUrlAsync(BaseItemDto item, string url, CancellationToken ct = default) =>
        StartExternalAsync(item, new MediaResolution
        {
            Kind = MediaResolutionKind.HttpTranscode,
            PathOrUrl = url,
            Display = url,
            CanControlPlayback = false
        }, ResumeTicks(item), ct);

    /// <summary>Start playback with options supplied by a remote Play command or resume UI.</summary>
    public async Task<bool> StartWithOptionsAsync(
        BaseItemDto item,
        long? startTicks,
        string? mediaSourceId,
        int? audioStreamIndex,
        int? subtitleStreamIndex,
        bool forceTranscode,
        CancellationToken ct = default)
    {
        try
        {
            await StopAsync(ct).ConfigureAwait(false);
            var resume = startTicks ?? ResumeTicks(item);
            _item = item;

            if (_engine is not null)
            {
                var source = await _sourceResolver.ResolveAsync(
                    item, _settings.Current.Playback, forceTranscode, mediaSourceId, ct,
                    startTicks: resume, audioStreamIndex: audioStreamIndex,
                    subtitleStreamIndex: subtitleStreamIndex).ConfigureAwait(false);
                if (source is null || string.IsNullOrWhiteSpace(source.Url))
                {
                    Message?.Invoke(this, _sourceResolver.LastError
                        ?? "No playable source was found for this item.");
                    return false;
                }

                _pendingAudio = audioStreamIndex;
                _pendingSubtitle = subtitleStreamIndex;

                _source = source;
                var volume = (int)Math.Round(Math.Clamp(_settings.Current.Playback.DefaultVolume, 0f, 1f) * 100);
                try { await _engine.SetVolumeAsync(volume, false, ct).ConfigureAwait(false); }
                catch (Exception ex) { _logger.Warning("Playback", $"Initial volume could not be applied: {ex.Message}"); }

                if (!await _engine.PlayAsync(source, resume, ct).ConfigureAwait(false))
                {
                    Message?.Invoke(this, "The internal player could not open the media stream. " +
                                          "The codec may be unsupported or the server stream may be unavailable.");
                    _source = null;
                    return false;
                }
                await Session.StartAsync(item, source, resume, null, ct, volume, false).ConfigureAwait(false);
                _logger.Info("Playback", $"Started '{item.Name}' internally ({source.Method}, session {Session.PlaySessionId}).");
                ApplyPendingTracks();
                return true;
            }

            var mode = forceTranscode ? PlaybackMode.HttpStream : _settings.Current.Players.PlaybackMode;
            var resolution = _resolver.Resolve(item, mode);
            var fallback = new PlaybackSource
            {
                Url = resolution.PathOrUrl,
                ItemId = item.Id ?? string.Empty,
                MediaSourceId = item.MediaSources?.FirstOrDefault()?.Id ?? string.Empty,
                CanSeek = true,
                Method = resolution.Kind == MediaResolutionKind.DirectFile ||
                         resolution.Kind == MediaResolutionKind.NetworkShare
                    ? PlayMethod.DirectPlay
                    : PlayMethod.DirectStream,
                DisplayNote = resolution.Display
            };
            return await StartExternalAsync(item, resolution, resume, ct, fallback).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Error("Playback", "Could not start playback.", ex);
            Message?.Invoke(this, "Playback failed: " + ex.Message);
            return false;
        }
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
        BaseItemDto item, MediaResolution resolution, long startTicks, CancellationToken ct,
        PlaybackSource? source = null)
    {
        if (string.IsNullOrWhiteSpace(resolution.PathOrUrl))
        {
            Message?.Invoke(this, "No playable source was found for this item.");
            return false;
        }

        var kind = ResolveKind(_settings.Current.Players.DefaultPlayer);
        var adapter = PlayerFactory.Create(kind, _settings.Current.Players);
        if (!await adapter.PlayAsync(resolution.PathOrUrl, startTicks, ct).ConfigureAwait(false))
        {
            Message?.Invoke(this, "The external player could not be started.");
            return false;
        }

        _externalPlayer = adapter;
        var playSource = source ?? new PlaybackSource
        {
            Url = resolution.PathOrUrl,
            ItemId = item.Id ?? string.Empty,
            MediaSourceId = item.MediaSources?.FirstOrDefault()?.Id ?? string.Empty,
            CanSeek = adapter.CanSeek,
            Method = resolution.Kind == MediaResolutionKind.DirectFile ||
                     resolution.Kind == MediaResolutionKind.NetworkShare
                ? PlayMethod.DirectPlay
                : PlayMethod.DirectStream,
            DisplayNote = resolution.Error ?? resolution.Display
        };
        _source = playSource;

        adapter.Exited += (_, _) =>
            _ = Session.PushStatusAsync(new PlaybackStatusSnapshot
            {
                State = PlaybackStateKind.Stopped,
                PositionTicks = Session.PositionTicks
            });

        await Session.StartAsync(item, playSource, startTicks, _ => PollExternalAsync(adapter), ct).ConfigureAwait(false);
        _logger.Info("Playback", $"Started '{item.Name}' via {PlayerFactory.DisplayName(kind)} ({resolution.Kind}).");
        return true;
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

        // Report the final position before disposing engine resources so a
        // closing player cannot overwrite it with a zeroed snapshot.
        await Session.StopAsync(position, false, ct).ConfigureAwait(false);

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
    }

    public async Task SeekAsync(long ticks, CancellationToken ct = default)
    {
        if (_engine is not null) await _engine.SeekAsync(ticks, ct).ConfigureAwait(false);
        else if (_externalPlayer is not null) await _externalPlayer.SeekAsync(ticks, ct).ConfigureAwait(false);
        else return;
        await Session.SeekAsync(ticks, ct).ConfigureAwait(false);
    }

    public async Task SetPausedAsync(bool paused, CancellationToken ct = default)
    {
        if (_engine is not null)
        {
            if (paused) await _engine.PauseAsync(ct).ConfigureAwait(false);
            else await _engine.ResumeAsync(ct).ConfigureAwait(false);
        }
        else if (_externalPlayer is not null)
        {
            if (paused) await _externalPlayer.PauseAsync(ct).ConfigureAwait(false);
            else await _externalPlayer.UnpauseAsync(ct).ConfigureAwait(false);
        }
        else return;
        await Session.SetPausedAsync(paused, ct).ConfigureAwait(false);
    }

    public async Task SetVolumeAsync(int level, bool muted, CancellationToken ct = default)
    {
        if (_engine is not null) await _engine.SetVolumeAsync(level, muted, ct).ConfigureAwait(false);
        else if (_externalPlayer is not null)
        {
            await _externalPlayer.SetVolumeAsync(level, ct).ConfigureAwait(false);
            if (muted) await _externalPlayer.ToggleMuteAsync().ConfigureAwait(false);
        }
        else return;
        await Session.SetVolumeAsync(level, muted, ct).ConfigureAwait(false);
    }

    /// <summary>Apply volume to the engine immediately without a server report (slider drag).</summary>
    public async Task SetVolumeLiveAsync(int level, bool muted, CancellationToken ct = default)
    {
        if (_engine is not null)
            await _engine.SetVolumeAsync(level, muted, ct).ConfigureAwait(false);
        else if (_externalPlayer is not null)
            await _externalPlayer.SetVolumeAsync(level, ct).ConfigureAwait(false);
    }

    public async Task<bool> SetRateAsync(float rate, CancellationToken ct = default)
    {
        if (_engine is null) return false;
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
        if (_engine is not null) await _engine.SelectAudioTrackAsync(index, ct).ConfigureAwait(false);
        await Session.SetAudioStreamIndexAsync(index < 0 ? null : index, ct).ConfigureAwait(false);
    }

    public async Task SelectSubtitleTrackAsync(int index, CancellationToken ct = default)
    {
        if (_engine is not null) await _engine.SelectSubtitleTrackAsync(index, ct).ConfigureAwait(false);
        await Session.SetSubtitleStreamIndexAsync(index < 0 ? null : index, ct).ConfigureAwait(false);
    }

    private void OnEngineStatusChanged(object? sender, PlaybackStatusSnapshot status) =>
        _ = Session.PushStatusAsync(status);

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
                _ => PlayerKind.Custom
            };
            EnsureExecutable(kind);
            return kind;
        }

        var players = _settings.Current.Players;
        bool Available(PlayerKind kind) => !string.IsNullOrWhiteSpace(ConfiguredExecutable(kind))
                                           || PlayerFactory.DetectExecutable(kind) is not null;
        var order = new[] { PlayerKind.Vlc, PlayerKind.Mpv, PlayerKind.MpcHc, PlayerKind.Custom };
        var chosen = order.FirstOrDefault(Available);
        if (chosen == PlayerKind.Custom && string.IsNullOrWhiteSpace(players.CustomExecutable))
            return PlayerKind.MpcHc;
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
        }
        _settings.Save();
        _logger.Info("Players", $"Auto-detected {PlayerFactory.DisplayName(kind)} at {detected}");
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
