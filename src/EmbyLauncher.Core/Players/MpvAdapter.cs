using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Players;

/// <summary>
/// mpv controller over its JSON IPC pipe (--input-ipc-server). Commands and
/// property queries are correlated by request_id; unsolicited events are ignored.
/// </summary>
public sealed class MpvAdapter : ProcessPlayerBase
{
    private const long TicksPerSecond = 10_000_000L;
    private readonly PlayerSettings _settings;
    private readonly SemaphoreSlim _ipcLock = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private int _requestId;

    public override PlayerKind Kind => PlayerKind.Mpv;
    public override bool SupportsInstanceReuse => true;

    public MpvAdapter(PlayerSettings settings) => _settings = settings;

    public override void Dispose()
    {
        DisconnectIpc();
        _ipcLock.Dispose();
        base.Dispose();
    }

    public override async Task<bool> PlayAsync(string media, long startTicks, CancellationToken ct = default)
    {
        try
        {
            var args = SplitArguments(_settings.MpvArguments);
            args.Add($"--input-ipc-server=\\\\\\.\\pipe\\{_settings.MpvIpcPipe}");
            if (startTicks > 0) args.Add($"--start={startTicks / TicksPerSecond:F3}");
            args.Add(media);
            if (!Launch(_settings.MpvExecutable, args)) return false;

            var pipeName = _settings.MpvIpcPipe;
            for (var attempt = 0; attempt < 40 && !ct.IsCancellationRequested; attempt++)
            {
                try
                {
                    _pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
                    await _pipe.ConnectAsync(250, ct);
                    _reader = new StreamReader(_pipe, Encoding.UTF8);
                    _writer = new StreamWriter(_pipe, new UTF8Encoding(false)) { AutoFlush = true };
                    return true;
                }
                catch
                {
                    _pipe?.Dispose();
                    _pipe = null;
                    await Task.Delay(150, ct);
                }
            }
            // Playback still works even if IPC could not be attached.
            return true;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Could not launch mpv: " + ex.Message, ex);
        }
    }

    public override async Task<bool> ReplaceAsync(string media, long startTicks, CancellationToken ct = default)
    {
        if (IsRunning && _pipe is { IsConnected: true })
        {
            try
            {
                // Load the next/previous item into the running mpv instance.
                var response = await SendCommandAsync(new object[] { "loadfile", media, "replace" }, ct)
                    .ConfigureAwait(false);
                if (IsSuccess(response))
                {
                    await SendAsync(new object[] { "set_property", "pause", false }, ct).ConfigureAwait(false);
                    if (startTicks > 0)
                        await SendAsync(new[] { "seek", (startTicks / TicksPerSecond).ToString("F3"), "absolute" }, ct)
                            .ConfigureAwait(false);
                    return true;
                }
            }
            catch { /* fall back to relaunching mpv */ }
        }
        return await base.ReplaceAsync(media, startTicks, ct).ConfigureAwait(false);
    }

    private static bool IsSuccess(JsonElement response) =>
        !response.TryGetProperty("error", out var error) ||
        error.ValueKind == JsonValueKind.Null ||
        (error.ValueKind == JsonValueKind.String &&
         string.Equals(error.GetString(), "success", StringComparison.OrdinalIgnoreCase));

    public override Task<bool> PauseAsync(CancellationToken ct = default) =>
        SendAsync(new object[] { "set_property", "pause", true }, ct);

    public override Task<bool> UnpauseAsync(CancellationToken ct = default) =>
        SendAsync(new object[] { "set_property", "pause", false }, ct);

    public override async Task<bool> StopAsync(CancellationToken ct = default)
    {
        try { await SendAsync(new[] { "quit" }, ct); }
        catch { CloseMainWindow(); }
        DisconnectIpc();
        return true;
    }

    public override Task<bool> SeekAsync(long ticks, CancellationToken ct = default) =>
        SendAsync(new[] { "seek", (ticks / TicksPerSecond).ToString("F3"), "absolute" }, ct);

    public override Task<bool> SetVolumeAsync(int level, CancellationToken ct = default) =>
        SendAsync(new[] { "set_property", "volume", Math.Clamp(level, 0, 100).ToString() }, ct);

    public override Task<bool> VolumeUpAsync(CancellationToken ct = default) =>
        SendAsync(new[] { "add", "volume", "5" }, ct);

    public override Task<bool> VolumeDownAsync(CancellationToken ct = default) =>
        SendAsync(new[] { "add", "volume", "-5" }, ct);

    public override Task<bool> ToggleMuteAsync(CancellationToken ct = default) =>
        SendAsync(new[] { "cycle", "mute" }, ct);

    public override Task<bool> SetMutedAsync(bool muted, CancellationToken ct = default) =>
        SendAsync(new object[] { "set_property", "mute", muted }, ct);

    public override async Task<PlayerStatus> GetStatusAsync(CancellationToken ct = default)
    {
        if (!IsRunning) return StoppedStatus();
        if (_pipe is null || _writer is null || _reader is null) return new PlayerStatus { State = PlayerState.Playing };

        try
        {
            var position = await QueryDoubleAsync("time-pos", ct);
            var duration = await QueryDoubleAsync("duration", ct);
            var paused = await QueryBoolAsync("pause", ct);
            var volume = await QueryDoubleAsync("volume", ct);
            var muted = await QueryBoolAsync("mute", ct);
            return new PlayerStatus
            {
                State = paused ? PlayerState.Paused : PlayerState.Playing,
                PositionTicks = (long)(position * TicksPerSecond),
                DurationTicks = (long)(duration * TicksPerSecond),
                VolumeLevel = (int)Math.Clamp(volume, 0, 100),
                Muted = muted
            };
        }
        catch
        {
            return new PlayerStatus { State = PlayerState.Playing };
        }
    }

    private async Task<double> QueryDoubleAsync(string property, CancellationToken ct)
    {
        var response = await SendCommandAsync(new[] { "get_property", property }, ct);
        return response.TryGetProperty("data", out var data) && data.TryGetDouble(out var value) ? value : 0;
    }

    private async Task<bool> QueryBoolAsync(string property, CancellationToken ct)
    {
        var response = await SendCommandAsync(new[] { "get_property", property }, ct);
        return response.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.True;
    }

    private async Task<bool> SendAsync(object[] command, CancellationToken ct)
    {
        try
        {
            await SendCommandAsync(command, ct);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task<JsonElement> SendCommandAsync(object[] command, CancellationToken ct)
    {
        var writer = _writer;
        var reader = _reader;
        if (writer is null || reader is null || _pipe is null || _pipe.IsConnected is false)
            throw new InvalidOperationException("mpv IPC is not connected.");

        await _ipcLock.WaitAsync(ct);
        try
        {
            var id = Interlocked.Increment(ref _requestId);
            var payload = JsonSerializer.Serialize(new { command, request_id = id });
            await writer.WriteLineAsync(payload);
            await writer.FlushAsync();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(2000);
            while (!timeout.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(timeout.Token);
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (!root.TryGetProperty("request_id", out var requestId) || requestId.GetInt32() != id)
                    continue; // event or another response
                return root.Clone();
            }
            throw new TimeoutException("mpv did not answer the IPC command.");
        }
        finally
        {
            _ipcLock.Release();
        }
    }

    private void DisconnectIpc()
    {
        _reader?.Dispose();
        _writer?.Dispose();
        _pipe?.Dispose();
        _reader = null;
        _writer = null;
        _pipe = null;
    }
}
