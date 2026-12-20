# Home — Data and API

Evidence: `[SRC-WEB]` `home/hometab.js`, `home/home.js`, `modules/emby-apiclient/apiclient.js`;
`[SRC-API]` generated services; `[SRC-WIN]`/`[SRC-ELEC]` do not query Emby.

## 1. Requests made when Home opens

| Order | Call (web client) | Endpoint | Notes |
| --- | --- | --- | --- |
| 1 | `apiClient.getCurrentUser()` | `GET Users/{userId}` | Resolves current user's configuration/policy (used for sync/download checks and user settings) |
| 2 | `apiClient.getHomeScreenSections({ userId, displayMode })` | `GET Users/{userId}/HomeSections?displayMode=tv` or `displayMode=mobile,desktop` | Server-driven home layout (supported-server path in `getHomeScreenSections`). Client inserts `appinfo` and possibly `latestdownloads` sections. On servers without server home sections, falls back to local user-settings section definitions. |
| 3..N | `fetchSectionItems` → `apiClient.getHomeScreenSectionItems({query, section})` | `GET Users/{userId}/Sections/{section.Id}/Items?...` | One request per section; query includes `Fields`, `ImageTypeLimit=1`, `EnableImageTypes`, `Limit` (8 spotlight vertical, 16 vertical, 12 horizontal), and `RandomSeed` (client generates if section lacks one). |
| images | cardbuilder `<img>` URLs via `getImageUrl` / `getImageUrls` | `GET Items/{itemId}/Images/{type}?...` or `{itemId}/Images/...` with width/tag params | Lazy-loaded by DOM, not by the section query |

## 2. Query parameters per section

From `hometab.js` `fetchSectionItems`:

- Base `query` (from section/caller) is copied; then:
  - `Fields` = requested item fields + `PrimaryImageAspectRatio,ProgramPrimaryImageAspectRatio,ProductionYear`;
  - if `section.CollectionType` is empty or `tvshows`: `Fields += ",Status,EndDate"`;
  - spotlight rendering top item: `Fields += ",CommunityRating,CriticRating"`;
  - spotlight sections: `Fields += ",Genres,OfficialRating,Taglines"`;
  - `ImageTypeLimit = 1`;
  - `EnableImageTypes` = requested image types + `",Logo"`;
  - `Limit` = 8 (spotlight, vertical home), 16 (non-userview vertical), or 12 (non-userview horizontal), unless caller provides/overrides;
  - `RandomSeed` set on section if missing (`Math.floor(1e7*Math.random())+1`);
  - `apiClient.getHomeScreenSectionItems({ query, section }, signal)` → if server supports server home sections and section id != `latestdownloads`: `Users/{userId}/Sections/{sectionId}/Items`; otherwise fallback switch on `SectionType` (verified cases: `playlists` → `getItems(userId, {IncludeItemTypes:"Playlist", Recursive:true, ...query})`; `collections` → similar; other cases exist beyond excerpt → `[UNVERIFIED]` individual mappings).
- `SectionType` values seen in code: `appinfo`, `latestdownloads`, `userviews`, `onnow` and others supplied by server. `Section.CollectionType` and `Section.ViewType` (`"spotlight"`, `"cards"`) affect rendering.

## 3. Section item shape

Each returned item is a standard `BaseItemDto` (see `../../Backend/Data-Models.md`). Fields the
web client depends on for Home: identity (`Id`, `Name`, `Type`, `MediaType`, `CollectionType`,
`ServerId`), artwork tags (`ImageTags`, `BackdropImageTags`, `ParentBackdropImageTags`,
`PrimaryImageAspectRatio`, `ProductionYear`, `Status`, `EndDate`), user data (`UserData`),
ratings for spotlight (`CommunityRating`, `CriticRating`), `Genres`, `OfficialRating`, `Taglines`.
`QueryResultBaseItemDto` wraps `{ Items, TotalRecordCount, StartIndex }`.

## 4. Avoiding whole-library loads

- The client never calls `GET Users/{userId}/Items` with no parent for Home. It asks the server
  for the home section descriptors (small JSON), then calls one section-items endpoint per
  section with a small `Limit` and `RandomSeed` (server controls ordering/randomization).
- Images are requested at display widths only (standard widths via `getImageUrls`, or `maxWidth`
  in `getImageUrl`).
- Views are cached by `getUserViews` (`_userViewsPromise`) when used; client-side API caching is
  otherwise minimal because each endpoint is narrow.
- Current launcher baseline equivalents: `GetUserViewsAsync`, `GetResumeItemsAsync`,
  `GetLatestItemsAsync`, `GetFavoritesAsync`, `GetItemsAsync` (all in `EmbyApiClient.cs`),
  `DashboardViewModel` TTL (`HomeCacheSeconds`, default 30) and in-flight dedupe; keep those as
  fallback when server home sections are unavailable.

## 5. Errors and edge cases

- If `getHomeScreenSections` fails/unsupported, `getHomeScreenSections` falls back to
  `getUser(userId)` + local `userSettings.getHomeScreenSections()` section definitions
  (`apiclient.js` method). Error path for unsupported endpoint not fully read → `[INFERRED]`.
- Sections with zero items are hidden by `sectionscontroller` (not fully verified — `[INFERRED]`
  from typical Emby behavior; current launcher shows "empty state" text per section instead).
- `getAppInfo` caches promo visibility in `appSettings` key `lastappinfopresent5` for
  `1728e5` ms; failure of the premiere feature check shows promo items.
- Playback from a card delegates to `playbackManager` (`play`), which is documented in
  `../Playback/README.md`.

## Implementation Blueprint for Emby External Launcher

- **Add to `EmbyApiClient`:**
  - `Task<IReadOnlyList<HomeSectionDto>?> GetHomeSectionsAsync(string displayMode, CancellationToken ct)`
    → `GET Users/{UserId}/HomeSections?displayMode=...` via RestClient (official generated
    snapshot does not expose this path; document that in the method comment exactly like `/Sessions`).
  - `Task<QueryResultBaseItemDto?> GetHomeSectionItemsAsync(string sectionId, IDictionary<string,string?> query, CancellationToken ct)`
    → `GET Users/{UserId}/Sections/{sectionId}/Items?{query}`.
  - `GetNextUpEpisodesAsync(int limit, CancellationToken ct)` → `GET Shows/NextUp?UserId=...&Limit=...&Fields=...`
    via generated `TvShowsServiceApi` if available (verify method name) or documented raw call.
  - `GetUpcomingEpisodesAsync` → `GET Shows/Upcoming`; `GetMovieRecommendationsAsync` →
    `GET Movies/Recommendations?UserId=...`.
  - Keep all existing methods; add `IncludeItemTypes`, `SortBy`, `SortOrder`, `Fields` support
    where missing in wrappers.
- **`DashboardViewModel` changes:**
  - On load: `currentUser = GetCurrentUserAsync()`; try server sections; on success map each
    server section to `HomeSection` (keep local `Show*`/`SectionOrder`/`HiddenLibraryIds` as
    filters/reorder over server sections); on failure use existing five-query path.
  - Build query per section with `Fields` like the web client (artwork aspect, production year,
    ratings for spotlight, genres/tagline for spotlight), `ImageTypeLimit=1`,
    `EnableImageTypes`, `Limit` = `HomeScreenSettings.ItemLimit` (default 12; keep UI setting),
    `RandomSeed` per section per load-session.
  - Preserve `Task.WhenAll` parallel fetch, TTL cache (`HomeCacheSeconds`), cancellation on
    refresh/navigation, and in-flight dedupe.
- **Models:** add local `HomeSectionDescriptor` (Id, Name, SectionType, CollectionType, ViewType,
  ScrollDirection, RandomSeed, Href, ParentItem/Items as needed) in `Models/Dtos.cs` or
  `EmbyApiClient.cs`; map to existing `HomeSection`.
- **Error handling:** if server sections endpoint returns 404/unsupported (e.g., older server),
  silently fall back to current behavior; if it returns 401 → existing `Unauthorized` event;
  network error → keep cached sections, show non-blocking error text.
- **Performance:** section count = N requests + 1 user request; never more than one in-flight
  duplicate per section; images loaded via `ImageCache` only for realized tiles.
- **Acceptance tests:** stub server test asserting `HomeSections` + one `Sections/{id}/Items`
  request per section with expected query keys; live read-only check when a test credential is
  available (real server 4.10.3 supports these endpoints; verify via live run before enabling
  server-sections path); fallback test when endpoint returns 404; TTL/in-flight tests; one
  test verifying no `Users/{id}/Items` without `ParentId` on Home.
