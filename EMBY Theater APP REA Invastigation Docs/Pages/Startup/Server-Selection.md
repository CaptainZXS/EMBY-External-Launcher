# Startup — Server Selection and Manual Address

Routes: `/startup/selectserver.html` (`startup/selectserver.js`), `/startup/manualserver.html`
(`startup/manualserver.js`), plus `/startup/welcome_settings.html` (`startup/welcome_settings.js`).
Evidence: `[SRC-WEB]` route objects in `app.js`, `startup/selectserver.js` (2,432 bytes),
`startup/manualserver.js` (3,088 bytes), `startup/welcome_settings.js` (1,463 bytes),
`connectionmanager.js` (`findServers`, address normalization), `apiclient.js` (`serverAddress`,
`getPublicSystemInfo`); `[SRC-ELEC]` `serverdiscovery-native.js` (UDP 7359),
`wakeonlan-native.js`; `[RUNTIME]` app automatically selected the local server and proceeded
to the sign-in screen (discovery vs default-address path not traced).

## 1. Select Server screen (`/startup/selectserver.html`)

- Route title `HeaderSelectServer`, contentPath `/list/list.html`, template list, startup flags
  (anonymous, no drawer/search/user). `[SRC-WEB]` `app.js`.
- Purpose: show available Emby servers (from LAN discovery `serverdiscovery` UDP broadcast, saved
  server records, and possibly recent manual addresses) and let the user pick one; provides
  actions for manual address entry and (when supported) wake-on-LAN.
- `startup/selectserver.js` (2,432 bytes) wires the list to server data and navigation; exact
  list item layout is `[UNVERIFIED]` (module not read line-by-line). Known capabilities from
  related code:
  - LAN discovery via `electronserverdiscovery://findservers?timeout=<ms>` →
    `serverdiscovery` AMD module (`findServers(timeoutMs)`), results parsed as JSON array of
    `{Name, Id, Address, EndpointAddress}`.
  - Saved servers from `servercredentials3` (fields include `Id`, `Name`, addresses, users).
  - After selection: public user list (`users/public`) → user choice / sign-in screen
    (`manuallogin.html?serverId=..&user=..` or `login.html`).
  - Links to manual address entry and Emby Connect (`connectlogin`).
  - Server unreachable vs invalid auth distinction handled through connection manager.

## 2. Manual Server screen (`/startup/manualserver.html`)

- `startup/manualserver.js` (3,088 bytes) + template; route startup anonymous.
- Fields: server address/URL entry (host/port, optional path) and submit; may offer protocol
  choice (http/https) or accept full URL (`[INFERRED]` from `apiclient.js` validation requiring
  `http` prefix); on submit it normalizes and probes the server:
  - `apiClient.serverAddress(val)` requires the address string to start with `http`
    (`Invalid url` otherwise);
  - `getPublicSystemInfo()` → `GET System/Info/Public` confirms an Emby server and obtains
    `Id`, `ServerName`, `Version`, then adds it to saved servers and continues.
- Errors: invalid URL format, unreachable host, non-Emby response — show message, allow retry.

## 3. Welcome settings (`/startup/welcome_settings.html`)

- `welcome_settings.html` form: heading `LetsGetSetup`, a single TV display-mode toggle
  (`chkTVDisplayMode` with `data-settingmethod="enableTVDisplayMode"` and
  `data-settingowner="layoutmanager"`, label `LabelTVDisplayMode`, help `TVDisplayModeHelp`,
  premiere container `data-showifunlocked="playback,!playback-tv"`), and **Next** button.
- Reached from Welcome only when `apphost.supports("displaymode")` and not a touch device;
  otherwise Welcome skips it (`welcome.js` `onSubmit`).
- Next advances the connection wizard (`beginConnectionWizard()`) to server selection.
- The toggle saves immediately via `autoSetting`/`autoSave` mechanisms (`[INFERRED]` from
  data attributes and Emby auto-setting behavior).

## 4. Observed runtime path `[RUNTIME]`

- After the research-only service-worker workaround, the app rendered
  `#!/startup/welcome.html`; on the subsequent capture check the location was already
  `#!/startup/manuallogin.html?serverId=<local server id>&user=<local user>` — i.e., the local
  Emby Server was found/selected automatically and the sign-in screen for its prefilled user
  appeared. Whether this came from UDP discovery, a localhost fallback, or saved-address probing
  was not traced. No manual selection was performed.

## 5. Current launcher (baseline)

- Setup view requires typing/editing the server URL (`SetupViewModel` `Url`/editor fields,
  `TryValidateUrl` + `CheckInsecurePolicy` + `EmbyApiClient.NormalizeUrl`). Saved profiles are
  listed for quick selection. No LAN discovery / server list; no Wake-on-LAN; no separate manual
  server page.
- URL validation (`EmbyApiClient.NormalizeUrl/TryValidateUrl`): accepts `http`/`https`, host,
  optional port/path prefix, rejects empty/invalid; optional insecure-HTTP confirmation.

## Implementation Blueprint for Emby External Launcher

- **Add discovery to Setup (Phase 1):** "Find servers on network" button in `SetupView.xaml`
  bound to `SetupViewModel.DiscoverServersCommand`:
  - call new `ServerDiscoveryService.DiscoverAsync(TimeSpan.FromSeconds(3), ct)` (UDP 7359,
    see `../Connections/Server-Discovery.md` blueprint);
  - populate `DiscoveredServers` list (name, address, version after optional `ProbeServerAsync`);
    clicking one fills the URL editor (and suggests profile name = server name) or directly
    verifies/connects if auth info already stored; ignore duplicates of saved profiles (match
    by `ServerId` after probe or normalized URL);
  - show busy state + "No servers found — enter the address manually" after timeout; do not
    block the rest of Setup while scanning.
- **Manual URL remains primary:** keep URL field with inline validation message
  (`TryValidateUrl`); `CheckInsecurePolicy` prompt for http on non-loopback addresses; on
  Verify/Connect probe `/System/Info/Public` first to populate `ServerName`/`ServerVersion`/
  `ServerId` and confirm it is an Emby server before claiming success.
- **ViewModel additions (`SetupViewModel`):** `DiscoveredServers`
  (`ObservableCollection<DiscoveredServerRow>`), `IsDiscovering`, `DiscoveryMessage`,
  `DiscoverServersCommand`, `CancelDiscoveryCommand`, `PickDiscoveredServerCommand`,
  `ProbeServerAsync` usage. Keep existing profiles editor intact.
- **No TV display-mode onboarding** in the launcher; skip welcome_settings equivalent. If a
  future TV mode toggle is added, place it in Settings (Display), not startup.
- **Tests:** unit test discovery parsing/timeout with local UDP stub (shared with
  `ServerDiscoveryService` tests); ViewModel test selecting discovered server fills URL/name
  and probe sets identity; invalid URL shows validation error; unreachable server shows
  unreachable (not invalid credentials); no duplicate profile creation for same probe result.
