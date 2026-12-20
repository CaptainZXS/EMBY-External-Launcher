# Settings — Subtitles (User Preference)

Route: `/settings/subtitles.html` → `settings/subtitles.js` (5,617 bytes) +
`settings/subtitles.html` (2,688 bytes); title Subtitles, category Playback,
`settingsType:"user"`, order 3, icon `&#xe01c;`. Stored as **server-side per-user subtitle
preferences**, plus user appearance settings used by playback. Evidence: `[SRC-WEB]`
`settings/subtitles.html` labels/controls extracted; `settings/subtitles.js` partial read
(mode option list, `onClearSavedTrackSelectionsClick` → `confirm` → `apiClient.clearUserTrackSelections(userId, mode)`),
`subtitleAppearanceEditor.js` dependency, `subtitleAppearanceHelper` in import map;
`[SRC-ELEC]` `plugins/libmpv.js` reads `userSettings.getSubtitleAppearanceSettings()`;
current launcher `SubtitlePreferences`.

## 1. Controls verified

| Label | Control | Options / behavior |
| --- | --- | --- |
| `LabelPreferredSubtitleLanguage` | `selectSubtitleLanguage` | language preference list (from server cultures / languages; default auto) |
| `LabelSubtitlePlaybackMode` | `selectSubtitlePlaybackMode` | Options (from `subtitles.js`): `Default` (DefaultSubtitlesHelp), `Smart` (SmartSubtitlesHelp), `OnlyForced` (OnlyForcedSubtitles), `HearingImpaired` (AutoSelectHearingImpairedHelp; added when server ≥ 4.8.0.67), `Always` (AlwaysPlaySubtitles), `None` (NoSubtitles) |
| `ShowOnSkipBack` | `chkShowSubtitlesOnSkipBack` | Show subtitles when skipping back 30 seconds; help text `ShowOnSkipBackHelp` filled with `30` in `subtitles.js` (`translate("ShowOnSkipBackHelp", 30)`) |
| `AutoSubtitlesConditions` | (group label) | conditions for smart subtitle auto-selection (wording in template; controls likely inside `subtitleAppearanceEditor`/settings; not all classes captured) |
| `RememberSelectedSubtitleTracks` + help | `chkRememberSubtitles` | remember user-selected subtitle track per item/series |
| `ClearSavedTrackSelections` | `btnClearTrackSelections` with `data-mode` | confirmation dialog then `apiClient.clearUserTrackSelections(userId, mode)`; same flow as playback page's audio clear |
| Appearance | `subtitleAppearanceEditor` (`settings/subtitleappearanceeditor.js` imported) | font/text size, text color, background color + opacity, outline/shadow, position etc. — exact fields in editor module (not fetched → `[UNVERIFIED]` exact list); values returned by `userSettings.getSubtitleAppearanceSettings()` and consumed by `libmpv.js`: `textSize` one of `smaller`, `small`, `large`, `larger`, `extralarge` (or unset), `textBackground` hex + `textBackgroundOpacity`, `textColor` hex |

## 2. How appearance values map to libmpv (`plugins/libmpv.js`, verified)

- `textSize`: `smaller → sub-font-size 35`, `small → 45`, `large → 65`, `larger → 75`,
  `extralarge → 85`; no `textSize` → option not set.
- `textBackground` (must start with `#`, else ignored) → `sub-back-color` via
  `hexToRgbA(hex, opacity)` producing mpv `r/g/b/a` string; opacity default `1`.
- `textColor` starting with `#` → `sub-color`.
- Subtitle delay: initial `sub-delay: 0`; property changes update subtitle offset; plugin
  supports `SetSubtitleOffset` feature.
- The same `sub-font-size` etc. only apply to libmpv; on Electron shell there is no HTML5
  subtitle renderer for mpv (libmpv draws subtitles in its video output).

## 3. Current launcher (`SubtitlePreferences`, `Models/Settings.cs`)

| Launcher property | Default | Runtime status (`Progess.md` B) | Reference counterpart |
| --- | --- | --- | --- |
| `Language` | `"auto"` | Stored; not consumed | `LabelPreferredSubtitleLanguage` |
| `FontSize` | `18` | Stored only (external players + internal LibVLC not styled) | appearance editor `textSize` |
| `FontFamily` | `"Segoe UI"` | Stored only | appearance editor font |
| `Foreground` | `"#FFFFFFFF"` | Stored only | `textColor` |
| `Background` | `"#80000000"` | Stored only | `textBackground` + opacity |
| `Position` | `"Bottom"` | Stored only | appearance editor position |
| `PreferForced` | `false` | Stored only | `OnlyForced` mode / forced preference |
| `SourcePreference` | `"Embedded"` | Stored only | external vs embedded preference (subtitle editor/`DirectPlaySubtitles` on app playback) |
| — | — | Not present | Subtitle playback mode (Default/Smart/OnlyForced/HearingImpaired/Always/None), show on skip back 30 s, remember selected subtitle tracks, clear saved track selections, subtitle appearance editor, subtitle delay/offset |

## Implementation Blueprint for Emby External Launcher

- **Model changes (`SubtitlePreferences`):** add `Mode` enum
  (`Default`, `Smart`, `OnlyForced`, `HearingImpaired`, `Always`, `None`; default `Default` or
  `Smart` per server default — choose `Default` for predictability), `ShowOnSkipBack` (bool,
  default true), `RememberSelectedTracks` (bool, default true), `DelayMs` (int, default 0),
  `Outline`/`Shadow`/`BackgroundOpacity` only if implemented; keep existing fields for backward
  compatibility. Remove duplicates with `PlaybackPreferences.SubtitleLanguage` by making it a
  legacy alias migrated on load.
- **Track auto-selection (`TrackSelector` in Core):** use `Mode` + `Language` + `SourcePreference`
  + `PreferForced` with `PlaybackSource.SubtitleTracks` and `MediaSource.DefaultSubtitleStreamIndex`:
  - `None`: no subtitle;
  - `Always`: preferred-language subtitle (or first) regardless of audio;
  - `OnlyForced`: only tracks with `IsForced`/forced flag (need `IsForced` on `PlaybackTrack`);
  - `HearingImpaired`: prefer subtitle flagged hearing-impaired (needs `MediaStream` property
    `IsHearingImpaired` if present in model; verify; if not available, skip this mode until
    model exposes it);
  - `Smart`/`Default`: server default (`DefaultSubtitleStreamIndex`) unless server default null;
    smart may enable forced subtitles when audio language differs from preferred language
    (`[INFERRED]` typical Emby Smart behavior; verify with real fixtures before relying on it).
  - `SourcePreference` Embedded vs External: prefer tracks with `IsExternal=false` vs true;
    external text tracks get `ExternalUrl` built by `MediaSourceResolver`.
- **Internal engine (LibVLC 3):** enable subtitles (`SetSpu`/media player subtitle track), set
  subtitle file for external tracks (LibVLC media slave/option; verify API), set subtitle delay
  (`SetSpuDelay` or `libvlc_video_set_spu_delay` if available in LibVLCSharp — verify compile),
  and optionally apply font size/color via LibVLC options verified to work in LibVLC 3
  (e.g., freetype options) — test with a real SRT and VTT before claiming support. If LibVLC
  cannot apply color/font reliably, keep style prefs but mark "applies to external players
  supporting it / not applied to internal player" honestly in UI. External MPC-HC/VLC/mpv
  adapters have different subtitle handling; document.
- **"Show subtitles on skip back":** in player skip-back handler, if rewind ≥ 30 s and setting
  enabled, temporarily enable a suitable subtitle track (if one exists and not already on) for
  a short window; add testable helper in `VideoPlayerViewModel`.
- **Skip back length:** uses `PlaybackPreferences.SkipBackSeconds`.
- **Clear saved track selections:** implement if server endpoint verified live
  (`UserServiceApi.DeleteUsersByIdTrackselectionsByTracktype`); add `ClearTrackSelectionsAsync(mode)`
  in `EmbyApiClient`; button in Subtitles/Playback settings with confirmation; disabled/hidden
  when unsupported. Never call unverified mutation in tests against real server.
- **View/VM:** add controls to the Subtitles section in `SettingsView.xaml` bound to
  `SettingsViewModel.SubtitlePrefs`; save on change; appearance preview optional.
- **Acceptance tests:** mode/language/forced/source preference selection using fixture tracks
  (unit tests); enabling subtitles in LibVLC with a local SRT/VTT fixture in the live engine
  test; delay changes synced to engine; skip-back behavior; persistence across restart; clear
  saved tracks uses stub; no regression to video playback.
