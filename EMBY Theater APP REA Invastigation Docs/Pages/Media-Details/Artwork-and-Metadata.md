# Media Details — Artwork and Metadata

Evidence: `[SRC-WEB]` `apiclient.js` (`getImageUrl`, `getImageUrls`, `getUserImageUrl`,
`getItemImageInfos`, `getItemImageInfos`? — `getItemImageInfos` verified in method grep;
`getItemDownloadUrl`, `getItemOriginalFileUrl` verified), `BaseItemDto` image fields; `[SRC-API]`
`ImageServiceApi.cs` (246 KB), `Model/ImageInfo.cs`, `ImageOption.cs`, `ImageType.cs`,
`BaseItemDto.cs`, `MediaSourceInfo.cs`, `MediaStream.cs`, `[SRC-ELEC]` no image handling;
current launcher `EmbyApiClient` (`GetImageBytesAsync`, `GetImageUrl`) and `ImageCache`.

## 1. Artwork model (verified fields)

| Field | Meaning |
| --- | --- |
| `ImageTags` (`Dictionary<string,string>`) | Image tag per image type present on the item (e.g., `Primary`, `Backdrop`, `Logo`, `Thumb`, `Banner`, `Disc`, `Art`, `Box`, `MediaInfo`?) — keys are image types; values are tags used for cache busting |
| `BackdropImageTags` (`List<string>`) | One tag per backdrop image (index 0, 1, ...) |
| `ParentBackdropImageTags` / `ParentBackdropItemId` | Backdrop inherited from parent (series/album/artist) |
| `ParentPrimaryImageItemId` / `ParentPrimaryImageTag`? / `SeriesPrimaryImageTag` | Primary image inherited from parent (e.g., episode uses series poster if no own primary) |
| `PrimaryImageAspectRatio` (`double?`) | Aspect ratio for layout placeholder (poster vs square vs landscape) |
| `ImageTags["Logo"]` | Logo overlay/artwork |
| `BackdropImageTags.Count` | Number of available backdrops for rotation/random choice |
| `MediaSources[].MediaStreams` | Embedded images (`Type:"EmbeddedImage"` streams) may exist |

`ImageType` enum in C# model lists supported image types (`src/Emby.ApiClient/Model/ImageType.cs`).
`ImageInfo` model (`Model/ImageInfo.cs`) describes returned image metadata (type, size, tag,
etc.) via image info endpoints.

## 2. URL construction (web client)

`apiclient.js` `getImageUrl(itemId, options)` / `getImageUrls(itemId, imageOptions, sourceOptions)`:

- Item images: server-relative URLs under `Items/{itemId}/Images/{type}` (single index-less) or
  `Items/{itemId}/Images/{type}/{index}` with query params such as `tag`, `maxWidth`/`width`,
  `height`, `quality`, `format`/`type` (crop/fill), `backgroundColor` etc. (exact option names in
  `apiclient.js`; the launcher's `GetImageUrl` builds `Items/{id}/Images/{imageType}?width=..&tag=..`
  and `GetImageBytesAsync` uses `GET /Items/{Id}/Images/{Type}` with `width`/`tag` query).
- User images: `Users/{userId}/Images/Primary` (web `getUserImageUrl(userId, opts)`), used for
  profile avatar in drawer/settings/profile.
- Responsive URLs: `getImageUrls` builds several width variants (`StandardWidths` array) for
  `srcset`-style responsive loading.
- Image endpoints in C# generated `ImageServiceApi.cs` (large) include item images, user
  images, genre/person/artist/musicgenre images; launcher avoids most of it by composing URLs
  and fetching bytes through `RestClient`.

## 3. Metadata sources and processing

- All metadata comes from Emby Server (items/trailers/reviews/people); the web client does not
  fetch external provider metadata directly during normal browsing.
- `Overview` (HTML/plain text from server), `Genres`, `Taglines`, `OfficialRating`,
  `CommunityRating`/`CriticRating`, `ProductionYear`, `PremiereDate`, `RunTimeTicks`,
  `Path`, `ProviderIds`, `People` (cast/crew roles), `Studios`, `Chapters` — fields verified in
  `BaseItemDto`.
- External provider links (`ProviderIds`: IMDb/TMDB/TVDB/…): the web app has external link
  support (`apphost.supports('externallinks')`; `openurl` bridge in main.js) to open them in the
  system browser; the current launcher could open URLs with `Process.Start`/UseShellExecute if
  desired (no token in URL).
- Metadata refresh/management: server admin routes `/metadatamanager`, `/librarysetup`; not a
  client browsing concern.

## 4. Caching behavior

- **Web:** browser HTTP cache + service worker cache; URLs include `tag` so updated artwork
  gets a new URL; standard-width variants avoid downloading original images. No explicit JS
  image cache used for artwork beyond browser caches (`imageLoader`/`imageHelper` modules exist
  for load queue/retry).
- **Launcher `ImageCache` (baseline):** tag-keyed disk cache at
  `%LOCALAPPDATA%\Emby External Launcher\ImageCache`; shared in-flight task deduplication;
  atomic temp-file publish; configured width buckets (`PosterRequestWidth` 300,
  `BackdropRequestWidth` 1280); concurrency cap (`ConcurrentImageRequests` 6); best-effort
  eviction by `ImageCacheLimitMb` (512). `Progess.md` A.7/G.4. Gaps: lazy loading on scroll;
  TTL cleanup of stale tag-keyed files (C).
- **Token hygiene:** image requests need auth; launcher attaches `api_key`/uses auth client for
  bytes; image URLs must never be copied to clipboard/logs with tokens (`CopyPayload` excludes
  secrets; `AppLogger` redaction). Web client puts auth params in image URLs — launcher should
  not log request URLs unredacted.

## 5. States and fallbacks

- Missing image of requested type → parent image fallback (types with parent tags) → placeholder
  gradient/icon. Web cardbuilder uses default placeholder backgrounds/colors; launcher uses
  poster placeholders (`Progess.md` G.4) — ensure deterministic placeholder sizing using
  `PrimaryImageAspectRatio`.
- Slow/failed image load: keep placeholder; retry once at lower width if configured; do not
  crash list.

## Implementation Blueprint for Emby External Launcher

- **Existing services:** `ImageCache` (`Services/ImageCache.cs`), `EmbyApiClient.GetImageBytesAsync`
  (`RestRequest("/Items/{Id}/Images/{Type}", Method.Get)` with `width`/`tag` parameters),
  `GetImageUrl(itemId, imageType, tag, width)`, `ImageCacheFactory.Create(api, main)`,
  `ItemTile.LoadImageAsync(cache)`, `DetailsViewModel` artwork loading, `PlayerViewModels`
  album/video art loading.
- **Changes:**
  - Add `GetUserImageUrl`/`GetUserImageBytesAsync` for profile avatar
    (`Users/{userId}/Images/Primary`) using the same cache or separate size bucket.
  - Extend `ItemTile`/detail model to resolve the right image type and parent fallback:
    poster → `Primary` or parent (`SeriesPrimaryImageTag`/`ParentPrimaryImageItemId` for
    episodes), backdrop → `Backdrop/0` or parent backdrop, logo → `ImageTags["Logo"]`, thumb →
    `Thumb` (episodes) else `Primary`.
  - Request widths by role: poster `PosterRequestWidth` (300), backdrop
    `BackdropRequestWidth` (1280), thumb ~400–600 (new setting or derived), logo ~300; cap
    concurrency; add width/tag to cache key (already present per description; verify).
  - Add lazy load trigger: load image only when tile container is realized/virtualized (e.g.,
    `Loaded` event or binding with `IsVisible`), cancel in-flight when recycled.
  - Add cache cleanup: delete files not touched within N days or exceeding size, on startup or
    background; keep atomic writes.
  - Never log full image URLs with tokens; tests assert no `api_key`/token strings in
    `launcher.log` after image loads.
- **Data models:** use `BaseItemDto.ImageTags`, `BackdropImageTags`, `ParentBackdrop*`,
  `SeriesPrimaryImageTag`, `PrimaryImageAspectRatio`; no new DTOs needed.
- **Acceptance tests:** image URL includes width/tag and resolves via live read-only request to
  non-empty bytes (replace existing hardcoded test noted in `Progess.md` B); repeated request
  served from disk cache; concurrent requests deduped; missing tag falls back to placeholder;
  user avatar loads; cache eviction removes old files; `launcher.log` contains no secrets.
