using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.Core.Remote;

public sealed class RemoteSessionRecord
{
    public string TokenHash { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string ServerId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
}

/// <summary>
/// Issues opaque remote session tokens after Emby account authentication.
/// Only SHA-256 token hashes are persisted, never the bearer token itself.
/// </summary>
public sealed class RemoteSessionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    private readonly string _path;
    private readonly AppLogger? _logger;
    private readonly Dictionary<string, RemoteSessionRecord> _sessions =
        new(StringComparer.OrdinalIgnoreCase);

    public TimeSpan TokenLifetime { get; set; } = TimeSpan.FromDays(30);

    public RemoteSessionStore(string path, AppLogger? logger = null)
    {
        _path = path;
        _logger = logger;
        Load();
    }

    public static string HashToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes);
    }

    public (string Token, RemoteSessionRecord Record) Issue(
        string userId, string userName, string serverId, string deviceName)
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        var now = DateTime.UtcNow;
        var record = new RemoteSessionRecord
        {
            TokenHash = HashToken(token),
            UserId = userId,
            UserName = userName,
            ServerId = serverId,
            DeviceName = deviceName,
            CreatedUtc = now,
            ExpiresUtc = now.Add(TokenLifetime)
        };
        lock (_lock)
        {
            PruneLocked(now);
            _sessions[record.TokenHash] = record;
            SaveLocked();
        }
        return (token, record);
    }

    public bool TryValidate(string? token, out RemoteSessionRecord? record)
    {
        record = null;
        if (string.IsNullOrWhiteSpace(token)) return false;
        var hash = HashToken(token.Trim());
        lock (_lock)
        {
            PruneLocked(DateTime.UtcNow);
            if (!_sessions.TryGetValue(hash, out var found)) return false;
            record = found;
            return true;
        }
    }

    public void Revoke(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        var hash = HashToken(token.Trim());
        lock (_lock)
        {
            if (_sessions.Remove(hash)) SaveLocked();
        }
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                PruneLocked(DateTime.UtcNow);
                return _sessions.Count;
            }
        }
    }

    private void PruneLocked(DateTime now)
    {
        var expired = _sessions.Values.Where(s => s.ExpiresUtc <= now)
            .Select(s => s.TokenHash).ToList();
        foreach (var hash in expired) _sessions.Remove(hash);
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var list = JsonSerializer.Deserialize<List<RemoteSessionRecord>>(
                File.ReadAllText(_path), JsonOptions);
            if (list is null) return;
            var now = DateTime.UtcNow;
            foreach (var record in list)
            {
                if (string.IsNullOrWhiteSpace(record.TokenHash) || record.ExpiresUtc <= now) continue;
                _sessions[record.TokenHash] = record;
            }
        }
        catch (Exception ex)
        {
            _logger?.Warning("Remote", $"Could not read remote session store: {ex.Message}");
        }
    }

    private void SaveLocked()
    {
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_sessions.Values.ToList(), JsonOptions));
            var temp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, _path, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best effort */ }
            }
        }
        catch (Exception ex)
        {
            _logger?.Warning("Remote", $"Could not save remote session store: {ex.Message}");
        }
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
