using System.Text.Json;
using System.Text.Json.Serialization;

namespace EmbyLauncher.Core.Models;

/// <summary>
/// DTOs for the Emby REST API. Property names deliberately use the exact
/// PascalCase names emitted by Emby 4.x, so no naming policy is required.
/// </summary>

public class PublicSystemInfo
{
    [JsonPropertyName("ServerName")] public string? ServerName { get; set; }
    [JsonPropertyName("Version")] public string? Version { get; set; }
    [JsonPropertyName("Id")] public string? Id { get; set; }
    [JsonPropertyName("LocalAddresses")] public string[]? LocalAddresses { get; set; }
    [JsonPropertyName("RemoteAddresses")] public string[]? RemoteAddresses { get; set; }
}

public sealed class SystemInfo : PublicSystemInfo
{
    [JsonPropertyName("OperatingSystemDisplayName")] public string? OperatingSystemDisplayName { get; set; }
    [JsonPropertyName("OperatingSystem")] public string? OperatingSystem { get; set; }
    [JsonPropertyName("HttpServerPortNumber")] public int HttpServerPortNumber { get; set; }
    [JsonPropertyName("HttpsPortNumber")] public int HttpsPortNumber { get; set; }
    [JsonPropertyName("WebSocketPortNumber")] public int WebSocketPortNumber { get; set; }
    [JsonPropertyName("SupportsHttps")] public bool SupportsHttps { get; set; }
    [JsonPropertyName("SupportsLibraryMonitor")] public bool SupportsLibraryMonitor { get; set; }
    [JsonPropertyName("LocalAddress")] public string? LocalAddress { get; set; }
    [JsonPropertyName("WanAddress")] public string? WanAddress { get; set; }
    [JsonPropertyName("HasPendingRestart")] public bool HasPendingRestart { get; set; }
    [JsonPropertyName("IsInMaintenanceMode")] public bool IsInMaintenanceMode { get; set; }
    [JsonPropertyName("ProgramDataPath")] public string? ProgramDataPath { get; set; }
}

public sealed class AuthenticateByNameRequest
{
    [JsonPropertyName("Username")] public string Username { get; set; } = string.Empty;
    [JsonPropertyName("Pw")] public string Pw { get; set; } = string.Empty;
}

public sealed class AuthenticationResult
{
    [JsonPropertyName("User")] public UserDto? User { get; set; }
    [JsonPropertyName("SessionInfo")] public SessionInfoDto? SessionInfo { get; set; }
    [JsonPropertyName("AccessToken")] public string? AccessToken { get; set; }
    [JsonPropertyName("ServerId")] public string? ServerId { get; set; }
}

public sealed class UserDto
{
    [JsonPropertyName("Id")] public string? Id { get; set; }
    [JsonPropertyName("Name")] public string? Name { get; set; }
    [JsonPropertyName("ServerId")] public string? ServerId { get; set; }
    [JsonPropertyName("ServerName")] public string? ServerName { get; set; }
    [JsonPropertyName("HasPassword")] public bool HasPassword { get; set; }
    [JsonPropertyName("PrimaryImageTag")] public string? PrimaryImageTag { get; set; }
    [JsonPropertyName("LastLoginDate")] public DateTime? LastLoginDate { get; set; }
    [JsonPropertyName("Policy")] public UserPolicy? Policy { get; set; }
}

public sealed class UserPolicy
{
    [JsonPropertyName("IsDisabled")] public bool IsDisabled { get; set; }
    [JsonPropertyName("EnableMediaPlayback")] public bool EnableMediaPlayback { get; set; } = true;
}

public sealed class SessionInfoDto
{
    [JsonPropertyName("Id")] public string? Id { get; set; }
    [JsonPropertyName("UserId")] public string? UserId { get; set; }
    [JsonPropertyName("DeviceId")] public string? DeviceId { get; set; }
    [JsonPropertyName("Client")] public string? Client { get; set; }
    [JsonPropertyName("DeviceName")] public string? DeviceName { get; set; }
}

public sealed class ItemsResult
{
    [JsonPropertyName("Items")] public List<BaseItemDto> Items { get; set; } = new();
    [JsonPropertyName("TotalRecordCount")] public int TotalRecordCount { get; set; }
    [JsonPropertyName("StartIndex")] public int StartIndex { get; set; }
}

public sealed class BaseItemDto
{
    [JsonPropertyName("Id")] public string? Id { get; set; }
    [JsonPropertyName("Name")] public string? Name { get; set; }
    [JsonPropertyName("OriginalTitle")] public string? OriginalTitle { get; set; }
    [JsonPropertyName("Overview")] public string? Overview { get; set; }
    [JsonPropertyName("Year")] public int? Year { get; set; }
    [JsonPropertyName("ProductionYear")] public int? ProductionYear { get; set; }
    [JsonPropertyName("PremiereDate")] public DateTime? PremiereDate { get; set; }
    [JsonPropertyName("DateCreated")] public DateTime? DateCreated { get; set; }
    [JsonPropertyName("DateLastMediaAdded")] public DateTime? DateLastMediaAdded { get; set; }
    [JsonPropertyName("Genres")] public string[]? Genres { get; set; }
    [JsonPropertyName("CommunityRating")] public float? CommunityRating { get; set; }
    [JsonPropertyName("OfficialRating")] public string? OfficialRating { get; set; }
    [JsonPropertyName("RunTimeTicks")] public long? RunTimeTicks { get; set; }
    [JsonPropertyName("Path")] public string? Path { get; set; }
    [JsonPropertyName("FileName")] public string? FileName { get; set; }
    [JsonPropertyName("Container")] public string? Container { get; set; }
    [JsonPropertyName("Size")] public long? Size { get; set; }
    [JsonPropertyName("Width")] public int? Width { get; set; }
    [JsonPropertyName("Height")] public int? Height { get; set; }
    [JsonPropertyName("PrimaryImageTag")] public string? PrimaryImageTag { get; set; }
    [JsonPropertyName("PrimaryImageAspectRatio")] public double? PrimaryImageAspectRatio { get; set; }
    [JsonPropertyName("BackdropImageTags")] public string[]? BackdropImageTags { get; set; }
    [JsonPropertyName("ThumbnailImageTag")] public string? ThumbnailImageTag { get; set; }
    [JsonPropertyName("LogoImageTag")] public string? LogoImageTag { get; set; }
    [JsonPropertyName("ParentId")] public string? ParentId { get; set; }
    [JsonPropertyName("SeriesId")] public string? SeriesId { get; set; }
    [JsonPropertyName("SeasonId")] public string? SeasonId { get; set; }
    [JsonPropertyName("SeriesName")] public string? SeriesName { get; set; }
    [JsonPropertyName("ParentIndexNumber")] public int? ParentIndexNumber { get; set; }
    [JsonPropertyName("IndexNumber")] public int? IndexNumber { get; set; }
    [JsonPropertyName("IndexNumberEnd")] public int? IndexNumberEnd { get; set; }
    [JsonPropertyName("IsFolder")] public bool IsFolder { get; set; }
    [JsonPropertyName("MediaType")] public string? MediaType { get; set; }
    [JsonPropertyName("Type")] public string? Type { get; set; }
    [JsonPropertyName("CollectionType")] public string? CollectionType { get; set; }
    [JsonPropertyName("ChildCount")] public int? ChildCount { get; set; }
    [JsonPropertyName("RecursiveChildCount")] public int? RecursiveChildCount { get; set; }
    [JsonPropertyName("UserData")] public UserItemDataDto? UserData { get; set; }
    [JsonPropertyName("MediaSources")] public List<MediaSourceInfo>? MediaSources { get; set; }
}

public sealed class UserItemDataDto
{
    [JsonPropertyName("PlaybackPositionTicks")] public long PlaybackPositionTicks { get; set; }
    [JsonPropertyName("PlayCount")] public int PlayCount { get; set; }
    [JsonPropertyName("IsFavorite")] public bool IsFavorite { get; set; }
    [JsonPropertyName("Played")] public bool Played { get; set; }
    [JsonPropertyName("LastPlayedDate")] public DateTime? LastPlayedDate { get; set; }
}

public sealed class MediaSourceInfo
{
    [JsonPropertyName("Id")] public string? Id { get; set; }
    [JsonPropertyName("Path")] public string? Path { get; set; }
    [JsonPropertyName("Protocol")] public string? Protocol { get; set; }
    [JsonPropertyName("Container")] public string? Container { get; set; }
    [JsonPropertyName("FileSize")] public long? FileSize { get; set; }
    [JsonPropertyName("Bitrate")] public int? Bitrate { get; set; }
    [JsonPropertyName("RunTimeTicks")] public long? RunTimeTicks { get; set; }
    [JsonPropertyName("IsRemote")] public bool IsRemote { get; set; }
    [JsonPropertyName("MediaStreams")] public List<MediaStreamDto>? MediaStreams { get; set; }
}

public sealed class MediaStreamDto
{
    [JsonPropertyName("Index")] public int Index { get; set; }
    [JsonPropertyName("Type")] public string? Type { get; set; }
    [JsonPropertyName("Codec")] public string? Codec { get; set; }
    [JsonPropertyName("CodecTagString")] public string? CodecTagString { get; set; }
    [JsonPropertyName("DisplayTitle")] public string? DisplayTitle { get; set; }
    [JsonPropertyName("Language")] public string? Language { get; set; }
    [JsonPropertyName("Channels")] public int? Channels { get; set; }
    [JsonPropertyName("SampleRate")] public int? SampleRate { get; set; }
    [JsonPropertyName("BitRate")] public int? BitRate { get; set; }
    [JsonPropertyName("Width")] public int? Width { get; set; }
    [JsonPropertyName("Height")] public int? Height { get; set; }
    [JsonPropertyName("AverageFrameRate")] public float? AverageFrameRate { get; set; }
    [JsonPropertyName("IsDefault")] public bool IsDefault { get; set; }
    [JsonPropertyName("IsForced")] public bool IsForced { get; set; }
}

/// <summary>Shared playback check-in body (Sessions/Playing*).</summary>
public class PlaybackInfo
{
    [JsonPropertyName("ItemId")] public string? ItemId { get; set; }
    [JsonPropertyName("MediaSourceId")] public string? MediaSourceId { get; set; }
    [JsonPropertyName("PlayMethod")] public string? PlayMethod { get; set; }
    [JsonPropertyName("CanSeek")] public bool CanSeek { get; set; }
    [JsonPropertyName("IsPaused")] public bool IsPaused { get; set; }
    [JsonPropertyName("IsMuted")] public bool IsMuted { get; set; }
    [JsonPropertyName("PositionTicks")] public long PositionTicks { get; set; }
    [JsonPropertyName("VolumeLevel")] public int VolumeLevel { get; set; }
    [JsonPropertyName("AudioStreamIndex")] public int? AudioStreamIndex { get; set; }
    [JsonPropertyName("SubtitleStreamIndex")] public int? SubtitleStreamIndex { get; set; }
    [JsonPropertyName("PlaySessionId")] public string? PlaySessionId { get; set; }
    [JsonPropertyName("QueueableMediaTypes")] public string[] QueueableMediaTypes { get; set; } = { "Video" };
    [JsonPropertyName("EventName")] public string? EventName { get; set; }
    [JsonPropertyName("RepeatMode")] public string? RepeatMode { get; set; }
}

public sealed class PlaybackStartInfo : PlaybackInfo { }
public sealed class PlaybackProgressInfo : PlaybackInfo { }
public sealed class PlaybackStopInfo : PlaybackInfo { }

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
