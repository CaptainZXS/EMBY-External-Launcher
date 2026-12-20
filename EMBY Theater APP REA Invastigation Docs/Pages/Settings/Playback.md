# Settings — Playback (User Preference)

Route: `/settings/playback.html` → `settings/playback.js` (3,686 bytes) +
`settings/playback.html` (6,036 bytes); resource keys `HeaderVideoPlayback` etc. are for keyboard
help. Route flags: `settingsType:"user"`, title `Playback`, category `Playback`, order 2, icon
`&#xe038;`. Stored as **server-side per-user playback preferences** (user settings; JS reads/writes
via `userSettings`/`apiClient`). Evidence: `[SRC-WEB]` `settings/playback.html` labels/controls
extracted; `settings/playback.js` partial read (`fillSkipLengths`,
`onClearSavedTrackSelectionsClick`, `onTrackSelectionsCleared`, `selectResumeRewind`,
`selectAudioLanguage` from `getCultures`, `clearUserTrackSelections`).

## 1. Controls verified in `playback.html` / `playback.js`

| Group | Label key | Control | Options / behavior |
| --- | --- | --- | --- |
| Audio | `Audio` | section label | |
| Audio | `LabelAudioLanguagePreference` | `selectAudioLanguage` | Options filled from `apiClient.getCultures()` (language list); value default from user setting; used to prefer audio language tracks |
| Audio | `LabelPlayDefaultAudioTrack` | `chkPlayDefaultAudioTrack` | on/off |
| Audio | `RememberSelectedAudioTracks` + `RememberSelectedAudioTracksHelp` | `chkRememberAudioTracks` | on/off |
| Audio | `ClearSavedTrackSelections` | `btnClearTrackSelections` with `data-mode` (audio mode) | confirm dialog (`HeaderClearTrackSelections`, `QuestionClearSavedTracks`, confirm text, primary `cancel`), then `apiClient.clearUserTrackSelections(userId, mode)`; loading overlay; exact server endpoint built by that JS helper (C# `UserServiceApi.DeleteUsersByIdTrackselectionsByTracktype` exists) |
| Advanced | `Advanced` | section label | |
| Next episode | `PlayNextEpisodeAutomatically` | `chkEpisodeAutoPlay` | on/off |
| Up Next | `ShowUpNextPreview` + `ShowUpNextPreviewHelp` | `chkEnableNextVideoOverlay` | on/off |
| Skip lengths | `LabelSkipForwardLength` | `selectSkipForwardLength` | values 5, 10, 15, 20, 25, 30 seconds (JS `fillSkipLengths`: `[5,10,15,20,25,30].map(seconds → value 1000*seconds)` formatted as long duration names) |
| Skip lengths | `LabelSkipBackLength` | `selectSkipBackLength` | same 5..30 s values (ms) |
| Resume | `LabelResumeRewindSeconds` + `ResumeRewindSecondsHelp` | `selectResumeRewind` | values 0, 5, 10, 15, 20 (JS: `[0,5,10,15,20].map(value → option.value=option)`; name formatted as long duration) |
| Intro skipping | `LabelIntroSkipMode` | `selectIntroSkip` | `Off`, `ShowSkipIntroButton`, `AutoSkipIntro`; help `IntroSkipModeHelp` |
| Still watching | `PromptStillWatching` | `chkStillWatching` | on/off (after long playback) |
| Playback continuation | `PreventPlaybackContinuing` | control present in template (class not captured → `[UNVERIFIED]` type) | prevents next-episode continuing |
| Ratings | `DisplayRatingInformationOnVideoPlaybackStart` + help | `chkRatingOnPlaybackStart` | show rating info when video playback starts |
| Screen-up gesture | `LabelVideoScreenUpAction` + help | select (`LabelVideoScreenUpAction`, options `ShowOnScreenControls`, `ChaptersGuide`, ...) | action for swipe-up gesture (touch/TV) |

Also in the page's labels (from template extraction): `ShowOnScreenControls`, `ChaptersGuide`,
`ChaptersGuideHelp`. Section labels `Audio`, `Advanced` are collapsible groups.

## 2. Persistence and runtime behavior

- Values persist per user on the server (user configuration / settings). Runtime consumers:
  - Audio language preference / play default audio track / remember selected tracks are read by
    the playback manager and stream selection logic when starting playback (`getAudioStreamIndex`
    etc.).
  - Skip lengths drive `rewind`/`fastForward` durations; resume rewind reduces resume position
    when starting after a partially watched item.
  - Play next episode automatically / Show Up Next preview / Prevent playback continuing feed
    playback manager queue/next-up logic and the OSD `upNextContainer`.
  - Intro skip mode controls intro segment detection/skip button (`mediaSegments`/chapters logic
    in playback manager/OSD; not read here).
  - Still watching prompt triggers after prolonged playback; rating info shows at playback start;
    screen-up action configures a gesture command mapping.
- `clearUserTrackSelections(userId, mode)` resets remembered audio/subtitle track choices.

## 3. Current launcher (baseline: `PlaybackPreferences` in `Models/Settings.cs`)

| Launcher property | Default | Runtime status (`Progess.md`) | Reference counterpart |
| --- | --- | --- | --- |
| `UseInternalVideoPlayer` / `UseInternalAudioPlayer` | true / true | Applied by `PlaybackManager` engine selection (G.1) | Not in reference (Electron always internal mpv; launcher-specific) |
| `DefaultVolume` | 0.8 | Applied by engine initialization? (verify; listed in G.5 "applied") | No user pref in this page; mpv stores `mpv-volume` in appSettings |
| `Shuffle` / `Repeat` | false / None | Audio player state persisted | Queue shuffle/repeat (playback manager), not in this settings page (ephemeral) |
| `ContinueAudioWhileNavigating` / `ShowMiniPlayer` | true / true | Applied (G.3) | Implicit (SPA audio continues; no toggle) |
| `HardwareAcceleration` | true | Used for engine option? (listed applied in G.5) | App playback page has display refresh/resolution options; not identical |
| `InternalAudioLanguage`, `InternalSubtitleLanguage` | `"auto"` | Persisted; not consumed (B) | `LabelAudioLanguagePreference`, `LabelSubtitleLanguage` (subtitles page) |
| `ShowPlayerControlsInfo` | true | Player info panel visibility | Not in reference settings page |
| `ResumePlayback` | true | Applied when starting playback (`PlaybackManager.ResumeTicks`) | Implicit resume functionality |
| `RememberPosition` | true | Applied to stop reporting/remember position | Implicit |
| `ConfirmBeforePlay` | false | Wire to start path? | Not in reference |
| `SyncProgress` | true | Gates progress reporting? (check `PlaybackSessionManager`/settings proxy) | Implicit (always reports) |
| `PreferredQuality` | `"Auto"` | Persisted but not consumed (B); `MediaSourceResolver` supports `"Transcode"` and `"Auto"` | Video quality prefs are on **App Playback** page (`/settings/appplayback.html`), not here |
| `PreferDirectPlay` | true | Persisted not consumed (B) | App playback direct stream/play options; device profile |
| `AudioLanguage` | `"auto"` | Persisted not consumed (B) | `LabelAudioLanguagePreference` |
| `SubtitleLanguage` | `"auto"` | Persisted not consumed (B) | Subtitles page `LabelPreferredSubtitleLanguage` |
| — | — | Not present | Play default audio track, remember selected audio tracks, clear saved tracks, play next episode automatically, Show Up Next preview, skip forward/back lengths, resume rewind, intro skip mode, still watching prompt, prevent playback continuing, rating info at playback start, screen-up action |

## Implementation Blueprint for Emby External Launcher

- **Model additions to `PlaybackPreferences`:** `PlayDefaultAudioTrack` (bool, default true),
  `RememberSelectedTracks` (bool, default true), `AutoPlayNextEpisode` (bool, default false —
  reference checkbox default determined in JS, verify before choosing; choose false until
  enabled), `ShowUpNextPreview` (bool, default true), `SkipForwardSeconds` (int, 30 default
  from options), `SkipBackSeconds` (int, 10 default), `ResumeRewindSeconds` (int, 0 default),
  `IntroSkipMode` enum (`Off`, `ShowButton`, `AutoSkip`; default Off),
  `PromptStillWatching` (bool, default true), `PreventPlaybackContinuing` (bool, default false),
  `ShowRatingAtPlaybackStart` (bool, default false). Keep existing fields for backward
  compatibility; do not remove.
- **Unify duplicate fields:** `AudioLanguage` vs `InternalAudioLanguage`, `SubtitleLanguage` vs
  `SubtitlePreferences.Language`/`InternalSubtitleLanguage` overlap. Keep one canonical set used
  by the internal engine (e.g., `InternalAudioLanguage`, `SubtitlePreferences.Language`), migrate
  old values on load, and stop showing duplicate controls.
- **Apply behavior:**
  - `MediaSourceResolver`/`TrackSelector`: `ResumePlayback` → `startTicks = UserData.PlaybackPositionTicks`;
    subtract `ResumeRewindSeconds*10^7`, clamp ≥ 0; `RememberPosition=false` → start at 0 and
    report stop position 0? (decide carefully; reference "Remember position" not a user toggle
    on this page; keep current semantics but document).
  - `PlaybackManager.StartWithOptionsAsync`: honor requested audio/subtitle index; auto-select
    audio via language preference; `SyncProgress=false` → skip Emby progress reports (or keep
    local only); `PreferredQuality="Transcode"`/`PreferDirectPlay=false` → force transcode via
    `MediaSourceResolver(forceTranscode/preferences)`.
  - `SkipForward/Back`: implement `PlaybackManager.FastForward/Rewind(seconds)` and bind remote
    `FastForward`/`Rewind` commands and keyboard ←/→ to those values.
  - `AutoPlayNextEpisode`/`ShowUpNextPreview`: when current item is an Episode and next episode
    exists, show Up Next overlay near the end; auto-play when enabled; `PreventPlaybackContinuing`
    suppresses auto-advance. `PlaybackManager` needs a "queue/next" concept for video (new
    `NextEpisodeProvider` using existing episode list / `GetNextUpAsync`).
  - `IntroSkipMode`: requires intro segment detection. Emby Server exposes media segments in
    newer APIs (`MediaSegments` endpoints in newer clients) — not verified in the 4.10.2 snapshot
    or this research; mark as future until a documented endpoint exists. Do not add a dead
    setting.
  - `PromptStillWatching`: timer in video player (e.g., after 2–3 episodes or long runtime);
    implement if auto-next is implemented; otherwise skip setting.
  - `ShowRatingAtPlaybackStart`: show item rating overlay for a few seconds at playback start
    when metadata shows rating.
- **ViewModel/UI:** add controls in `SettingsView.xaml` playback-user section bound to these
  properties with save on change (existing auto-save proxies pattern in `SettingsViewModels.cs`
  is suitable: set property → `SettingsManager.Save()`); "Clear saved track selections" button
  calling a new API only once endpoint is verified; hide/disable if server lacks support.
- **Server sync (optional):** these are server-stored user settings in the reference; implement
  user-settings sync for the subset supported by generated `DisplayPreferencesServiceApi` /
  verified `usersettings/{userId}` endpoints. Until then local storage provides the behavior.
- **Tests:** unit tests for ResumeRewind math, skip lengths, force-transcode decision, language
  track selection; ViewModel save/load tests; fake-engine tests for Up Next/auto-next; live
  read-only checks for selected settings if synced; manual GUI test for overlay/prompt.
