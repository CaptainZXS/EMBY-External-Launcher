# Startup Screens — Overview

Startup routes belong to the hosted web client's `section:"startup"` routes (anonymous,
`startup:true`, no drawer/search/user buttons). Evidence: `[SRC-WEB]` route objects in `app.js`,
`startup/*.js|html` modules downloaded under
`EMBY Theater GIT Clonned/live-evidence/local-emby-web-4.10.3.0/modules/startup/`;
`[RUNTIME]` genuine launch of the reference Electron shell (unmodified `emby-theater-electron`
main + bundled Electron 8.5.2) observed on 2026-12-20; `[SRC-ELEC]` `main.js`, `apphost.js`.

## Routes discovered

| Route | Controller | Purpose |
| --- | --- | --- |
| `/startup/welcome.html` | `startup/welcome.js` | Welcome screen with intro + Next; captured genuine screenshot |
| `/startup/welcome_settings.html` | `startup/welcome_settings.js` | Initial display-mode choice (`LabelTVDisplayMode` toggle); shown after Next when `apphost.supports("displaymode")` and not touch |
| `/startup/selectserver.html` | `startup/selectserver.js` | Server list/selection (LAN discovery + saved servers), title `HeaderSelectServer` |
| `/startup/manualserver.html` | `startup/manualserver.js` | Enter server address manually |
| `/startup/manuallogin.html` | `startup/manuallogin.js` | Username/password sign-in for a selected server (observed) |
| `/startup/login.html` | `startup/login.js` | Login screen (list template); alternative sign-in route |
| `/startup/connectlogin.html` | `startup/connectlogin.js` | Emby Connect sign-in |
| `/startup/connectsignup.html` | `startup/connectsignup.js` | Emby Connect account signup |
| `/startup/forgotpassword.html` | `startup/forgotpassword.js` | Password reset request |
| `/startup/forgotpasswordpin.html` | `startup/forgotpasswordpin.js` | Redeem password reset PIN |

All startup routes set `templateType:"settings"` except `login.html` (list template), with
`anonymous:true`, `startup:true`, `defaultTitle:true`, `clearBackdrop:true`,
`adjustHeaderForEmbeddedScroll:true`, `drawer:false`, `searchButton:false`, `userButton:false`.
`[SRC-WEB]` `app.js` route objects.

## Observed runtime sequence `[RUNTIME]`

1. Combined runtime: copied `emby-theater-electron` app files into an `electronapp` directory,
   added the Windows repo's `electronapp/libmpv` files and Electron 8.5.2 runtime, launched
   `electron.exe <app> <userData> <cec> <mpv>` (the documented Windows-host argv layout).
2. Window opened ("Emby" title, 1280×720, frameless/transparent), console showed only Electron
   security warnings. Hosted `https://tv.emby.media/index.html?autostart=false` (v26.0.58)
   loaded the splash only: `apploader.js` was waiting on `navigator.serviceWorker.ready`; the
   worker stayed `installing` under Electron 8.5.2 (inspection via DevTools Protocol: cache keys
   `embyappinfo`, `sw-precache-v3-emby-https://tv.emby.media/`; registrations showed
   `installing`, `active:null`).
3. Research-only workaround (not a product change): over DevTools Protocol, unregister service
   workers, block `*serviceworker.js*`, reload. The hosted app then initialised (`Emby.App.start`
   from injected `appStartInfo`), navigated to `#!/startup/welcome.html` and rendered the welcome
   screen. Genuine screenshot: `../../UI-Reference/Screenshots/startup-welcome.png`.
4. Shortly after, the app automatically moved to
   `#!/startup/manuallogin.html?serverId=<local server id>&user=<local user>` (the local Emby
   Server was discovered/selected automatically); DOM text: "Sign in to <server name>",
   Username (prefilled), Password, note about startup behaviour settings, Sign In, Cancel,
   Forgot Password?, Change Server. No credentials were entered; screenshot not retained
   (contains local machine/user names).
5. After stopping research, Electron was closed; no authenticated Home capture was performed.

## Screenshot and evidence references

- Welcome screen: `UI-Reference/Screenshots/startup-welcome.png` (real hosted frontend 26.0.58
  rendered in reference Electron shell; window controls visible top-right, logo top-left).
- Runtime logs/scripts: `EMBY Theater GIT Clonned/live-evidence/runtime-test-2026-12-20/README.md`.

## Documents

- [Welcome](Welcome.md)
- [Sign-In](Sign-In.md)
- [Server Selection and Manual Address](Server-Selection.md)

## Implementation Blueprint for Emby External Launcher

- **Current equivalent:** `Views/SetupView.xaml(.cs)` + `SetupViewModel` (`AppViewModels.cs:453+`)
  for server profiles, auth method, verification/connect; `MainViewModel` navigates to `Setup`
  (AppPage.Setup) when no session/profile or after disconnect. `DashboardViewModel` user
  selection covers multi-user API-key case.
- **Do not reproduce the welcome/onboarding wizard unless product wants it**; the launcher's
  setup page already serves the same purpose for a desktop companion. High-value parity items:
  LAN discovery results in Setup, clear unreachable-vs-invalid messaging, user selection,
  optional first-run short welcome text explaining external playback settings. See each
  document's blueprint for exact work and tests.
