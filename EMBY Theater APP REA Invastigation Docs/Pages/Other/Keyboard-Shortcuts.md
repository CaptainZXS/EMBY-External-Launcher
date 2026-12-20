# Other — Keyboard Shortcuts

Evidence: `[SRC-WEB]` `modules/common/inputmanager.js` (full), `modules/input/keyboard.js`
(partial), `app.js` route objects; `[SRC-ELEC]` `main.js` `onAppCommand`, `apphost.js`
`getKeyOptions`, `cec/command-map.js` (exists, not transcribed), `apphost.js` supported
`keyboardsettings`; `[RUNTIME]` keyboard not exercised; current launcher
`KeyboardSettings`/`ShortcutService.cs`/`VideoPlayerView.xaml.cs`/`MainWindow.xaml` per
`Progess.md` A.9/B/G.2.

## 1. Reference keyboard/remote input model

### 1.1 Commands (from `inputmanager.js` `handleCommand`)

Navigation: `up`, `down`, `left`, `right` (focus manager moves; edges emit `move*edge`),
`home`, `settings`, `back`, `forward`, `select` (clicks focused element), `menu`, `info`,
`search`, `favorites`, `guide`, `recordedtv`, `livetv`, `nowplaying`.

Playback: `play` (unpause), `pause`, `playpause`, `stop` (1 s debounce), `next`/`nexttrack`,
`previous`/`previoustrack`, `nextchapter`/`previouschapter`, `fastforward`, `rewind`,
`mute`/`unmute`/`togglemute`, `volumeup`, `volumedown`, `channelup`/`channeldown`,
`changezoom` (aspect), `changeaudiotrack`, `changesubtitletrack`, `togglefullscreen`,
`disabledisplaymirror`/`enabledisplaymirror`/`toggledisplaymirror`, `triggertranscodingfallback`,
`repeatnone`/`repeatall`/`repeatone`, `screensaver`, `refresh`, `save`, `changebrightness`,
`togglestats`, colour keys (`red`/`green`/`yellow`/`blue`/`grey`/`brown`).

`inputmanager.trigger(command, options)` dispatches a cancelable `CustomEvent("command")` on
the current source/focus element; if not prevented, executes the global action. `select` clicks
the focused element.

### 1.2 Browser/web keyboard (`modules/input/keyboard.js` partial)

- Enter/GamepadA handled via `onGamePadAOrEnterKeyDown` → `sendCommandFromEvent("select", e)`
  (unless inside select/textarea/input — inputs are excluded except longpress cases).
- `getKeyFromKeyCode` maps key codes to named keys: 13 Enter, 19 Pause, 27 Back, 32 Space,
  33 PageUp, 34 PageDown, 37-40 Arrows, 195–214 Gamepad buttons/sticks, 403–406 colour keys,
  412 MediaRewind, 413 Stop, 415 Play, 416 MediaRecord, 417 MediaFastForward, 427 ChannelUp,
  428 ChannelDown, 447 VolumeUp, 448 VolumeDown, 449 VolumeMute, ... (map continues beyond
  excerpt; exact remaining codes `[UNVERIFIED]`).
- `goBackOnBackspace = browser.electron || tv || appMode==="embyclient"` → Backspace triggers Back
  in Electron/TV; `apphost.getKeyOptions()` keymaps `back: [8 (Backspace), 27 (Esc)]` and enables
  Alt+Left back / Alt+Right forward handling.
- Local input command handlers per base view: e.g., Home `onWindowInputCommand` handles
  `"home"` by selecting tab 0; Search handles `"search"` by focusing the search box; many
  views handle `"back"` to navigate up.

### 1.3 Electron hardware/app keys (`main.js` `onAppCommand`)

Maps Chromium `app-command` events to `inputmanager.trigger(cmd)` (via
`sendCommand(cmd)` = `require(['inputmanager'], im => im.trigger(cmd))`):
`browser-backward→back`, `browser-forward→forward`, `browser-stop→stop`,
`browser-search`/`find→search`, `browser-favorites→favorites`, `browser-home→home`,
`browser-refresh→refresh`, `volume-mute→togglemute`, `volume-down→volumedown`,
`volume-up→volumeup`, `media-nexttrack→next`, `media-previoustrack→previous`,
`media-stop→stop`, `media-play→play`, `media-pause→pause`, `media-record→record`,
`media-fast-forward→fastforward`, `media-rewind→rewind`, `media-play-pause→playpause`,
`media-channel-up→channelup`, `media-channel-down→channeldown`, `menu→menu`, `info→info`.
`e.preventDefault()` is called for each handled command.

### 1.4 CEC remote

`cec/cec.js` spawns `cec-client`, parses key press/release (opcode 0x44/0x45) from the TV remote
and emits `receive-cmd`; `main.js onCecCommand` forwards to the same `inputmanager.trigger(cmd)`
command names via `cec/command-map.js` (mapping table not transcribed → exact key→command map
`[UNVERIFIED]`; file `cec/command-map.js` 7.6 KB). CEC is initialized by frontend plugin
`plugins/cec.js` calling `electroncec://start?hdmiport=<saved>` with appSettings
`cec-hdmiport`.

### 1.5 Launcher settings counterpart

Reference shows a read-only **Keyboard & Remote** help page (`settings/keyboard.html`) listing
Navigation (Home, Back, Favorites, Next/Previous item) and Video Playback (Play, Pause, Stop,
Rewind, Fast Forward, Record) plus special keys. It does not offer remapping. See
`../Settings/Keyboard-and-Remote.md`.

## 2. Current launcher keyboard handling (baseline, `src/`)

| Context | Keys | Source |
| --- | --- | --- |
| Global shortcuts (configurable, defaults) | `Space` Play / Pause (currently skipped/no global action — B), `Ctrl+F` Focus search (currently navigates but doesn't focus — B), `Ctrl+H` Go home, `Ctrl+L` Go to libraries, `Ctrl+,` Open settings, `Alt+Left` Back | `KeyboardSettings.Shortcuts` (`Models/Settings.cs:236-244`), `ShortcutService.cs` |
| Video player | `Space` play/pause, `←/→` seek, `↑/↓` volume, `F` fullscreen, `M` mute, `Escape` exit/back; text inputs excluded | `VideoPlayerView.xaml.cs` (`Progess.md` G.2) |
| Text boxes | Standard WPF editing keys; global shortcuts must not override typing (`ShortcutService`/views check focused control — verify) | `ShortcutService.cs` |
| Context menu key / right-click | Context menus via `ContextMenuBehavior` | `Services/ContextMenuBehavior.cs` |
| Media/hardware keys | Not implemented; would need `WM_APPCOMMAND` hook (Electron reference uses app-command) | — |

## 3. Gaps

- `Focus search` doesn't focus the input; `Play / Pause` has no global command.
- No Back/Forward history shortcuts beyond Alt+Left (no forward).
- No next/previous/stop/mute/track keys outside the video player window (audio player has on-screen
  controls only).
- No hardware media-key support.
- Reference's CEC, gamepad codes, TV remote are Electron/TV features — out of scope.

## Implementation Blueprint for Emby External Launcher

- **ShortcutService:** keep gesture parsing (e.g., `Ctrl+F`, `Alt+Left`, `Space`), normalise key
  names, reject unsupported/invalid gestures with a message in settings, avoid firing while
  focus is inside a `TextBox`/`PasswordBox`/editable combo (except configured non-letter
  combos like Ctrl+...). Raise `ShortcutInvoked(action)`.
- **`MainViewModel` actions (Phase 0/8):**
  - `Focus search`: if current page isn't Search, navigate to Search; raise
    `SearchFocusRequested`; `SearchView` handles by focusing/selecting the search box via
    `Dispatcher.BeginInvoke`.
  - `Play / Pause`: `TogglePlayPauseCommand` calls active player: video visible & loaded →
    `VideoPlayerViewModel.TogglePlayAsync()`, else audio player has active queue →
    `AudioPlayerViewModel.ToggleAsync()`; if none, no-op. Remove "skip" behavior.
  - `Back`: use `MainViewModel.GoBackCommand` (history stack); `Go home`, `Go to libraries`,
    `Open settings` call `Navigate`.
- **Player-local keys:** extend `VideoPlayerView` with next/previous episode/chapter, speed,
  aspect, subtitle toggle/offset; keep handlers scoped to the player view and skip when
  controls/menus editing. Add same for `AudioPlayerView` (Space play/pause, ←/→ seek, ↑/↓ volume,
  M mute) when it has focus or is active.
- **Optional media keys:** add `HwndSourceHook` for `WM_APPCOMMAND` in `MainWindow` mapping
  `APPCOMMAND_MEDIA_PLAY_PAUSE/STOP/NEXTTRACK/PREVIOUSTRACK`, volume commands to `MainViewModel`
  only if product wants; test by sending the messages in a unit/UI harness if feasible.
- **Settings UI:** keep editable shortcuts grid; show conflict warnings; Reset to defaults;
  reference help panel listing navigation/playback keys (launcher-specific, not copied text).
- **Acceptance tests:** default shortcuts all invoke expected commands; typing in Search box
  doesn't trigger Space/letter shortcuts; Ctrl+F focuses search; Play/Pause toggles active
  player; shortcut edits persist and take effect without restart; invalid gestures rejected;
  player keys work and don't leak to main window when player closed.
