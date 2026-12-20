using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Players;

/// <summary>
/// VLC adapter using VLC's optional local HTTP interface (requests/status.json).
/// The interface is bound to 127.0.0.1 and protected by a per-install password.
/// </summary>
public sealed class VlcAdapter : ProcessPlayerBase
{
    private const long TicksPerSecond = 10_000_000L;
    private readonly PlayerSettings _settings;
    private readonly HttpClient _http;
    private int _lastVolume = 100;
    private bool _muted;

    public override PlayerKind Kind => PlayerKind.Vlc;
    public override bool SupportsInstanceReuse => true;

    private sealed class VlcStatus
    {
        [JsonPropertyName("state")] public string? State { get; set; }
        [JsonPropertyName("time")] public long Time { get; set; }
        [JsonPropertyName("length")] public long Length { get; set; }
        [JsonPropertyName("volume")] public double Volume { get; set; }
    }

    public VlcAdapter(PlayerSettings settings)
    {
        _settings = settings;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + settings.VlcHttpPassword));
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", basic);
    }

    public override Task<bool> PlayAsync(string media, long startTicks, CancellationToken ct = default)
    {
        try
        {
            var args = SplitArguments(_settings.VlcArguments);
            args.Add("--extraintf=http");
            args.Add("--http-host=127.0.0.1");
            args.Add($"--http-port={_settings.VlcHttpPort}");
            args.Add($"--http-password={_settings.VlcHttpPassword}");
            if (startTicks > 0) args.Add($"--start-time={startTicks / TicksPerSecond}");
            args.Add(media);
            return Task.FromResult(Launch(_settings.VlcExecutable, args));
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Could not launch VLC: " + ex.Message, ex);
        }
    }

    public override async Task<bool> ReplaceAsync(string media, long startTicks, CancellationToken ct = default)
    {
        if (IsRunning)
        {
            try
            {
                // Clear the playlist and play the new item inside the running VLC
                // instance so next/previous swaps content without reopening a window.
                await SendAsync("pl_empty", ct: ct).ConfigureAwait(false);
                var started = await SendParameterAsync("in_play", "input", ToVlcInput(media), ct).ConfigureAwait(false);
                if (started)
                {
                    if (startTicks > 0)
                        await SeekWhenPlayingAsync(startTicks, ct).ConfigureAwait(false);
                    return true;
                }
            }
            catch { /* fall back to relaunching VLC */ }
        }
        return await base.ReplaceAsync(media, startTicks, ct).ConfigureAwait(false);
    }

    internal static string ToVlcInput(string media)
    {
        if (Uri.TryCreate(media, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps ||
             uri.Scheme == "rtsp" || uri.Scheme == Uri.UriSchemeFile))
            return uri.AbsoluteUri;
        return new Uri(Path.GetFullPath(media)).AbsoluteUri;
    }

    private async Task SeekWhenPlayingAsync(long startTicks, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 12 && !ct.IsCancellationRequested; attempt++)
        {
            await Task.Delay(150, ct).ConfigureAwait(false);
            var status = await GetStatusAsync(ct).ConfigureAwait(false);
            if (status.State is not (PlayerState.Playing or PlayerState.Paused)) continue;
            if (status.DurationTicks > 0 && startTicks >= status.DurationTicks - TicksPerSecond) return;
            await SendAsync("seek", (startTicks / TicksPerSecond).ToString(), ct).ConfigureAwait(false);
            return;
        }
    }

    public override Task<bool> PauseAsync(CancellationToken ct = default) => SendAsync("pl_pause", ct: ct);
    public override Task<bool> UnpauseAsync(CancellationToken ct = default) => SendAsync("pl_play", ct: ct);
    public override Task<bool> StopAsync(CancellationToken ct = default) => SendAsync("pl_stop", ct: ct);

    public override Task<bool> SeekAsync(long ticks, CancellationToken ct = default) =>
        SendAsync("seek", (ticks / TicksPerSecond).ToString(), ct);

    public override Task<bool> SetVolumeAsync(int level, CancellationToken ct = default)
    {
        // VLC's HTTP API uses 0-320 where 256 == 100%.
        var clamped = Math.Clamp(level, 0, 100);
        if (!_muted) _lastVolume = clamped;
        var value = clamped * 256 / 100;
        return SendAsync("volume", value.ToString(), ct);
    }

    public override Task<bool> VolumeUpAsync(CancellationToken ct = default)
    {
        _muted = false;
        return SendAsync("volumeup", ct: ct);
    }

    public override Task<bool> VolumeDownAsync(CancellationToken ct = default)
    {
        _muted = false;
        return SendAsync("volumedown", ct: ct);
    }

    public override Task<bool> ToggleMuteAsync(CancellationToken ct = default) => SetMutedAsync(!_muted, ct);

    public override Task<bool> SetMutedAsync(bool muted, CancellationToken ct = default)
    {
        _muted = muted;
        var value = (_muted ? 0 : _lastVolume) * 256 / 100;
        return SendAsync("volume", value.ToString(), ct);
    }

    public override void Dispose()
    {
        _http.Dispose();
        base.Dispose();
    }

    public override async Task<PlayerStatus> GetStatusAsync(CancellationToken ct = default)
    {
        if (!IsRunning) return StoppedStatus();
        try
        {
            var json = await _http.GetStringAsync(StatusUrl, ct);
            var status = JsonSerializer.Deserialize<VlcStatus>(json);
            if (status is null) return StoppedStatus();
            var state = status.State switch
            {
                "playing" => PlayerState.Playing,
                "paused" => PlayerState.Paused,
                "stopped" => PlayerState.Stopped,
                _ => PlayerState.None
            };
            return new PlayerStatus
            {
                State = state,
                PositionTicks = status.Time * TicksPerSecond,
                DurationTicks = status.Length * TicksPerSecond,
                VolumeLevel = status.Volume > 0 ? (int)(status.Volume * 100 / 256) : 0
            };
        }
        catch
        {
            return StoppedStatus();
        }
    }

    private string StatusUrl => $"http://127.0.0.1:{_settings.VlcHttpPort}/requests/status.json";

    private async Task<bool> SendAsync(string command, string? value = null, CancellationToken ct = default)
    {
        try
        {
            var url = $"http://127.0.0.1:{_settings.VlcHttpPort}/requests/status.json?command={command}";
            if (value is not null) url += "&val=" + Uri.EscapeDataString(value);
            using var response = await _http.GetAsync(url, ct);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> SendParameterAsync(string command, string key, string value, CancellationToken ct)
    {
        try
        {
            var url = $"http://127.0.0.1:{_settings.VlcHttpPort}/requests/status.json" +
                      $"?command={command}&{key}={Uri.EscapeDataString(value)}";
            using var response = await _http.GetAsync(url, ct);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }
}
