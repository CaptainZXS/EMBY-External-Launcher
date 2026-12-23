# Video Player Audit Report — Emby External Launcher

**Date:** 2026-12-23
**Scope:** In-app video player (`VideoPlayerView`, `VideoPlayerViewModel`), internal LibVLC engine,
playback services, Emby reporting, Timeline Sync and the Picture-in-Picture window.
**Evidence:** Source inspection + prior runtime observation of the player in Demo Mode
(glass top bar, permanent centre pause circle, large detached bottom panel, edge prev/next
overlays, 24-second local demo clip playing end-to-end via LibVLC) + reference design tokens in
`glassomorphism.md` and `Themes/GlassTheme.xaml`.

---

## 1. Existing architecture

### 1.1 View — `Views/VideoPlayerView.xaml` / `.xaml.cs`
- `vlc:VideoView` hosts LibVLC's native video surface; all overlays live in `VideoView.Content`
  (`OverlayRoot`) so they render above the video in LibVLCSharp's transparent WPF foreground.
- **Top bar** (`TopBar`, lines 20–52): full-width `GlassPanel` (corner 22, bright `#3DFFFFFF`
  frosted gradient, 1 px `#5CFFFFFF` border, 30 px drop shadow) with Back pill, title/subtitle,
  playback-info chip, PiP button, Fullscreen button. Always visible unless the whole chrome hides.
- **Centre play button** (`CenterPlayButton`, lines 86–92): 82×82 `GlassPlayButton` circle bound
  to `ShowCenterPlay` and `TogglePlayCommand`.
- **Edge navigation** (`NavButtonsHost`, lines 96–114): 78×112 `GlassNavEdgeButton` (blur halo,
  green hover glow, scale storyboard) left/right, click handlers `OnPreviousVideoOverlayClick` /
  `OnNextVideoOverlayClick`.
- **Bottom panel** (`ControlsPanel`, lines 117–345): `GlassPanelStrong` card up to 1240 px wide
  with stacked rows: timeline + preview bubble + time text; Next/Previous start preview text;
  transport row (prev chapter, play, Stop pill, next chapter, prev/next video, mute, volume
  slider, volume %, speed `ComboBox`); Timeline Sync + Filter toggles + queue summary; embedded
  folder queue filter panel (`QueueFilterPanel` with search box + `FilteredQueue` list);
  embedded track strip (Audio `ComboBox`, Subtitles `ComboBox`, Chapters `ComboBox`, current
  chapter text); shortcut hint line. Total height exceeds 300 px when filter panel is open.
- Loading card, error overlay and `TransitionVeil` (crossfade during Next/Previous) complete the view.
- **Code-behind**: `DispatcherTimer` 3 s; `ShowChrome` (120 ms opacity 0→1), `HideControlsIfIdle`
  (180 ms fade, version token), `KickHideTimer`, mouse enter/leave, seek/volume drag capture,
  chapter selection sync, keyboard shortcuts (Space/K, arrows, M, F, PageUp/Down, [ ], Esc).
  `OnMouseLeftButtonDown` only focuses/shows chrome; double-click toggles fullscreen.

### 1.2 View model — `ViewModels/PlayerViewModels.cs` (`VideoPlayerViewModel`)
- Owns engine interaction via `AppPlaybackFacade` / `PlaybackManager`, state
  (`IsPlaying`, `IsPaused`, `IsLoading`, `HasError`, `PositionTicks`, `DurationTicks`, `CanSeek`,
  volume, tracks, chapters, queue, adjacent items, PiP state, filter state).
- `ShowCenterPlay => !ShowLoading && !HasError` (line 597): no dependency on playback state.
- `PlayPauseGlyph => !IsPlaying || IsPaused ? "▶" : "⏸"`.
- Queue resolution: `ResolvePlaybackQueueAsync` prefers the originating folder (recursive fallback)
  or the full series episode list for episodes; normalized by `PlaybackQueueNavigator`.
- `NavigateAdjacentAsync(delta)` captures Timeline Sync fraction, finds the neighbour, calls
  `OpenInternalAsync(..., preserveQueue: true, startFraction: fraction)`.
- `OpenInternalAsync` fetches full item, clears/starts engine via `StartWithOptionsAsync`,
  populates tracks/chapters, sets `IsPlaying = true`, resolves queue and adjacent state.
- Engine status arrives via `LibVlcEngine.UiStatusChanged` → `OnStatus` (throttled snapshots).
- `IsTimelineSyncEnabled` persists `Playback.TimelineSync` through `SettingsManager.Save()`;
  `NextVideoStartText` / `PreviousVideoStartText` compute previews from live position.

### 1.3 Internal engine & playback services
- `Services/Internal/LibVlcEngine.cs`: LibVLCSharp `MediaPlayer`; `PlayAsync` opens URL with
  `:start-time` when `startTicks > 0`; `TrySeekAsync` checks `Player.IsSeekable`, assigns
  `Player.Time` and returns `true` immediately; `Snapshot` reads `Player.Time/Length/State`.
- `Core/Services/PlaybackManager.cs`: `StartWithOptionsAsync` stops any current playback, resolves
  the media source, plays at 0 when a `startFraction` is carried (otherwise resume position),
  waits for duration/seekability (`SeekToFractionWhenReadyAsync`, 5 s budget, unknown-duration
  grace, non-seekable/failed seek fallbacks, clamped target) and then starts the Emby session with
  `seekedPosition`; then `ApplyPendingTracks`.
- `Core/Services/PlaybackSessionManager.cs`: queues Start/Progress/Stop reports; `StartAsync` stops
  any existing session first; reports `startTicks` as the initial position.
- `Core/Services/PlaybackPositionSync.cs`: pure math — `CaptureFraction`, `NormalizeFraction`,
  `CalculateTargetTicks`, `ClampSeekTarget` (guard before end), `CalculateSeekTarget`.
- `Views/PictureInPictureWindow.xaml(.cs)` shares the same `VideoPlayerViewModel` and MediaPlayer.
- Settings: `PlaybackPreferences.TimelineSync` defaults to `true` (`Models/Settings.cs`).

---

## 2. Verified problems

### 2.1 Centre play/pause feedback (critical)
1. **Permanent centre icon during playback.** `ShowCenterPlay` is `true` whenever the media is
   loaded without error, regardless of `IsPlaying`/`IsPaused`. The 82 px frosted circle sits over
   the video for the whole playback and never disappears (confirmed visually in Demo Mode).
2. **No play/pause feedback on state change.** Toggling playback (Space, click, dock button) has
   no transient icon animation.
3. **Clicking the video does not toggle playback.** Requirement: clicking the video or pressing
   Space toggles playback. Current single click only focuses and reveals controls; double-click
   toggles fullscreen. There is no accessible play control shown only when paused.

### 2.2 Top information bar
4. **Too prominent.** Full-width bright frosted `GlassPanel` with 22 px corner radius, large
   padding, border, shadow and two text/stack groups; it competes with the video and does not
   feel like a subtle overlay.
5. Always rendered at full opacity until the whole chrome hides; no separation between “immersive
   top bar” and dock.

### 2.3 Bottom playback dock
6. **Detached and oversized.** A floating rounded `GlassPanelStrong` card (max 1240 px) with
   ~300 px of stacked content (timeline, previews, transport, toggles, embedded filter panel,
   embedded track strip, shortcut legend) reads as a separate application panel covering the
   lower third of the video instead of an integrated dock.
7. **Advanced controls are laid out inline**, forcing the dock to stay large: Audio/Subtitles/
   Chapters `ComboBox`es, speed `ComboBox`, queue filter `TextBox` + `ListBox`, Stop pill and
   shortcut legend are all permanently present.
8. No dedicated “advanced/more” popover layer; menus cannot be styled consistently with the
   glass dock, and opening a `ComboBox`/filter text field is not part of a unified auto-hide policy.

### 2.4 Previous / Next edge controls
9. 78×112 buttons with blur halo + drop shadow + scale animation are visually heavy; they do fade
   with the chrome, but their brightness/size competes with the video. Tooltips include the
   Timeline Sync preview (good) but the edge buttons are the only visible sync feedback besides
   the dock text.

### 2.5 Auto-hide and interaction
10. **Flicker risk in show/hide logic.** `OnMouseMove` calls `ShowChrome()` on every move, which
    increments `_chromeVersion` and starts a 120 ms `DoubleAnimation` to opacity 1 even when
    already visible. While a hide fade is running this cancels/restarts animations repeatedly and
    never restarts a stable timer unless `KickHideTimer` runs; the hide `Completed` callback and
    show path can fight. `KickHideTimer` returns without starting when the pointer is over
    controls, and the timer interval is 3 s.
11. **Auto-hide policy is fragmented.** Only `IsFilterPanelOpen` suppresses hiding; embedded
    ComboBox drop-downs, text entry in the queue filter, error/loading states and paused playback
    are handled ad hoc in code-behind. Requirement: one coordinated system (2–3 s, keep visible
    when paused, while a menu is open, or while dragging).
12. Cursor is hidden only after the fade completes; if the user moves the mouse during the fade
    the sequence can still complete and hide chrome unless guards catch it.
13. Paused state hides the centre play control? No: currently the permanent centre button is
    always shown, so the paused state is not distinguished from playing.

### 2.6 Timeline Sync audit findings
**Correct / reusable parts**
- Formula is correct (`PlaybackPositionSync`): `fraction = pos/dur`, `target = fraction × newDur`,
  clamped before the end (`min(1 s, dur/10)` guard); examples 30 min @ 15 → 10 min = 5 min and
  20 min @ 5 → 40 min = 10 min are satisfied by the math.
- Applied for both Next and Previous and for queue-item selection (`PlayFromFilteredQueueAsync`).
- Disabled mode passes `startFraction: null`, so `PlaybackManager` uses normal `startTicks`/
  `ResumeTicks(item)` resume behavior.
- Unknown/zero duration, non-seekable media and rejected seeks are handled in
  `SeekToFractionWhenReadyAsync` (returns 0, session starts at the real position).
- `StartAsync` stops any existing session first; `StartWithOptionsAsync` calls `StopAsync` before
  resolving; `_isAdvancing`/`_isOpening` guards prevent overlapping opens.
- Toggle persists to `Playback.TimelineSync`; preview text recalculates on position changes.

**Verified gaps / risks**
1. **Fraction captured too early.** `NavigateAdjacentAsync` captures the fraction *before*
   `FindAdjacentAsync(delta)`, which can make network calls (series/queue lookup). The value can
   be stale relative to the actual position immediately before switching.
2. **Seek-accepted reported as reached position.** In real LibVLC, `TrySeekAsync` assigns
   `Player.Time` and returns `true` synchronously, while the engine's reported position updates
   asynchronously. `SeekToFractionWhenReadyAsync` returns the requested target immediately and
   `PlaybackSessionManager.StartAsync` reports that target in `/Sessions/Playing`; if LibVLC has
   not actually reached it yet (or clamps it), Emby receives a position the player has not reached.
   Fix: after an accepted seek, poll `engine.Snapshot()` for a bounded time, return only an
   observed reached position (near target), otherwise return the last real observed position.
3. **Rapid Next/Previous is silently ignored.** `_isAdvancing` blocks overlap (good for session
   integrity) but the UI keeps buttons enabled with no visual busy state; users may click
   repeatedly. Expose an advancing state to disable edge/dock buttons during the switch and log
   the skipped request.
4. **Missing explicit math tests for two required scenarios** (20 min @ 5 → 40 min = 10 min,
   10 min @ 8 → 20 min = 16 min). Add them alongside the existing 30→10 and clamping cases.
5. **Seek failures during normal timeline scrubbing** (`CommitScrubAsync`) optimistically update
   `_positionTicks = target` before the engine confirms; the next status snapshot corrects it, but
   UI briefly shows a position not reached. Reset/Accept only when engine status confirms (or
   keep optimistic but resync on failure). Timeline Sync path itself is unaffected.
6. **Paused switching**: percentage capture from engine snapshot works when paused (position is
   stable); after switch `OpenInternalAsync` always resumes playing, which matches “Next/Previous
   plays the next item”; verify in runtime test.
7. **100% progress** is clamped by `ClampSeekTarget` (existing test); preview displays clamped
   target. Good.

---

## 3. Relevant source files

- `src/EmbyLauncher.App/Views/VideoPlayerView.xaml`
- `src/EmbyLauncher.App/Views/VideoPlayerView.xaml.cs`
- `src/EmbyLauncher.App/ViewModels/PlayerViewModels.cs`
- `src/EmbyLauncher.App/Themes/GlassTheme.xaml`
- `src/EmbyLauncher.App/Services/Internal/LibVlcEngine.cs`
- `src/EmbyLauncher.Core/Services/PlaybackManager.cs`
- `src/EmbyLauncher.Core/Services/PlaybackSessionManager.cs`
- `src/EmbyLauncher.Core/Services/PlaybackPositionSync.cs`
- `src/EmbyLauncher.App/Views/PictureInPictureWindow.xaml(.cs)` (shared VM — must remain intact)
- `tests/EmbyLauncher.Tests/PlaybackSyncTests.cs`, `tests/EmbyLauncher.Tests/Program.cs` (source-shape checks)
- Reference: `glassomorphism.md`, `EMBY Theater APP REA Invastigation Docs/Pages/Playback/*`

---

## 4. Implementation plan

### 4.1 Player UI redesign (`VideoPlayerView.xaml`)
- **Scrim layer**: subtle top and bottom linear gradients (`#00000000 → #D9000000`) so floating
  controls remain readable without heavy opaque panels; video remains the hero.
- **Top chrome** (`TopBar`, grouped in a fading container): compact dark-glass capsule
  (left: circular Back icon + title/subtitle; right: subtle playback-info chip, PiP icon,
  Fullscreen icon). Reduced height/padding, restrained translucent background (no bright frosted
  slab), fades with controls.
- **Paused play control**: `GlassPlayButton` circle bound to `ShowPausedPlay` (visible only when
  paused, not loading/error). No permanent centre icon during playback.
- **Transient feedback overlay** (`PlaybackFeedback`): frosted circle with ▶/⏸ glyph, animated
  scale/opacity on play/pause changes, hidden afterwards.
- **Edge Previous/Next**: slimmer vertical glass pills (54×96) with fewer effects, hover green
  rim, tooltips carrying Timeline Sync preview, fade with chrome, `AutomationProperties.Name`.
- **Bottom dock**: full-width bottom scrim + centered compact dark-glass dock (~100–120 px):
  - timeline slider (existing seek/scrub handlers, preview bubble) + `PositionText / DurationText`;
  - compact dynamic Timeline Sync preview line (only when relevant);
  - primary transport (previous video, play/pause, next video, prev/next chapter),
    volume mute + slider + %, and right-side controls: Audio, Subtitles, Speed, Timeline Sync
    toggle (`TimelineSyncToggle` preserved), Queue filter toggle (`FilterToggle` preserved), More (⋯).
  - Fullscreen and Stop/PiP/Shortcuts live in the top bar / More popover.
- **Popovers** (compact glass flyouts above the dock, mutually exclusive, auto-hide suspended
  while open): Audio tracks, Subtitles, Speed, Queue filter (`QueueFilterPanel` with FilteredQueue,
  QueueFilterText, Clear, Play and double-click preserved) and More (Chapters, Stop, Fullscreen,
  PiP, shortcuts help). Each opens upward-anchored, readable, keyboard accessible.
- Keep required existing names/markers for tests: `OverlayRoot`, `TopBar`, `CenterPlayButton`/
  `GlassPlayButton`, `NavButtonsHost`, `PreviousVideoOverlayButton`, `NextVideoOverlayButton`,
  `GlassNavEdgeButton`, `OnPreviousVideoOverlayClick`, `OnNextVideoOverlayClick`,
  `TimelineSyncToggle`, `FilterToggle`, `QueueFilterPanel`, `FilteredQueue`, `QueueFilterText`,
  `TransitionVeil`, `GlassPanel`, `GlassSlider`, `PipButton`, `OnSeekMouseDown`, `OnVolumeMouseDown`.

### 4.2 Auto-hide + interaction (`VideoPlayerView.xaml.cs`)
- Single coordinator: 2.6 s timer; `ShowChrome` animates only on hidden→visible transition;
  `KickHideTimer` restarts only when visible; hide fades 220 ms and only sets hidden after
  re-checking guards; no re-animation on every mouse move (prevents flicker).
- Guards: `_seeking`, `_adjustingVolume`, mouse over chrome, VM menus open
  (`HasOpenMenu` / `IsFilterPanelOpen`), loading, error, paused (controls stay accessible), and
  pointer inside popovers. Paused keeps controls visible; resuming restarts the timer.
- Mouse move reveals chrome (and shows cursor); hidden state hides cursor.
- Video click toggles playback (short single-click delay canceled by double-click fullscreen);
  Space toggles; keyboard interactions reveal chrome and reset timer.
- Play/pause feedback trigger on VM `IsPlaying`/`IsPaused` changes, animation auto-fades.
- Menu VM properties → show chrome, stop timer; closing → kick timer.

### 4.3 View model (`PlayerViewModels.cs`)
- Replace permanent centre state with `ShowPausedPlay` (paused only) + transient feedback handled
  by the view; keep `ShowCenterPlay` as a compatibility alias if needed.
- Add popover state (`IsAudioMenuOpen`, `IsSubtitleMenuOpen`, `IsSpeedMenuOpen`, `IsMoreMenuOpen`,
  existing `IsFilterPanelOpen`), mutual exclusion, `HasOpenMenu`, `CloseMenus()`.
- Expose `IsAdvancing` for disabled prev/next while switching.
- Capture Timeline Sync fraction immediately before switching (after `FindAdjacentAsync`).
- Keep Timeline Sync toggle, persistence, previews and helper text.

### 4.4 Timeline Sync hardening (`PlaybackManager.cs`, tests)
- After `engine.TrySeekAsync(target)` succeeds, poll `engine.Snapshot()` (bounded ~1.5 s) until the
  reported position is near the target; return only an observed position (never an unconfirmed
  target). Fall back to the last observed position; log.
- Add explicit tests: 20 min @ 5 → 40 min = 10 min; 10 min @ 8 → 20 min = 16 min; existing
  Previous, clamp, unknown duration, non-seekable, rejected seek, 100% clamp remain.
- Verify persistence across restart in Demo Mode and run the opt-in real LibVLC sync test
  (`EMBY_TEST_REAL_LIBVLC_SYNC=1`).

### 4.5 Demo Mode verification
- Launch `artifacts\debug\EmbyLauncher.App.exe` with `EMBY_DEMO_MODE=1`, using the local demo
  server and generated 24 s clip.
- Inspect: no centre icon during playback, feedback animation, auto-hide after ~2.6 s, reveal on
  mouse move, paused control visible, compact top bar, integrated dock, popovers readable and
  blocking auto-hide, edge prev/next, fullscreen, audio/subtitles menus, queue filter, Stop/Back.
- Timeline Sync runtime: play from folders/collections/search; set position ~50%; Next/Previous
  and verify the new item starts at the same percentage; toggle off and verify normal start;
  restart app and verify preference persisted.
- Run regression tests (navigation, playback stub, persistence).

---

## 5. Acceptance criteria

1. No persistent centre play/pause icon while playing; transient animated feedback on change;
   accessible play control when paused; click/Space toggles playback.
2. Coordinated auto-hide (2–3 s) with no flicker; controls stay when paused, seeking, volume
   dragging, or any popover/menu is open; reveal on mouse movement.
3. Compact top bar and integrated bottom dock; primary controls in dock, advanced options in
   popovers; every previous function reachable (prev/next video & chapter, play/pause, stop,
   seek, volume/mute, audio, subtitles, speed, fullscreen, PiP, Timeline Sync, queue filter).
4. Timeline Sync correct for both directions; disabled behavior normal; actual reached position
   reported to Emby; no duplicate sessions; persistence verified across restart.
5. All automated tests pass; runtime verification performed in Demo Mode (with simulated vs real
   LibVLC playback clearly distinguished).

---

## 6. Final immersed-player redesign addendum (authoritative — supersedes §4 where different)

The final brief asked for a reference-matching minimal cinematic player with chapter markers,
wheel/keyboard-only video navigation, Timeline Sync inside an immersive settings panel, and no
More Options or floating Previous/Next buttons. The implementation was updated accordingly:

### 6.1 Visual layout
- **Landscape 16:9 stage**: `PlayerRoot` keeps the deep navy/black `#FF05070B` background and
  centers a `VideoFrame` sized to 16:9 in `UpdateFrameLayout()` with an elevation halo, a
  rounded-corner background mask (`RoundedCornerMask`) and a subtle rim (`VideoFrameBorder`).
- **Top-left circular navigation**: compact 42 px glass circle (`PlayerRoundButton`) replaces the
  prominent full-width top info bar. Title/subtitle now sit bottom-left above the timeline.
- **No bulky dock**: full-width bottom scrim with a minimal control strip: paused-only centre
  play, Play/Pause, Previous/Next chapter, expandable volume (icon + GlassSlider revealed on
  hover/drag), Audio, Subtitles, Settings gear, Fullscreen. No top info chip.
- **Centre feedback**: no permanent centre play/pause during playback. A frosted circle shows
  ▶/⏸ briefly on state changes (90 ms in, ~520 ms hold, 280 ms out) and fades out; the paused
  play control appears only while paused/stopped.
- **Settings panel**: 390 px dark-glass overlay (`SettingsPanel`) slides/fades in from the right
  over the video (210–230 ms). Sections: Audio, Subtitles, Playback Speed, Timeline Sync
  (toggle + helper + live Next/Previous destination previews), Chapters, Folder Queue
  (Filter toggle + search + FilteredQueue list), Player actions (Stop, PiP, Fullscreen), stream
  info (when enabled) and shortcut help. Closes with X, gear toggle, Escape, or clicking outside;
  clicks inside the panel are ignored. TV auto-hide stays suspended while it is open.
- **Removed**: separate More Options button/menu (`MoreToggle`/`MoreMenuPanel`), floating
  Previous/Next video edge buttons (`NavButtonsHost`, `PreviousVideoOverlayButton`,
  `NextVideoOverlayButton`) and the former inline dock popovers.

### 6.2 Chapters and video navigation
- **Chapter navigation**: Previous/Next chapter buttons in the control strip (PageUp/PageDown
  also work) seek within the current video through `PlaybackManager.SeekAsync`; never restart
  the media and never invoke Timeline Sync. `ChapterMarkersCanvas` draws ticks at chapter start
  positions over the thin green-progress timeline (`UpdateChapterMarkers`, refreshed on duration
  / chapter changes and resize). Missing chapter metadata disables chapter controls and hides
  markers.
- **Video-level navigation is separate**: mouse wheel up = previous video and wheel down = next
  video by default (`PlaybackWheelNavigation` + `WheelNavigationAccumulator`), with configurable
  direction (`UpPrevious` / `UpNext`), notch sensitivity 1–5, enable/disable, and configurable
  keyboard shortcuts (`PreviousVideoShortcut` default `Ctrl+Left`, `NextVideoShortcut` default
  `Ctrl+Right`, enable/disable). Preferences live under **Settings → Playback → In-player
  navigation** (auto-persisted through `SettingsManager`).
- Wheel input is ignored while scrubbing, adjusting volume, while the pointer is over the
  controls/settings panel, or while any panel/menu is open; partial accumulation resets on
  direction reversal or a 1.4 s pause. Queue/series context resolution is unchanged.
- Demo items now return chapter metadata through the item fields query (chapters at 0/30/60 s,
  matching the 90 s local demo clip) so the markers and chapter seek are testable.

### 6.3 Timeline Sync hardening (unchanged core math, improved reporting timing)
- Fraction is captured after the adjacent item is resolved, immediately before opening it.
- After an accepted seek, `PlaybackManager.ConfirmSeekReachedAsync` polls engine snapshots
  (bounded 1.8 s) and reports only a position the engine actually reached (never an unconfirmed
  requested target).
- Timeline Sync toggle moved into SettingsPanel (`TimelineSyncToggle`); its state persists in
  `Playback.TimelineSync`; disabled mode still uses normal start/resume behavior.
- Chapter navigation stays independent of Timeline Sync.

### 6.4 Verification performed (code-level; app launch intentionally skipped)
- `dotnet build EmbyExternalLauncher.slnx -c Debug`: succeeded, 0 warnings / 0 errors.
- Test suite: **410 passed, 0 failed**; with `EMBY_TEST_REAL_LIBVLC_SYNC=1`: **414 passed,
  0 failed** (includes real LibVLC 60 s/20 s Next/Previous percentage checks and seek-confirm
  reporting passes).
- New automated checks cover: wheel direction/inversion/sensitivity/accumulation/reset,
  configurable shortcut parsing, persistence of wheel/keyboard settings, removal of floating
  prev/next and More buttons, presence of chapter markers/independent chapter seek, settings panel
  containing Timeline Sync/queue filter/PiP, rounded stage/feedback/expandable volume, and demo
  chapter metadata in the fields query.
- **Not performed in this final pass**: launching the executable, live visual/UIA inspection,
  or manual clicking — explicitly excluded by the user's final instruction ("Don't run the app...
  I will test it manually"). Visual appearance, animation feel, and live mouse-wheel/chapter
  behavior must be verified manually by the user.
