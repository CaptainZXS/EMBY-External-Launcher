using System.Net;
using Emby.ApiClient.Api;
using Emby.ApiClient.Model;
using EmbyLauncher.Core.Models;
using RestSharp;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Real Emby-backed storage index and media deletion. Every byte count comes
/// from Emby item metadata (Size or MediaSources.Size); folders are grouped
/// from server-reported Path values and their totals are sums of indexed
/// child items. Physical disk capacity and unindexed files are not exposed by
/// the Emby API and are never estimated.
/// </summary>
public sealed class StorageManagementService
{
    private const string ItemFields =
        "Path,MediaSources,Size,RunTimeTicks,MediaStreams,Width,Height,Container," +
        "ProductionYear,SeriesName,IndexNumber,ParentIndexNumber,DateCreated";
    private const string PlayableItemTypes =
        "Movie,Episode,Video,MusicVideo,Trailer,Audio";

    private readonly EmbyApiClient _api;
    private readonly AppLogger _logger;
    private readonly StorageCacheStore? _cache;
    private readonly string _scopeKey;
    private readonly int _pageSize;

    public StorageManagementService(EmbyApiClient api, AppLogger logger,
        StorageCacheStore? cache = null, string scopeKey = "", int pageSize = 400)
    {
        _api = api;
        _logger = logger;
        _cache = cache;
        _scopeKey = scopeKey;
        _pageSize = Math.Clamp(pageSize, 2, 1000);
    }

    /// <summary>User policy supplied by the authenticated connection.</summary>
    public UserPolicy? Policy { get; set; }

    /// <summary>
    /// Emby requires EnableContentDeletion on the user policy for media
    /// deletion. When policy is not exposed we let the server decide and
    /// report its 401/403 response honestly.
    /// </summary>
    public bool CanDeleteContent => Policy is null || Policy.EnableContentDeletion == true;
    public bool IsAdministrator => Policy?.IsAdministrator == true;

    public string ScopeKey => _scopeKey;

    public StorageSnapshot? LoadCachedSnapshot(string serverId, string userId) =>
        _cache?.Load(_scopeKey, serverId, userId);

    public void InvalidateCache()
    {
        if (_cache is not null && !string.IsNullOrWhiteSpace(_scopeKey))
            _cache.Invalidate(_scopeKey);
    }

    /// <summary>
    /// Loads every indexed playable item from all of the user's libraries using
    /// paginated user-scoped item queries, then builds the folder hierarchy and
    /// aggregates real reported sizes.
    /// </summary>
    public async Task<StorageSnapshot> LoadSnapshotAsync(
        IProgress<StorageLoadProgress>? progress = null, CancellationToken ct = default,
        string serverId = "")
    {
        if (!_api.IsAuthenticated || string.IsNullOrWhiteSpace(_api.UserId))
            throw new InvalidOperationException("Connect to an Emby server before loading storage information.");

        var views = await _api.GetUserViewsAsync(ct).ConfigureAwait(false);
        var libraries = (views?.Items ?? new List<BaseItemDto>())
            .Where(v => !string.Equals(v.CollectionType, "livetv", StringComparison.OrdinalIgnoreCase))
            .Select(v => new StorageLibrarySummary
            {
                Id = v.Id ?? string.Empty,
                Name = v.Name ?? "(unnamed library)",
                CollectionType = v.CollectionType ?? string.Empty
            })
            .Where(l => !string.IsNullOrWhiteSpace(l.Id))
            .ToList();
        if (libraries.Count == 0)
            throw new InvalidOperationException("The server did not expose any media libraries for this account.");

        var locations = await TryGetLibraryLocationsAsync(ct).ConfigureAwait(false);
        var allFiles = new List<StorageItemRecord>();
        // A single Emby item can be referenced by multiple collections or
        // playlists; count each physical media item once by its real Emby ID.
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < libraries.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var library = libraries[index];
            if (locations.TryGetValue(library.Id, out var mappedLocations))
                library.Locations = mappedLocations;
            var items = await LoadLibraryItemsAsync(library.Id, ct).ConfigureAwait(false);
            var roots = library.Locations.Count > 0
                ? library.Locations
                : CommonRootDirectories(items.Select(i => StorageTreeBuilder.NormalizePath(i.Path)));
            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.Id) || !seenIds.Add(item.Id)) continue;
                var record = ToRecord(item, library);
                record.FolderPath = StorageTreeBuilder.RelativeFolder(item.Path, roots);
                allFiles.Add(record);
            }
            progress?.Report(new StorageLoadProgress
            {
                LibraryIndex = index + 1,
                LibraryCount = libraries.Count,
                LibraryName = library.Name,
                FilesLoaded = allFiles.Count,
                BytesLoaded = allFiles.Sum(f => f.EffectiveSizeBytes)
            });
        }

        var rootsTree = StorageTreeBuilder.Build(libraries, allFiles);
        var snapshot = new StorageSnapshot
        {
            ScopeKey = _scopeKey,
            ServerId = serverId,
            UserId = _api.UserId ?? string.Empty,
            GeneratedUtc = DateTimeOffset.UtcNow,
            Libraries = libraries,
            Roots = rootsTree,
            Files = allFiles,
            TotalIndexedBytes = libraries.Sum(l => (long)l.TotalBytes),
            FolderCount = rootsTree.Sum(r => r.FolderCount),
            FileCount = allFiles.Count,
            UnknownSizeCount = allFiles.Count(f => !f.HasSize)
        };
        if (_cache is not null && !string.IsNullOrWhiteSpace(_scopeKey))
        {
            if (!_cache.Save(snapshot))
                _logger.Warning("Storage", "Could not write the derived storage cache.");
        }
        return snapshot;
    }

    private async Task<IReadOnlyList<BaseItemDto>> LoadLibraryItemsAsync(string libraryId, CancellationToken ct)
    {
        var result = new List<BaseItemDto>();
        var total = int.MaxValue;
        for (var start = 0; start < total; start += _pageSize)
        {
            ct.ThrowIfCancellationRequested();
            var page = await _api.GetItemsAsync(new ItemQuery
            {
                ParentId = libraryId,
                Recursive = true,
                IncludeItemTypes = PlayableItemTypes,
                StartIndex = start,
                Limit = _pageSize,
                Fields = ItemFields,
                SortBy = "SortName",
                SortOrder = "Ascending"
            }, ct).ConfigureAwait(false);
            var items = page?.Items ?? new List<BaseItemDto>();
            if (page?.TotalRecordCount is { } reported) total = reported;
            if (items.Count == 0) break;
            result.AddRange(items);
            if (result.Count >= total) break;
        }
        return result;
    }

    private async Task<Dictionary<string, IReadOnlyList<string>>> TryGetLibraryLocationsAsync(CancellationToken ct)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var api = new LibraryStructureServiceApi(_api.OfficialClient);
            var response = await api.GetLibraryVirtualfoldersQuery(null, null).WaitAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessful || response.Data?.Items is null) return map;
            foreach (var folder in response.Data.Items)
            {
                if (string.IsNullOrWhiteSpace(folder.Id) || folder.Locations is null or { Count: 0 }) continue;
                map[folder.Id] = folder.Locations
                    .Select(StorageTreeBuilder.NormalizePath)
                    .Where(l => l.Length > 0)
                    .ToList();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            // Non-administrators may not read virtual folder locations; folder
            // paths are then derived from the item paths and a common root.
            _logger.Debug("Storage", "Library locations unavailable: " + ex.Message);
        }
        return map;
    }

    /// <summary>
    /// Computes the longest common leading path segments when the server does
    /// not expose library root locations (e.g. non-admin connections).
    /// </summary>
    public static IReadOnlyList<string> CommonRootDirectories(IEnumerable<string> normalizedPaths)
    {
        var paths = normalizedPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Split('/', StringSplitOptions.RemoveEmptyEntries))
            .ToList();
        if (paths.Count == 0) return Array.Empty<string>();
        var common = new List<string>();
        for (var i = 0; ; i++)
        {
            if (i >= paths[0].Length) break;
            var segment = paths[0][i];
            if (paths.Any(p => i >= p.Length || !string.Equals(p[i], segment, StringComparison.OrdinalIgnoreCase)))
                break;
            common.Add(segment);
        }
        return common.Count > 0 ? new[] { string.Join("/", common) } : Array.Empty<string>();
    }

    private static StorageItemRecord ToRecord(BaseItemDto item, StorageLibrarySummary library)
    {
        var sources = item.MediaSources ?? new List<MediaSourceInfo>();
        long? size = item.Size is > 0 ? item.Size
            : sources.Select(s => s.Size).Where(s => s is > 0).DefaultIfEmpty(null).Max();
        int? width = item.Width is > 0 ? item.Width : null;
        int? height = item.Height is > 0 ? item.Height : null;
        var streams = (item.MediaStreams ?? new List<MediaStream>())
            .Concat(sources.SelectMany(s => s.MediaStreams ?? new List<MediaStream>()));
        if (width is null || height is null)
        {
            var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video && s.Width is > 0);
            width ??= video?.Width;
            height ??= video?.Height;
        }
        return new StorageItemRecord
        {
            Id = item.Id ?? string.Empty,
            Name = item.Name ?? "(unnamed)",
            Type = item.Type ?? string.Empty,
            MediaType = item.MediaType ?? string.Empty,
            LibraryId = library.Id,
            LibraryName = library.Name,
            Path = string.IsNullOrWhiteSpace(item.Path) ? null : item.Path,
            Container = item.Container,
            SizeBytes = size,
            RunTimeTicks = item.RunTimeTicks ?? sources.FirstOrDefault(s => s.RunTimeTicks is > 0)?.RunTimeTicks ?? 0,
            Width = width,
            Height = height,
            ProductionYear = item.ProductionYear,
            SeriesName = item.SeriesName,
            DateCreated = item.DateCreated
        };
    }

    /// <summary>
    /// Reads Emby's DeleteInfo (GET Items/{id}/DeleteInfo) to expose the
    /// server-reported paths before asking the user to confirm a deletion.
    /// </summary>
    public async Task<StorageDeleteInfo> GetDeleteInfoAsync(string itemId, string name,
        CancellationToken ct = default)
    {
        var api = new LibraryServiceApi(_api.OfficialClient);
        try
        {
            var response = await api.GetItemsByIdDeleteinfo(itemId).WaitAsync(ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new StorageDeleteInfo { ItemId = itemId, Name = name, Error = "Permission denied by the Emby server." };
            if (!response.IsSuccessful)
                return new StorageDeleteInfo { ItemId = itemId, Name = name, Error = "HTTP " + (int?)response.StatusCode + ": DeleteInfo unavailable." };
            var paths = response.Data?.Paths ?? new List<string>();
            return new StorageDeleteInfo
            {
                ItemId = itemId,
                Name = name,
                InfoAvailable = true,
                Paths = paths
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return new StorageDeleteInfo { ItemId = itemId, Name = name, Error = ex.Message };
        }
    }

    /// <summary>
    /// Deletes one item on the Emby server via DELETE Items/{id}. Emby's
    /// documented behavior removes the item from the library and deletes the
    /// file system media when the server has permission; physical disk results
    /// depend on the server configuration and are never assumed by the client.
    /// </summary>
    public async Task<StorageDeleteItemResult> DeleteItemAsync(string itemId, string name,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(itemId))
            return new StorageDeleteItemResult { ItemId = itemId, Name = name, Message = "Missing Emby item ID." };
        if (!CanDeleteContent)
        {
            return new StorageDeleteItemResult
            {
                ItemId = itemId, Name = name, PermissionDenied = true,
                Message = "The connected Emby account does not have content deletion permission."
            };
        }
        try
        {
            var api = new LibraryServiceApi(_api.OfficialClient);
            var response = await api.DeleteItemsById(itemId).WaitAsync(ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new StorageDeleteItemResult
                {
                    ItemId = itemId, Name = name, PermissionDenied = true,
                    Message = "Permission denied. The connected account cannot delete items on this server."
                };
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new StorageDeleteItemResult
                {
                    ItemId = itemId, Name = name,
                    Message = "The item was not found on the server (it may already have been removed)."
                };
            if (!response.IsSuccessful)
            {
                var detail = AppLogger.Redact(response.Content?.Length > 200 ? response.Content[..200] : response.Content ?? string.Empty);
                return new StorageDeleteItemResult
                {
                    ItemId = itemId, Name = name,
                    Message = "HTTP " + (int?)response.StatusCode + (string.IsNullOrWhiteSpace(detail) ? string.Empty : ": " + detail)
                };
            }
            _logger.Info("Storage", $"Emby accepted deletion of item '{itemId}' ('{name}').");
            return new StorageDeleteItemResult
            {
                ItemId = itemId, Name = name, Success = true,
                Message = "The server accepted the deletion request."
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (UnauthorizedException ex)
        {
            return new StorageDeleteItemResult
            {
                ItemId = itemId, Name = name, PermissionDenied = true, Message = ex.Message
            };
        }
        catch (Exception ex)
        {
            return new StorageDeleteItemResult { ItemId = itemId, Name = name, Message = ex.Message };
        }
    }

    /// <summary>Deletes multiple items one Emby request at a time so partial failures are exact.</summary>
    public async Task<StorageDeleteOutcome> DeleteItemsAsync(
        IReadOnlyList<StorageItemRecord> items,
        IProgress<StorageDeleteOutcome>? progress = null, CancellationToken ct = default)
    {
        var outcome = new StorageDeleteOutcome();
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            outcome.Results.Add(await DeleteItemAsync(item.Id, item.Name, ct).ConfigureAwait(false));
            progress?.Report(new StorageDeleteOutcome { Results = outcome.Results.ToList() });
        }
        return outcome;
    }
}
