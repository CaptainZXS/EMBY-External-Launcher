#if DEV_BUILD
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Emby.ApiClient.Model;
using EmbyLauncher.Core.Demo;

namespace EmbyLauncher.App.Demo;

/// <summary>
/// Minimal in-process HTTP server that speaks the subset of the Emby API used
/// by the launcher (system info, users, views, items, home sections, artwork,
/// playback negotiation and playback reporting). It listens only on
/// 127.0.0.1 on an ephemeral port and serves generated demo data.
/// </summary>
public sealed class DemoEmbyServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = null,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly DemoCatalog _catalog;
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<string, byte[]> _artworkCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _videoPath;
    private Lazy<byte[]>? _videoBytes;
    private Task? _acceptLoop;

    public string BaseUrl { get; }
    public DemoCatalog Catalog => _catalog;

    private DemoEmbyServer(DemoCatalog catalog, string? videoPath)
    {
        _catalog = catalog;
        _videoPath = videoPath;
        if (!string.IsNullOrWhiteSpace(videoPath) && File.Exists(videoPath))
            _videoBytes = new Lazy<byte[]>(() => File.ReadAllBytes(videoPath!));
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        BaseUrl = $"http://127.0.0.1:{port}";
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public static DemoEmbyServer Start(DemoCatalog catalog, string? videoPath = null) =>
        new(catalog, videoPath);

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                using var stream = client.GetStream();
                var request = await ReadRequestAsync(stream, ct).ConfigureAwait(false);
                if (request is null) return;
                await RespondAsync(stream, request.Value, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                App.Logger?.Debug("Demo", "Demo server request failed: " + ex.Message);
            }
        }
    }

    private readonly record struct HttpRequest(string Method, string Path, Dictionary<string, string> Query,
        Dictionary<string, string> Headers, byte[] Body);

    private static async Task<HttpRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new List<byte>(1024);
        var chunk = new byte[4096];
        var headerEnd = -1;
        while (headerEnd < 0)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read <= 0) return null;
            for (var i = 0; i < read; i++) buffer.Add(chunk[i]);
            headerEnd = FindHeaderEnd(buffer);
            if (buffer.Count > 64 * 1024) return null;
        }

        var headerText = Encoding.ASCII.GetString(buffer.GetRange(0, headerEnd).ToArray());
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) return null;
        var first = lines[0].Split(' ');
        if (first.Length < 2) return null;
        var method = first[0].ToUpperInvariant();
        var rawTarget = first[1];
        var qIndex = rawTarget.IndexOf('?');
        var rawPath = qIndex >= 0 ? rawTarget[..qIndex] : rawTarget;
        var rawQuery = qIndex >= 0 ? rawTarget[(qIndex + 1)..] : string.Empty;

        Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        var bodyStart = headerEnd + 4;
        var bodyLength = 0;
        if (headers.TryGetValue("Content-Length", out var lengthText))
            int.TryParse(lengthText, out bodyLength);
        var body = new byte[bodyLength];
        var already = Math.Min(bodyLength, Math.Max(0, buffer.Count - bodyStart));
        if (already > 0) buffer.CopyTo(bodyStart, body, 0, already);
        var offset = already;
        while (offset < bodyLength)
        {
            var read = await stream.ReadAsync(body.AsMemory(offset, bodyLength - offset), ct).ConfigureAwait(false);
            if (read <= 0) break;
            offset += read;
        }

        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = eq >= 0 ? pair[..eq] : pair;
            var value = eq >= 0 ? pair[(eq + 1)..] : string.Empty;
            query[Uri.UnescapeDataString(key.Replace('+', ' '))] = Uri.UnescapeDataString(value.Replace('+', ' '));
        }

        return new HttpRequest(method, Uri.UnescapeDataString(rawPath), query, headers, body);
    }

    private static int FindHeaderEnd(List<byte> buffer)
    {
        for (var i = 0; i + 3 < buffer.Count; i++)
        {
            if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                return i;
        }
        return -1;
    }

    private sealed class RouteState
    {
        public string ContentType { get; set; } = "application/json; charset=utf-8";
        public int Status { get; set; } = 200;
        public string? ContentRange { get; set; }
        public long Length { get; set; }
    }

    private async Task RespondAsync(NetworkStream stream, HttpRequest request, CancellationToken ct)
    {
        var path = request.Path.TrimEnd('/');
        if (path.Length == 0) path = "/";

        byte[] body;
        var state = new RouteState();
        var isHead = request.Method == "HEAD";
        var method = isHead ? "GET" : request.Method;

        try
        {
            body = Route(method, path, request.Query, request.Headers, state) ?? Array.Empty<byte>();
        }
        catch (Exception ex)
        {
            state.Status = 500;
            state.ContentType = "application/json; charset=utf-8";
            body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { Error = ex.Message }, JsonOptions));
            state.ContentRange = null;
            state.Length = body.Length;
        }

        if (state.Status == 204)
        {
            body = Array.Empty<byte>();
            state.ContentType = string.Empty;
        }

        var reason = state.Status switch
        {
            200 => "OK", 204 => "No Content", 206 => "Partial Content", 400 => "Bad Request",
            404 => "Not Found", 500 => "Internal Server Error", _ => "OK"
        };
        var header = new StringBuilder();
        header.Append($"HTTP/1.1 {state.Status} {reason}\r\n");
        if (state.ContentType.Length > 0) header.Append($"Content-Type: {state.ContentType}\r\n");
        header.Append($"Content-Length: {body.Length}\r\n");
        header.Append("Connection: close\r\n");
        header.Append("Cache-Control: no-store\r\n");
        if (path.Contains("/Images/", StringComparison.OrdinalIgnoreCase)) header.Append("Cache-Control: max-age=3600\r\n");
        if (path.Contains("/stream", StringComparison.OrdinalIgnoreCase) || state.ContentRange is not null)
            header.Append("Accept-Ranges: bytes\r\n");
        if (state.ContentRange is not null)
            header.Append($"Content-Range: {state.ContentRange}\r\n");
        header.Append("\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(header.ToString());
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (!isHead && body.Length > 0)
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private byte[]? Route(string method, string path, Dictionary<string, string> query,
        Dictionary<string, string> headers, RouteState state)
    {
        byte[] Json(object value)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, JsonOptions));
            state.Length = bytes.Length;
            return bytes;
        }

        byte[] NotFound()
        {
            state.Status = 404;
            return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { Error = "Not found" }, JsonOptions));
        }

        // ---------------- system
        if (method == "GET" && path.Equals("/System/Info/Public", StringComparison.OrdinalIgnoreCase))
            return Json(_catalog.PublicInfo);
        if (method == "GET" && path.Equals("/System/Info", StringComparison.OrdinalIgnoreCase))
            return Json(_catalog.ServerInfo);
        if (method == "GET" && path.Equals("/System/Ping", StringComparison.OrdinalIgnoreCase))
        {
            state.ContentType = "text/plain";
            return Encoding.UTF8.GetBytes("Emby Server is up and running!");
        }

        // ---------------- users
        if (method == "GET" && path.Equals("/Users/Query", StringComparison.OrdinalIgnoreCase))
            return Json(new QueryResultUserDto
            {
                Items = new List<UserDto> { _catalog.User },
                TotalRecordCount = 1
            });
        if (method == "GET" && path.Equals("/Users/Public", StringComparison.OrdinalIgnoreCase))
            return Json(new List<UserDto> { _catalog.User });
        if (method == "GET" && path.StartsWith("/Users/", StringComparison.OrdinalIgnoreCase))
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 2)
                return Json(_catalog.User);

            if (segments.Length >= 3)
            {
                var userId = segments[1];
                var rest = segments[2..];

                // /Users/{id}/Views
                if (method == "GET" && rest.Length == 1 && rest[0].Equals("Views", StringComparison.OrdinalIgnoreCase))
                {
                    var libraries = _catalog.Libraries;
                    return Json(new QueryResultBaseItemDto
                    {
                        Items = libraries.ToList(),
                        TotalRecordCount = libraries.Count
                    });
                }

                // /Users/{id}/HomeSections
                if (method == "GET" && rest.Length == 1 && rest[0].Equals("HomeSections", StringComparison.OrdinalIgnoreCase))
                    return Json(_catalog.GetHomeSections());

                // /Users/{id}/Sections/{sectionId}/Items
                if (method == "GET" && rest.Length == 3 && rest[0].Equals("Sections", StringComparison.OrdinalIgnoreCase) &&
                    rest[2].Equals("Items", StringComparison.OrdinalIgnoreCase))
                {
                    var limit = ParseInt(query, "Limit", 24);
                    return Json(_catalog.GetSectionItems(rest[1], limit));
                }

                // /Users/{id}/Items/Latest
                if (method == "GET" && rest.Length == 2 && rest[0].Equals("Items", StringComparison.OrdinalIgnoreCase) &&
                    rest[1].Equals("Latest", StringComparison.OrdinalIgnoreCase))
                {
                    var limit = ParseInt(query, "Limit", 20);
                    return Json(_catalog.GetLatestItems(limit));
                }

                // /Users/{id}/Items/Resume
                if (method == "GET" && rest.Length == 2 && rest[0].Equals("Items", StringComparison.OrdinalIgnoreCase) &&
                    rest[1].Equals("Resume", StringComparison.OrdinalIgnoreCase))
                {
                    var limit = ParseInt(query, "Limit", 20);
                    var start = ParseInt(query, "StartIndex", 0);
                    return Json(_catalog.GetResumeItems(start, limit));
                }

                // /Users/{id}/Items
                if (method == "GET" && rest.Length == 1 && rest[0].Equals("Items", StringComparison.OrdinalIgnoreCase))
                    return Json(_catalog.Query(ParseQuery(query)));

                // /Users/{id}/Items/{itemId}
                if (method == "GET" && rest.Length == 2 && rest[0].Equals("Items", StringComparison.OrdinalIgnoreCase))
                {
                    var full = _catalog.GetFullItem(rest[1]);
                    return full is null ? NotFound() : Json(full);
                }

                // /Users/{id}/Items/{itemId}/... subresources (intros, trailers, etc.)
                if (rest.Length >= 3 && rest[0].Equals("Items", StringComparison.OrdinalIgnoreCase))
                {
                    if (rest[2].Equals("Intros", StringComparison.OrdinalIgnoreCase) ||
                        rest[2].Equals("LocalTrailers", StringComparison.OrdinalIgnoreCase) ||
                        rest[2].Equals("SpecialFeatures", StringComparison.OrdinalIgnoreCase))
                        return Json(new QueryResultBaseItemDto { Items = new List<BaseItemDto>(), TotalRecordCount = 0 });
                }

                // /Users/{id}/FavoriteItems/{itemId}
                if (rest.Length == 2 && rest[0].Equals("FavoriteItems", StringComparison.OrdinalIgnoreCase))
                {
                    BaseItemDto? item;
                    lock (_sync)
                    {
                        var favorite = method == "POST";
                        _catalog.SetFavorite(rest[1], favorite);
                        item = _catalog.GetItem(rest[1]);
                    }
                    return item is null ? NotFound() : Json(UserDataOf(item));
                }

                // /Users/{id}/PlayedItems/{itemId}
                if (rest.Length == 2 && rest[0].Equals("PlayedItems", StringComparison.OrdinalIgnoreCase))
                {
                    BaseItemDto? item;
                    lock (_sync)
                    {
                        var played = method == "POST";
                        _catalog.SetPlayed(rest[1], played);
                        item = _catalog.GetItem(rest[1]);
                    }
                    return item is null ? NotFound() : Json(UserDataOf(item));
                }

                // /Users/{uid}/PlayingItems/... (playback reporting)
                if (rest.Length >= 2 && rest[0].Equals("PlayingItems", StringComparison.OrdinalIgnoreCase))
                {
                    state.Status = 204;
                    return null;
                }
            }
        }

        // ---------------- playback info + reports
        if (method == "POST" && path.StartsWith("/Items/", StringComparison.OrdinalIgnoreCase) &&
            path.EndsWith("/PlaybackInfo", StringComparison.OrdinalIgnoreCase))
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var itemId = segments.Length >= 2 ? segments[1] : string.Empty;
            BaseItemDto? item;
            lock (_sync) { item = _catalog.GetItem(itemId); }
            if (item is null) return NotFound();
            var source = _catalog.BuildMediaSource(item);
            return Json(new PlaybackInfoResponse
            {
                MediaSources = new List<MediaSourceInfo> { source },
                PlaySessionId = "demo-" + Guid.NewGuid().ToString("N")[..12]
            });
        }

        if (path.StartsWith("/Sessions/Playing", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/Sessions/Capabilities", StringComparison.OrdinalIgnoreCase))
        {
            state.Status = 204;
            return null;
        }

        // ---------------- shows / next up
        if (method == "GET" && path.Equals("/Shows/NextUp", StringComparison.OrdinalIgnoreCase))
            return Json(_catalog.GetNextUp(ParseInt(query, "Limit", 20)));

        // ---------------- artwork
        if (method == "GET" && path.StartsWith("/Items/", StringComparison.OrdinalIgnoreCase) &&
            path.Contains("/Images/", StringComparison.OrdinalIgnoreCase))
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            // Items/{id}/Images/{type}[/{index}]
            if (segments.Length >= 4 &&
                segments[0].Equals("Items", StringComparison.OrdinalIgnoreCase) &&
                segments[2].Equals("Images", StringComparison.OrdinalIgnoreCase))
            {
                var itemId = segments[1];
                var imageType = segments[3];
                BaseItemDto? item;
                lock (_sync) { item = _catalog.GetItem(itemId); }
                if (item is null) return NotFound();
                var bytes = GetArtwork(item, imageType, ParseInt(query, "MaxWidth", 0));
                state.ContentType = "image/png";
                state.Status = 200;
                state.Length = bytes.Length;
                return bytes;
            }
        }

        // ---------------- media stream (local generated demo clip)
        if (method == "GET" && (path.StartsWith("/Videos/", StringComparison.OrdinalIgnoreCase) ||
                                path.StartsWith("/Audio/", StringComparison.OrdinalIgnoreCase)) &&
            path.Contains("/stream", StringComparison.OrdinalIgnoreCase))
        {
            if (_videoBytes is null) return NotFound();
            var all = _videoBytes.Value;
            state.ContentType = path.StartsWith("/Audio/", StringComparison.OrdinalIgnoreCase) ? "audio/mpeg" : "video/mp4";
            state.Length = all.Length;
            if (headers.TryGetValue("Range", out var rangeHeader) && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            {
                var spec = rangeHeader[6..].Split('-');
                var start = long.TryParse(spec.ElementAtOrDefault(0), out var s) ? s : 0;
                var end = spec.Length > 1 && long.TryParse(spec[1], out var e) ? e : all.Length - 1;
                start = Math.Clamp(start, 0, Math.Max(0, all.Length - 1));
                end = Math.Clamp(end, start, all.Length - 1);
                var length = (int)(end - start + 1);
                var slice = new byte[length];
                Array.Copy(all, start, slice, 0, length);
                state.Status = 206;
                state.ContentRange = $"bytes {start}-{end}/{all.Length}";
                return slice;
            }
            return all;
        }

        return NotFound();
    }

    private static UserItemDataDto UserDataOf(BaseItemDto item) => item.UserData ?? new UserItemDataDto
    {
        ItemId = item.Id, Key = item.Id, ServerId = item.ServerId
    };

    private static int ParseInt(Dictionary<string, string> query, string key, int fallback) =>
        query.TryGetValue(key, out var raw) && int.TryParse(raw, out var value) ? value : fallback;

    private static string? Get(Dictionary<string, string> query, string key) =>
        query.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    private static DemoItemQuery ParseQuery(Dictionary<string, string> query)
    {
        var result = new DemoItemQuery
        {
            ParentId = Get(query, "ParentId"),
            StartIndex = query.ContainsKey("StartIndex") ? ParseInt(query, "StartIndex", 0) : null,
            Limit = query.ContainsKey("Limit") ? ParseInt(query, "Limit", 0) : null,
            SortBy = Get(query, "SortBy"),
            SortOrder = Get(query, "SortOrder"),
            SearchTerm = Get(query, "SearchTerm"),
            Genres = Get(query, "Genres"),
            Years = Get(query, "Years"),
            Ids = Get(query, "Ids"),
            Filters = Get(query, "Filters")
        };
        if (query.TryGetValue("Recursive", out var recursive))
            result.Recursive = string.Equals(recursive, "true", StringComparison.OrdinalIgnoreCase);
        if (query.TryGetValue("IsPlayed", out var played))
            result.IsPlayed = string.Equals(played, "true", StringComparison.OrdinalIgnoreCase);
        if (query.TryGetValue("IsFavorite", out var favorite))
            result.IsFavorite = string.Equals(favorite, "true", StringComparison.OrdinalIgnoreCase);
        AddList(query, "IncludeItemTypes", result.Types);
        AddList(query, "ExcludeItemTypes", result.ExcludeTypes);
        AddList(query, "MediaTypes", result.MediaTypes);
        return result;
    }

    private static void AddList(Dictionary<string, string> query, string key, List<string> target)
    {
        if (!query.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw)) return;
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            target.Add(part);
    }

    // ------------------------------------------------------------- artwork

    private byte[] GetArtwork(BaseItemDto item, string imageType, int maxWidth)
    {
        var kind = imageType.ToLowerInvariant() switch
        {
            "backdrop" => "Backdrop",
            "thumb" => "Thumb",
            _ => item.Type switch
            {
                "Episode" => "Episode",
                "MusicAlbum" or "MusicArtist" or "Audio" => "Square",
                _ => "Primary"
            }
        };
        var cacheKey = (item.Id ?? "item") + "|" + kind;
        return _artworkCache.GetOrAdd(cacheKey, _ =>
        {
            var title = item.Name ?? "Untitled";
            var subtitle = BuildSubtitle(item);
            return DemoArtworkGenerator.Render(item.Id ?? "item", title, subtitle, kind);
        });
    }

    private static string BuildSubtitle(BaseItemDto item)
    {
        var type = item.Type ?? string.Empty;
        if (type == "Episode")
        {
            var code = item.ParentIndexNumber.HasValue && item.IndexNumber.HasValue
                ? $"S{item.ParentIndexNumber:00}E{item.IndexNumber:00}"
                : string.Empty;
            return string.Join(" Â· ", new[] { code, item.SeriesName }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        if (type == "Series")
            return string.Join(" Â· ", new[] { "TV SERIES", item.ProductionYear?.ToString() }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (type == "Season")
            return string.Join(" Â· ", new[] { "SEASON", item.SeriesName }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (type == "BoxSet")
            return $"COLLECTION Â· {item.ChildCount ?? 0} TITLES";
        if (type == "CollectionFolder")
            return $"LIBRARY Â· {item.ChildCount ?? 0} ITEMS";
        if (type is "Folder" or "UserView")
            return $"FOLDER Â· {item.ChildCount ?? 0} ITEMS";
        if (type is "MusicAlbum" or "Audio")
            return string.Join(" Â· ", new[] { item.AlbumArtist, item.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (item.MediaType == "Audio")
            return string.Join(" Â· ", new[] { item.AlbumArtist, item.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var genres = item.Genres?.FirstOrDefault();
        return string.Join(" Â· ", new[]
        {
            item.ProductionYear?.ToString(),
            genres
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        try { _cts.Dispose(); } catch { }
    }
}
#endif
