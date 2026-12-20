# Backend — Metadata and Artwork

Evidence: `[SRC-WEB]` `apiclient.js` (`getImageUrl`, `getImageUrls`, `getUserImageUrl`,
`getItemImageInfos`, image URL/query building), `settings/display.html` (logo images as title,
show poster on details, media info on detail screens), `settings/profile.js` avatar URL; `[SRC-API]`
`BaseItemDto.cs`, `Model/ImageType.cs`, `ImageInfo.cs`, `ImageOption.cs`, `ImageServiceApi.cs`
(246 KB), `RemoteImageServiceApi.cs`, `SubtitleServiceApi.cs`; `[SRC-ELEC]` no image handling;
`[SRC-WIN]` no metadata handling; current launcher `ImageCache`, `EmbyApiClient.GetImageBytesAsync`,
`Memory`/disk cache (see `Progess.md` A.7, G.4).

## 1. Metadata sources

- All item metadata shown in the client comes from Emby Server's `BaseItemDto` (see
  `Data-Models.md`): provider IDs (`ProviderIds`), cast/crew (`People`), overview, ratings,
  genres, studios, taglines, production dates, runtime, chapter info, media streams/sources.
- Server embeds provider metadata; the client does not call IMDb/TMDB directly. External links
  (`ProviderIds`) can be opened in the system browser (web client `externallinks`/`openurl` for
  supported links; Electron `new-window` → `shell.openExternal`). `[SRC-WEB]` `[SRC-ELEC]`
- Metadata editing/refresh (admin) is server-side (`MetadataEditorInfo`, `UpdateItem`,
  `/Items/{id}/Refresh`, Metadata Manager route) — not client browsing.
- Theme media (`Items/{id}/ThemeMedia`, `AllThemeMediaResult`/`ThemeMediaResult`) and
  `MediaSources`/`MediaStreams` technical metadata come from server.

## 2. Artwork model

| Concept | Field / endpoint | Details |
| --- | --- | --- |
| Item image tags | `ImageTags` map (e.g., `Primary`, `Logo`, `Thumb`, `Banner`, `Disc`, `Art`, `Box`, `Screenshot`, ...) | presence of key = image available; value is `tag` for cache-busting URLs |
| Backdrops | `BackdropImageTags` list | index into `/Items/{id}/Images/Backdrop/{index}` |
| Parent fallback | `ParentBackdropImageTags`, `ParentBackdropItemId`, `SeriesPrimaryImageTag`, `ParentPrimaryImageItemId` (names per model/JS usage) | episodes/seasons use series backdrop/primary when unavailable |
| Aspect | `PrimaryImageAspectRatio` | layout hint (poster vs square/landscape) |
| Item image URL | `Items/{itemId}/Images/{type}[/{index}]` with query `tag`, `width`/`maxWidth`, `height`, `quality`, etc. | JS `getImageUrl`; launcher `GetImageUrl`/`GetImageBytesAsync` |
| User image URL | `Users/{userId}/Images/Primary?...` | JS `getUserImageUrl`; avatar in drawer/profile; launcher `ServerAdministrationService.GetUserImageUrl` |
| Other image endpoints | genres, persons, artists, music genres, etc. via `ImageServiceApi` | launcher does not need most |
| Remote image search/download | `RemoteImages/Providers`, `RemoteImages`, `RemoteImages/Download` (JS strings), `RemoteImageServiceApi` | admin/editing only |
| Embedded images | `MediaStreams` with `Type:"EmbeddedImage"` (e.g., cover art in audio/video) | optional advanced display |
| Image info endpoint | `getItemImageInfos` (JS method name verified); C# image info models | admin/list available images |

## 3. URL query options used by web `apiclient.js`

`getImageUrl(itemId, options)` / `getImageUrls(itemId, imageOptions, sourceOptions)` build
server-relative URLs with parameters such as `tag`, `maxWidth`, `width`, `height`, `quality`,
`format`/`type` (fill/crop options), `backgroundColor`, and image index. Standard width list
(`StandardWidths`) yields responsive URL sets (`srcset`). Exact parameter names should be
verified in `apiclient.js` before implementing new sizes; launcher currently uses `width` and
`tag` (verified in `EmbyApiClient.GetImageBytesAsync` / `GetImageUrl`).

## 4. Current launcher artwork pipeline (baseline)

1. `ItemTile.LoadImageAsync(ImageCache)` / `DetailsViewModel` / `AudioPlayerViewModel` call
   `ImageCache.GetAsync(url, ...)` (per `ImageCacheFactory.Create(api, main)`).
2. `ImageCache` (`Services/ImageCache.cs`): key = item id + image type + tag + width bucket;
   disk root `%LOCALAPPDATA%\Emby External Launcher\ImageCache`; deduplicates concurrent
   requests via shared in-flight task; downloads with semaphore concurrency cap
   (`PerformanceSettings.ConcurrentImageRequests` default 6); writes atomically (temp + move);
   best-effort eviction by `ImageCacheLimitMb` (512); poster/backdrop widths from
   `PerformanceSettings` (300 / 1280).
3. `EmbyApiClient.GetImageBytesAsync(itemId, imageType, tag, width)` sends
   `GET /Items/{Id}/Images/{Type}` with `width`/`tag` via `RestClient`; returns bytes.
4. `EmbyApiClient.GetImageUrl(itemId, imageType, tag, width)` builds URL for any direct use.
- Verified in `Progess.md`: image cache tests, live artwork download during smoke runs.
- Gaps: no lazy loading on scroll; TTL cleanup of stale tags; `GetUserImageUrl` for profile is
  built in `ServerAdministrationService` but not cached by `ImageCache`; logo/thumbs handling in
  details limited; no backdrops rotation.

## 5. Authentication for artwork

- Images require auth; web client appends auth token query params; launcher's
  `GetImageBytesAsync` goes through authenticated RestClient; `GetImageUrl` (if used for raw
  URL) embeds token via `api_key` — must not be logged/copied. Tests should assert image URLs
  with tokens never appear in `launcher.log` or clipboard payloads.

## Implementation Blueprint for Emby External Launcher

- **Keep `ImageCache` API**, add:
  - `GetImageAsync(itemId, imageType, tag?, width, ct)` returning decoded bitmap or bytes with
    memory LRU in front of disk cache (avoid re-decoding on scroll); width buckets
    (e.g., 92, 154, 300, 500 for posters; 600, 1280, 1920 for backdrops) to reuse files.
  - lazy loading trigger in tiles (`Loaded`/container realization); cancel pending downloads on
    recycle; cap concurrent UI decodes (existing concurrency setting).
  - eviction policy: delete least-recently-used files when total size > `ImageCacheLimitMb`,
    and delete files whose tag no longer matches on a per-item refresh (best effort); run on
    startup/background with cancellation; never block UI thread.
  - user avatar support (`GetUserImageAsync(userId, size)`) via `Users/{id}/Images/Primary`.
- **Metadata (details)**:
  - add image fallbacks: episode thumb → `Thumb` else series `Primary`; backdrop → own
    `Backdrop/0` else parent backdrop; title logo (`ImageTags["Logo"]`) when
    `DisplaySettings.UseLogoImagesAsTitle` enabled (if implemented).
  - add `More Like This`, `Similar`, `Special Features`, `Local Trailers`, `Chapters`,
    `Critic Reviews` sections using new `EmbyApiClient` wrappers; no metadata invented when
    fields absent.
  - optional external provider links: only `https://www.imdb.com/title/{id}/` etc. for verified
    `ProviderIds` keys, opened with `Process.Start(new ProcessStartInfo(url){UseShellExecute=true})`;
    no tokens in URL; guard invalid/relative URLs.
- **Data/models:** `BaseItemDto.ImageTags`, `BackdropImageTags`, `ParentBackdrop*`,
  `SeriesPrimaryImageTag`, `PrimaryImageAspectRatio`, `People`, `ProviderIds`, `Chapters`,
  `MediaStreams`, `MediaSources`; no new DTOs.
- **Acceptance tests:** image returned non-empty and cached (replace old always-true check);
  duplicate concurrent requests deduped; lazy load request count bounded; cache eviction honors
  size limit; logo/backdrop fallbacks resolve correctly for fixture items; no token in logs;
  external-link builder rejects non-https/unverified provider ids.
