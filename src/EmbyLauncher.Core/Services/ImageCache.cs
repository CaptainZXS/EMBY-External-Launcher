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
    private static readonly ConcurrentDictionary<string, Lazy<Task<string?>>> InFlight = new();

    // The download cap is global: every view creates its own ImageCache, so a
    // per-instance semaphore would still allow hundreds of parallel requests.
    private static readonly object StaticLock = new();
    private static SemaphoreSlim? _requestGate;
    private static int _configuredConcurrency = 6;
    private static int _cacheLimitMb = 512;
    private static DateTime _lastEvictionUtc;

    public ImageCache(EmbyApiClient api, AppLogger logger,
        int maxConcurrent = 6, int cacheLimitMb = 512)
    {
        _api = api;
        _logger = logger;
        _folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Emby External Launcher", "ImageCache");
        Directory.CreateDirectory(_folder);

        maxConcurrent = Math.Max(1, maxConcurrent);
        lock (StaticLock)
        {
            _cacheLimitMb = Math.Max(0, cacheLimitMb);
            if (_requestGate is null || _configuredConcurrency != maxConcurrent)
            {
                // Don't dispose the old gate: downloads already holding it still
                // need to release it. A stale semaphore is harmless.
                _requestGate = new SemaphoreSlim(maxConcurrent, maxConcurrent);
                _configuredConcurrency = maxConcurrent;
            }
        }
        MaybeEvictInBackground();
    }

    public string? GetCachedPath(string itemId, string imageType, string? tag, int width = 0, int height = 0)
    {
        var file = CacheFile(itemId, imageType, tag, width, height);
        return File.Exists(file) ? file : null;
    }

    public Task<string?> GetImageAsync(BaseItemDto item, string imageType, int width = 300, int height = 0,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(item.Id)) return Task.FromResult<string?>(null);
        var tag = imageType switch
        {
            "Backdrop" => item.BackdropImageTags?.FirstOrDefault(),
            "Thumb" => TagOf(item, "Thumb"),
            "Logo" => TagOf(item, "Logo"),
            _ => item.PrimaryImageTag ?? TagOf(item, "Primary")
        };
        return GetImageByIdAsync(item.Id!, item.Name ?? "item", imageType, tag, width, height, ct);
    }

    /// <summary>
    /// Loads suitable landscape (16:9-croppable) artwork for a library item.
    /// Preference order uses real Emby images: Backdrop → parent backdrop →
    /// Thumb → Primary. Episodes/music prefer their own landscape/still image
    /// first, then fall back to Backdrop/Primary. The UI crops with UniformToFill;
    /// no artwork is fabricated or stretched.
    /// </summary>
    public async Task<string?> GetLandscapeImageAsync(BaseItemDto item, int width,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(item.Id)) return null;
        foreach (var candidate in BuildLandscapeCandidates(item))
        {
            ct.ThrowIfCancellationRequested();
            var path = await GetImageByIdAsync(candidate.ItemId, item.Name ?? "item",
                candidate.ImageType, candidate.Tag, width, 0, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(path)) return path;
        }
        return null;
    }

    private static List<(string ItemId, string ImageType, string? Tag)> BuildLandscapeCandidates(BaseItemDto item)
    {
        var result = new List<(string ItemId, string ImageType, string? Tag)>();
        if (string.IsNullOrWhiteSpace(item.Id)) return result;

        var primaryTag = item.PrimaryImageTag ?? TagOf(item, "Primary");
        var thumbTag = TagOf(item, "Thumb");
        var backdropTag = item.BackdropImageTags?.FirstOrDefault();
        var parentBackdropTag = item.ParentBackdropImageTags?.FirstOrDefault();

        void Add(string? id, string type, string? tag, bool requireTag)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            if (requireTag && string.IsNullOrWhiteSpace(tag)) return;
            if (result.Any(c => string.Equals(c.ItemId, id, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(c.ImageType, type, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(c.Tag, tag, StringComparison.OrdinalIgnoreCase)))
                return;
            result.Add((id!, type, tag));
        }

        var type = item.Type ?? string.Empty;
        var isEpisode = string.Equals(type, "Episode", StringComparison.OrdinalIgnoreCase);
        var isMusic = type is "Audio" or "MusicAlbum" or "MusicArtist";

        if (isEpisode)
        {
            // Episode Primary/Thumb are typically 16:9 stills; prefer own image.
            Add(item.Id, "Primary", primaryTag, requireTag: false);
            Add(item.Id, "Thumb", thumbTag, requireTag: true);
            Add(item.ParentBackdropItemId, "Backdrop", parentBackdropTag, requireTag: true);
            Add(item.Id, "Backdrop", backdropTag, requireTag: true);
        }
        else if (isMusic)
        {
            Add(item.Id, "Backdrop", backdropTag, requireTag: true);
            Add(item.Id, "Primary", primaryTag, requireTag: false);
            Add(item.Id, "Thumb", thumbTag, requireTag: true);
        }
        else
        {
            // Movies/series/etc. have real landscape Backdrops when the server
            // provides them; otherwise crop the available Thumb/Primary.
            Add(item.Id, "Backdrop", backdropTag, requireTag: true);
            Add(item.ParentBackdropItemId, "Backdrop", parentBackdropTag, requireTag: true);
            Add(item.Id, "Thumb", thumbTag, requireTag: true);
            Add(item.Id, "Primary", primaryTag, requireTag: false);
        }

        // Final fallback: attempt Primary even when no tag was returned.
        Add(item.Id, "Primary", null, requireTag: false);
        return result;
    }

    private Task<string?> GetImageByIdAsync(string itemId, string displayName, string imageType,
        string? tag, int width, int height, CancellationToken ct)
    {
        var file = CacheFile(itemId, imageType, tag, width, height);
        if (File.Exists(file)) return Task.FromResult<string?>(file);

        // Lazy guarantees the download starts exactly once even when several
        // tiles race for the same artwork on their first request.
        return InFlight.GetOrAdd(file, key => new Lazy<Task<string?>>(
            () => DownloadAsync(itemId, displayName, imageType, tag, width, height, key, ct),
            LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    private string CacheFile(string itemId, string imageType, string? tag, int width, int height = 0)
    {
        var widthSuffix = width > 0 ? "-w" + width : string.Empty;
        var heightSuffix = height > 0 ? "-h" + height : string.Empty;
        return Path.Combine(_folder,
            SafeName(itemId) + "-" + imageType + "-" + SafeName(tag ?? "none") +
            widthSuffix + heightSuffix + ".jpg");
    }

    private async Task<string?> DownloadAsync(string itemId, string displayName, string imageType, string? tag,
        int width, int height, string file, CancellationToken ct)
    {
        try
        {
            var gate = _requestGate!;
            await gate.WaitAsync(ct);
            try
            {
                var bytes = await _api.GetImageBytesAsync(
                    itemId, imageType, tag, width, height > 0 ? height : null, ct);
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
            finally
            {
                gate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            _logger.Debug("Images", $"Could not load {imageType} for '{displayName}': {ex.Message}");
            return null;
        }
        finally
        {
            InFlight.TryRemove(file, out _);
        }
    }

    /// <summary>Best-effort size cap. Runs off the UI thread and at most once a
    /// minute so frequent ImageCache construction does not thrash the disk.</summary>
    private void MaybeEvictInBackground()
    {
        int limitMb;
        lock (StaticLock)
        {
            limitMb = _cacheLimitMb;
            if (DateTime.UtcNow - _lastEvictionUtc < TimeSpan.FromMinutes(1)) return;
            _lastEvictionUtc = DateTime.UtcNow;
        }
        if (limitMb <= 0) return;

        _ = Task.Run(() =>
        {
            try { EvictToLimit(limitMb); }
            catch (Exception ex) { _logger.Debug("Images", $"Image cache eviction skipped: {ex.Message}"); }
        });
    }

    private void EvictToLimit(int limitMb)
    {
        var files = Directory.EnumerateFiles(_folder, "*.jpg")
            .Select(f => new FileInfo(f))
            .Where(f => f.Exists)
            .ToList();
        var total = files.Sum(f => f.Length);
        var maxBytes = (long)limitMb * 1024 * 1024;
        if (total <= maxBytes) return;

        // Oldest last-write time first; stop as soon as we are under the cap.
        foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc))
        {
            if (total <= maxBytes) break;
            try
            {
                var length = file.Length;
                file.Delete();
                total -= length;
            }
            catch (IOException) { /* best effort: file may be in use */ }
            catch (UnauthorizedAccessException) { /* best effort */ }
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
