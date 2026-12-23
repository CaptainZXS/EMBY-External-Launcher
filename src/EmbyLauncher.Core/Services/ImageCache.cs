using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>Account-scoped derived artwork cache helpers and safe cleanup.</summary>
public static class ImageCacheMaintenance
{
    public static string ScopeFolder(string cacheRoot, string? scopeKey)
    {
        var key = string.IsNullOrWhiteSpace(scopeKey) ? "shared" : scopeKey.Trim();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        return Path.Combine(cacheRoot, hash[..20]);
    }

    public static void Clear(string cacheDirectory, AppLogger? logger = null)
    {
        try
        {
            var artworkRoot = Path.Combine(cacheDirectory, "artwork");
            if (!Directory.Exists(artworkRoot)) return;
            foreach (var directory in Directory.EnumerateDirectories(artworkRoot))
            {
                try { Directory.Delete(directory, recursive: true); }
                catch (Exception ex) { logger?.Debug("Images", "Could not clear scoped artwork cache: " + ex.Message); }
            }
            foreach (var file in Directory.EnumerateFiles(artworkRoot))
            {
                try { File.Delete(file); }
                catch (Exception ex) { logger?.Debug("Images", "Could not clear artwork cache file: " + ex.Message); }
            }
        }
        catch (Exception ex)
        {
            logger?.Debug("Images", "Artwork cache cleanup failed: " + ex.Message);
        }
    }

    public static long GetCacheSizeBytes(string cacheDirectory)
    {
        try
        {
            if (!Directory.Exists(cacheDirectory)) return 0;
            long total = 0;
            foreach (var file in Directory.EnumerateFiles(cacheDirectory, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { /* best effort */ }
            }
            return total;
        }
        catch
        {
            return 0;
        }
    }
}

/// <summary>
/// Downloads Emby artwork to an account-scoped local folder so UI grids can
/// load images lazily without re-fetching them on every navigation. Artwork is
/// derived cache, never authoritative user data.
/// </summary>
public sealed class ImageCache
{
    private readonly EmbyApiClient _api;
    private readonly AppLogger _logger;
    private readonly string _cacheRoot;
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
        int maxConcurrent = 6, int cacheLimitMb = 512,
        string? cacheRoot = null, string? scopeKey = null)
    {
        _api = api;
        _logger = logger;
        _cacheRoot = Path.GetFullPath(cacheRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EMBY External Launcher", "data", "cache", "artwork"));
        _folder = ImageCacheMaintenance.ScopeFolder(_cacheRoot, scopeKey);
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
        return IsValidImage(file) ? file : null;
    }

    private static bool IsValidImage(string file)
    {
        try
        {
            if (!File.Exists(file)) return false;
            var info = new FileInfo(file);
            if (info.Length < 4) return false;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> header = stackalloc byte[4];
            var read = stream.Read(header);
            if (read < 2) return false;
            var jpeg = read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
            var png = read >= 4 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47;
            var gif = read >= 4 && header[0] == (byte)'G' && header[1] == (byte)'I' && header[2] == (byte)'F';
            var webp = read >= 4 && header[0] == (byte)'R' && header[1] == (byte)'I' &&
                       header[2] == (byte)'F' && header[3] == (byte)'F';
            return jpeg || png || gif || webp;
        }
        catch
        {
            return false;
        }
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
        if (IsValidImage(file)) return Task.FromResult<string?>(file);
        if (File.Exists(file))
        {
            try { File.Delete(file); } catch { /* invalid cache entry will be rewritten */ }
        }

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

                if (bytes.Length < 4) return null;
                // Write to a unique temp file (flushed to disk), validate its
                // signature, then publish atomically. Two views may race for the
                // same artwork; the loser simply reuses the winner's file.
                var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                 32 * 1024, FileOptions.WriteThrough))
                {
                    await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                }
                try
                {
                    if (!IsValidImage(temp)) return null;
                    if (!File.Exists(file)) File.Move(temp, file);
                    else File.Delete(temp);
                }
                catch (IOException)
                {
                    // Another caller may have published the same file first.
                }
                finally
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best effort */ }
                }
                return IsValidImage(file) ? file : null;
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
        if (!Directory.Exists(_cacheRoot)) return;
        // Clean abandoned partial downloads and enforce the cap across all
        // account scopes, oldest first.
        foreach (var temp in Directory.EnumerateFiles(_cacheRoot, "*.tmp", SearchOption.AllDirectories))
        {
            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(temp) > TimeSpan.FromHours(1))
                    File.Delete(temp);
            }
            catch { /* best effort */ }
        }
        var files = Directory.EnumerateFiles(_cacheRoot, "*.jpg", SearchOption.AllDirectories)
            .Select(f => new FileInfo(f))
            .Where(f => f.Exists)
            .ToList();
        var total = files.Sum(f => f.Length);
        var maxBytes = (long)limitMb * 1024 * 1024;
        if (total <= maxBytes) return;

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
