using System.Net;
using System.Text;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Server address parsing/normalization shared by the manual connection UI,
/// the Emby Connect flow and the API client.
///
/// Rules follow the verified Emby web client behavior (`connectionmanager.js`
/// normalizeAddress): an address without a scheme gets https only when it
/// carries the HTTPS ports 443/8920, otherwise http. A bare hostname entered
/// in the host field is combined with the port field (Emby's documented
/// defaults are 8096 for HTTP and 8920 for HTTPS).
/// </summary>
public static class ServerAddress
{
    public const int DefaultHttpPort = 8096;
    public const int DefaultHttpsPort = 8920;

    /// <summary>Normalize a user supplied server address (adds a scheme, trims trailing slashes).</summary>
    public static string Normalize(string? url)
    {
        var trimmed = url?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) return string.Empty;

        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            var scheme = HasHttpsPort(trimmed) ? "https" : "http";
            trimmed = scheme + "://" + trimmed;
        }

        while (trimmed.EndsWith('/') && trimmed.Length > "http://".Length)
            trimmed = trimmed[..^1];
        return trimmed;
    }

    private static bool HasHttpsPort(string value)
    {
        // Matches :443 or :8920 at the end or before a path separator.
        foreach (var port in new[] { "443", "8920" })
        {
            var marker = ":" + port;
            var index = value.IndexOf(marker, StringComparison.Ordinal);
            if (index < 0) continue;
            var end = index + marker.Length;
            if (end == value.Length || value[end] == '/' || value[end] == '?') return true;
        }
        return false;
    }

    /// <summary>Validate a user-supplied server URL before any credential is sent.</summary>
    public static bool TryValidate(string? input, out string normalized, out string error)
    {
        normalized = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Server address is required.";
            return false;
        }

        if (input.Trim().Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            error = "The server address must not contain spaces or control characters.";
            return false;
        }

        var candidate = Normalize(input);
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            error = "The server address is not a valid URL. Example: 192.168.0.104:8096 or http://media.example.com:8096.";
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            error = "Only http:// and https:// server addresses are supported.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            error = "A hostname or IP address is required.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(uri.UserInfo))
        {
            error = "Do not include credentials in the server URL.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            error = "The server address must not include a query string or fragment.";
            return false;
        }

        if (uri.Port < 1 || uri.Port > 65535)
        {
            error = "The port number is outside the valid range (1-65535).";
            return false;
        }

        // Normalize scheme casing and remove trailing slashes from the path
        // while preserving a reverse-proxy prefix (for example /emby).
        var builder = new UriBuilder(uri) { Scheme = uri.Scheme.ToLowerInvariant() };
        var path = builder.Path.TrimEnd('/');
        builder.Path = path == "/" ? "/" : path;
        var result = builder.Uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        if (string.IsNullOrWhiteSpace(result) || result == "http:/" || result == "https:/")
        {
            error = "The server address is not a valid URL.";
            return false;
        }

        normalized = result;
        return true;
    }

    /// <summary>
    /// Compose a server URL from the manual connection editor fields. The host
    /// field accepts a bare hostname/IP, host:port, or a complete URL; when it
    /// already carries a scheme or an explicit port those win over the separate
    /// port field. An omitted port uses Emby's documented defaults only when
    /// composing from the separate fields (the port field defaults to 8096).
    /// </summary>
    public static bool TryBuildUrl(string? hostField, string? portField, bool useHttps, string? basePath,
        out string url, out string error)
    {
        url = string.Empty;
        error = string.Empty;

        var host = hostField?.Trim() ?? string.Empty;
        if (host.Length == 0)
        {
            error = "Server address is required. Enter an IP address or hostname.";
            return false;
        }

        // A complete URL was typed into the host box: use it as-is (plus an
        // optional reverse-proxy prefix when the URL has no path of its own).
        if (host.Contains("://", StringComparison.Ordinal))
        {
            if (!TryValidate(host, out var normalizedUrl, out error)) return false;
            var path = basePath?.Trim().Trim('/') ?? string.Empty;
            if (path.Length > 0 && Uri.TryCreate(normalizedUrl, UriKind.Absolute, out var parsed) &&
                (parsed.AbsolutePath is "" or "/"))
                normalizedUrl = normalizedUrl + "/" + path;
            if (!TryValidate(normalizedUrl, out url, out error)) return false;
            return true;
        }

        string hostName;
        string? explicitPort = null;

        if (host.StartsWith('['))
        {
            // Bracketed IPv6 literal: [::1] or [::1]:8096
            var close = host.IndexOf(']');
            if (close < 0)
            {
                error = "The IPv6 address is missing its closing bracket.";
                return false;
            }
            hostName = host[..(close + 1)];
            var rest = host[(close + 1)..];
            if (rest.StartsWith(':'))
            {
                explicitPort = rest[1..];
            }
            else if (rest.Length > 0)
            {
                error = "The server address is not valid.";
                return false;
            }
        }
        else
        {
            var firstColon = host.IndexOf(':');
            var lastColon = host.LastIndexOf(':');
            if (firstColon >= 0 && firstColon == lastColon)
            {
                // host:port
                hostName = host[..firstColon];
                explicitPort = host[(firstColon + 1)..];
            }
            else if (firstColon >= 0)
            {
                // Bare IPv6 literal without brackets (e.g. ::1)
                hostName = "[" + host + "]";
            }
            else
            {
                hostName = host;
            }
        }

        if (string.IsNullOrWhiteSpace(hostName) || hostName == "[]")
        {
            error = "A hostname or IP address is required.";
            return false;
        }

        if (hostName.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            error = "The hostname or IP address is not valid.";
            return false;
        }

        string portText;
        if (explicitPort is not null)
        {
            portText = explicitPort.Trim();
            if (portText.Length == 0)
            {
                error = "The port number is not valid.";
                return false;
            }
        }
        else
        {
            portText = portField?.Trim() ?? string.Empty;
            if (portText.Length == 0)
                portText = (useHttps ? DefaultHttpsPort : DefaultHttpPort).ToString();
        }

        if (!int.TryParse(portText, out var port) || port < 1 || port > 65535)
        {
            error = "The port number must be a number between 1 and 65535.";
            return false;
        }

        // Match the documented normalizeAddress rule: an explicit 443/8920
        // port implies HTTPS even when the HTTPS checkbox is not ticked.
        var scheme = (useHttps || explicitPort?.Trim() is "443" or "8920") ? "https" : "http";
        var suffix = string.Empty;
        var basePathValue = basePath?.Trim().Trim('/') ?? string.Empty;
        if (basePathValue.Length > 0)
        {
            if (basePathValue.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '?' || c == '#'))
            {
                error = "The base path is not valid.";
                return false;
            }
            suffix = "/" + basePathValue;
        }

        var candidate = $"{scheme}://{hostName}:{port}{suffix}";
        if (!TryValidate(candidate, out url, out error)) return false;
        return true;
    }
}
