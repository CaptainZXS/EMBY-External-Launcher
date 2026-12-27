using System.Text.Json;
using System.Text.Json.Serialization;

namespace EmbyLauncher.Server.Models;

/// <summary>Shared wire models. Field names match server/API_CONTRACT.md exactly.</summary>
public static class ServerJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

public sealed class ServerInfoDto
{
    public string ServerId { get; set; } = string.Empty;
    public string ServerName { get; set; } = string.Empty;
    public string ApiVersion { get; set; } = "1.0";
    public string Version { get; set; } = "1.0.0";
    public string Platform { get; set; } = "windows";
    public bool Initialized { get; set; }
    public bool LocalNetworkOnly { get; set; } = true;
    public int Port { get; set; }
    public List<string> LanAddresses { get; set; } = new();
}

public sealed class UserDto
{
    public string Id { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public bool IsAdmin { get; set; } = true;
    public string CreatedAt { get; set; } = string.Empty;
}

public sealed class AuthResponseDto
{
    public string Token { get; set; } = string.Empty;
    public UserDto User { get; set; } = new();
    public ServerInfoDto Server { get; set; } = new();
}

public sealed class InitializeRequest
{
    public string ServerName { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string ConfirmPassword { get; set; } = string.Empty;
    public int? Port { get; set; }
}

public sealed class LoginRequest
{
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

/// <summary>Emby-compatible AuthenticateByName body (Username / Pw).</summary>
public sealed class EmbyLoginRequest
{
    public string Username { get; set; } = string.Empty;
    [JsonPropertyName("Pw")]
    public string Pw { get; set; } = string.Empty;
}

public sealed class RegisteredFolderDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Reference { get; set; } = string.Empty;
    public string Kind { get; set; } = "path";
    public bool PermissionGranted { get; set; } = true;
    public bool Available { get; set; } = true;
    public string AddedAt { get; set; } = string.Empty;
    public string? LastCheckedAt { get; set; }
}

public sealed class FolderListDto
{
    public List<RegisteredFolderDto> Folders { get; set; } = new();
}

public sealed class LibraryListDto
{
    public List<LibraryDto> Libraries { get; set; } = new();
}

public sealed class ScanListDto
{
    public List<ScanProgressDto> Scans { get; set; } = new();
}

public sealed class FolderRequest
{
    public string Name { get; set; } = string.Empty;
    public string Reference { get; set; } = string.Empty;
    public string Kind { get; set; } = "path";
}

public sealed class LibraryDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "movies";
    public List<string> FolderIds { get; set; } = new();
    public string CreatedAt { get; set; } = string.Empty;
}

public sealed class LibraryRequest
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "movies";
    public List<string> FolderIds { get; set; } = new();
}

public sealed class TrackDto
{
    public string? Codec { get; set; }
    public string? Language { get; set; }
    public int? Channels { get; set; }
    public string? Title { get; set; }
}

public sealed class MediaItemDto
{
    public string Id { get; set; } = string.Empty;
    public string LibraryId { get; set; } = string.Empty;
    public string FolderId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string FileReference { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public string MediaType { get; set; } = "video";
    public string? Container { get; set; }
    public double? DurationSeconds { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public double? FrameRate { get; set; }
    public string? VideoCodec { get; set; }
    public string? AudioCodec { get; set; }
    public long? Bitrate { get; set; }
    public List<TrackDto>? AudioTracks { get; set; }
    public List<TrackDto>? SubtitleTracks { get; set; }
    public string? DateModified { get; set; }
    public string? SeriesName { get; set; }
    public int? SeasonNumber { get; set; }
    public int? EpisodeNumber { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public int? TrackNumber { get; set; }
    public bool ArtworkLandscape { get; set; }
    public bool ArtworkPortrait { get; set; }
    public double? ArtworkSourcePositionSeconds { get; set; }
    public string MetadataProvider { get; set; } = "none";
    public string? MetadataUpdatedAt { get; set; }
    public string ScanSignature { get; set; } = string.Empty;
    public bool Unavailable { get; set; }
}

public sealed class ItemsResponseDto
{
    public List<MediaItemDto> Items { get; set; } = new();
    public int TotalCount { get; set; }
}

public sealed class UserItemDataDto
{
    public string ItemId { get; set; } = string.Empty;
    public bool Played { get; set; }
    public bool Favorite { get; set; }
    public double PositionSeconds { get; set; }
    public string UpdatedAt { get; set; } = string.Empty;
}

public sealed class ScanProgressDto
{
    public string ScanId { get; set; } = string.Empty;
    public string LibraryId { get; set; } = string.Empty;
    public string Status { get; set; } = "queued";
    public string CurrentLibrary { get; set; } = string.Empty;
    public int FilesDiscovered { get; set; }
    public int FilesProcessed { get; set; }
    public int FilesRemaining { get; set; }
    public int Errors { get; set; }
    public List<string> ErrorDetails { get; set; } = new();
    public bool Completed { get; set; }
    public string StartedAt { get; set; } = string.Empty;
    public string? FinishedAt { get; set; }
}

public sealed class ArtworkJobDto
{
    public string JobId { get; set; } = string.Empty;
    public string Scope { get; set; } = "item";
    public string TargetId { get; set; } = string.Empty;
    public string Status { get; set; } = "queued";
    public int Total { get; set; }
    public int Processed { get; set; }
    public int Succeeded { get; set; }
    public int Failed { get; set; }
    public List<string> Errors { get; set; } = new();
    public bool Completed { get; set; }
}

public sealed class ArtworkRecordDto
{
    public string Id { get; set; } = string.Empty;
    public string ItemId { get; set; } = string.Empty;
    public string Variant { get; set; } = "landscape";
    public string FilePath { get; set; } = string.Empty;
    public int? Width { get; set; }
    public int? Height { get; set; }
    public long? Bytes { get; set; }
    public double? SourcePositionSeconds { get; set; }
    public string GeneratedAt { get; set; } = string.Empty;
}

public sealed class ArtworkRequest
{
    public string? Variant { get; set; }
}

public sealed class ErrorDto
{
    public string Code { get; set; } = "INTERNAL_ERROR";
    public string Message { get; set; } = string.Empty;
}

public sealed class ServerException : Exception
{
    public int Status { get; }
    public string Code { get; }

    public ServerException(int status, string code, string message) : base(message)
    {
        Status = status;
        Code = code;
    }
}
