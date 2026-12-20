using System.Text.Json;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Players;

namespace EmbyLauncher.Core.Services;

public sealed class PlaybackStateEventArgs : EventArgs
{
    public BaseItemDto? Item { get; set; }
    public string State { get; set; } = string.Empty;
    public long PositionTicks { get; set; }
}

/// <summary>
/// Owns one active playback session: launches an external player, reports
/// start/progress/stop to Emby and applies remote control commands received
/// over the WebSocket.
/// </summary>
public sealed class PlaybackManager : IDisposable
{
    private readonly EmbyApiClient _api;
    private readonly WebSocketManager _ws;
    private readonly AppLogger _logger;
    private readonly SettingsManager _settings;
    private readonly MediaResolver _resolver;

    private IPlayerAdapter? _player;
    private BaseItemDto? _item;
    private PlaybackStartInfo? _checkIn;
    private CancellationTokenSource? _reportCts;
    private Task? _reportTask;
    private string _playSessionId = Guid.NewGuid().ToString("N");
    private string _resolutionNote = string.Empty;

    public event EventHandler<PlaybackStateEventArgs>? StateChanged;
    public event EventHandler<string>? Message;

    public BaseItemDto? CurrentItem => _item;
    public bool IsPlaying => _player?.IsRunning == true;
    public string ResolutionNote => _resolutionNote;

    public PlaybackManager(EmbyApiClient api, WebSocketManager ws, AppLogger logger, SettingsManager settings)
    {
        _api = api;
        _ws = ws;
        _logger = logger;
        _settings = settings;
        _resolver = new MediaResolver(api, settings.Current, logger);
        ws.CommandReceived += WsOnCommandReceived;
    }

    public Task<bool> StartAsync(BaseItemDto item, CancellationToken ct = default) =>
        StartCoreAsync(item, _resolver.Resolve(item, _settings.Current.Players.PlaybackMode), ct);

    /// <summary>Play an explicitly chosen Emby URL (direct stream or transcode).</summary>
    public Task<bool> StartWithUrlAsync(BaseItemDto item, string url, CancellationToken ct = default) =>
        StartCoreAsync(item, new MediaResolution
        {
            Kind = MediaResolutionKind.HttpDirectStream,
            PathOrUrl = url,
            Display = url,
            CanControlPlayback = false
        }, ct);

    private async Task<bool> StartCoreAsync(BaseItemDto item, MediaResolution resolution, CancellationToken ct)
    {
        try
        {
            await StopAsync(ct).ConfigureAwait(false);

            _resolutionNote = resolution.Error ?? resolution.Display;
            if (string.IsNullOrWhiteSpace(resolution.PathOrUrl))
            {
                Message?.Invoke(this, "No playable source was found for this item.");
                return false;
            }

            var kind = ResolveKind(_settings.Current.Players.DefaultPlayer, resolution);
            var adapter = PlayerFactory.Create(kind, _settings.Current.Players);
            adapter.Exited += (_, _) => Message?.Invoke(this, "External player exited.");

            var startTicks = _settings.Current.Playback.ResumePlayback
                ? item.UserData?.PlaybackPositionTicks ?? 0
                : 0;
            if (!await adapter.PlayAsync(resolution.PathOrUrl, startTicks, ct).ConfigureAwait(false))
            {
                Message?.Invoke(this, "The external player could not be started.");
                return false;
            }

            _player = adapter;
            _item = item;
            _playSessionId = Guid.NewGuid().ToString("N");
            _checkIn = new PlaybackStartInfo
            {
                ItemId = item.Id,
                MediaSourceId = item.MediaSources?.FirstOrDefault()?.Id,
                PlayMethod = resolution.Kind == MediaResolutionKind.HttpDirectStream
                    ? PlayMethod.DirectStream
                    : PlayMethod.DirectPlay,
                CanSeek = adapter.CanSeek,
                PositionTicks = startTicks,
                PlaySessionId = _playSessionId
            };

            await _api.ReportPlaybackStartAsync(_checkIn, ct).ConfigureAwait(false);
            RaiseState("Playing", startTicks);
            _logger.Info("Playback", $"Started '{item.Name}' via {PlayerFactory.DisplayName(kind)} ({resolution.Kind}).");

            if (_settings.Current.Players.MonitorPlayback && adapter.CanControl &&
                _settings.Current.Playback.SyncProgress)
            {
                _reportCts = new CancellationTokenSource();
                _reportTask = ReportLoopAsync(_reportCts.Token);
            }
            return true;
        }
        catch (Exception ex)
        {
            _logger.Error("Playback", "Could not start playback.", ex);
            Message?.Invoke(this, "Playback failed: " + ex.Message);
            return false;
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        _reportCts?.Cancel();
        if (_reportTask is not null)
        {
            try { await _reportTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _reportCts?.Dispose();
        _reportCts = null;
        _reportTask = null;

        var player = _player;
        var item = _item;
        if (player is not null)
        {
            if (_checkIn is not null)
            {
                try
                {
                    var status = await player.GetStatusAsync(CancellationToken.None).ConfigureAwait(false);
                    _checkIn.PositionTicks = status.PositionTicks > 0 ? status.PositionTicks : _checkIn.PositionTicks;
                    await _api.ReportPlaybackStoppedAsync(new PlaybackStopInfo
                    {
                        ItemId = _checkIn.ItemId,
                        MediaSourceId = _checkIn.MediaSourceId,
                        PositionTicks = _settings.Current.Playback.RememberPosition ? _checkIn.PositionTicks : 0,
                        PlaySessionId = _checkIn.PlaySessionId
                    }, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.Warning("Playback", $"Stop check-in failed: {ex.Message}");
                }
            }
            try { await player.StopAsync(ct).ConfigureAwait(false); }
            catch { /* player may already have exited */ }
        }

        _player = null;
        _item = null;
        _checkIn = null;
        if (item is not null) RaiseState("Stopped", 0);
    }

    public async Task SeekAsync(long ticks, CancellationToken ct = default)
    {
        if (_player is not null && _checkIn is not null)
        {
            await _player.SeekAsync(ticks, ct).ConfigureAwait(false);
            _checkIn.PositionTicks = ticks;
            await ReportProgressAsync(ProgressEvent.TimeUpdate, ct).ConfigureAwait(false);
        }
    }

    public async Task SetPausedAsync(bool paused, CancellationToken ct = default)
    {
        if (_player is null) return;
        if (paused) await _player.PauseAsync(ct);
        else await _player.UnpauseAsync(ct);
        await ReportProgressAsync(paused ? ProgressEvent.Pause : ProgressEvent.Unpause, ct).ConfigureAwait(false);
        RaiseState(paused ? "Paused" : "Playing", _checkIn?.PositionTicks ?? 0);
    }

    private async Task ReportLoopAsync(CancellationToken ct)
    {
        var started = false;
        var previousPaused = false;
        var interval = Math.Max(2, _settings.Current.ProgressIntervalSeconds);

        while (!ct.IsCancellationRequested && _player is not null && _checkIn is not null)
        {
            try
            {
                var status = await _player.GetStatusAsync(ct).ConfigureAwait(false);
                if (status.State == PlayerState.Playing || status.State == PlayerState.Paused) started = true;

                if (started && status.State == PlayerState.Stopped)
                {
                    await _api.ReportPlaybackStoppedAsync(new PlaybackStopInfo
                    {
                        ItemId = _checkIn.ItemId,
                        MediaSourceId = _checkIn.MediaSourceId,
                        PositionTicks = status.PositionTicks,
                        PlaySessionId = _checkIn.PlaySessionId
                    }, CancellationToken.None).ConfigureAwait(false);
                    RaiseState("Stopped", status.PositionTicks);
                    _logger.Info("Playback", "External player stopped; reported stop to Emby.");
                    return;
                }

                if (started && status.State != PlayerState.None)
                {
                    _checkIn.PositionTicks = status.PositionTicks;
                    _checkIn.IsPaused = status.State == PlayerState.Paused;
                    _checkIn.IsMuted = status.Muted;
                    _checkIn.VolumeLevel = status.VolumeLevel;
                    _checkIn.CanSeek = _player.CanSeek;

                    var paused = status.State == PlayerState.Paused;
                    var eventName = paused != previousPaused
                        ? (paused ? ProgressEvent.Pause : ProgressEvent.Unpause)
                        : ProgressEvent.TimeUpdate;
                    previousPaused = paused;
                    await ReportProgressAsync(eventName, ct).ConfigureAwait(false);
                    RaiseState(paused ? "Paused" : "Playing", status.PositionTicks);
                }

                await Task.Delay(TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                _logger.Warning("Playback", $"Progress report error: {ex.Message}");
                try { await Task.Delay(TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task ReportProgressAsync(ProgressEvent eventName, CancellationToken ct = default)
    {
        if (_checkIn is null) return;
        var body = new PlaybackProgressInfo
        {
            ItemId = _checkIn.ItemId,
            MediaSourceId = _checkIn.MediaSourceId,
            PlayMethod = _checkIn.PlayMethod,
            CanSeek = _checkIn.CanSeek,
            IsPaused = _checkIn.IsPaused,
            IsMuted = _checkIn.IsMuted,
            PositionTicks = _checkIn.PositionTicks,
            VolumeLevel = _checkIn.VolumeLevel,
            PlaySessionId = _checkIn.PlaySessionId,
            EventName = eventName
        };
        await _api.ReportPlaybackProgressAsync(body, ct).ConfigureAwait(false);
    }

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
                        if (item is not null) await StartAsync(item).ConfigureAwait(false);
                    }
                    break;

                case "Playstate":
                    var state = e.Data.Deserialize<PlaystateRequestDto>();
                    switch (state?.Command?.ToLowerInvariant())
                    {
                        case "pause": await SetPausedAsync(true).ConfigureAwait(false); break;
                        case "unpause": await SetPausedAsync(false).ConfigureAwait(false); break;
                        case "playpause":
                            await SetPausedAsync(!(_checkIn?.IsPaused ?? false)).ConfigureAwait(false);
                            break;
                        case "stop": await StopAsync().ConfigureAwait(false); break;
                        case "seek":
                            if (state.SeekPositionTicks.HasValue)
                                await SeekAsync(state.SeekPositionTicks.Value).ConfigureAwait(false);
                            break;
                    }
                    break;

                case "GeneralCommand":
                    var command = e.Data.Deserialize<GeneralCommandDto>();
                    await ApplyGeneralCommandAsync(command).ConfigureAwait(false);
                    break;

                case "SetVolume":
                    if (e.Data.ValueKind == JsonValueKind.Number)
                        await SetVolumeAsync(e.Data.GetInt32()).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("Playback", $"Remote command '{e.MessageType}' failed: {ex.Message}");
        }
    }

    private async Task ApplyGeneralCommandAsync(GeneralCommandDto? command)
    {
        if (_player is null || string.IsNullOrWhiteSpace(command?.Name)) return;
        var args = command.Arguments;
        switch (command.Name)
        {
            case "VolumeUp": await _player.VolumeUpAsync(); break;
            case "VolumeDown": await _player.VolumeDownAsync(); break;
            case "Mute":
            case "Unmute":
            case "ToggleMute": await _player.ToggleMuteAsync(); break;
            case "SetVolume":
                if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("Volume", out var volume))
                    await SetVolumeAsync(volume.GetInt32());
                break;
        }
        await ReportProgressAsync(ProgressEvent.VolumeChange).ConfigureAwait(false);
    }

    private async Task SetVolumeAsync(int level)
    {
        if (_player is null) return;
        await _player.SetVolumeAsync(level).ConfigureAwait(false);
        if (_checkIn is not null) _checkIn.VolumeLevel = level;
        await ReportProgressAsync(ProgressEvent.VolumeChange).ConfigureAwait(false);
    }

    private PlayerKind ResolveKind(PreferredPlayer preferred, MediaResolution resolution)
    {
        if (preferred != PreferredPlayer.Automatic)
        {
            var explicitKind = preferred switch
            {
                PreferredPlayer.MpcHc => PlayerKind.MpcHc,
                PreferredPlayer.Vlc => PlayerKind.Vlc,
                PreferredPlayer.Mpv => PlayerKind.Mpv,
                _ => PlayerKind.Custom
            };
            EnsureExecutable(explicitKind);
            return explicitKind;
        }

        var players = _settings.Current.Players;
        bool Available(PlayerKind kind) => !string.IsNullOrWhiteSpace(ConfiguredExecutable(kind))
                                           || PlayerFactory.DetectExecutable(kind) is not null;

        // HTTP streams need a player that accepts a URL; local files prefer MPC-HC.
        var order = resolution.Kind is MediaResolutionKind.HttpDirectStream or MediaResolutionKind.HttpTranscode
            ? new[] { PlayerKind.Vlc, PlayerKind.Mpv, PlayerKind.Custom }
            : new[] { PlayerKind.MpcHc, PlayerKind.Vlc, PlayerKind.Mpv, PlayerKind.Custom };
        var chosen = order.FirstOrDefault(Available);
        if (chosen == PlayerKind.Custom && string.IsNullOrWhiteSpace(players.CustomExecutable))
            return PlayerKind.MpcHc; // fail with a clear "executable not found" message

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

    private void RaiseState(string state, long position)
    {
        StateChanged?.Invoke(this, new PlaybackStateEventArgs
        {
            Item = _item,
            State = state,
            PositionTicks = position
        });
    }

    public void Dispose()
    {
        _ws.CommandReceived -= WsOnCommandReceived;
        _reportCts?.Cancel();
        _reportCts?.Dispose();
    }
}
