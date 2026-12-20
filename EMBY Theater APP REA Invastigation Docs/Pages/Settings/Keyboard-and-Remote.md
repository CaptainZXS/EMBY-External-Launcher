# Settings — Keyboard and Remote

Route: `/settings/keyboard.html` → `settings/keyboard.js` (577 bytes) + `settings/keyboard.html`
(3,367 bytes); title `HeaderKeyboardAndRemote`, templateType `sections`, `order:2`,
icon `&#xe312;`; registered only when `appHost.supports("keyboardsettings")` (Electron
`apphost.js` includes `keyboardsettings`). `[SRC-WEB]` `app.js`, `apphost.js`.

## 1. What the reference shows

`settings/keyboard.js` is a read-only informational page: it adds layout classes
(`padded-top`, `auto-center`, `readOnlyContent`, `padded-left`, `padded-right`,
`padded-bottom-page`) to `.sections`; no form controls or save logic. `settings/keyboard.html`
lists keyboard/remote navigation and playback mappings using labels extracted from the template:

| Group label | Labels shown |
| --- | --- |
| Navigation | `Navigation`, `Favorites`, `Home`, `Back`, `HeaderNextItem`, `HeaderPreviousItem`, `HeaderVideoPlayback` (group), `HeaderSpecialKeys`, `FollowingSpecialKeys` |
| Playback | `Pause`, `Play`, `FastForward`, `Rewind`, `Record`, `Stop` |

So "Keyboard & Remote" in Emby Theater is a **reference/help page** for hardware/remote keys
and playback keys, not an editable shortcut editor. Actual key handling is in
`modules/common/inputmanager.js` and `modules/input/keyboard.js` (web), Electron
`main.js onAppCommand` and `cec/command-map.js` (hardware/CEC). The mpv/cec plugin settings
(`/mpvplayer/*`, `/cec/cec.html`) are separate plugin settings routes.

Verified command vocabulary the help describes (see `Playback-Controls.md` and
`03-Application-Navigation.md` §5): navigation `up/down/left/right/select/back/home/menu/info/
search/favorites/settings`; playback `play/pause/playpause/stop/fastforward/rewind/next/previous/
volumeup/volumedown/mute/togglemute`; chapters `nextchapter/previouschapter`; live TV
`channelup/channeldown/guide/recordedtv/record`.

## 2. Current launcher (baseline)

- `SettingsViewModel.KeyboardPrefs` → `KeyboardSettings` (`Models/Settings.cs:234-246`):
  - `Shortcuts`: default list — `Play / Pause` → `Space`; `Focus search` → `Ctrl+F`;
    `Go home` → `Ctrl+H`; `Go to libraries` → `Ctrl+L`; `Open settings` → `Ctrl+,`;
    `Back` → `Alt+Left`.
  - `RemoteControlEnabled` (default true).
- `App/Services/ShortcutService.cs` parses gestures/modifiers; `Progess.md` A.9/B:
  gesture parsing and 5 of 6 actions resolve; `"Focus search"` only navigates (does not focus
  the search box); `"Play / Pause"` is deliberately skipped (no global play/pause command);
  keyboard shortcut config is persisted. `App.xaml.cs` wires shortcuts.
- `MainWindow`/views have player-specific keys in `VideoPlayerView` (Space, arrows, F, M, Esc).

## 3. Reference vs launcher differences

| Aspect | Reference | Launcher |
| --- | --- | --- |
| Purpose of page | Read-only help/documentation of keys | Editable gesture table (more capable, but two actions incomplete) |
| Default back keys | Backspace (8) and Esc (27) via `apphost.getKeyOptions`; Alt+← browser back | `Alt+Left` configurable shortcut |
| Electron hardware keys | `onAppCommand` maps media keys, volume keys, menu/info etc. | Not implemented (WPF would need window message handling) |
| Editing shortcuts | Not in reference page | Launcher has editable rows (keep as a launcher enhancement) |
| CEC remote | `cec/command-map.js` maps TV remote buttons | Out of scope |
| TV/remote commands | `inputmanager` rich vocabulary | Launcher partial (player + shortcuts) |

## Implementation Blueprint for Emby External Launcher

- **Keep** the editable shortcut table as a launcher improvement over the reference's read-only
  page; relabel the section help text to explain defaults and that Emby Theater's page was
  reference-only.
- **Fix missing actions (Phase 0/8):**
  - `Focus search`: add `MainViewModel.FocusSearchRequested` event/command; `SearchView` (and
    header search box) subscribes and calls `Focus()` + `SelectAll()`. If Search page isn't
    active, navigate to Search first then focus (dispatcher at Input priority).
  - `Play / Pause`: add `MainViewModel.TogglePlayPauseCommand` that delegates to the active
    player (`VideoPlayerViewModel.TogglePlayAsync` / `AudioPlayerViewModel.ToggleAsync`) only
    when a player is active; if none, do nothing (or play/resume last item only if a clear
    product decision is made — do not invent). Remove "skip" behavior by wiring to this command.
  - `Go home/libraries/settings/back`: verify all work globally and don't fire while typing in a
    TextBox (respect `Keyboard.Modifiers` and focused control type).
- **Gesture editor:** validate duplicate gestures, unknown keys, modifier-only combos; display
  human-readable gesture (`Ctrl+F`) and parsed key; allow reset to defaults; persist via
  `SettingsManager.Save()`; add unit tests for `ShortcutService` parsing (existing tests per
  Progess).
- **Page content:** show a "Reference keys" collapsible listing navigation and playback defaults
  (from `Playback-Controls.md`) for discoverability, using launcher terminology only.
- **Optional hardware keys:** only if product requires: handle `WM_APPCOMMAND` in
  `MainWindow` (`HwndSource.AddHook`) for `MEDIA_PLAY_PAUSE`, `MEDIA_STOP`, `MEDIA_NEXTTRACK`,
  `MEDIA_PREVIOUSTRACK`, `VOLUME_UP/DOWN/MUTE`, mapped to player commands; add tests/manual check.
  Do not add CEC/global hooks.
- **Remote control setting:** `RemoteControlEnabled` should gate incoming WebSocket playback
  commands (playstate/general commands) in `PlaybackManager`; currently unclear if consumed —
  verify and test: when false, remote commands are ignored (except perhaps Stop) and logged.
- **Acceptance tests:** each default shortcut triggers its action; Focus search focuses input;
  Play/Pause toggles active player and is a no-op with no player; editing gesture persists and
  takes effect without restart; typing in a text box doesn't trigger single-key shortcuts;
  RemoteControlEnabled=false blocks remote commands (stub WebSocket event).
