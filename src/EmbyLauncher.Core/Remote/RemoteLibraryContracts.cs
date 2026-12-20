namespace EmbyLauncher.Core.Remote;

/// <summary>One selectable external player option exposed to Media Remote.</summary>
public sealed class RemotePlayerOption
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Recommended { get; set; }
    public bool Installed { get; set; }
    public bool Available { get; set; }
    public bool Selected { get; set; }
    public bool SupportsInstanceReuse { get; set; }
    public string Executable { get; set; } = string.Empty;
    public string DetectedExecutable { get; set; } = string.Empty;
    public string? DownloadUrl { get; set; }
    public string Note { get; set; } = string.Empty;
}

/// <summary>External player configuration snapshot used by the Media Remote app.</summary>
public sealed class RemotePlayerConfiguration
{
    public bool Enabled { get; set; }
    public string PreferredPlayer { get; set; } = "PotPlayer";
    public string RecommendedPlayer { get; set; } = "PotPlayer";
    public string RecommendedDownloadUrl { get; set; } = "https://potplayer.tv/";
    public bool CanEnable { get; set; }
    public string Message { get; set; } = string.Empty;
    public List<RemotePlayerOption> Players { get; set; } = new();
}

/// <summary>Mutation request for External Player settings from Media Remote.</summary>
public sealed class RemotePlayerSettingsUpdate
{
    public bool? Enabled { get; set; }
    public string? PreferredPlayer { get; set; }
    public string? PotPlayerExecutable { get; set; }
    public string? PotPlayerArguments { get; set; }
    public string? MpcHcExecutable { get; set; }
    public string? VlcExecutable { get; set; }
    public string? MpvExecutable { get; set; }
    public string? CustomExecutable { get; set; }
}

/// <summary>
/// App-layer contract backing Media Remote library playback and external player
/// configuration. Core's server never invents player or playback state.
/// </summary>
public interface IRemoteLibraryController
{
    Task<RemotePlayerConfiguration> GetPlayerConfigurationAsync(CancellationToken ct = default);
    Task<RemoteCommandResult> UpdatePlayerConfigurationAsync(RemotePlayerSettingsUpdate? update,
        CancellationToken ct = default);
    Task<RemoteCommandResult> PlayItemAsync(string itemId, IReadOnlyList<string>? queueItemIds,
        CancellationToken ct = default);
}
