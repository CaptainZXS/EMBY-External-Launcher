using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Derived, account- and server-scoped local cache for the Storage page.
/// Emby remains authoritative: cached snapshots are only used for fast
/// rendering or clearly-labelled offline display, never as current truth.
/// </summary>
public sealed class StorageCacheStore
{
    private readonly string _directory;

    public StorageCacheStore(string metadataCacheDirectory)
    {
        _directory = Path.Combine(metadataCacheDirectory, "storage");
    }

    public string CachePath(string scopeKey)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scopeKey ?? "global")))[..24];
        return Path.Combine(_directory, "index-" + hash.ToLowerInvariant() + ".json");
    }

    public StorageSnapshot? Load(string scopeKey, string serverId, string userId)
    {
        var path = CachePath(scopeKey);
        if (!File.Exists(path)) return null;
        try
        {
            var snapshot = JsonSerializer.Deserialize<StorageSnapshot>(File.ReadAllText(path));
            if (snapshot is null || snapshot.SchemaVersion != 1) return null;
            if (!string.Equals(snapshot.ScopeKey, scopeKey, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(serverId) && !string.Equals(snapshot.ServerId, serverId, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(userId) && !string.Equals(snapshot.UserId, userId, StringComparison.OrdinalIgnoreCase)))
                return null;
            return snapshot;
        }
        catch
        {
            // A damaged derived cache is discarded; the next live load rebuilds it.
            return null;
        }
    }

    public bool Save(StorageSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.ScopeKey)) return false;
        try
        {
            AtomicFile.WriteAllText(CachePath(snapshot.ScopeKey),
                JsonSerializer.Serialize(snapshot));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Invalidate(string scopeKey)
    {
        try
        {
            var path = CachePath(scopeKey);
            if (File.Exists(path)) File.Delete(path);
        }
        catch { /* best effort */ }
    }
}
