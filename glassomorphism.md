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

## Future migration log (template)

| Date | Surface / screen | Changes | Files | Status |
| --- | --- | --- | --- | --- |
| 2026-12-21 | In-app video player | Glass top bar, center play circle, glass control dock, PiP button | `VideoPlayerView.xaml` | Implemented |
| 2026-12-21 | PiP floating window | Borderless glass PiP with pin modes and full controls | `PictureInPictureWindow.xaml(.cs)`, `GlassTheme.xaml` | Implemented |
| 2026-12-21 | Media Remote library & external player sheet | Glass entry/cards/chips/grid/sheet | `android/.../index.html`, `styles.css` | Implemented |
| _TBD_ | Home / Dashboard | Migrate panels/cards to glass tokens | _pending_ | Planned |
| _TBD_ | Library / Details / Settings | Migrate chrome to glass surfaces | _pending_ | Planned |
