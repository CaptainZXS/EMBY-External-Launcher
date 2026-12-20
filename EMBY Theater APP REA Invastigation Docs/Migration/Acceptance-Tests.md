# Migration — Acceptance Tests

Tests are grouped by phase/area. **A** = automated (unit/ViewModel/stub), **L** = live read-only
against a test account/server, **M** = manual GUI, **D** = disposable writable Emby server
(never the user's real server for mutations). Existing baseline commands:

- Build: `dotnet build EmbyExternalLauncher.slnx -c Debug`
- Tests: `dotnet run --project tests\EmbyLauncher.Tests\EmbyLauncher.Tests.csproj -c Debug`
- Live read-only: set `EMBY_TEST_SAVED_PROFILE=1` (or `EMBY_TEST_API_KEY` / `EMBY_TEST_USER` +
  `EMBY_TEST_PASSWORD`); internal playback: `EMBY_TEST_INTERNAL_PLAYBACK=1`.

Each phase must keep existing checks passing (record counts in `Progess.md`). The tests below
are the target verification for the roadmap; none are claimed as implemented except where
`Progess.md` already records equivalents.

## Phase 0 — Stabilisation

| ID | Type | Check |
| --- | --- | --- |
| P0-01 | A | Test host has no unconditional `Check(..., true, ...)`; two old checks replaced with real assertions or explicit SKIP lines |
| P0-02 | A | Outer exception guard: an unexpected exception still prints `RESULT` line and exits non-zero |
| P0-03 | A | No `U+FFFD`/mojibake sequences in user-facing resources/view model strings (scan test) |
| P0-04 | A | DPAPI round-trip for all credential kinds; VLC password migrated out of `settings.json`; plaintext absent from JSON |
| P0-05 | A | Simulated settings/secrets write failure leaves previous file valid (atomic write); decrypt failure for one profile does not clear others |
| P0-06 | A | Secret-marker scan of `launcher.log`, settings JSON, clipboard payloads finds no test secrets (short and long tokens) |
| P0-07 | M | App starts with clean Debug log; window placement restored; second instance is blocked or documented decision |

## Phase 1 — Connections & auth

| ID | Type | Check |
| --- | --- | --- |
| P1-01 | A | `ServerDiscoveryService`: local UDP listener receives exact `"who is EmbyServer?"` on configured endpoint, replies JSON → parsed, endpoint address set, de-duplicated |
| P1-02 | A | Discovery timeout/cancel returns empty list; malformed reply ignored; socket error handled without crash |
| P1-03 | A | `ProbeServerAsync` maps `System/Info/Public` fields and surfaces 404/unreachable as errors |
| P1-04 | A | Auth stub matrix: success, wrong password, invalid API key, 403, 404, 500, timeout/refused → expected `ConnectionStatus`/message |
| P1-05 | A | API-key user resolution: stored id valid; stored id missing + unique username; single user; 2+ users → `RequiresUserSelection`; user lookup transient failure keeps credential |
| P1-06 | A | Duplicate-profile connect with wrong secret fails (no false success) |
| P1-07 | A | `WebSocketManager` 401/AccessDenied stops reconnect, raises event, `ConnectionManager` enters `AuthenticationRequired`; `StateChanged` raised on UI thread |
| P1-08 | A | WS backoff/teardown: dispose closes socket and cancels tasks; oversized/invalid frame ignored safely |
| P1-09 | L | Saved-profile API-key or token connect + user resolution + `/Sessions` + WS started (existing checks extended) |
| P1-10 | M | Setup screen: Find servers shows test result; manual URL validation messages; sign-in error distinctions readable; user selection prompt for multi-user stub |

## Phase 2 — API & data retrieval

| ID | Type | Check |
| --- | --- | --- |
| P2-01 | A | Each new `EmbyApiClient` wrapper has a stub test asserting HTTP method, path, query keys, body shape and response mapping (HomeSections, HomeSectionItems, NextUp, Similar, Intros, Trailers, Specials, CriticReviews, ThemeMedia, AdditionalParts, Ancestors, Artists, AlbumArtists, MusicGenres, InstantMix, PlaybackInfo, UserSettings partial) |
| P2-02 | A | `ItemQuery → ItemsServiceApi` parameter mapping test (Fields, SortBy, SortOrder, IncludeItemTypes, Recursive, IsPlayed, IsFavorite, Genres, Years, Studios, Tags, StartIndex, Limit, EnableUserData, ImageTypeLimit, EnableImageTypes) |
| P2-03 | A | PlaybackInfo response mapping: `MediaSource` selection + `PlaySessionId`; timeout/404 fallback to item sources still yields a `PlaybackSource` |
| P2-04 | A | Cancellation token honored by page/service calls (canceled task raises OperationCanceledException, no UI update) |
| P2-05 | L | Read-only live checks for new read endpoints the test account can access (HomeSections on server 4.10.3, Similar, NextUp, etc.); record pass/skip with SKIP lines |

## Phase 3 — Home

| ID | Type | Check |
| --- | --- | --- |
| P3-01 | A | Stub `HomeSections` + one section request per section; asserts no `Users/{id}/Items` without `ParentId` on Home; expected Fields/Limit/Image params |
| P3-02 | A | 404/unsupported HomeSections falls back to legacy five-query dashboard and still renders sections |
| P3-03 | A | TTL/in-flight dedupe: two rapid loads make one request set; refresh forces reload; no duplicate load on connect |
| P3-04 | A | Toggle/order/hidden-library settings filter/reorder sections without restart; unknown order keys ignored safely |
| P3-05 | A | Tile commands: OpenLibrary, OpenItem, Play, ToggleFavorite, TogglePlayed, SelectUser, Refresh call expected services once |
| P3-06 | M | Home shows loading indicator, error banner with Retry (keeps old content), empty state; spotlight hero renders; Favorites tab (if added) switches |

## Phase 4 — Libraries, search, playlists

| ID | Type | Check |
| --- | --- | --- |
| P4-01 | A | Sort field/order change triggers exactly one reload with new `SortBy`/`SortOrder`; grid/list choice persists to `ListViewByDefault` |
| P4-02 | A | Paging: next/prev computes `StartIndex`; total pages; result summary; 60/page default |
| P4-03 | A | Type templates: Series shows seasons/episodes grouping; Album shows ordered tracks; missing season/track data handled |
| P4-04 | A | Breadcrumbs via Ancestors/folder stack; Back pops; Home resets |
| P4-05 | A | Search: empty term no request; 1 char → "at least two characters" message; stub empty result → "No items matching"; result with `ItemTypes` builds top + type sections; rapid input cancels older requests; `Ctrl+F`/search command focuses field |
| P4-06 | A | Item context menu builder: entries for Movie/Episode/Series/Album/Audio cases; favorite/watched/play commands call services; copy entries contain no tokens |
| P4-07 | A/D | Playlists: create/add/remove/move/play queue; stub tests automated; mutation verified on disposable server only |
| P4-08 | L | Live read-only library walk: views → items → series/seasons/episodes; music artists/albums/tracks; search known term (no private data logged) |

## Phase 5 — Details & artwork

| ID | Type | Check |
| --- | --- | --- |
| P5-01 | A | Details load awaits item; `IsLoading` true then false; Title/Subtitle refreshed from full item; 404 shows not-available state |
| P5-02 | A | Movie/Series/Episode/Album/Artist templates bind expected fields (buttons, metadata, media info, people) |
| P5-03 | A | Series: seasons load/filter, Next Up selection prefers resumable/unwatched, Play Next Up starts right episode at resume ticks |
| P5-04 | A | Related rows only request when enabled/available; empty arrays hide sections |
| P5-05 | A | Image fallback chain (episode thumb → series primary; backdrop fallback) and width buckets; avatar loads through cache |
| P5-06 | A | Artwork check replaced old unconditional-true: stub/live response returns non-empty bytes and is cached (not hardcoded true) |
| P5-07 | M | Details loading/empty/error visuals; long titles ellipsis; logo/backdrops render |

## Phase 6 — Video playback

| ID | Type | Check |
| --- | --- | --- |
| P6-01 | A | PlaybackInfo request body/profile snapshot; DirectPlay/DirectStream/Transcode source selection matrix (including `PreferDirectPlay=false`, `PreferredQuality=Transcode`, fallback) |
| P6-02 | A | Fake `IPlaybackEngine` + recording API: start reports once with PlaySessionId, method, tracks, position; timeupdate reports skip <5 s or <10 s; pause/unpause/seek report immediately with expected EventName; stop reports once with final position |
| P6-03 | A | Resume rewind/skip lengths math; RememberPosition/ResumePlayback/SyncProgress behavior |
| P6-04 | A | Track auto-selection matrix (audio language; subtitle modes None/Always/OnlyForced/HearingImpaired where model supports/Default/Smart; source preference; forced) |
| P6-05 | A | Remote commands: Play (StartPositionTicks, MediaSourceId, AudioStreamIndex, SubtitleStreamIndex, ItemIds[0]), Playstate Stop/Pause/Unpause/Seek/NextTrack/PreviousTrack/Rewind/FastForward, GeneralCommand volume/mute; `RemoteControlEnabled=false` ignores commands |
| P6-06 | A/L | Internal LibVLC live playback start → position advances → stop; session start/progress/stop verified once (existing `EMBY_TEST_INTERNAL_PLAYBACK=1` check) |
| P6-07 | M | Video player GUI: play/pause/seek/volume/mute/audio & subtitle selectors/fullscreen/speed/aspect/chapters/Up Next; close during playback reports stop; subtitle offset/style visible where supported |

## Phase 7 — Audio playback

| ID | Type | Check |
| --- | --- | --- |
| P7-01 | A | Queue state machine: play all, shuffle restore order, repeat None/All/One wrap, next/previous, remove/move/play next/add to queue |
| P7-02 | A | Album/artist Play all & Shuffle all invoke audio player with correct ordered queue |
| P7-03 | A | Instant Mix wrapper + play; audio track language/default audio selection; quality prefs alter transcode choice |
| P7-04 | A | Mini-player remains while navigating when enabled; audio not stopped by page switches; stop on explicit stop/disconnect/app close |
| P7-05 | M | Audio player layout/controls/queue visuals; keyboard Space/arrows/volume/mute when player active |

## Phase 8 — Settings, notifications, admin

| ID | Type | Check |
| --- | --- | --- |
| P8-01 | A | Every settings property bound to a visible control is consumed at runtime or control is hidden/read-only with reason (audit list test/checklist) |
| P8-02 | A | Theme/poster width/density/metadata/animations apply live without restart and persist |
| P8-03 | A | Focus search focuses Search input; Play/Pause toggles active player; shortcut edits persist/take effect; invalid gestures rejected; typing in TextBox doesn't trigger single-key shortcuts |
| P8-04 | A | Confirm-before-exit and destructive-action dialogs: Cancel does nothing, Confirm executes once |
| P8-05 | A | Non-admin cannot see/execute admin mutations; admin group gating; permission 403 messages |
| P8-06 | A | Settings access gating by role/policy; `start` preselect section |
| P8-07 | D | Admin mutations on disposable server: create/rename/delete user, admin toggle, add/remove library, start/stop task, save server name; cleanup verified |
| P8-08 | L | Read-only admin sections load (dashboard, users, libraries, tasks, logs redacted, config, Live TV info, sync jobs, activity log) |
| P8-09 | A | Notification prefs gate corresponding toasts; no dead DesktopNotifications toggle |
| P8-10 | A | Server-synced user prefs round-trip (if implemented) on disposable account; failure keeps local mirror and shows error |

## Phase 9 — Performance & caching

| ID | Type | Check |
| --- | --- | --- |
| P9-01 | A | Home/refresh request counts bounded; no whole-library query; cancellation on navigation |
| P9-02 | A | Image cache: dedupe concurrent same-key requests; eviction respects MB/TTL; lazy loading only realized items; recycled containers don't leak handlers |
| P9-03 | A | No secret in image/media URLs logged; clipboard payloads hide tokens |
| P9-04 | M | Scroll large library smoothly (virtualization/recycling); images appear progressively; no UI freeze on network |

## Phase 10 — UI polish

| ID | Type | Check |
| --- | --- | --- |
| P10-01 | M | Dark, Light and System themes verified on real display; all pages readable; contrast check recorded |
| P10-02 | M | 1280×720 and 1920×1080 layouts; long titles; empty/loading/error states on every page |
| P10-03 | A/M | Accessibility: tab order reaches all controls; AutomationProperties names on icon buttons; focus visible on cards/buttons |
| P10-04 | A | Token usage scan: no hardcoded theme colors in new XAML where tokens exist; both theme dictionaries define every token key |

## Regression gate for every phase

- `dotnet build EmbyExternalLauncher.slnx -c Debug` → 0 warnings, 0 errors.
- Test host default and `EMBY_TEST_SAVED_PROFILE=1` runs pass with no failed checks; SKIPs printed.
- `EMBY_TEST_INTERNAL_PLAYBACK=1` live playback check passes where a saved profile/test server is
  available; if unavailable record SKIP/blocked reason in `Progess.md`.
- `Progess.md` updated (implemented/partial/remaining/blocked + verification evidence).
- No test or fixture secrets in docs/repo.
