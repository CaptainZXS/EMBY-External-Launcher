using System.Text.Json;
using System.Text.Json.Serialization;

namespace EmbyLauncher.Core.Models;

/// <summary>
/// Small app-level types that are not part of the official Emby.ApiClient
/// model set. All server DTOs come from Emby.ApiClient.Model.
/// </summary>

public sealed class ItemQuery
{
    /// <summary>Default field set: everything the Emby UI reads from a list item.</summary>
    public const string DefaultFields =
        "Path,MediaSources,RunTimeTicks,PrimaryImageAspectRatio,Container,Size,Overview," +
        "Genres,CommunityRating,CriticRating,OfficialRating,ProductionYear,PremiereDate,People," +
        "Studios,ProviderIds,DateCreated,DateModified,ChildCount,RecursiveItemCount,SeriesName,SeasonName," +
        "IndexNumber,ParentIndexNumber,ImageTags,BackdropImageTags,ParentThumbItemId," +
        "ParentThumbImageTag,PrimaryImageTag,MediaStreams,UserData,Status,Taglines," +
        "OriginalTitle,EndDate,Album,AlbumId,AlbumPrimaryImageTag,Artists,ArtistItems,AlbumArtists,Chapters";

    public string? Ids { get; set; }
    public string? ParentId { get; set; }
    public string? SearchTerm { get; set; }
    public int StartIndex { get; set; }
    public int Limit { get; set; } = 60;
    public string? SortBy { get; set; }
    public string? SortOrder { get; set; }
    public string? IncludeItemTypes { get; set; }
    public string? ExcludeItemTypes { get; set; }
    public string? MediaTypes { get; set; }
    public string? Filters { get; set; }
    public string? Genres { get; set; }
    public string? Years { get; set; }
    public string? Studios { get; set; }
    public string? Person { get; set; }
    public bool? IsFavorite { get; set; }
    public bool? IsPlayed { get; set; }
    public bool Recursive { get; set; }
    public string? Fields { get; set; } = DefaultFields;
}

// ---------------------------------------------------------------- WebSocket
// The official C# client does not ship a WebSocket client, so the launcher
// keeps a small isolated extension for the documented /embywebsocket channel.

public sealed class WebSocketMessage
{
    [JsonPropertyName("MessageType")] public string? MessageType { get; set; }
    [JsonPropertyName("Data")] public JsonElement Data { get; set; }
}

public sealed class PlayRequestDto
{
    [JsonPropertyName("ItemIds")] public string[]? ItemIds { get; set; }
    [JsonPropertyName("PlayCommand")] public string? PlayCommand { get; set; }
    [JsonPropertyName("StartPositionTicks")] public long? StartPositionTicks { get; set; }
    [JsonPropertyName("MediaSourceId")] public string? MediaSourceId { get; set; }
    [JsonPropertyName("AudioStreamIndex")] public int? AudioStreamIndex { get; set; }
    [JsonPropertyName("SubtitleStreamIndex")] public int? SubtitleStreamIndex { get; set; }
}

public sealed class PlaystateRequestDto
{
    [JsonPropertyName("Command")] public string? Command { get; set; }
    [JsonPropertyName("SeekPositionTicks")] public long? SeekPositionTicks { get; set; }
}

public sealed class GeneralCommandDto
{
    [JsonPropertyName("Name")] public string? Name { get; set; }
    [JsonPropertyName("Arguments")] public JsonElement Arguments { get; set; }
}
