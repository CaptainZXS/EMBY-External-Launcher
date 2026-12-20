# Emby Theater — Reverse-Engineering Documentation Index

**Status:** Stage 1 research complete (documentation only). No product code was changed and no UI redesign was started.
**Research date:** 2026-12-20
**Research root:** `D:\Project\EMBY External Launcher\EMBY Theater APP REA Invastigation Docs\`
**Reference clones:** `EMBY Theater GIT Clonned/` (inside this folder)
**Research evidence:** `EMBY Theater GIT Clonned/live-evidence/`

This folder is the **technical blueprint** for bringing an Emby Theater-style experience to
Emby External Launcher (`src/EmbyLauncher.App`, `src/EmbyLauncher.Core`,
`src/Emby.ApiClient`). Read `00-Research-Overview.md` first; it states what was actually
verified, what is inferred, and what could not be verified.

## Evidence tags used throughout these documents

| Tag | Meaning |
| --- | --- |
| `[SRC-WIN]` | Verified in `EMBY Theater GIT Clonned/emby-theater-windows` |
| `[SRC-ELEC]` | Verified in `EMBY Theater GIT Clonned/emby-theater-electron` |
| `[SRC-API]` | Verified in `EMBY Theater GIT Clonned/Emby.ApiClients` (same commit as `src/Emby.ApiClient`) |
| `[SRC-WEB]` | Verified in the Emby web frontend served by Emby Server / tv.emby.media, saved under `live-evidence/` |
| `[RUNTIME]` | Observed from an actual process launched in this environment |
| `[OFFICIAL]` | Stated by README / official project metadata |
| `[INFERRED]` | Reasonable conclusion from verified evidence, not directly observed |
| `[UNVERIFIED]` | Claim found in docs/comments but not backed by code/runtime in the clones |

## Start here

1. [Research overview and evidence ledger](00-Research-Overview.md)
2. [Application architecture (Windows shell + Electron + hosted web UI)](01-Application-Architecture.md)
3. [Technology stack](02-Technology-Stack.md)
4. [Application navigation](03-Application-Navigation.md)
5. [Design system](04-Design-System.md)
6. [API and data architecture](05-API-and-Data-Architecture.md)
7. [Authentication and connections](06-Authentication-and-Connections.md)
8. [Media playback architecture](07-Media-Playback-Architecture.md)
9. [Performance and caching](08-Performance-and-Caching.md)
10. [Feature inventory](09-Feature-Inventory.md)
11. [Current-app migration strategy](10-Current-App-Migration-Strategy.md)

## Page documentation

| Area | Documents |
| --- | --- |
| Startup (discovered) | [README](Pages/Startup/README.md), [Welcome](Pages/Startup/Welcome.md), [Sign-In](Pages/Startup/Sign-In.md), [Server-Selection](Pages/Startup/Server-Selection.md) |
| Home | [README](Pages/Home/README.md), [Layout](Pages/Home/Layout.md), [Components](Pages/Home/Components.md), [Data-and-API](Pages/Home/Data-and-API.md), [Interactions](Pages/Home/Interactions.md), [States-and-Errors](Pages/Home/States-and-Errors.md) |
| Libraries | [README](Pages/Libraries/README.md), [Library-Overview](Pages/Libraries/Library-Overview.md), [Movies](Pages/Libraries/Movies.md), [TV-Shows](Pages/Libraries/TV-Shows.md), [Seasons-and-Episodes](Pages/Libraries/Seasons-and-Episodes.md), [Music](Pages/Libraries/Music.md), [Playlists](Pages/Libraries/Playlists.md), [Search-and-Filters](Pages/Libraries/Search-and-Filters.md), [Data-and-API](Pages/Libraries/Data-and-API.md) |
| Media details | [README](Pages/Media-Details/README.md), [Movie-Details](Pages/Media-Details/Movie-Details.md), [TV-Show-Details](Pages/Media-Details/TV-Show-Details.md), [Episode-Details](Pages/Media-Details/Episode-Details.md), [Music-Details](Pages/Media-Details/Music-Details.md), [Artwork-and-Metadata](Pages/Media-Details/Artwork-and-Metadata.md) |
| Search | [README](Pages/Search/README.md), [Search-Interface](Pages/Search/Search-Interface.md), [Search-API-and-Behavior](Pages/Search/Search-API-and-Behavior.md) |
| Playback | [README](Pages/Playback/README.md), [Video-Player](Pages/Playback/Video-Player.md), [Audio-Player](Pages/Playback/Audio-Player.md), [Playback-Controls](Pages/Playback/Playback-Controls.md), [Subtitles-and-Audio-Tracks](Pages/Playback/Subtitles-and-Audio-Tracks.md), [Playback-Session](Pages/Playback/Playback-Session.md), [Emby-Progress-Synchronization](Pages/Playback/Emby-Progress-Synchronization.md) |
| Settings | [README](Pages/Settings/README.md), [Settings-Navigation](Pages/Settings/Settings-Navigation.md), [General](Pages/Settings/General.md), [Display](Pages/Settings/Display.md), [Home-Screen](Pages/Settings/Home-Screen.md), [Playback](Pages/Settings/Playback.md), [Subtitles](Pages/Settings/Subtitles.md), [Audio](Pages/Settings/Audio.md), [Keyboard-and-Remote](Pages/Settings/Keyboard-and-Remote.md), [Profile](Pages/Settings/Profile.md), [Notifications](Pages/Settings/Notifications.md), [Advanced](Pages/Settings/Advanced.md) |
| Connections | [README](Pages/Connections/README.md), [Server-Discovery](Pages/Connections/Server-Discovery.md), [Server-Connection](Pages/Connections/Server-Connection.md), [API-Key-Authentication](Pages/Connections/API-Key-Authentication.md), [User-Authentication](Pages/Connections/User-Authentication.md), [Connection-Persistence](Pages/Connections/Connection-Persistence.md) |
| Other UI | [Navigation-Controls](Pages/Other/Navigation-Controls.md), [Context-Menus](Pages/Other/Context-Menus.md), [Notifications](Pages/Other/Notifications.md), [Dialogs-and-Modals](Pages/Other/Dialogs-and-Modals.md), [Keyboard-Shortcuts](Pages/Other/Keyboard-Shortcuts.md), [Error-Handling](Pages/Other/Error-Handling.md) |
| Live TV (discovered) | [README](Pages/Live-TV/README.md) |
| Server administration (discovered) | [README](Pages/Server-Administration/README.md) |

## Backend and data

- [API endpoint inventory](Backend/API-Endpoint-Inventory.md)
- [Data models](Backend/Data-Models.md)
- [Authentication flow](Backend/Authentication-Flow.md)
- [Library data flow](Backend/Library-Data-Flow.md)
- [Metadata and artwork](Backend/Metadata-and-Artwork.md)
- [Playback data flow](Backend/Playback-Data-Flow.md)
- [WebSocket and events](Backend/WebSocket-and-Events.md)
- [Caching and storage](Backend/Caching-and-Storage.md)

## UI reference

- [Screenshots index](UI-Reference/Screenshots/README.md) — only genuine reference-app captures
- [Page inventory](UI-Reference/Page-Inventory.md)
- [Component inventory](UI-Reference/Component-Inventory.md)
- [Design tokens](UI-Reference/Design-Tokens.md)

## Migration

- [Feature comparison](Migration/Feature-Comparison.md)
- [Existing app audit](Migration/Existing-App-Audit.md)
- [Implementation roadmap](Migration/Implementation-Roadmap.md)
- [Dependency mapping](Migration/Dependency-Mapping.md)
- [Acceptance tests](Migration/Acceptance-Tests.md)

## Research evidence directories

| Path | Contents |
| --- | --- |
| `EMBY Theater GIT Clonned/emby-theater-windows/` | Windows shell clone |
| `EMBY Theater GIT Clonned/emby-theater-electron/` | Electron shell clone (also contains `libmpv/x64/mpv-win32-x64.node` and the mpv plugin UI) |
| `EMBY Theater GIT Clonned/Emby.ApiClients/` | Official C# API client clone (same commit as vendored `src/Emby.ApiClient`) |
| `EMBY Theater GIT Clonned/live-evidence/local-emby-web-4.10.3.0/` | Routes, minified web modules and settings HTML fetched read-only from the local Emby Server web client |
| `EMBY Theater GIT Clonned/live-evidence/tv-emby-media/` | `app.js`, `manifest.json`, route table fetched read-only from the URL the Electron shell actually loads |
| `EMBY Theater GIT Clonned/live-evidence/runtime-test-2026-12-20/` | Logs and helper scripts from the optional runtime launch |

## Licensing and use of reference material

- Both `emby-theater-windows` and `emby-theater-electron` ship **GPL-2.0** `LICENSE.md`
  (`emby-theater-electron/package.json` additionally declares `"license": "MIT"` — a
  discrepancy recorded, not resolved). `[SRC-WIN]` `[SRC-ELEC]`
- `Emby.ApiClients` is the official API client repository; the launcher already vendors the
  C# client verbatim with attribution in `src/Emby.ApiClient/OFFICIAL_SOURCE.md`.
- The Emby web frontend modules saved under `live-evidence/` are **Emby's copyrighted code**
  fetched for read-only research. Do not copy them, their CSS, or Emby branding/assets into
  Emby External Launcher.
- Nothing from the reference repositories was copied into `src/` during this task. Any future
  reuse must be independently implemented and licence-reviewed first.

## Related project documentation

- `Planned Features/Progess.md` — a research-task status entry was appended (no existing
  entries were changed).
- `Planned Features/Planned Implementation.md` and `Instruction.md` — unchanged; they remain
  the roadmap/rules for actual development.
