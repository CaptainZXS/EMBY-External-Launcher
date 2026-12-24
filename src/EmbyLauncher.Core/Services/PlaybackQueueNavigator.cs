using Emby.ApiClient.Model;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Finds the previous/next item in an ordered Emby list (a series' episodes,
/// an originating folder or the current playback queue). Never invents
/// neighbours and never wraps around.
/// </summary>
public static class PlaybackQueueNavigator
{
    public static BaseItemDto? Adjacent(IReadOnlyList<BaseItemDto>? items, string? currentItemId, int delta)
    {
        if (items is null || items.Count == 0 || string.IsNullOrWhiteSpace(currentItemId) || delta == 0)
            return null;

        var index = -1;
        for (var i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i].Id, currentItemId, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }
        if (index < 0) return null;
        var target = index + delta;
        return target >= 0 && target < items.Count ? items[target] : null;
    }

    /// <summary>
    /// Previous/Next in the active playback queue view: the original queue
    /// when no title filter is active, or the filtered subset (preserving the
    /// original order, without wrapping) when the in-player filter is set.
    /// </summary>
    public static BaseItemDto? Navigate(IReadOnlyList<BaseItemDto>? queue, string? currentItemId,
        int delta, string? filterText = null) =>
        string.IsNullOrWhiteSpace(filterText)
            ? Adjacent(queue, currentItemId, delta)
            : PlaybackOrdering.AdjacentInFiltered(queue, currentItemId, delta, filterText);

    /// <summary>
    /// Preserve a caller-supplied launch queue exactly as ordered (filters,
    /// sorting, Random shuffle and folder/collection context included). Returns
    /// false when no usable queue was supplied, so the caller can fall back to
    /// server folder/series resolution.
    /// </summary>
    public static bool TryPreserveSuppliedQueue(IReadOnlyList<BaseItemDto>? suppliedQueue,
        BaseItemDto? current, out List<BaseItemDto> queue)
    {
        queue = new List<BaseItemDto>();
        if (suppliedQueue is null || suppliedQueue.Count == 0) return false;
        var normalized = NormalizeVideoQueue(suppliedQueue, current);
        if (normalized.Count == 0) return false;
        queue = normalized;
        return true;
    }

    /// <summary>
    /// True when the item can play in the video player. Folders, collections
    /// and audio-only records are containers, not video queue entries.
    /// Placeholder entries with only an Id (used by remote queue commands) are
    /// kept so their Id can still participate in navigation.
    /// </summary>
    public static bool IsPlayableVideo(BaseItemDto? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Id)) return false;
        if (item.IsFolder == true) return false;

        var type = (item.Type ?? string.Empty).Trim().ToLowerInvariant();
        if (type.Length > 0 &&
            type is "audio" or "musicalbum" or "musicartist" or "series" or "season" or
                "boxset" or "playlist" or "collectionfolder" or "folder" or "userview" or
                "person" or "studio" or "genre")
            return false;

        var mediaType = (item.MediaType ?? string.Empty).Trim();
        if (mediaType.Length > 0 && !mediaType.Equals("Video", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    /// <summary>
    /// Normalize an ordered playback queue by removing duplicates and
    /// non-video containers while preserving the original order. When the
    /// current item is known and missing it is inserted immediately (single
    /// item context) so the caller still has a valid current entry.
    /// </summary>
    public static List<BaseItemDto> NormalizeVideoQueue(IEnumerable<BaseItemDto>? items, BaseItemDto? current = null)
    {
        var result = new List<BaseItemDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? currentId = string.IsNullOrWhiteSpace(current?.Id) ? null : current!.Id;

        void Add(BaseItemDto? item)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Id)) return;
            if (!seen.Add(item.Id!)) return;
            result.Add(item);
        }

        if (items is not null)
        {
            foreach (var item in items)
            {
                if (item is null || string.IsNullOrWhiteSpace(item.Id)) continue;
                if (!IsPlayableVideo(item) &&
                    !string.Equals(item.Id, currentId, StringComparison.OrdinalIgnoreCase))
                    continue;
                Add(item);
            }
        }

        if (current is not null && currentId is not null && !seen.Contains(currentId))
            Add(current);
        return result;
    }
}
