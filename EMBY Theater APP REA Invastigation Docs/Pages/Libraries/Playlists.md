# Libraries — Playlists

Evidence: `[SRC-WEB]` `navdrawercontent.js` (non-TV drawer pushes `section:"playlists"` and
`section:"collections"` after the view list), `apiclient.js` (`getItems` fallback for
`SectionType:"playlists"`: `getItems(userId, {IncludeItemTypes:"Playlist", Recursive:true, ...})`;
`getPlayQueue` → `Sessions/PlayQueue`), import map (`addToList`, `playlists` modules exist via
`addToList`); `[SRC-API]` `PlaylistServiceApi` (15.9 KB), `PlaylistsAddToPlaylistInfo`,
`PlaylistsAddToPlaylistResult`, `PlaylistsPlaylistCreationResult`. Dedicated playlist UI files
were not fetched; visual descriptions beyond these facts are marked `[INFERRED]`.

## 1. What exists in the reference

- Playlists are first-class library items: `Type:"Playlist"`, fetched like other items
  (`Users/{userId}/Items?IncludeItemTypes=Playlist&Recursive=true`).
- The library drawer includes Playlists and Collections sections for non-TV layouts
  (`getLibraryDrawerHtml`: `menuItems.push({section:"playlists"}); menuItems.push({section:"collections"});`).
- Generated C# `PlaylistServiceApi` methods (verified names):
  - `GetPlaylistsByIdItems(id, userId, startIndex, limit, fields, enableImages, enableUserData, imageTypeLimit, enableImageTypes)` — list entries of a playlist.
  - `PostPlaylists(name, ids, mediaType)` — create a playlist from item ids.
  - `PostPlaylistsByIdItems(userId, ids, id)` — add items to playlist.
  - `DeletePlaylistsByIdItems(id, entryIds)` / `PostPlaylistsByIdItemsDelete(id, entryIds)` — remove entries.
  - `PostPlaylistsByIdItemsByItemidMoveByNewindex(itemId, id, newIndex)` — reorder entries.
  - `GetPlaylistsByIdAddtoplaylistinfo(userId, ids, id)` — info for "add to playlist" dialog.
- The web client has an `addToList` module in its import map and playback manager supports
  queues (`playQueueManager`, `queue`, `queueNext`, `getPlayQueue` → `Sessions/PlayQueue`).
- Playback of a playlist queues its items through `playbackManager.play({items})` with start index.

## 2. Visual/behavioral reconstruction `[INFERRED]`

- **Library root:** playlist cards (collage/primary image + name + item count) under a
  "Playlists" tab or section.
- **Playlist details:** header with name, item count, Play/Shuffle/Add-to-queue buttons, list of
  entries (thumbnails, title, artist/album or series/episode meta, duration/runtime, remove
  control when editable); ordering supports move up/down (server move endpoint).
- **Add to playlist:** item context menu → "Add to Playlist" → dialog listing existing playlists
  plus "New playlist" name input; calls add or create endpoint; result toast.
- **Create playlist:** from multi-select or add dialog; `PostPlaylists(name, ids, mediaType)`
  with mediaType matching items (e.g., "Audio"/"Video"); result id returned in
  `PlaylistsPlaylistCreationResult`.
- **Remove/reorder:** only when server user policy allows playlist management; errors surface.

## 3. Data/API summary

| Purpose | Web/JS or C# method | Endpoint (from generated naming) |
| --- | --- | --- |
| List playlists | `getItems(userId, {IncludeItemTypes:"Playlist", Recursive:true})` | `GET Users/{userId}/Items?...` |
| Playlist entries | `PlaylistServiceApi.GetPlaylistsByIdItems` | `GET Playlists/{id}/Items` |
| Create playlist | `PlaylistServiceApi.PostPlaylists` | `POST Playlists?name=...&ids=...&mediaType=...` |
| Add items | `PlaylistServiceApi.PostPlaylistsByIdItems` | `POST Playlists/{id}/Items?userId=...&ids=...` |
| Add-to-playlist info | `PlaylistServiceApi.GetPlaylistsByIdAddtoplaylistinfo` | `GET Playlists/{id}/AddToPlaylistInfo?...` |
| Remove entries | `DeletePlaylistsByIdItems` / `PostPlaylistsByIdItemsDelete` | `DELETE Playlists/{id}/Items?entryIds=...` / `POST Playlists/{id}/Items/Delete` |
| Move entry | `PostPlaylistsByIdItemsByItemidMoveBynewindex` | `POST Playlists/{id}/Items/{itemId}/Move/{newIndex}` |
| Play queue | `getPlayQueue(options)` / `Sessions/PlayQueue` | `GET Sessions/PlayQueue` |

Exact query parameter names for create/add come from C# generated method signatures (verified
parameter names in `PlaylistServiceApi.cs`).

## 4. States

- Empty playlists → "No playlists yet" with create action (if supported).
- Playlist without items → empty list; add action.
- Error on create/add/remove → toast with server message; list unchanged.
- Loading skeleton; refresh via route `canRefresh` (if list page).

## Implementation Blueprint for Emby External Launcher

- **Current:** no playlist UI in launcher (`Progess.md` C "Future ideas: ... playlists/next-episode
  automation"); `PlaylistServiceApi` available in vendored client.
- **Required components/ViewModels:**
  - `PlaylistViewModel` or extend `LibraryViewModel` with `IsPlaylist` mode + detail
    `PlaylistDetailsViewModel` (name, items, play/shuffle, remove/move commands).
  - `AddToPlaylistDialog` (list existing playlists from `GetItemsAsync(IncludeItemTypes=Playlist)`
    + new name field) opened from item context menu.
- **Required services/API wrappers in `EmbyApiClient`:** `GetPlaylistsAsync` (items query),
  `GetPlaylistItemsAsync(id)`, `CreatePlaylistAsync(name, ids, mediaType)`,
  `AddToPlaylistAsync(id, ids)`, `RemoveFromPlaylistAsync(id, entryIds)`,
  `MovePlaylistItemAsync(id, itemId, newIndex)` using generated `PlaylistServiceApi`.
- **Navigation:** drawer/sidebar "Playlists" entry to playlist list; selecting opens playlist
  details; playing queues entries via `AudioPlayerViewModel` (audio) or video queue
  (`PlaybackManager` queue support must be added for video sequential playback).
- **Settings:** none required; respects existing playback preferences.
- **Acceptance tests:** create playlist with 2 audio items → appears; add item → count grows;
  reorder/move → order persists on reload; remove → count drops; Play queues in order and
  advances automatically; permissions error (403) shows friendly message; no mutation tests
  against real server (use disposable server or stub).
