# Backend — Data Models

Evidence: `[SRC-API]` generated models in `src/Emby.ApiClient/Model/` (same as
`Emby.ApiClients` clone at commit f8499bd) — file sizes and property usage verified by targeted
inspection; `[SRC-WEB]` JS consumption of JSON from `modules/emby-apiclient/*` and page modules;
`[SRC-WIN]`/`[SRC-ELEC]` do not handle Emby DTOs.

## 1. Core DTO map (official C# client)

| DTO file (`src/Emby.ApiClient/Model/`) | Size | Purpose / key properties |
| --- | --- | --- |
| `BaseItemDto.cs` | 103 KB | Universal item/model for libraries, folders, movies, series, seasons, episodes, artists, albums, audio, playlists, channels, recordings, etc. Properties listed below. |
| `QueryResultBaseItemDto.cs` | 3.6 KB | `Items` (`List<BaseItemDto>`), `TotalRecordCount`, `StartIndex`, plus search `ItemTypes`? (JS `getSearchResults` sets `ItemTypes`; verify whether C# DTO has `ItemTypes` property; if absent, read raw JSON) |
| `BaseItemPerson.cs` | 5 KB | `Id`, `Name`, `Role`, `Type` (`Actor`, `Director`, `Writer`, `GuestStar`, `Producer`, `Composer`, ...), `PrimaryImageTag` |
| `UserItemDataDto.cs` | 9 KB | `Played`, `PlayedPercentage`, `PlayCount`, `IsFavorite`, `LastPlayedDate`, `PlaybackPositionTicks`, `UnplayedItemCount`, `Key`, `ItemId` |
| `MediaSourceInfo.cs` | 33.7 KB | `Id`, `Path`, `Protocol`, `Container`, `Size`, `Bitrate`, `RunTimeTicks`, `Name`, `SupportsDirectPlay`, `SupportsDirectStream`, `SupportsTranscoding`, `DirectStreamUrl`, `TranscodingUrl`, `TranscodingSubProtocol`, `TranscodingContainer`, `IsRemote`, `RequiredHttpHeaders`, `DefaultAudioStreamIndex`, `DefaultSubtitleStreamIndex`, `MediaStreams` (`List<MediaStream>`), `OpenToken`, `LiveStreamId`, `BufferMs`, `Type` etc. |
| `MediaStream.cs` | 42.8 KB | `Index`, `Type` (`MediaStreamType`), `Codec`, `CodecTag`, `Language`, `Country`, `DisplayTitle`, `Title`, `IsDefault`, `IsForced`, `IsExternal`, `DeliveryMethod` (`SubtitleDeliveryMethod`), `DeliveryUrl`, `IsExternalUrl`, `IsTextSubtitleStream`, `SupportsExternalStream`, `Path`, `Width`, `Height`, `AverageFrameRate`, `RealFrameRate`, `BitRate`, `Channels`, `ChannelLayout`, `SampleRate`, `Profile`, `Level`, `PixelFormat`, `RefFrames`, `AspectRatio`, `IsInterlaced`, `IsAVC`, `IsHearingImpaired`, `Score`, `AttachmentSize`, `Comment`, `ExtendedVideoType/SubType`, etc. |
| `MediaStreamType.cs` | 1.8 KB | enum: `Audio`, `Video`, `Subtitle`, `EmbeddedImage`, ... |
| `SubtitleDeliveryMethod.cs` | 1.4 KB | `Encode`, `Embed`, `External`, `Hls`, `Drop` |
| `PlayMethod.cs` | 1 KB | `DirectPlay`, `DirectStream`, `Transcode` |
| `PlaybackStartInfo.cs`, `PlaybackProgressInfo.cs` (21 KB each), `PlaybackStopInfo.cs` (10.9 KB) | — | Playback session report payloads (see `Playback-Data-Flow.md`) |
| `PlaybackInfoRequest.cs` (14.9 KB), `PlaybackInfoResponse.cs` (4.3 KB) | — | PlaybackInfo POST body (DeviceProfile, UserId, MaxStreamingBitrate, MediaSourceId, audio/subtitle indices, start ticks, EnableDirectPlay/DirectStream/DirectStreamWithTranscoding?, AutoOpenLiveStream, ...) and response (`MediaSources`, `PlaySessionId`, `ErrorCode`) |
| `DeviceProfile.cs`, `DirectPlayProfile.cs`, `TranscodingProfile.cs`, `ContainerProfile.cs`, `CodecProfile.cs`, `ProfileCondition.cs`, `ResponseProfile.cs`, `SubtitleProfile.cs`, `CodecConfiguration.cs` | — | DLNA/streaming capability negotiation model sent in PlaybackInfo |
| `AuthenticationAuthenticationResult.cs`, `UserDto.cs`, `UserPolicy.cs`, `UserConfiguration.cs`, `AuthenticateUserByName.cs`, `CreateUserByName.cs`, `UpdateUserPassword.cs`, `ForgotPassword.cs`, `ForgotPasswordPin.cs`, `PinRedeemResult.cs` | — | Auth/users |
| `UserConfiguration.cs` (15.3 KB) | — | user settings: `PlaybackSettings`? `GroupedFolders`, `SubtitleMode`, `DefaultAudioLanguage`, `DefaultSubtitleLanguage`, `HidePlayedInLatest`, etc. (`UserConfiguration` also contains policy-independent user preferences) |
| `AllThemeMediaResult.cs`, `ThemeMediaResult.cs` (4.1 KB), `ChapterInfo.cs` (5.3 KB) | — | theme media and chapters (`StartPositionTicks`, `Name`, `ImageTag`, `ImageDateModified`) |
| `PersonLookupInfo.cs`, `MovieInfo.cs`, `SeriesInfo.cs`, `AlbumInfo.cs`, `ArtistInfo.cs`, `SongInfo.cs`, `MusicVideoInfo.cs`, `BookInfo.cs`, `GameInfo.cs`, `TrailerInfo.cs` | — | Lookup/remote-search models (not item page DTOs) |
| `RecommendationDto.cs`, `RecommendationType.cs` | — | movie recommendations if endpoint returns these |
| `DisplayPreferences.cs`, `NameValuePair.cs` | — | legacy display preferences |
| `VirtualFolderInfo.cs`, `LibraryOptionInfo.cs`, `LibraryOptions.cs`, `LibraryOptionInfo`/`LibraryTypeOptions`, `MediaPathInfo`, `PathSubstitution.cs` | — | library admin |
| `DeviceProfile`-related and `DevicesDeviceInfo.cs`, `DevicesDeviceOptions.cs`, `DevicesLocalFileInfo.cs` | — | devices |
| `SessionSessionInfo.cs` (18.6 KB), `SessionUserInfo.cs`, `PlayerStateInfo.cs` (12.3 KB), `PlayState.cs`? (not in file list; `PlayerStateInfo` fields) | — | session admin/remote control |
| `GeneralCommand.cs`, `PlayRequest.cs`, `PlaystateRequest.cs`, `PlaystateCommand.cs`, `PlayCommand.cs`, `PlayCommand` | — | remote control commands |
| `TaskInfo.cs`, `TaskTriggerInfo.cs`, `TaskState.cs`, `TaskResult.cs` | — | scheduled tasks |
| `ActivityLogEntry.cs`, `LogFile.cs`, `SystemInfo.cs` (26.7 KB), `PublicSystemInfo.cs` (6.6 KB) | — | system/admin/logging |
| `LiveTv*.cs` (large set), `RecordingInfo`? etc. | — | Live TV models |
| `Notifications` models: `UserNotificationInfo.cs` (11.5 KB), `NotificationTypeInfo.cs`, `NotificationCategoryInfo.cs`, `NotificationsNotificationLevel.cs` | — | server notifications |
| `Playlist`/`Playlists*` models | — | playlists |
| `Sync*.cs` (SyncJob 18 KB, SyncJobItem 12 KB, SyncJobRequest 11.6 KB, SyncDialogOptions, SyncDataRequest/Response, SyncedItem, SyncTarget, SyncQualityOption, SyncProfileOption, SyncJobOption, SyncJobStatus, SyncJobItemStatus, SyncCategory) | — | sync/downloads |
| `PackageInfo.cs` (15.8 KB), `PackageVersionInfo.cs`, `PackageVersionClass`, `PackageTargetSystem`, `InstallationInfo.cs` | — | plugins/packages |
| `Connect*.cs` (`ConnectUserLinkResult`, `ConnectConnectAuthenticationExchangeResult`, `ConnectUserLinkType`) | — | Emby Connect |
| `ExternalIdInfo.cs`, `ExternalUrl.cs`, `BaseItemDto.ProviderIds` | — | provider links |
| `Serialization` custom converters etc. | — | `Client/Serialization/*` |

## 2. Fields of `BaseItemDto` most used by pages (verified property names)

Inspect `BaseItemDto.cs` for exact types/nullability before binding. Commonly used:

- Identity: `Id`, `ServerId`, `Name`, `OriginalTitle`, `SortName`, `ForcedSortName`, `Type`,
  `MediaType`, `CollectionType`, `IsFolder`, `ParentId`, `Path`, `Container`, `ProductionYear`,
  `PremiereDate`, `DateCreated`, `OfficialRating`, `CustomRating`, `CommunityRating`,
  `CriticRating`, `RunTimeTicks`, `EndDate`, `Status`, `AirDays`, `AirTime`, `SeriesName`,
  `SeriesId`, `SeasonId`, `SeasonName`, `IndexNumber`, `ParentIndexNumber`, `AlbumId`,
  `AlbumArtist`, `Album`, `Artists`, `ArtistItems`, `AlbumArtist` etc.
- Text/art: `Overview`, `Taglines`, `Genres`, `GenreItems`, `Studios`, `People`, `ProviderIds`,
  `RemoteTrailers`, `ImageTags`, `BackdropImageTags`, `ParentBackdropImageTags`,
  `ParentBackdropItemId`, `ParentPrimaryImageItemId`, `SeriesPrimaryImageTag`,
  `PrimaryImageAspectRatio`, `Logo` not a property but `ImageTags["Logo"]`, `LockData`,
  `LockedFields`.
- User state: `UserData` (`UserItemDataDto`), `PlayedPercentage`, `UnplayedItemCount`.
- Playback: `MediaSources`, `MediaStreams`, `Chapters`, `VideoType`, `IsoType`, `Container`,
  `Bitrate`, `Size`, `Width`, `Height`, `AspectRatio`, `VideoCodecs`, `AudioCodecs`,
  `Subtitles`, `HasSubtitles`, `HasTrailer`, `HasThemeSong`, `HasThemeVideo`.
- Children/library: `ChildCount`, `RecursiveItemCount`, `SeriesCount`, `SeasonCount`,
  `EpisodeCount`? (verify exact names in `BaseItemDto.cs`), `IsFolder`, `IsFavorite`? (it's in
  `UserData`), `SpecialFeatureCount`, `LocalTrailerCount`.
- `Chapters`: `List<ChapterInfo>` (`StartPositionTicks`, `Name`, `ImageTag`).
- `MediaSources`: `List<MediaSourceInfo>`; `MediaStreams`: `List<MediaStream>`.

## 3. JSON/usage conventions

- **JS client** consumes plain JSON (nullable properties omitted or null); it normalizes
  `MediaSources` in `getPlaybackInfo` (`normalizePlaybackInfoMediaSource`). JS `createImageUrl`
  etc. use item fields directly.
- **C# client** uses ServiceStack.Text / System.Text.Json converters (`Client/Serialization/`);
  property names map to JSON camelCase/PascalCase via serializers; `DateTimeOffset?`,
  `long?` ticks for durations/positions (1 tick = 100 ns; 10,000 ticks = 1 ms; 10,000,000
  ticks = 1 s).
- **Search result `ItemTypes`**: the web `getSearchResults` attaches `ItemTypes` to the result
  object (server includes it when `IncludeSearchTypes` is on). Verify whether
  `QueryResultBaseItemDto` exposes it; if not, add a local wrapper DTO or parse JSON.
- **Local launcher DTOs:** `src/EmbyLauncher.Core/Models/Dtos.cs` has small local records
  (check before adding new ones); `CatalogViewModels.ItemTile` maps `BaseItemDto` to UI.

## 4. Device profile used by reference libmpv (`plugins/libmpv.js` `getDeviceProfile`)

Verified values: `MaxStreamingBitrate = 200000000`, `MaxStaticBitrate = 200000000`,
`MusicStreamingTranscodingBitrate = 192000`; `DirectPlayProfiles` = `{Type:"Video"}`,
`{Type:"Audio"}` (container null = all); `TranscodingProfiles`: Video `ts` HLS `h264,mpeg2video,hevc`
+ audio `ac3,mp3,aac`, `Context:"Streaming"`, `Protocol:"hls"`, `MaxAudioChannels:"6"`,
`MinSegments:1`, `BreakOnNonKeyFrames:true`, `ManifestSubtitles:"vtt"`, `SegmentLength:"3"`;
Audio `ts` HLS `aac` + `BreakOnNonKeyFrames:true`, `SegmentLength:"3"`; Audio `mp3` HTTP;
`ContainerProfiles`, `CodecProfiles` further values not fully extracted. For LibVLC launcher use
its own profile—do not copy these numbers blindly; derive from LibVLC capabilities.

## Implementation Blueprint for Emby External Launcher

- **Reuse generated models** (`Emby.ApiClient.Model`) everywhere in Core/App; never duplicate
  `BaseItemDto`/`MediaSourceInfo`/etc. Local models only for service-level concerns
  (`PlaybackSource`, `PlaybackTrack`, `PlaybackStatusSnapshot`, settings, UI state).
- **Verify property names** against `src/Emby.ApiClient/Model/*.cs` before use; if a JSON field
  the web client relies on is absent from the C# DTO (e.g., `ItemTypes` on search results,
  `HomeSections` descriptors, `MediaSegments` if later added), define a small local DTO in
  `EmbyLauncher.Core/Models` and deserialize that server response explicitly, documenting the
  generated-client gap.
- **Mapping rules:** keep `ItemTile` mapping centralized; treat `UserData` null as unplayed/
  non-favorite; format ticks with `PresentationFormat`; never round-trip secrets in DTOs.
- **Acceptance:** unit tests for mapping fixture JSON to UI tiles; verify search `ItemTypes`
  handling; test PlaybackInfo response parsing incl. `PlaySessionId`; run live read-only
  deserialization checks against the local server for the DTOs used by new endpoints.
