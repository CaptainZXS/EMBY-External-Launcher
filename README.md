# EMBY External Launcher

A Windows desktop client (WPF, .NET 8) for browsing an Emby server and launching
media in an external player (MPC-HC, VLC, mpv or a custom executable).

## Projects

| Project | Purpose |
| --- | --- |
| `src/EmbyLauncher.App` | WPF desktop application (views, view models, theme) |
| `src/EmbyLauncher.Core` | Emby REST/WebSocket client, settings, media resolution and player adapters |
| `tests/EmbyLauncher.Tests` | Test/console host |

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

## Configuration and credentials

Settings are stored in `%APPDATA%\Emby External Launcher\settings.json`.
Passwords, API keys and access tokens are stored separately in a DPAPI-encrypted
file (`secrets.dat`) and are never written to logs. Log entries are redacted
before they are persisted.

## Notes

- API access does not imply filesystem access. Media paths are mapped or, when
  not locally reachable, played through Emby HTTP streaming.
- The application talks to the server through `ConnectionManager`; views never
  call the REST client directly.
