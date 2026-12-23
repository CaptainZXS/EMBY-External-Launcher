# Glassomorphism — Visual Preference & UI Change Log

Visual direction: **Glassomorphism** (frosted glass / translucent layered surfaces).
Reference feel: deep teal-blue backdrop, soft blurred glass panels, thin bright
edges, large circular play button, pill-shaped glass control dock, rounded
corners, generous spacing, luminous white controls. This file is the running
visual log for migrating the app's UI (starting with the in-app video player and
Picture-in-Picture window) toward this style.

## Visual principles

- **Frosted layering:** translucent white gradients over the content or video
  (`#3DFFFFFF → #0FFFFFFF`), soft outer shadow, 1px light border (`#5CFFFFFF`).
- **No hard cards/title bars:** controls float as rounded glass panels/pills
  above media; borderless windows and overlays.
- **Focus on content:** artwork/video stays primary; chrome is compact,
  translucent and auto-hides where appropriate.
- **Large circular play control:** frosted circle in the center of the player
  with a clean play/pause glyph.
- **Pill control dock:** timeline track with glowing thumb, transport buttons,
  volume slider, and secondary options grouped in rounded glass capsules.
- **Color tokens:** teal/blue glass accent, white/soft-white text, subtle green
  accents for active states in the Android remote companion UI.

## Design tokens (WPF — `src/EmbyLauncher.App/Themes/GlassTheme.xaml`)

| Token / Style | Purpose |
| --- | --- |
| `GlassPanelBrush` / `GlassPanelStrongBrush` | Layered translucent panel gradients |
| `GlassBorderBrushKey` / `GlassBorderSoftBrushKey` | 1px luminous glass edges |
| `GlassButton`, `GlassPillButton`, `GlassIconButton` | Rounded glass buttons with hover/press glow |
| `GlassPlayButton` | Large circular frosted play/pause control |
| `GlassSlider`, `GlassSliderThumb` | Frosted track with glowing white thumb |
| `GlassChip` | Small metadata/status glass capsule |

Android WebView companion tokens live in `android/app/src/main/assets/www/styles.css`
(`.library-entry`, `.glass-icon-btn`, `.glass-pill-btn`, `.library-card`,
`.media-art`, `.player-option`, `backdrop-filter: blur(...)`).

## Change log

### 2026-12-21 — Content-first floating glass navigation pill (Windows WPF main shell)
- Files: `src/EmbyLauncher.App/MainWindow.xaml`, `MainWindow.xaml.cs`,
  `Themes/DarkTheme.xaml`, `Views/DashboardView.xaml`, `Views/LibraryView.xaml`,
  `Views/DetailsView.xaml`, `Views/SearchView.xaml`, `Views/MiniPlayerView.xaml`
- Removed the permanent 232 px sidebar and 64 px top header; media content now fills the whole
  window. Primary navigation moved into a floating bottom-center translucent dark-glass pill
  (`BottomNavPill`, `NavPillButton`, `NavPillBrush`, `EmbyGreenBrush`) with layered gradient,
  inner rim highlight, drop shadow, hover/active storyboards and green active capsule/dot.
- Top-right connection dot + minimize/exit controls float as a compact glass capsule; account
  avatar + status tooltip dock at the end of the pill; MiniPlayer restyled as a rounded glass dock.
- Pages gained bottom scroll clearance (118 px) so content scrolls above the floating pill;
  Settings keeps its structured layout with bottom margin/button clearance.
- Backdrop blur note: WPF has no native backdrop-filter for a small element; glass is simulated
  with layered translucent gradients, rim highlights and shadow.

### 2026-12-21 — In-app video player restyled to Glassomorphism (Windows WPF)
- File: `src/EmbyLauncher.App/Views/VideoPlayerView.xaml`
- Replaced solid dark bars with floating glass panels: glass top bar (Back,
  title/subtitle, playback info chip, PiP button, Fullscreen), centered large
  frosted play/pause circle, and a glass bottom transport dock with glass
  timeline/volume sliders, glyph transport buttons, track/chapter selectors in a
  subtle inner glass strip.
- Added the built-in-player-only **PiP** button (`PictureInPictureCommand`);
  hidden/disabled when an external player is active.
- Existing playback bindings and handlers preserved: timeline scrub
  (`OnSeekMouseDown/Move/Up`), volume drag, chapters, speed selector,
  audio/subtitle selectors, fullscreen, keyboard shortcuts, auto-hide controls.

### 2026-12-21 — Picture-in-Picture glass player (Windows WPF)
- Files: `src/EmbyLauncher.App/Views/PictureInPictureWindow.xaml`,
  `PictureInPictureWindow.xaml.cs`, `Services/PictureInPictureService.cs`,
  `Services/PictureInPictureLayout.cs`, `src/EmbyLauncher.Core/Models/Settings.cs`
- Borderless (`WindowStyle=None`, `ResizeMode=NoResize`, `ShowInTaskbar=False`)
  floating glass window that shares the in-app `VideoPlayerViewModel` and
  LibVLC `MediaPlayer` (no second player session or stream). Main window hides
  while PiP is active and returns when leaving PiP.
- Glass header (title/subtitle, pin-mode pill, "↗ Player" return button),
  central frosted play/pause circle, glass bottom dock with timeline seek,
  position/duration, prev/next chapter, prev/next video, play/pause, mute and
  volume slider.
- Drag anywhere on the video area to reposition; a click without drag toggles
  play/pause; control clicks never toggle playback. Window height follows the
  current video's real aspect ratio and stays inside the work area.
- Three persisted pin modes: **Always**, **Never**, **While Playing**
  (`PipPinMode`, stored in `settings.json` → `PictureInPicture.PinMode`).
  `Topmost` follows the selected rule and updates on play/pause/stop.

### 2026-12-21 — Media Remote library UI glass pass (Android WebView)
- Files: `android/app/src/main/assets/www/index.html`, `styles.css`, `app.js`,
  `library.js`
- "Select from Library" entry card, library-selection cards, chips, grid
  tiles, state panels and External Player settings sheet use translucent
  gradient glass surfaces with `backdrop-filter` blur, luminous borders and
  rounded capsules, matching the video player direction.

### 2026-12-23 — Immersive cinematic video player redesign (Windows WPF)
- Files: `Views/VideoPlayerView.xaml(.cs)`, `ViewModels/PlayerViewModels.cs`, `Themes/GlassTheme.xaml`,
  `Core/Services/PlaybackManager.cs`, `Core/Services/PlaybackWheelNavigation.cs`, `Models/Settings.cs`,
  `ViewModels/SettingsViewModels.cs`, `Views/SettingsView.xaml`, `Core/Demo/DemoCatalog.cs`
- Replaced the glass card player with a reference-style immersive stage: 16:9 rounded landscape
  video frame on a deep navy/black background, circular top-left back control, bottom-left title,
  thin green-progress timeline with chapter markers, minimal translucent control strip, paused-only
  centre play and transient play/pause feedback; no floating Previous/Next video buttons and no
  More Options button.
- Settings moved into an animated translucent settings overlay (Audio, Subtitles, Playback Speed,
  Timeline Sync, Chapters, Folder Queue, Stop/PiP/Fullscreen, stream info, shortcut help).
- Mouse wheel (up/down previous/next, configurable direction + notch sensitivity) and configurable
  keyboard shortcuts drive video navigation; chapter navigation stays on dedicated controls /
  PageUp-PageDown and seeks without restarting playback. Settings → Playback → In-player navigation
  exposes and persists the new preferences (WheelNavigationEnabled, WheelDirection,
  WheelSensitivity, PlayerKeyboardNavigationEnabled, PreviousVideoShortcut, NextVideoShortcut).
- Timeline Sync seeks are now confirmed against engine snapshots before being reported to Emby;
  chapter navigation remains independent. Demo items expose chapter metadata for testability.
- Verified by Debug build + 410 automated checks (414 with opt-in real LibVLC sync test). Live UI
  inspection not performed in the final pass (user requested manual testing).

## Future migration log (template)

| Date | Surface / screen | Changes | Files | Status |
| --- | --- | --- | --- | --- |
| 2026-12-21 | In-app video player | Glass top bar, center play circle, glass control dock, PiP button | `VideoPlayerView.xaml` | Implemented |
| 2026-12-21 | PiP floating window | Borderless glass PiP with pin modes and full controls | `PictureInPictureWindow.xaml(.cs)`, `GlassTheme.xaml` | Implemented |
| 2026-12-21 | Media Remote library & external player sheet | Glass entry/cards/chips/grid/sheet | `android/.../index.html`, `styles.css` | Implemented |
| 2026-12-21 | Floating bottom navigation pill + main shell | Sidebar/header removed; floating glass nav + top-right window controls + glass mini-player | `MainWindow.xaml(.cs)`, `DarkTheme.xaml`, `MiniPlayerView.xaml` | Implemented |
| 2026-12-21 | Home / Dashboard | Full-bleed cinematic hero, larger artwork, clickable section headings | `DashboardView.xaml`, `CatalogViewModels.cs` | Implemented |
| 2026-12-21 | Library / Details / Search / Settings | Full-window content, toolbar paging, bottom clearance, borderless larger search/hero artwork | `LibraryView.xaml`, `DetailsView.xaml`, `SearchView.xaml`, `SettingsView.xaml` | Implemented |
| _TBD_ | Remaining chrome surfaces | Native DWM backdrop blur/acrylic for the floating pill | _pending_ | Planned |
| 2026-12-23 | In-app video player (immersive redesign) | 16:9 rounded stage, minimal chrome, chapter markers, settings overlay, wheel/keyboard video nav, Timeline Sync confirmation | `VideoPlayerView.xaml(.cs)`, `PlayerViewModels.cs`, `PlaybackWheelNavigation.cs`, `Settings.cs` | Implemented |
