using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

public sealed class WsCommandEventArgs : EventArgs
{
    public string MessageType { get; set; } = string.Empty;
    public JsonElement Data { get; set; }
}

/// <summary>
/// Emby WebSocket client: receives remote-control commands and server events,
/// reconnects automatically, and offers SendAsync for check-ins if desired.
/// Auth is carried in the ws URL (api_key + deviceId) per Emby's docs.
/// </summary>
public sealed class WebSocketManager : IDisposable
{
    private readonly EmbyApiClient _api;
    private readonly AppLogger _logger;
    private readonly string _deviceId;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private ClientWebSocket? _socket;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private int _reconnectSeconds = 10;

    public event EventHandler<WsCommandEventArgs>? CommandReceived;
    public event EventHandler<string>? StatusChanged;

    /// <summary>Raised when the server rejects the session (remote logout / revoked token).</summary>
    public event EventHandler<string>? AccessDenied;

    public bool IsConnected { get; private set; }
    public string Status { get; private set; } = "Disconnected";

    public WebSocketManager(EmbyApiClient api, AppLogger logger, string deviceId)
    {
        _api = api;
        _logger = logger;
        _deviceId = deviceId;
    }

    public int ReconnectIntervalSeconds
    {
        get => _reconnectSeconds;
        set => _reconnectSeconds = Math.Max(1, value);
    }

    public string BuildUrl()
    {
        var wsBase = _api.BaseUrl
            .Replace("http://", "ws://", StringComparison.OrdinalIgnoreCase)
            .Replace("https://", "wss://", StringComparison.OrdinalIgnoreCase)
            .TrimEnd('/');
        return wsBase + "/embywebsocket?api_key=" + Uri.EscapeDataString(_api.Token ?? string.Empty)
               + "&deviceId=" + Uri.EscapeDataString(_deviceId);
    }

    public void Start()
    {
        if (_loop is not null && !_loop.IsCompleted) return;
        _cts = new CancellationTokenSource();
        _loop = RunAsync(_cts.Token);
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
        _socket?.Dispose();
        _socket = null;
        SetStatus("Disconnected");
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ConnectAndReceiveAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (IsUnauthorized(ex))
            {
                const string message = "The server rejected the session (401). Sign in again.";
                _logger.Warning("WebSocket", message);
                SetStatus("Access denied");
                AccessDenied?.Invoke(this, message);
                return;
            }
            catch (Exception ex)
            {
                _logger.Warning("WebSocket", $"Connection error: {ex.Message}");
                SetStatus("Reconnecting");
            }
            finally
            {
                _socket?.Dispose();
                _socket = null;
                IsConnected = false;
            }
            SetStatus("Disconnected");

            if (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(_reconnectSeconds), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task ConnectAndReceiveAsync(CancellationToken ct)
    {
        var ws = new ClientWebSocket();
        _socket = ws;
        var url = BuildUrl();
        _logger.Info("WebSocket", "Connecting to " + HideToken(url));
        await ws.ConnectAsync(new Uri(url), ct).ConfigureAwait(false);
        IsConnected = true;
        SetStatus("Connected");

        var buffer = new byte[64 * 1024];
        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", ct).ConfigureAwait(false);
                    return;
                }
                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            var text = Encoding.UTF8.GetString(message.ToArray());
            if (!string.IsNullOrWhiteSpace(text)) HandleMessage(text);
        }
    }

    private void HandleMessage(string text)
    {
        try
        {
            var message = JsonSerializer.Deserialize<WebSocketMessage>(text);
            if (message?.MessageType is null) return;
            _logger.Debug("WebSocket", $"Message: {message.MessageType}");
            CommandReceived?.Invoke(this, new WsCommandEventArgs
            {
                MessageType = message.MessageType,
                Data = message.Data
            });
        }
        catch (Exception ex)
        {
            _logger.Warning("WebSocket", $"Could not parse message: {ex.Message}");
        }
    }

    public async Task SendAsync(string messageType, object data, CancellationToken ct = default)
    {
        var socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open) return;

        var payload = JsonSerializer.Serialize(new { MessageType = messageType, Data = data });
        var bytes = Encoding.UTF8.GetBytes(payload);
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private void SetStatus(string status)
    {
        if (Status == status && IsConnected == (status == "Connected")) return;
        Status = status;
        if (status == "Disconnected") IsConnected = false;
        StatusChanged?.Invoke(this, status);
    }

    private static string HideToken(string url)
    {
        var index = url.IndexOf("api_key=", StringComparison.OrdinalIgnoreCase);
        if (index < 0) return url;
        var amp = url.IndexOf('&', index);
        return amp < 0 ? url[..index] + "api_key=<redacted>" : url[..index] + "api_key=<redacted>" + url[amp..];
    }

    private static bool IsUnauthorized(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is System.Net.Http.HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized })
                return true;
            if (current is WebSocketException ws &&
                (ws.Message.Contains("401", StringComparison.Ordinal) ||
                 ws.Message.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
