using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EmbyLauncher.App.ViewModels;
using EmbyLauncher.Core.Remote;
using EmbyLauncher.Core.Services;
using LibVLCSharp.Shared;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace EmbyLauncher.App.Services.Remote;

/// <summary>
/// Produces the low-resolution live video background preview for the Android
/// Media Remote app from the real desktop playback timeline.
///
/// Internal LibVLC playback: snapshots are taken directly from the live
/// MediaPlayer that renders the desktop video, so play, pause, seek and media
/// changes are reflected by definition without opening the media twice.
///
/// External player playback (PotPlayer, VLC, etc.): a muted, hidden LibVLC
/// preview renderer follows the same resolved stream/local file and is kept in
/// sync with the external player's reported position, play/pause and media
/// changes by <see cref="RemoteLivePreviewSync"/>. It never creates a second
/// Emby playback session or reports progress; it only decodes frames while a
/// client is actively requesting them, then goes idle.
/// </summary>
public sealed class LiveVideoPreviewService : IRemoteLivePreview, IDisposable
{
    private const int MaxPreviewWidth = 480;
    private const int JpegQuality = 62;
    private const int ExternalIdleTimeoutMs = 4000;

    private readonly MainViewModel _main;
    private readonly AppLogger _logger;
    private readonly string _tempDir;
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private readonly SemaphoreSlim _externalGate = new(1, 1);
    private readonly Timer _idleTimer;
    private long _lastCaptureTick;
    private bool _disposed;

    private LibVLC? _externalLibVlc;
    private MediaPlayer? _externalPlayer;
    private Media? _externalMedia;
    private string? _externalKey;
    private HwndSource? _previewHwndSource;
    private IntPtr _previewHwnd;

    public LiveVideoPreviewService(MainViewModel main)
    {
        _main = main;
        _logger = main.Logger;
        _tempDir = Path.Combine(Path.GetTempPath(), "emby-launcher-preview");
        try { Directory.CreateDirectory(_tempDir); } catch { /* temp fallback */ }
        CleanupOldFrames();
        _idleTimer = new Timer(_ => CheckExternalIdle(), null, 2000, 2000);
    }

    public RemoteLivePreviewCapability GetCapability(RemotePlaybackState state)
    {
        if (!state.HasMedia || string.Equals(state.State, "idle", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(state.State, "stopped", StringComparison.OrdinalIgnoreCase))
        {
            return new RemoteLivePreviewCapability
            {
                Supported = true,
                Available = false,
                Code = "NO_PLAYBACK",
                Message = "Nothing is playing on the PC.",
                Mode = "snapshot",
                FramesPerSecond = 2,
                MaxWidth = MaxPreviewWidth
            };
        }
        if (state.IsAudio || string.Equals(state.MediaType, "Audio", StringComparison.OrdinalIgnoreCase))
        {
            return new RemoteLivePreviewCapability
            {
                Supported = true,
                Available = false,
                Code = "AUDIO_ONLY",
                Message = "Live video background is only available for video playback.",
                Mode = "snapshot",
                FramesPerSecond = 2,
                MaxWidth = MaxPreviewWidth
            };
        }
        return new RemoteLivePreviewCapability
        {
            Supported = true,
            Available = true,
            Mode = "snapshot",
            FramesPerSecond = 2,
            MaxWidth = MaxPreviewWidth,
            ItemId = state.ItemId,
            PositionTicks = state.PositionTicks
        };
    }

    public async Task<RemoteLivePreviewFrame> CaptureFrameAsync(RemotePlaybackState state,
        CancellationToken ct = default)
    {
        if (_disposed) return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE", "The preview service is stopped.");
        Interlocked.Exchange(ref _lastCaptureTick, Environment.TickCount64);

        if (!await _captureGate.WaitAsync(TimeSpan.FromSeconds(4), ct).ConfigureAwait(false))
            return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE", "The preview is busy capturing a frame.");

        try
        {
            if (_disposed) return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE", "The preview service is stopped.");
            if (!state.HasMedia)
                return RemoteLivePreviewFrame.Fail("NO_PLAYBACK", "Nothing is playing on the PC.");
            if (state.IsAudio || string.Equals(state.MediaType, "Audio", StringComparison.OrdinalIgnoreCase))
                return RemoteLivePreviewFrame.Fail("AUDIO_ONLY", "Live video background is only available for video playback.");

            var snapshot = OnUi(() => new
            {
                External = _main.Connection.Playback?.IsExternalPlayback == true,
                InternalPlayer = _main.VideoPlayerVm?.HasMedia == true ? _main.VideoPlayerVm?.MediaPlayer : null,
                InternalHasMedia = _main.VideoPlayerVm?.HasMedia == true,
                Source = _main.Connection.Playback?.ActiveSource
            });

            if (!snapshot.External)
            {
                if (snapshot.InternalPlayer is null || !snapshot.InternalHasMedia)
                    return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE",
                        "The built-in video player does not have an active video surface.");
                var frame = await CaptureSnapshotAsync(snapshot.InternalPlayer, state, "internal", ct)
                    .ConfigureAwait(false);
                // A single retry covers a player that is still opening/buffering its vout.
                if (!frame.Ok)
                {
                    await Task.Delay(120, ct).ConfigureAwait(false);
                    frame = await CaptureSnapshotAsync(snapshot.InternalPlayer, state, "internal", ct)
                        .ConfigureAwait(false);
                }
                return frame;
            }

            var source = snapshot.Source;
            if (source is null || string.IsNullOrWhiteSpace(source.Url))
                return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE",
                    "The external player has no active media source to preview.");
            return await CaptureExternalAsync(state, source, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE", "The preview frame request was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.Debug("Remote", $"Live preview frame failed: {ex.Message}");
            return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE", "The live preview frame could not be captured.");
        }
        finally
        {
            _captureGate.Release();
        }
    }

    private async Task<RemoteLivePreviewFrame> CaptureExternalAsync(RemotePlaybackState state,
        PlaybackSource source, CancellationToken ct)
    {
        await _externalGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE", "The preview service is stopped.");
            var player = await SyncExternalAsync(state, source, ct).ConfigureAwait(false);
            if (player is null)
                return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE",
                    "The external preview renderer could not open the active media source.");
            return await CaptureSnapshotAsync(player, state, "external", ct).ConfigureAwait(false);
        }
        finally
        {
            _externalGate.Release();
        }
    }

    private async Task<MediaPlayer?> SyncExternalAsync(RemotePlaybackState state, PlaybackSource source,
        CancellationToken ct)
    {
        var targetMs = Math.Max(0, state.PositionTicks / TimeSpan.TicksPerMillisecond);
        var key = RemoteLivePreviewSync.SourceKey(state.ItemId ?? source.ItemId, source.Url);
        var sourceChanged = !string.Equals(_externalKey, key, StringComparison.Ordinal);
        if (!sourceChanged && _externalPlayer is not null)
        {
            var current = SafeState(_externalPlayer);
            if (current is VLCState.Ended or VLCState.Error or VLCState.Stopped or VLCState.NothingSpecial)
                sourceChanged = true;
        }

        if (sourceChanged)
        {
            StopExternalPreview();
            var player = EnsureExternalPlayer();
            if (player is null) return null;
            var media = CreateExternalMedia(source, targetMs);
            if (media is null) return null;
            _externalMedia = media;
            _externalKey = key;
            var started = false;
            try { started = player.Play(media); }
            catch (Exception ex) { _logger.Debug("Remote", $"External preview play failed: {ex.Message}"); }
            if (!started)
            {
                StopExternalPreview();
                return null;
            }
            await WaitForPreviewOpeningAsync(player, 1600, ct).ConfigureAwait(false);
            _logger.Debug("Remote", "Live preview renderer opened the active external media source.");
        }

        var previewPlayer = _externalPlayer;
        if (previewPlayer is null) return null;

        var previewState = SafeState(previewPlayer);
        var previewMs = SafeTimeMs(previewPlayer);
        var actions = RemoteLivePreviewSync.Decide(new RemoteLivePreviewSyncInput
        {
            SourceChanged = false,
            TargetPlaying = state.IsPlaying && !state.IsPaused,
            TargetPaused = state.IsPaused,
            PreviewPlaying = previewState is VLCState.Playing or VLCState.Opening or VLCState.Buffering,
            PreviewPaused = previewState == VLCState.Paused,
            PreviewPositionMs = previewMs,
            TargetPositionMs = targetMs
        });

        foreach (var action in actions)
        {
            ct.ThrowIfCancellationRequested();
            switch (action)
            {
                case RemotePreviewAction.Pause:
                    if (SafeState(previewPlayer) == VLCState.Playing)
                    {
                        try { previewPlayer.Pause(); } catch { /* ignore */ }
                        await Task.Delay(140, ct).ConfigureAwait(false);
                    }
                    break;
                case RemotePreviewAction.Play:
                    if (SafeState(previewPlayer) == VLCState.Paused)
                    {
                        try { previewPlayer.Pause(); } catch { /* ignore */ }
                        await Task.Delay(120, ct).ConfigureAwait(false);
                    }
                    break;
                case RemotePreviewAction.Seek:
                    try { previewPlayer.Time = targetMs; } catch { /* ignore */ }
                    await Task.Delay(160, ct).ConfigureAwait(false);
                    break;
            }
        }

        // Opening can finish just after the first decision; make sure a paused
        // desktop player is mirrored instead of leaving the preview running.
        if (state.IsPaused && SafeState(previewPlayer) == VLCState.Playing)
        {
            try { previewPlayer.Pause(); } catch { /* ignore */ }
            await Task.Delay(140, ct).ConfigureAwait(false);
        }
        return previewPlayer;
    }

    private Media? CreateExternalMedia(PlaybackSource source, long startMs)
    {
        if (_externalLibVlc is null) return null;
        try
        {
            Media media;
            var url = source.Url.Trim();
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                uri.Scheme is "http" or "https" or "rtsp" or "rtmp" or "mms")
            {
                media = new Media(_externalLibVlc, uri.ToString(), FromType.FromLocation);
            }
            else if (File.Exists(url))
            {
                media = new Media(_externalLibVlc, url, FromType.FromPath);
            }
            else
            {
                media = new Media(_externalLibVlc, url, FromType.FromLocation);
            }

            media.AddOption(":no-audio");
            media.AddOption(":no-video-title-show");
            media.AddOption(":input-repeat=0");
            if (startMs > 0)
                media.AddOption($":start-time={startMs / 1000d:F3}");
            foreach (var header in source.RequiredHttpHeaders)
            {
                if (string.IsNullOrWhiteSpace(header.Key) || string.IsNullOrWhiteSpace(header.Value)) continue;
                if (header.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                    media.AddOption($":http-user-agent={header.Value}");
                else if (header.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase))
                    media.AddOption($":http-referrer={header.Value}");
                else
                    media.AddOption($":http-header={header.Key}: {header.Value}");
            }
            return media;
        }
        catch (Exception ex)
        {
            _logger.Debug("Remote", $"External preview media creation failed: {ex.Message}");
            return null;
        }
    }

    private MediaPlayer? EnsureExternalPlayer()
    {
        if (_externalPlayer is not null) return _externalPlayer;
        try
        {
            LibVLCSharp.Shared.Core.Initialize();
            var hwnd = EnsurePreviewWindow();
            var options = new List<string>
            {
                "--no-audio",
                "--no-video-title-show",
                "--avcodec-hw=any",
                "--network-caching=1000",
                "--file-caching=300"
            };
            _externalLibVlc = new LibVLC(options.ToArray());
            _externalPlayer = new MediaPlayer(_externalLibVlc);
            if (hwnd != IntPtr.Zero) _externalPlayer.Hwnd = hwnd;
            return _externalPlayer;
        }
        catch (Exception ex)
        {
            _logger.Warning("Remote", $"External preview renderer could not start: {ex.Message}");
            StopExternalPreview();
            return null;
        }
    }

    private IntPtr EnsurePreviewWindow()
    {
        if (_previewHwnd != IntPtr.Zero) return _previewHwnd;
        _previewHwnd = OnUi(() =>
        {
            if (_previewHwnd != IntPtr.Zero) return _previewHwnd;
            var parameters = new HwndSourceParameters("EmbyLivePreview")
            {
                Width = 2,
                Height = 2,
                PositionX = -32000,
                PositionY = -32000,
                WindowStyle = unchecked((int)0x80000000), // hidden off-screen WS_POPUP
                ExtendedWindowStyle = 0x00000080 // WS_EX_TOOLWINDOW: never a taskbar entry
            };
            _previewHwndSource = new HwndSource(parameters);
            return _previewHwndSource.Handle;
        });
        return _previewHwnd;
    }

    private async Task<RemoteLivePreviewFrame> CaptureSnapshotAsync(MediaPlayer player, RemotePlaybackState state,
        string sourceKind, CancellationToken ct)
    {
        string path = Path.Combine(_tempDir, "frame-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            bool accepted;
            try { accepted = player.TakeSnapshot(0, path, MaxPreviewWidth, 0); }
            catch (Exception ex)
            {
                _logger.Debug("Remote", $"Preview snapshot request failed: {ex.Message}");
                return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE", "The live preview frame could not be captured.");
            }
            if (!accepted)
                return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE", "The player could not take a preview snapshot.");

            var deadline = Environment.TickCount64 + 1500;
            long lastLength = -1;
            var stableReads = 0;
            while (Environment.TickCount64 < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (File.Exists(path))
                {
                    long length = 0;
                    try { length = new FileInfo(path).Length; } catch { /* file still being written */ }
                    if (length > 0 && length == lastLength)
                    {
                        stableReads++;
                        if (stableReads >= 2) break;
                    }
                    else
                    {
                        stableReads = 0;
                        lastLength = length;
                    }
                }
                await Task.Delay(30, ct).ConfigureAwait(false);
            }

            if (!File.Exists(path))
                return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE", "The preview snapshot was not written.");

            byte[] png;
            try { png = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false); }
            catch (Exception ex)
            {
                _logger.Debug("Remote", $"Preview snapshot read failed: {ex.Message}");
                return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE", "The preview snapshot could not be read.");
            }
            if (png.Length == 0)
                return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE", "The preview snapshot was empty.");

            try
            {
                var jpeg = EncodeJpeg(png, MaxPreviewWidth, out var width, out var height);
                return new RemoteLivePreviewFrame
                {
                    Ok = true,
                    Data = jpeg,
                    ContentType = "image/jpeg",
                    Width = width,
                    Height = height,
                    PositionTicks = state.PositionTicks,
                    ItemId = state.ItemId,
                    Source = sourceKind
                };
            }
            catch (Exception ex)
            {
                _logger.Debug("Remote", $"Preview JPEG encode failed: {ex.Message}");
                return RemoteLivePreviewFrame.Fail("PREVIEW_UNAVAILABLE", "The preview frame could not be encoded.");
            }
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
        }
    }

    public static byte[] EncodeJpeg(byte[] pngBytes, int maxWidth, out int width, out int height)
    {
        using var input = new MemoryStream(pngBytes);
        var decoder = new PngBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count == 0) throw new InvalidDataException("Snapshot has no image frame.");
        BitmapSource source = decoder.Frames[0];
        if (maxWidth > 0 && source.PixelWidth > maxWidth)
        {
            var scale = (double)maxWidth / source.PixelWidth;
            var scaled = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            scaled.Freeze();
            source = scaled;
        }
        if (!source.IsFrozen) source.Freeze();
        width = source.PixelWidth;
        height = source.PixelHeight;
        var encoder = new JpegBitmapEncoder { QualityLevel = JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    private static async Task WaitForPreviewOpeningAsync(MediaPlayer player, int timeoutMs, CancellationToken ct)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var state = SafeState(player);
            if (state is VLCState.Playing or VLCState.Paused) return;
            if (state is VLCState.Error or VLCState.Ended) return;
            await Task.Delay(40, ct).ConfigureAwait(false);
        }
    }

    private static VLCState SafeState(MediaPlayer player)
    {
        try { return player.State; } catch { return VLCState.NothingSpecial; }
    }

    private static long SafeTimeMs(MediaPlayer player)
    {
        try { return Math.Max(0, player.Time); } catch { return 0; }
    }

    private void CheckExternalIdle()
    {
        if (_disposed) return;
        if (_externalPlayer is null) return;
        if (Environment.TickCount64 - Interlocked.Read(ref _lastCaptureTick) <= ExternalIdleTimeoutMs) return;
        if (!_externalGate.Wait(0)) return;
        try
        {
            if (_externalPlayer is not null &&
                Environment.TickCount64 - Interlocked.Read(ref _lastCaptureTick) > ExternalIdleTimeoutMs)
            {
                StopExternalPreview();
                _logger.Debug("Remote", "Live preview renderer went idle; released external preview resources.");
            }
        }
        finally { _externalGate.Release(); }
    }

    private void StopExternalPreview()
    {
        var media = _externalMedia;
        var player = _externalPlayer;
        var lib = _externalLibVlc;
        _externalMedia = null;
        _externalPlayer = null;
        _externalLibVlc = null;
        _externalKey = null;
        try { player?.Stop(); } catch { /* ignore */ }
        try { media?.Dispose(); } catch { /* ignore */ }
        try { player?.Dispose(); } catch { /* ignore */ }
        try { lib?.Dispose(); } catch { /* ignore */ }
    }

    /// <summary>Release preview resources when the remote server stops.</summary>
    public void Reset()
    {
        if (_externalGate.Wait(1000))
        {
            try { StopExternalPreview(); } catch { /* ignore */ }
            finally { _externalGate.Release(); }
        }
    }

    private void CleanupOldFrames()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_tempDir, "frame-*.png"))
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromMinutes(10))
                {
                    try { File.Delete(file); } catch { /* ignore */ }
                }
            }
        }
        catch { /* best effort */ }
    }

    private static T OnUi<T>(Func<T> action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) return action();
        return dispatcher.Invoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _idleTimer.Dispose(); } catch { /* ignore */ }
        try
        {
            if (_externalGate.Wait(1000))
            {
                try { StopExternalPreview(); } finally { _externalGate.Release(); }
            }
        }
        catch { /* ignore */ }
        try
        {
            var source = _previewHwndSource;
            _previewHwndSource = null;
            _previewHwnd = IntPtr.Zero;
            if (source is not null)
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher is null || dispatcher.CheckAccess()) source.Dispose();
                else dispatcher.BeginInvoke(new Action(() => source.Dispose()));
            }
        }
        catch { /* ignore */ }
        try { _externalGate.Dispose(); } catch { /* ignore */ }
        try { _captureGate.Dispose(); } catch { /* ignore */ }
    }
}
