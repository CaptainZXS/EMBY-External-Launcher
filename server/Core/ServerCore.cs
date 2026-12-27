using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using EmbyLauncher.Server.Models;

namespace EmbyLauncher.Server.Core;

/// <summary>PBKDF2-HMAC-SHA256 password hashing with per-user random salt.</summary>
public static class ServerCrypto
{
    private const int Iterations = 210_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        return $"pbkdf2_sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool VerifyPassword(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2_sha256") return false;
        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var iterations) ||
            iterations < 10_000 || iterations > 2_000_000) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException) { return false; }
    }

    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static string Sha256Base64Url(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToBase64String(hash).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    public static string NewId() => Guid.NewGuid().ToString("N");
}

public sealed class ServerConfig
{
    public string ServerId { get; set; } = string.Empty;
    public string ServerName { get; set; } = string.Empty;
    public int Port { get; set; } = 8098;
    public bool LocalNetworkOnly { get; set; } = true;
    public string ApiVersion { get; set; } = "1.0";
    public string Version { get; set; } = "1.0.0";
    public string Platform { get; set; } = "windows";
    public bool Initialized { get; set; }

    public ServerInfoDto ToDto() => new()
    {
        ServerId = ServerId,
        ServerName = ServerName,
        ApiVersion = ApiVersion,
        Version = Version,
        Platform = Platform,
        Initialized = Initialized,
        LocalNetworkOnly = LocalNetworkOnly,
        Port = Port
    };
}

public static class ServerConfigStore
{
    public static ServerConfig Load(string path)
    {
        if (!File.Exists(path)) return new ServerConfig();
        try
        {
            return ServerJson.Deserialize<ServerConfig>(File.ReadAllText(path)) ?? new ServerConfig();
        }
        catch { return new ServerConfig(); }
    }

    public static void Save(string path, ServerConfig config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, ServerJson.Serialize(config), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>LAN-only client guard: public-internet clients are refused by default.</summary>
public static class NetworkGuard
{
    public static bool IsLocalNetwork(IPAddress address)
    {
        if (IPAddress.IsLoopback(address)) return true;
        if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv4MappedToIPv6)
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            else return true;
        }
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        // RFC1918 + 127/8 + 169.254/16 + 100.64/10 (CGNAT) + 192.0.0/24
        return b[0] switch
        {
            10 => true,
            127 => true,
            172 => b[1] >= 16 && b[1] <= 31,
            192 => (b[1] == 168) || (b[1] == 0 && b[2] == 0),
            169 => b[1] == 254,
            100 => b[1] >= 64 && b[1] <= 127,
            _ => false
        };
    }

    public static List<string> GetLanAddresses(int port)
    {
        var result = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var info in nic.GetIPProperties().UnicastAddresses)
                {
                    if (info.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (!IsLocalNetwork(info.Address) || IPAddress.IsLoopback(info.Address)) continue;
                    var url = $"http://{info.Address}:{port}";
                    if (!result.Contains(url, StringComparer.Ordinal)) result.Add(url);
                }
            }
        }
        catch { /* best effort */ }
        if (result.Count == 0) result.Add($"http://127.0.0.1:{port}");
        return result;
    }
}

public static class MediaNames
{
    private static readonly Regex SeasonEpisode = new(
        @"(?<series>.+?)[\\/]?[Ss]?(?<season>\d{1,2})[ _.-]?[Ee](?<episode>\d{1,3})",
        RegexOptions.Compiled);
    private static readonly Regex SeasonFolder = new(@"[Ss]eason[ _.-]?(?<season>\d{1,2})", RegexOptions.Compiled);
    private static readonly Regex EpisodeNumber = new(@"[Ee](?<episode>\d{1,3})", RegexOptions.Compiled);

    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mkv", ".avi", ".mov", ".webm", ".ts", ".m2ts", ".mpg", ".mpeg", ".wmv", ".flv", ".3gp"
    };
    public static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma", ".wav", ".alac"
    };

    public static bool IsSupported(string extension) =>
        VideoExtensions.Contains(extension) || AudioExtensions.Contains(extension);

    public static string MediaTypeFor(string extension) =>
        AudioExtensions.Contains(extension) ? "audio" : "video";

    public static string TitleFromFileName(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        name = Regex.Replace(name, @"[_]+", " ");
        name = Regex.Replace(name, @"\s+", " ").Trim();
        return name.Length == 0 ? fileName : name;
    }

    public static void ApplyHierarchy(MediaItemDto item, string relativePath, string libraryType, string? tagTitle, string? tagArtist, string? tagAlbum)
    {
        var normalized = relativePath.Replace('\\', '/');
        if (libraryType == "tvshows")
        {
            var match = SeasonEpisode.Match(normalized);
            if (match.Success)
            {
                if (int.TryParse(match.Groups["season"].Value, out var season)) item.SeasonNumber = season;
                if (int.TryParse(match.Groups["episode"].Value, out var episode)) item.EpisodeNumber = episode;
                var series = match.Groups["series"].Value.Trim(' ', '/', '-', '.');
                if (series.Length > 0)
                {
                    var lastSlash = series.LastIndexOf('/');
                    item.SeriesName = lastSlash >= 0 ? series[(lastSlash + 1)..].Trim() : series;
                }
            }
            else
            {
                var sf = SeasonFolder.Match(normalized);
                if (sf.Success && int.TryParse(sf.Groups["season"].Value, out var season)) item.SeasonNumber = season;
                var ep = EpisodeNumber.Match(Path.GetFileName(normalized));
                if (ep.Success && int.TryParse(ep.Groups["episode"].Value, out var episode)) item.EpisodeNumber = episode;
            }
            if (string.IsNullOrEmpty(item.SeriesName) && !string.IsNullOrWhiteSpace(tagTitle))
                item.SeriesName = tagTitle;
            if (!string.IsNullOrEmpty(item.SeriesName))
                item.Title = item.EpisodeNumber.HasValue
                    ? $"{item.SeriesName} - S{item.SeasonNumber ?? 0:D2}E{item.EpisodeNumber.Value:D2}"
                    : item.SeriesName;
        }
        else if (libraryType == "music")
        {
            if (!string.IsNullOrWhiteSpace(tagArtist)) item.Artist = tagArtist;
            if (!string.IsNullOrWhiteSpace(tagAlbum)) item.Album = tagAlbum;
            if (!string.IsNullOrWhiteSpace(tagTitle)) item.Title = tagTitle;
            if (item.Artist is null)
            {
                var parts = normalized.Split('/');
                if (parts.Length >= 2) item.Artist = parts[^2].Trim();
            }
            if (item.Album is null)
            {
                var parts = normalized.Split('/');
                if (parts.Length >= 3 && !parts[^3].Equals("Various Artists", StringComparison.OrdinalIgnoreCase))
                    item.Album = parts[^2].Trim();
            }
        }
    }
}
