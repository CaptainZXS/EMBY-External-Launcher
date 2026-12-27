# Changelog — EMBY External Launcher (Windows Desktop)

## 2.0.5 — 2026-12-27

Release: https://github.com/CaptainZXS/EMBY-External-Launcher/releases/tag/v2.0.5
Download: https://github.com/CaptainZXS/EMBY-External-Launcher/releases/download/v2.0.5/EmbyExternalLauncher-win-x64.zip

### Added
- **Integrated standalone server setup:** Create New Server now opens native in-app pages
  (Introduction → Configuration → Initialization → Ready) using the existing WPF theme and
  `MainViewModel` navigation. No separate window, external browser or standalone dashboard.
- **Native Media Server dashboard:** server status, Start/Stop/Restart, local + LAN addresses
  with Copy address, registered folder management, library create/delete/scan with live
  progress, manual landscape/portrait artwork trigger, storage/database/artwork info and
  a Local Server button in the bottom navigation pill.
- **Local / Emby server switching:** creating a server saves a DPAPI-protected local profile
  (`ServerProfile.IsLocalServer`); **Settings → Users → Server Mode** switches between the
  local standalone server and saved Emby servers without stopping the background engine.
  Home, Libraries, Search, Details and the built-in LibVLC player follow the active server.
- **Direct startup:** when a local server is already configured, the background engine starts
  automatically and the app opens Home directly, skipping startup setup.
- **Full Android-client-compatible adapter** on the standalone server: persisted playback
  position/played/favorite (`user_item_data`, schema v2), Continue Watching (`Items/Resume`),
  `Items/Latest`, `Shows/NextUp`, `Items/Filters`, `Genres`, `FavoriteItems`, `PlayedItems`,
  `Library/Refresh`, `DirectStreamUrl`, `/Videos/{id}/stream.*` and `/Audio/{id}/universal`
  aliases, track details in `MediaStreams`, product identification (`ServerType: standalone`)
  and UDP 7359 discovery responder.

### Fixed
- Separate `ServerCreationWindow` removed; server engine kept independent of UI (`server/`).
- WPF `PasswordField` style inheritance crash and read-only `MultiBinding` crash in setup XAML.
- `RelayCommand.CanExecuteChanged` re-evaluation so validation enables Initialize immediately.
- Deferred fade animation start so newly created pages never stay at zero opacity.
- Emby `Authorization: Emby ..., Token="..."` header and `api_key` query token parsing.
- `/embywebsocket` now returns `404 NOT_IMPLEMENTED` instead of `401` to avoid false token rejection.
- Playback progress/played state now persists across restarts and feeds Continue Watching.

### Verified
- Windows Debug build: 0 errors; Debug and Release publishes succeeded.
- Standalone server acceptance harness: 53 passed, 0 failed.
- Persistence regression suite: 71 passed, 0 failed.
- Integrated UI Automation flow: 13 passed; local server/startup/switching UI flow: 7 passed.
- Android client protocol check against live Windows-hosted server: 23 passed, 0 failed.

### Notes
- v1 is Direct Play only (no transcoding, no `/embywebsocket` event stream).
- Historical releases remain available at https://github.com/CaptainZXS/EMBY-External-Launcher/releases.
