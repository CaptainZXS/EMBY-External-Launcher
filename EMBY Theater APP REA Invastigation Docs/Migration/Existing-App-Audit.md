# Migration — Existing Application Audit

**Method:** read-only static inspection of `D:\Project\EMBY External Launcher\` on 2026-12-20:
`README.md`, all three `Planned Features/*.md` documents, and source under `src/` and `tests/`.
No application code was modified. The Debug build and test suite were **not re-run during this
research**; the last recorded results in `Planned Features/Progess.md` (2026-12-20) are:
`dotnet build EmbyExternalLauncher.slnx -c Debug` → 0 warnings, 0 errors; test host →
119 passed (saved profile) and 125 passed (with `EMBY_TEST_INTERNAL_PLAYBACK=1`). Those results
are reported as recorded, not re-verified here.

## 1. Project and source inventory

| Project | Files (approx., excluding bin/obj) | Purpose |
| --- | --- | --- |
| `src/EmbyLauncher.App` | 31 `.cs`, 17 `.xaml` (~7.5k lines C#+XAML) | WPF views, view models, themes, converters, internal playback engine host |
| `src/EmbyLauncher.Core` | 25 `.cs` (~4.7k lines) | Connection/auth, official-client adapter, settings, image cache, playback session/manager/resolver, external player adapters, server admin, logging/redaction, clipboard payload |
| `src/Emby.ApiClient` | 420 `.cs` (70 `Api/*ServiceApi`, 338 `Model/*`) | Vendored official Emby C# client 4.10.2.0 (same commit `f8499bd` as upstream clone) |
| `tests/EmbyLauncher.Tests` | 1 `.cs` (1,020 lines), ~119–125 checks | STA test host: unit/stub/UI smoke/live read-only checks |

### Views (`src/EmbyLauncher.App/Views`, 17 XAML files)

`MainWindow.xaml`, `DashboardView`, `LibraryView`, `DetailsView`, `SearchView`, `SetupView`,
`SettingsView`, `ServerView`, `PlayersView`, `DiagnosticsView`, `VideoPlayerView`,
`AudioPlayerView`, `MiniPlayerView`, `Shared.xaml`, plus code-behind files and
`Themes/DarkTheme.xaml`, `Themes/LightTheme.xaml`.

### Core services (`src/EmbyLauncher.Core/Services`)

`ConnectionManager.cs` (23.6 KB), `EmbyApiClient.cs` (45.3 KB), `SettingsManager.cs` (8.2 KB),
`PlaybackManager.cs` (18.4 KB), `PlaybackSessionManager.cs` (11.4 KB), `PlaybackModels.cs`,
`MediaSourceResolver.cs` (5.4 KB), `MediaResolver.cs` (5.1 KB), `WebSocketManager.cs` (7.7 KB),
`ServerAdministrationService.cs` (21.4 KB), `ImageCache.cs` (6.8 KB), `AppLogger.cs` (6.0 KB),
`CopyPayload.cs` (7.4 KB), `AuthenticationResults.cs`, `Players/*` (5 adapters/base/factory),
`Models/Settings.cs` (9.8 KB), `Models/Dtos.cs`.

### ViewModels (`src/EmbyLauncher.App/ViewModels`)

`AppViewModels.cs` (43 KB: `MainViewModel`, `AppPage`, `ProfileCardViewModel`,
`VerificationEntryViewModel`, `SetupViewModel`), `CatalogViewModels.cs` (59.7 KB: `ItemTile`,
`HomeSection`, `UserOption`, `DashboardViewModel`, `LibraryViewModel`, `DetailsViewModel`,
`SearchViewModel`, `ServerViewModel`, `PlayersViewModel`, `DiagnosticsViewModel`),
`SettingsViewModels.cs` (46.6 KB: `SettingsSections`, `SettingsViewModel` and row models),
`PlayerViewModels.cs` (21.5 KB: `VideoPlayerViewModel`, `AudioPlayerViewModel`, `QueueTrack`,
`TrackOption`), `Services/Internal/*` (`LibVlcEngine.cs` 9.3 KB, `PlaybackEngineRouter.cs`,
`AppPlaybackFacade.cs`).

## 2. Strengths verified in source / recorded status

- Official Emby C# client vendored verbatim; generated REST services used for almost everything;
  only small, documented raw extensions (`/Sessions`, image bytes, media/subtitle URLs,
  `/embywebsocket`).
- Per-profile `EmbyApiClient` (no global client); DPAPI `secrets.dat`; secret/copy/log hygiene
  tests; identity resolution rule for API keys; non-destructive Verify.
- Real data on every page (no mock/fixture data in app code); live read-only pipeline tests.
- Unified internal playback architecture (LibVLCSharp 3.10.2/LibVLC 3.0.24) with source
  resolver, session/reporting owner and one active engine router; external players opt-in.
- Rich Settings center (21 sections, three groups), local persistence and many runtime-applied
  preferences; server administration read-only coverage; robust Diagnostics view with redaction.
- Test host covers settings/profiles/session restore, auth/error classification (labeled stub),
  URL normalization, context menus/clipboard guards, XAML wiring, WPF view smoke tests, and
  opt-in live checks.

## 3. Gaps, defects and risks found (static audit + existing `Progess.md` records)

Severity: **High** = user-visible breakage / security / data risk; **Medium** = functional gap or
inconsistency; **Low** = polish/maintainability.

| # | Sev. | Area | Finding | Evidence |
| --- | --- | --- | --- | --- |
| 1 | High | Connections | `ConnectionManager` does not subscribe to `WebSocketManager.AccessDenied`; remote logout/401 over WS leaves UI state stale until a REST call fails | `ConnectionManager.cs`, `WebSocketManager.cs`; `Progess.md` B |
| 2 | High | Security | `PlayerSettings.VlcHttpPassword` stored plaintext in `settings.json`; redaction requires ≥20 alphanumerics so short tokens/passwords can leak into logs | `Models/Settings.cs:94`, `AppLogger.cs`; `Progess.md` B/12 |
| 3 | High | Persistence | `settings.json`/`secrets.dat` writes are not atomic/locked; decrypt failure can wipe in-memory credential set; persistence failures swallowed | `SettingsManager.cs`; `Progess.md` B |
| 4 | High | Tests | Two checks are unconditional `Check(..., true, ...)` (artwork request, playback reporting); brittle XAML regex tests; weak live `is not null` assertions; no outer exception guard; conditional checks print no SKIP | `tests/EmbyLauncher.Tests/Program.cs`; `Progess.md` B/E.6 |
| 5 | High | Playback reporting | PlaybackInfo negotiation absent → no `PlaySessionId`; `PlayMethod` edge cases; natural-exit stop for custom players; stop position differences; VLC false stop/mute; mpv IPC reconnect | `MediaSourceResolver.cs`, `PlaybackSessionManager.cs`, `Players/*`; `Progess.md` B/G.1 |
| 6 | High | Settings runtime | Many persisted fields not consumed at runtime: `ShowItemCounts`, `PreferredQuality`, `PreferDirectPlay`, `AudioLanguage`, `SubtitleLanguage`, all subtitle styling fields, `DesktopNotifications`, `MinimizeToTray`; appearance changes only on next start; `Focus search` doesn't focus; `Play/Pause` shortcut skipped | `SettingsViewModels.cs`, `App.xaml.cs`, `ShortcutService.cs`; `Progess.md` B |
| 7 | Medium | Text encoding | Mojibake in UI strings. Confirmed in `AppViewModels.cs` (contains literal mojibake sequences such as `Connectingâ€¦`, `âœ“`, `â€¢` when read as UTF-8 — matches `Progess.md` B). `SettingsViewModels.cs`/other files were not confirmed: PowerShell `Get-Content` output showed replacement glyphs, but that may be a console-encoding artifact; verify by reading as UTF-8 before editing. | `AppViewModels.cs`; `Progess.md` B |
| 8 | Medium | Auth/connections | No LAN discovery; no Emby Connect; no background REST revalidation; duplicate-profile connect shortcut returns success without validating supplied secret; a failed user lookup during API-key auth may invalidate a working credential; `MapStatus(Forbidden)` generic; `StateChanged` not UI-marshaled | `ConnectionManager.cs`; `Planned Implementation.md` §2–4; `Progess.md` B |
| 9 | Medium | Home | Fixed 5 sections (no server `HomeSections`/`SectionItems`, no Next Up, no Favorites tab); "Recently Watched" labelled as "Recommended" in some UI; no visible loading/refresh indicator; empty `.ErrorText` clears previous content on failure | `DashboardViewModel`, `DashboardView.xaml`; `Progess.md` B/F |
| 10 | Medium | Libraries | Sort field/order changes don't reload immediately; grid/list choice not persisted to `ListViewByDefault`; no view-type templates for music/TV/artists; no ancestors breadcrumb API; no playlists; no studio/tag filters; `LibraryView` virtualization without recycling | `CatalogViewModels.cs`, `LibraryView.xaml`; `Progess.md` B |
| 11 | Medium | Details | Load is fire-and-forget; no loading indicator; `Title`/`Subtitle` not refreshed from full item; no Similar/Special Features/Local Trailers/Chapters/Critic Reviews/theme media; no type-specific section layout | `DetailsViewModel`, `DetailsView.xaml`; `Progess.md` B |
| 12 | Medium | Playback features | No aspect ratio presets, playback speed, subtitle offset/styling application, chapters, Up Next/auto-next, playback queue-next for video; sleep timer absent; remote commands missing repeat/shuffle/rate/next/previous; `StartPositionTicks`/`MediaSourceId`/stream indices handling for remote Play to verify/complete | `VideoPlayerViewModel`, `PlaybackManager`, `LibVlcEngine`; `Progess.md` B/G |
| 13 | Medium | Settings/UX | Monolithic `SettingsView.xaml` (~65 KB) with all sections; no modal confirmation for destructive actions (delete profile/user/library); dead `PremiereStatus` placeholder; `ServerAdministrationService` bypasses `ExecuteAsync` in `GetDashboardAsync`, ignores cancellation in several calls, dead `RequireUser()`, unused `RemoveLibraryAsync(refresh)`; network/transcoding/database read-only by snapshot; no admin mutation tests | `SettingsView.xaml`, `SettingsViewModels.cs`, `ServerAdministrationService.cs`; `Progess.md` A.10/B/D |
| 14 | Medium | Artwork/performance | No lazy image loading; image cache eviction best-effort only and no TTL cleanup of stale tags; no memory LRU; user avatar not through `ImageCache`; no logo/thumb/parent image fallbacks in details | `ImageCache.cs`, `ItemTile`, `DetailsViewModel`; `Progess.md` B/C |
| 15 | Low | WebSocket/lifecycle | `WebSocketManager.Dispose` doesn't await stop/close socket; no heartbeat/backoff/fixed cap; several `HttpClient`/process handles/disposables not released promptly; `PlaybackManager.Dispose` cancel-only | `WebSocketManager.cs`, `PlaybackManager.cs`; `Progess.md` B/12 |
| 16 | Low | External players | `CanControlPlayback` ignored for HTTP stream selection; `PlaybackMode.DirectFile` silently falls back to HTTP; token may be embedded in command lines; MPC-HC unavailable on this machine; custom player launch-only | `MediaResolver.cs`, `Players/*`; `Progess.md` B/D.1 |
| 17 | Low | Tests/verification | Manual GUI clicking of player controls, true fullscreen, light/system theme rendering, hardware decoding, Release build not verified; admin mutations untested | `Progess.md` C/E.5/D.5 |
| 18 | Low | MainWindow/UX | Sidebar lacks reference-style back/forward, profile/user switch menu; `StateChanged` thread marshaling gap; window placement not persisted; no confirm-before-exit wiring; tray setting unused | `MainWindow.xaml(.cs)`, `App.xaml.cs`, `AppViewModels.cs` |

All findings above are already largely captured in `Planned Features/Progess.md`; this audit
maps them to the reference behavior and proposed phases. Nothing here was fixed in this task.

## 4. Audit conclusion

The existing application is a solid **native foundation** that already covers the reference's
core browsing/playback workflow for an external-launcher use case, with security handling that is
in several respects better than the reference (DPAPI, redaction, copy guards, per-profile
clients). The main parity gaps are:

1. **Discovery/connection polish + WebSocket/session-expiry hardening.**
2. **Server-driven home sections, type-specific library/detail layouts and related-content rows.**
3. **PlaybackInfo negotiation, playback session IDs, player features (Up Next, speed, aspect,
   subtitle modes/styling/offset), and full remote-control command coverage.**
4. **Settings consumption/live application and admin feature coverage/honest states.**
5. **Test-harness truthfulness and disposable-server mutation tests.**

These are sequenced in [Implementation-Roadmap.md](Implementation-Roadmap.md) and verified by
[Acceptance-Tests.md](Acceptance-Tests.md).
