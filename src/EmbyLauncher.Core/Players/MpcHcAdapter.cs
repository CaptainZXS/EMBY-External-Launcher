using System.Collections.Generic;
using System.Net.Http;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Players;

/// <summary>
/// MPC-HC controller using its local web interface (variables.html for status,
/// command.html with wm_command codes for control). The interface binds to
/// localhost only and the port is configurable.
/// </summary>
public sealed class MpcHcAdapter : ProcessPlayerBase
{
    private const long TicksPerSecond = 10_000_000L;

    // wm_command values observed in E2PL / MPC-HC's web interface.
    private const string CmdSeek = "-1";
    private const string CmdSetVolume = "-2";
    private const string CmdPlay = "887";
    private const string CmdPause = "888";
    private const string CmdPlayPause = "889";
    private const string CmdVolumeUp = "907";
    private const string CmdVolumeDown = "908";
    private const string CmdMute = "909";

    private readonly PlayerSettings _settings;
    private readonly string _baseUrl;
    private readonly HttpClient _http;
    private long _lastPosition;
    private bool _muted;

    public override PlayerKind Kind => PlayerKind.MpcHc;

    public MpcHcAdapter(PlayerSettings settings)
    {
        _settings = settings;
        _baseUrl = $"http://127.0.0.1:{settings.MpcHcWebPort}";
        _http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(Math.Max(200, settings.MpcHcWebTimeoutMs)) };
    }

    public override Task<bool> PlayAsync(string media, long startTicks, CancellationToken ct = default)
    {
        try
        {
            var args = SplitArguments(
                _settings.MpcHcArguments.Replace("{s}", (startTicks / TicksPerSecond).ToString()));
            args.Add("/webport");
            args.Add(_settings.MpcHcWebPort.ToString());
            args.Add(media);
            _lastPosition = startTicks;
            return Task.FromResult(Launch(_settings.MpcHcExecutable, args));
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Could not launch MPC-HC: " + ex.Message, ex);
        }
    }

    public override Task<bool> PauseAsync(CancellationToken ct = default) => PostCommandAsync(CmdPause, ct: ct);

    public override Task<bool> UnpauseAsync(CancellationToken ct = default) => PostCommandAsync(CmdPlay, ct: ct);

    public Task<bool> PlayPauseAsync(CancellationToken ct = default) => PostCommandAsync(CmdPlayPause, ct: ct);

    public override Task<bool> StopAsync(CancellationToken ct = default)
    {
        if (!IsRunning) return Task.FromResult(true);
        CloseMainWindow();
        return Task.FromResult(true);
    }

    public override Task<bool> SeekAsync(long ticks, CancellationToken ct = default)
    {
        var ts = TimeSpan.FromTicks(ticks);
        return PostCommandAsync(CmdSeek, ("position", ts.ToString(@"hh\:mm\:ss")), ct);
    }

    public override Task<bool> SetVolumeAsync(int level, CancellationToken ct = default)
    {
        var volume = Math.Clamp(level, 0, 100);
        return PostCommandAsync(CmdSetVolume, ("volume", volume.ToString()), ct);
    }

    public override Task<bool> VolumeUpAsync(CancellationToken ct = default) => PostCommandAsync(CmdVolumeUp, ct: ct);
    public override Task<bool> VolumeDownAsync(CancellationToken ct = default) => PostCommandAsync(CmdVolumeDown, ct: ct);
    public override Task<bool> ToggleMuteAsync(CancellationToken ct = default) => SetMutedAsync(!_muted, ct);

    public override async Task<bool> SetMutedAsync(bool muted, CancellationToken ct = default)
    {
        if (_muted == muted) return true;
        var ok = await PostCommandAsync(CmdMute, ct: ct).ConfigureAwait(false);
        if (ok) _muted = muted;
        return ok;
    }

    public override void Dispose()
    {
        _http.Dispose();
        base.Dispose();
    }

    public override async Task<PlayerStatus> GetStatusAsync(CancellationToken ct = default)
    {
        if (!IsRunning)
            return new PlayerStatus { State = PlayerState.Stopped, PositionTicks = _lastPosition };

        try
        {
            var html = await _http.GetStringAsync(_baseUrl + "/variables.html", ct);
            var vars = ParseVariables(html);
            var state = vars.TryGetValue("state", out var stateText)
                ? stateText switch
                {
                    "-1" => PlayerState.None,
                    "0" => PlayerState.Stopped,
                    "1" => PlayerState.Paused,
                    "2" => PlayerState.Playing,
                    _ => PlayerState.None
                }
                : PlayerState.None;

            long position = 0, duration = 0, volume = 100;
            if (vars.TryGetValue("position", out var p) && long.TryParse(p, out var pos)) position = pos;
            if (vars.TryGetValue("duration", out var d) && long.TryParse(d, out var dur)) duration = dur;
            if (vars.TryGetValue("volumelevel", out var v) && long.TryParse(v, out var vol)) volume = vol;
            var muted = vars.TryGetValue("muted", out var m) && m == "1";
            _muted = muted;

            if (state != PlayerState.None) _lastPosition = position * TicksPerSecond;

            return new PlayerStatus
            {
                State = state,
                PositionTicks = _lastPosition,
                DurationTicks = duration * TicksPerSecond,
                VolumeLevel = (int)Math.Clamp(volume, 0, 100),
                Muted = muted
            };
        }
        catch
        {
            return new PlayerStatus { State = PlayerState.None, PositionTicks = _lastPosition };
        }
    }

    private async Task<bool> PostCommandAsync(string command, (string Key, string Value)? extra = null,
        CancellationToken ct = default)
    {
        try
        {
            var form = new List<KeyValuePair<string, string>>
            {
                new("wm_command", command)
            };
            if (extra.HasValue) form.Add(new(extra.Value.Key, extra.Value.Value));
            using var content = new FormUrlEncodedContent(form);
            using var response = await _http.PostAsync(_baseUrl + "/command.html", content, ct);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    internal static Dictionary<string, string> ParseVariables(string html)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in html.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("<p id=\"", StringComparison.OrdinalIgnoreCase)) continue;
            var firstQuote = line.IndexOf('"');
            var secondQuote = line.IndexOf('"', firstQuote + 1);
            var firstAngle = line.IndexOf('>', secondQuote + 1);
            var lastAngle = line.LastIndexOf('<');
            if (firstQuote < 0 || secondQuote < 0 || firstAngle < 0 || lastAngle <= firstAngle) continue;
            var key = line[(firstQuote + 1)..secondQuote];
            var value = line[(firstAngle + 1)..lastAngle];
            result[key] = value;
        }
        return result;
    }
}
