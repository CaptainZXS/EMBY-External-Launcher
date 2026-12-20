using System.Collections.Concurrent;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Downloads Emby artwork to a local folder so UI grids can load images lazily
/// without re-fetching them on every navigation.
/// </summary>
public sealed class ImageCache
{
    private readonly EmbyApiClient _api;
    private readonly AppLogger _logger;
    private readonly string _folder;
    // Shared across ImageCache instances: the home page, library and details
    // views each create one, and must not download the same artwork twice.
    private static readonly ConcurrentDictionary<string, Task<string?>> InFlight = new();

    public ImageCache(EmbyApiClient api, AppLogger logger)
    {
        _api = api;
        _logger = logger;
        _folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Emby External Launcher", "ImageCache");
        Directory.CreateDirectory(_folder);
    }

    public string? GetCachedPath(string itemId, string imageType, string? tag)
    {
        var file = Path.Combine(_folder, SafeName(itemId) + "-" + imageType + "-" + SafeName(tag ?? "none") + ".jpg");
        return File.Exists(file) ? file : null;
    }

    public Task<string?> GetImageAsync(BaseItemDto item, string imageType, int width = 300, int height = 0)
    {
        if (string.IsNullOrWhiteSpace(item.Id)) return Task.FromResult<string?>(null);
        var tag = imageType switch
        {
            "Backdrop" => item.BackdropImageTags?.FirstOrDefault(),
            "Thumb" => TagOf(item, "Thumb"),
            "Logo" => TagOf(item, "Logo"),
            _ => item.PrimaryImageTag
        };

        var file = Path.Combine(_folder, SafeName(item.Id!) + "-" + imageType + "-" + SafeName(tag ?? "none") + ".jpg");
        if (File.Exists(file)) return Task.FromResult<string?>(file);

        return InFlight.GetOrAdd(file, _ => DownloadAsync(item, imageType, tag, width, height, file));
    }

    private async Task<string?> DownloadAsync(BaseItemDto item, string imageType, string? tag,
        int width, int height, string file)
    {
        try
        {
            var bytes = await _api.GetImageBytesAsync(
                item.Id!, imageType, tag, width, height > 0 ? height : null);
            if (bytes is null) return null;

            // Write to a unique temp file first, then publish atomically. Two
            // views (or two cache instances) may race for the same artwork;
            // the loser simply reuses the file the winner published.
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes);
            try
            {
                if (!File.Exists(file)) File.Move(temp, file);
                else File.Delete(temp);
            }
            catch (IOException)
            {
                try { File.Delete(temp); } catch { /* best effort */ }
            }
            return File.Exists(file) ? file : null;
        }
        catch (Exception ex)
        {
            _logger.Debug("Images", $"Could not load {imageType} for '{item.Name}': {ex.Message}");
            return null;
        }
        finally
        {
            InFlight.TryRemove(file, out _);
        }
    }

    private static string? TagOf(BaseItemDto item, string imageType) =>
        item.ImageTags is not null && item.ImageTags.TryGetValue(imageType, out var tag) ? tag : null;

    private static string SafeName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }
}
