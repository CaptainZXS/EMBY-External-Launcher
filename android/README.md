# Emby Remote Android App

Android WebView remote and library browser for Emby External Launcher.

## Connection wizard

1. **Find your Emby server** — automatically broadcasts the real Emby LAN
   discovery probe (`"who is EmbyServer?"`, UDP 7359) and lists discovered
   servers. Previous / Skip are centered; tapping a server validates it with
   `GET /System/Info/Public` and continues to login.
2. **Manual address** — opened with Skip; enter `http://192.168.0.104:8096`
   (host:port also accepted). The address is validated via the real Emby public
   info endpoint before continuing.
3. **Sign in** — username/password are authenticated against the selected Emby
   server through the existing Windows receiver backend (`RemoteAuthService` +
   official `EmbyApiClient`, now accepting the selected `serverUrl` over HTTP/WS
   auth). The Windows Emby Remote receiver is discovered automatically in the
   background (UDP 8765) to preserve remote-control features.
4. **Persistent session** — selected server config and receiver token are saved
   in localStorage; the Emby access token is stored only in Android Keystore
   (`EmbySessionStore`). Restart reconnects with the saved token and validates
   the Emby session without asking credentials; expired sessions open the login
   step with a clear error; offline sessions retry on reconnect.

## Emby login (native Android authentication)

- The login wizard authenticates **directly against the selected Emby server**
  through the native `EmbyAuthClient` (Android bridge
  `authenticateEmby(serverUrl, username, password, callbackId)`):
  1. validates/normalizes the URL and probes `GET /System/Info/Public`
     (reachability + Emby identification before any password is sent);
  2. posts `POST /Users/AuthenticateByName` with JSON
     `{"Username": "...", "Pw": "..."}` and the required
     `X-Emby-Authorization` client/device headers;
  3. validates the returned access token with `GET /Users/{userId}`;
  4. stores the session in Android Keystore (`EmbySessionStore`, AES-GCM); the
     token never enters JavaScript.
- Login failures are mapped distinctly: `AUTH_FAILED` (invalid credentials),
  `FORBIDDEN_USER`, `EMBY_TIMEOUT`, `EMBY_UNAVAILABLE` (network/DNS/refused),
  `EMBY_TLS_ERROR`, `EMBY_SERVER_ERROR`, `NOT_EMBY`, `RATE_LIMITED`,
  `EMBY_CLEARTEXT_BLOCKED`, `INVALID_SERVER`, `CANCELLED`.
- Native requests use 8s connect / 12s read timeouts; JS cancels the native job
  on timeout (`cancelEmbyAuth` disconnects the active connection) instead of
  waiting on an unbounded request.
- The Windows receiver link is established separately after Emby login succeeds
  (`RemoteAuthService` / `EmbyApiClient` now omit a redundant third
  `/System/Info` request, honor cancellation promptly and map timeout/TLS/server
  errors accurately). A PC receiver timeout/auth error never clears a valid
  direct Emby session or reopens the login wizard. Secure sessions restore on
  app restart without asking credentials.

## Refresh Emby Library (Settings)

- **Settings → Emby Library → Refresh Emby Library** triggers the official
  server library scan (`POST /Library/Refresh`, same action as Emby Dashboard →
  Library → Scan Libraries) through the existing authenticated native Emby
  bridge.
- Before triggering, the app checks `GET /ScheduledTasks`; if the
  `RefreshLibrary` / "Scan media library" task is already running it attaches
  to that task instead of sending a duplicate scan. Rapid duplicate clicks are
  also rejected and the button is disabled while active.
- **Live progress:** the app polls `GET /ScheduledTasks` and reads the real
  task state and `CurrentProgressPercentage`. The progress bar is determinate
  only when the server supplies a percentage; otherwise it is indeterminate and
  percentage/ETA remain unavailable. Estimated remaining time is derived only
  from the server-reported percentage and measured elapsed time and is labelled
  as an estimate. Stages shown: Scanning library, Refreshing metadata,
  Updating artwork & caches, and Synchronizing app library (only when app sync
  actually runs after server completion).
- **Completion sync:** clears the native 24 MB artwork LRU cache
  (`AndroidRemote.clearEmbyImageCache()`), increments the artwork cache-busting
  revision, reloads the current library view/metadata via `forceRefresh()`,
  rerenders the grid, and displays a clear success or failure message.
- **Failures:** distinguishes Emby administrator permission required (403),
  expired session (401), server task failure/cancel with server error message,
  and network interruptions (retries poll with backoff without re-POSTing the
  scan; persistent loss reports a clear failure and stops).
- **Tests:** `node tests/RemoteLibraryTests/library_refresh.test.js` (9 checks)
  and UI integration in `native_auth_player.test.js`; verified live against
  Emby 4.11.0.3 `POST /Library/Refresh` (204) with real scheduled task progress
  percentages observed during a running scan.

## Premium in-app video player

- Tapping a playable video item in **Select from Library** launches the native
  Android **Media3/ExoPlayer 1.7.1** full-screen player (`PlayerActivity`).
  Audio items keep the existing PC playback handoff; remote controls and the
  library WebView state remain intact when the player closes.
- **Streaming:** resolves the item via Emby
  `GET /Users/{userId}/Items/{id}` and `POST /Items/{id}/PlaybackInfo`; uses
  DirectPlay/DirectStream URLs or transcoded HLS (`master.m3u8`) with
  `X-Emby-Token` headers, emitting playback start/progress/pause/seek/stop to
  `/Sessions/Playing`, `/Sessions/Playing/Progress` and
  `/Sessions/Playing/Stopped`. Resume position uses
  `UserData.PlaybackPositionTicks`; network interruption shows a retry overlay
  and resumes from the last known position.
- **Controls:** play/pause, timeline with current/total time, ±10s seek, volume
  slider + mute, audio track selection, subtitle selection/Off and ±100ms
  subtitle sync offset, playback speed 0.5x–2x, previous/next episode, chapter
  navigation, fullscreen/immersive toggle, buffering spinner and display aspect
  modes (Fit default / Zoom / Stretch).
- **Dedicated rotation button:** sets explicit portrait/landscape orientation
  regardless of sensor/auto-rotate; activity handles configuration changes
  without recreating playback and restores the original requested orientation
  when exiting.
- **Glass controls:** translucent dark glass buttons/panels with gradient
  scrims, auto-hide after 3.5s during playback, tap to reveal.

## Launcher icon

Debug and Release APKs use the root `Assets/Icon.png` artwork. `mipmap-*`
`ic_launcher.png`, `ic_launcher_round.png` and adaptive `ic_launcher_foreground.png`
are generated from that source file (unmodified); adaptive XML uses
`@mipmap/ic_launcher_foreground` with a white background.

## Live video background and glass appearance

- The Android remote can show the video currently playing on the Windows PC
  as a full-screen background behind translucent glass controls (remote
  buttons, navigation, volume/media panels, touchpad/input surfaces and
  actions). A dark scrim and text shadows keep labels/icons readable at every
  supported opacity.
- **Settings → Appearance → Background Appearance** provides a **Live video
  background** enable/disable toggle and a **Glass opacity** slider (25%–95%).
  Changes apply immediately via the `--glass-opacity` CSS variable and persist
  in localStorage (`mediaRemote.background.enabled`,
  `mediaRemote.glass.opacity`) across restarts. The legacy connection wizard
  remains available from the Appearance sheet's Connection section and the
  status pill.
- The Windows receiver exposes authenticated low-resolution preview endpoints:
  `GET /api/live/info` (capability metadata included as `playback.livePreview`
  in status/ready/command payloads) and `GET /api/live/frame` (480px-wide JPEG
  snapshot at 2 fps with `X-Preview-Item-Id`, `X-Preview-Position-Ticks`,
  `X-Preview-Frame-Id`, `X-Preview-Width/Height`, `X-Preview-Source` headers and
  CORS expose headers). Internal LibVLC playback snapshots the actual desktop
  video renderer; external player playback uses a muted hidden LibVLC preview
  renderer synchronized to the external player's reported media, position,
  play/pause and seek state. Preview never reports Emby progress or creates a
  second playback session, and releases external preview resources after 4
  seconds without requests.
- The Android app polls frames only while foregrounded (including the native
  `MainActivity.onPause/onResume` lifecycle bridge), connected/authenticated,
  feature enabled, outside the Library view, and video playback is active. It
  follows play, pause (holds the paused frame and stops polling), seek, resume,
  media changes (clears old frame, ignores late frames for previous media),
  stop, and connection loss; network failures back off exponentially, clear
  the stale frame after repeated failures and recover automatically. Unsupported
  preview responses (audio-only, stopped, unavailable, unauthorized) are
  handled gracefully.
- **Library artwork, posters and thumbnails are unaffected:** opening the
  library clears and stops the live background, and library tiles/artwork are
  explicitly excluded from glass/transparency changes.

## Select from Library

- The remote interface exposes **Select from Library** (kept separate from the
  keyboard/touchpad remote; Android back returns through library selection).
- Libraries come from `GET /Users/{userId}/Views`; collections use
  `GET /Users/{userId}/Items` with polished hierarchy rules (Movies, TV Shows →
  Seasons → Episodes, Music artists → albums → tracks, folders), 60-item
  pagination and nested breadcrumb navigation.
- Artwork uses real Emby image tags through the native `/emby-image` proxy
  (`X-Emby-Token` added natively, 24 MB LRU cache). Grid sizes Medium / Large /
  Extra Large keep artwork aspect ratio and cap the visible grid at 2×2 with
  scrolling for the rest.
- The authenticated Emby access token returned by the receiver after the
  existing username/password sign-in is stored only in native
  `EmbySessionStore` (Android Keystore AES-GCM) and reused through the native
  `embyRequest` bridge; it is never written to localStorage or logged.
- **Sort / Shuffle:** the library toolbar has Name (default) and Shuffle sort
  options. Selecting Shuffle fetches the entire current library/folder (all
  pages), shuffles every item, pages the shuffled result in 60-item slices, and
  displays a Shuffle button that generates a fresh random order of the complete
  collection on every press. Works for Movies, TV Shows/Seasons/Episodes,
  Music artists/albums/tracks and folders.
- Tapping a playable video/audio item sends `playItem` to the Windows receiver,
  which launches the configured external player (PotPlayer recommended) or the
  in-app player. External Player settings (`playerSettings`/`setPlayerSettings`)
  show PotPlayer as recommended with the official https://potplayer.tv/ link,
  detection, manual path and enable toggle.
- Logic tests (run from the repo root):
  - `node tests/RemoteLibraryTests/remote_library.test.js` (20 checks)
  - `node tests/RemoteLibraryTests/connection_wizard.test.js` (5 behavioural checks of the real WebView scripts)
  - `node tests/RemoteLibraryTests/live_background.test.js` (9 checks for sync, pause/resume/seek/media changes, failures, opacity persistence)
  - `node tests/RemoteLibraryTests/live_background_ui.test.js` (3 UI-level checks of the real WebView scripts)
  - `node tests/RemoteLibraryTests/native_auth_player.test.js` (8 checks for native Emby sign-in, error classification, secure restore, settings refresh UI, and Media3 player wiring)
  - `node tests/RemoteLibraryTests/library_refresh.test.js` (9 checks for Emby library scan trigger, real task progress, no invented ETA/percentage, duplicate prevention, network failure handling and app sync)
- APK outputs: `android/app/build/outputs/apk/debug/app-debug.apk` and
  `android/app/build/outputs/apk/release/app-release.apk` (signed release when
  signing credentials are configured, otherwise `app-release-unsigned.apk`);
  copies in `artifacts/apk/`.

## Release signing (author credentials)

- Release APKs are signed with the author release key (`CN=CaptainZXS,
  OU=Emby External Launcher, O=CaptainZXS, C=US`, alias `emby-release`,
  RSA 2048, certificate SHA-256
  `32961903217e8ba209d3a20028e879bc878ee5199637fa33185e34468c6bf792`).
  Gradle uses APK Signature Scheme v2; verified with `apksigner verify --verbose
  --print-certs`.
- Signing configuration (`android/app/build.gradle.kts`) reads
  `android/keystore.properties` (gitignored) or environment variables
  `EMBY_RELEASE_KEYSTORE`, `EMBY_RELEASE_STORE_PASSWORD`,
  `EMBY_RELEASE_KEY_ALIAS`, `EMBY_RELEASE_KEY_PASSWORD`. Copy
  `android/keystore.properties.example` to `android/keystore.properties` and
  point `storeFile` at the release keystore. The keystore and passwords are
  never committed to git; `android/keystore/` and `keystore.properties` are
  gitignored. Local backups are kept in
  `%USERPROFILE%\.android\emby-launcher-release.jks` and
  `%USERPROFILE%\.android\emby-launcher-release.properties`.
- Without signing credentials a release build still produces an unsigned APK
  (for CI/build checks only); attach only the signed `app-release.apk` to a
  public release.

## Integration

- The app sends **logical action IDs** with `{"type":"command","command":"play.toggle"}`.
  Windows looks up the user's saved key binding in **Settings → Remote Controls**
  and injects that key combination into the currently focused application.
- The Windows server pushes `{"type":"bindings","commands":{...}}` whenever bindings are
  saved, so the Android UI updates its shortcut hints without rebuilding the APK.
- The **Mouse** button opens a full-screen touchpad over the entire screen:
  - move finger = relative Windows cursor movement (batched with `requestAnimationFrame`)
  - tap = left click, double tap = double click
  - hold = press-and-hold drag (`leftDown`, move, `leftUp`)
  - two-finger vertical drag = mouse wheel scroll
  - dedicated **Right click** control and **Exit** button
- Mouse messages use the separate protocol `{"type":"mouse","action":"...", ...}`.
  Supported actions: `move` (`dx`,`dy`), `leftClick`, `rightClick`, `doubleClick`,
  `middleClick`, `leftDown`, `leftUp`, `rightDown`, `rightUp`, `wheel` (`delta`).
- Discovery uses UDP 8765 (`who is EmbyLauncherRemote?`) through a native Kotlin
  bridge, and sign-in uses the Emby account form against the in-process Windows server.

## Build

Requirements: JDK 17–21, Android SDK platform 36, build-tools 35+, Gradle 8.14+.

```powershell
$env:JAVA_HOME = 'C:\Users\DELL\Tools\jdk21\jdk-21.0.13.1+2'
$env:ANDROID_HOME = 'C:\Users\DELL\Tools\android-sdk'
$env:ANDROID_SDK_ROOT = 'C:\Users\DELL\Tools\android-sdk'
cd android
gradle --offline --no-daemon assembleDebug assembleRelease
```

Outputs:

- `android/app/build/outputs/apk/debug/app-debug.apk` (debug-signed)
- `android/app/build/outputs/apk/release/app-release.apk` (author-signed
  release with `android/keystore.properties`)

Repository integration copies:

- `artifacts/apk/EmbyRemote-debug.apk`
- `artifacts/apk/EmbyRemote-release.apk` (signed release; also published as
  `EmbyRemote.apk` in the GitHub release)
