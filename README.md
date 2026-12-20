# EMBY External Launcher

A Windows desktop client (WPF, .NET 8) for browsing an Emby server and launching
media in an external player (MPC-HC, VLC, mpv or a custom executable).

## Projects

| Project | Purpose |
| --- | --- |
| `src/EmbyLauncher.App` | WPF desktop application (views, view models, theme) |
| `src/EmbyLauncher.Core` | Connection/auth facade, settings, media resolution, server administration and player adapters |
| `src/Emby.ApiClient` | Official Emby C# API client (vendored from `MediaBrowser/Emby.ApiClients`) |
| `tests/EmbyLauncher.Tests` | Test/console host |

## Planning and tracking

The implementation roadmap, live progress and development rules live in the
`Planned Features` folder:

| File | Purpose |
| --- | --- |
| `Planned Features/Planned Implementation.md` | Complete planned implementation and development roadmap |
| `Planned Features/Progess.md` | Implemented, partially implemented, remaining, blocked and verification status (filename spelling is intentional) |
| `Planned Features/Instruction.md` | Permanent instructions for future AI coding agents |

Keep these documents synchronized: the roadmap describes what should be built,
`Progess.md` records what has actually been built and tested, and
`Instruction.md` defines how development must be performed.

## Requirements

- Windows 10 or later
- .NET 8 SDK (build) and the .NET 8 Desktop Runtime (run)

## Build and run

```powershell
dotnet build EmbyExternalLauncher.slnx -c Debug
```

### Development workflow

Double-click `Start Emby Client DEV.bat` (or run it from a terminal). It:

1. switches to the project root,
2. publishes the latest source in the **Debug** configuration,
3. stops if compilation fails (no stale executable is launched),
4. launches the freshly built executable,
5. keeps the console open if an error occurs.

| Output | Location |
| --- | --- |
| Debug executable | `artifacts\debug\EmbyLauncher.App.exe` |
| Debug logs | `artifacts\debug\logs\launcher.log` |
| Build log | `artifacts\debug\logs\build.log` |
| Release output | `artifacts\release\` |

Debug and Release outputs are kept in separate directories. Producing a Debug
build never touches the Release build.

## Application sections

- **Home** – welcome header, My Libraries, Continue Watching, Recently Added,
  Favorites and Recently Watched. Every section can be toggled and reordered.
- **Libraries** – hierarchical browser (library → show → season → episode,
  movies, music), with search, sorting, type/played/favorite/genre/year
  filters, pagination and grid/list views.
- **Search** – server-side search across movies, shows, episodes, music and
  people.
- **Details** – artwork, overview, ratings, cast/crew, studios, file and stream
  information (resolution, codecs, bitrate, frame rate, audio/subtitle tracks),
  plus play/favorite/watched actions.
- **Settings** – a three-group settings center (Emby web settings, user
  preferences, Emby server settings) with a secondary sidebar.

## Playback

Normal video and audio playback runs **inside the application** through a
single LibVLC engine (`LibVLCSharp` 3.10.2 with `VideoLAN.LibVLC.Windows`
3.0.24). The video player offers seek, volume/mute, audio/subtitle track
selection, fullscreen and keyboard controls; the music player offers a queue,
shuffle/repeat and a compact mini-player that keeps playing while you browse.
External players (MPC-HC, VLC, mpv, custom) remain available as an opt-in
setting.

Playback is split into `MediaSourceResolver` (verified Emby URLs and track
metadata), `PlaybackSessionManager` (start/progress/stop reporting) and
`IPlaybackEngine`/`PlaybackEngineRouter` (one active in-app engine). See
`Planned Features/Planned Implementation.md` §15 and `Progess.md` §G.

## Emby API client

All REST calls go through the official Emby C# client
(`src/Emby.ApiClient`, client version 4.10.2.0, built for Emby Server
4.10.2.0; the local 4.10.x server is protocol-compatible). Authentication uses
the official authenticators:

- `EmbyApiKeyAuthenticator` for API keys (`X-Emby-Token`),
- `EmbyPasswordAuthenticator` for username/password sign-in,
- `EmbyKnownTokenAuthenticator` for restoring a saved access token.

API keys and user access tokens are tracked separately
(`EmbyCredentialKind`) and stored in separate credential-bundle fields.
`ConnectionManager` owns one client instance per active server profile, so
multiple saved servers never share an API client.

### User identity

An API key is a server-level credential and does not identify a user. The
launcher therefore:

1. uses an explicitly stored user id when one exists,
2. otherwise selects the only user when the server has exactly one,
3. otherwise asks the user to choose in the UI (the first of several users is
   never assumed).

Password sign-in takes the authenticated user directly from Emby's
`/Users/AuthenticateByName` response.

The official C# client does not include a WebSocket client, so
`WebSocketManager` remains a small isolated extension for the documented
`/embywebsocket` channel (including automatic reconnection and remote-logout
detection). Direct-stream and transcode URLs for the external player, and
image URLs, are composed by the launcher because an external player needs a
URL rather than an in-process response.

## Configuration and credentials

Settings are stored in `%APPDATA%\Emby External Launcher\settings.json`.
Passwords, API keys and access tokens are stored separately in a DPAPI-encrypted
file (`secrets.dat`) and are never written to logs. Log entries are redacted
before they are persisted.

Local preferences (appearance, home layout, playback, subtitles, notifications,
keyboard shortcuts) are persisted in the same settings file. Server-side
changes are made through Emby's API and are clearly separated from local
preferences in the Settings UI.

## Tests

```powershell
dotnet run --project tests\EmbyLauncher.Tests\EmbyLauncher.Tests.csproj -c Debug
```

Against a live server on `http://127.0.0.1:8096` (override with `EMBY_TEST_URL`)
the suite also runs the
read-only data pipeline checks. Set `EMBY_TEST_SAVED_PROFILE=1` to use the
credential already stored by the desktop app (never printed), or
`EMBY_TEST_API_KEY` / `EMBY_TEST_USER` + `EMBY_TEST_PASSWORD` to supply one.
Set `EMBY_TEST_INTERNAL_PLAYBACK=1` with a saved profile to open a real Emby
stream in the internal LibVLC engine and verify playback plus progress sync.

## Notes

- API access does not imply filesystem access. Media paths are mapped or, when
  not locally reachable, played through Emby HTTP streaming.
- The application talks to the server through `ConnectionManager`; views never
  call the REST client directly.
