using System.Globalization;

namespace EmbyLauncher.Core.Models;

/// <summary>
/// Coarse resolution bucket derived from real Emby video stream/item dimensions.
/// Unknown is reported when the server provides no dimensions; no value is invented.
/// </summary>
public enum StorageResolution
{
    Unknown = 0,
    Other = 1,
    SD = 2,
    P720 = 3,
    P1080 = 4,
    P4K = 5
}

public enum StorageSortField
{
    Name,
    Size,
    Runtime,
    Resolution,
    Library,
    Folder,
    DateAdded,
    MediaType
}

public enum LibraryRefreshState
{
    Idle,
    Requesting,
    Scanning,
    Completing,
    Completed,
    Failed,
    Cancelled,
    MonitoringStopped
}

/// <summary>One Emby-indexed media file (leaf item), with real server metadata.</summary>
public sealed class StorageItemRecord
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public string MediaType { get; init; } = string.Empty;
    public string LibraryId { get; init; } = string.Empty;
    public string LibraryName { get; init; } = string.Empty;
    /// <summary>Relative server folder path inside the library ('/' separated); empty for root files.</summary>
    public string FolderPath { get; set; } = string.Empty;
    public string? Path { get; init; }
    public string? Container { get; init; }
    public long? SizeBytes { get; init; }
    public long RunTimeTicks { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public int? ProductionYear { get; init; }
    public string? SeriesName { get; init; }
    public DateTimeOffset? DateCreated { get; init; }

    public bool HasSize => SizeBytes is > 0;
    public long EffectiveSizeBytes => SizeBytes ?? 0;

    public StorageResolution Resolution => StorageFormat.ClassifyResolution(Width, Height);
    public string ResolutionLabel => StorageFormat.ResolutionLabel(Resolution);
    public string SizeText => StorageFormat.Bytes(SizeBytes);
    public string RuntimeText => StorageFormat.Runtime(RunTimeTicks);
    public string MetaText
    {
        get
        {
            var parts = new List<string>();
            if (Resolution != StorageResolution.Unknown) parts.Add(ResolutionLabel);
            if (RunTimeTicks > 0) parts.Add(RuntimeText);
            if (ProductionYear is { } year) parts.Add(year.ToString(CultureInfo.InvariantCulture));
            return string.Join(" · ", parts);
        }
    }
    public string DisplayMediaType => string.IsNullOrWhiteSpace(MediaType)
        ? (string.IsNullOrWhiteSpace(Type) ? "Media" : Type)
        : MediaType;

    /// <summary>Stable key used for folder selection and expansion persistence.</summary>
    public string FolderKey => StorageTreeBuilder.FolderKey(LibraryId, FolderPath);
}

/// <summary>Server library as returned by the authenticated user's views.</summary>
public sealed class StorageLibrarySummary
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string CollectionType { get; init; } = string.Empty;
    public IReadOnlyList<string> Locations { get; set; } = Array.Empty<string>();
    public int FileCount { get; set; }
    public long TotalBytes { get; set; }
    public int UnknownSizeCount { get; set; }
    public int FolderCount { get; set; }
    public double SharePercent { get; set; }
    public string SizeText => StorageFormat.Bytes(TotalBytes);
    public string CountText => $"{FileCount} file{(FileCount == 1 ? string.Empty : "s")}";
    public string LocationsText => Locations.Count > 0 ? string.Join("; ", Locations) : "Not exposed by the server";
}

/// <summary>
/// One expandable node in the Library → Folder → Subfolder → File hierarchy.
/// Folder sizes are calculated by summing real indexed child item sizes; they
/// are not measurements of physical disk usage.
/// </summary>
public sealed class StorageFolderNode
{
    public string Key { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string FolderPath { get; init; } = string.Empty;
    public string LibraryId { get; init; } = string.Empty;
    public string LibraryName { get; init; } = string.Empty;
    public bool IsLibraryRoot { get; init; }
    public long TotalBytes { get; set; }
    public int UnknownSizeCount { get; set; }
    public int FileCount { get; set; }
    public int FolderCount { get; set; }
    public List<StorageFolderNode> Children { get; } = new();
    public List<StorageItemRecord> Files { get; } = new();

    public bool HasChildren => Children.Count > 0 || Files.Count > 0;
    public string SizeText => StorageFormat.Bytes(TotalBytes);
    public string CountText => FileCount == 1 ? "1 file" : $"{FileCount} files";
    public string DetailText => UnknownSizeCount > 0
        ? $"{CountText} · {UnknownSizeCount} without reported size"
        : CountText;
}

public sealed class StorageSnapshot
{
    public int SchemaVersion { get; init; } = 1;
    public string ScopeKey { get; init; } = string.Empty;
    public string ServerId { get; init; } = string.Empty;
    public string UserId { get; init; } = string.Empty;
    public DateTimeOffset GeneratedUtc { get; init; } = DateTimeOffset.UtcNow;
    public List<StorageLibrarySummary> Libraries { get; init; } = new();
    public List<StorageFolderNode> Roots { get; set; } = new();
    public List<StorageItemRecord> Files { get; init; } = new();
    public long TotalIndexedBytes { get; set; }
    public int LibraryCount => Libraries.Count;
    public int FolderCount { get; set; }
    public int FileCount { get; set; }
    public int UnknownSizeCount { get; set; }
}

public sealed class StorageFilterCriteria
{
    public string Resolution { get; set; } = "All";
    public string MediaType { get; set; } = "All";
    public string LibraryId { get; set; } = string.Empty;
    public string FolderPath { get; set; } = string.Empty;
    public string MinSizeMb { get; set; } = string.Empty;
    public string MaxSizeMb { get; set; } = string.Empty;
    public string MinRuntimeMinutes { get; set; } = string.Empty;
    public string MaxRuntimeMinutes { get; set; } = string.Empty;
    public string SearchText { get; set; } = string.Empty;
    public StorageSortField SortBy { get; set; } = StorageSortField.Size;
    public bool SortDescending { get; set; } = true;

    public bool HasActiveFilter =>
        Resolution != "All" || MediaType != "All" ||
        !string.IsNullOrWhiteSpace(LibraryId) || !string.IsNullOrWhiteSpace(FolderPath) ||
        !string.IsNullOrWhiteSpace(MinSizeMb) || !string.IsNullOrWhiteSpace(MaxSizeMb) ||
        !string.IsNullOrWhiteSpace(MinRuntimeMinutes) || !string.IsNullOrWhiteSpace(MaxRuntimeMinutes) ||
        !string.IsNullOrWhiteSpace(SearchText);
}

public sealed class StorageFilterResult
{
    public List<StorageItemRecord> Files { get; set; } = new();
    public List<StorageFolderNode> Roots { get; set; } = new();
    public List<StorageLibrarySummary> Libraries { get; set; } = new();
    public long TotalBytes { get; set; }
    public int FolderCount { get; set; }
    public int UnknownSizeCount { get; set; }
    public string? ValidationError { get; set; }
}

public sealed class StorageLoadProgress
{
    public int LibraryIndex { get; init; }
    public int LibraryCount { get; init; }
    public string LibraryName { get; init; } = string.Empty;
    public int FilesLoaded { get; init; }
    public long BytesLoaded { get; init; }
    public string Message => $"Scanning '{LibraryName}' ({LibraryIndex}/{LibraryCount}) — {FilesLoaded} indexed files";
}

public sealed class StorageDeleteInfo
{
    public string ItemId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public IReadOnlyList<string> Paths { get; init; } = Array.Empty<string>();
    public bool InfoAvailable { get; init; }
    public string? Error { get; init; }
}

public sealed class StorageDeleteItemResult
{
    public string ItemId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool Success { get; init; }
    public bool PermissionDenied { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed class StorageDeleteOutcome
{
    public List<StorageDeleteItemResult> Results { get; init; } = new();
    public int Succeeded => Results.Count(r => r.Success);
    public int Failed => Results.Count - Succeeded;
    public bool AnyPermissionDenied => Results.Any(r => r.PermissionDenied);
    public string Summary => Failed == 0
        ? $"Emby accepted the deletion of {Succeeded} item{(Succeeded == 1 ? string.Empty : "s")}."
        : $"Emby accepted {Succeeded} of {Results.Count} deletion{(Results.Count == 1 ? string.Empty : "s")}; {Failed} failed.";
}

public sealed class LibraryRefreshProgress
{
    public LibraryRefreshState State { get; init; } = LibraryRefreshState.Idle;
    public double? ProgressPercent { get; init; }
    public string TaskName { get; init; } = "Scan Media Library";
    public string Message { get; init; } = string.Empty;
    public bool ServerReportedFailure { get; init; }
    public bool ServerReportedCancellation { get; init; }
    public bool IsActive => State is LibraryRefreshState.Requesting or LibraryRefreshState.Scanning or LibraryRefreshState.Completing;
}

public static class StorageFormat
{
    public static StorageResolution ClassifyResolution(int? width, int? height)
    {
        var w = width ?? 0;
        var h = height ?? 0;
        if (w <= 0 && h <= 0) return StorageResolution.Unknown;
        // Portrait video swaps the axes for classification.
        var longSide = Math.Max(w, h);
        var shortSide = Math.Min(w, h);
        if (longSide >= 3800 || shortSide >= 2000) return StorageResolution.P4K;
        if (longSide >= 1900 || shortSide >= 1000) return StorageResolution.P1080;
        if (longSide >= 1260 || shortSide >= 700) return StorageResolution.P720;
        return StorageResolution.SD;
    }

    public static string ResolutionLabel(StorageResolution resolution) => resolution switch
    {
        StorageResolution.P4K => "4K",
        StorageResolution.P1080 => "1080p",
        StorageResolution.P720 => "720p",
        StorageResolution.SD => "SD",
        StorageResolution.Other => "Other",
        _ => "Unknown"
    };

    public static string Bytes(long? bytes)
    {
        if (bytes is not > 0) return "—";
        double value = bytes.Value;
        string[] units = { "B", "KB", "MB", "GB", "TB", "PB" };
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }
        return index == 0
            ? $"{bytes.Value} B"
            : string.Format(CultureInfo.InvariantCulture, "{0:0.##} {1}", value, units[index]);
    }

    public static string Runtime(long ticks)
    {
        if (ticks <= 0) return "—";
        var span = TimeSpan.FromTicks(ticks);
        var totalMinutes = (int)Math.Round(span.TotalMinutes);
        if (totalMinutes < 60) return $"{totalMinutes} min";
        return $"{span.Hours}h {span.Minutes:00}m";
    }

    public static string MediaCategory(string? mediaType, string? type)
    {
        var value = (mediaType ?? type ?? string.Empty).Trim().ToLowerInvariant();
        return value switch
        {
            "video" => "Video",
            "audio" => "Audio",
            "photo" or "image" => "Photo",
            "book" => "Book",
            "" => "Other",
            _ => char.ToUpperInvariant(value[0]) + value[1..]
        };
    }

    public static bool TryParsePositiveDouble(string? text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= 0;
}

/// <summary>
/// Pure tree/filter/sort logic shared by the backend snapshot builder and the
/// desktop view model. Folder nodes never invent sizes; totals are sums of
/// leaf items that reported real sizes through Emby.
/// </summary>
public static class StorageTreeBuilder
{
    public static string NormalizePath(string? path) =>
        (path ?? string.Empty).Replace('\\', '/').Trim().TrimEnd('/');

    public static string FolderKey(string libraryId, string folderPath) =>
        string.IsNullOrEmpty(folderPath)
            ? "lib:" + libraryId
            : "lib:" + libraryId + "::" + NormalizePath(folderPath);

    public static string RelativeFolder(string? itemPath, IReadOnlyList<string> roots)
    {
        var normalized = NormalizePath(itemPath);
        if (normalized.Length == 0) return string.Empty;
        var lastSlash = normalized.LastIndexOf('/');
        if (lastSlash < 0) return string.Empty;
        var directory = normalized[..lastSlash];
        string? bestRoot = null;
        foreach (var root in roots)
        {
            var candidate = NormalizePath(root);
            if (candidate.Length == 0) continue;
            if (directory.StartsWith(candidate + "/", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(directory, candidate, StringComparison.OrdinalIgnoreCase))
            {
                if (bestRoot is null || candidate.Length > bestRoot.Length) bestRoot = candidate;
            }
        }
        if (bestRoot is null) return directory.TrimStart('/');
        var relative = string.Equals(directory, bestRoot, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : directory[(bestRoot.Length + 1)..];
        return NormalizePath(relative);
    }

    public static List<StorageFolderNode> Build(
        IReadOnlyList<StorageLibrarySummary> libraries,
        IReadOnlyList<StorageItemRecord> files)
    {
        var roots = new List<StorageFolderNode>();
        var byKey = new Dictionary<string, StorageFolderNode>(StringComparer.OrdinalIgnoreCase);
        var parents = new Dictionary<string, StorageFolderNode?>(StringComparer.OrdinalIgnoreCase);
        var libraryIndex = libraries.ToDictionary(
            l => l.Id, l => l, StringComparer.OrdinalIgnoreCase);
        foreach (var library in libraries)
        {
            var root = new StorageFolderNode
            {
                Key = FolderKey(library.Id, string.Empty),
                Id = library.Id,
                Name = library.Name,
                FolderPath = string.Empty,
                LibraryId = library.Id,
                LibraryName = library.Name,
                IsLibraryRoot = true
            };
            roots.Add(root);
            byKey[root.Key] = root;
            parents[root.Key] = null;
            library.FileCount = 0;
            library.TotalBytes = 0;
            library.UnknownSizeCount = 0;
            library.FolderCount = 0;
        }

        foreach (var file in files)
        {
            libraryIndex.TryGetValue(file.LibraryId, out var library);
            var rootKey = FolderKey(file.LibraryId, string.Empty);
            if (!byKey.TryGetValue(rootKey, out var current))
            {
                var synthesized = new StorageFolderNode
                {
                    Key = rootKey,
                    Id = file.LibraryId,
                    Name = library?.Name ?? file.LibraryName,
                    FolderPath = string.Empty,
                    LibraryId = file.LibraryId,
                    LibraryName = library?.Name ?? file.LibraryName,
                    IsLibraryRoot = true
                };
                roots.Add(synthesized);
                byKey[rootKey] = synthesized;
                parents[rootKey] = null;
                current = synthesized;
            }

            var relative = NormalizePath(file.FolderPath);
            if (relative.Length > 0)
            {
                var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
                var accumulated = string.Empty;
                foreach (var segment in segments)
                {
                    accumulated = accumulated.Length == 0 ? segment : accumulated + "/" + segment;
                    var key = FolderKey(file.LibraryId, accumulated);
                    if (!byKey.TryGetValue(key, out var child))
                    {
                        child = new StorageFolderNode
                        {
                            Key = key,
                            Id = key,
                            Name = segment,
                            FolderPath = accumulated,
                            LibraryId = file.LibraryId,
                            LibraryName = current.LibraryName
                        };
                        current.Children.Add(child);
                        byKey[key] = child;
                        parents[key] = current;
                    }
                    current = child;
                }
            }

            current.Files.Add(file);
            var size = file.EffectiveSizeBytes;
            var unknown = !file.HasSize ? 1 : 0;
            var cursor = current;
            while (cursor is not null)
            {
                cursor.TotalBytes += size;
                cursor.FileCount++;
                cursor.UnknownSizeCount += unknown;
                cursor = parents.TryGetValue(cursor.Key, out var parent) ? parent : null;
            }
            if (library is not null)
            {
                library.FileCount++;
                library.TotalBytes += size;
                library.UnknownSizeCount += unknown;
            }
        }

        // Count folders and compute shares bottom-up.
        foreach (var root in roots)
        {
            root.FolderCount = CountFolders(root);
            var library = libraryIndex.GetValueOrDefault(root.LibraryId);
            if (library is not null) library.FolderCount = root.FolderCount;
        }
        var grandTotal = libraries.Sum(l => (long)l.TotalBytes);
        foreach (var library in libraries)
            library.SharePercent = grandTotal > 0 ? Math.Round(100.0 * library.TotalBytes / grandTotal, 1) : 0;
        return roots;
    }

    private static int CountFolders(StorageFolderNode node)
    {
        var count = 0;
        foreach (var child in node.Children)
            count += 1 + CountFolders(child);
        node.FolderCount = count;
        return count;
    }

    public static StorageFilterResult Apply(StorageSnapshot snapshot, StorageFilterCriteria criteria)
    {
        double? minBytes = StorageFormat.TryParsePositiveDouble(criteria.MinSizeMb, out var minMb) ? minMb * 1024 * 1024 : null;
        double? maxBytes = StorageFormat.TryParsePositiveDouble(criteria.MaxSizeMb, out var maxMb) ? maxMb * 1024 * 1024 : null;
        double? minMinutes = StorageFormat.TryParsePositiveDouble(criteria.MinRuntimeMinutes, out var minMin) ? minMin : null;
        double? maxMinutes = StorageFormat.TryParsePositiveDouble(criteria.MaxRuntimeMinutes, out var maxMin) ? maxMin : null;
        var invalidRange = (!string.IsNullOrWhiteSpace(criteria.MinSizeMb) && minBytes is null) ||
                           (!string.IsNullOrWhiteSpace(criteria.MaxSizeMb) && maxBytes is null) ||
                           (!string.IsNullOrWhiteSpace(criteria.MinRuntimeMinutes) && minMinutes is null) ||
                           (!string.IsNullOrWhiteSpace(criteria.MaxRuntimeMinutes) && maxMinutes is null);

        var result = new StorageFilterResult();
        if (invalidRange)
        {
            result.ValidationError = "Size and runtime ranges must be non-negative numbers.";
            return result;
        }
        if (minBytes is { } minB && maxBytes is { } maxB && minB > maxB ||
            minMinutes is { } minM && maxMinutes is { } maxM && minM > maxM)
        {
            result.ValidationError = "The minimum of a range cannot exceed its maximum.";
            return result;
        }

        var term = criteria.SearchText?.Trim();
        IEnumerable<StorageItemRecord> query = snapshot.Files;
        if (!string.IsNullOrEmpty(criteria.LibraryId))
            query = query.Where(f => string.Equals(f.LibraryId, criteria.LibraryId, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(criteria.FolderPath))
        {
            var folder = StorageTreeBuilder.NormalizePath(criteria.FolderPath);
            query = query.Where(f =>
                string.Equals(f.FolderPath, folder, StringComparison.OrdinalIgnoreCase) ||
                f.FolderPath.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase));
        }
        if (criteria.Resolution != "All")
            query = query.Where(f => f.ResolutionLabel == criteria.Resolution);
        if (criteria.MediaType != "All")
            query = query.Where(f => StorageFormat.MediaCategory(f.MediaType, f.Type) == criteria.MediaType);
        if (minBytes is { } low)
            query = query.Where(f => f.HasSize && f.EffectiveSizeBytes >= low);
        if (maxBytes is { } high)
            query = query.Where(f => f.HasSize && f.EffectiveSizeBytes <= high);
        if (minMinutes is { } lowMin)
            query = query.Where(f => f.RunTimeTicks > 0 && TimeSpan.FromTicks(f.RunTimeTicks).TotalMinutes >= lowMin);
        if (maxMinutes is { } highMin)
            query = query.Where(f => f.RunTimeTicks > 0 && TimeSpan.FromTicks(f.RunTimeTicks).TotalMinutes <= highMin);
        if (!string.IsNullOrWhiteSpace(term))
            query = query.Where(f =>
                (f.Name?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (f.Path?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (f.SeriesName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));

        var files = SortFiles(query.ToList(), criteria);
        result.Files = files;
        result.Libraries = snapshot.Libraries
            .Where(l => string.IsNullOrEmpty(criteria.LibraryId) ||
                        string.Equals(l.Id, criteria.LibraryId, StringComparison.OrdinalIgnoreCase))
            .Select(l => new StorageLibrarySummary
            {
                Id = l.Id,
                Name = l.Name,
                CollectionType = l.CollectionType,
                Locations = l.Locations
            }).ToList();
        result.Roots = Build(result.Libraries, files);
        result.TotalBytes = files.Sum(f => f.EffectiveSizeBytes);
        result.UnknownSizeCount = files.Count(f => !f.HasSize);
        result.FolderCount = result.Roots.Sum(r => r.FolderCount);
        return result;
    }

    public static List<StorageItemRecord> SortFiles(IEnumerable<StorageItemRecord> files, StorageFilterCriteria criteria)
    {
        IOrderedEnumerable<StorageItemRecord> ordered = criteria.SortBy switch
        {
            StorageSortField.Size => files.OrderBy(f => f.EffectiveSizeBytes),
            StorageSortField.Runtime => files.OrderBy(f => f.RunTimeTicks),
            StorageSortField.Resolution => files.OrderBy(f => (int)f.Resolution),
            StorageSortField.Library => files.OrderBy(f => f.LibraryName, StringComparer.OrdinalIgnoreCase),
            StorageSortField.Folder => files.OrderBy(f => f.FolderPath, StringComparer.OrdinalIgnoreCase),
            StorageSortField.DateAdded => files.OrderBy(f => f.DateCreated ?? DateTimeOffset.MinValue),
            StorageSortField.MediaType => files.OrderBy(f => StorageFormat.MediaCategory(f.MediaType, f.Type), StringComparer.OrdinalIgnoreCase),
            _ => files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
        };
        var sorted = (criteria.SortDescending
            ? ordered.ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            : ordered.ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        return sorted;
    }
}
