# Screenshots — Index and Provenance

Only **genuine reference-application screenshots** are stored here. No generated mock-ups and no
screenshots of the current launcher are kept in this folder.

| File | Screen | How it was captured | Notes / privacy |
| --- | --- | --- | --- |
| `startup-welcome.png` | Startup welcome (`#!/startup/welcome.html`) | 2026-12-20, real `emby-theater-electron` 3.0.21 shell + Windows repo bundled Electron 8.5.2, loading the real hosted frontend `https://tv.emby.media/index.html?autostart=false` (v26.0.58). Captured via Chromium DevTools Protocol `Page.captureScreenshot` from the running Electron page after a research-only service-worker workaround (see `../../00-Research-Overview.md` §2.6 and `../../EMBY Theater GIT Clonned/live-evidence/runtime-test-2026-12-20/README.md`). | No personal data. Shows the real startup screen; window is 1280×720 as configured by `main.js` defaults. |

## Screens captured but intentionally not retained

| Screen | Reason |
| --- | --- |
| Splash screen under Electron 8.5.2 | Research scratch capture removed with the temp runtime directory; described in `00-Research-Overview.md` and runtime README. |
| Sign-in screen (`#!/startup/manuallogin.html?serverId=...&user=...`) | Observed via DOM text and genuine render, but screenshot contains the local machine/server and user name; not retained to avoid encoding local environment details in docs. Documented in `Pages/Startup/Sign-In.md`. |
| Authenticated screens (Home, Libraries, Details, Search, Settings, Playback) | Not captured. They require signing in with a real user account; this research intentionally did not use the local user's credentials or browse private library content. Documented from fetched frontend code. |
| Desktop screenshots from `CopyFromScreen` | Discarded; one captured unrelated desktop windows (private). Only window/page captures are used. |

## Reproducing the runtime capture (for a future agent)

The runtime test used a temp directory containing:

1. `electronapp/` = copy of `EMBY Theater GIT Clonned/emby-theater-electron/*` plus the Windows
   repo's `Emby.Theater/electronapp/*` (`filesystem.js`, `libmpv/*`, `scripts/windowsync.js`).
2. `electron/` = copy of `EMBY Theater GIT Clonned/emby-theater-windows/Emby.Theater/x64/electron/*`
   (Electron 8.5.2).
3. Launch: `electron.exe "<electronapp>" "<userdata>" "<cec-client.x64.exe>" "<mpv.exe>" --remote-debugging-port=9223`
   (quoted args; unquoted paths with spaces break app resolution).
4. At splash, connect to `http://localhost:9223/json`, unregister service workers via
   `Runtime.evaluate`, block `*serviceworker.js*` with `Network.setBlockedURLs`, `Page.reload`,
   wait for `location.hash` to contain `welcome.html` and body text "Welcome to Emby"; then
   `Page.captureScreenshot`.
5. Stop Electron afterwards. Scripts saved under
   `EMBY Theater GIT Clonned/live-evidence/runtime-test-2026-12-20/`.

Limitation: this proves the reference shell launches and renders the hosted startup route; it
does not prove playback or library browsing (needs a login and was not attempted).
