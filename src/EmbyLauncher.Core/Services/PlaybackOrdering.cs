using Emby.ApiClient.Model;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Playback ordering chosen for a media collection. It controls both the
/// visual library order (in the Library view model) and the actual ordered
/// queue passed to the player for Previous/Next navigation.
/// </summary>
public enum PlaybackSortMode
{
    Sequential,
    Random,
    DateEdited
}

/// <summary>
/// Pure ordering and queue-view helpers shared by the Library collection and
/// the video player. No duplicate queue implementations: the player always
/// keeps the supplied ordered queue and only narrows it for the in-player
/// title filter.
/// </summary>
public static class PlaybackOrdering
{
    public const string SequentialLabel = "Sequential";
    public const string RandomLabel = "Random";
    public const string DateEditedLabel = "Date Edited";

    public static readonly string[] Options = { SequentialLabel, RandomLabel, DateEditedLabel };

    /// <summary>Canonical display label for persistence and the UI combo box.</summary>
    public static string Normalize(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Equals(RandomLabel, StringComparison.OrdinalIgnoreCase) ||
            text.Equals("random", StringComparison.OrdinalIgnoreCase))
            return RandomLabel;
        if (text.Equals(DateEditedLabel, StringComparison.OrdinalIgnoreCase) ||
            text.Equals("DateEdited", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("Edited", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("DateModified", StringComparison.OrdinalIgnoreCase))
            return DateEditedLabel;
        return SequentialLabel;
    }

    public static PlaybackSortMode Parse(string? value)
    {
        var normalized = Normalize(value);
        if (normalized == RandomLabel) return PlaybackSortMode.Random;
        if (normalized == DateEditedLabel) return PlaybackSortMode.DateEdited;
        return PlaybackSortMode.Sequential;
    }

    public static string Label(PlaybackSortMode mode) => mode switch
    {
        PlaybackSortMode.Random => RandomLabel,
        PlaybackSortMode.DateEdited => DateEditedLabel,
        _ => SequentialLabel
    };

    /// <summary>
    /// Modification timestamp used by "Date Edited". Emby reports DateModified
    /// for most media items; DateCreated is the fallback when the server does
    /// not report a modified date. Missing dates sort after known dates.
    /// </summary>
    public static DateTimeOffset LastEdited(BaseItemDto item) =>
        item.DateModified ?? item.DateCreated ?? DateTimeOffset.MinValue;

    /// <summary>
    /// Order a collection for display and playback:
    /// Sequential = original source order, Random = seeded shuffle with no
    /// repetitions, Date Edited = most recently modified first.
    /// Duplicate item IDs are removed while keeping their first position.
    /// </summary>
    public static List<BaseItemDto> Order(IEnumerable<BaseItemDto>? items, PlaybackSortMode mode, int seed = 0)
    {
        var unique = new List<BaseItemDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (items is not null)
        {
            foreach (var item in items)
            {
                if (item is null) continue;
                var id = item.Id;
                if (!string.IsNullOrWhiteSpace(id) && !seen.Add(id!)) continue;
                unique.Add(item);
            }
        }
        if (unique.Count <= 1 || mode == PlaybackSortMode.Sequential) return unique;

        if (mode == PlaybackSortMode.DateEdited)
        {
            return unique
                .Select((item, index) => (item, index, stamp: LastEdited(item)))
                .OrderByDescending(entry => entry.stamp)
                .ThenBy(entry => entry.index)
                .Select(entry => entry.item)
                .ToList();
        }

        // Fisher-Yates shuffle driven by a caller-supplied seed so the visual
        // list and the playback queue share the exact same permutation for a
        // given collection view, without duplicates or omitted items.
        var shuffled = unique.ToList();
        var rng = new Random(seed);
        for (var i = shuffled.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (shuffled[i], shuffled[j]) = (shuffled[j], shuffled[i]);
        }
        return shuffled;
    }

    /// <summary>Filter a queue by the in-player title filter, preserving order.</summary>
    public static List<BaseItemDto> FilterByTitle(IEnumerable<BaseItemDto>? queue, string? filterText)
    {
        var result = new List<BaseItemDto>();
        if (queue is null) return result;
        var term = filterText?.Trim() ?? string.Empty;
        foreach (var item in queue)
        {
            if (item is null) continue;
            if (term.Length > 0 &&
                !(item.Name ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase))
                continue;
            result.Add(item);
        }
        return result;
    }

    /// <summary>
    /// Previous/Next navigation inside a filtered view of the ordered queue.
    /// When the filter is empty this is the strict full-queue navigation.
    /// When the current item is hidden by the filter, navigation targets the
    /// nearest visible item in the requested direction without wrapping.
    /// </summary>
    public static BaseItemDto? AdjacentInFiltered(IReadOnlyList<BaseItemDto>? queue, string? currentItemId,
        int delta, string? filterText)
    {
        if (queue is null || queue.Count == 0 || string.IsNullOrWhiteSpace(currentItemId) || delta == 0)
            return null;
        var term = filterText?.Trim() ?? string.Empty;
        if (term.Length == 0)
            return PlaybackQueueNavigator.Adjacent(queue, currentItemId, delta);

        var matchedIndices = new List<int>();
        for (var i = 0; i < queue.Count; i++)
        {
            var item = queue[i];
            if (item is not null &&
                (item.Name ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase))
                matchedIndices.Add(i);
        }
        if (matchedIndices.Count == 0) return null;

        var currentIndex = -1;
        for (var i = 0; i < queue.Count; i++)
        {
            if (string.Equals(queue[i]?.Id, currentItemId, StringComparison.OrdinalIgnoreCase))
            {
                currentIndex = i;
                break;
            }
        }
        if (currentIndex < 0)
            return delta > 0 ? queue[matchedIndices[0]] : queue[matchedIndices[^1]];

        var visiblePosition = matchedIndices.IndexOf(currentIndex);
        if (visiblePosition >= 0)
        {
            var targetPosition = visiblePosition + delta;
            return targetPosition >= 0 && targetPosition < matchedIndices.Count
                ? queue[matchedIndices[targetPosition]]
                : null;
        }

        if (delta > 0)
        {
            foreach (var index in matchedIndices)
                if (index > currentIndex) return queue[index];
            return null;
        }
        for (var i = matchedIndices.Count - 1; i >= 0; i--)
            if (matchedIndices[i] < currentIndex) return queue[matchedIndices[i]];
        return null;
    }
}
