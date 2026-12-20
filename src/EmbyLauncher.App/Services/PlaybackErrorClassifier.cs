using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Emby.ApiClient.Client;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App.Services;

public enum PlaybackErrorKind
{
    None,
    Authentication,
    ServerUnreachable,
    Timeout,
    InvalidUrl,
    MediaUnavailable,
    UnsupportedMedia,
    NetworkInterrupted,
    PlaybackInfoNegotiation,
    EngineInitialization,
    StreamOpenFailed,
    Unknown
}

public sealed record PlaybackErrorInfo(PlaybackErrorKind Kind, string Message, bool IsRetryable)
{
    public bool IsTranscodeWorthTrying => Kind is PlaybackErrorKind.UnsupportedMedia
        or PlaybackErrorKind.StreamOpenFailed or PlaybackErrorKind.NetworkInterrupted;
}

/// <summary>
/// Converts exceptions and engine failures into specific, actionable playback
/// messages instead of a single generic "playback failed" string.
/// </summary>
public static class PlaybackErrorClassifier
{
    public static PlaybackErrorInfo FromException(Exception ex, bool negotiationStage = false)
    {
        if (ex is UnauthorizedException)
            return new PlaybackErrorInfo(PlaybackErrorKind.Authentication,
                "Your Emby session was rejected or has expired. Reconnect to the server and try again.", true);

        if (ex is ApiException api)
        {
            if (api.ErrorCode == 401 || api.ErrorCode == 403)
                return new PlaybackErrorInfo(PlaybackErrorKind.Authentication,
                    "The Emby server refused access for this account. Check the connection credentials or permissions.", true);
            if (api.ErrorCode == 404)
                return new PlaybackErrorInfo(PlaybackErrorKind.MediaUnavailable,
                    "The Emby server could not find this media item (HTTP 404). The library may need to be rescanned.", true);
        }

        if (ex is UriFormatException ||
            ex is ArgumentException && ex.Message.Contains("url", StringComparison.OrdinalIgnoreCase))
            return new PlaybackErrorInfo(PlaybackErrorKind.InvalidUrl,
                "The media URL returned by the Emby server is invalid.", true);

        if (ex is TimeoutException or TaskCanceledException or OperationCanceledException)
            return new PlaybackErrorInfo(PlaybackErrorKind.Timeout,
                "The Emby server did not respond in time. Check the server and network connection, then retry.", true);

        if (ex is HttpRequestException http)
        {
            if (http.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new PlaybackErrorInfo(PlaybackErrorKind.Authentication,
                    "The Emby server rejected the connection credentials. Reconnect to the server and try again.", true);
            if (http.StatusCode is HttpStatusCode.NotFound)
                return new PlaybackErrorInfo(PlaybackErrorKind.MediaUnavailable,
                    "The Emby server could not find the requested media stream (HTTP 404).", true);
            if (http.StatusCode is not null)
                return new PlaybackErrorInfo(negotiationStage ? PlaybackErrorKind.PlaybackInfoNegotiation : PlaybackErrorKind.StreamOpenFailed,
                    $"The Emby server returned an error while preparing playback (HTTP {(int)http.StatusCode}).", true);
        }

        if (NetworkErrors.ContainsTls(ex) || NetworkErrors.ContainsDns(ex) ||
            ex is SocketException || ex.InnerException is SocketException)
            return new PlaybackErrorInfo(PlaybackErrorKind.ServerUnreachable,
                "The Emby server could not be reached. Check that it is running and reachable on the network.", true);

        if (ex is InvalidOperationException && ex.Message.Contains("Not authenticated", StringComparison.OrdinalIgnoreCase))
            return new PlaybackErrorInfo(PlaybackErrorKind.Authentication,
                "You are not connected to an Emby server. Connect first, then start playback.", false);

        if (negotiationStage)
            return new PlaybackErrorInfo(PlaybackErrorKind.PlaybackInfoNegotiation,
                "Playback information could not be negotiated with the Emby server: " + ex.Message, true);

        return new PlaybackErrorInfo(PlaybackErrorKind.Unknown,
            "Playback could not be started: " + ex.Message, true);
    }

    public static PlaybackErrorInfo EngineInitialization(string? detail) =>
        new(PlaybackErrorKind.EngineInitialization,
            "The internal LibVLC video engine failed to initialize. " +
            (string.IsNullOrWhiteSpace(detail) ? "Check the native libvlc files in the application folder." : detail), false);

    public static PlaybackErrorInfo EngineMessage(string message)
    {
        var kind = message.Contains("transcod", StringComparison.OrdinalIgnoreCase)
            ? PlaybackErrorKind.StreamOpenFailed
            : message.Contains("codec", StringComparison.OrdinalIgnoreCase) ||
              message.Contains("unsupported", StringComparison.OrdinalIgnoreCase)
                ? PlaybackErrorKind.UnsupportedMedia
                : message.Contains("network", StringComparison.OrdinalIgnoreCase)
                    ? PlaybackErrorKind.NetworkInterrupted
                    : message.Contains("URL", StringComparison.OrdinalIgnoreCase)
                        ? PlaybackErrorKind.InvalidUrl
                        : PlaybackErrorKind.StreamOpenFailed;
        return new PlaybackErrorInfo(kind, message, true);
    }
}
