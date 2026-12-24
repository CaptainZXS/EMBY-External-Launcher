# Shorts Timeline Synchronization — Desktop Implementation Audit

**Date:** 2026-12-25
**Scope:** Windows desktop project only (`EmbyExternalLauncher.slnx` — WPF / .NET 8). The Android project was not inspected, and no assumptions are made about its existing architecture.
**Method:** Direct source verification of the current working tree plus cross-checking existing desktop documentation (`AGENTS.md`, `.opencode/agents/EMBY Launcher Dev Agent.md`, `VIDEO_PLAYER_AUDIT_REPORT.md`, `Development Timeline.md`, `README.md`) and test source files. No code was changed, no application or test binary was launched, and no commit/push was made.
**Evidence labels used below:**
- **[CONFIRMED]** — directly verified in current desktop source code.
- **[TEST-RECORDED]** — covered by automated test source and/or results recorded in `Development Timeline.md`; **not re-executed during this audit**.
- **[RISK]** — code-level potential issue inferred from the verified control flow (not a runtime-observed failure).
- **[UNKNOWN]** — not verifiable from source alone; requires live server / manual UI verification.

> **Documentation precedence:** `VIDEO_PLAYER_AUDIT_REPORT.md` §6.1 describes a centered rounded 16:9 frame; the current source instead uses an edge-to-edge full-window surface (`VideoPlayerView.xaml:396-406`, `VideoPlayerView.xaml.cs:165-182`), matching `Development Timeline.md` entry 2026-12-25. This document describes the **current source**.

---

## 1. Source map (exact files, classes, methods, line references)

All paths are relative to the desktop workspace root. Line numbers refer to the files as read on 2026-12-25.

| File | Class / symbol | Relevant lines | Responsibility |
|---|---|---|---|
| `src/EmbyLauncher.Core/Models/Settings.cs` | `PlaybackPreferences` | 392-432 (`TimelineSync` at **415**, `ResumePlayback` 410, `RememberPosition` 411, `SyncProgress` 413, `WheelNavigationEnabled` 417, `WheelDirection` 419, `WheelSensitivity` 421, `PlayerKeyboardNavigationEnabled` 423, `PreviousVideoShortcut` 425, `NextVideoShortcut` 427) | Persisted playback preferences; `TimelineSync` defaults to `true`. |
| `src/EmbyLauncher.App/ViewModels/PlayerViewModels.cs` | `VideoPlayerViewModel` | 79-170 (fields, constructor, commands), 240-252 (`IsAdvancing`), 285-330 (wheel/shortcut navigation), 407-529 (`IsTimelineSyncEnabled`, previews), 584-608 (`PlayFromFilteredQueueAsync`), 811-944 (`OpenAsync`, `OpenInternalAsync`), 1145-1189 (`OnStatus`, `RunOnUi`), 1213-1214 (`GoPreviousVideoAsync`, `GoNextVideoAsync`), 1347-1451 (`ResolvePlaybackQueueAsync`), 1463-1507 (`FindAdjacentAsync`, `UpdateAdjacentStateAsync`), **1509-1546 (`NavigateAdjacentAsync`, `CaptureCurrentProgressFraction`)** | Player UI state, ordered queue resolution, percentage capture, navigation guards, epoch-filtered status. |
| `src/EmbyLauncher.App/Views/VideoPlayerView.xaml` | `VideoPlayerView` | 398-406 (`PlayerRoot`, `VideoFrame`, `VideoSurface`, `OverlayRoot`), 473-493 (`EdgeNavZones`), 508+ (`ControlsPanel`), **706-725 (`TimelineSyncToggle`, previews)** | Full-window video stage and immersive controls/settings panel. |
| `src/EmbyLauncher.App/Views/VideoPlayerView.xaml.cs` | `VideoPlayerView` | 54-76 (`OnLoaded`), 97-159 (`OnVmPropertyChanged`), **163-182 (`OnPlayerSizeChanged`, `UpdateFrameLayout`)**, 393-410 (PiP detach/reattach), 414-484 (auto-hide), 544-568 (`HandleEdgeNavigation`), 606-621 (`OnPreviewMouseWheel`), 809-894 (`OnPreviewKeyDown`) | Triggers, chrome auto-hide, full-window layout, PiP surface handling. |
| `src/EmbyLauncher.App/Services/Internal/AppPlaybackFacade.cs` | `AppPlaybackFacade` | 18-59 (`EnsureBound`, `StartWithOptionsAsync`) | Rebinds the active `PlaybackManager` and forwards `startFraction`. |
| `src/EmbyLauncher.App/Services/Internal/PlaybackEngineRouter.cs` | `PlaybackEngineRouter` | 10-59 (`SetActive`, `SupportsInitialPosition` at 16, `Snapshot`, `PlayAsync`, `TrySeekAsync`) | Routes Core commands to the active in-app engine (video vs audio). |
| `src/EmbyLauncher.App/Services/Internal/LibVlcEngine.cs` | `LibVlcEngine` | 19-53 (fields, `SupportsInitialPosition => true` at 50), 55-88 (ctor/options), **90-188 (`PlayAsync`, `PlayCore`, `:start-time` at 127-128)**, 220-249 (`StopCore`), **251-283 (`SeekAsync`, `TrySeekAsync`)**, **362-390 (`Snapshot`)**, 416-441 (`BeginSwitch`/`EndSwitch`, epoch), 445-559 (callback event pump) | Native LibVLC media lifecycle, initial-position option, runtime seek, status snapshots. Implements `IPlaybackEngine`. |
| `src/EmbyLauncher.Core/Services/PlaybackModels.cs` | `IPlaybackEngine`, `PlaybackSource`, `PlaybackStatusSnapshot` | 10-41, 71-89, 96-124 | Engine-agnostic contracts; `SupportsInitialPosition` default `false` (104), `EngineEpoch` (88). |
| `src/EmbyLauncher.Core/Services/PlaybackPositionSync.cs` | `PlaybackPositionSync` | **1-58** (`CaptureFraction` 13, `NormalizeFraction` 21, `CalculateTargetTicks` 31, `ClampSeekTarget` 42, `CalculateSeekTarget` 51) | Pure percentage/tick math; no I/O or engine state. |
| `src/EmbyLauncher.Core/Services/PlaybackManager.cs` | `PlaybackManager` | 14-73 (fields, `_lifecycleGate`, `_acceptEngineStatus`, `RegisterEngine`), 124-237 (**`StartWithOptionsAsync`**), **245-386 (`SeekToFractionWhenReadyAsync`, `ConfirmSeekReachedAsync`)**, 392-398 (`ShouldUseInternalEngine`), 606-663 (`FindAdjacentAsync`, `GoAdjacentAsync` external only), 686-687 (`ResumeTicks`), 689-763 (`StopAsync`, `StopCoreAsync`), 849-853 (`OnEngineStatusChanged`) | Single playback owner: stop old media, resolve Emby source, initial-position fast path or readiness-poll seek, start Emby session, progress routing. |
| `src/EmbyLauncher.Core/Services/PlaybackSessionManager.cs` | `PlaybackSessionManager` | 11-70 (outbox `_queue`, retry loop), **76-144 (`StartAsync`)**, 151-193 (`PushStatusAsync`), 285-306 (`StopAsync`), 324-345 (`PollAsync`), 347-419 (progress thresholds), 421-471 (`EnqueueStopReportLockedAsync`, `DeliverReportAsync`), 498-525 (`QueueBackgroundFlush`), 527-604 (report DTO mapping), 612-697 (`FlushPendingReportsAsync`), 713-721 (stale check), 745-770 (`RetryLoopAsync`, `StopPolling`) | One Emby `PlaySessionId`, durable SQLite outbox for Start/Progress/Stop, background delivery/retry. |
| `src/EmbyLauncher.Core/Services/PlaybackQueueNavigator.cs` | `PlaybackQueueNavigator` | 12-29 (`Adjacent`), 36-40 (`Navigate`), 48-57 (`TryPreserveSuppliedQueue`), 65-81 (`IsPlayableVideo`), 89-117 (`NormalizeVideoQueue`) | Non-wrapping ordered neighbour lookup and queue normalization. |
| `src/EmbyLauncher.Core/Services/MediaSourceResolver.cs` | `MediaSourceResolver` | 174-191 (`PlaybackSource` creation: `PlaySessionId` 179-181, `RunTimeTicks` 185) | Emby PlaybackInfo negotiation; supplies server runtime and session id. |
| `src/EmbyLauncher.Core/Services/EmbyApiClient.cs` / `src/Emby.ApiClient/Api/PlaystateServiceApi.cs` | `EmbyApiClient`, `PlaystateServiceApi` | `EmbyApiClient.cs:1247-1254`; `PlaystateServiceApi.cs:181, 231, 259` | `POST /Sessions/Playing`, `/Sessions/Playing/Progress`, `/Sessions/Playing/Stopped`. |
| `src/EmbyLauncher.App/ViewModels/AppViewModels.cs` / `src/EmbyLauncher.App/MainWindow.xaml.cs` | `MainViewModel`, `MainWindow` | `AppViewModels.cs:214-230` (`SetPlayerImmersive`, `IsChromeVisible`); `MainWindow.xaml.cs:15-21, 74-83` | Immersive chrome hiding, borderless maximized window. |
| `tests/EmbyLauncher.Tests/PlaybackSyncTests.cs`, `PlaybackNavigationTests.cs`, `Program.cs` | `PlaybackSyncTests`, `PlaybackNavigationTests` | `PlaybackSyncTests.cs:37-130` (opt-in real LibVLC), `176-224` (math), `282-450` (PlaybackManager stub); `PlaybackNavigationTests.cs:417-476`; `Program.cs:83-115, 854-867, 3610-3611` | Automated coverage of sync math, manager paths, preference persistence, XAML/source shape. |

---

## 2. Settings and navigation triggers [CONFIRMED]

- **Setting:** `PlaybackPreferences.TimelineSync` (`Settings.cs:415`, default `true`). In the player it is exposed as `VideoPlayerViewModel.IsTimelineSyncEnabled` (`PlayerViewModels.cs:414-444`), backed by `_main.Settings.Current.Playback.TimelineSync`. The setter saves via `_main.Settings.Save()`; on failure it rolls back the value, logs a warning, and shows a toast. It raises property changes for `TimelineSyncStateText`, `TimelineSyncButtonText`, `TimelineSyncHelperText`, and all next/previous previews.
- **UI:** `TimelineSyncToggle` in the immersive settings panel (`VideoPlayerView.xaml:706-713`) binds `IsChecked` two-way to `IsTimelineSyncEnabled`; live `NextVideoStartText` / `PreviousVideoStartText` appear beneath it (lines 716-725). No separate toggle exists in the Settings page XAML.
- **Previous/Next triggers (all converge on `PreviousVideoCommand` / `NextVideoCommand` at `PlayerViewModels.cs:160-161`):**
  1. Invisible left/right edge zones `PreviousEdgeZone` / `NextEdgeZone` (`VideoPlayerView.xaml:473-493`) → `OnPreviousEdgeClick` / `OnNextEdgeClick` → `HandleEdgeNavigation` (`VideoPlayerView.xaml.cs:544-568`), which ignores input while `HasOpenMenu`, `ShowLoading`, `HasError`, or `IsAdvancing`.
  2. Mouse wheel → `OnPreviewMouseWheel` (`VideoPlayerView.xaml.cs:606-621`, ignores scrubbing, volume dragging, mouse over controls, menus) → `VideoPlayerViewModel.TryNavigateWithWheel` (`PlayerViewModels.cs:285-305`, `WheelNavigationAccumulator`, `WheelDirection`, `WheelSensitivity`).
  3. Configurable keyboard shortcuts (`TryHandleNavigationShortcut`, `PlayerViewModels.cs:312-330`; defaults `Ctrl+Left` / `Ctrl+Right` from `Settings.cs:425-427`; `OnPreviewKeyDown`, `VideoPlayerView.xaml.cs:839-846`).
  4. Filtered queue selection (`PlayFromFilteredQueueAsync`, `PlayerViewModels.cs:596-608`) — also preserves the current percentage when sync is enabled.
  5. Remote control service (`EmbyRemotePlaybackController.cs:228, 253`) calls `GoPreviousVideoAsync()` / `GoNextVideoAsync()` (`PlayerViewModels.cs:1213-1214`).
- **Deliberately independent:** Chapter navigation (`PreviousChapterCommand`, `NextChapterCommand`, `PageUp`/`PageDown`) seeks inside the current item via `PlaybackManager.SeekAsync` and never invokes Timeline Sync (`PlayerViewModels.cs:162-163, 876-880`).

---

## 3. Complete playback lifecycle and execution sequence [CONFIRMED]

### Step-by-step trace (Next/Previous with Timeline Sync enabled)

1. **Queue selection / resolution** — `VideoPlayerViewModel.ResolvePlaybackQueueAsync` (`PlayerViewModels.cs:1347-1451`) runs after opening an item (`OpenInternalAsync:927`, or on failure at `:908`). Priority:
   1. Caller-supplied ordered queue via `PlaybackQueueNavigator.TryPreserveSuppliedQueue` (`:1351-1366`) — preserves Home/Library/search/folder/collection order and filters/sorting exactly.
   2. For `Episode` with `SeriesId`: `api.GetSeriesEpisodesAsync` (`:1376-1396`), normalized by `NormalizeVideoQueue`; context name = series name.
   3. Originating folder `ParentId` (or `contextFolder.Id`): `api.GetItemsAsync` with `ParentId`, first non-recursive then recursive fallback (`Limit = 1000`, `SortBy = ParentIndexNumber,IndexNumber` for episodes else `SortName`, ascending) (`:1398-1428`).
   4. On failure: keep normalized supplied queue; if single-item, set `_canLazyResolveQueue = suppliedQueue is null && _queue.Count <= 1` for a later retry (`:1435-1450`).
   `FindAdjacentAsync(delta)` (`:1463-1492`) uses `PlaybackQueueNavigator.Navigate(_queue, _item.Id, delta, HasQueueFilter ? QueueFilterText : null)` (`:1473-1474`); no wrap-around. It may trigger lazy queue resolution. `UpdateAdjacentStateAsync` (`:1494-1507`) uses `_adjacentVersion` to discard stale async results, updates `_nextAdjacent`/`_previousAdjacent`, `CanNextVideo`/`CanPreviousVideo`, and live previews.

2. **Navigation entry & guards** — `NavigateAdjacentAsync(delta)` (`PlayerViewModels.cs:1509-1526`):
   - Returns immediately if `_isAdvancing || _isOpening || _item is null` (`:1511`), then sets `IsAdvancing = true` (disables the commands via `RaiseCanExecuteChanged`, `:241-251`).
   - `var target = await FindAdjacentAsync(delta);` (`:1515`) — may perform network calls.
   - **Percentage capture happens after neighbour resolution**, immediately before opening: `var fraction = IsTimelineSyncEnabled ? CaptureCurrentProgressFraction() : null;` (`:1522`).
   - Calls `OpenInternalAsync(target, false, null, preserveQueue: true, startFraction: fraction)` (`:1523`), then resets `IsAdvancing = false` in `finally`.

3. **Current position / duration capture** — `CaptureCurrentProgressFraction()` (`PlayerViewModels.cs:1532-1546`):
   - First tries `_engine.Snapshot()` (via router → `LibVlcEngine.Snapshot()`, `LibVlcEngine.cs:362-390`, which reads `Player.Time` and `Player.Length` in milliseconds and converts to ticks).
   - If `snapshot.DurationTicks > 0`, returns `PlaybackPositionSync.CaptureFraction(snapshot.PositionTicks, snapshot.DurationTicks)`.
   - On exception or unknown engine duration, falls back to UI state `PositionTicks` / `DurationTicks` if `DurationTicks > 0`; otherwise returns `null` (no percentage can be preserved).

4. **Open new item in ViewModel** — `OpenInternalAsync` (`PlayerViewModels.cs:815-944`):
   - Guards `_isOpening`, sets `IsAdvancing = true`, `_isOpening = true`, records `_openStatusEpoch = _engine.Epoch`, clears error, sets `IsLoading = true`, `IsPlaying = false`, `IsPaused = false`, `PositionTicks = 0` (`:819-831`).
   - Fetches full item metadata `api.GetItemWithFieldsAsync(item.Id)` (`:835-856`), handling `UnauthorizedException`, cancellation, and other errors.
   - Sets `_item = full`, clears `_nextAdjacent`/`_previousAdjacent`, preserves `_queue` when `preserveQueue` is true, sets `DurationTicks = full.RunTimeTicks ?? 0`, loads chapters (`:858-888`).
   - Calls `_router.SetActive(_engine)`; when on `AppPage.VideoPlayer`, sets `IsFullscreen = true` and `_main.SetPlayerImmersive(true)` (`:890-895`).
   - Calls `_playback.StartWithOptionsAsync(full, startFraction.HasValue ? 0 : null, null, null, null, forceTranscode, startFraction: startFraction)` (`:897-899`) via `AppPlaybackFacade.StartWithOptionsAsync` (`AppPlaybackFacade.cs:52-59`, which calls `EnsureBound()` first).
   - On failure sets `MediaUnavailable` error, recomputes queue/adjacency, returns (`:900-911`).
   - On success populates source/chapter/volume info, sets `IsLoading = false`, `IsPaused = false`, `IsPlaying = true`, resolves queue (only if `!preserveQueue`), and refreshes adjacent state (`:913-928`).
   - `finally` unconditionally sets `_isOpening = false`, `IsAdvancing = false`, `IsLoading = false` (`:935-943`).

5. **Old player disposal & Emby stop** — `PlaybackManager.StartWithOptionsAsync` (`PlaybackManager.cs:124-237`):
   - If `_engine is null || !ShouldUseInternalEngine(item)`, immediately delegates to `StartExternalAsync` and ignores `startFraction` (`:136-138`). `ShouldUseInternalEngine` (`:392-398`) uses the internal engine for audio, and for video when `Playback.UseInternalVideoPlayer` is true (default, `Settings.cs:395`).
   - Acquires `_lifecycleGate` (`SemaphoreSlim(1,1)`, `:35`, `:142`) so rapid switches are serialized in order and never open two media concurrently.
   - `_acceptEngineStatus = false` (`:145`) prevents stale engine status from reaching the new Emby session.
   - `StopCoreAsync(ct, flushReports: false)` (`:146`, implementation `:708-763`): captures final position from `Session.PositionTicks` and `engine.Snapshot().PositionTicks`, calls `Session.StopAsync(position, false, ct, flushReports: false)` which durably queues `/Sessions/Playing/Stopped` (with `position` if `RememberPosition`, else `0`, `PlaybackSessionManager.cs:421-436`) and triggers a **background** flush rather than awaiting HTTP (`:498-525`), then calls `engine.StopAsync(ct)` (LibVlcEngine `StopCore`, `LibVlcEngine.cs:223-249`: `Player.Stop()` + `_media.Dispose()` under `_nativeLock`), clears `_externalPlayer`, `_source`, `_item` and external queues. No synchronous network flush occurs during a switch.

6. **Resolve new Emby source** — `PlaybackManager.cs:150-174`:
   - `hasStartFraction = startFraction.HasValue`; `fraction = NormalizeFraction(startFraction!.Value)`; `resume = hasStartFraction ? 0 : startTicks ?? ResumeTicks(item)` (`ResumeTicks` at `:686-687`: `item.UserData?.PlaybackPositionTicks ?? 0` when `ResumePlayback` is true, else `0`).
   - `_sourceResolver.ResolveAsync(...)` (`MediaSourceResolver.cs:174-191`) negotiates PlaybackInfo, sets `PlaySessionId` from the server response (else `null`), and `RunTimeTicks = source.RunTimeTicks ?? full.RunTimeTicks ?? 0`. Failure emits `Message` and returns `false`.
   - Stores `_pendingAudio`/`_pendingSubtitle`, sets `_source`, applies `DefaultVolume` through `engine.SetVolumeAsync`.

7. **Percentage target and new media initialization** — `PlaybackManager.cs:176-209`:
   - **Fast path (LibVLC normal case):** `LibVlcEngine.SupportsInitialPosition => true` (`LibVlcEngine.cs:50`, forwarded by `PlaybackEngineRouter.cs:16`). When `hasStartFraction && fraction > 0 && engine.SupportsInitialPosition && source.RunTimeTicks > 0`:
     `target = ClampSeekTarget(CalculateTargetTicks(fraction, source.RunTimeTicks), source.RunTimeTicks)`; if `target > 0`, `playStartTicks = target` and `appliedInitialPosition = true` (`:181-191`).
   - `engine.PlayAsync(source, playStartTicks, ct)` (`:193`) → `LibVlcEngine.PlayAsync` runs `PlayCore` on `Task.Run` with `CancellationToken.None` (`LibVlcEngine.cs:90-91`). `PlayCore` (`:93-188`) acquires `_nativeLock`, calls `BeginSwitch()` (suppresses events, increments `_epoch`, clears pump flags), stops any remaining `VLCState`, disposes old `_media`, creates `new Media(_libVlc, source.Url, FromType.FromLocation)`, adds `:start-time=<seconds:F3>` when `startTicks > 0` (`:127-128` — `TicksPerMillisecond = 10_000`, so ticks / 10_000 / 1000d = seconds), adds HTTP header/subtitle options, calls `Player.Play(media)`, and in `finally` calls `EndSwitch(queueStatus: started, resumeEvents: true, queueUi: true)` which increments `_epoch`, re-enables events, and queues a forced status pump.
   - `_acceptEngineStatus = true` (`:202`). `sessionStartTicks = playStartTicks` (`:204`).
   - **Fallback seek path:** if `hasStartFraction && fraction > 0 && !appliedInitialPosition` (`:205-209`), `seekedPosition = await SeekToFractionWhenReadyAsync(engine, fraction, ct)`; if `> 0`, `sessionStartTicks = seekedPosition`.

8. **Player readiness, seeking, and seek confirmation** — `PlaybackManager.SeekToFractionWhenReadyAsync` (`:245-357`), used only on the fallback path:
   - `PercentageSeekTimeout = 3 s` (`:18`), polls `engine.Snapshot()` every `100 ms` (`:304`).
   - Aborts (returns `0`) on `Failed`/`Completed`, on `Stopped` once `sawMediaStarting` or after `1200 ms` startup grace (`:270-278`), on `Playing && !CanSeek` (non-seekable, `:287-291`), or on `DurationTicks <= 0` in `Playing`/`Paused` for longer than `UnknownDurationGrace = 1 s` (`:19`, `:293-302`).
   - Breaks when `snapshot.DurationTicks > 0 && snapshot.CanSeek` (`:285`); returns `0` if still unknown/non-seekable at deadline (`:307-316`).
   - `target = ClampSeekTarget(CalculateTargetTicks(fraction, snapshot.DurationTicks), snapshot.DurationTicks)`; returns `0` if `target <= 0` (`:318-321`).
   - `accepted = await engine.TrySeekAsync(target, ct)` (`:326`); exceptions or `false` → warning and `0` (`:328-339`). `LibVlcEngine.TrySeekAsync` (`LibVlcEngine.cs:261-283`) runs off-thread under `_nativeLock`, checks `Player.IsSeekable`, assigns `Player.Time = Math.Max(0, ticks) / 10_000` (ms), queues a forced status event, and returns `true` immediately.
   - `ConfirmSeekReachedAsync` (`PlaybackManager.cs:363-386`) polls `engine.Snapshot()` for up to `1800 ms` at `75 ms` intervals with tolerance `max(1.5 s, durationTicks / 200)`; returns `lastObserved` (never the unconfirmed requested target) or `0` if nothing observed. `SeekToFractionWhenReadyAsync` logs "Preserved playback position at {fraction:P0}" and returns `reached` (`:344-356`).

9. **Playback startup and Emby session management** — `PlaybackManager.cs:215-219` → `PlaybackSessionManager.StartAsync` (`:76-144`):
   - Stops any remaining session (`HasSession` → `StopAsync`), acquires `_gate`, sets `_lastState = Opening`, `_playSessionId = source.PlaySessionId ?? Guid.NewGuid().ToString("N")`, `RunTimeTicks = source.RunTimeTicks`, `_lastReportedPositionTicks = startTicks`.
   - Builds `PlaybackStartInfo` with `PositionTicks = startTicks`, `RunTimeTicks`, `PlaySessionId`, `PlayMethod`, `CanSeek`, `VolumeLevel`, `IsMuted`, `IsPaused = false`, and default audio/subtitle indices (`:112-126`).
   - Enqueues `PlaybackReportKind.Start` into the durable SQLite outbox (`_queue.EnqueueAsync`, `:128-130`) and calls `DeliverReportAsync(report, queuedSuccess, flushReports: false, ct)` (`:143`), which calls `QueueBackgroundFlush()` rather than awaiting HTTP (`:438-471`). `Raise(PlaybackStateKind.Playing, startTicks)` fires at `:140`.
   - Back in `PlaybackManager`, `ApplyPendingTracks()` (`:218`, `:403-410`) applies any remote-requested audio/subtitle tracks (fire-and-forget), then returns `true`. In the normal `SupportsInitialPosition` path, the Emby `/Sessions/Playing` Start report carries the `:start-time`-derived `sessionStartTicks`, and no runtime seek or 3 s wait occurs.

10. **Ongoing status / progress reporting** — `LibVlcEngine` native callbacks (`OnTimeChanged`, `OnLengthChanged`, `OnPlaying`, etc., `LibVlcEngine.cs:445-462`) never call LibVLC; they schedule `PumpStatusLoopAsync` (`:516-559`) which emits:
    - `UiStatusChanged` (unthrottled) → `VideoPlayerViewModel.OnStatus` (`PlayerViewModels.cs:1145-1182`), filtered by `EngineEpoch > _openStatusEpoch` while `_isOpening`, updating `PositionTicks`, `DurationTicks`, `IsPlaying`, `IsPaused`, `CanSeek`, volume/mute and chapter tracking via `RunOnUi`.
    - `StatusChanged` (throttled to 2 s or forced) → `PlaybackManager.OnEngineStatusChanged` (`:849-853`, gated by `_acceptEngineStatus`) → fire-and-forget `Session.PushStatusAsync(status)` (`PlaybackSessionManager.cs:151-193`), which queues `/Sessions/Playing/Progress` when `SyncProgress` is true, throttled by `ProgressIntervalSeconds` (minimum 2 s), `MinimumProgressDeltaTicks = 5 s` (`:13`), and suppressed while paused for non-forced time updates (`:347-419`). `PollAsync` (`:324-345`) is used only when a `statusProvider` is supplied (external-player path); internal playback passes `null`.
    - Failed report deliveries remain in the SQLite outbox and are retried by `RetryLoopAsync` every 3 s with exponential backoff up to 60 s (`:739-761`); `FlushPendingReportsAsync` (`:612-697`) guards against stale cross-client positions (`:713-721`) and profile/server context changes (`:699-711`).

### Sequence diagram

```mermaid
sequenceDiagram
    autonumber
    actor User
    participant View as VideoPlayerView (XAML/.cs)
    participant VM as VideoPlayerViewModel
    participant Nav as PlaybackQueueNavigator / Api
    participant Facade as AppPlaybackFacade
    participant PM as PlaybackManager
    participant SM as PlaybackSessionManager
    participant VLC as LibVlcEngine (via PlaybackEngineRouter)
    participant Emby as Emby Server

    User->>View: edge click / wheel / Ctrl+Left|Right / remote
    View->>VM: PreviousVideoCommand / NextVideoCommand (or GoPrevious/NextVideoAsync)
    VM->>VM: guard _isAdvancing || _isOpening || _item==null; IsAdvancing=true
    VM->>Nav: FindAdjacentAsync(delta) (cached queue / lazy series-folder lookup)
    Nav-->>VM: target BaseItemDto
    alt Playback.TimelineSync == true
        VM->>VLC: Snapshot() (Player.Time, Player.Length → ticks)
        VLC-->>VM: PositionTicks, DurationTicks
        VM->>VM: fraction = CaptureFraction(pos, dur) (fallback to UI ticks)
    else TimelineSync == false
        VM->>VM: fraction = null
    end
    VM->>Facade: OpenInternalAsync → StartWithOptionsAsync(full, startTicks: 0|null, startFraction: fraction)
    Facade->>PM: StartWithOptionsAsync(..., startFraction)
    PM->>PM: await _lifecycleGate; _acceptEngineStatus=false
    PM->>VLC: Snapshot() for final position
    PM->>SM: StopAsync(position, flushReports:false)
    SM->>Emby: queue POST /Sessions/Playing/Stopped (background flush)
    PM->>VLC: StopAsync() → Player.Stop(); dispose old Media
    PM->>Nav: MediaSourceResolver.ResolveAsync (PlaybackInfo, PlaySessionId, RunTimeTicks)
    Nav-->>PM: PlaybackSource
    alt fraction != null AND SupportsInitialPosition AND source.RunTimeTicks > 0
        PM->>PM: target = Clamp(CalculateTargetTicks(fraction, source.RunTimeTicks)); playStartTicks=target
    else fraction != null AND fallback engine
        PM->>PM: playStartTicks = resume
    else fraction == null
        PM->>PM: playStartTicks = startTicks ?? ResumeTicks(item)
    end
    PM->>VLC: PlayAsync(source, playStartTicks)
    VLC->>VLC: BeginSwitch (suppress events, epoch++); stop/dispose; new Media + :start-time; Player.Play; EndSwitch
    PM->>PM: _acceptEngineStatus=true
    opt fallback seek path (no initial position support)
        PM->>VLC: poll Snapshot() up to 3s (100ms) until Duration>0 && CanSeek
        PM->>VLC: TrySeekAsync(target) → Player.Time = ticks/10_000 ms
        PM->>VLC: ConfirmSeekReachedAsync poll up to 1.8s (75ms) → reached
    end
    PM->>SM: StartAsync(item, source, sessionStartTicks, flushReports:false)
    SM->>Emby: queue POST /Sessions/Playing with PositionTicks=sessionStartTicks (background flush)
    PM-->>VM: true
    VM->>VM: IsLoading=false; IsPlaying=true; UpdateAdjacentStateAsync(); IsAdvancing=false
    VLC-->>VM: UiStatusChanged (epoch-filtered) → PositionTicks / DurationTicks
    VLC-->>PM: StatusChanged (2s) → SM.PushStatusAsync → /Sessions/Playing/Progress
```

---

## 4. Synchronization formula, units and seek timing [CONFIRMED]

### Time units
- All Core arithmetic uses **.NET ticks**: `1 tick = 100 ns`, `10,000,000 ticks = 1 second` (`PlaybackPositionSync.OneSecondTicks = 10_000_000`, `PlaybackManager.cs` minimum-delta and timeout values also in ticks).
- `LibVLCSharp` `Player.Time` and `Player.Length` are **milliseconds (long)**. Conversion: `ticks = ms * 10_000` (`LibVlcEngine.cs:21, 372-373`), `ms = ticks / 10_000` (`:128` for `:start-time` seconds with `F3`, `:272` for `Player.Time`).
- Emby `PositionTicks` / `RunTimeTicks` fields are **ticks**; `PlaybackSessionManager` reports ticks directly (`ToStartInfo`, `ToProgressInfo`, `ToStopInfo`, `:558-604`).
- UI preview formatting uses `TimeSpan.FromTicks(...).ToString(@"hh\:mm\:ss")` (`PlayerViewModels.cs:467-468`).

### Exact formula (`PlaybackPositionSync.cs:10-57`)
```
fraction = CaptureFraction(positionTicks, durationTicks)
         = 0                        if durationTicks <= 0 or positionTicks <= 0
         = 1                        if positionTicks >= durationTicks
         = clamp(positionTicks / durationTicks, 0, 1)   otherwise

fraction = NormalizeFraction(f)     = 0 if NaN/Infinity, else clamp(f, 0, 1)

targetTicks = CalculateTargetTicks(fraction, newDurationTicks)
            = 0                     if newDurationTicks <= 0
            = round(NormalizeFraction(fraction) * newDurationTicks)

ClampSeekTarget(target, duration)   = 0                       if duration <= 0 or target <= 0
    margin   = min(1 second, duration / 10)
    maximum  = max(0, duration - margin)
    result   = clamp(target, 0, maximum)

CalculateSeekTarget(pos, oldDur, newDur)
            = 0                     if oldDur <= 0 or newDur <= 0
            = ClampSeekTarget(CalculateTargetTicks(CaptureFraction(pos, oldDur), newDur), newDur)
```
The `margin` prevents a carried-over 100% fraction from seeking to the exact end and firing a false completion.

**Worked cases present in test source (`PlaybackSyncTests.cs:176-224`, `PlaybackNavigationTests.cs:417-476`):**
| Case | Result |
|---|---|
| 30 min @ 15 min → 10 min | fraction 0.5 → 5 min |
| 10 min @ 2 min → 30 min (Previous) | fraction 0.2 → 6 min |
| 20 min @ 5 min → 40 min | fraction 0.25 → 10 min |
| 10 min @ 8 min → 20 min | fraction 0.8 → 16 min |
| 100% of 10 s | clamped to 9 s (`10 s - 1 s`) |
| Either duration ≤ 0 / NaN / ∞ fraction | 0 |

**Two concrete durations:** In the normal LibVLC path, the target is computed from `source.RunTimeTicks` (server `MediaSourceInfo.RunTimeTicks` or `BaseItemDto.RunTimeTicks`, `MediaSourceResolver.cs:185`) and applied at open via `:start-time`. In the fallback readiness path, the target is computed from the **actual engine-reported** `snapshot.DurationTicks`. Live previews (`NextTargetTicks`/`PreviousTargetTicks`, `PlayerViewModels.cs:451-465`) use the adjacent item's metadata `RunTimeTicks`.

### Seek timing
| Path | When the position is computed | When it is applied | When Emby Start is queued |
|---|---|---|---|
| Fast / normal (`SupportsInitialPosition`, `source.RunTimeTicks > 0`, `fraction > 0`) | Before `PlayAsync` | Native `:start-time` in `Media` options, at `Player.Play()` (no runtime seek) | Immediately after `PlayAsync` succeeds, with `sessionStartTicks = playStartTicks` |
| Fallback (`!SupportsInitialPosition` or missing metadata runtime) | After readiness poll succeeds | `TrySeekAsync(target)` → `Player.Time = target / 10_000` ms | After `ConfirmSeekReachedAsync` (up to 1.8 s additional), with `sessionStartTicks = reached` or `0` |
| Sync disabled (`fraction == null`) or `fraction == 0` | N/A | Normal `resume` / `:start-time` if any | Immediately after `PlayAsync`, with `playStartTicks = resume` |

Readiness poll budget: `PercentageSeekTimeout = 3 s`, `UnknownDurationGrace = 1 s`, transient `Stopped` grace `1200 ms`, poll interval `100 ms` (`PlaybackManager.cs:18-19, 245-305`). Seek confirmation: `1800 ms` deadline, `75 ms` interval, tolerance `max(1.5 s, duration/200)` (`:363-386`).

---

## 5. Behavior when Timeline Sync is disabled [CONFIRMED]

- `IsTimelineSyncEnabled == false` → `NavigateAdjacentAsync` sets `fraction = null` (`PlayerViewModels.cs:1522`); `PlayFromFilteredQueueAsync` likewise (`:604`).
- `OpenInternalAsync` passes `startTicks: null` (because `startFraction.HasValue` is false, `:898`).
- `PlaybackManager.StartWithOptionsAsync` sets `resume = startTicks ?? ResumeTicks(item)` (`:152`), i.e. `item.UserData?.PlaybackPositionTicks ?? 0` if `ResumePlayback` is true (default), else `0` (`:686-687`). `playStartTicks = resume`; no percentage calculation, no readiness poll, no runtime seek.
- UI: `TimelineSyncHelperText` becomes `"Next/Previous start at normal start or resume position"` (`:449`); `NextVideoStartText` / `PreviousVideoStartText` return `"Next starts normally"` / `"Previous starts normally"` (`:476, 489`), and the preview box is hidden via `BoolToVis` (`VideoPlayerView.xaml:718`).
- Toggle state is persisted through `SettingsManager.Save()`; `Program.cs:598, 623-624, 854-867` includes persistence and source-shape checks.
- Stop position reported to Emby is separately controlled by `Playback.RememberPosition` (`PlaybackSessionManager.cs:425, 801`).
- **Scope limitation:** The legacy external-player path (`StartExternalAsync` / `GoAdjacentAsync`, `PlaybackManager.cs:412-581, 646-663`) has no `startFraction` parameter and always uses `startTicks ?? ResumeTicks(item)`; `StartWithOptionsAsync` ignores `startFraction` when `!ShouldUseInternalEngine(item)` (`:136-138`). Timeline Sync is therefore effective only for the internal LibVLC engine and `VideoPlayerViewModel` navigation.

---

## 6. Cancellation, error handling and race protection [CONFIRMED]

- **Serialization:** `PlaybackManager._lifecycleGate` (`SemaphoreSlim(1,1)`, `:35`, `:142`, `:691`) serializes all lifecycle changes; `_acceptEngineStatus` (`volatile bool`, `:36`, `:145`, `:202`, `:223`, `:228`, `:851`) blocks stale engine status; `PlaybackSessionManager._gate` and `_flushGate` serialize session state and report delivery.
- **Engine event isolation:** `LibVlcEngine.BeginSwitch`/`EndSwitch` (`LibVlcEngine.cs:416-441`) increment `_epoch` and suppress callbacks during switches; after `StopCore`, events remain suppressed until the next `PlayAsync`. `Snapshot()` carries `EngineEpoch`; `VideoPlayerViewModel.OnStatus` drops old-epoch snapshots while `_isOpening` (`PlayerViewModels.cs:1150-1151`); `_openStatusEpoch` is captured before starting the new open (`:825`).
- **Cancellation:** `ct` flows from VM → facade → `PlaybackManager` → `StopCoreAsync`, `ResolveAsync`, `engine.PlayAsync`, `Session.StartAsync`, and the readiness/confirm loops (`ct.ThrowIfCancellationRequested()` at `:256, 371`). `OperationCanceledException` when `ct.IsCancellationRequested` in `StartWithOptionsAsync` clears `_acceptEngineStatus` and returns `false` (`:221-225`). `LibVlcEngine.PlayCore` checks `ct` at entry and before `Player.Play` (`:96-97, 158-163`), but `PlayAsync`/`StopAsync`/`TrySeekAsync` wrap work in `Task.Run(..., CancellationToken.None)` so cancellation is cooperative, not forced Task cancellation.
- **Errors:** `StartWithOptionsAsync` catches general exceptions, logs, sets `_acceptEngineStatus = false`, and raises `Message` (`:226-232`). `OpenInternalAsync` catches `UnauthorizedException`, `OperationCanceledException`, and general exceptions, converting them via `PlaybackErrorClassifier` (`:839-855, 930-934`) and always clearing loading/opening/advancing flags in `finally` (`:935-943`). Seek failures (unknown duration, non-seekable, rejected seek, exception, no confirmed position) log a warning/info and fall back to position `0` (`:258-356`). Delivery failures are retained in the SQLite outbox with bounded retries (`:612-697, 739-761`).
- **No deadlocks from callbacks:** LibVLC event handlers only call `QueueStatusEvent` → `Task.Run(PumpStatusLoopAsync)`; native calls run under `_nativeLock` off the UI thread (`LibVlcEngine.cs:11-18, 445-559`).

---

## 7. Identified risks and potential issues [RISK / UNKNOWN]

| # | Risk | Evidence / detail |
|---|---|---|
| R1 | `ConfirmSeekReachedAsync` can report an unconfirmed position | `PlaybackManager.cs:368-385` returns `lastObserved` whenever `> 0`, even if never within tolerance of `target`. If LibVLC reports a small early position while a seek stalls/clamps, that position is passed to `Session.StartAsync`, not necessarily the target. **[RISK]** |
| R2 | Metadata runtime vs actual stream duration mismatch | Fast path computes `fraction × source.RunTimeTicks` (`:184`), while `LibVlcEngine` uses `:start-time` on the actual media. If server metadata `RunTimeTicks` differs from the real stream (explicitly noted for Demo Mode in `Development Timeline.md:1020`), the effective percentage differs. Preview text has the same dependency (`PlayerViewModels.cs:451-465`). **[RISK]** |
| R3 | `TrySeekAsync` returns `true` before the engine confirms | `LibVlcEngine.cs:261-283` returns immediately after assigning `Player.Time`; R1 mitigates but does not eliminate asynchronous LibVLC clamping. **[RISK]** |
| R4 | Fraction capture fallback may be stale | `CaptureCurrentProgressFraction` falls back to UI `PositionTicks`/`DurationTicks` updated asynchronously via `RunOnUi` (`PlayerViewModels.cs:1532-1546, 1152-1181`). If `_engine.Snapshot()` throws or reports duration 0, the captured fraction may lag the true position. **[RISK]** |
| R5 | Rapid queued navigation is serialized, not coalesced | `_lifecycleGate` prevents overlapping opens (good), and `IsAdvancing` disables commands, but queued requests from repeated wheel/notch events still execute sequentially once each; no cancellation of superseded switches. **[RISK]** |
| R6 | `IsAdvancing` ownership is split | `NavigateAdjacentAsync` sets/resets `IsAdvancing` (`PlayerViewModels.cs:1512, 1525`) and `OpenInternalAsync` also sets/resets it (`:820, 938`) plus `PlayFromFilteredQueueAsync` (`:601, 607`). No observed failure, but overlapping `finally` blocks could clear the flag while another path is active. **[RISK]** |
| R7 | Fire-and-forget reporting | `PlaybackManager.OnEngineStatusChanged` uses `_ = Session.PushStatusAsync(status)` (`:852`) and `ApplyPendingTracks` discards task results (`:406-407`); failures are logged/handled internally where possible, but task faults are not awaited by the UI. **[RISK]** |
| R8 | External-player path does not sync percentage | `StartWithOptionsAsync` branches before `startFraction` handling when `_engine is null || !ShouldUseInternalEngine(item)`, and `GoAdjacentAsync` passes `null` (`:136-138, 646-663`). **[CONFIRMED limitation]** |
| R9 | Live-server / manual UI verification absent | No live Emby server session reports, real `:start-time` keyframe precision measurements, or manual visual checks of switching, fullscreen letterboxing, and edge/hover alignment were performed in this audit. `Development Timeline.md:1437-1443` also lists manual UI verification and full-suite blocks as outstanding. **[UNKNOWN]** |

---

## 8. Fullscreen video-surface sizing and layout [CONFIRMED]

- **Stage hierarchy:** `VideoPlayerView.xaml:398-406`: `PlayerRoot` (`Grid`, `Background="#FF05070B"`, `ClipToBounds="True"`) → `VideoFrame` (`Grid`, `Stretch`, `Margin="0"`) → `vlc:VideoView x:Name="VideoSurface"` (`Stretch`, `Margin="0"`, `MediaPlayer="{Binding MediaPlayer, Mode=OneWay}"`) → `OverlayRoot` (`Grid` inside `VideoView.Content`, `Background="#01000000"`).
  All overlays live inside `VideoView.Content` so LibVLCSharp renders them in its transparent WPF foreground above the native video surface.
- **Resize behavior:** `OnPlayerSizeChanged` → `UpdateFrameLayout()` (`VideoPlayerView.xaml.cs:163-182`) resets `Width`/`Height` to `double.NaN`, `HorizontalAlignment`/`VerticalAlignment` to `Stretch`, and `Margin` to `0` for both `VideoFrame` and `VideoSurface`. There is **no** fixed 16:9 frame, halo, rounded corner mask, or frame border; the video fills the entire player view, and LibVLC preserves the media's own aspect ratio (letterboxing/pillarboxing as needed).
- **Window/fullscreen state:** `MainWindow` is borderless (`WindowStyle = WindowStyle.None`, `MinWidth=960`, `MinHeight=600`, `MainWindow.xaml.cs:15-21`), maximized by default via `General.Window.IsMaximized` and re-enforced in `OnStateChanged` (`:74-83`); `MonitorService.MoveToMonitor` handles preferred monitor (`:60-61`). `VideoPlayerViewModel.IsFullscreen` (`PlayerViewModels.cs:725-735`) calls `_main.SetPlayerImmersive(value)`, which hides the sidebar and page header (`AppViewModels.cs:214-230`); `OpenInternalAsync` sets `IsFullscreen = true` when the current page is `VideoPlayer` (`PlayerViewModels.cs:891-895`). Toggle paths: `FullscreenCommand`, `F` key, `Escape`, double-click on the video (`VideoPlayerView.xaml.cs:512-519, 873-875`).
- **Overlay layout and auto-hide:** top scrim + 42 px circular Back button (`VideoPlayerView.xaml:409-425`); invisible centered 228 px-tall left/right `EdgeNavZones` (`:473-493`); bottom `ControlsPanel` and right-side 390 px `SettingsPanel` (`:508+`, `:653+`). Code-behind auto-hide uses a 2.6 s `DispatcherTimer`, 160 ms fade-in / 240 ms fade-out, with `_chromeVersion` guard, suspended when paused, loading, error, seeking, volume dragging, or a menu/panel is open (`VideoPlayerView.xaml.cs:15, 414-484`).
- **PiP:** entering PiP detaches `VideoSurface.MediaPlayer` and exiting reattaches `_vm.MediaPlayer` (`VideoPlayerView.xaml.cs:99-111, 393-410`); the same `VideoPlayerViewModel` and `MediaPlayer` are shared with `PictureInPictureWindow`.

---

## 9. Test evidence (attributed, not re-run) [TEST-RECORDED]

- **Test sources inspected:** `tests/EmbyLauncher.Tests/PlaybackSyncTests.cs` (math cases at `:176-224`; `PlaybackManager` + local stub server cases at `:282-450`; opt-in `EMBY_TEST_REAL_LIBVLC_SYNC=1` 60 s ↔ 20 s real LibVLC 50% checks at `:37-130`), `tests/EmbyLauncher.Tests/PlaybackNavigationTests.cs:417-476` (repeated 4-video forward/back and 200-step randomized mixed-duration sequence), `tests/EmbyLauncher.Tests/Program.cs:83-115, 854-867, 3610-3611`.
- **Recorded results in `Development Timeline.md` (entry 2026-12-25, lines 1412-1442):** `EMBY_TEST_PERSISTENCE_ONLY=1` **71 passed, 0 failed**; with `EMBY_TEST_REAL_LIBVLC_SYNC=1` **75 passed, 0 failed**; `EMBY_TEST_PLAYBACK_NAV_ONLY=1` **31 passed, 0 failed**; `EMBY_TEST_STORAGE_ONLY=1` **45 passed, 0 failed**; Debug build succeeded with 0 errors; manual UI verification pending. Earlier `VIDEO_PLAYER_AUDIT_REPORT.md` §6.4 records 410 passed / 414 with real LibVLC sync.
- **This audit did not execute the test suite**, so these are historical records of the current code's test coverage, not freshly verified results. The full default suite was previously reported as blocked by unrelated tests (`Development Timeline.md:1425-1426`).

---

## 10. Android / Kotlin port guide (based only on the desktop behavior above)

This section is a platform-neutral translation of the **verified desktop algorithm**; it assumes nothing about any Android project's existing architecture.

### Recommended playback sequence

1. Maintain an ordered, non-wrapping queue for the current playback context (caller-supplied order preserved; episodes from series, otherwise originating folder; deterministic sorting; no wrap-around). Allow an active filter to narrow the queue without reordering it.
2. Disable concurrent switching with an atomic "advancing/opening" flag (and expose it to the UI to disable controls). Resolve the adjacent item **first**, then capture the current fraction immediately before switching.
3. If Timeline Sync is enabled, capture `fraction = clamp(currentPosition / currentDuration, 0, 1)` from the **actual player** (`currentPosition`, `duration`/`contentDuration`), not from a UI-cached value; if duration is unknown or ≤ 0, treat the fraction as unavailable (`null`).
4. Stop/dispose the old player and send the final stop report with the last observed position (respecting the "remember position" preference), using a durable/retryable queue so HTTP latency never stalls the switch. Do not await a synchronous network flush.
5. Resolve the new item's PlaybackInfo / playable URL / media source and server `PlaySessionId`; get `newDuration` from the source metadata.
6. Compute `target = clamp(round(fraction * newDuration), 0, max(0, newDuration - min(1_000_000L.us, newDuration / 10)))` using a **single consistent unit** (prefer microseconds or milliseconds throughout; convert to Emby ticks = `ms * 10_000` at the API boundary).
7. If the player supports a start position at open (e.g. Media3 `MediaItem.Builder().setClipStartPositionMs(targetMs)` or an equivalent player option), open directly at `target` — no wait for readiness.
8. Otherwise open at 0, wait up to ~3 s (polling every ~100 ms) for `duration > 0 && isSeekable`, aborting early on unknown duration (~1 s grace), non-seekable media, or error/ended state. Compute the target from the **player's real duration**, call `seekTo(target)`, then poll `currentPosition` up to ~1.8 s (every ~75 ms, tolerance `max(1.5 s, duration/200)`) and use only an actually observed position for the session report — never the unconfirmed requested target.
9. Start the Emby session (`POST /Sessions/Playing`) with `PositionTicks` equal to the applied/confirmed position and the server `PlaySessionId`; enqueue/deliver asynchronously. Then drive periodic progress (`POST /Sessions/Playing/Progress`, throttled ~2–5 s, suppressed while paused) and final stop (`POST /Sessions/Playing/Stopped`) from player state changes.
10. When Timeline Sync is disabled, pass no fraction: use the item's resume position (`UserData.PlaybackPositionTicks` if resume is enabled, else 0). Keep chapter seeking completely independent of Timeline Sync.
11. Guard all async stages with cancellation, keep player callbacks off the main thread for native calls, and tag status events with a monotonically increasing epoch/generation id so stale events from the previous item are discarded.

### Concise Kotlin pseudocode

```kotlin
// Units: positions/durations in milliseconds; Emby ticks = ms * 10_000L.
private const val ONE_SECOND_MS = 1_000L
private const val READINESS_TIMEOUT_MS = 3_000L
private const val SEEK_CONFIRM_TIMEOUT_MS = 1_800L

data class SyncTarget(val fraction: Double?, val startPositionMs: Long)

object TimelineSyncMath {
    fun captureFraction(positionMs: Long, durationMs: Long): Double? =
        if (durationMs <= 0 || positionMs <= 0) null
        else (positionMs.toDouble() / durationMs).coerceIn(0.0, 1.0)

    fun normalize(fraction: Double): Double =
        if (fraction.isNaN() || fraction.isInfinite()) 0.0 else fraction.coerceIn(0.0, 1.0)

    fun targetMs(fraction: Double, newDurationMs: Long): Long {
        if (newDurationMs <= 0) return 0L
        val margin = minOf(ONE_SECOND_MS, newDurationMs / 10)
        val maximum = (newDurationMs - margin).coerceAtLeast(0L)
        return (normalize(fraction) * newDurationMs).roundToLong().coerceIn(0L, maximum)
    }
}

suspend fun navigateAdjacent(delta: Int, timelineSyncEnabled: Boolean) {
    if (advancing || opening) return
    advancing = true
    try {
        val target = queueNavigator.findAdjacent(currentItemId, delta) ?: return
        // Capture AFTER neighbour resolution, immediately before disposal.
        val fraction = if (timelineSyncEnabled)
            TimelineSyncMath.captureFraction(player.currentPosition, player.duration)
                ?: TimelineSyncMath.captureFraction(uiPositionMs, uiDurationMs)
        else null

        // 1. Stop old player + queue final stop report (no synchronous HTTP wait).
        val finalPosMs = player.currentPosition
        sessionManager.queueStop(finalPosMs * 10_000L)
        player.stop()
        oldMedia.release()

        // 2. Resolve Emby PlaybackInfo, PlaySessionId, metadata duration.
        val source = mediaSourceResolver.resolve(target)
        val resumeMs = if (resumeEnabled) (target.userData?.playbackPositionTicks ?: 0L) / 10_000L else 0L

        // 3. Preferred: initial-position fast path (equivalent to LibVLC :start-time).
        val initialTargetMs = fraction?.let { TimelineSyncMath.targetMs(it, source.runtimeMs) } ?: 0L
        val startMs = if (fraction != null && initialTargetMs > 0L) initialTargetMs else resumeMs
        val appliedStartMs = openPlayer(source, startMs) // e.g. MediaItem.setClipStartPositionMs

        // 4. Fallback only if the player could not start at an initial position.
        var sessionStartMs = appliedStartMs
        if (fraction != null && initialTargetMs > 0L && !player.supportsInitialPosition) {
            sessionStartMs = seekWhenReadyAndConfirm(fraction, READINESS_TIMEOUT_MS, SEEK_CONFIRM_TIMEOUT_MS)
        }

        // 5. Queue Start report asynchronously; never block switching on delivery.
        sessionManager.queueStart(
            itemId = target.id,
            playSessionId = source.playSessionId,
            positionTicks = sessionStartMs * 10_000L
        )
        UpdateAdjacentState()
    } finally {
        advancing = false
    }
}

suspend fun seekWhenReadyAndConfirm(
    fraction: Double, readinessTimeoutMs: Long, confirmTimeoutMs: Long
): Long {
    val ready = waitUntil(readinessTimeoutMs, pollMs = 100) {
        val snap = snapshot()
        when {
            snap.failed || snap.ended -> Abort
            snap.durationMs <= 0 && snap.playing && elapsedSinceStart > 1_000L -> Abort
            snap.playing && !snap.seekable -> Abort
            snap.durationMs > 0 && snap.seekable -> Ready(snap.durationMs)
            else -> KeepWaiting
        }
    } ?: return 0L // unknown duration / non-seekable / stopped -> start at 0

    val target = TimelineSyncMath.targetMs(fraction, ready)
    if (target <= 0L || !player.isSeekable) return 0L
    if (!player.trySeekTo(target)) return 0L

    // Report only a position actually observed by the player, never `target`.
    val toleranceMs = maxOf(1_500L, ready / 200L)
    return pollUntil(confirmTimeoutMs, pollMs = 75) { observed ->
        kotlin.math.abs(observed - target) <= toleranceMs
    } ?: lastObservedPositionMs
}
```

### Actionable Android implementation checklist

- [ ] Persist a boolean equivalent of `Playback.TimelineSync` (default `true`); read it at switch time and update previews/helper text when toggled.
- [ ] Preserve caller-supplied queue order; fall back to series episodes / originating folder; no wrap-around; support filtered-queue selection with the same percentage capture.
- [ ] Add an `advancing`/`opening` guard to disable Previous/Next/wheel/shortcut input during a switch; resolve the neighbour **before** capturing the fraction.
- [ ] Capture position/duration from the real player in one unit; return `null` when duration is ≤ 0; avoid stale UI-cached positions.
- [ ] Implement `captureFraction`, `normalize`, `target`, and `clamp` with the `min(1 s, duration/10)` end guard; add unit tests for 30@15→10, 10@2→30, 20@5→40, 10@8→20, 100% clamp, zero/NaN/Inf cases, and repeated mixed-duration round trips.
- [ ] Stop and release the old player; queue the final stop report with the observed position; never block switching on synchronous HTTP delivery.
- [ ] Resolve PlaybackInfo / media source and server `PlaySessionId`; prefer an initial-position option at open when the player supports it.
- [ ] If no initial-position support: bounded readiness poll (3 s / 100 ms), early abort on non-seekable/unknown duration/error/ended, runtime seek clamped to the player's real duration, then bounded confirmation poll (1.8 s / 75 ms) reporting only an observed position.
- [ ] Queue `/Sessions/Playing` with `PositionTicks` = applied/confirmed position × 10,000 and the server `PlaySessionId`; drive throttled progress and final stop reports from a durable outbox with retry and stale-position protection.
- [ ] Disabled mode: pass no fraction and use normal resume (`UserData.PlaybackPositionTicks` when resume is enabled, else 0); keep chapter seeking independent of Timeline Sync.
- [ ] Use coroutine cancellation/Epoch generation IDs so stale callbacks from the previous item cannot update the new session; run native player calls off the UI/main thread.
- [ ] Verify on live server with mixed-duration short videos in both directions, paused switching, disabled toggle, failed/unknown-duration/non-seekable streams, rapid switching, and persisted toggle across restart.
