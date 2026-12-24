using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using Emby.ApiClient.Model;
using EmbyLauncher.App.Services.Internal;
using EmbyLauncher.Core.Services;

/// <summary>
/// Verifies percentage-based previous/next position preservation without
/// creating a UI window. The PlaybackManager cases run against the real
/// manager/session code with the local Emby protocol stub and a controllable
/// playback engine.
/// </summary>
internal static class PlaybackSyncTests
{
    private static readonly long Second = TimeSpan.FromSeconds(1).Ticks;
    private static readonly long Minute = TimeSpan.FromMinutes(1).Ticks;

    public static void Run(Action<string, bool, string?> check)
    {
        RunMathChecks(check);
        RunWheelNavigationChecks(check);
        RunPlaybackManagerChecks(check);
        if (Environment.GetEnvironmentVariable("EMBY_TEST_REAL_LIBVLC_SYNC") == "1")
            RunRealLibVlcChecks(check);
    }

    /// <summary>
    /// Opt-in real LibVLC check using generated local media with different
    /// durations. Verifies the actual engine reports its duration, seeks to the
    /// carried percentage and that Next/Previous keep the same fraction.
    /// </summary>
    private static void RunRealLibVlcChecks(Action<string, bool, string?> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "emby-launcher-tests",
            "real-libvlc-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var longFile = Path.Combine(root, "video-60s.wav");
            var shortFile = Path.Combine(root, "video-20s.wav");
            CreateSilenceWav(longFile, 60);
            CreateSilenceWav(shortFile, 20);
            var logger = new AppLogger(Path.Combine(root, "logs"));
            using var engine = new LibVlcEngine(logger, audioOnly: true, hardwareAcceleration: false);
            PlaybackSource Source(string path) => new()
            {
                Url = new Uri(path).AbsoluteUri,
                ItemId = Path.GetFileNameWithoutExtension(path),
                MediaSourceId = "local-test",
                Method = PlayMethod.DirectPlay,
                CanSeek = true
            };

            var longSource = Source(longFile);
            var shortSource = Source(shortFile);
            var played = engine.PlayAsync(longSource, 0).GetAwaiter().GetResult();
            var first = WaitFor(engine, s => s.DurationTicks > 0 && s.CanSeek, 12000);
            check("Real LibVLC reports the duration of the 60-second test media",
                played && first is not null &&
                Math.Abs(first.DurationTicks - 60 * Second) < 2 * Second,
                first is null ? "no duration" : $"duration={TimeSpan.FromTicks(first.DurationTicks)}");

            if (first is null) return;
            var midSeek = PlaybackPositionSync.CalculateTargetTicks(0.5, first.DurationTicks);
            var midAccepted = engine.TrySeekAsync(midSeek).GetAwaiter().GetResult();
            var firstMid = WaitFor(engine, s => Math.Abs(s.PositionTicks - midSeek) < 2 * Second, 5000);
            check("Real LibVLC seeks the first video to its 50% point",
                midAccepted && firstMid is not null,
                firstMid is null ? "seek not observed" : $"position={TimeSpan.FromTicks(firstMid.PositionTicks)}");

            var carried = firstMid is null
                ? 0.5
                : PlaybackPositionSync.CaptureFraction(firstMid.PositionTicks, firstMid.DurationTicks);
            var secondPlayed = engine.PlayAsync(shortSource, 0).GetAwaiter().GetResult();
            var second = WaitFor(engine, s => s.DurationTicks > 0 && s.CanSeek &&
                Math.Abs(s.DurationTicks - 20 * Second) < 2 * Second, 12000);
            if (second is null)
            {
                check("Real LibVLC reports the duration of the 20-second test media", false, "no duration");
                return;
            }
            var secondTarget = PlaybackPositionSync.ClampSeekTarget(
                PlaybackPositionSync.CalculateTargetTicks(carried, second.DurationTicks), second.DurationTicks);
            var secondAccepted = engine.TrySeekAsync(secondTarget).GetAwaiter().GetResult();
            var secondSynced = WaitFor(engine, s =>
                Math.Abs(s.PositionTicks - secondTarget) < 2 * Second, 5000);
            var expected = TimeSpan.FromTicks((long)(carried * second.DurationTicks)).TotalSeconds;
            check("Real LibVLC Next keeps the 50% position on a 20-second video (about 10s)",
                secondPlayed && secondAccepted && secondSynced is not null &&
                Math.Abs(TimeSpan.FromTicks(secondSynced.PositionTicks).TotalSeconds - 10) < 2 &&
                Math.Abs(carried - 0.5) < 0.05,
                secondSynced is null
                    ? $"target={expected:0.0}s"
                    : $"fraction={carried:0.###} target={TimeSpan.FromTicks(secondTarget).TotalSeconds:0.0}s observed={TimeSpan.FromTicks(secondSynced.PositionTicks).TotalSeconds:0.0}s");

            var backFraction = secondSynced is null
                ? carried
                : PlaybackPositionSync.CaptureFraction(secondSynced.PositionTicks, secondSynced.DurationTicks);
            var backPlayed = engine.PlayAsync(longSource, 0).GetAwaiter().GetResult();
            var back = WaitFor(engine, s => s.DurationTicks > 0 && s.CanSeek &&
                Math.Abs(s.DurationTicks - 60 * Second) < 2 * Second, 12000);
            if (back is null)
            {
                check("Real LibVLC Previous returns to the 60-second test media", false, "no duration");
                return;
            }
            var backTarget = PlaybackPositionSync.ClampSeekTarget(
                PlaybackPositionSync.CalculateTargetTicks(backFraction, back.DurationTicks), back.DurationTicks);
            var backAccepted = engine.TrySeekAsync(backTarget).GetAwaiter().GetResult();
            var backSynced = WaitFor(engine, s =>
                Math.Abs(s.PositionTicks - backTarget) < 3 * Second, 5000);
            check("Real LibVLC Previous keeps the same 50% position on the 60-second video (about 30s)",
                backPlayed && backAccepted && backSynced is not null &&
                Math.Abs(TimeSpan.FromTicks(backSynced.PositionTicks).TotalSeconds - 30) < 3 &&
                Math.Abs(backFraction - 0.5) < 0.08,
                backSynced is null
                    ? $"target={TimeSpan.FromTicks(backTarget).TotalSeconds:0.0}s"
                    : $"fraction={backFraction:0.###} target={TimeSpan.FromTicks(backTarget).TotalSeconds:0.0}s observed={TimeSpan.FromTicks(backSynced.PositionTicks).TotalSeconds:0.0}s");
            engine.StopAsync().GetAwaiter().GetResult();
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    private static PlaybackStatusSnapshot? WaitFor(LibVlcEngine engine, Func<PlaybackStatusSnapshot, bool> predicate,
        int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            var snapshot = engine.Snapshot();
            if (predicate(snapshot)) return snapshot;
            Thread.Sleep(100);
        }
        var last = engine.Snapshot();
        return predicate(last) ? last : null;
    }

    private static void CreateSilenceWav(string path, int seconds)
    {
        const int sampleRate = 8000;
        var dataLength = sampleRate * seconds;
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: false);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataLength);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate);
        writer.Write((short)1);
        writer.Write((short)8);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataLength);
        var chunk = new byte[4096];
        Array.Fill(chunk, (byte)128);
        var remaining = dataLength;
        while (remaining > 0)
        {
            var count = Math.Min(chunk.Length, remaining);
            writer.Write(chunk, 0, count);
            remaining -= count;
        }
    }

    private static void RunMathChecks(Action<string, bool, string?> check)
    {
        // Worked example: 15 minutes of a 30 minute video = 50%; 50% of 10 minutes = 5 minutes.
        var thirtyMinutes = 30 * Minute;
        var fifteenMinutes = 15 * Minute;
        var tenMinutes = 10 * Minute;
        var fraction = PlaybackPositionSync.CaptureFraction(fifteenMinutes, thirtyMinutes);
        var target = PlaybackPositionSync.CalculateSeekTarget(fifteenMinutes, thirtyMinutes, tenMinutes);
        check("Percentage sync keeps 50% across 30-minute to 10-minute videos",
            Math.Abs(fraction - 0.5) < 0.0001 && target == 5 * Minute,
            $"fraction={fraction:0.####} target={target}");

        // Previous / next use the same math for any direction and duration.
        var shortFraction = PlaybackPositionSync.CaptureFraction(2 * Minute, 10 * Minute);
        var previousTarget = PlaybackPositionSync.CalculateSeekTarget(2 * Minute, 10 * Minute, 30 * Minute);
        check("Percentage sync applies to Previous as well as Next",
            Math.Abs(shortFraction - 0.2) < 0.0001 && previousTarget == 6 * Minute,
            $"fraction={shortFraction:0.####} target={previousTarget}");

        // 5 minutes of a 20-minute video = 25%; 25% of 40 minutes = 10 minutes.
        var twentyToForty = PlaybackPositionSync.CalculateSeekTarget(5 * Minute, 20 * Minute, 40 * Minute);
        check("Percentage sync 20 min @ 5 min to 40 min starts at 10 min",
            twentyToForty == 10 * Minute, $"target={twentyToForty}");

        // 8 minutes of a 10-minute video = 80%; 80% of 20 minutes = 16 minutes.
        var tenToTwenty = PlaybackPositionSync.CalculateSeekTarget(8 * Minute, 10 * Minute, 20 * Minute);
        check("Percentage sync 10 min @ 8 min to 20 min starts at 16 min",
            tenToTwenty == 16 * Minute, $"target={tenToTwenty}");

        // Previous mirrors the same formula: 15 of 30 = 50%, 50% of 10 = 5.
        var previousThirtyToTen = PlaybackPositionSync.CalculateSeekTarget(15 * Minute, 30 * Minute, 10 * Minute);
        check("Percentage sync Previous 30 min @ 15 min to 10 min starts at 5 min",
            previousThirtyToTen == 5 * Minute, $"target={previousThirtyToTen}");

        var endClamped = PlaybackPositionSync.ClampSeekTarget(tenMinutes, tenMinutes);
        var overDuration = PlaybackPositionSync.ClampSeekTarget(tenMinutes + 5 * Second, tenMinutes);
        check("Target position is clamped to a valid seekable position before the end",
            endClamped == tenMinutes - Second && overDuration == endClamped &&
            endClamped < tenMinutes,
            $"endClamped={endClamped} overDuration={overDuration}");

        check("Unknown durations and non-finite fractions resolve safely",
            PlaybackPositionSync.CalculateSeekTarget(5 * Minute, 0, 10 * Minute) == 0 &&
            PlaybackPositionSync.CalculateSeekTarget(5 * Minute, 10 * Minute, 0) == 0 &&
            PlaybackPositionSync.CalculateTargetTicks(double.NaN, tenMinutes) == 0 &&
            PlaybackPositionSync.CalculateTargetTicks(double.PositiveInfinity, tenMinutes) == 0 &&
            PlaybackPositionSync.CaptureFraction(0, tenMinutes) == 0 &&
            PlaybackPositionSync.ClampSeekTarget(5 * Minute, 0) == 0, null);
    }

    private static void RunWheelNavigationChecks(Action<string, bool, string?> check)
    {
        var demo = EmbyLauncher.Core.Demo.DemoCatalog.Create();
        var fullMovie = demo.GetFullItem("mv-01");
        var chapterQuery = demo.Query(new EmbyLauncher.Core.Demo.DemoItemQuery { Ids = "mv-01" });
        check("Demo chapter metadata is returned with the item fields query",
            fullMovie?.Chapters is { Count: 3 } &&
            fullMovie.Chapters[0].StartPositionTicks == 0 &&
            fullMovie.Chapters[1].StartPositionTicks == 30 * TimeSpan.TicksPerSecond &&
            chapterQuery.Items.Count == 1 &&
            chapterQuery.Items[0].Chapters is { Count: 3 },
            fullMovie is null ? "no item" : $"chapters={fullMovie.Chapters?.Count ?? 0}");

        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        check("Wheel navigation maps wheel up/down to previous/next by default",
            PlaybackWheelNavigation.DirectionFor(120, PlaybackWheelNavigation.UpPrevious) == -1 &&
            PlaybackWheelNavigation.DirectionFor(-120, PlaybackWheelNavigation.UpPrevious) == 1 &&
            PlaybackWheelNavigation.DirectionFor(0, PlaybackWheelNavigation.UpPrevious) == 0, null);

        check("Wheel navigation direction can be inverted",
            PlaybackWheelNavigation.DirectionFor(120, PlaybackWheelNavigation.UpNext) == 1 &&
            PlaybackWheelNavigation.DirectionFor(-120, PlaybackWheelNavigation.UpNext) == -1, null);

        var accumulator = new WheelNavigationAccumulator();
        check("Wheel navigation fires on the first notch at default sensitivity",
            accumulator.Push(120, PlaybackWheelNavigation.UpPrevious, 1, t0) == -1 &&
            accumulator.PendingNotches == 0, null);

        check("Wheel sensitivity requires the configured number of notches",
            accumulator.Push(120, PlaybackWheelNavigation.UpPrevious, 3, t0) == 0 &&
            accumulator.PendingNotches == 1 &&
            accumulator.Push(120, PlaybackWheelNavigation.UpPrevious, 3, t0.AddMilliseconds(200)) == 0 &&
            accumulator.Push(120, PlaybackWheelNavigation.UpPrevious, 3, t0.AddMilliseconds(400)) == -1,
            null);

        check("Reversing wheel direction resets a partial accumulation",
            accumulator.Push(120, PlaybackWheelNavigation.UpPrevious, 2, t0) == 0 &&
            accumulator.Push(-120, PlaybackWheelNavigation.UpPrevious, 2, t0.AddMilliseconds(100)) == 0 &&
            accumulator.PendingNotches == 1 &&
            accumulator.Push(-120, PlaybackWheelNavigation.UpPrevious, 2, t0.AddMilliseconds(200)) == 1,
            null);

        check("A pause longer than the reset window discards pending wheel notches",
            accumulator.Push(120, PlaybackWheelNavigation.UpPrevious, 2, t0) == 0 &&
            accumulator.Push(120, PlaybackWheelNavigation.UpPrevious, 2, t0.AddSeconds(2)) == 0 &&
            accumulator.PendingNotches == 1, null);

        accumulator.Reset();
        check("Wheel sensitivity is clamped to the supported range",
            PlaybackWheelNavigation.ClampSensitivity(0) == 1 &&
            PlaybackWheelNavigation.ClampSensitivity(99) == 5 &&
            accumulator.Push(120, PlaybackWheelNavigation.UpPrevious, 99, t0) == 0,
            null);
    }

    private static void RunPlaybackManagerChecks(Action<string, bool, string?> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "emby-launcher-tests",
            "percentage-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var stub = new StubEmbyServer();
            var logger = new AppLogger(Path.Combine(root, "logs"));
            using var api = new EmbyApiClient(stub.Url, "tests-device", logger, 8);
            var auth = api.AuthenticateApiKeyAsync(StubEmbyServer.ValidApiKey, StubEmbyServer.UserId)
                .GetAwaiter().GetResult();
            check("Percentage sync test API authenticates", auth.Success, auth.Error);
            if (!auth.Success) return;

            var settings = new SettingsManager(logger, Path.Combine(root, "settings"));
            settings.Current.Playback.UseInternalVideoPlayer = true;
            settings.Current.Playback.SyncProgress = true;
            using var ws = new WebSocketManager(api, logger, "tests-device");
            using var playback = new PlaybackManager(api, ws, logger, settings);
            var engine = new PercentagePlaybackEngine();
            playback.RegisterEngine(engine);

            var item = new BaseItemDto
            {
                Id = "item-1",
                Name = "Stub Movie",
                Type = "Movie",
                MediaType = "Video",
                RunTimeTicks = 30 * Minute,
                MediaSources = new List<MediaSourceInfo>
                {
                    new() { Id = "source-pi", Container = "mkv", RunTimeTicks = 30 * Minute }
                }
            };

            // 15:00 / 30:00 = 50%, then next video is 10:00 -> seek to 5:00.
            engine.Reset(durationTicks: 30 * Minute, canSeek: true, seekAccepted: true);
            var started = playback.StartWithOptionsAsync(item, null, null, null, null, false,
                startFraction: PlaybackPositionSync.CaptureFraction(15 * Minute, 30 * Minute))
                .GetAwaiter().GetResult();
            var firstTarget = engine.LastSeekTicks;
            var firstSessionPosition = playback.Session?.PositionTicks ?? -1;
            var firstStartBody = WaitForPlayingBody(stub, (15 * Minute).ToString(), 3000);
            check("Next video seeks to the equivalent 50% position before the session starts",
                started && firstTarget == 15 * Minute && firstSessionPosition == 15 * Minute &&
                engine.PlayStartTicks == 0 && firstStartBody,
                $"seek={firstTarget} session={firstSessionPosition} start={engine.PlayStartTicks}");

            var carriedFraction = PlaybackPositionSync.CaptureFraction(
                engine.PositionTicks, engine.DurationTicks);
            engine.Reset(durationTicks: 10 * Minute, canSeek: true, seekAccepted: true);
            started = playback.StartWithOptionsAsync(item, null, null, null, null, false,
                startFraction: carriedFraction).GetAwaiter().GetResult();
            check("Switching from a 30-minute to a 10-minute video preserves 50% at 5 minutes",
                started && engine.LastSeekTicks == 5 * Minute &&
                playback.Session?.PositionTicks == 5 * Minute,
                $"seek={engine.LastSeekTicks} session={playback.Session?.PositionTicks}");

            carriedFraction = PlaybackPositionSync.CaptureFraction(
                engine.PositionTicks, engine.DurationTicks);
            engine.Reset(durationTicks: 30 * Minute, canSeek: true, seekAccepted: true);
            started = playback.StartWithOptionsAsync(item, null, null, null, null, false,
                startFraction: carriedFraction).GetAwaiter().GetResult();
            check("Switching back with Previous preserves the same 50% at 15 minutes",
                started && engine.LastSeekTicks == 15 * Minute &&
                playback.Session?.PositionTicks == 15 * Minute,
                $"seek={engine.LastSeekTicks} session={playback.Session?.PositionTicks}");

            // Clamp: 100% of a 10-second clip must not land exactly on the end.
            engine.Reset(durationTicks: 10 * Second, canSeek: true, seekAccepted: true);
            started = playback.StartWithOptionsAsync(item, null, null, null, null, false,
                startFraction: 1.0).GetAwaiter().GetResult();
            check("A 100% carry-over is clamped away from the end to avoid false completion",
                started && engine.LastSeekTicks == 9 * Second && engine.LastSeekTicks < engine.DurationTicks,
                $"seek={engine.LastSeekTicks} duration={engine.DurationTicks}");

            // Non-seekable media: no seek, session starts at the actual position (0).
            engine.Reset(durationTicks: 10 * Minute, canSeek: false, seekAccepted: true);
            var seeksBefore = engine.SeekCalls;
            started = playback.StartWithOptionsAsync(item, null, null, null, null, false,
                startFraction: 0.5).GetAwaiter().GetResult();
            check("Non-seekable videos are handled without a seek or a false Emby position",
                started && engine.SeekCalls == seeksBefore && playback.Session?.PositionTicks == 0,
                $"seeks={engine.SeekCalls - seeksBefore} session={playback.Session?.PositionTicks}");

            // Engine rejects the seek: do not report the requested target to Emby.
            engine.Reset(durationTicks: 10 * Minute, canSeek: true, seekAccepted: false);
            var startRequestsBeforeRejected = stub.Requests.Count(r => r.Path == "/Sessions/Playing");
            started = playback.StartWithOptionsAsync(item, null, null, null, null, false,
                startFraction: 0.5).GetAwaiter().GetResult();
            WaitForPlayingRequestCount(stub, startRequestsBeforeRejected + 1, 3000);
            var rejectedStartBody = LastPlayingBody(stub);
            check("A failed seek leaves the session at the real position instead of the target",
                started && engine.SeekCalls == 1 &&
                playback.Session?.PositionTicks == 0 &&
                !rejectedStartBody.Contains((5 * Minute).ToString()),
                $"seekCalls={engine.SeekCalls} session={playback.Session?.PositionTicks}");

            // LibVLC can briefly report Stopped before the opening transition.
            engine.Reset(durationTicks: 10 * Minute, canSeek: true, seekAccepted: true,
                transientStoppedSnapshots: 3);
            started = playback.StartWithOptionsAsync(item, null, null, null, null, false,
                startFraction: 0.5).GetAwaiter().GetResult();
            check("Transient initial Stopped state does not skip the percentage seek",
                started && engine.LastSeekTicks == 5 * Minute &&
                playback.Session?.PositionTicks == 5 * Minute,
                $"seek={engine.LastSeekTicks} session={playback.Session?.PositionTicks}");

            // Unknown duration: the wait is bounded and playback still starts safely at 0.
            engine.Reset(durationTicks: 0, canSeek: true, seekAccepted: true);
            var seeksBeforeUnknown = engine.SeekCalls;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            started = playback.StartWithOptionsAsync(item, null, null, null, null, false,
                startFraction: 0.5).GetAwaiter().GetResult();
            watch.Stop();
            check("Unknown durations fall back safely to the beginning without seeking",
                started && engine.SeekCalls == seeksBeforeUnknown &&
                playback.Session?.PositionTicks == 0 &&
                watch.Elapsed < TimeSpan.FromSeconds(4),
                $"seeks={engine.SeekCalls - seeksBeforeUnknown} session={playback.Session?.PositionTicks} elapsed={watch.ElapsedMilliseconds}ms");

            // Engines that apply startTicks as the native initial position
            // (LibVLC start-time option) preserve the percentage immediately
            // without waiting for a runtime seek/duration negotiation.
            var initialEngine = new PercentagePlaybackEngine { SupportsInitialPosition = true };
            playback.RegisterEngine(initialEngine);
            initialEngine.Reset(durationTicks: 30 * Minute, canSeek: true, seekAccepted: true);
            var initialWatch = System.Diagnostics.Stopwatch.StartNew();
            started = playback.StartWithOptionsAsync(item, null, null, null, null, false,
                startFraction: 0.5).GetAwaiter().GetResult();
            initialWatch.Stop();
            var sourceDuration = playback.ActiveSource?.RunTimeTicks ?? 0;
            var expectedInitial = PlaybackPositionSync.ClampSeekTarget(
                PlaybackPositionSync.CalculateTargetTicks(0.5, sourceDuration), sourceDuration);
            check("Engines with native initial position open directly at the preserved 50% point",
                started && expectedInitial > 0 && initialEngine.PlayStartTicks == expectedInitial &&
                initialEngine.SeekCalls == 0 &&
                playback.Session?.PositionTicks == expectedInitial &&
                initialWatch.Elapsed < TimeSpan.FromSeconds(1),
                $"playStart={initialEngine.PlayStartTicks} expected={expectedInitial} seeks={initialEngine.SeekCalls} " +
                $"session={playback.Session?.PositionTicks} elapsed={initialWatch.ElapsedMilliseconds}ms");

            // A slow previous-stop/delivery report must not stall the switch.
            stub.PlaybackReportDelayMs = 1500;
            initialEngine.Reset(durationTicks: 10 * Minute, canSeek: true, seekAccepted: true);
            var slowSwitchWatch = System.Diagnostics.Stopwatch.StartNew();
            started = playback.StartWithOptionsAsync(item, null, null, null, null, false,
                startFraction: 0.5).GetAwaiter().GetResult();
            slowSwitchWatch.Stop();
            stub.PlaybackReportDelayMs = 0;
            check("Previous/Next switching is not blocked by slow playback report delivery",
                started && initialEngine.PlayStartTicks == expectedInitial &&
                playback.Session?.PositionTicks == expectedInitial &&
                slowSwitchWatch.Elapsed < TimeSpan.FromMilliseconds(1200),
                $"playStart={initialEngine.PlayStartTicks} expected={expectedInitial} " +
                $"session={playback.Session?.PositionTicks} elapsed={slowSwitchWatch.ElapsedMilliseconds}ms");
            playback.FlushPendingReportsAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();

            playback.StopAsync().GetAwaiter().GetResult();
            check("Stopping after a percentage-synced switch reports the actual final position",
                stub.Requests.Any(r => r.Path == "/Sessions/Playing/Stopped" &&
                    r.Body.Contains("item-1")), null);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    private static string LastPlayingBody(StubEmbyServer stub)
    {
        var request = stub.Requests.LastOrDefault(r => r.Path == "/Sessions/Playing");
        return request.Body ?? string.Empty;
    }

    private static bool WaitForPlayingBody(StubEmbyServer stub, string marker, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (LastPlayingBody(stub).Contains(marker)) return true;
            Thread.Sleep(25);
        }
        return LastPlayingBody(stub).Contains(marker);
    }

    private static void WaitForPlayingRequestCount(StubEmbyServer stub, int count, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (stub.Requests.Count(r => r.Path == "/Sessions/Playing") >= count) return;
            Thread.Sleep(25);
        }
    }
}

/// <summary>Controllable internal engine used to exercise PlaybackManager's sync logic.</summary>
internal sealed class PercentagePlaybackEngine : IPlaybackEngine
{
    public long DurationTicks { get; private set; }
    public long PositionTicks { get; private set; }
    public long PlayStartTicks { get; private set; }
    public long LastSeekTicks { get; private set; }
    public int SeekCalls { get; private set; }
    public bool CanSeek { get; private set; } = true;
    public bool SupportsInitialPosition { get; set; }
    public bool SeekAccepted { get; private set; } = true;
    public PlaybackStateKind State { get; private set; } = PlaybackStateKind.Stopped;
    private int _transientStoppedSnapshots;
    public bool IsPlaying => State == PlaybackStateKind.Playing;

    public event EventHandler<PlaybackStatusSnapshot>? StatusChanged { add { } remove { } }
    public event EventHandler<string>? Error { add { } remove { } }

    public void Reset(long durationTicks, bool canSeek, bool seekAccepted, int transientStoppedSnapshots = 0)
    {
        DurationTicks = durationTicks;
        PositionTicks = 0;
        PlayStartTicks = 0;
        LastSeekTicks = 0;
        SeekCalls = 0;
        CanSeek = canSeek;
        SeekAccepted = seekAccepted;
        _transientStoppedSnapshots = transientStoppedSnapshots;
        State = PlaybackStateKind.Stopped;
    }

    public PlaybackStatusSnapshot Snapshot()
    {
        if (State == PlaybackStateKind.Stopped && _transientStoppedSnapshots > 0)
        {
            _transientStoppedSnapshots--;
            if (_transientStoppedSnapshots == 0) State = PlaybackStateKind.Playing;
            return new PlaybackStatusSnapshot
            {
                State = PlaybackStateKind.Stopped,
                PositionTicks = 0,
                DurationTicks = 0,
                VolumeLevel = 80,
                IsMuted = false,
                CanSeek = CanSeek
            };
        }
        return new PlaybackStatusSnapshot
        {
            State = State,
            PositionTicks = PositionTicks,
            DurationTicks = DurationTicks,
            VolumeLevel = 80,
            IsMuted = false,
            CanSeek = CanSeek
        };
    }

    public Task<bool> PlayAsync(PlaybackSource source, long startTicks, CancellationToken ct = default)
    {
        PlayStartTicks = startTicks;
        PositionTicks = startTicks;
        State = _transientStoppedSnapshots > 0 ? PlaybackStateKind.Stopped : PlaybackStateKind.Playing;
        if (_transientStoppedSnapshots == 0) State = PlaybackStateKind.Playing;
        return Task.FromResult(true);
    }

    public Task PauseAsync(CancellationToken ct = default)
    {
        State = PlaybackStateKind.Paused;
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        State = PlaybackStateKind.Playing;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        State = PlaybackStateKind.Stopped;
        return Task.CompletedTask;
    }

    public Task SeekAsync(long ticks, CancellationToken ct = default)
    {
        _ = TrySeekAsync(ticks, ct);
        return Task.CompletedTask;
    }

    public Task<bool> TrySeekAsync(long ticks, CancellationToken ct = default)
    {
        SeekCalls++;
        LastSeekTicks = ticks;
        if (!CanSeek || !SeekAccepted) return Task.FromResult(false);
        PositionTicks = ticks;
        return Task.FromResult(true);
    }

    public Task SetVolumeAsync(int level, bool muted, CancellationToken ct = default) => Task.CompletedTask;
    public Task SelectAudioTrackAsync(int index, CancellationToken ct = default) => Task.CompletedTask;
    public Task SelectSubtitleTrackAsync(int index, CancellationToken ct = default) => Task.CompletedTask;
    public Task<bool> SetRateAsync(float rate, CancellationToken ct = default) => Task.FromResult(false);
}
