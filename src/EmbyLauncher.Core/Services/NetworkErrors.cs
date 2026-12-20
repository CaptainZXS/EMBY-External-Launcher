using System.Net.Sockets;
using System.Security.Authentication;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Shared exception inspection so HTTP/RestSharp failures are reported as
/// actionable connection states (TLS, DNS, refused, timeout) instead of a
/// generic "network error".
/// </summary>
public static class NetworkErrors
{
    public static bool ContainsTls(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is AuthenticationException) return true;
            var message = current.Message ?? string.Empty;
            if (message.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("TLS", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("certificate", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool ContainsDns(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is SocketException socket &&
                socket.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData or
                    SocketError.TryAgain or SocketError.NoRecovery)
                return true;
        }
        return false;
    }

    public static bool ContainsConnectionRefused(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is SocketException socket && socket.SocketErrorCode == SocketError.ConnectionRefused)
                return true;
            var message = current.Message ?? string.Empty;
            if (message.Contains("refused", StringComparison.OrdinalIgnoreCase) &&
                message.Contains("connection", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Actionable message for a network/transport exception, or null when the
    /// exception is not a recognizable transport failure.
    /// </summary>
    public static string? Describe(Exception ex)
    {
        if (ContainsTls(ex))
            return "The secure connection (HTTPS) could not be established: the server certificate is invalid, not trusted, or the TLS handshake failed.";
        if (ContainsDns(ex))
            return "The server hostname could not be resolved. Check the address and your network connection.";
        if (ContainsConnectionRefused(ex))
            return "The connection was refused. The server may be offline, or the port may be wrong.";
        if (ex is OperationCanceledException or TaskCanceledException or TimeoutException)
            return "The server did not respond before the timeout.";
        return null;
    }
}
