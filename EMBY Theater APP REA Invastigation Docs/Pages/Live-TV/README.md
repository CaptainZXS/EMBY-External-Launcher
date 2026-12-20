# Live TV — Reference Documentation

Status: **route/API-level documentation only.** The web client's Live TV modules
(`livetv/livetv.js/html`, `tvguide`, `recordingCreator`, etc.) were downloaded only partly or not
inspected line-by-line. No Live TV data was accessed (requires authenticated user and server
Live TV configuration). All UI details beyond verified routes/API names are marked `[UNVERIFIED]`.

Evidence: `[SRC-WEB]` routes `/livetv` (`contentPath:"/livetv/livetv.html"`,
`controller:"livetv/livetv.js"`, title `LiveTV`), `/livetvsetup`,
`/livetvsetup/guideprovider.html`, `/livetvsetup/livetvtuner.html`, drawer entries from
`getAdminMenuItems` (`Live TV` → `/livetvsetup`), `hometab.js` (`onnow` sections get Live TV
route href and `ShowLiveTVButtons`; `appRouter.getRouteUrl("livetv", {serverId, section:"onnow"})`),
`home_horiz/home.js` (`livetv` tab → `livetv/suggestions.js`), `inputmanager.js` commands (`guide`,
`recordedtv`, `livetv`, `record`, `channelup`, `channeldown`, `nextchapter` etc.),
`videoosd.html` classes (`btnRecord`, `btnChapters`), import map modules:
`tvguide`/`guide`, `guide-settings-dialog` (`modules/emby-elements/guide/guide.js`,
`guide-settings.js`), `recordingButton`, `recordingEditor`, `seriesRecordingEditor`,
`channelRecordingCreator`, `recordingFields`, `playerStats`; `[SRC-API]` `LiveTvServiceApi.cs`
(362,713 bytes — the largest generated service), `Model/LiveTv*.cs`, `Model/GuideInfo` info in
`GetLivetvGuideinfo`, `GetLivetvInfo`, `GetLivetvChannels`, `GetLivetvPrograms`,
`GetLivetvRecommendedPrograms`, `GetLivetvRecordings`, `GetLivetvTimers`,
`GetLivetvSeriestimers`, `GetLivetvListingproviders*`, `GetLivetvTunerhosts`,
`GetLivetvChannelmappings`, `GetLivetvChanneltags*`, `GetLivetvFolder`, `GetLivetvManageChannels`,
etc. Current launcher `ServerAdministrationService.GetLiveTvInfoAsync`/`GetTunerHostsAsync`
(read-only info only; `Progess.md` A.10) and `Planned Implementation.md` §14 lists Live TV guide
as future.

## Routes (hosted web client)

| Route | Controller | Purpose |
| --- | --- | --- |
| `/livetv` | `livetv/livetv.js` | Live TV home: tabs/sections such as On Now, Guide, Channels, Recordings, Series/Programs (typical Emby Live TV layout `[INFERRED]`; exact tabs in `livetv/livetv.js` not read) |
| `/livetvsetup` | `livetvsetup/livetvsetup.js` | Admin: Live TV setup (tuner hosts, guide providers, channel mappings) |
| `/livetvsetup/guideprovider.html` | `livetvsetup/guideprovider.js` | Add/edit EPG guide provider |
| `/livetvsetup/livetvtuner.html` | `livetvsetup/livetvtuner.js` | Add/edit tuner host |
| `/tv` | `tv/tv.js` | TV shows library (not Live TV) |
| `/guide` (route name `guide` used via `showGuide()`; actual path from appRouter dynamic route) | guide module | Full EPG grid (`tvguide` component) |
| `/recordedtv` (via `showRecordedTV()`) | — | Recordings list |
| item/details (`/item?id=...`) | `item/item.js` for channels/programs/recordings | Channel/program/recording details and playing |
| `/videoosd` | `videoosd/videoosd.js` | Live playback OSD with `btnRecord`, channel up/down |

## Verified client capabilities tied to Live TV

- **Input commands:** `guide` → `appRouter.showGuide()`; `recordedtv` → `showRecordedTV()`;
  `livetv` → `showLiveTV()`; `channelup`/`channeldown` → channel change (if current item
  `Type === "TvChannel"`, `modules/channelchanger/channelchanger.js`; else
  `playbackManager.channelUp/Down`); `record` command exists in mapping (no global action in
  `handleCommand` — handled by page/OSD); `nextchapter`/`previouschapter` etc.
  `[SRC-WEB]` `inputmanager.js`
- **OSD:** `btnRecord` present in `videoosd.html`; `playerStats` module in import map.
- **Home:** `onnow` sections link to `/livetv?section=onnow`; horizontal TV home has Live TV tab
  (`livetv/suggestions.js`); drawer "Live TV" entry is admin setup link (`/livetvsetup`).
- **Settings:** Notifications page has TV/recordings related event types; Player settings include
  `PreferDirectStreamLiveTV` ("Prefer direct stream for Live TV" + help) on App Playback page;
  recording dialogs exist (single/series/channel recording creators).
- **Player/streaming:** Live TV channels are playable items (`TvChannel`); playback goes through
  the same `playbackManager` → `PlaybackInfo` → libmpv pipeline; `recordingCreator` etc. use
  Live TV endpoints to schedule.

## Official C# API surface selected (generated `LiveTvServiceApi`)

Representative methods (first parameter list shortened where huge):
- `GetLivetvInfo()` → Live TV configuration/enabled info (`LiveTvLiveTvInfo`: IsEnabled,
  EnabledUsers, Services, TunerHosts?).
- `GetLivetvGuideinfo()` → guide refresh time and info.
- `GetLivetvChannels(...)` → `QueryResultBaseItemDto` of channels (many item-query params).
- `GetLivetvChannelsById(id, userId)`, `GetLivetvChanneltags`, `GetLivetvChanneltagsPrefixes`.
- `GetLivetvPrograms(...)` (returns Object in generated signature), `GetLivetvProgramsRecommended(...)`.
- `GetLivetvEPG(...)` → `QueryResultApiEpgRow` (guide rows).
- `GetLivetvRecordings(...)`, `DeleteLivetvRecordingsById(id)`.
- `GetLivetvTimers`, `GetLivetvTimersById`, `DeleteLivetvTimersById`,
  `GetLivetvTimersDefaults`, `PostLivetvTimers`, `PostLivetvTimersById`.
- `GetLivetvSeriestimers`, `GetLivetvSeriestimersById`, `DeleteLivetvSeriestimersById`,
  `GetLivetvSeriestimersDefaults`, `PostLivetvSeriestimers`.
- `GetLivetvListingproviders`, `GetLivetvListingprovidersAvailable`,
  `GetLivetvListingprovidersDefault`, `GetLivetvListingprovidersLineups(id, type, location,
  country)`, `PostLivetvListingproviders`, `DeleteLivetvListingproviders(id)`.
- `GetLivetvTunerhosts`, `GetLivetvTunerhostsDefault`, `PostLivetvTunerhosts`,
  `DeleteLivetvTunerhosts(id)`.
- `GetLivetvChannelmappings(providerId)`, `GetLivetvChannelmappingoptions(providerId)`,
  `DeleteLivetvChannelmappings(providerId)`, `DeleteLivetvChannelmappingoptions(providerId)`.
- `GetLivetvFolder`, `GetLivetvManageChannels`, `GetLivetvAvailableRecordingOptions`.
- `GetLivetvRecommendedPrograms`, `GetRecordingGroups`, `GetRecordingFolders` etc. (other
  generated methods not enumerated here — inspect `src/Emby.ApiClient/Api/LiveTvServiceApi.cs`).

## Current launcher (baseline)

- `ConnectionManager` exposes Live TV info read-only via `ServerAdministrationService.GetLiveTvInfoAsync`
  (`LiveTvServiceApi.GetLivetvInfo`) and `GetTunerHostsAsync` (`GetLivetvTunerhosts`);
  `SettingsViewModel.LoadLiveTvAsync` shows info in server settings; `Progess.md` A.10.
- No Live TV guide, channels, recordings, timers UI; no Live TV playback path; library views
  ignore `CollectionType=livetv` beyond generic items; no recording management.
- `Cache`/`Playback` layers are playlist/media agnostic and could play a `TvChannel` item if one
  is returned, but browsing isn't implemented.

## Implementation Blueprint for Emby External Launcher

- **Not part of the core migration scope.** Live TV is a large optional product area; keep
  read-only server info in Settings → Server → Live TV and list full Live TV as **deferred** in
  `Migration/Implementation-Roadmap.md` and `Progress.md` unless the user explicitly prioritizes
  it.
- **If later approved (phased):**
  1. Read-only Live TV home: check `GetLiveTvInfoAsync().IsEnabled`; show status + guide refresh
     time (`GetLivetvGuideinfo`), channels count (`GetLivetvChannels` with `Limit` small) and
     upcoming recordings; all via generated `LiveTvServiceApi`.
  2. Channels browser + EPG grid (custom WPF control virtualized by time/channel; data from
     `GetLivetvEPG`/`GetLivetvPrograms`).
  3. Playback: `MainViewModel.PlayVideoAsync(channel/program item)` reuses `PlaybackManager` +
     `MediaSourceResolver` (PlayMethod direct/transcode), channel up/down using
     `PlaybackManager`/a `ChannelTuningService`; add `PreferDirectStreamLiveTV` preference.
  4. Recording management: create/cancel single and series timers using generated
     `PostLivetvTimers`/`PostLivetvSeriestimers` (mutation tests on disposable server with Live
     TV configured), `GetLivetvRecordings`/delete.
  5. Server admin Live TV setup pages: only with full verification; complex forms
     (listing providers, tuner hosts) can stay read-only or deferred.
- **Required components if implemented:** `LiveTvViewModel` (channels, programs, recordings,
  timers), `GuideGrid` custom control, `RecordingDialog`/`SeriesRecordingDialog`, `LiveTvService`
  wrapper around generated `LiveTvServiceApi`; models from `Model/LiveTv*.cs`.
- **Acceptance tests (future):** `IsEnabled=false` hides Live TV entry; channels list loads with
  paging; guide grid shows programs for time window; playing a channel reports playback start/
  stop; record button creates timer (disposable server) and shows confirmation; errors 403/404
  shown friendly. None of this is implemented or verified in this research.
