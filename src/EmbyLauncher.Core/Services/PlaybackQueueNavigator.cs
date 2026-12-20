using Emby.ApiClient.Model;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Finds the previous/next item in an ordered Emby list (a series' episodes or
/// the current playback queue). Never invents neighbours and never wraps around.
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
}
