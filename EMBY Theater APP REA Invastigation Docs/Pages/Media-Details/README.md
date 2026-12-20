# Media Details — Overview

Route: `/item` and `/item/item.html` → `item/item.js` (125,555 bytes) + `item/item.html`
(31,512 bytes); route flags: `autoFocus:!1`, `adjustHeaderForEmbeddedScroll:!0`,
`supportsThemeMedia:!0`, `transition:!0`, `searchButton:"!tv"`, `userButton:"!tv"`.
Evidence: `[SRC-WEB]` route objects (`app.js`), `item/*` (sizes and selected symbols; large
controller was not read completely), `apiclient.js` item APIs, `[SRC-API]` `BaseItemDto`.
Because `item/item.js` is large and was only partially inspected, layout specifics beyond the
verified API/route/model evidence are marked `[INFERRED]`.

## Pages in this folder

- [Movie Details](Movie-Details.md)
- [TV Show Details](TV-Show-Details.md)
- [Episode Details](Episode-Details.md)
- [Music Details](Music-Details.md)
- [Artwork and Metadata](Artwork-and-Metadata.md)

## Reference structure (verified anchors)

- **Single generic details controller** handles all item types (`item/item.js`), driven by the
  item's `Type`/`MediaType` (`Movie`, `Series`, `Season`, `Episode`, `MusicAlbum`,
  `MusicArtist`, `Audio`, `Book`, `Game`, `Playlist`, `BoxSet`, etc.).
- **Item load:** `getItem(userId, itemId, options)` → `GET Users/{userId}/Items/{itemId}` with
  fields expanded; the page uses `item/item.html` template with sections for poster/backdrop,
  title, metadata line, overview, primary actions, cast/crew, media info and children.
- **Children/related data** come from separate endpoints/functions:
  `getSeasons` (`Shows/{seriesId}/Seasons`), `getEpisodes` (`Shows/{seriesId}/Episodes`),
  `getSimilarItems` (`Items/{id}/Similar`), `getThemeMedia` (`Items/{id}/ThemeMedia`),
  `getIntros` (`Users/{uid}/Items/{id}/Intros`), `getSpecialFeatures`,
  `getLocalTrailers`, `getAdditionalParts`, plus Library item endpoints for children.
- **Artwork:** primary poster/card image, backdrop (`Backdrop` / `Backdrop/0`), logo (`Logo`),
  thumbnail (`Thumb`), banner, disc art; URLs built by `getImageUrl(s)` from item
  `ImageTags`/`BackdropImageTags` (`ImageType` values in `[SRC-API] Model/ImageType.cs`).
- **Actions:** Play/Resume (`playbackManager.play({items:[item]})`), Favorite
  (`FavoriteItems`), Mark Played/Unplayed (`PlayedItems`), context menu (`itemContextMenu`),
  "More"/overflow actions; audio albums get Play/Shuffle/Instant Mix.
- **Theme media:** the route supports theme media (`supportsThemeMedia: true`); the theme
  video/song endpoint provides background media while viewing details (`[INFERRED]` rendering
  behavior; route flag and API verified).
- **Header:** back button (history back), title set to item name, search hidden on TV
  (`searchButton:"!tv"`), user button hidden on TV (`userButton:"!tv"`).

## Common data model (item details)

Authoritative C# DTO: `src/Emby.ApiClient/Model/BaseItemDto.cs` (103 KB). Properties relevant to
details pages (verified in generated model):
- Identity/classification: `Id`, `ServerId`, `Name`, `OriginalTitle`, `SortName`, `Type`,
  `MediaType`, `CollectionType`, `IsFolder`, `ParentId`, `Path`, `Container`.
- Presentation: `Overview`, `Taglines`, `Genres`, `GenreItems`, `ProductionYear`, `PremiereDate`,
  `OfficialRating`, `CustomRating`, `CommunityRating`, `CriticRating`, `RunTimeTicks`,
  `EndDate`, `Status`, `AirDays`, `AirTime`, `SeriesName`, `SeriesId`, `SeasonId`, `SeasonName`,
  `IndexNumber`, `ParentIndexNumber`, `OriginalLanguage`, `AspectRatio`, `Video3DFormat`.
- Artwork: `ImageTags`, `BackdropImageTags`, `ParentBackdropImageTags`, `ParentBackdropItemId`,
  `ParentPrimaryImageItemId`, `PrimaryImageAspectRatio`, `SeriesPrimaryImageTag`,
  `SeriesStudio`, `Logo` via `ImageTags["Logo"]`.
- People: `People` (`BaseItemPerson` with `Id`, `Name`, `Role`, `Type`, `PrimaryImageTag`),
  `Studios`, `RemoteTrailers`.
- User state: `UserData` (`Played`, `PlayedPercentage`, `PlayCount`, `IsFavorite`,
  `PlaybackPositionTicks`, `UnplayedItemCount`, `LastPlayedDate`).
- Technical: `MediaSources` (`MediaSourceInfo`), `MediaStreams` (`MediaStream`), `Chapters`
  (`ChapterInfo`), `ProviderIds`, `Width`, `Height`, `Bitrate`, `Size`, `VideoCodecs`,
  `AudioCodecs`, `Subtitles`, `HasSubtitles`.
- Children: `ChildCount`, `RecursiveItemCount`, `SeriesCount`, `SeasonCount`, `EpisodeCount`
  (names per generated model; used by item page children listing).

## Implementation Blueprint for Emby External Launcher

- **Existing:** `DetailsViewModel` (`CatalogViewModels.cs:841-1089`) + `Views/DetailsView.xaml`
  render real metadata from `GetItemAsync`: overview, genres, ratings, studios,
  directors/writers, cast, provider ids, play stats, media sources/streams (resolution, codecs,
  frame rate, bitrates, container, path/size), audio/subtitle tracks, child items. Playback via
  `PlayVideoAsync`/`PlayAudioQueueAsync`; favorite/watched commands exist.
- **Known gaps (`Progess.md` B):** details load is fire-and-forget with no loading indicator;
  `Title`/`Subtitle` not refreshed from the full item; no activity for More Like This/trailers/
  theme media; no audio album details depth; actions may lack full item-specific sets.
- **Blueprint per type:** implement shared `DetailsViewModel` sections (hero/overview/people/
  media info/related/actions) with type-specific visibility flags (`IsMovie`, `IsSeries`,
  `IsEpisode`, `IsAlbum`, `IsArtist`, `IsPlaylist`) and templates; load item + children in
  parallel with `Task.WhenAll` and cancellation; show loading state; refresh title from full item.
- **Services/API:** `EmbyApiClient.GetItemAsync`, `GetSeasonsAsync`, `GetEpisodesAsync`,
  `GetSimilarAsync`, `GetSpecialFeaturesAsync`, `GetLocalTrailersAsync`, `GetIntrosAsync`,
  `GetThemeMediaAsync`, `SetFavoriteAsync`, `SetPlayedAsync`; `ImageCache`; `MainViewModel`
  playback commands.
- **Navigation:** `MainViewModel.ShowDetails(BaseItemDto)` sets selected item and navigates to
  `AppPage.Details`; child item selection replaces current details (with a back stack) or opens
  selected item; "Go to Series" from episode navigates to series details.
- **Acceptance:** each type's [type].md `Implementation Blueprint` section; shared tests in
  `../../Migration/Acceptance-Tests.md`.
