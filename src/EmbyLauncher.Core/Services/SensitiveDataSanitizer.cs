using System.Text.RegularExpressions;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Structured, defense-in-depth redaction for log output. This is intentionally
/// centralized so callers never construct ad-hoc redaction rules and exception
/// text, headers and URLs pass through the same sanitizer before persistence.
/// </summary>
public static class SensitiveDataSanitizer
{
    private static readonly Regex AuthorizationHeader = new(
        @"(?im)\b(Authorization|X-Emby-Authorization)\s*[:=]\s*[^\r\n]+",
        RegexOptions.Compiled);

    private static readonly Regex EmbyTokenField = new(
        @"(?i)(\bToken\s*=\s*"")[^""]*("")",
        RegexOptions.Compiled);

    private static readonly Regex AuthScheme = new(
        @"(?i)\b(Bearer|Basic)\s+[A-Za-z0-9._~+/=-]{6,}",
        RegexOptions.Compiled);

    private static readonly Regex JsonSecretField = new(
        @"(?i)(""(?:pw|password|passwd|api_?key|access_?token|refresh_?token|connect_?access_?token|connect_?exchange_?token|exchange_?token|vlc_?http_?password|remote_?pin|pin|secret|client_?secret|token)""\s*:\s*"")[^""]*("")",
        RegexOptions.Compiled);

    private static readonly Regex QuerySecret = new(
        @"(?i)([?&](?:api_key|access_token|refresh_token|token|password|passwd|pw|pin|secret|auth|session|authorization|x-emby-token|x-pairing-pin)=)([^&#\s""'<>]+)",
        RegexOptions.Compiled);

    private static readonly Regex KeyValueSecret = new(
        @"(?i)\b(api_key|access_token|refresh_token|connect_access_token|connect_exchange_token|vlc_http_password|password|passwd|pwd|pw|pin|secret|token|authorization|x-emby-token|x-pairing-pin)\s*[:=]\s*(""[^""]*""|'[^']*'|[^\s,;&""']+)",
        RegexOptions.Compiled);

    private static readonly Regex PinHeader = new(
        @"(?im)\b(x-pairing-pin)\s*[:=]\s*[^\r\n,;]+",
        RegexOptions.Compiled);

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        var result = text;
        result = AuthorizationHeader.Replace(result, m => $"{m.Groups[1].Value}: <redacted>");
        result = EmbyTokenField.Replace(result, m => $"{m.Groups[1].Value}<redacted>{m.Groups[2].Value}");
        result = AuthScheme.Replace(result, m => $"{m.Groups[1].Value} <redacted>");
        result = JsonSecretField.Replace(result, m => $"{m.Groups[1].Value}<redacted>{m.Groups[2].Value}");
        result = PinHeader.Replace(result, m => $"{m.Groups[1].Value}: <redacted>");
        result = QuerySecret.Replace(result, m => $"{m.Groups[1].Value}<redacted>");
        result = KeyValueSecret.Replace(result, m => $"{m.Groups[1].Value}=<redacted>");
        return result;
    }

    public static string SanitizeUrl(string? url) => Redact(url);
}
