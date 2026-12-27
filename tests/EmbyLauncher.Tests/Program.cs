using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EmbyLauncher.App.Services.Remote;
using EmbyLauncher.App.Services;
using EmbyLauncher.App.Services.Internal;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Players;
using EmbyLauncher.Core.Remote;
using EmbyLauncher.Core.Services;
using Emby.ApiClient.Model;
using Emby.ApiClient.Client.Authentication;
using RestSharp;

// Functional checks for the context-menu system. No UI window is created; the
// tests exercise the real menu-building code and the secret-free clipboard
// payload helpers used by every copy action. WPF controls require STA, so the
// whole suite runs on an STA thread.

var exitCode = 0;
var staThread = new Thread(() => exitCode = RunAll());
staThread.SetApartmentState(ApartmentState.STA);
staThread.Start();
staThread.Join();
Environment.ExitCode = exitCode;

int RunAll()
{
var passed = 0;
var failures = new List<string>();

void Check(string name, bool condition, string? detail = null)
{
    if (condition)
    {
        passed++;
        Console.WriteLine($"PASS  {name}");
    }
    else
    {
        failures.Add(name);
        Console.WriteLine($"FAIL  {name}{(detail is null ? string.Empty : " — " + detail)}");
    }
}

static List<object> Items(ContextMenuKind kind, object? dataContext = null, string? text = null)
{
    var element = new TextBlock { DataContext = dataContext };
    if (text is not null) element.Text = text;
    return ContextMenuBehavior.BuildItems(kind, element);
}

static MenuItem? Find(List<object> items, string header) =>
    items.OfType<MenuItem>().FirstOrDefault(m => m.Header?.ToString() == header);

static bool CanCopy(MenuItem? item) => item?.Command?.CanExecute(null) == true;

static bool WaitUntil(Func<bool> condition, int timeoutMs = 4000)
{
    var deadline = Environment.TickCount64 + timeoutMs;
    while (Environment.TickCount64 < deadline)
    {
        if (condition()) return true;
        Thread.Sleep(50);
    }
    return condition();
}

static List<string> Headers(List<object> items) =>
    items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? string.Empty).ToList();

// Isolated WPF check: integrated server setup/dashboard views must lay out with
// the application theme, and the engine assembly must not contain any Window.
if (Environment.GetEnvironmentVariable("EMBY_TEST_SERVER_WINDOW") == "1")
{
    var wpf = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
    wpf.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
    {
        Source = new Uri("pack://application:,,,/EmbyLauncher.App;component/Themes/DarkTheme.xaml")
    });
    try
    {
        var setup = new EmbyLauncher.App.Views.ServerSetupView();
        var dashboard = new EmbyLauncher.App.Views.ServerDashboardView();
        foreach (var view in new System.Windows.Controls.UserControl[] { setup, dashboard })
        {
            view.Measure(new System.Windows.Size(1200, 820));
            view.Arrange(new System.Windows.Rect(0, 0, 1200, 820));
            view.UpdateLayout();
        }
        var hasWindow = typeof(EmbyLauncher.Server.ServerManager).Assembly
            .GetTypes().Any(t => typeof(System.Windows.Window).IsAssignableFrom(t));
        if (hasWindow) throw new InvalidOperationException("Server engine assembly still defines a WPF Window.");
        Console.WriteLine("PASS  Integrated server pages lay out with app theme; engine has no Window");
        return 0;
    }
    catch (Exception ex)
    {
        Console.WriteLine("FAIL  Integrated server pages: " + ex);
        return 1;
    }
}

// Interactive live server harness for browser/client verification.
if (Environment.GetEnvironmentVariable("EMBY_TEST_SERVER_LIVE") == "1")
{
    EmbyLauncher.Tests.ServerAcceptanceTests.StartInteractiveLiveServer();
    return 0;
}

// Isolated harness for real end-to-end standalone server acceptance checks.
if (Environment.GetEnvironmentVariable("EMBY_TEST_SERVER_ONLY") == "1")
{
    Console.WriteLine("== Standalone server acceptance verification ==");
    EmbyLauncher.Tests.ServerAcceptanceTests.Run((name, ok, detail) => Check(name, ok, detail));
    Console.WriteLine();
    Console.WriteLine($"RESULT: {passed} passed, {failures.Count} failed");
    if (failures.Count > 0) Console.WriteLine("Failures: " + string.Join("; ", failures));
    return failures.Count > 0 ? 1 : 0;
}

// Isolated harness for repeated storage-manager verification passes without
// depending on unrelated remote-network tests.
if (Environment.GetEnvironmentVariable("EMBY_TEST_STORAGE_ONLY") == "1")
{
    Console.WriteLine("== Storage manager isolated verification ==");
    EmbyLauncher.Tests.StorageFeatureTests.Run(Check);
    Console.WriteLine();
    Console.WriteLine($"RESULT: {passed} passed, {failures.Count} failed");
    if (failures.Count > 0) Console.WriteLine("Failures: " + string.Join("; ", failures));
    return failures.Count > 0 ? 1 : 0;
}

// Isolated harness for schema/preference persistence regression checks.
if (Environment.GetEnvironmentVariable("EMBY_TEST_PERSISTENCE_ONLY") == "1")
{
    Console.WriteLine("== Persistence isolated verification ==");
    PersistenceRegressionTests.Run(Check);
    PlaybackSyncTests.Run(Check);
    Console.WriteLine();
    Console.WriteLine($"RESULT: {passed} passed, {failures.Count} failed");
    if (failures.Count > 0) Console.WriteLine("Failures: " + string.Join("; ", failures));
    return failures.Count > 0 ? 1 : 0;
}

// Isolated harness for playback navigation, ordering, Timeline Sync and
// library preference checks (safe to run repeatedly without UI or network).
if (Environment.GetEnvironmentVariable("EMBY_TEST_PLAYBACK_NAV_ONLY") == "1")
{
    Console.WriteLine("== Playback navigation & ordering isolated verification ==");
    EmbyLauncher.Tests.PlaybackNavigationTests.Run(Check);
    Console.WriteLine();
    Console.WriteLine($"RESULT: {passed} passed, {failures.Count} failed");
    if (failures.Count > 0) Console.WriteLine("Failures: " + string.Join("; ", failures));
    return failures.Count > 0 ? 1 : 0;
}

static (int Status, string Body, Dictionary<string, string> Headers) RemoteHttp(int port, string method,
    string path, string? json = null, Dictionary<string, string>? headers = null)
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    using var request = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{port}{path}");
    if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
    if (headers is not null)
    {
        foreach (var pair in headers)
            if (!pair.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
    }
    using var response = client.Send(request);
    var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
    var responseHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var h in response.Headers) responseHeaders[h.Key] = string.Join(",", h.Value);
    foreach (var h in response.Content.Headers) responseHeaders[h.Key] = string.Join(",", h.Value);
    return ((int)response.StatusCode, body, responseHeaders);
}

static string WsReceiveJson(ClientWebSocket socket)
{
    var buffer = new byte[8192];
    using var ms = new MemoryStream();
    WebSocketReceiveResult result;
    do
    {
        result = socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None)
            .GetAwaiter().GetResult();
        if (result.MessageType == WebSocketMessageType.Close) return string.Empty;
        ms.Write(buffer, 0, result.Count);
    } while (!result.EndOfMessage);
    return Encoding.UTF8.GetString(ms.ToArray());
}

static void WsSendJson(ClientWebSocket socket, string json) =>
    socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None)
        .GetAwaiter().GetResult();

static string WsReceiveMatching(ClientWebSocket socket, string type, string? id = null)
{
    for (var i = 0; i < 24; i++)
    {
        var raw = WsReceiveJson(socket);
        if (string.IsNullOrEmpty(raw)) return raw;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.TryGetProperty("type", out var typeEl) && typeEl.GetString() == type)
            {
                if (id is null || (root.TryGetProperty("id", out var idEl) && idEl.GetString() == id))
                    return raw;
            }
        }
        catch { /* ignore non-JSON messages */ }
    }
    return string.Empty;
}

// Reserve an ephemeral port, then release it so a connection attempt to it
// fails immediately (used to simulate an unreachable server / wrong port).
static int FreePort()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
}

Console.WriteLine("== Copy payloads (Core) ==");

Check("Address normalizes bare host:port",
    CopyPayload.Address("192.168.1.10:8096") == "http://192.168.1.10:8096");
Check("Host parsed from URL",
    CopyPayload.Host("https://media.example.com:8920/emby") == "media.example.com");
Check("Port parsed from URL",
    CopyPayload.Port("https://media.example.com:8920/emby") == "8920");
Check("Invalid host returns null", CopyPayload.Host("not a url") is null);
Check("Invalid port returns null", CopyPayload.Port("not a url") is null);

var profile = new ServerProfile
{
    Id = "profile-1",
    Name = "Home server",
    Url = "https://media.example.com:8920/emby",
    Username = "alice",
    UserId = "user-123",
    DeviceId = "device-abc"
};
var summary = CopyPayload.ConnectionSummary(profile, "server-999", "EmbyBox", "alice");
Check("Connection summary includes identity fields",
    summary.Contains("Home server") && summary.Contains("media.example.com") &&
    summary.Contains("8920") && summary.Contains("alice") && summary.Contains("user-123") &&
    summary.Contains("server-999"));
// "UserPassword" is a method name, not a secret: assert that no credential
// field or secret value can appear in the summary.
Check("Connection summary excludes credential fields and values",
    !summary.Contains("api_key", StringComparison.OrdinalIgnoreCase) &&
    !summary.Contains("X-Emby-Token", StringComparison.OrdinalIgnoreCase) &&
    !summary.Contains("AccessToken", StringComparison.OrdinalIgnoreCase) &&
    !summary.Contains("supersecret", StringComparison.OrdinalIgnoreCase),
    summary);

var item = new BaseItemDto
{
    Id = "item-42",
    Name = "Movie Title",
    Type = "Movie",
    ProductionYear = 2024,
    Path = "/media/movies/Movie Title.mkv",
    Genres = new List<string> { "Action", "Drama" },
    MediaSources = new List<MediaSourceInfo>
    {
        new()
        {
            Id = "source-7",
            Path = "/mnt/nas/movies/Movie Title.mkv",
            Container = "mkv",
            Size = 2L * 1024 * 1024 * 1024,
            MediaStreams = new List<MediaStream>
            {
                new() { Index = 0, Type = MediaStreamType.Video, Codec = "h264", Width = 1920, Height = 1080 },
                new() { Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Channels = 6, Language = "eng" }
            }
        }
    }
};
var mediaInfo = CopyPayload.MediaInfo(item);
Check("Media info contains title, id, path and streams",
    mediaInfo.Contains("Movie Title") && mediaInfo.Contains("item-42") &&
    mediaInfo.Contains("/mnt/nas/movies/Movie Title.mkv") && mediaInfo.Contains("h264") &&
    mediaInfo.Contains("aac"));
Check("Media info excludes credentials",
    !mediaInfo.Contains("api_key", StringComparison.OrdinalIgnoreCase) &&
    !mediaInfo.Contains("token", StringComparison.OrdinalIgnoreCase));
Check("File path prefers media source path",
    CopyPayload.FilePath(item) == "/mnt/nas/movies/Movie Title.mkv");
Check("File path falls back to item path",
    CopyPayload.FilePath(new BaseItemDto { Path = "/only/path.mkv" }) == "/only/path.mkv");
Check("Missing file path is empty",
    CopyPayload.FilePath(new BaseItemDto()) == string.Empty);

var safeUrl = CopyPayload.SafeMediaUrl("http://192.168.1.10:8096/emby", "item 42", "source-7");
Check("Media URL points at the direct-stream endpoint",
    safeUrl == "http://192.168.1.10:8096/emby/Items/item%2042/file?MediaSourceId=source-7", safeUrl);
Check("Media URL never contains a token",
    !safeUrl.Contains("api_key", StringComparison.OrdinalIgnoreCase) &&
    !safeUrl.Contains("token", StringComparison.OrdinalIgnoreCase));
Check("Media URL is empty without an item id",
    CopyPayload.SafeMediaUrl("http://host:8096", null) == string.Empty);

Console.WriteLine();
Console.WriteLine("== Official Emby client ==");

Check("Bare host normalizes to http",
    EmbyApiClient.NormalizeUrl("192.168.1.10:8096") == "http://192.168.1.10:8096");
Check("Trailing slash is removed",
    EmbyApiClient.NormalizeUrl("https://media.example.com:8920/emby/") == "https://media.example.com:8920/emby");
Check("Valid server URL is accepted",
    EmbyApiClient.TryValidateUrl("https://media.example.com:8920/emby", out var normalizedUrl, out _) &&
    normalizedUrl == "https://media.example.com:8920/emby");
Check("Non-HTTP scheme is rejected",
    !EmbyApiClient.TryValidateUrl("ftp://media.example.com", out _, out _));
Check("Credentials in the URL are rejected",
    !EmbyApiClient.TryValidateUrl("http://user:secret@media.example.com:8096", out _, out _));

var authInfo = new EmbyAuthInfo("user-1", "test-client", "test-device", "device-1", "1.0");
var authHeader = authInfo.ToString("token-1");
Check("Official auth header carries client identity",
    authHeader.Contains("UserId=\"user-1\"") && authHeader.Contains("Client=\"test-client\"") &&
    authHeader.Contains("Device=\"test-device\"") && authHeader.Contains("DeviceId=\"device-1\""));

using (var rest = new RestClient(new RestClientOptions("http://media.example.com:8096/emby")))
{
    var built = rest.BuildUri(new RestRequest("/System/Info/Public"));
    Check("Server path prefix is preserved by the official client",
        built.AbsoluteUri == "http://media.example.com:8096/emby/System/Info/Public", built.AbsoluteUri);
}

var testLogDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "logs");
var testLogger = new AppLogger(testLogDir);
// 127.0.0.1 avoids intermittent IPv6 "localhost" resolution delays on Windows.
var testUrl = Environment.GetEnvironmentVariable("EMBY_TEST_URL") ?? "http://127.0.0.1:8096";
var serverReachable = false;
try
{
    using var probeHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    serverReachable = probeHttp.GetAsync(testUrl.TrimEnd('/') + "/System/Info/Public")
        .GetAwaiter().GetResult().IsSuccessStatusCode;
}
catch { /* treated as unreachable */ }

if (serverReachable)
{
    using var api = new EmbyApiClient(testUrl, "tests-device", testLogger, 8);
    var connection = api.TestConnectionAsync().GetAwaiter().GetResult();
    Check("Official client retrieves public server info",
        connection.Success && !string.IsNullOrWhiteSpace(connection.Info?.ServerName), connection.Error);

    // Opt-in: exercise the real data pipeline with the credential the desktop
    // app has already stored on this machine (DPAPI, same user). Nothing
    // secret is printed; only counts and names are shown.
    if (Environment.GetEnvironmentVariable("EMBY_TEST_SAVED_PROFILE") == "1")
    {
        Console.WriteLine();
        Console.WriteLine("== Live data pipeline (saved desktop profile) ==");
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Emby External Launcher");
        var pipelineLogDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "saved-profile");
        var pipelineLogger = new AppLogger(pipelineLogDir);
        var pipelineSettings = new SettingsManager(pipelineLogger, appData);
        var pipelineProfile = pipelineSettings.ActiveProfile ?? pipelineSettings.Current.Profiles.FirstOrDefault();
        var pipelineBundle = pipelineProfile is null ? null : pipelineSettings.LoadCredentials(pipelineProfile.Id);
        var pipelineSecret = pipelineBundle?.ApiKey ?? pipelineBundle?.AccessToken;

        if (pipelineProfile is not null && !string.IsNullOrWhiteSpace(pipelineSecret) || pipelineBundle?.Password is not null)
        {
            var liveUrl = string.IsNullOrWhiteSpace(pipelineProfile?.Url) ? testUrl : pipelineProfile!.Url;
            using var live = new EmbyApiClient(liveUrl, "tests-device", pipelineLogger, 20);
            var pipelineAuth = pipelineProfile!.AuthMethod == AuthMethod.UserPassword &&
                               !string.IsNullOrWhiteSpace(pipelineBundle!.Password)
                ? live.AuthenticatePasswordAsync(pipelineProfile.Username ?? string.Empty, pipelineBundle.Password)
                    .GetAwaiter().GetResult()
                : pipelineBundle!.ApiKey is not null
                    ? live.AuthenticateApiKeyAsync(pipelineBundle.ApiKey, pipelineProfile.UserId).GetAwaiter().GetResult()
                    : live.AuthenticateTokenAsync(pipelineBundle.AccessToken!, pipelineProfile.UserId).GetAwaiter().GetResult();

            Check("Saved profile authenticates against the live server", pipelineAuth.Success, pipelineAuth.Error);
            if (pipelineAuth.Success)
            {
                Check("Saved profile resolves a user context",
                    !string.IsNullOrWhiteSpace(pipelineAuth.UserId),
                    $"users={pipelineAuth.AvailableUsers.Count}");

                var liveViews = live.GetUserViewsAsync().GetAwaiter().GetResult();
                Check("Live library discovery returns views",
                    liveViews?.Items is { Count: > 0 }, $"{liveViews?.Items?.Count ?? 0} views");
                if (liveViews?.Items is { Count: > 0 })
                    Console.WriteLine("      views: " + string.Join(", ",
                        liveViews.Items.Select(v => $"{v.Name} [{v.CollectionType ?? v.Type}]")));
                if (liveViews?.Items is { Count: > 0 })
                {
                    var firstView = liveViews.Items[0];
                    var viewItems = live.GetItemsAsync(new ItemQuery { ParentId = firstView.Id, Limit = 5 })
                        .GetAwaiter().GetResult();
                    Check($"Live items load for library '{firstView.Name}'", viewItems is not null,
                        $"{viewItems?.TotalRecordCount ?? 0} items");

                    var tvView = liveViews.Items.FirstOrDefault(v => v.CollectionType == "tvshows");
                    if (tvView?.Id is not null)
                    {
                        var seriesQuery = live.GetItemsAsync(new ItemQuery { ParentId = tvView.Id, Limit = 5 })
                            .GetAwaiter().GetResult();
                        var series = seriesQuery?.Items.FirstOrDefault();
                        Check("Live TV library returns series", series is not null, tvView.Name);
                        if (series?.Id is not null)
                        {
                            var seasons = live.GetSeasonsAsync(series.Id).GetAwaiter().GetResult();
                            Check($"Live seasons load for '{series.Name}'", seasons is not null,
                                $"{seasons?.Items.Count ?? 0} seasons");
                            var season = seasons?.Items.FirstOrDefault();
                            if (season?.Id is not null)
                            {
                                var episodes = live.GetEpisodesAsync(series.Id, season.Id).GetAwaiter().GetResult();
                                Check($"Live episodes load for '{season.Name}'", episodes is not null,
                                    $"{episodes?.Items.Count ?? 0} episodes");
                            }
                        }
                    }

                    var movieView = liveViews.Items.FirstOrDefault(v => v.CollectionType == "movies");
                    if (movieView?.Id is not null)
                    {
                        var movies = live.GetItemsAsync(new ItemQuery { ParentId = movieView.Id, Limit = 1 })
                            .GetAwaiter().GetResult();
                        var movie = movies?.Items.FirstOrDefault();
                        if (movie?.Id is not null)
                        {
                            var detail = live.GetItemAsync(movie.Id).GetAwaiter().GetResult();
                            Check($"Live metadata loads for '{movie.Name}'",
                                detail is not null && (detail.MediaSources?.Count > 0 || detail.RunTimeTicks is not null),
                                $"{detail?.Genres?.Count ?? 0} genres, {detail?.MediaSources?.Count ?? 0} sources");
                            var posterTag = movie.ImageTags is not null &&
                                movie.ImageTags.TryGetValue("Primary", out var primaryTag) ? primaryTag : null;
                            var posterBytes = !string.IsNullOrWhiteSpace(posterTag)
                                ? live.GetImageBytesAsync(movie.Id, "Primary", posterTag, 320, null)
                                    .GetAwaiter().GetResult()
                                : null;
                            Check("Live artwork retrieval returns real poster bytes",
                                posterBytes is { Length: > 1000 } &&
                                posterBytes[0] == 0xFF && posterBytes[1] == 0xD8,
                                posterBytes is null ? "no image bytes" : $"{posterBytes.Length} bytes");
                        }
                    }
                }

                Check("Live resume items load", live.GetResumeItemsAsync(5).GetAwaiter().GetResult() is not null);
                Check("Live recently-added items load", live.GetLatestItemsAsync(5).GetAwaiter().GetResult() is not null);
                Check("Live favorites load", live.GetFavoritesAsync(5).GetAwaiter().GetResult() is not null);
                Check("Live search loads", live.SearchAsync("a", 5).GetAwaiter().GetResult() is not null);

                var liveSections = live.GetHomeSectionsAsync().GetAwaiter().GetResult();
                Check("Live server home sections load", liveSections is not null,
                    $"{liveSections?.Count ?? 0} sections");
                if (liveSections is { Count: > 0 })
                {
                    Console.WriteLine("      home sections: " + string.Join(", ",
                        liveSections.Select(s => $"{s.Name} [{s.SectionType}]")));
                    var firstSection = liveSections.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.Id));
                    if (firstSection?.Id is not null)
                    {
                        var firstSectionItems = live.GetHomeSectionItemsAsync(firstSection.Id, 3)
                            .GetAwaiter().GetResult();
                        Check($"Live home section items load for '{firstSection.Name}'",
                            firstSectionItems is not null, $"{firstSectionItems?.Items?.Count ?? 0} items");
                    }
                }
                var liveNextUp = live.GetNextUpAsync(5).GetAwaiter().GetResult();
                Check("Live Next Up loads", liveNextUp is not null, $"{liveNextUp?.Items?.Count ?? 0} items");

                // Read-only administration checks (no server mutation).
                var admin = new ServerAdministrationService(live, pipelineLogger);
                var dash = admin.GetDashboardAsync().GetAwaiter().GetResult();
                Check("Live server dashboard loads", dash.ServerName != "—",
                    $"{dash.ServerName} {dash.Version} · {dash.LibraryCount} libraries · {dash.UserCount} users");
                var serverLibs = admin.GetLibrariesAsync().GetAwaiter().GetResult();
                Check("Live server library list loads", serverLibs.Success, serverLibs.Message);
                var serverUsers = admin.GetUsersAsync().GetAwaiter().GetResult();
                Check("Live server user list loads", serverUsers.Success, serverUsers.Message);
                var serverTasks = admin.GetTasksAsync().GetAwaiter().GetResult();
                Check("Live scheduled tasks load", serverTasks.Success, serverTasks.Message);
                var serverLogs = admin.GetLogFilesAsync().GetAwaiter().GetResult();
                Check("Live server log list loads", serverLogs.Success, serverLogs.Message);
                var serverConfig = admin.GetConfigurationAsync().GetAwaiter().GetResult();
                Check("Live server configuration loads", serverConfig.Success, serverConfig.Message);
            }
        }
        else
        {
            Console.WriteLine("SKIP  saved-profile live test (no stored credential)");
        }
    }

    using var ws = new WebSocketManager(api, testLogger, "tests-device");
    var wsUrl = ws.BuildUrl();
    Check("WebSocket URL uses the documented endpoint",
        wsUrl.Contains("/embywebsocket?") && wsUrl.Contains("deviceId=tests-device"), wsUrl);

    var resolver = new MediaResolver(api, new AppSettings(), testLogger);
    var resolved = resolver.Resolve(new BaseItemDto
    {
        Id = "item-1",
        Name = "Test",
        MediaSources = new List<MediaSourceInfo> { new() { Id = "source-1", Path = @"Z:\definitely\missing.mkv" } }
    }, PlaybackMode.HttpStream);
    Check("External player receives a direct-stream URL",
        resolved.PathOrUrl.Contains("/Items/item-1/file?") &&
        resolved.PathOrUrl.Contains("MediaSourceId=source-1"),
        resolved.PathOrUrl);

    var apiKey = Environment.GetEnvironmentVariable("EMBY_TEST_API_KEY");
    var testUser = Environment.GetEnvironmentVariable("EMBY_TEST_USER");
    var testPassword = Environment.GetEnvironmentVariable("EMBY_TEST_PASSWORD");
    var hasCredentials = !string.IsNullOrWhiteSpace(apiKey) ||
                        (!string.IsNullOrWhiteSpace(testUser) && testPassword is not null);

    if (!hasCredentials)
    {
        Console.WriteLine("SKIP  authenticated server tests (set EMBY_TEST_API_KEY or EMBY_TEST_USER/EMBY_TEST_PASSWORD)");
    }
    else
    {
        using var authenticated = new EmbyApiClient(testUrl, "tests-device", testLogger, 15);
        var auth = !string.IsNullOrWhiteSpace(apiKey)
            ? authenticated.AuthenticateApiKeyAsync(apiKey!).GetAwaiter().GetResult()
            : authenticated.AuthenticatePasswordAsync(testUser!, testPassword!).GetAwaiter().GetResult();

        Check("Authentication succeeds", auth.Success, auth.Error);
        if (auth.Success)
        {
            Check("User information retrieved", !string.IsNullOrWhiteSpace(auth.User?.Id));
            Check("Server information retrieved", !string.IsNullOrWhiteSpace(auth.SystemInfo?.Id));

            var views = authenticated.GetUserViewsAsync().GetAwaiter().GetResult();
            Check("Library discovery returns views", views?.Items is { Count: > 0 });

            var items = authenticated.GetItemsAsync(new ItemQuery { Limit = 5, Recursive = true })
                .GetAwaiter().GetResult();
            Check("Media browsing returns items", items is not null);

            var first = items?.Items?.FirstOrDefault();
            if (first?.Id is not null)
            {
                var detail = authenticated.GetItemAsync(first.Id).GetAwaiter().GetResult();
                Check("Item details are loaded through the official client", detail?.Id == first.Id);

                var image = authenticated.GetImageBytesAsync(first.Id, "Primary",
                    first.PrimaryImageTag, 200, null).GetAwaiter().GetResult();
                Check("Artwork request completes without an API error", true,
                    image is null ? "no image returned for this item" : $"{image.Length} bytes");
            }

            using var liveSocket = new WebSocketManager(authenticated, testLogger, "tests-device")
            {
                ReconnectIntervalSeconds = 2
            };
            liveSocket.Start();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!liveSocket.IsConnected && DateTime.UtcNow < deadline) Thread.Sleep(200);
            Check("WebSocket connects with an authenticated session", liveSocket.IsConnected);
            liveSocket.StopAsync().GetAwaiter().GetResult();

            if (Environment.GetEnvironmentVariable("EMBY_TEST_PLAYBACK") == "1" && first?.Id is not null)
            {
                var session = Guid.NewGuid().ToString("N");
                authenticated.ReportPlaybackStartAsync(new PlaybackStartInfo
                {
                    ItemId = first.Id, MediaSourceId = first.MediaSources?.FirstOrDefault()?.Id,
                    PlayMethod = PlayMethod.DirectPlay, PlaySessionId = session, PositionTicks = 0
                }).GetAwaiter().GetResult();
                authenticated.ReportPlaybackProgressAsync(new PlaybackProgressInfo
                {
                    ItemId = first.Id, PlayMethod = PlayMethod.DirectPlay,
                    PlaySessionId = session, PositionTicks = 0, EventName = ProgressEvent.TimeUpdate
                }).GetAwaiter().GetResult();
                authenticated.ReportPlaybackStoppedAsync(new PlaybackStopInfo
                {
                    ItemId = first.Id, PlaySessionId = session, PositionTicks = 0
                }).GetAwaiter().GetResult();
                Check("Playback start/progress/stop reporting completes", true);
            }
            else
            {
                Console.WriteLine("SKIP  playback reporting (set EMBY_TEST_PLAYBACK=1 to report against the server)");
            }
        }
    }
}
else
{
    Console.WriteLine($"SKIP  live server tests ({testUrl} is unreachable)");
}

var tempSettings = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", Guid.NewGuid().ToString("N"));
var settingsLogger = new AppLogger(tempSettings);
var savedSettings = new SettingsManager(settingsLogger, tempSettings);
var savedProfile = new ServerProfile
{
    Name = "Saved server", Url = "http://localhost:8096",
    AuthMethod = AuthMethod.AccessToken, UserId = "user-1"
};
savedSettings.AddOrUpdateProfile(savedProfile);
savedSettings.SaveCredentials(new CredentialBundle
{
    ProfileId = savedProfile.Id, AccessToken = "not-a-real-token-value"
});
var reloadedSettings = new SettingsManager(settingsLogger, tempSettings);
Check("Server profiles persist across restarts", reloadedSettings.ActiveProfile?.Id == savedProfile.Id);
Check("Stored credentials restore for the active profile",
    reloadedSettings.LoadCredentials(savedProfile.Id).AccessToken == "not-a-real-token-value");
var secretFile = Path.Combine(tempSettings, "secrets.dat");
Check("Credential store is encrypted at rest",
    File.Exists(secretFile) && !File.ReadAllText(secretFile).Contains("not-a-real-token-value"));
try { Directory.Delete(tempSettings, true); } catch { /* best effort */ }

// Local preference sections must survive a restart exactly like profiles.
var prefsDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "prefs-" + Guid.NewGuid().ToString("N"));
var prefsLogger = new AppLogger(prefsDir);
var prefs = new SettingsManager(prefsLogger, prefsDir);
prefs.Current.General.Language = "de-DE";
prefs.Current.General.Theme = ThemeMode.Light;
prefs.Current.Display.PosterWidth = 210;
prefs.Current.Display.ShowMetadata = false;
prefs.Current.HomeScreen.ShowFavorites = false;
prefs.Current.HomeScreen.ItemLimit = 7;
prefs.Current.HomeScreen.SectionOrder = new List<string> { "Favorites", "Libraries" };
prefs.Current.HomeScreen.HiddenLibraryIds.Add("lib-hidden");
prefs.Current.Playback.ResumePlayback = false;
prefs.Current.Playback.SubtitleLanguage = "eng";
prefs.Current.Playback.TimelineSync = false;
prefs.Current.Playback.WheelNavigationEnabled = false;
prefs.Current.Playback.WheelDirection = "UpNext";
prefs.Current.Playback.WheelSensitivity = 2;
prefs.Current.Playback.PlayerKeyboardNavigationEnabled = false;
prefs.Current.Playback.PreviousVideoShortcut = "Alt+Shift+Left";
prefs.Current.Playback.NextVideoShortcut = "Alt+Shift+Right";
prefs.Current.Subtitles.FontSize = 24;
prefs.Current.Notifications.PlaybackNotifications = false;
prefs.Current.Keyboard.Shortcuts[0].Gesture = "Ctrl+Shift+P";
prefs.Save();

var prefsReloaded = new SettingsManager(prefsLogger, prefsDir);
Check("General preferences persist",
    prefsReloaded.Current.General.Language == "de-DE" && prefsReloaded.Current.General.Theme == ThemeMode.Light);
Check("Display preferences persist",
    prefsReloaded.Current.Display.PosterWidth == 210 && !prefsReloaded.Current.Display.ShowMetadata);
Check("Home screen preferences persist",
    !prefsReloaded.Current.HomeScreen.ShowFavorites &&
    prefsReloaded.Current.HomeScreen.ItemLimit == 7 &&
    prefsReloaded.Current.HomeScreen.SectionOrder.SequenceEqual(new[] { "Favorites", "Libraries" }) &&
    prefsReloaded.Current.HomeScreen.HiddenLibraryIds.Contains("lib-hidden"));
Check("Playback, subtitle, notification and keyboard preferences persist",
    !prefsReloaded.Current.Playback.ResumePlayback &&
    prefsReloaded.Current.Playback.SubtitleLanguage == "eng" &&
    !prefsReloaded.Current.Playback.TimelineSync &&
    new PlaybackPreferences().TimelineSync &&
    !prefsReloaded.Current.Playback.WheelNavigationEnabled &&
    prefsReloaded.Current.Playback.WheelDirection == "UpNext" &&
    prefsReloaded.Current.Playback.WheelSensitivity == 2 &&
    !prefsReloaded.Current.Playback.PlayerKeyboardNavigationEnabled &&
    prefsReloaded.Current.Playback.PreviousVideoShortcut == "Alt+Shift+Left" &&
    prefsReloaded.Current.Playback.NextVideoShortcut == "Alt+Shift+Right" &&
    new PlaybackPreferences().WheelNavigationEnabled &&
    new PlaybackPreferences().WheelDirection == "UpPrevious" &&
    new PlaybackPreferences().WheelSensitivity == 1 &&
    new PlaybackPreferences().PlayerKeyboardNavigationEnabled &&
    new PlaybackPreferences().PreviousVideoShortcut == "Ctrl+Left" &&
    new PlaybackPreferences().NextVideoShortcut == "Ctrl+Right" &&
    prefsReloaded.Current.Subtitles.FontSize == 24 &&
    !prefsReloaded.Current.Notifications.PlaybackNotifications &&
    prefsReloaded.Current.Keyboard.Shortcuts[0].Gesture == "Ctrl+Shift+P");
try { Directory.Delete(prefsDir, true); } catch { /* best effort */ }

Console.WriteLine();
Console.WriteLine("== Context menu behaviour (App) ==");

var attached = new TextBlock();
ContextMenuBehavior.SetKind(attached, ContextMenuKind.Text);
Check("Attached Kind property round-trips",
    ContextMenuBehavior.GetKind(attached) == ContextMenuKind.Text);
Check("Attaching a kind creates a ContextMenu", attached.ContextMenu is not null);
var unattached = new TextBlock();
ContextMenuBehavior.SetKind(unattached, ContextMenuKind.None);
Check("Kind=None attaches no ContextMenu", unattached.ContextMenu is null);

var editItems = ContextMenuBehavior.BuildItems(ContextMenuKind.TextBox, new TextBox());
var editHeaders = Headers(editItems);
Check("Text fields expose all seven editing actions",
    editHeaders.SequenceEqual(new[] { "Cut", "Copy", "Paste", "Select All", "Undo", "Redo", "Delete" }),
    string.Join(", ", editHeaders));
Check("Editing actions use native WPF commands",
    ReferenceEquals(Find(editItems, "Cut")?.Command, ApplicationCommands.Cut) &&
    ReferenceEquals(Find(editItems, "Copy")?.Command, ApplicationCommands.Copy) &&
    ReferenceEquals(Find(editItems, "Paste")?.Command, ApplicationCommands.Paste) &&
    ReferenceEquals(Find(editItems, "Select All")?.Command, ApplicationCommands.SelectAll) &&
    ReferenceEquals(Find(editItems, "Undo")?.Command, ApplicationCommands.Undo) &&
    ReferenceEquals(Find(editItems, "Redo")?.Command, ApplicationCommands.Redo) &&
    ReferenceEquals(Find(editItems, "Delete")?.Command, ApplicationCommands.Delete));
Check("Editing menu contains separators", editItems.OfType<Separator>().Count() == 2);
Check("Editing actions show standard gestures",
    Find(editItems, "Copy")?.InputGestureText == "Ctrl+C" &&
    Find(editItems, "Paste")?.InputGestureText == "Ctrl+V" &&
    Find(editItems, "Cut")?.InputGestureText == "Ctrl+X" &&
    Find(editItems, "Select All")?.InputGestureText == "Ctrl+A" &&
    Find(editItems, "Undo")?.InputGestureText == "Ctrl+Z" &&
    Find(editItems, "Redo")?.InputGestureText == "Ctrl+Y");

var copyText = Items(ContextMenuKind.Text, text: "some copyable text");
Check("Read-only text offers Copy", Headers(copyText).SequenceEqual(new[] { "Copy" }));
Check("Copy enabled for non-empty text", CanCopy(Find(copyText, "Copy")));
Check("Copy disabled for empty text", !CanCopy(Find(Items(ContextMenuKind.Text, text: string.Empty), "Copy")));

var profileItems = Items(ContextMenuKind.Profile, profile);
var profileHeaders = Headers(profileItems);
Check("Profile menu contains every requested action",
    profileHeaders.ContainsAll("Copy connection name", "Copy server address", "Copy IP / hostname",
        "Copy port", "Copy username", "Copy user ID", "Copy server ID", "Copy relevant information"),
    string.Join(", ", profileHeaders));
Check("Profile copy actions enable for present values",
    CanCopy(Find(profileItems, "Copy connection name")) &&
    CanCopy(Find(profileItems, "Copy server address")) &&
    CanCopy(Find(profileItems, "Copy IP / hostname")) &&
    CanCopy(Find(profileItems, "Copy port")) &&
    CanCopy(Find(profileItems, "Copy username")) &&
    CanCopy(Find(profileItems, "Copy user ID")) &&
    CanCopy(Find(profileItems, "Copy relevant information")));
Check("Server ID disabled without an active connection", !CanCopy(Find(profileItems, "Copy server ID")));
Check("Username disabled when profile has none",
    !CanCopy(Find(Items(ContextMenuKind.Profile, new ServerProfile { Name = "x", Url = "http://h:1" }), "Copy username")));
Check("Profile menu does not offer media actions", !profileHeaders.Contains("Copy title"));

var infoItems = Items(ContextMenuKind.ConnectionInfo);
Check("Connection info menu uses the same action set",
    Headers(infoItems).ContainsAll("Copy server address", "Copy user ID", "Copy server ID"));
Check("Connection info actions disabled when disconnected",
    !CanCopy(Find(infoItems, "Copy server address")) && !CanCopy(Find(infoItems, "Copy server ID")));

var mediaMenu = Items(ContextMenuKind.MediaItem, item);
Check("Media menu contains every requested action",
    Headers(mediaMenu).ContainsAll("Copy title", "Copy media information", "Copy file path", "Copy media URL"));
Check("Media title, info and path enabled", CanCopy(Find(mediaMenu, "Copy title")) &&
    CanCopy(Find(mediaMenu, "Copy media information")) && CanCopy(Find(mediaMenu, "Copy file path")));
Check("Media URL disabled when not authorized", !CanCopy(Find(mediaMenu, "Copy media URL")));
Check("File path disabled when item has no path",
    !CanCopy(Find(Items(ContextMenuKind.MediaItem, new BaseItemDto { Name = "x", Id = "i" }), "Copy file path")));
Check("Media menu does not offer profile actions", !Headers(mediaMenu).Contains("Copy server address"));

var rowItems = Items(ContextMenuKind.InfoRow, new KeyValuePair<string, string>("User ID", "user-123"));
Check("Info row exposes key/value actions",
    Headers(rowItems).SequenceEqual(new[] { "Copy value", "Copy key", "Copy key and value" }));
Check("Info row actions enabled", rowItems.OfType<MenuItem>().All(CanCopy));
Check("Info row menu suppressed for unrelated data", Items(ContextMenuKind.InfoRow, profile).Count == 0);

var logItems = Items(ContextMenuKind.LogEntry, new LogEntry
{
    Category = "Auth", Message = "Authenticated", Level = LogLevel.Info
});
Check("Log entry exposes copy actions",
    Headers(logItems).SequenceEqual(new[] { "Copy message", "Copy category", "Copy full entry" }));
Check("Log entry actions enabled", logItems.OfType<MenuItem>().All(CanCopy));

Console.WriteLine();
Console.WriteLine("== Cross-screen wiring ==");
var root = Environment.CurrentDirectory;
while (!File.Exists(Path.Combine(root, "EmbyExternalLauncher.slnx")) && root.Length > 3)
    root = Path.GetDirectoryName(root)!;

string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));

var theme = Read("src", "EmbyLauncher.App", "Themes", "DarkTheme.xaml");
Check("All TextBoxes and PasswordBoxes get the editing menu",
    System.Text.RegularExpressions.Regex.Matches(
        theme, "ctx:ContextMenuBehavior\\.Kind\" Value=\"TextBox\"").Count == 2);
Check("Dark context menu and menu item styles exist",
    theme.Contains("TargetType=\"ContextMenu\"") && theme.Contains("TargetType=\"MenuItem\"") &&
    theme.Contains("TargetType=\"Separator\""));
Check("Theme uses the AMOLED black palette with strategic accents",
    theme.Contains("x:Key=\"WindowBrush\" Color=\"#FF050505\"") &&
    theme.Contains("x:Key=\"SidebarBrush\" Color=\"#FF080808\"") &&
    theme.Contains("x:Key=\"CardBrush\" Color=\"#FF101010\"") &&
    theme.Contains("x:Key=\"ElevatedBrush\" Color=\"#FF161616\"") &&
    theme.Contains("x:Key=\"AccentBrush\" Color=\"#FF2AA8FF\"") &&
    theme.Contains("x:Key=\"SuccessBrush\" Color=\"#FF3DD68C\"") &&
    theme.Contains("x:Key=\"ErrorBrush\" Color=\"#FFFF5A5F\"") &&
    theme.Contains("x:Key=\"WarningBrush\" Color=\"#FFF0A93B\""));

var shared = Read("src", "EmbyLauncher.App", "Views", "Shared.xaml");
Check("Every tile template supports media actions",
    System.Text.RegularExpressions.Regex.Matches(shared, "ctx:ContextMenuBehavior\\.Kind=\"MediaItem\"").Count == 3);
Check("Users settings screen exposes profile menu",
    Read("src", "EmbyLauncher.App", "Views", "SettingsView.xaml").Contains("ctx:ContextMenuBehavior.Kind=\"Profile\""));

var setupWizardXaml = Read("src", "EmbyLauncher.App", "Views", "SetupView.xaml");
Check("Onboarding wizard exposes welcome, discovery, manual address, sign-in and Emby Connect steps",
    setupWizardXaml.Contains("GetStartedCommand") && setupWizardXaml.Contains("IsWelcomeStep") &&
    setupWizardXaml.Contains("IsDiscoveringStep") && setupWizardXaml.Contains("ContinueWithDiscoveredServerCommand") &&
    setupWizardXaml.Contains("IsManualAddressStep") && setupWizardXaml.Contains("ManualContinueCommand") &&
    setupWizardXaml.Contains("IsSignInStep") && setupWizardXaml.Contains("WizardSignInCommand") &&
    setupWizardXaml.Contains("IsEmbyConnectSignInStep") && setupWizardXaml.Contains("IsEmbyConnectServersStep") &&
    setupWizardXaml.Contains("IsSuccessStep") && setupWizardXaml.Contains("IsRestoringStep") &&
    setupWizardXaml.Contains("IsConnectionProblemStep"));
Check("Connection wizard removes the old technical editor clutter",
    !setupWizardXaml.Contains("Find servers") && !setupWizardXaml.Contains("Hostname or IP") &&
    !setupWizardXaml.Contains("Base path (optional)") && setupWizardXaml.Contains("ExampleServerUrl"));
var serverView = Read("src", "EmbyLauncher.App", "Views", "ServerView.xaml");
Check("Server screen exposes connection and row menus",
    serverView.Contains("ctx:ContextMenuBehavior.Kind=\"ConnectionInfo\"") &&
    serverView.Contains("ctx:ContextMenuBehavior.Kind=\"InfoRow\""));
var detailsView = Read("src", "EmbyLauncher.App", "Views", "DetailsView.xaml");
Check("Details screen exposes media and text menus",
    detailsView.Contains("ctx:ContextMenuBehavior.Kind=\"MediaItem\"") &&
    detailsView.Contains("ctx:ContextMenuBehavior.Kind=\"Text\""));
Check("Diagnostics log rows expose copy actions",
    Read("src", "EmbyLauncher.App", "Views", "DiagnosticsView.xaml").Contains("ctx:ContextMenuBehavior.Kind=\"LogEntry\""));
Check("Connection status text is copyable",
    Read("src", "EmbyLauncher.App", "MainWindow.xaml").Contains("ctx:ContextMenuBehavior.Kind=\"Text\""));

var mainWindowXaml = Read("src", "EmbyLauncher.App", "MainWindow.xaml");
Check("Main window is borderless content-first with floating glass bottom navigation and no sidebar",
    mainWindowXaml.Contains("WindowStyle=\"None\"") &&
    mainWindowXaml.Contains("ResizeMode=\"NoResize\"") &&
    mainWindowXaml.Contains("WindowState=\"Maximized\"") &&
    mainWindowXaml.Contains("x:Name=\"BottomNavPill\"") &&
    mainWindowXaml.Contains("NavigateDashboardCommand") &&
    mainWindowXaml.Contains("NavigateLibrariesCommand") &&
    mainWindowXaml.Contains("NavigateSearchCommand") &&
    mainWindowXaml.Contains("NavigateSettingsCommand") &&
    mainWindowXaml.Contains("OpenAccountSettingsCommand") &&
    mainWindowXaml.Contains("NavPillBrush") &&
    mainWindowXaml.Contains("NavPillButton") &&
    mainWindowXaml.Contains("CornerRadius=\"32\"") &&
    mainWindowXaml.Contains("HorizontalAlignment=\"Center\"") &&
    mainWindowXaml.Contains("VerticalAlignment=\"Bottom\"") &&
    mainWindowXaml.Contains("ToolTip=") &&
    !mainWindowXaml.Contains("SidebarPanel") &&
    !mainWindowXaml.Contains("SidebarNavButton") &&
    !mainWindowXaml.Contains("ToggleSidebarCommand"));
var dashboardXaml = Read("src", "EmbyLauncher.App", "Views", "DashboardView.xaml");
var mediaTileStart = dashboardXaml.IndexOf("x:Key=\"HomeMediaTileTemplate\"", StringComparison.Ordinal);
var mediaTileEnd = dashboardXaml.IndexOf("x:Key=\"HomeLibraryTileTemplate\"", StringComparison.Ordinal);
var mediaTileTemplate = mediaTileStart >= 0 && mediaTileEnd > mediaTileStart
    ? dashboardXaml[mediaTileStart..mediaTileEnd] : string.Empty;
Check("Homepage media artwork has no card background, border or shadow",
    mediaTileTemplate.Length > 0 &&
    mediaTileTemplate.Contains("ArtworkWidth") &&
    mediaTileTemplate.Contains("ArtworkHeight") &&
    mediaTileTemplate.Contains("MarqueeTextBlock") &&
    mediaTileTemplate.Contains("ArtworkOverlayGradient") &&
    !mediaTileTemplate.Contains("CardBrush") &&
    !mediaTileTemplate.Contains("BorderBrush") &&
    !mediaTileTemplate.Contains("DropShadowEffect"));
Check("Homepage section labels sit above the artwork rows",
    dashboardXaml.Contains("Text=\"{Binding Title}\" Style=\"{StaticResource Subheading}\"") &&
    dashboardXaml.Contains("HomeSectionTemplate"));
Check("Homepage section headings are functional library navigation targets",
    dashboardXaml.Contains("Command=\"{Binding DataContext.OpenSectionCommand, RelativeSource={RelativeSource AncestorType=UserControl}}\"") &&
    dashboardXaml.Contains("CommandParameter=\"{Binding}\"") &&
    dashboardXaml.Contains("ToolTip=\"{Binding NavigationToolTip}\"") &&
    Read("src", "EmbyLauncher.App", "ViewModels", "CatalogViewModels.cs")
        .Contains("public ICommand OpenSectionCommand") &&
    Read("src", "EmbyLauncher.App", "ViewModels", "CatalogViewModels.cs")
        .Contains("ShowRootAsync"));
Check("Homepage uses a large cinematic hero and full-bleed content layout",
    dashboardXaml.Contains("Height=\"460\"") &&
    dashboardXaml.Contains("FeaturedBackdropPath") &&
    dashboardXaml.Contains("HeroPrimaryButton") &&
    dashboardXaml.Contains("Border Height=\"118\"") &&
    !dashboardXaml.Contains("x:Name=\"SidebarPanel\""));
var videoPlayerXaml = Read("src", "EmbyLauncher.App", "Views", "VideoPlayerView.xaml");
var videoPlayerCode = Read("src", "EmbyLauncher.App", "Views", "VideoPlayerView.xaml.cs");
Check("Video player controls live inside the LibVLC VideoView content",
    videoPlayerXaml.Contains("<vlc:VideoView") &&
    videoPlayerXaml.Contains("x:Name=\"OverlayRoot\"") &&
    videoPlayerXaml.IndexOf("x:Name=\"OverlayRoot\"", StringComparison.Ordinal) >
        videoPlayerXaml.IndexOf("<vlc:VideoView", StringComparison.Ordinal) &&
    videoPlayerXaml.Contains("OnSeekMouseDown") &&
    videoPlayerXaml.Contains("OnVolumeMouseDown") &&
    videoPlayerXaml.Contains("TogglePlayCommand") &&
    videoPlayerXaml.Contains("PreviousChapterCommand") &&
    videoPlayerXaml.Contains("NextChapterCommand") &&
    videoPlayerXaml.Contains("SelectedPlaybackRate"));
var timelineSyncXaml = Read("src", "EmbyLauncher.App", "Views", "VideoPlayerView.xaml");
var timelineSyncCode = Read("src", "EmbyLauncher.App", "Views", "VideoPlayerView.xaml.cs");
var timelineSyncVm = Read("src", "EmbyLauncher.App", "ViewModels", "PlayerViewModels.cs");
Check("Video player exposes Timeline Sync inside the immersive settings panel",
    timelineSyncXaml.Contains("x:Name=\"TimelineSyncToggle\"") &&
    timelineSyncXaml.Contains("IsChecked=\"{Binding IsTimelineSyncEnabled, Mode=TwoWay}\"") &&
    timelineSyncXaml.Contains("TimelineSyncButtonText") &&
    timelineSyncXaml.Contains("NextVideoStartText") &&
    timelineSyncXaml.Contains("PreviousVideoStartText") &&
    timelineSyncXaml.Contains("x:Name=\"SettingsPanel\"") &&
    timelineSyncXaml.IndexOf("x:Name=\"SettingsPanel\"", StringComparison.Ordinal) <
        timelineSyncXaml.IndexOf("x:Name=\"TimelineSyncToggle\"", StringComparison.Ordinal) &&
    !timelineSyncXaml.Contains("x:Name=\"MoreToggle\"") &&
    !timelineSyncXaml.Contains("x:Name=\"MoreMenuPanel\"") &&
    timelineSyncVm.Contains("public bool IsTimelineSyncEnabled") &&
    timelineSyncVm.Contains("Playback.TimelineSync") &&
    timelineSyncVm.Contains("IsTimelineSyncEnabled ? CaptureCurrentProgressFraction() : null") &&
    Read("src", "EmbyLauncher.Core", "Models", "Settings.cs").Contains("public bool TimelineSync"));
Check("Video player exposes Filter toggle and in-player folder queue filter panel",
    timelineSyncXaml.Contains("x:Name=\"FilterToggle\"") &&
    timelineSyncXaml.Contains("IsChecked=\"{Binding IsFilterPanelOpen, Mode=TwoWay}\"") &&
    timelineSyncXaml.Contains("x:Name=\"QueueFilterPanel\"") &&
    timelineSyncXaml.Contains("FilteredQueue") &&
    timelineSyncXaml.Contains("QueueFilterText") &&
    timelineSyncVm.Contains("public bool IsFilterPanelOpen") &&
    timelineSyncVm.Contains("PlayFromFilteredQueueAsync") &&
    timelineSyncCode.Contains("OnFilteredQueueDoubleClick"));
Check("Details page is hidden from normal navigation but kept for later use",
    Read("src", "EmbyLauncher.App", "ViewModels", "AppViewModels.cs")
        .Contains("IsDetailsPageEnabled => false") &&
    Read("src", "EmbyLauncher.App", "ViewModels", "AppViewModels.cs")
        .Contains("Details requested for") &&
    Read("src", "EmbyLauncher.App", "ViewModels", "PlayerViewModels.cs")
        .Contains("_main.GoBackAsync();") &&
    Read("src", "EmbyLauncher.App", "ViewModels", "AppViewModels.cs")
        .Contains("Navigate(AppPage.Dashboard, resetHistory: true)") &&
    !dashboardXaml.Contains("FeaturedDetailsCommand"));
Check("Timeline Sync persists the preference and dynamic preview updates with position",
    timelineSyncVm.Contains("OnPropertyChanged(nameof(NextVideoStartText))") &&
    timelineSyncVm.Contains("_nextAdjacent") &&
    timelineSyncVm.Contains("NextTargetTicks") &&
    timelineSyncVm.Contains("public string NextVideoOverlayToolTip") &&
    timelineSyncXaml.Contains("NextVideoStartText") &&
    timelineSyncXaml.Contains("PreviousVideoStartText"));
Check("Video player uses wheel and configurable keyboard video navigation without floating prev/next buttons",
    !videoPlayerXaml.Contains("PreviousVideoOverlayButton") &&
    !videoPlayerXaml.Contains("NextVideoOverlayButton") &&
    !videoPlayerXaml.Contains("NavButtonsHost") &&
    !videoPlayerXaml.Contains("GlassNavEdgeButton") &&
    videoPlayerXaml.Contains("PreviewMouseWheel=\"OnPreviewMouseWheel\"") &&
    videoPlayerCode.Contains("OnPreviewMouseWheel") &&
    videoPlayerCode.Contains("IsInteractiveSource") &&
    timelineSyncVm.Contains("TryNavigateWithWheel") &&
    timelineSyncVm.Contains("TryHandleNavigationShortcut") &&
    timelineSyncVm.Contains("WheelNavigationEnabled") &&
    timelineSyncVm.Contains("PlayerKeyboardNavigationEnabled") &&
    timelineSyncVm.Contains("PreviousVideoShortcut") &&
    timelineSyncVm.Contains("NextVideoShortcut") &&
    Read("src", "EmbyLauncher.Core", "Models", "Settings.cs").Contains("public bool WheelNavigationEnabled") &&
    Read("src", "EmbyLauncher.App", "Views", "SettingsView.xaml").Contains("PlaybackWheelNavigationEnabled") &&
    Read("src", "EmbyLauncher.App", "Views", "SettingsView.xaml").Contains("PlaybackPreviousVideoShortcut"));
Check("Video player shows chapter markers on the timeline and keeps chapter navigation separate",
    videoPlayerXaml.Contains("x:Name=\"ChapterMarkersCanvas\"") &&
    videoPlayerXaml.Contains("PreviousChapterCommand") &&
    videoPlayerXaml.Contains("NextChapterCommand") &&
    videoPlayerCode.Contains("UpdateChapterMarkers") &&
    timelineSyncVm.Contains("PreviousChapterAsync") &&
    timelineSyncVm.Contains("NextChapterAsync") &&
    timelineSyncVm.Contains("GoToChapterAsync") &&
    timelineSyncVm.Contains("SeekAsync(target.Value)"));
Check("Immersive player fills the window edge-to-edge with a full-bleed video surface",
    videoPlayerXaml.Contains("x:Name=\"VideoFrame\"") &&
    !videoPlayerXaml.Contains("RoundedCornerMask") &&
    !videoPlayerXaml.Contains("x:Name=\"VideoFrameHalo\"") &&
    !videoPlayerXaml.Contains("x:Name=\"VideoFrameBorder\"") &&
    videoPlayerXaml.Contains("x:Name=\"VideoSurface\" HorizontalAlignment=\"Stretch\" VerticalAlignment=\"Stretch\"") &&
    videoPlayerCode.Contains("UpdateFrameLayout") &&
    videoPlayerCode.Contains("VideoFrame.Width = double.NaN") &&
    videoPlayerCode.Contains("VideoSurface.Margin = new Thickness(0)") &&
    timelineSyncVm.Contains("status.EngineEpoch <= _openStatusEpoch") &&
    timelineSyncVm.Contains("_openStatusEpoch = _engine.Epoch") &&
    videoPlayerXaml.Contains("x:Name=\"PlaybackFeedback\"") &&
    videoPlayerCode.Contains("ShowPlaybackFeedback") &&
    videoPlayerXaml.Contains("x:Name=\"VolumeArea\"") &&
    videoPlayerXaml.Contains("x:Name=\"VolumeBar\"") &&
    videoPlayerCode.Contains("ExpandVolume") &&
    videoPlayerCode.Contains("CollapseVolume"));

Console.WriteLine();
Console.WriteLine("== Native clipboard guard ==");
Check("Empty payloads are rejected before touching the clipboard",
    !ClipboardService.TryCopy(null) && !ClipboardService.TryCopy(string.Empty));

Console.WriteLine();
Console.WriteLine("== Connection & authentication (local Emby-protocol stub) ==");
// The stub speaks the documented Emby REST protocol over real HTTP on
// loopback. It exercises the shipping code paths, but it is NOT a real Emby
// server, so these results are protocol tests, not live-server verification.
using (var stub = new StubEmbyServer())
{
    var authLogDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "auth-" + Guid.NewGuid().ToString("N"));
    var authLogger = new AppLogger(authLogDir);

    using var api = new EmbyApiClient(stub.Url, "test-device", authLogger, 5);
    var probe = api.TestConnectionAsync().GetAwaiter().GetResult();
    Check("Public endpoint is reachable", probe.Success && probe.Info?.ServerName == StubEmbyServer.ServerName);

    var missingKey = api.VerifyApiKeyAsync("   ").GetAwaiter().GetResult();
    Check("Missing API key is reported as missing",
        !missingKey.Success && missingKey.Issue == AuthIssue.MissingCredential);

    var invalidKey = api.VerifyApiKeyAsync("wrong-key").GetAwaiter().GetResult();
    Check("Invalid API key is rejected",
        !invalidKey.Success && invalidKey.Issue == AuthIssue.InvalidCredential, invalidKey.Message);

    var validKey = api.VerifyApiKeyAsync(StubEmbyServer.ValidApiKey).GetAwaiter().GetResult();
    Check("Valid API key is verified against the server",
        validKey.Success && validKey.ServerId == StubEmbyServer.ServerId, validKey.Message);
    Check("Valid API key identifies its user",
        validKey.UserId == StubEmbyServer.UserId && validKey.User?.Name == StubEmbyServer.Username);

    var serverOnlyKey = api.VerifyApiKeyAsync(StubEmbyServer.ServerOnlyApiKey).GetAwaiter().GetResult();
    Check("Server-only API key is accepted without a user identity",
        serverOnlyKey.Success && serverOnlyKey.UserId is null && serverOnlyKey.ServerOnly,
        serverOnlyKey.Message);

    var invalidToken = api.VerifyAccessTokenAsync("expired-token", null).GetAwaiter().GetResult();
    Check("Invalid access token is rejected",
        !invalidToken.Success && invalidToken.Issue == AuthIssue.InvalidCredential);

    var validToken = api.VerifyAccessTokenAsync(StubEmbyServer.ValidToken, StubEmbyServer.UserId)
        .GetAwaiter().GetResult();
    Check("Valid access token is verified",
        validToken.Success && validToken.UserId == StubEmbyServer.UserId, validToken.Message);

    using var loginApi = new EmbyApiClient(stub.Url, "test-device", authLogger, 5);
    var badLogin = loginApi.AuthenticatePasswordAsync(StubEmbyServer.Username, "wrong-password")
        .GetAwaiter().GetResult();
    Check("Invalid username/password is rejected",
        !badLogin.Success && badLogin.Issue == AuthIssue.InvalidCredential, badLogin.Error);

    var goodLogin = loginApi.AuthenticatePasswordAsync(StubEmbyServer.Username, StubEmbyServer.Password)
        .GetAwaiter().GetResult();
    Check("Valid username/password authenticates",
        goodLogin.Success && goodLogin.Token == StubEmbyServer.ValidToken &&
        goodLogin.UserId == StubEmbyServer.UserId, goodLogin.Error);
    Check("Password login reports the server identity",
        goodLogin.ServerId == StubEmbyServer.ServerId);

    var closedPort = FreePort();
    using var deadApi = new EmbyApiClient($"http://127.0.0.1:{closedPort}", "test-device", authLogger, 5);
    var unreachable = deadApi.VerifyApiKeyAsync(StubEmbyServer.ValidApiKey).GetAwaiter().GetResult();
    Check("Unreachable server is not reported as a bad credential",
        !unreachable.Success && unreachable.Issue is AuthIssue.ServerUnreachable or AuthIssue.Timeout,
        unreachable.Issue.ToString());
}

Console.WriteLine();
Console.WriteLine("== Address parsing & normalization ==");
Check("Bare IP + port field resolves to an http URL",
    ServerAddress.TryBuildUrl("192.168.0.104", "8096", false, "", out var a1, out _) && a1 == "http://192.168.0.104:8096", a1);
Check("Host with an explicit port overrides the port field",
    ServerAddress.TryBuildUrl("192.168.0.104:8096", "9999", false, "", out var a2, out _) && a2 == "http://192.168.0.104:8096", a2);
Check("Complete URL in the host field is used as given",
    ServerAddress.TryBuildUrl("http://192.168.0.104:8096", "9999", true, "", out var a3, out _) && a3 == "http://192.168.0.104:8096", a3);
Check("HTTPS URL with hostname is accepted",
    ServerAddress.TryBuildUrl("https://example.com", "", false, "", out var a4, out _) && a4 == "https://example.com", a4);
Check("Hostname with port 8920 implies https",
    ServerAddress.TryBuildUrl("media.example.com:8920", "8096", false, "", out var a5, out _) && a5 == "https://media.example.com:8920", a5);
Check("Base path prefix is preserved",
    ServerAddress.TryBuildUrl("media.example.com", "8096", false, "emby", out var a6, out _) && a6 == "http://media.example.com:8096/emby", a6);
Check("Invalid port is rejected",
    !ServerAddress.TryBuildUrl("192.168.0.104", "70000", false, "", out _, out var a7) && a7.Contains("port", StringComparison.OrdinalIgnoreCase), a7);
Check("IPv6 loopback with port is accepted",
    ServerAddress.TryBuildUrl("[::1]", "8096", false, "", out var a8, out _) && a8 == "http://[::1]:8096", a8);
Check("Query string in a server URL is rejected", !ServerAddress.TryValidate("http://host:8096/?x=1", out _, out _));
Check("URL with embedded credentials is rejected", !ServerAddress.TryValidate("http://user:pass@host:8096", out _, out _));

Console.WriteLine();
Console.WriteLine("== LAN server discovery (UDP 7359 protocol, loopback stub) ==");
{
    var discLogger = new AppLogger(Path.Combine(Path.GetTempPath(), "emby-launcher-tests",
        "discovery-" + Guid.NewGuid().ToString("N")));
    using var udpListener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var discPort = ((IPEndPoint)udpListener.Client.LocalEndPoint!).Port;
    var discService = new ServerDiscoveryService(discLogger,
        new IPEndPoint(IPAddress.Loopback, discPort), IPAddress.Any);
    var receiveTask = Task.Run(async () =>
    {
        var received = await udpListener.ReceiveAsync();
        var text = Encoding.UTF8.GetString(received.Buffer);
        var reply = Encoding.UTF8.GetBytes("{\"Name\":\"LAN Emby\",\"Id\":\"lan-1\",\"Address\":\"192.168.1.50:8096\"}");
        await udpListener.SendAsync(reply, reply.Length, received.RemoteEndPoint);
        return text;
    });
    var discovered = discService.DiscoverAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
    Check("Discovery probe uses the documented payload",
        receiveTask.Wait(2000) && receiveTask.Result == "who is EmbyServer?");
    Check("Discovery parses the reply and builds a reachable URL from the UDP source address",
        discovered.Count == 1 && discovered[0].Name == "LAN Emby" && discovered[0].Id == "lan-1" &&
        discovered[0].Url == "http://127.0.0.1:8096",
        discovered.Count == 0 ? "no servers" : discovered[0].Url);

    using var silentListener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var silentPort = ((IPEndPoint)silentListener.Client.LocalEndPoint!).Port;
    var silentService = new ServerDiscoveryService(discLogger,
        new IPEndPoint(IPAddress.Loopback, silentPort), IPAddress.Any);
    var swTimeout = System.Diagnostics.Stopwatch.StartNew();
    var none = silentService.DiscoverAsync(TimeSpan.FromMilliseconds(300)).GetAwaiter().GetResult();
    swTimeout.Stop();
    Check("Discovery returns an empty list on timeout",
        none.Count == 0 && swTimeout.Elapsed < TimeSpan.FromSeconds(3),
        $"count={none.Count}, {swTimeout.ElapsedMilliseconds}ms");
}

Console.WriteLine();
Console.WriteLine("== Non-Emby endpoint rejection (reachable HTML server stub) ==");
using (var htmlStub = new StubHtmlServer())
{
    var htmlLogger = new AppLogger(Path.Combine(Path.GetTempPath(), "emby-launcher-tests",
        "html-" + Guid.NewGuid().ToString("N")));
    using var htmlApi = new EmbyApiClient(htmlStub.Url, "test-device", htmlLogger, 5);
    var htmlProbe = htmlApi.TestConnectionAsync().GetAwaiter().GetResult();
    Check("A reachable non-Emby endpoint is not identified as Emby",
        !htmlProbe.Success && !htmlProbe.IsEmby && htmlProbe.Issue == AuthIssue.NotEmbyServer,
        htmlProbe.Issue.ToString());

    using var htmlLogin = new EmbyApiClient(htmlStub.Url, "test-device", htmlLogger, 5);
    var blocked = htmlLogin.AuthenticatePasswordAsync("alice", "secret").GetAwaiter().GetResult();
    Check("Login is rejected before credentials are sent to a non-Emby endpoint",
        !blocked.Success && blocked.Issue == AuthIssue.NotEmbyServer &&
        htmlStub.Requests.All(r => !r.Path.Contains("AuthenticateByName", StringComparison.OrdinalIgnoreCase)),
        $"requests={htmlStub.RequestCount}");

    var htmlDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "html-profile-" + Guid.NewGuid().ToString("N"));
    var htmlSettings = new SettingsManager(htmlLogger, htmlDir);
    var htmlProfile = new ServerProfile { Name = "Not Emby", Url = htmlStub.Url, AuthMethod = AuthMethod.UserPassword, Username = "alice" };
    htmlSettings.AddOrUpdateProfile(htmlProfile);
    using var htmlConnection = new ConnectionManager(htmlSettings, htmlLogger);
    var htmlConnect = htmlConnection.ConnectAsync(htmlProfile, "secret").GetAwaiter().GetResult();
    Check("ConnectionManager reports a non-Emby endpoint distinctly",
        !htmlConnect.Success && htmlConnect.Issue == AuthIssue.NotEmbyServer &&
        htmlProfile.LastStatus == ConnectionStatus.NotEmbyServer && !htmlConnection.IsConnected,
        htmlConnect.Error);
    try { Directory.Delete(htmlDir, true); } catch { /* best effort */ }
}

Console.WriteLine();
Console.WriteLine("== Emby Connect flow (local cloud + Emby protocol stubs) ==");
using (var embyStub = new StubEmbyServer())
using (var connectStub = new StubConnectServer(embyStub.Url))
{
    var connectLogDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests",
        "connect-log-" + Guid.NewGuid().ToString("N"));
    var connectLogger = new AppLogger(connectLogDir);
    using var connectService = new EmbyConnectService(connectLogger, connectStub.BaseUrl, TimeSpan.FromSeconds(5));

    var badConnect = connectService.SignInAsync("alice", "wrong-password").GetAwaiter().GetResult();
    Check("Emby Connect rejects an invalid password",
        !badConnect.Success && badConnect.Issue == AuthIssue.InvalidCredential, badConnect.Error);

    var connectSignIn = connectService.SignInAsync("alice", "secret").GetAwaiter().GetResult();
    Check("Emby Connect sign-in returns a cloud session",
        connectSignIn.Success && connectSignIn.Session?.ConnectUserId == StubConnectServer.ConnectUserId &&
        connectSignIn.Session.ConnectAccessToken == StubConnectServer.ConnectAccessToken, connectSignIn.Error);

    var connectServers = connectService.GetServersAsync(connectSignIn.Session!).GetAwaiter().GetResult();
    Check("Emby Connect returns the account's linked Emby servers",
        connectServers.Success && connectServers.Servers.Count == 1 &&
        connectServers.Servers[0].SystemId == StubEmbyServer.ServerId &&
        connectServers.Servers[0].ExchangeToken == StubConnectServer.ExchangeKey &&
        connectServers.Servers[0].RemoteAddress == embyStub.Url, connectServers.Error);

    var connectUser = connectService.GetUserAsync(connectSignIn.Session!).GetAwaiter().GetResult();
    Check("Emby Connect account profile validation succeeds",
        connectUser.Success && connectUser.Session?.UserName == "alice", connectUser.Error);

    using var exchangeApi = new EmbyApiClient(embyStub.Url, "test-device", connectLogger, 5);
    var exchanged = exchangeApi.AuthenticateConnectExchangeAsync(
        StubConnectServer.ConnectUserId, StubEmbyServer.ConnectExchangeToken).GetAwaiter().GetResult();
    Check("Emby Connect exchange yields a local server access token",
        exchanged.Success && exchanged.Token == StubEmbyServer.ValidToken &&
        exchanged.UserId == StubEmbyServer.UserId && exchanged.ServerId == StubEmbyServer.ServerId,
        exchanged.Error);

    using var badExchangeApi = new EmbyApiClient(embyStub.Url, "test-device", connectLogger, 5);
    var badExchange = badExchangeApi.AuthenticateConnectExchangeAsync(
        StubConnectServer.ConnectUserId, "wrong-exchange-key").GetAwaiter().GetResult();
    Check("An invalid Emby Connect exchange key is rejected",
        !badExchange.Success && badExchange.Issue == AuthIssue.ServerNotLinked, badExchange.Error);

    var connectDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests",
        "connect-" + Guid.NewGuid().ToString("N"));
    var connectSettings = new SettingsManager(connectLogger, connectDir);
    using (var connection = new ConnectionManager(connectSettings, connectLogger, connectService))
    {
        var flow = connection.SignInToEmbyConnectAsync("alice", "secret", remember: true).GetAwaiter().GetResult();
        Check("ConnectionManager signs in to Emby Connect and lists servers",
            flow.Success && flow.Servers.Count == 1, flow.Error ?? flow.ServersError);

        connection.ProbeConnectServersAsync(flow.Session!, flow.Servers).GetAwaiter().GetResult();
        Check("Linked server reachability probe identifies the Emby server",
            flow.Servers[0].IsReachable && flow.Servers[0].ConnectedAddress == embyStub.Url &&
            flow.Servers[0].DetectedName == StubEmbyServer.ServerName,
            flow.Servers[0].ProbeError);

        var connected = connection.ConnectViaEmbyConnectAsync(flow.Session!, flow.Servers[0], remember: true)
            .GetAwaiter().GetResult();
        Check("Emby Connect exchange connects directly to the Emby server",
            connected.Success && connection.IsConnected && connection.State == ConnectionStatus.Connected &&
            connection.ServerId == StubEmbyServer.ServerId && connection.User?.Id == StubEmbyServer.UserId,
            connected.Error);

        var connectViews = connection.Api?.GetUserViewsAsync().GetAwaiter().GetResult();
        Check("Media API calls go directly to the Emby server after Emby Connect login",
            connectViews?.Items is { Count: 2 }, $"count={connectViews?.Items?.Count}");

        Check("Connected profile records the Emby Connect linkage",
            connection.Profile is { IsEmbyConnect: true } &&
            connection.Profile.ConnectServerId == "connect-server-1" &&
            connection.Profile.ConnectUserName == "alice");

        connection.DisconnectAsync().GetAwaiter().GetResult();
    }

    var connectSettingsText = File.ReadAllText(Path.Combine(connectDir, "settings.json"));
    Check("Emby Connect tokens are never written to settings.json",
        !connectSettingsText.Contains(StubConnectServer.ConnectAccessToken) &&
        !connectSettingsText.Contains(StubConnectServer.ExchangeKey) &&
        !connectSettingsText.Contains(StubEmbyServer.ValidToken),
        "settings.json contains a token");

    Check("Emby Connect session is stored in the DPAPI secret store",
        connectSettings.LoadConnectSession()?.ConnectUserId == StubConnectServer.ConnectUserId);

    var connectProfile = connectSettings.Current.Profiles.FirstOrDefault();
    var connectBundle = connectProfile is null ? null : connectSettings.LoadCredentials(connectProfile.Id);
    Check("Profile credential bundle retains the Emby Connect linkage",
        connectBundle is not null &&
        connectBundle.ConnectExchangeToken == StubConnectServer.ExchangeKey &&
        connectBundle.ConnectAccessToken == StubConnectServer.ConnectAccessToken &&
        connectBundle.AccessToken == StubEmbyServer.ValidToken);

    using (var restoreConnection = new ConnectionManager(connectSettings, connectLogger))
    {
        var restored = restoreConnection.RestoreAsync().GetAwaiter().GetResult();
        Check("A saved Emby Connect profile restores after restart",
            restored.Success && restoreConnection.IsConnected && restoreConnection.Profile?.IsEmbyConnect == true,
            $"{restored.Error} | issue={restored.Issue} state={restoreConnection.State} flag={restoreConnection.Profile?.IsEmbyConnect} connected={restoreConnection.IsConnected}");
        restoreConnection.DisconnectAsync().GetAwaiter().GetResult();
    }

    if (connectProfile is not null && connectBundle is not null)
    {
        connectBundle.AccessToken = "revoked-local-token";
        connectSettings.SaveCredentials(connectBundle);
        connectSettings.SetActiveProfile(connectProfile.Id);
    }
    using (var reexchangeConnection = new ConnectionManager(connectSettings, connectLogger))
    {
        var restored = reexchangeConnection.RestoreAsync().GetAwaiter().GetResult();
        Check("An expired local token is re-exchanged through Emby Connect",
            restored.Success && reexchangeConnection.IsConnected &&
            reexchangeConnection.Api?.Token == StubEmbyServer.ValidToken, restored.Error);
        reexchangeConnection.DisconnectAsync().GetAwaiter().GetResult();
    }
    try { Directory.Delete(connectDir, true); Directory.Delete(connectLogDir, true); } catch { /* best effort */ }
}

Console.WriteLine();
Console.WriteLine("== Home sections / Next Up / Latest (Emby protocol stub) ==");
using (var sectionStub = new StubEmbyServer())
{
    var sectionLogger = new AppLogger(Path.Combine(Path.GetTempPath(), "emby-launcher-tests",
        "sections-" + Guid.NewGuid().ToString("N")));
    using var sectionApi = new EmbyApiClient(sectionStub.Url, "test-device", sectionLogger, 5);
    var sectionLogin = sectionApi.AuthenticatePasswordAsync(StubEmbyServer.Username, StubEmbyServer.Password)
        .GetAwaiter().GetResult();
    Check("Authenticated session for home-section checks", sectionLogin.Success, sectionLogin.Error);

    var sections = sectionApi.GetHomeSectionsAsync().GetAwaiter().GetResult();
    Check("Server home sections load through the official client",
        sections is { Count: >= 2 } && sections.Any(s => s.Id == "sec-resume"), $"count={sections?.Count}");

    var resumeSection = sectionApi.GetHomeSectionItemsAsync("sec-resume", 5).GetAwaiter().GetResult();
    Check("Home section items load for a server section",
        resumeSection?.Items is { Count: > 0 } && resumeSection.Items[0].Name == "Stub Movie",
        $"count={resumeSection?.Items?.Count}");

    var nextUp = sectionApi.GetNextUpAsync(5).GetAwaiter().GetResult();
    Check("Next Up loads through the official client",
        nextUp?.Items is { Count: > 0 } && nextUp.Items[0].Name == "Pilot", $"count={nextUp?.Items?.Count}");

    var latest = sectionApi.GetLatestItemsAsync(5).GetAwaiter().GetResult();
    Check("Latest items load through Users/{userId}/Items/Latest",
        latest?.Items is { Count: > 0 } && latest.Items[0].Name == "Stub Movie", $"count={latest?.Items?.Count}");
}

Console.WriteLine();
Console.WriteLine("== Connection manager hardening (Emby protocol stub) ==");
using (var hardeningStub = new StubEmbyServer())
{
    var hardDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests",
        "hardening-" + Guid.NewGuid().ToString("N"));
    var hardLogger = new AppLogger(hardDir);
    var hardSettings = new SettingsManager(hardLogger, hardDir);
    var hardProfile = new ServerProfile
    {
        Name = "Hardening", Url = hardeningStub.Url, AuthMethod = AuthMethod.AccessToken,
        UserId = StubEmbyServer.UserId
    };
    hardSettings.AddOrUpdateProfile(hardProfile);
    hardSettings.SaveCredentials(new CredentialBundle { ProfileId = hardProfile.Id, AccessToken = StubEmbyServer.ValidToken });

    using var hardConnection = new ConnectionManager(hardSettings, hardLogger);
    var restored = hardConnection.RestoreAsync().GetAwaiter().GetResult();
    Check("Stub profile connects through server preflight and token auth",
        restored.Success && hardConnection.IsConnected, restored.Error);

    var dupWrong = hardConnection.ConnectAsync(hardProfile, "wrong-token").GetAwaiter().GetResult();
    Check("Duplicate connect with an invalid secret is rejected",
        !dupWrong.Success && dupWrong.Issue == AuthIssue.InvalidCredential, dupWrong.Error);

    var dupRight = hardConnection.ConnectAsync(hardProfile, StubEmbyServer.ValidToken).GetAwaiter().GetResult();
    Check("Duplicate connect with the valid secret reuses the session",
        dupRight.Success && hardConnection.IsConnected,
        $"{dupRight.Error} | issue={dupRight.Issue} state={hardConnection.State} connected={hardConnection.IsConnected} tokenMatch={hardConnection.Api?.Token == StubEmbyServer.ValidToken}");

    var cancelledCts = new CancellationTokenSource();
    cancelledCts.Cancel();
    var wasCancelled = false;
    try
    {
        hardConnection.ConnectAsync(hardProfile, StubEmbyServer.ValidToken, cancelledCts.Token)
            .GetAwaiter().GetResult();
    }
    catch (OperationCanceledException) { wasCancelled = true; }
    Check("A cancelled connection attempt stops promptly", wasCancelled);

    hardConnection.DisconnectAsync().GetAwaiter().GetResult();
    try { Directory.Delete(hardDir, true); } catch { /* best effort */ }
}

Console.WriteLine();
Console.WriteLine("== Profile persistence & isolation ==");
var profileDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "profiles-" + Guid.NewGuid().ToString("N"));
var profileLogger = new AppLogger(profileDir);
var profiles = new SettingsManager(profileLogger, profileDir);
var home = new ServerProfile { Name = "Home", Url = "http://10.0.0.5:8096", AuthMethod = AuthMethod.ApiKey };
var remote = new ServerProfile
{
    Name = "Remote", Url = "https://media.example.com:8920",
    AuthMethod = AuthMethod.UserPassword, Username = "bob"
};
profiles.AddOrUpdateProfile(home);
profiles.AddOrUpdateProfile(remote);
profiles.SaveCredentials(new CredentialBundle { ProfileId = home.Id, ApiKey = "key-one" });
profiles.SaveCredentials(new CredentialBundle { ProfileId = remote.Id, Password = "pw-two", AccessToken = "tok-two" });
profiles.SetActiveProfile(home.Id);

var reloaded = new SettingsManager(profileLogger, profileDir);
Check("Multiple connection profiles persist", reloaded.Current.Profiles.Count == 2);
Check("The active profile persists", reloaded.ActiveProfile?.Id == home.Id);
Check("Each profile keeps its own credentials",
    reloaded.LoadCredentials(home.Id).ApiKey == "key-one" &&
    reloaded.LoadCredentials(home.Id).Password is null &&
    reloaded.LoadCredentials(remote.Id).Password == "pw-two" &&
    reloaded.LoadCredentials(remote.Id).AccessToken == "tok-two");

reloaded.RenameProfile(remote.Id, "Family");
Check("Renaming a profile persists",
    new SettingsManager(profileLogger, profileDir).FindProfile(remote.Id)?.Name == "Family");

var duplicate = reloaded.DuplicateProfile(home.Id);
Check("Duplicating a profile copies configuration with a fresh DeviceId and no credentials",
    duplicate is not null && duplicate.Id != home.Id &&
    duplicate.DeviceId != home.DeviceId &&
    reloaded.LoadCredentials(duplicate!.Id).ApiKey is null &&
    !duplicate.RememberCredentials &&
    duplicate.Name.Contains("(copy)"));

reloaded.SetDefaultProfile(remote.Id);
Check("Exactly one default profile exists",
    reloaded.Current.Profiles.Count(p => p.IsDefault) == 1 && reloaded.FindProfile(remote.Id)!.IsDefault);

reloaded.RemoveProfile(home.Id);
var afterDelete = new SettingsManager(profileLogger, profileDir);
Check("Deleting a profile removes it and its secret",
    afterDelete.FindProfile(home.Id) is null && afterDelete.LoadCredentials(home.Id).ApiKey is null);
try { Directory.Delete(profileDir, true); } catch { /* best effort */ }

Console.WriteLine();
Console.WriteLine("== Settings backup & unreadable-config preservation ==");
{
    var backupDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "settings-backup-" + Guid.NewGuid().ToString("N"));
    var backupLogger = new AppLogger(backupDir);
    var backupSettings = new SettingsManager(backupLogger, backupDir);
    backupSettings.AddOrUpdateProfile(new ServerProfile { Name = "First", Url = "http://127.0.0.1:8096" });
    backupSettings.AddOrUpdateProfile(new ServerProfile { Name = "Second", Url = "http://127.0.0.1:8097" });
    var backupFile = Path.Combine(backupDir, "settings.json.bak");
    Check("Saving settings keeps a last-known-good backup",
        File.Exists(backupFile) && File.ReadAllText(backupFile).Contains("First", StringComparison.Ordinal));
    File.WriteAllText(Path.Combine(backupDir, "settings.json"), "{ not valid json !!");
    var recoveredSettings = new SettingsManager(backupLogger, backupDir);
    Check("Unreadable settings.json is preserved and the backup is restored instead of silently starting empty",
        !recoveredSettings.SettingsLoadFailed &&
        recoveredSettings.Current.Profiles.Any(p => p.Name == "First") &&
        Directory.GetFiles(backupDir, "settings.json.corrupt-*").Length == 1);
    try { Directory.Delete(backupDir, true); } catch { /* best effort */ }
}

Console.WriteLine();
Console.WriteLine("== Session restore ==");
using (var stub = new StubEmbyServer())
{
    var restoreDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "restore-" + Guid.NewGuid().ToString("N"));
    var restoreLogger = new AppLogger(restoreDir);
    var restoreSettings = new SettingsManager(restoreLogger, restoreDir);

    var saved = new ServerProfile
    {
        Name = "Restore", Url = stub.Url, AuthMethod = AuthMethod.AccessToken, UserId = StubEmbyServer.UserId
    };
    restoreSettings.AddOrUpdateProfile(saved);
    restoreSettings.SaveCredentials(new CredentialBundle
    {
        ProfileId = saved.Id, AccessToken = StubEmbyServer.ValidToken
    });

    using (var connection = new ConnectionManager(restoreSettings, restoreLogger))
    {
        var restored = connection.RestoreAsync().GetAwaiter().GetResult();
        Check("A valid saved token restores the session",
            restored.Success && connection.IsConnected &&
            connection.State == ConnectionStatus.Connected, restored.Error);
        connection.DisconnectAsync().GetAwaiter().GetResult();
        Check("Disconnecting preserves the saved profile",
            restoreSettings.FindProfile(saved.Id) is not null);
        Check("Disconnecting keeps the saved credential for a later reconnect",
            restoreSettings.LoadCredentials(saved.Id).AccessToken == StubEmbyServer.ValidToken);
    }

    var expired = new ServerProfile { Name = "Expired", Url = stub.Url, AuthMethod = AuthMethod.AccessToken };
    restoreSettings.AddOrUpdateProfile(expired);
    restoreSettings.SaveCredentials(new CredentialBundle { ProfileId = expired.Id, AccessToken = "revoked" });
    using (var connection = new ConnectionManager(restoreSettings, restoreLogger))
    {
        var result = connection.RestoreAsync().GetAwaiter().GetResult();
        Check("An expired token is not reported as success",
            !result.Success && result.Issue == AuthIssue.InvalidCredential, result.Error);
    }
    Check("An expired token keeps the profile for re-authentication",
        restoreSettings.FindProfile(expired.Id) is not null &&
        expired.LastStatus == ConnectionStatus.InvalidCredentials);

    var offline = new ServerProfile
    {
        Name = "Offline", Url = $"http://127.0.0.1:{FreePort()}", AuthMethod = AuthMethod.AccessToken
    };
    restoreSettings.AddOrUpdateProfile(offline);
    restoreSettings.SaveCredentials(new CredentialBundle { ProfileId = offline.Id, AccessToken = "stored" });
    using (var connection = new ConnectionManager(restoreSettings, restoreLogger))
    {
        var result = connection.RestoreAsync().GetAwaiter().GetResult();
        Check("An unreachable server is reported separately",
            !result.Success && result.Issue is AuthIssue.ServerUnreachable or AuthIssue.Timeout,
            result.Issue.ToString());
    }
    Check("An unreachable server keeps its profile and credential",
        restoreSettings.FindProfile(offline.Id) is not null &&
        restoreSettings.LoadCredentials(offline.Id).AccessToken == "stored" &&
        offline.LastStatus == ConnectionStatus.ServerUnreachable);

    // Retry after the server becomes reachable again.
    var latePort = FreePort();
    var delayed = new ServerProfile
    {
        Name = "Delayed", Url = $"http://127.0.0.1:{latePort}", AuthMethod = AuthMethod.AccessToken,
        UserId = StubEmbyServer.UserId
    };
    restoreSettings.AddOrUpdateProfile(delayed);
    restoreSettings.SaveCredentials(new CredentialBundle { ProfileId = delayed.Id, AccessToken = StubEmbyServer.ValidToken });
    using (var connection = new ConnectionManager(restoreSettings, restoreLogger))
    {
        var first = connection.RestoreAsync().GetAwaiter().GetResult();
        Check("Failed restore keeps the saved token for a later retry",
            !first.Success &&
            restoreSettings.LoadCredentials(delayed.Id).AccessToken == StubEmbyServer.ValidToken &&
            !connection.IsConnected, first.Error);
        using var lateStub = new StubEmbyServer(latePort);
        var retry = connection.RestoreAsync().GetAwaiter().GetResult();
        Check("Retry after the server becomes available reconnects with the saved token",
            retry.Success && connection.IsConnected && connection.User?.Id == StubEmbyServer.UserId &&
            connection.Profile?.Id == delayed.Id &&
            restoreSettings.FindProfile(delayed.Id)?.LastStatus == ConnectionStatus.Connected,
            $"{retry.Error} issue={retry.Issue}");
        connection.DisconnectAsync().GetAwaiter().GetResult();
    }

    // Logout preserves the saved account; switching between two saved accounts updates the active context.
    using (var stubA = new StubEmbyServer())
    using (var stubB = new StubEmbyServer())
    {
        var switchDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "switch-" + Guid.NewGuid().ToString("N"));
        var switchLogger = new AppLogger(switchDir);
        var switchSettings = new SettingsManager(switchLogger, switchDir);
        var profileA = new ServerProfile { Name = "Account A", Url = stubA.Url, AuthMethod = AuthMethod.AccessToken, UserId = StubEmbyServer.UserId };
        var profileB = new ServerProfile { Name = "Account B", Url = stubB.Url, AuthMethod = AuthMethod.AccessToken, UserId = StubEmbyServer.UserId };
        switchSettings.AddOrUpdateProfile(profileA);
        switchSettings.SaveCredentials(new CredentialBundle { ProfileId = profileA.Id, AccessToken = StubEmbyServer.ValidToken });
        switchSettings.AddOrUpdateProfile(profileB);
        switchSettings.SaveCredentials(new CredentialBundle { ProfileId = profileB.Id, AccessToken = StubEmbyServer.ValidToken });
        switchSettings.SetActiveProfile(profileA.Id);
        using var switchConnection = new ConnectionManager(switchSettings, switchLogger);
        var start = switchConnection.RestoreAsync().GetAwaiter().GetResult();
        Check("First saved account restores and selects its endpoint",
            start.Success && switchConnection.Profile?.Id == profileA.Id &&
            switchConnection.Api?.BaseUrl == stubA.Url && switchConnection.User?.Id == StubEmbyServer.UserId,
            start.Error);
        var switchedB = switchConnection.ReconnectAsync(profileB).GetAwaiter().GetResult();
        Check("Switching to a second saved account updates session and server context",
            switchedB.Success && switchConnection.Profile?.Id == profileB.Id &&
            switchConnection.Api?.BaseUrl == stubB.Url &&
            switchSettings.Current.ActiveProfileId == profileB.Id,
            switchedB.Error);
        var switchedA = switchConnection.ReconnectAsync(profileA).GetAwaiter().GetResult();
        Check("Switching back restores the original saved account",
            switchedA.Success && switchConnection.Profile?.Id == profileA.Id &&
            switchConnection.Api?.BaseUrl == stubA.Url,
            switchedA.Error);
        switchConnection.DisconnectAsync(revokeToken: false, clearSecrets: false).GetAwaiter().GetResult();
        Check("Logout clears the active session but preserves saved account credentials",
            !switchConnection.IsConnected && switchConnection.Profile is null &&
            switchSettings.Current.Profiles.Count == 2 &&
            switchSettings.LoadCredentials(profileA.Id).AccessToken == StubEmbyServer.ValidToken &&
            switchSettings.LoadCredentials(profileB.Id).AccessToken == StubEmbyServer.ValidToken);
        try { Directory.Delete(switchDir, true); } catch { /* best effort */ }
    }

    try { Directory.Delete(restoreDir, true); } catch { /* best effort */ }
}

Console.WriteLine();
Console.WriteLine("== Saved endpoint recovery & server identity verification ==");
using (var recStub = new StubEmbyServer())
{
    var recDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "recovery-" + Guid.NewGuid().ToString("N"));
    var recLogger = new AppLogger(recDir);
    var recSettings = new SettingsManager(recLogger, recDir);
    recSettings.Current.HttpTimeoutSeconds = 5;
    recSettings.Save();

    using var udpListener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var udpPort = ((IPEndPoint)udpListener.Client.LocalEndPoint!).Port;
    var recDiscovery = new ServerDiscoveryService(recLogger,
        new IPEndPoint(IPAddress.Loopback, udpPort), IPAddress.Any);
    using var udpCts = new CancellationTokenSource();
    var probes = 0;
    var responder = Task.Run(async () =>
    {
        while (!udpCts.IsCancellationRequested)
        {
            try
            {
                var received = await udpListener.ReceiveAsync(udpCts.Token);
                Interlocked.Increment(ref probes);
                var reply = Encoding.UTF8.GetBytes(
                    "{\"Name\":\"Stub Emby\",\"Id\":\"" + StubEmbyServer.ServerId +
                    "\",\"Address\":\"127.0.0.1:" + recStub.Port + "\"}");
                await udpListener.SendAsync(reply, reply.Length, received.RemoteEndPoint);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
        }
    });

    try
    {
        // 1. Stale saved IP -> discovery matches the stable Emby server id -> saved token reused.
        var staleProfile = new ServerProfile
        {
            Name = "Stale IP", Url = $"http://127.0.0.1:{FreePort()}",
            AuthMethod = AuthMethod.AccessToken, ServerId = StubEmbyServer.ServerId,
            UserId = StubEmbyServer.UserId, Username = StubEmbyServer.Username
        };
        recSettings.AddOrUpdateProfile(staleProfile);
        recSettings.SaveCredentials(new CredentialBundle
        {
            ProfileId = staleProfile.Id, AccessToken = StubEmbyServer.ValidToken
        });
        using (var recConnection = new ConnectionManager(recSettings, recLogger, discoveryService: recDiscovery))
        {
            var result = recConnection.RestoreAsync().GetAwaiter().GetResult();
            Check("Saved connection recovers a changed endpoint via discovery matching the stable server id",
                result.Success && recConnection.IsConnected &&
                recSettings.FindProfile(staleProfile.Id)?.Url == recStub.Url &&
                recConnection.User?.Id == StubEmbyServer.UserId,
                $"success={result.Success} issue={result.Issue} error={result.Error} url={recSettings.FindProfile(staleProfile.Id)?.Url}");
            Check("Recovered connection keeps the saved user and token context",
                recConnection.Api?.Token == StubEmbyServer.ValidToken &&
                recConnection.User?.Name == StubEmbyServer.Username &&
                recConnection.Profile?.ServerId == StubEmbyServer.ServerId);
            var logText = File.Exists(recLogger.LogPath) ? File.ReadAllText(recLogger.LogPath) : string.Empty;
            Check("Endpoint recovery logs verified identity without leaking the access token",
                logText.Contains("endpoint verified", StringComparison.OrdinalIgnoreCase) &&
                !logText.Contains(StubEmbyServer.ValidToken, StringComparison.Ordinal));
            recConnection.DisconnectAsync().GetAwaiter().GetResult();
        }

        // 2. Discovery silent -> local loopback fallback with verified identity.
        using var silentListener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var silentPort = ((IPEndPoint)silentListener.Client.LocalEndPoint!).Port;
        var silentDiscovery = new ServerDiscoveryService(recLogger,
            new IPEndPoint(IPAddress.Loopback, silentPort), IPAddress.Any);
        var loopProfile = new ServerProfile
        {
            Name = "Stale Local", Url = $"http://127.0.0.2:{recStub.Port}",
            AuthMethod = AuthMethod.AccessToken, ServerId = StubEmbyServer.ServerId,
            UserId = StubEmbyServer.UserId
        };
        recSettings.AddOrUpdateProfile(loopProfile);
        recSettings.SaveCredentials(new CredentialBundle
        {
            ProfileId = loopProfile.Id, AccessToken = StubEmbyServer.ValidToken
        });
        using (var loopConnection = new ConnectionManager(recSettings, recLogger, discoveryService: silentDiscovery))
        {
            var result = loopConnection.RestoreAsync().GetAwaiter().GetResult();
            Check("Stale local address falls back to a verified loopback endpoint and restores the saved token",
                result.Success && loopConnection.IsConnected &&
                recSettings.FindProfile(loopProfile.Id)?.Url == recStub.Url,
                $"success={result.Success} issue={result.Issue} error={result.Error} url={recSettings.FindProfile(loopProfile.Id)?.Url}");
            loopConnection.DisconnectAsync().GetAwaiter().GetResult();
        }

        // 3. Endpoint returning a different stable server id must not receive credentials.
        var wrongIdProfile = new ServerProfile
        {
            Name = "Wrong Identity", Url = recStub.Url, AuthMethod = AuthMethod.AccessToken,
            ServerId = "different-server-id", UserId = StubEmbyServer.UserId
        };
        recSettings.AddOrUpdateProfile(wrongIdProfile);
        recSettings.SaveCredentials(new CredentialBundle
        {
            ProfileId = wrongIdProfile.Id, AccessToken = StubEmbyServer.ValidToken
        });
        var requestsBefore = recStub.Requests.Count;
        using (var mismatchConnection = new ConnectionManager(recSettings, recLogger, discoveryService: recDiscovery))
        {
            var result = mismatchConnection.RestoreAsync().GetAwaiter().GetResult();
            var newRequests = recStub.Requests.Skip(requestsBefore).ToList();
            Check("A server with a different stable id is rejected before credentials are sent",
                !result.Success && result.Issue == AuthIssue.ServerIdentityMismatch &&
                !mismatchConnection.IsConnected &&
                newRequests.All(r => !r.Path.Contains("AuthenticateByName", StringComparison.OrdinalIgnoreCase) &&
                                     !r.Path.Equals("/System/Info", StringComparison.OrdinalIgnoreCase)),
                $"issue={result.Issue} error={result.Error} paths={string.Join(",", newRequests.Select(r => r.Path))}");
            Check("Identity mismatch preserves the saved endpoint and credential",
                recSettings.FindProfile(wrongIdProfile.Id)?.Url == recStub.Url &&
                recSettings.LoadCredentials(wrongIdProfile.Id).AccessToken == StubEmbyServer.ValidToken &&
                wrongIdProfile.LastStatus == ConnectionStatus.ServerIdentityMismatch);
        }

        // 4. Concurrent restore attempts share one recovery/discovery pass.
        var concurrentProfile = new ServerProfile
        {
            Name = "Concurrent", Url = $"http://127.0.0.1:{FreePort()}",
            AuthMethod = AuthMethod.AccessToken, ServerId = StubEmbyServer.ServerId,
            UserId = StubEmbyServer.UserId
        };
        recSettings.AddOrUpdateProfile(concurrentProfile);
        recSettings.SaveCredentials(new CredentialBundle
        {
            ProfileId = concurrentProfile.Id, AccessToken = StubEmbyServer.ValidToken
        });
        var probesBefore = Volatile.Read(ref probes);
        using (var concurrentConnection = new ConnectionManager(recSettings, recLogger, discoveryService: recDiscovery))
        {
            var t1 = concurrentConnection.RestoreAsync();
            var t2 = concurrentConnection.RestoreAsync();
            Task.WhenAll(t1, t2).GetAwaiter().GetResult();
            var probesUsed = Volatile.Read(ref probes) - probesBefore;
            Check("Concurrent restore attempts share one discovery/recovery pass",
                t1.Result.Success && t2.Result.Success && concurrentConnection.IsConnected && probesUsed == 1,
                $"p1={t1.Result.Success} p2={t2.Result.Success} connected={concurrentConnection.IsConnected} probes={probesUsed}");
            concurrentConnection.DisconnectAsync().GetAwaiter().GetResult();
        }
    }
    finally
    {
        udpCts.Cancel();
        try { udpListener.Dispose(); } catch { /* best effort */ }
        try { responder.Wait(500); } catch { /* best effort */ }
        try { Directory.Delete(recDir, true); } catch { /* best effort */ }
    }
}

Console.WriteLine();
Console.WriteLine("== Playback negotiation & session (Emby protocol stub) ==");
using (var playbackStub = new StubEmbyServer())
{
    var pbLogDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "playback-" + Guid.NewGuid().ToString("N"));
    var pbLogger = new AppLogger(pbLogDir);
    using var pbApi = new EmbyApiClient(playbackStub.Url, "tests-device", pbLogger, 8);
    var pbAuth = pbApi.AuthenticateApiKeyAsync(StubEmbyServer.ValidApiKey, StubEmbyServer.UserId).GetAwaiter().GetResult();
    Check("Playback test API authenticates", pbAuth.Success, pbAuth.Error);

    var resolver = new MediaSourceResolver(pbApi, pbLogger);
    var playbackPrefs = new PlaybackPreferences();
    var negotiateItem = new BaseItemDto
    {
        Id = "item-1",
        Name = "Stub Movie",
        Type = "Movie",
        MediaType = "Video",
        MediaSources = new List<MediaSourceInfo> { new() { Id = "old-source", Container = "mkv" } }
    };
    var negotiated = resolver.ResolveAsync(negotiateItem, playbackPrefs).GetAwaiter().GetResult();
    Check("PlaybackInfo negotiation produces a direct-stream source",
        negotiated is not null &&
        negotiated.Method == PlayMethod.DirectStream &&
        negotiated.Url.StartsWith(playbackStub.Url + "/videos/item-1/stream.mkv", StringComparison.OrdinalIgnoreCase) &&
        negotiated.Url.Contains("api_key=", StringComparison.OrdinalIgnoreCase),
        negotiated?.Url);
    Check("PlaybackInfo PlaySessionId and track defaults are propagated",
        negotiated is not null &&
        negotiated.PlaySessionId == "pi-session-123" &&
        negotiated.DefaultAudioIndex == 1 &&
        negotiated.DefaultSubtitleIndex == 2 &&
        negotiated.AudioTracks.Count == 1 &&
        negotiated.SubtitleTracks.Count == 1 &&
        negotiated.SubtitleTracks[0].ExternalUrl is { } subUrl &&
        subUrl.Contains("/Videos/item-1/source-pi/Subtitles/2/Stream.srt") &&
        subUrl.Contains("api_key=", StringComparison.OrdinalIgnoreCase),
        negotiated?.PlaySessionId);
    Check("PlaybackInfo chapters come from the server response",
        negotiated is not null && negotiated.Chapters.Count == 2 &&
        negotiated.Chapters[1].Name == "Scene" &&
        negotiated.Chapters[1].StartTicks == 300000000);
    var piRequest = playbackStub.Requests.LastOrDefault(r =>
        r.Method == "POST" && r.Path.Equals("/Items/item-1/PlaybackInfo", StringComparison.OrdinalIgnoreCase));
    Check("PlaybackInfo sends the LibVLC DeviceProfile body",
        piRequest.Path is not null &&
        piRequest.Body.Contains("DeviceProfile", StringComparison.Ordinal) &&
        piRequest.Body.Contains("DirectPlayProfiles", StringComparison.Ordinal) &&
        piRequest.Body.Contains("TranscodingProfiles", StringComparison.Ordinal),
        piRequest.Body.Length > 200 ? piRequest.Body[..200] : piRequest.Body);

    var transcoded = resolver.ResolveAsync(negotiateItem, playbackPrefs, forceTranscode: true).GetAwaiter().GetResult();
    Check("Forced transcode selects the server TranscodingUrl",
        transcoded is not null && transcoded.Method == PlayMethod.Transcode && transcoded.IsTranscode &&
        transcoded.Url.Contains("/videos/item-1/master.m3u8") &&
        transcoded.Url.Contains("api_key=", StringComparison.OrdinalIgnoreCase),
        transcoded?.Url);

    var fallbackItem = new BaseItemDto
    {
        Id = "item-fallback",
        Name = "Fallback Movie",
        Type = "Movie",
        MediaType = "Video",
        MediaSources = new List<MediaSourceInfo>
        {
            new()
            {
                Id = "source-f", Container = "mkv", RunTimeTicks = 72_000_000_000,
                SupportsDirectStream = true, SupportsTranscoding = true
            }
        }
    };
    var fallback = resolver.ResolveAsync(fallbackItem, playbackPrefs).GetAwaiter().GetResult();
    Check("PlaybackInfo failure falls back to the documented stream endpoint",
        fallback is not null &&
        fallback.Url.Contains("/Videos/item-fallback/stream.mkv?", StringComparison.OrdinalIgnoreCase) &&
        fallback.Url.Contains("Static=true") &&
        fallback.Url.Contains("MediaSourceId=source-f") &&
        fallback.Url.Contains("api_key=", StringComparison.OrdinalIgnoreCase) &&
        !fallback.Url.Contains("/Items/", StringComparison.OrdinalIgnoreCase) &&
        fallback.PlaySessionId is null,
        fallback?.Url);

    var sessionDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "session-" + Guid.NewGuid().ToString("N"));
    var sessionSettings = new SettingsManager(pbLogger, sessionDir);
    using var session = new PlaybackSessionManager(pbApi, pbLogger, sessionSettings);
    var sessionSource = new PlaybackSource
    {
        ItemId = "item-1",
        MediaSourceId = "source-pi",
        PlaySessionId = "pi-session-123",
        Method = PlayMethod.DirectStream,
        RunTimeTicks = 72_000_000_000
    };
    session.StartAsync(negotiateItem, sessionSource, 0, null, CancellationToken.None, 80, false)
        .GetAwaiter().GetResult();
    session.PushStatusAsync(new PlaybackStatusSnapshot
    {
        State = PlaybackStateKind.Paused, PositionTicks = 500_000_000,
        DurationTicks = 72_000_000_000, VolumeLevel = 80, IsMuted = false, CanSeek = true
    }).GetAwaiter().GetResult();
    session.SetVolumeAsync(55, false).GetAwaiter().GetResult();
    session.StopAsync(1_230_000_000, false).GetAwaiter().GetResult();
    Check("Playback session reports use the negotiated PlaySessionId",
        playbackStub.Requests.Any(r => r.Path == "/Sessions/Playing" &&
            r.Body.Contains("pi-session-123")) &&
        playbackStub.Requests.Any(r => r.Path == "/Sessions/Playing/Progress" &&
            r.Body.Contains("pi-session-123")) &&
        playbackStub.Requests.Any(r => r.Path == "/Sessions/Playing/Stopped" &&
            r.Body.Contains("pi-session-123") && r.Body.Contains("1230000000")),
        "start/progress/stop bodies");
    Check("Playback session reports pause and volume events",
        playbackStub.Requests.Any(r => r.Path == "/Sessions/Playing/Progress" &&
            r.Body.Contains("Pause", StringComparison.OrdinalIgnoreCase)) &&
        playbackStub.Requests.Any(r => r.Path == "/Sessions/Playing/Progress" &&
            r.Body.Contains("VolumeChange", StringComparison.OrdinalIgnoreCase) &&
            r.Body.Contains("55")),
        "pause/volume events");
    Check("Playback session stop is reported once and closes the session",
        !session.HasSession &&
        playbackStub.Requests.Count(r => r.Path == "/Sessions/Playing/Stopped") == 1);
}

Console.WriteLine();
Console.WriteLine("== External player playback & next/previous swap (Emby protocol stub) ==");
using (var extStub = new StubEmbyServer())
{
    var extRoot = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "external-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(extRoot);
    var extLogger = new AppLogger(Path.Combine(extRoot, "logs"));
    using var extApi = new EmbyApiClient(extStub.Url, "tests-device", extLogger, 8);
    var extAuth = extApi.AuthenticateApiKeyAsync(StubEmbyServer.ValidApiKey, StubEmbyServer.UserId).GetAwaiter().GetResult();
    Check("External playback test API authenticates", extAuth.Success, extAuth.Error);

    var mediaA = Path.Combine(extRoot, "a.mkv");
    var mediaB = Path.Combine(extRoot, "b.mkv");
    var mediaC = Path.Combine(extRoot, "c.mkv");
    File.WriteAllText(mediaA, "stub");
    File.WriteAllText(mediaB, "stub");
    File.WriteAllText(mediaC, "stub");
    var playedLog = Path.Combine(extRoot, "played.txt");
    BaseItemDto ExtMovie(string id, string name, string path) => new()
    {
        Id = id,
        Name = name,
        Type = "Movie",
        MediaType = "Video",
        RunTimeTicks = 60_000_000_000,
        MediaSources = new List<MediaSourceInfo> { new() { Id = "src-" + id, Path = path, RunTimeTicks = 60_000_000_000 } }
    };
    var movieA = ExtMovie("ext-a", "First", mediaA);
    var movieB = ExtMovie("ext-b", "Second", mediaB);
    var movieC = ExtMovie("ext-c", "Third", mediaC);

    var extSettings = new SettingsManager(extLogger, Path.Combine(extRoot, "settings"));
    extSettings.Current.Playback.UseInternalVideoPlayer = false;
    extSettings.Current.Players.DefaultPlayer = PreferredPlayer.Custom;
    extSettings.Current.Players.PlaybackMode = PlaybackMode.Auto;
    extSettings.Current.Players.CustomExecutable = Path.Combine(Environment.SystemDirectory, "cmd.exe");
    extSettings.Current.Players.CustomArguments = $"/c echo {{path}}>>{playedLog} & ping -n 4 127.0.0.1 >nul";
    extSettings.Current.ProgressIntervalSeconds = 30;
    using var extWs = new WebSocketManager(extApi, extLogger, "tests-device");
    using var extPlayback = new PlaybackManager(extApi, extWs, extLogger, extSettings);
    var recordingEngine = new RecordingPlaybackEngine();
    extPlayback.RegisterEngine(recordingEngine);

    var extStarted = extPlayback.StartWithOptionsAsync(movieB, null, null, null, null, false,
        CancellationToken.None, new[] { movieA, movieB, movieC }).GetAwaiter().GetResult();
    Check("Videos use the external player when the internal video player is disabled",
        extStarted && extPlayback.IsExternalPlayback && recordingEngine.PlayCalls == 0 &&
        extPlayback.CurrentItem?.Id == "ext-b",
        $"started={extStarted} external={extPlayback.IsExternalPlayback} engineCalls={recordingEngine.PlayCalls}");
    Check("External playback first item reaches the external player",
        WaitUntil(() => File.Exists(playedLog) && File.ReadAllLines(playedLog).Length >= 1) &&
        File.ReadAllLines(playedLog)[0].Contains("b.mkv", StringComparison.OrdinalIgnoreCase),
        File.Exists(playedLog) ? string.Join(" | ", File.ReadAllLines(playedLog)) : "no played log");
    Check("External playback exposes next and previous queue neighbours",
        extPlayback.CanGoAdjacentAsync(1).GetAwaiter().GetResult() &&
        extPlayback.CanGoAdjacentAsync(-1).GetAwaiter().GetResult() &&
        !extPlayback.CanGoAdjacentAsync(2).GetAwaiter().GetResult());

    var swappedNext = extPlayback.GoAdjacentAsync(1).GetAwaiter().GetResult();
    Check("Next swaps external player content to the next item",
        swappedNext && extPlayback.CurrentItem?.Id == "ext-c" &&
        WaitUntil(() => File.Exists(playedLog) && File.ReadAllLines(playedLog).Length >= 2) &&
        File.ReadAllLines(playedLog)[1].Contains("c.mkv", StringComparison.OrdinalIgnoreCase),
        File.Exists(playedLog) ? string.Join(" | ", File.ReadAllLines(playedLog)) : "no played log");
    Check("Next is unavailable at the end of the external queue",
        !extPlayback.CanGoAdjacentAsync(1).GetAwaiter().GetResult() &&
        !extPlayback.GoAdjacentAsync(1).GetAwaiter().GetResult() &&
        extPlayback.CurrentItem?.Id == "ext-c");

    var swappedPrevious = extPlayback.GoAdjacentAsync(-1).GetAwaiter().GetResult();
    Check("Previous swaps external player content back to the previous item",
        swappedPrevious && extPlayback.CurrentItem?.Id == "ext-b" &&
        WaitUntil(() => File.Exists(playedLog) && File.ReadAllLines(playedLog).Length >= 3) &&
        File.ReadAllLines(playedLog)[2].Contains("b.mkv", StringComparison.OrdinalIgnoreCase),
        File.Exists(playedLog) ? string.Join(" | ", File.ReadAllLines(playedLog)) : "no played log");
    Check("Emby playback reports are sent for each swapped external item",
        extStub.Requests.Any(r => r.Path == "/Sessions/Playing" && r.Body.Contains("ext-b")) &&
        extStub.Requests.Any(r => r.Path == "/Sessions/Playing" && r.Body.Contains("ext-c")) &&
        extStub.Requests.Count(r => r.Path == "/Sessions/Playing/Stopped") >= 2,
        "start/stop reports across swaps");
    extPlayback.StopAsync().GetAwaiter().GetResult();
    Check("Stopping external playback closes the session and queue",
        !extPlayback.IsExternalPlayback && extPlayback.ExternalQueue.Count == 0 &&
        extPlayback.CurrentItem is null &&
        !extPlayback.CanGoAdjacentAsync(1).GetAwaiter().GetResult());
}

Console.WriteLine();
Console.WriteLine("== PotPlayer, remote player settings & PiP layout ==");
{
    var potDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "potplayer-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(potDir);
    var potLogger = new AppLogger(Path.Combine(potDir, "logs"));
    var fakePotExe = Path.Combine(potDir, "PotPlayerMini64.exe");
    File.WriteAllText(fakePotExe, "stub-potplayer");
    Check("PotPlayer is the default recommended player with the official download link",
        new PlayerSettings().DefaultPlayer == PreferredPlayer.PotPlayer &&
        PlayerFactory.RecommendedPreferredPlayer == PreferredPlayer.PotPlayer &&
        PlayerFactory.PotPlayerDownloadUrl == "https://potplayer.tv/" &&
        PlayerFactory.DisplayName(PlayerKind.PotPlayer).Contains("PotPlayer", StringComparison.OrdinalIgnoreCase));
    Check("PotPlayer executable detection accepts known candidate paths",
        PlayerFactory.DetectExecutable(PlayerKind.PotPlayer, new[] { fakePotExe }) == fakePotExe);
    var potArgs = PotPlayerAdapter.BuildArguments(new PlayerSettings(), "http://emby/video?api_key=abc", 900_000_000, false);
    Check("PotPlayer launch arguments pass the authenticated URL and resume position",
        potArgs.Count == 2 && potArgs[0] == "http://emby/video?api_key=abc" && potArgs[1] == "/seek=90",
        string.Join(" ", potArgs));
    var potReuseArgs = PotPlayerAdapter.BuildArguments(
        new PlayerSettings { PotPlayerArguments = "/new /fullscreen" }, "http://emby/next", 0, true);
    Check("PotPlayer reuse switches with /current and never forces /new",
        potReuseArgs.Contains("/current") && potReuseArgs.Contains("/fullscreen") &&
        !potReuseArgs.Contains("/new"), string.Join(" ", potReuseArgs));
    Check("Player adapters report instance reuse capability accurately",
        new PotPlayerAdapter(new PlayerSettings()).SupportsInstanceReuse &&
        new VlcAdapter(new PlayerSettings()).SupportsInstanceReuse &&
        new MpvAdapter(new PlayerSettings()).SupportsInstanceReuse &&
        !new MpcHcAdapter(new PlayerSettings()).SupportsInstanceReuse &&
        !new CustomPlayerAdapter(new PlayerSettings()).SupportsInstanceReuse);

    var potLog = Path.Combine(potDir, "pot.log");
    var potSettings = new SettingsManager(potLogger, Path.Combine(potDir, "settings"));
    potSettings.Current.Players.PotPlayerExecutable = Path.Combine(Environment.SystemDirectory, "cmd.exe");
    potSettings.Current.Players.PotPlayerArguments = $"/c echo {{url}}>>{potLog} & ping -n 4 127.0.0.1 >nul";
    using var potAdapter = new PotPlayerAdapter(potSettings.Current.Players);
    var potFirst = potAdapter.PlayAsync("http://emby/a?api_key=t", 0).GetAwaiter().GetResult();
    var potFirstLogged = WaitUntil(() => File.Exists(potLog) && File.ReadAllLines(potLog).Length >= 1);
    var potSecond = potAdapter.ReplaceAsync("http://emby/b?api_key=t", 0).GetAwaiter().GetResult();
    var potSecondLogged = WaitUntil(() => File.Exists(potLog) && File.ReadAllLines(potLog).Length >= 2);
    var potLines = File.Exists(potLog) ? File.ReadAllLines(potLog) : Array.Empty<string>();
    Check("PotPlayer adapter launches initial media and hands off swapped media without replacing its tracked process",
        potFirst && potSecond && potFirstLogged && potSecondLogged &&
        potLines[0].Contains("emby/a", StringComparison.Ordinal) &&
        potLines[1].Contains("emby/b", StringComparison.Ordinal) &&
        potAdapter.IsRunning, string.Join(" | ", potLines));
    potAdapter.StopAsync().GetAwaiter().GetResult();

    using (var potStub = new StubEmbyServer())
    {
        var ppRoot = Path.Combine(potDir, "playback");
        Directory.CreateDirectory(ppRoot);
        var ppLog = Path.Combine(ppRoot, "played.txt");
        var ppSettings = new SettingsManager(potLogger, Path.Combine(ppRoot, "settings"));
        using var ppApi = new EmbyApiClient(potStub.Url, "tests-device", potLogger, 8);
        var ppAuth = ppApi.AuthenticateApiKeyAsync(StubEmbyServer.ValidApiKey, StubEmbyServer.UserId).GetAwaiter().GetResult();
        ppSettings.Current.Playback.UseInternalVideoPlayer = false;
        ppSettings.Current.Players.DefaultPlayer = PreferredPlayer.PotPlayer;
        ppSettings.Current.Players.PlaybackMode = PlaybackMode.HttpStream;
        ppSettings.Current.Players.PotPlayerExecutable = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        ppSettings.Current.Players.PotPlayerArguments = $"/c echo {{url}}>>{ppLog} & ping -n 4 127.0.0.1 >nul";
        ppSettings.Current.ProgressIntervalSeconds = 30;
        using var ppWs = new WebSocketManager(ppApi, potLogger, "tests-device");
        using var ppPlayback = new PlaybackManager(ppApi, ppWs, potLogger, ppSettings);
        var ppEngine = new RecordingPlaybackEngine();
        ppPlayback.RegisterEngine(ppEngine);
        var audioItem = new BaseItemDto
        {
            Id = "audio-1", Name = "Song", Type = "Audio", MediaType = "Audio",
            RunTimeTicks = 180_000_000_000,
            MediaSources = new List<MediaSourceInfo> { new() { Container = "mp3", RunTimeTicks = 180_000_000_000 } }
        };
        var videoItem = new BaseItemDto
        {
            Id = "video-1", Name = "Film", Type = "Movie", MediaType = "Video",
            RunTimeTicks = 7_200_000_000,
            MediaSources = new List<MediaSourceInfo> { new() { Container = "mkv", RunTimeTicks = 7_200_000_000 } }
        };
        var audioStarted = ppPlayback.StartExternalForcedAsync(audioItem).GetAwaiter().GetResult();
        WaitUntil(() => File.Exists(ppLog) && File.ReadAllLines(ppLog).Length >= 1);
        var videoStarted = ppPlayback.StartExternalForcedAsync(videoItem).GetAwaiter().GetResult();
        WaitUntil(() => File.Exists(ppLog) && File.ReadAllLines(ppLog).Length >= 2);
        var ppLines = File.Exists(ppLog) ? File.ReadAllLines(ppLog) : Array.Empty<string>();
        Check("Audio and video selected from the library launch the external player with authenticated Emby stream URLs",
            audioStarted && videoStarted && ppAuth.Success && ppEngine.PlayCalls == 0 &&
            ppLines.Length >= 2 &&
            ppLines[0].Contains("/Items/audio-1/file?") && ppLines[0].Contains("api_key=") &&
            ppLines[1].Contains("/Items/video-1/file?") && ppLines[1].Contains("api_key=") &&
            ppPlayback.IsExternalPlayback && ppPlayback.CurrentItem?.Id == "video-1",
            string.Join(" | ", ppLines));
        Check("Replacing the current stream keeps one external playback session (audio -> video swap)",
            ppLines.Length >= 2 && ppPlayback.Session.HasSession && ppPlayback.IsExternalPlayback);
        ppPlayback.StopAsync().GetAwaiter().GetResult();

        var missingSettings = new SettingsManager(potLogger, Path.Combine(ppRoot, "missing"));
        missingSettings.Current.Players.DefaultPlayer = PreferredPlayer.PotPlayer;
        missingSettings.Current.Players.PotPlayerExecutable = @"Z:\does-not-exist\PotPlayerMini64.exe";
        using var missingPlayback = new PlaybackManager(ppApi, ppWs, potLogger, missingSettings);
        missingPlayback.RegisterEngine(ppEngine);
        var missingStarted = missingPlayback.StartExternalForcedAsync(videoItem).GetAwaiter().GetResult();
        Check("Missing PotPlayer reports a clear install/path error for Media Remote",
            !missingStarted && !string.IsNullOrWhiteSpace(missingPlayback.LastError) &&
            missingPlayback.LastError!.Contains("PotPlayer", StringComparison.OrdinalIgnoreCase) &&
            missingPlayback.LastError.Contains("potplayer.tv", StringComparison.OrdinalIgnoreCase),
            missingPlayback.LastError ?? "no error");
    }

    var rsDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "remote-player-" + Guid.NewGuid().ToString("N"));
    var rsLogger = new AppLogger(Path.Combine(rsDir, "logs"));
    var rsSettings = new SettingsManager(rsLogger, Path.Combine(rsDir, "settings"));
    var notInstalled = new RemotePlayerSettingsService(rsSettings, rsLogger, _ => null);
    var snapshot = notInstalled.GetConfiguration();
    var potOption = snapshot.Players.FirstOrDefault(p => p.Id == "PotPlayer");
    Check("Remote player settings present PotPlayer as recommended with download link and missing-player guidance",
        snapshot.RecommendedPlayer == "PotPlayer" &&
        snapshot.RecommendedDownloadUrl == "https://potplayer.tv/" &&
        potOption is { Recommended: true, Available: false, DownloadUrl: "https://potplayer.tv/", SupportsInstanceReuse: true } &&
        !snapshot.CanEnable && snapshot.Message.Contains("PotPlayer") && snapshot.Message.Contains("potplayer.tv"));
    var blocked = notInstalled.Apply(new RemotePlayerSettingsUpdate { Enabled = true, PreferredPlayer = "PotPlayer" });
    Check("Enabling external player without PotPlayer is rejected with a clear explanation and no partial save",
        !blocked.Ok && blocked.Code == "PLAYER_NOT_INSTALLED" &&
        blocked.Message.Contains("PotPlayer") && blocked.Message.Contains("https://potplayer.tv/") &&
        rsSettings.Current.Playback.UseInternalVideoPlayer);
    var badPath = notInstalled.Apply(new RemotePlayerSettingsUpdate { PotPlayerExecutable = @"Z:\missing\PotPlayerMini64.exe" });
    Check("Manual external player path is validated", !badPath.Ok && badPath.Code == "PLAYER_PATH_INVALID");
    var fakePotPath = Path.Combine(rsDir, "PotPlayerMini64.exe");
    File.WriteAllText(fakePotPath, "stub");
    var configured = notInstalled.Apply(new RemotePlayerSettingsUpdate
    {
        Enabled = true, PreferredPlayer = "PotPlayer", PotPlayerExecutable = fakePotPath
    });
    var enabledSnapshot = notInstalled.GetConfiguration();
    var reloadedPlayerSettings = new SettingsManager(rsLogger, Path.Combine(rsDir, "settings"));
    Check("Configuring PotPlayer and enabling the external player persists across reloads",
        configured.Ok && enabledSnapshot.Enabled && enabledSnapshot.CanEnable &&
        enabledSnapshot.PreferredPlayer == "PotPlayer" &&
        enabledSnapshot.Players.First(p => p.Id == "PotPlayer").Selected &&
        enabledSnapshot.Players.First(p => p.Id == "PotPlayer").Available &&
        !rsSettings.Current.Playback.UseInternalVideoPlayer &&
        reloadedPlayerSettings.Current.Players.DefaultPlayer == PreferredPlayer.PotPlayer &&
        reloadedPlayerSettings.Current.Players.PotPlayerExecutable == fakePotPath &&
        !reloadedPlayerSettings.Current.Playback.UseInternalVideoPlayer);
    var autoSettings = new SettingsManager(rsLogger, Path.Combine(rsDir, "auto-settings"));
    var autoService = new RemotePlayerSettingsService(autoSettings, rsLogger,
        kind => kind == PlayerKind.PotPlayer ? fakePotPath : null);
    var autoApplied = autoService.Apply(new RemotePlayerSettingsUpdate { Enabled = true });
    var autoSnapshot = autoService.GetConfiguration();
    Check("Automatic PotPlayer detection is used when enabling without a manual path",
        autoApplied.Ok && autoSettings.Current.Players.PotPlayerExecutable == fakePotPath &&
        autoSnapshot.Enabled && autoSnapshot.Players.First(p => p.Id == "PotPlayer").DetectedExecutable == fakePotPath);
    var disabled = notInstalled.Apply(new RemotePlayerSettingsUpdate { Enabled = false });
    Check("Disabling external player restores the internal player preference",
        disabled.Ok && rsSettings.Current.Playback.UseInternalVideoPlayer &&
        !notInstalled.GetConfiguration().Enabled);
    var fakeVlc = Path.Combine(rsDir, "vlc.exe");
    File.WriteAllText(fakeVlc, "stub");
    var vlcApplied = notInstalled.Apply(new RemotePlayerSettingsUpdate
        { Enabled = true, PreferredPlayer = "Vlc", VlcExecutable = fakeVlc });
    Check("Other external players remain configurable alongside PotPlayer",
        vlcApplied.Ok && notInstalled.GetConfiguration().PreferredPlayer == "Vlc" &&
        notInstalled.GetConfiguration().Players.First(p => p.Id == "PotPlayer").Recommended);

    Check("PiP pin rules implement Always, Never and While Playing",
        EmbyLauncher.App.Services.PictureInPictureLayout.ShouldStayOnTop(PipPinMode.Always, false, false) &&
        EmbyLauncher.App.Services.PictureInPictureLayout.ShouldStayOnTop(PipPinMode.Always, true, true) &&
        !EmbyLauncher.App.Services.PictureInPictureLayout.ShouldStayOnTop(PipPinMode.Never, true, false) &&
        EmbyLauncher.App.Services.PictureInPictureLayout.ShouldStayOnTop(PipPinMode.WhilePlaying, true, false) &&
        !EmbyLauncher.App.Services.PictureInPictureLayout.ShouldStayOnTop(PipPinMode.WhilePlaying, true, true) &&
        !EmbyLauncher.App.Services.PictureInPictureLayout.ShouldStayOnTop(PipPinMode.WhilePlaying, false, false) &&
        EmbyLauncher.App.Services.PictureInPictureLayout.NextPinMode(PipPinMode.Always) == PipPinMode.Never &&
        EmbyLauncher.App.Services.PictureInPictureLayout.NextPinMode(PipPinMode.Never) == PipPinMode.WhilePlaying &&
        EmbyLauncher.App.Services.PictureInPictureLayout.NextPinMode(PipPinMode.WhilePlaying) == PipPinMode.Always);
    var pip169 = EmbyLauncher.App.Services.PictureInPictureLayout.ComputeSize(16.0 / 9.0, 1920, 1040);
    var pip43 = EmbyLauncher.App.Services.PictureInPictureLayout.ComputeSize(4.0 / 3.0, 1920, 1040);
    var pipPosition = EmbyLauncher.App.Services.PictureInPictureLayout.ComputeInitialPosition(
        pip169.Width, pip169.Height, 0, 0, 1920, 1040);
    Check("PiP window size preserves the real video aspect ratio and stays inside the work area",
        Math.Abs(pip169.Width / pip169.Height - 16.0 / 9.0) < 0.03 &&
        Math.Abs(pip43.Width / pip43.Height - 4.0 / 3.0) < 0.03 &&
        pip43.Height > pip169.Height &&
        EmbyLauncher.App.Services.PictureInPictureLayout.NormalizeAspectRatio(0) ==
            EmbyLauncher.App.Services.PictureInPictureLayout.DefaultAspectRatio &&
        pipPosition.Left >= 0 && pipPosition.Top >= 0 &&
        pipPosition.Left + pip169.Width <= 1920 && pipPosition.Top + pip169.Height <= 1040);
    var pipDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "pip-settings-" + Guid.NewGuid().ToString("N"));
    var pipLogger = new AppLogger(Path.Combine(pipDir, "logs"));
    var pipSettings = new SettingsManager(pipLogger, pipDir);
    pipSettings.Current.PictureInPicture.PinMode = PipPinMode.WhilePlaying;
    pipSettings.Save();
    var pipReloaded = new SettingsManager(pipLogger, pipDir);
    Check("PiP pin mode persists in settings",
        pipReloaded.Current.PictureInPicture.PinMode == PipPinMode.WhilePlaying &&
        new AppSettings().PictureInPicture.PinMode == PipPinMode.Always);
    var videoPlayerXamlText = Read("src", "EmbyLauncher.App", "Views", "VideoPlayerView.xaml");
    var pipXaml = Read("src", "EmbyLauncher.App", "Views", "PictureInPictureWindow.xaml");
    var pipCode = Read("src", "EmbyLauncher.App", "Views", "PictureInPictureWindow.xaml.cs");
    var pipService = Read("src", "EmbyLauncher.App", "Services", "PictureInPictureService.cs");
    var glassTheme = Read("src", "EmbyLauncher.App", "Themes", "GlassTheme.xaml");
    var glassDictionary = new ResourceDictionary
    {
        Source = new Uri("pack://application:,,,/EmbyLauncher.App;component/Themes/GlassTheme.xaml")
    };
    Check("Glass theme resource dictionary loads with all player and PiP glass styles",
        glassDictionary.Contains("GlassPanel") && glassDictionary.Contains("GlassPanelStrong") &&
        glassDictionary.Contains("GlassPillButton") && glassDictionary.Contains("GlassIconButton") &&
        glassDictionary.Contains("GlassPlayButton") && glassDictionary.Contains("GlassSlider"));
    Check("In-app player has glass styling and a PiP button hidden during external playback",
        videoPlayerXamlText.Contains("PictureInPictureCommand") && videoPlayerXamlText.Contains("PipButton") &&
        videoPlayerXamlText.Contains("IsPictureInPictureAvailable") &&
        videoPlayerXamlText.Contains("GlassPanel") && videoPlayerXamlText.Contains("GlassSlider") &&
        videoPlayerXamlText.Contains("GlassPlayButton") && glassTheme.Contains("GlassPanelStrong") &&
        glassTheme.Contains("GlassSliderThumb") && glassTheme.Contains("GlassPillButton") &&
        File.Exists(Path.Combine(root, "glassomorphism.md")));
    Check("PiP window is borderless, draggable, aspect-preserving and wires real playback controls",
        pipXaml.Contains("WindowStyle=\"None\"") && pipXaml.Contains("ShowInTaskbar=\"False\"") &&
        pipXaml.Contains("GlassPanel") && pipXaml.Contains("GlassPlayButton") &&
        pipXaml.Contains("PipSeekBar") && pipXaml.Contains("PipVolumeBar") &&
        pipXaml.Contains("TogglePlayCommand") && pipXaml.Contains("PreviousVideoCommand") &&
        pipXaml.Contains("NextVideoCommand") && pipXaml.Contains("PreviousChapterCommand") &&
        pipXaml.Contains("NextChapterCommand") && pipXaml.Contains("MuteCommand") &&
        pipXaml.Contains("PositionFraction") && pipXaml.Contains("VolumeFraction") &&
        pipCode.Contains("DragMove()") && pipCode.Contains("ShouldStayOnTop") &&
        pipCode.Contains("NextPinMode") && pipCode.Contains("ApplyAspectSize") &&
        pipCode.Contains("OnReturnClick") && pipService.Contains("PrepareShutdown") &&
        pipService.Contains("IsPictureInPictureActive"));
}

Console.WriteLine();
Console.WriteLine("== Chapters, artwork settings & UI structure ==");
var normalizedChapters = PlaybackChapterNavigator.Normalize(new[]
{
    new PlaybackChapter { StartTicks = 300_000_000, Name = "Scene" },
    new PlaybackChapter { StartTicks = -1, Name = "Invalid" },
    new PlaybackChapter { StartTicks = 0, Name = "Intro" }
});
Check("Chapter metadata is normalized and invalid timestamps are discarded",
    normalizedChapters.Count == 2 && normalizedChapters[0].Name == "Intro" &&
    normalizedChapters[1].StartTicks == 300_000_000 &&
    normalizedChapters[0].Index == 0 && normalizedChapters[1].Index == 1);
Check("Chapter tracking finds the current chapter",
    PlaybackChapterNavigator.CurrentIndex(normalizedChapters, 0) == 0 &&
    PlaybackChapterNavigator.CurrentIndex(normalizedChapters, 299_000_000) == 0 &&
    PlaybackChapterNavigator.CurrentIndex(normalizedChapters, 300_000_000) == 1 &&
    PlaybackChapterNavigator.CurrentIndex(normalizedChapters, 900_000_000) == 1);
Check("Next chapter seeks to the following marker and stops at the last",
    PlaybackChapterNavigator.Next(normalizedChapters, 50_000_000) == 300_000_000 &&
    PlaybackChapterNavigator.Next(normalizedChapters, 650_000_000) is null);
Check("Previous chapter restarts or goes back depending on elapsed time",
    PlaybackChapterNavigator.Previous(normalizedChapters, 305_000_000) == 0 &&
    PlaybackChapterNavigator.Previous(normalizedChapters, 350_000_000) == 300_000_000 &&
    PlaybackChapterNavigator.Previous(normalizedChapters, 40_000_000) == 0);
Check("No chapters produces no navigation targets",
    PlaybackChapterNavigator.Next(Array.Empty<PlaybackChapter>(), 0) is null &&
    PlaybackChapterNavigator.Previous(Array.Empty<PlaybackChapter>(), 0) is null);
var queueA = new BaseItemDto { Id = "q-a", Name = "A" };
var queueB = new BaseItemDto { Id = "q-b", Name = "B" };
var queueC = new BaseItemDto { Id = "q-c", Name = "C" };
var queueList = new List<BaseItemDto> { queueA, queueB, queueC };
Check("Previous/next video uses the ordered queue context",
    PlaybackQueueNavigator.Adjacent(queueList, "q-b", -1)?.Id == "q-a" &&
    PlaybackQueueNavigator.Adjacent(queueList, "q-b", 1)?.Id == "q-c" &&
    PlaybackQueueNavigator.Adjacent(queueList, "q-a", -1) is null &&
    PlaybackQueueNavigator.Adjacent(queueList, "q-c", 1) is null &&
    PlaybackQueueNavigator.Adjacent(queueList, "missing", 1) is null &&
    PlaybackQueueNavigator.Adjacent(Array.Empty<BaseItemDto>(), "q-a", 1) is null);
var mixedQueue = PlaybackQueueNavigator.NormalizeVideoQueue(new[]
{
    new BaseItemDto { Id = "movie-a", Name = "Movie A", Type = "Movie", MediaType = "Video" },
    new BaseItemDto { Id = "folder-1", Name = "Folder", Type = "Folder", IsFolder = true },
    new BaseItemDto { Id = "movie-b", Name = "Movie B", Type = "Movie", MediaType = "Video" },
    new BaseItemDto { Id = "music-1", Name = "Song", Type = "Audio", MediaType = "Audio" },
    new BaseItemDto { Id = "movie-a", Name = "Movie A duplicate", Type = "Movie", MediaType = "Video" }
}, new BaseItemDto { Id = "movie-b", Name = "Movie B", Type = "Movie", MediaType = "Video" });
Check("Playback folder queue keeps ordered playable videos and removes containers/duplicates",
    mixedQueue.Count == 2 && mixedQueue[0].Id == "movie-a" && mixedQueue[1].Id == "movie-b" &&
    PlaybackQueueNavigator.IsPlayableVideo(new BaseItemDto { Id = "v", Type = "Episode", MediaType = "Video" }) &&
    !PlaybackQueueNavigator.IsPlayableVideo(new BaseItemDto { Id = "f", Type = "Series", IsFolder = true }) &&
    !PlaybackQueueNavigator.IsPlayableVideo(new BaseItemDto { Id = "a", Type = "Audio", MediaType = "Audio" }) &&
    PlaybackQueueNavigator.NormalizeVideoQueue(new[] { new BaseItemDto { Id = "only", Type = "Movie", MediaType = "Video" } },
        new BaseItemDto { Id = "current", Type = "Movie", MediaType = "Video" })
        .Select(i => i.Id).SequenceEqual(new[] { "only", "current" }));
Check("Homepage artwork presets map to larger content-first widths",
    EmbyLauncher.App.ViewModels.SettingsViewModel.ArtworkWidthForPreset("Small") == 170 &&
    EmbyLauncher.App.ViewModels.SettingsViewModel.ArtworkWidthForPreset("Medium") == 220 &&
    EmbyLauncher.App.ViewModels.SettingsViewModel.ArtworkWidthForPreset("Large") == 280 &&
    EmbyLauncher.App.ViewModels.SettingsViewModel.ArtworkWidthForPreset("ExtraLarge") == 340 &&
    new DisplaySettings().HomeArtworkWidth == 220);
Check("Library density migrates legacy artwork-size presets and explicit density wins",
    new DisplaySettings().ResolveLibraryDensity() == 5 &&
    new DisplaySettings { LibraryArtworkSize = "Small" }.ResolveLibraryDensity() == 7 &&
    new DisplaySettings { LibraryArtworkSize = "Large" }.ResolveLibraryDensity() == 4 &&
    new DisplaySettings { LibraryArtworkSize = "ExtraLarge" }.ResolveLibraryDensity() == 3 &&
    new DisplaySettings { LibraryArtworkSize = "Custom", LibraryArtworkWidth = 480 }.ResolveLibraryDensity() == 2 &&
    new DisplaySettings { LibraryArtworkSize = "Small", LibraryDensity = 9 }.ResolveLibraryDensity() == 9);
Check("Home section headings resolve the matching Emby library target",
    new Func<bool>(() =>
    {
        var libraries = new List<BaseItemDto>
        {
            new BaseItemDto { Id = "lib-movies", Name = "Movies", CollectionType = "movies", Type = "CollectionFolder" },
            new BaseItemDto { Id = "lib-tv", Name = "TV Shows", CollectionType = "tvshows", Type = "CollectionFolder" },
            new BaseItemDto { Id = "lib-music", Name = "Music", CollectionType = "music", Type = "CollectionFolder" }
        };
        return EmbyLauncher.App.ViewModels.HomeSectionNavigation.ResolveLibraryTarget(
                   libraries, "movies", null, "Latest Movies")?.Id == "lib-movies" &&
               EmbyLauncher.App.ViewModels.HomeSectionNavigation.ResolveLibraryTarget(
                   libraries, null, null, "Latest TV Shows",
                   new List<BaseItemDto> { new() { Type = "Series" } })?.Id == "lib-tv" &&
               EmbyLauncher.App.ViewModels.HomeSectionNavigation.ResolveLibraryTarget(
                   libraries, null, "lib-music", "Recently Added")?.Id == "lib-music" &&
               EmbyLauncher.App.ViewModels.HomeSectionNavigation.ResolveLibraryTarget(
                   libraries, null, null, "Continue Watching",
                   new List<BaseItemDto> { new() { Type = "Episode" } })?.Id == "lib-tv" &&
               EmbyLauncher.App.ViewModels.HomeSectionNavigation.ResolveLibraryTarget(
                   libraries, null, null, "Latest Music",
                   new List<BaseItemDto> { new() { Type = "Audio" } })?.Id == "lib-music" &&
               EmbyLauncher.App.ViewModels.HomeSectionNavigation.ResolveLibraryTarget(
                   new List<BaseItemDto>(), "movies", null, "Latest Movies") is null;
    })());
var legacyLayoutDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "legacy-layout-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(legacyLayoutDir);
File.WriteAllText(Path.Combine(legacyLayoutDir, "settings.json"), """
    {
      "Version": "2",
      "Display": {
        "HomeArtworkSize": "Medium",
        "HomeArtworkWidth": 170,
        "LibraryDensity": 0,
        "LibraryArtworkSize": "Medium",
        "LibraryArtworkWidth": 256
      }
    }
    """);
var legacyLayoutSettings = new SettingsManager(testLogger, legacyLayoutDir);
Check("Legacy compact artwork settings migrate once to the larger content-first layout",
    legacyLayoutSettings.Current.Display.LayoutRevision == 1 &&
    Math.Abs(legacyLayoutSettings.Current.Display.HomeArtworkWidth - 220) < 0.01 &&
    legacyLayoutSettings.Current.Display.LibraryDensity == 5 &&
    legacyLayoutSettings.Current.Display.ResolveLibraryDensity() == 5);
try { Directory.Delete(legacyLayoutDir, true); } catch { /* best effort */ }

var minLibraryLayout = EmbyLauncher.App.ViewModels.LibraryLayoutMetrics.Calculate(1664, 770, 1);
var midLibraryLayout = EmbyLauncher.App.ViewModels.LibraryLayoutMetrics.Calculate(1664, 770, 6);
var maxLibraryLayout = EmbyLauncher.App.ViewModels.LibraryLayoutMetrics.Calculate(1664, 770, 10);
var collapsedLibraryLayout = EmbyLauncher.App.ViewModels.LibraryLayoutMetrics.Calculate(1824, 770, 6);
var narrowLibraryLayout = EmbyLauncher.App.ViewModels.LibraryLayoutMetrics.Calculate(800, 600, 10);
Check("Library density derives 16:9 tile size, columns and visible rows from viewport width",
    minLibraryLayout.Columns == 1 &&
    Math.Abs(minLibraryLayout.TileWidth - 1648) < 0.1 &&
    Math.Abs(minLibraryLayout.TileWidth / minLibraryLayout.TileHeight - 16.0 / 9.0) < 0.01 &&
    midLibraryLayout.Columns == 6 &&
    Math.Abs(midLibraryLayout.TileWidth - 261.33) < 0.1 &&
    Math.Abs(midLibraryLayout.TileHeight / midLibraryLayout.TileWidth - 9.0 / 16.0) < 0.001 &&
    maxLibraryLayout.Columns == 10 &&
    maxLibraryLayout.Columns > midLibraryLayout.Columns &&
    maxLibraryLayout.TileWidth < midLibraryLayout.TileWidth &&
    maxLibraryLayout.VisibleRows > minLibraryLayout.VisibleRows &&
    midLibraryLayout.Columns * (midLibraryLayout.TileWidth + EmbyLauncher.App.ViewModels.LibraryLayoutMetrics.TileGapX) <= 1664.1 &&
    collapsedLibraryLayout.Columns == 7 &&
    collapsedLibraryLayout.Columns * (collapsedLibraryLayout.TileWidth + EmbyLauncher.App.ViewModels.LibraryLayoutMetrics.TileGapX) <= 1824.1 &&
    narrowLibraryLayout.Columns == 5 &&
    narrowLibraryLayout.Columns * (narrowLibraryLayout.TileWidth + EmbyLauncher.App.ViewModels.LibraryLayoutMetrics.TileGapX) <= 800.1,
    $"min={minLibraryLayout.Columns}/{minLibraryLayout.TileWidth:0.#} mid={midLibraryLayout.Columns}/{midLibraryLayout.TileWidth:0.#} max={maxLibraryLayout.Columns}/{maxLibraryLayout.TileWidth:0.#} rows={midLibraryLayout.VisibleRows}->{maxLibraryLayout.VisibleRows}");
Check("Library crumb separators are empty for root and shown for children",
    new EmbyLauncher.App.ViewModels.LibraryCrumb("Libraries", -1, false).Separator == string.Empty &&
    new EmbyLauncher.App.ViewModels.LibraryCrumb("Movies", 0, true).Separator == "›");

var settingsDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "artwork-settings-" + Guid.NewGuid().ToString("N"));
var settingsManager = new SettingsManager(testLogger, settingsDir);
settingsManager.Current.General.SidebarCollapsed = true;
settingsManager.Current.Display.HomeArtworkSize = "Large";
settingsManager.Current.Display.HomeArtworkWidth = 210;
settingsManager.Current.HomeScreen.ShowNextUp = true;
settingsManager.Save();
var reloadedArtworkSettings = new SettingsManager(testLogger, settingsDir);
Check("Sidebar and artwork size settings persist across restarts",
    reloadedArtworkSettings.Current.General.SidebarCollapsed &&
    reloadedArtworkSettings.Current.Display.HomeArtworkWidth == 210 &&
    reloadedArtworkSettings.Current.Display.HomeArtworkSize == "Large" &&
    reloadedArtworkSettings.Current.HomeScreen.ShowNextUp);
var librarySettingsDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "library-settings-" + Guid.NewGuid().ToString("N"));
var librarySettings = new SettingsManager(testLogger, librarySettingsDir);
librarySettings.Current.Display.LibraryDensity = 4;
librarySettings.Current.Display.ListViewByDefault = true;
librarySettings.Save();
var reloadedLibrarySettings = new SettingsManager(testLogger, librarySettingsDir);
Check("Library artwork density and grid/list preference persist",
    reloadedLibrarySettings.Current.Display.LibraryDensity == 4 &&
    reloadedLibrarySettings.Current.Display.ResolveLibraryDensity() == 4 &&
    reloadedLibrarySettings.Current.Display.ListViewByDefault);

var settingsViewXaml = Read("src", "EmbyLauncher.App", "Views", "SettingsView.xaml");
Check("Settings Display exposes the Library density slider and no conflicting legacy size controls",
    settingsViewXaml.Contains("Value=\"{Binding LibraryDensity, Mode=TwoWay}\"") &&
    settingsViewXaml.Contains("Minimum=\"{Binding LibraryDensityMin}\"") &&
    settingsViewXaml.Contains("Maximum=\"{Binding LibraryDensityMax}\"") &&
    settingsViewXaml.Contains("IsSnapToTickEnabled=\"True\"") &&
    !settingsViewXaml.Contains("LibraryArtworkWidth") &&
    !settingsViewXaml.Contains("LibraryArtworkSize"));

var libraryXaml = Read("src", "EmbyLauncher.App", "Views", "LibraryView.xaml");
Check("Library view has one vertical scroll owner with hidden scrollbar and no horizontal scroll",
    System.Text.RegularExpressions.Regex.Matches(libraryXaml, "<ScrollViewer\\b").Count == 1 &&
    libraryXaml.Contains("VerticalScrollBarVisibility=\"Hidden\"") &&
    libraryXaml.Contains("HorizontalScrollBarVisibility=\"Disabled\"") &&
    libraryXaml.Contains("PreviewMouseWheel=\"OnLibraryPreviewMouseWheel\"") &&
    libraryXaml.Contains("TargetType=\"ScrollViewer\""));
var libraryGridStart = libraryXaml.IndexOf("x:Key=\"LibraryArtworkTile\"", StringComparison.Ordinal);
var libraryListStart = libraryXaml.IndexOf("x:Key=\"LibraryListTile\"", StringComparison.Ordinal);
var libraryGridTemplate = libraryGridStart >= 0 && libraryListStart > libraryGridStart
    ? libraryXaml[libraryGridStart..libraryListStart] : string.Empty;
Check("Library artwork tiles are borderless 16:9 landscape items",
    libraryGridTemplate.Length > 0 &&
    libraryGridTemplate.Contains("ArtworkWidth") &&
    libraryGridTemplate.Contains("ArtworkHeight") &&
    libraryGridTemplate.Contains("Stretch=\"UniformToFill\"") &&
    libraryGridTemplate.Contains("ClipToBounds=\"True\"") &&
    !libraryGridTemplate.Contains("CardBrush") &&
    !libraryGridTemplate.Contains("BorderBrush") &&
    !libraryGridTemplate.Contains("DropShadowEffect"));
Check("Library grid uses a responsive horizontal WrapPanel and no ListBox scroll owner",
    libraryXaml.Contains("<WrapPanel Orientation=\"Horizontal\"/>") &&
    !libraryXaml.Contains("<ListBox") &&
    libraryXaml.Contains("ItemsControl ItemsSource=\"{Binding Items}\""));
Check("Library layout fills the content area with symmetric gutters, paging in the toolbar and nav clearance",
    libraryXaml.Contains("Padding=\"26,2,26,118\"") &&
    libraryGridTemplate.Contains("Margin=\"0,0,16,18\"") &&
    libraryXaml.Contains("SizeChanged=\"OnLibraryScrollViewerSizeChanged\"") &&
    libraryXaml.Contains("PrevPageCommand") &&
    libraryXaml.Contains("NextPageCommand") &&
    !libraryXaml.Contains("Grid.Row=\"4\"") &&
    !libraryXaml.Contains("Margin=\"-"));
Check("Library media context menu exposes play, favorite and watched actions",
    Headers(mediaMenu).ContainsAll("Play", "Toggle favorite", "Toggle watched"));

var dashboardCode = Read("src", "EmbyLauncher.App", "Views", "DashboardView.xaml.cs");
Check("Home page owns vertical wheel scrolling for all sections and collections",
    dashboardXaml.Contains("x:Name=\"HomeScrollViewer\"") &&
    dashboardXaml.Contains("PreviewMouseWheel=\"OnHomePreviewMouseWheel\"") &&
    dashboardXaml.Contains("VerticalScrollBarVisibility=\"Auto\"") &&
    dashboardCode.Contains("OnHomePreviewMouseWheel") &&
    dashboardCode.Contains("ScrollToVerticalOffset(target)"));
var mainWindowXamlNow = Read("src", "EmbyLauncher.App", "MainWindow.xaml");
Check("Persistent video navigation bar stays available on every non-player page",
    mainWindowXamlNow.Contains("ShowVideoMiniPlayer") &&
    mainWindowXamlNow.Contains("VideoPlayerVm.PreviousVideoCommand") &&
    mainWindowXamlNow.Contains("VideoPlayerVm.NextVideoCommand") &&
    mainWindowXamlNow.Contains("OpenVideoPlayerCommand") &&
    Read("src", "EmbyLauncher.App", "ViewModels", "AppViewModels.cs")
        .Contains("ShowVideoMiniPlayer"));
var videoCode = Read("src", "EmbyLauncher.App", "Views", "VideoPlayerView.xaml.cs");
var catalogCode = Read("src", "EmbyLauncher.App", "ViewModels", "CatalogViewModels.cs");
Check("Video player uses crossfade veil and animated settings panel without floating prev/next buttons",
    videoPlayerXaml.Contains("x:Name=\"TransitionVeil\"") &&
    videoPlayerCode.Contains("AnimateTransitionVeil") &&
    videoPlayerCode.Contains("AnimateSettingsPanelIn") &&
    videoPlayerCode.Contains("AnimateSettingsPanelOut") &&
    videoPlayerCode.Contains("OnSettingsButtonClick") &&
    videoPlayerCode.Contains("OnCloseSettingsClick") &&
    videoPlayerCode.Contains("OnAudioButtonClick") &&
    videoPlayerCode.Contains("OnSubtitlesButtonClick") &&
    !videoPlayerXaml.Contains("PreviousVideoOverlayButton") &&
    !videoPlayerXaml.Contains("NextVideoOverlayButton") &&
    timelineSyncVm.Contains("GoPreviousVideoAsync") &&
    timelineSyncVm.Contains("GoNextVideoAsync"));
Check("Media tiles play directly while collections keep library navigation context",
    catalogCode.Contains("PlayableVideoItems()") &&
    catalogCode.Contains("CurrentFolderContext()") &&
    catalogCode.Contains("OpenContainerAsync") &&
    catalogCode.Contains("ResolveLibraryForContainer") &&
    catalogCode.Contains("await _main.PlayItemAsync(item, false, PlayableVideoItems(), context);") &&
    catalogCode.Contains("await _main.OpenLibraryContainerAsync(tile.Item);") &&
    Read("src", "EmbyLauncher.App", "ViewModels", "AppViewModels.cs").Contains("loadLibraries: false") &&
    !catalogCode.Contains("if (tile.IsPlayable)") == false &&
    catalogCode.Contains("await _main.PlayItemAsync(tile.Item, false, queue);") &&
    Read("src", "EmbyLauncher.App", "Views", "Shared.xaml").Contains("MouseAction=\"LeftClick\"") &&
    !Read("src", "EmbyLauncher.App", "Views", "Shared.xaml").Contains("MouseAction=\"LeftDoubleClick\""));
Check("Video playback context resolves folders/series and retains queue while navigating",
    Read("src", "EmbyLauncher.App", "ViewModels", "PlayerViewModels.cs")
        .Contains("ResolvePlaybackQueueAsync") &&
    Read("src", "EmbyLauncher.App", "ViewModels", "PlayerViewModels.cs")
        .Contains("PlaybackContextName") &&
    Read("src", "EmbyLauncher.App", "ViewModels", "PlayerViewModels.cs")
        .Contains("NormalizeVideoQueue") &&
    dashboardXaml.Contains("OpenSectionCommand"));

Console.WriteLine();
Console.WriteLine("== Emby Remote protocol, auth, discovery & server ==");
try
{
    Check("Remote command whitelist mirrors the source protocol",
        EmbyLauncher.Core.Remote.RemoteCommands.All.Count >= 28 &&
        EmbyLauncher.Core.Remote.RemoteCommands.Get("play.toggle") is not null &&
        EmbyLauncher.Core.Remote.RemoteCommands.Get("play.previous") is not null &&
        EmbyLauncher.Core.Remote.RemoteCommands.Get("play.next") is not null &&
        EmbyLauncher.Core.Remote.RemoteCommands.Get("volume.mute") is not null &&
        EmbyLauncher.Core.Remote.RemoteCommands.Get("chapter.next") is not null &&
        EmbyLauncher.Core.Remote.RemoteCommands.Get("shell.exec") is null);

    Check("Remote network guard allows only loopback/private LAN and allowed origins",
        EmbyLauncher.Core.Remote.RemoteNetwork.IsLocalNetworkAddress("127.0.0.1") &&
        EmbyLauncher.Core.Remote.RemoteNetwork.IsLocalNetworkAddress("192.168.1.50") &&
        EmbyLauncher.Core.Remote.RemoteNetwork.IsLocalNetworkAddress("10.0.0.5") &&
        EmbyLauncher.Core.Remote.RemoteNetwork.IsLocalNetworkAddress("172.20.1.2") &&
        EmbyLauncher.Core.Remote.RemoteNetwork.IsLocalNetworkAddress("::ffff:192.168.0.7") &&
        !EmbyLauncher.Core.Remote.RemoteNetwork.IsLocalNetworkAddress("8.8.8.8") &&
        !EmbyLauncher.Core.Remote.RemoteNetwork.IsLocalNetworkAddress("203.0.113.9") &&
        EmbyLauncher.Core.Remote.RemoteNetwork.IsAllowedOrigin("http://appassets.local") &&
        EmbyLauncher.Core.Remote.RemoteNetwork.IsAllowedOrigin("http://localhost:3000") &&
        !EmbyLauncher.Core.Remote.RemoteNetwork.IsAllowedOrigin("https://evil.example"));

    var remoteDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "remote-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(remoteDir);
    var remoteLogger = new AppLogger(Path.Combine(remoteDir, "logs"));
    using var remoteStubEmby = new StubEmbyServer();
    var remoteSettingsDir = Path.Combine(remoteDir, "settings");
    var remoteSettings = new SettingsManager(remoteLogger, remoteSettingsDir);
    var remoteProfile = new ServerProfile
    {
        Name = "Stub Emby",
        Url = remoteStubEmby.Url,
        AuthMethod = AuthMethod.UserPassword,
        Username = StubEmbyServer.Username,
        UserId = StubEmbyServer.UserId,
        ServerId = StubEmbyServer.ServerId,
        RememberCredentials = true
    };
    remoteSettings.Current.Profiles.Add(remoteProfile);
    remoteSettings.Current.ActiveProfileId = remoteProfile.Id;
    remoteSettings.Save();
    using var remoteConnection = new ConnectionManager(remoteSettings, remoteLogger);
    var remoteSessionPath = Path.Combine(remoteDir, "remote_sessions.json");
    var remoteSessions = new RemoteSessionStore(remoteSessionPath, remoteLogger);
    var remotePlayback = new TestRemotePlaybackController();
    var remotePreview = new TestRemoteLivePreview();
    var remoteLibrary = new TestRemoteLibraryController();
    var remoteInjector = new FakeRemoteInputInjector();
    var remoteBindingStore = new RemoteKeyBindingStore(remoteSettings.Current.Remote.KeyBindings);
    var remoteCommandExecutor = new RemoteInputExecutor(remoteBindingStore, remoteInjector, remoteLogger);
    var remoteServer = new EmbyRemoteServer(new RemoteServerOptions
    {
        BindAddress = "127.0.0.1",
        Port = 0,
        Pin = "4321",
        InstanceId = "remote-test-instance",
        DiscoveryEnabled = true,
        SessionStorePath = remoteSessionPath
    }, new RemoteAuthService(remoteConnection, remoteSettings, remoteLogger),
        remotePlayback, remoteSessions, remoteLogger, remoteCommandExecutor, remoteBindingStore, remoteLibrary,
        remotePreview);

    var remoteStarted = remoteServer.StartAsync().GetAwaiter().GetResult();
    Check("Remote server starts in-process and exposes a LAN port",
        remoteStarted && remoteServer.IsRunning && remoteServer.Port > 0,
        remoteServer.StatusMessage);

    var remoteHealth = RemoteHttp(remoteServer.Port, "GET", "/api/health");
    Check("Remote health endpoint is available without credentials",
        remoteHealth.Status == 200 && remoteHealth.Body.Contains("emby-launcher-remote") &&
        remoteHealth.Body.Contains("\"ok\":true"), remoteHealth.Body);

    var forbiddenOrigin = RemoteHttp(remoteServer.Port, "GET", "/api/health", null,
        new Dictionary<string, string> { ["Origin"] = "http://evil.example" });
    Check("Remote server rejects disallowed browser origins",
        forbiddenOrigin.Status == 403 && forbiddenOrigin.Body.Contains("FORBIDDEN_ORIGIN"));

    var allowedOrigin = RemoteHttp(remoteServer.Port, "GET", "/api/health", null,
        new Dictionary<string, string> { ["Origin"] = "http://appassets.local" });
    Check("Remote server allows the Android WebView origin with CORS",
        allowedOrigin.Status == 200 &&
        allowedOrigin.Headers.TryGetValue("Access-Control-Allow-Origin", out var cors) &&
        cors == "http://appassets.local");

    var badRemoteAuth = RemoteHttp(remoteServer.Port, "POST", "/api/auth",
        "{\"username\":\"alice\",\"password\":\"wrong\"}");
    var goodRemoteAuth = RemoteHttp(remoteServer.Port, "POST", "/api/auth",
        "{\"username\":\"alice\",\"password\":\"secret\",\"deviceName\":\"Test Phone\"}");
    string remoteToken = string.Empty;
    try
    {
        using var authDoc = JsonDocument.Parse(goodRemoteAuth.Body);
        remoteToken = authDoc.RootElement.GetProperty("token").GetString() ?? string.Empty;
    }
    catch { /* checked below */ }
    Check("Remote Emby account login rejects bad credentials and issues an opaque session token",
        badRemoteAuth.Status == 401 && goodRemoteAuth.Status == 200 && remoteToken.Length >= 32 &&
        remoteSessions.Count > 0 && goodRemoteAuth.Body.Contains("\"authMode\":\"emby\"") &&
        !goodRemoteAuth.Body.Contains("secret"), $"bad={badRemoteAuth.Status}, good={goodRemoteAuth.Status}");
    var httpEmbySessionOk = false;
    try
    {
        using var embyAuthDoc = JsonDocument.Parse(goodRemoteAuth.Body);
        var embyInfo = embyAuthDoc.RootElement.GetProperty("emby");
        httpEmbySessionOk = embyInfo.GetProperty("serverUrl").GetString() == remoteStubEmby.Url &&
                            embyInfo.GetProperty("accessToken").GetString() == StubEmbyServer.ValidToken &&
                            embyInfo.GetProperty("userId").GetString() == StubEmbyServer.UserId &&
                            embyInfo.GetProperty("serverId").GetString() == StubEmbyServer.ServerId &&
                            !goodRemoteAuth.Body.Contains("secret");
    }
    catch { /* checked below */ }
    Check("Remote Emby login returns the authenticated Emby session for secure Android library access",
        httpEmbySessionOk, goodRemoteAuth.Body);
    var explicitServerAuth = RemoteHttp(remoteServer.Port, "POST", "/api/auth",
        "{\"username\":\"alice\",\"password\":\"secret\",\"serverUrl\":\"" + remoteStubEmby.Url + "\"}");
    var explicitServerAuthOk = false;
    try
    {
        using var explicitDoc = JsonDocument.Parse(explicitServerAuth.Body);
        explicitServerAuthOk = explicitServerAuth.Status == 200 &&
            explicitDoc.RootElement.GetProperty("emby").GetProperty("serverUrl").GetString() == remoteStubEmby.Url &&
            explicitDoc.RootElement.GetProperty("emby").GetProperty("accessToken").GetString() == StubEmbyServer.ValidToken;
    }
    catch { /* checked below */ }
    Check("Remote Emby login accepts the selected Emby server address from the Android wizard",
        explicitServerAuthOk, explicitServerAuth.Body);
    var invalidServerAuth = RemoteHttp(remoteServer.Port, "POST", "/api/auth",
        "{\"username\":\"alice\",\"password\":\"secret\",\"serverUrl\":\"not a valid url\"}");
    Check("Remote Emby login rejects an invalid selected server address clearly",
        invalidServerAuth.Status == 400 && invalidServerAuth.Body.Contains("INVALID_SERVER"),
        invalidServerAuth.Body);

    var noAuthStatus = RemoteHttp(remoteServer.Port, "GET", "/api/status");
    Check("Remote status and command endpoints require token or PIN",
        noAuthStatus.Status == 401 && noAuthStatus.Body.Contains("AUTH_REQUIRED"));
    var bearerHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + remoteToken };
    var remoteStatus = RemoteHttp(remoteServer.Port, "GET", "/api/status", null, bearerHeaders);
    var pinStatus = RemoteHttp(remoteServer.Port, "GET", "/api/status", null,
        new Dictionary<string, string> { ["X-Pairing-Pin"] = "4321" });
    Check("Remote status works with Emby session token and legacy PIN",
        remoteStatus.Status == 200 && remoteStatus.Body.Contains("play.toggle") &&
        remoteStatus.Body.Contains("\"playback\"") &&
        pinStatus.Status == 200 && pinStatus.Body.Contains("\"ok\":true"));

    var previewPngSource = BitmapSource.Create(640, 360, 96, 96, PixelFormats.Bgr32, null,
        new byte[640 * 360 * 4], 640 * 4);
    var previewPngEncoder = new PngBitmapEncoder();
    previewPngEncoder.Frames.Add(BitmapFrame.Create(previewPngSource));
    byte[] previewPng;
    using (var previewPngStream = new MemoryStream())
    {
        previewPngEncoder.Save(previewPngStream);
        previewPng = previewPngStream.ToArray();
    }
    byte[] previewJpeg = Array.Empty<byte>();
    Exception? previewEncodeError = null;
    var previewWidth = 0;
    var previewHeight = 0;
    var previewEncodeThread = new Thread(() =>
    {
        try
        {
            previewJpeg = LiveVideoPreviewService.EncodeJpeg(previewPng, 480, out previewWidth, out previewHeight);
        }
        catch (Exception ex) { previewEncodeError = ex; }
    });
    previewEncodeThread.SetApartmentState(ApartmentState.MTA);
    previewEncodeThread.Start();
    previewEncodeThread.Join();
    Check("Live preview snapshot encoder resizes PNG to a low-resolution JPEG on a background thread",
        previewEncodeError is null && previewWidth == 480 && previewHeight == 270 &&
        previewJpeg.Length > 4 && previewJpeg[0] == 0xFF && previewJpeg[1] == 0xD8 && previewJpeg[2] == 0xFF,
        previewEncodeError?.Message ?? $"{previewWidth}x{previewHeight} bytes={previewJpeg.Length}");

    var livePreviewSyncReload = RemoteLivePreviewSync.Decide(new RemoteLivePreviewSyncInput
    {
        SourceChanged = true, TargetPlaying = true, PreviewPlaying = true,
        PreviewPositionMs = 5000, TargetPositionMs = 5000
    });
    var livePreviewSyncPause = RemoteLivePreviewSync.Decide(new RemoteLivePreviewSyncInput
    {
        TargetPaused = true, PreviewPlaying = true, PreviewPositionMs = 5000, TargetPositionMs = 5000
    });
    var livePreviewSyncPausedSeek = RemoteLivePreviewSync.Decide(new RemoteLivePreviewSyncInput
    {
        TargetPaused = true, PreviewPlaying = true, PreviewPositionMs = 5000, TargetPositionMs = 45000
    });
    var livePreviewSyncResume = RemoteLivePreviewSync.Decide(new RemoteLivePreviewSyncInput
    {
        TargetPlaying = true, PreviewPaused = true, PreviewPositionMs = 5000, TargetPositionMs = 5000
    });
    var livePreviewSyncDrift = RemoteLivePreviewSync.Decide(new RemoteLivePreviewSyncInput
    {
        TargetPlaying = true, PreviewPlaying = true, PreviewPositionMs = 5000, TargetPositionMs = 12000
    });
    var livePreviewSyncAligned = RemoteLivePreviewSync.Decide(new RemoteLivePreviewSyncInput
    {
        TargetPlaying = true, PreviewPlaying = true, PreviewPositionMs = 5000, TargetPositionMs = 5400
    });
    Check("Live preview sync policy reloads media changes and mirrors pause, seek, resume without drift",
        livePreviewSyncReload.SequenceEqual(new[] { RemotePreviewAction.Reload }) &&
        livePreviewSyncPause.SequenceEqual(new[] { RemotePreviewAction.Pause }) &&
        livePreviewSyncPausedSeek.SequenceEqual(new[] { RemotePreviewAction.Pause, RemotePreviewAction.Seek }) &&
        livePreviewSyncResume.SequenceEqual(new[] { RemotePreviewAction.Play }) &&
        livePreviewSyncDrift.SequenceEqual(new[] { RemotePreviewAction.Seek }) &&
        livePreviewSyncAligned.Count == 0, "sync policy mismatch");

    var mapInvalid = RemoteAuthService.MapFailure(AuthIssue.InvalidCredential);
    var mapTimeout = RemoteAuthService.MapFailure(AuthIssue.Timeout);
    var mapUnreachable = RemoteAuthService.MapFailure(AuthIssue.ServerUnreachable);
    var mapNetwork = RemoteAuthService.MapFailure(AuthIssue.NetworkError);
    var mapTls = RemoteAuthService.MapFailure(AuthIssue.TlsError);
    var mapServer = RemoteAuthService.MapFailure(AuthIssue.HttpError, "Emby returned HTTP 500.");
    var mapInvalidResponse = RemoteAuthService.MapFailure(AuthIssue.InvalidResponse);
    var mapNotEmby = RemoteAuthService.MapFailure(AuthIssue.NotEmbyServer, "Not Emby");
    var mapForbidden = RemoteAuthService.MapFailure(AuthIssue.Forbidden);
    Check("Remote Emby auth failure mapping distinguishes invalid credentials, timeout, network, TLS and server errors",
        mapInvalid.Code == "AUTH_FAILED" && mapInvalid.Message.Contains("Invalid Emby username or password") &&
        mapTimeout.Code == "EMBY_TIMEOUT" && mapTimeout.Message.Contains("did not respond in time") &&
        mapUnreachable.Code == "EMBY_UNAVAILABLE" && mapNetwork.Code == "EMBY_UNAVAILABLE" &&
        mapTls.Code == "EMBY_TLS_ERROR" &&
        mapServer.Code == "EMBY_SERVER_ERROR" && mapServer.Message.Contains("HTTP 500") &&
        mapInvalidResponse.Code == "EMBY_SERVER_ERROR" &&
        mapNotEmby.Code == "NOT_EMBY" && mapNotEmby.Message == "Not Emby" &&
        mapForbidden.Code == "FORBIDDEN_USER",
        $"{mapInvalid.Code}|{mapTimeout.Code}|{mapUnreachable.Code}|{mapTls.Code}|{mapServer.Code}|{mapNotEmby.Code}");

    // Prompt cancellation: a stalled HTTP response must not hold the caller for
    // the full 15s HTTP timeout (this was the Android sign-in timeout chain).
    var stallListener = new TcpListener(IPAddress.Loopback, 0);
    stallListener.Start();
    var stallPort = ((IPEndPoint)stallListener.LocalEndpoint).Port;
    _ = Task.Run(async () =>
    {
        try
        {
            using var stalled = await stallListener.AcceptTcpClientAsync();
            await Task.Delay(2500);
        }
        catch { /* best effort */ }
    });
    using (var cancelApi = new EmbyApiClient($"http://127.0.0.1:{stallPort}", "cancel-test", remoteLogger, 15))
    using (var cancelCts = new CancellationTokenSource(250))
    {
        var cancelWatch = System.Diagnostics.Stopwatch.StartNew();
        var canceledAuth = cancelApi.AuthenticatePasswordAsync("alice", "secret", null, cancelCts.Token)
            .GetAwaiter().GetResult();
        cancelWatch.Stop();
        Check("Cancelled Emby login returns promptly instead of waiting for the HTTP timeout",
            !canceledAuth.Success && cancelWatch.ElapsedMilliseconds < 2000 &&
            canceledAuth.Issue == AuthIssue.Timeout,
            $"elapsed={cancelWatch.ElapsedMilliseconds}ms issue={canceledAuth.Issue}");
    }
    try { stallListener.Stop(); } catch { /* ignore */ }

    var loginNoExtraRoundTrip = true;
    using (var stub = new StubEmbyServer())
    using (var roundTripApi = new EmbyApiClient(stub.Url, "roundtrip-test", remoteLogger, 15))
    {
        var rt = roundTripApi.AuthenticatePasswordAsync(StubEmbyServer.Username, StubEmbyServer.Password)
            .GetAwaiter().GetResult();
        var authPaths = stub.Requests.Select(r => r.Path).ToList();
        loginNoExtraRoundTrip = rt.Success && rt.ServerId == StubEmbyServer.ServerId &&
            rt.UserId == StubEmbyServer.UserId && rt.Token == StubEmbyServer.ValidToken &&
            rt.SystemInfo?.Id == StubEmbyServer.ServerId &&
            authPaths.Count(p => p.Equals("/System/Info/Public", StringComparison.OrdinalIgnoreCase)) == 1 &&
            authPaths.Count(p => p.Equals("/Users/AuthenticateByName", StringComparison.OrdinalIgnoreCase)) == 1 &&
            !authPaths.Any(p => p.Equals("/System/Info", StringComparison.OrdinalIgnoreCase));
    }
    Check("Password login uses preflight + AuthenticateByName without a third sequential System/Info request",
        loginNoExtraRoundTrip);

    var liveInfoNoAuth = RemoteHttp(remoteServer.Port, "GET", "/api/live/info");
    var liveInfo = RemoteHttp(remoteServer.Port, "GET", "/api/live/info", null, bearerHeaders);
    Check("Remote live preview info requires auth and advertises the low-resolution snapshot capability",
        liveInfoNoAuth.Status == 401 && liveInfo.Status == 200 &&
        liveInfo.Body.Contains("\"supported\":true") && liveInfo.Body.Contains("\"available\":true") &&
        liveInfo.Body.Contains("\"mode\":\"snapshot\"") && liveInfo.Body.Contains("\"fps\":2") &&
        liveInfo.Body.Contains("\"maxWidth\":480") && liveInfo.Body.Contains("/api/live/frame") &&
        liveInfo.Body.Contains("remote-item-1") && remoteStatus.Body.Contains("\"livePreview\""),
        liveInfoNoAuth.Status + " | " + liveInfo.Body);

    var liveFrameNoAuth = RemoteHttp(remoteServer.Port, "GET", "/api/live/frame");
    var liveFrame = RemoteHttp(remoteServer.Port, "GET", "/api/live/frame", null,
        new Dictionary<string, string>(bearerHeaders) { ["Origin"] = "http://appassets.local" });
    string previewItemHeader = string.Empty, previewSourceHeader = string.Empty, previewFrameId = string.Empty,
        previewExposed = string.Empty, previewContentType = string.Empty;
    var previewPositionHeader = -1L;
    try
    {
        previewContentType = liveFrame.Headers["Content-Type"];
        previewItemHeader = liveFrame.Headers["X-Preview-Item-Id"];
        previewSourceHeader = liveFrame.Headers["X-Preview-Source"];
        previewFrameId = liveFrame.Headers["X-Preview-Frame-Id"];
        previewExposed = liveFrame.Headers["Access-Control-Expose-Headers"];
        previewPositionHeader = long.Parse(liveFrame.Headers["X-Preview-Position-Ticks"]);
    }
    catch { /* checked below */ }
    Check("Remote live preview frame requires auth and streams a tagged low-res frame with CORS headers",
        liveFrameNoAuth.Status == 401 && liveFrame.Status == 200 &&
        previewContentType.StartsWith("image/jpeg", StringComparison.OrdinalIgnoreCase) &&
        liveFrame.Body.Length >= 4 &&
        previewItemHeader == "remote-item-1" &&
        previewPositionHeader == TimeSpan.FromSeconds(20).Ticks &&
        previewSourceHeader == "internal" && previewFrameId != "0" &&
        previewExposed.Contains("X-Preview-Item-Id") &&
        liveFrame.Headers.TryGetValue("Access-Control-Allow-Origin", out var previewCors) &&
        previewCors == "http://appassets.local" &&
        remotePreview.CaptureCalls >= 1 && remotePreview.LastState is { IsPlaying: true, HasMedia: true },
        $"{liveFrameNoAuth.Status} | {liveFrame.Status} | {previewContentType} | {previewItemHeader} | {previewPositionHeader}");

    remotePlayback.SetPaused(true);
    var pausedCaptureBefore = remotePreview.CaptureCalls;
    var pausedFrame = RemoteHttp(remoteServer.Port, "GET", "/api/live/frame", null, bearerHeaders);
    Check("Remote live preview reflects desktop pause state and position",
        pausedFrame.Status == 200 && remotePreview.CaptureCalls == pausedCaptureBefore + 1 &&
        remotePreview.LastState is { IsPaused: true, IsPlaying: false },
        $"status={pausedFrame.Status}, calls={remotePreview.CaptureCalls}");

    remotePlayback.SetItem("remote-item-2", TimeSpan.FromSeconds(75).Ticks, paused: false);
    var changedFrame = RemoteHttp(remoteServer.Port, "GET", "/api/live/frame", null, bearerHeaders);
    Check("Remote live preview updates automatically on media changes",
        changedFrame.Status == 200 && changedFrame.Headers["X-Preview-Item-Id"] == "remote-item-2" &&
        changedFrame.Headers["X-Preview-Position-Ticks"] == TimeSpan.FromSeconds(75).Ticks.ToString() &&
        remotePreview.LastState is { ItemId: "remote-item-2", IsPlaying: true },
        changedFrame.Headers.GetValueOrDefault("X-Preview-Item-Id", ""));

    remotePlayback.SetAudio(true);
    var audioCaptureBefore = remotePreview.CaptureCalls;
    var audioFrame = RemoteHttp(remoteServer.Port, "GET", "/api/live/frame", null, bearerHeaders);
    remotePlayback.SetNoMedia();
    var noMediaFrame = RemoteHttp(remoteServer.Port, "GET", "/api/live/frame", null, bearerHeaders);
    Check("Remote live preview rejects audio-only and stopped playback cleanly",
        audioFrame.Status == 409 && audioFrame.Body.Contains("AUDIO_ONLY") &&
        noMediaFrame.Status == 409 && noMediaFrame.Body.Contains("NO_PLAYBACK") &&
        remotePreview.CaptureCalls == audioCaptureBefore,
        audioFrame.Body + " | " + noMediaFrame.Body);

    remotePlayback.SetItem("remote-item-3", TimeSpan.FromSeconds(10).Ticks, paused: false);
    remotePreview.FailNextCode = "PREVIEW_UNAVAILABLE";
    remotePreview.FailNextMessage = "The preview renderer could not open the source.";
    var failedFrame = RemoteHttp(remoteServer.Port, "GET", "/api/live/frame", null, bearerHeaders);
    remotePreview.FailNextCode = null;
    var recoveredFrame = RemoteHttp(remoteServer.Port, "GET", "/api/live/frame", null, bearerHeaders);
    Check("Remote live preview reports unsupported/unavailable renderer failures and recovers",
        failedFrame.Status == 503 && failedFrame.Body.Contains("PREVIEW_UNAVAILABLE") &&
        recoveredFrame.Status == 200 && recoveredFrame.Headers["X-Preview-Item-Id"] == "remote-item-3",
        failedFrame.Status + " | " + recoveredFrame.Status);

    // Restore the original stub state for the remaining protocol checks.
    remotePlayback.SetItem("remote-item-1", TimeSpan.FromSeconds(20).Ticks, paused: false);

    var httpCommand = RemoteHttp(remoteServer.Port, "POST", "/api/command",
        "{\"command\":\"play.toggle\"}", bearerHeaders);
    Check("Remote HTTP command resolves the saved logical key binding and injects it",
        httpCommand.Status == 200 && httpCommand.Body.Contains("\"ok\":true") &&
        remoteInjector.LastKeyGesture is { } injectedKey &&
        injectedKey.ToShortcutString() == "Space" &&
        remoteInjector.LastKeyGestureCount == 1,
        httpCommand.Body);
    var unknownHttp = RemoteHttp(remoteServer.Port, "POST", "/api/command",
        "{\"command\":\"shell.exec\"}", bearerHeaders);
    Check("Remote command whitelist rejects unknown commands over HTTP",
        unknownHttp.Status == 400 && unknownHttp.Body.Contains("UNKNOWN_COMMAND"));

    var playerNoAuth = RemoteHttp(remoteServer.Port, "GET", "/api/player");
    var playerGet = RemoteHttp(remoteServer.Port, "GET", "/api/player", null, bearerHeaders);
    var playerSet = RemoteHttp(remoteServer.Port, "POST", "/api/player",
        "{\"enabled\":true,\"preferredPlayer\":\"PotPlayer\",\"potPlayerExecutable\":\"C:\\\\Program Files\\\\DAUM\\\\PotPlayer\\\\PotPlayerMini64.exe\"}",
        bearerHeaders);
    Check("Remote player settings endpoints require auth, expose PotPlayer and forward updates",
        playerNoAuth.Status == 401 &&
        playerGet.Status == 200 && playerGet.Body.Contains("\"recommendedPlayer\":\"PotPlayer\"") &&
        playerGet.Body.Contains("https://potplayer.tv/") &&
        playerSet.Status == 200 && remoteLibrary.LastUpdate is { Enabled: true } &&
        remoteLibrary.LastUpdate!.PreferredPlayer == "PotPlayer" &&
        remoteLibrary.LastUpdate.PotPlayerExecutable == @"C:\Program Files\DAUM\PotPlayer\PotPlayerMini64.exe" &&
        playerSet.Body.Contains("\"enabled\":true"), playerGet.Body + " | " + playerSet.Body);
    remoteLibrary.UpdateResult = RemoteCommandResult.Fail("PLAYER_NOT_INSTALLED",
        "PotPlayer was not found on this PC. Install PotPlayer from https://potplayer.tv/ before enabling.");
    var playerRejected = RemoteHttp(remoteServer.Port, "POST", "/api/player", "{\"enabled\":true}", bearerHeaders);
    remoteLibrary.UpdateResult = RemoteCommandResult.Success();
    Check("Remote player settings reject enabling an unavailable player with a clear error",
        playerRejected.Status == 409 && playerRejected.Body.Contains("PLAYER_NOT_INSTALLED") &&
        playerRejected.Body.Contains("PotPlayer"), playerRejected.Body);

    var playNoAuth = RemoteHttp(remoteServer.Port, "POST", "/api/play", "{\"itemId\":\"library-1\"}");
    var playOk = RemoteHttp(remoteServer.Port, "POST", "/api/play",
        "{\"itemId\":\"library-1\",\"queueItemIds\":[\"library-0\",\"library-1\",\"library-2\"]}", bearerHeaders);
    var playQueue = remoteLibrary.LastPlayQueue?.ToList();
    var playMissing = RemoteHttp(remoteServer.Port, "POST", "/api/play", "{}", bearerHeaders);
    remoteLibrary.PlayResult = RemoteCommandResult.Fail("PLAYER_NOT_INSTALLED",
        "PotPlayer was not found on this PC.");
    var playFailed = RemoteHttp(remoteServer.Port, "POST", "/api/play", "{\"itemId\":\"library-1\"}", bearerHeaders);
    remoteLibrary.PlayResult = RemoteCommandResult.Success(new RemotePlaybackState
    {
        HasMedia = true, IsPlaying = true, Title = "Library Movie", State = "playing", MediaType = "Video"
    });
    Check("Remote library play endpoint hands the authenticated item to PC playback",
        playNoAuth.Status == 401 && playOk.Status == 200 && playOk.Body.Contains("\"ok\":true") &&
        playOk.Body.Contains("Library Movie") && remoteLibrary.LastPlayItemId == "library-1" &&
        playQueue is not null &&
        playQueue.SequenceEqual(new[] { "library-0", "library-1", "library-2" }) &&
        playMissing.Status == 400 && playMissing.Body.Contains("BAD_REQUEST") &&
        playFailed.Status == 409 && playFailed.Body.Contains("PLAYER_NOT_INSTALLED"),
        playOk.Body + " | " + playMissing.Body + " | " + playFailed.Body);

    using var remoteWs = new ClientWebSocket();
    remoteWs.ConnectAsync(new Uri($"ws://127.0.0.1:{remoteServer.Port}/ws"), CancellationToken.None)
        .GetAwaiter().GetResult();
    var wsHello = WsReceiveJson(remoteWs);
    Check("Remote WebSocket sends hello handshake",
        wsHello.Contains("\"type\":\"hello\"") && wsHello.Contains("emby-launcher-remote"), wsHello);
    WsSendJson(remoteWs, "{\"type\":\"auth\",\"username\":\"alice\",\"password\":\"secret\",\"client\":\"android-webview\",\"deviceName\":\"Test Phone\"}");
    var wsReady = WsReceiveJson(remoteWs);
    string wsToken = string.Empty;
    bool wsReadyOk = false;
    bool wsEmbySessionOk = false;
    try
    {
        using var readyDoc = JsonDocument.Parse(wsReady);
        var ready = readyDoc.RootElement;
        wsReadyOk = ready.GetProperty("type").GetString() == "ready" &&
                    ready.GetProperty("authMode").GetString() == "emby" &&
                    ready.GetProperty("commands").TryGetProperty("play.toggle", out _);
        wsToken = ready.TryGetProperty("token", out var t) ? t.GetString() ?? string.Empty : string.Empty;
        if (ready.TryGetProperty("emby", out var wsEmby))
        {
            wsEmbySessionOk = wsEmby.GetProperty("accessToken").GetString() == StubEmbyServer.ValidToken &&
                              wsEmby.GetProperty("serverUrl").GetString() == remoteStubEmby.Url &&
                              wsEmby.GetProperty("userId").GetString() == StubEmbyServer.UserId;
        }
    }
    catch { /* checked below */ }
    Check("Remote WebSocket authenticates Emby account and returns ready command catalog",
        wsReadyOk && wsToken.Length >= 32, wsReady);
    Check("Remote WebSocket ready payload includes the delegated Emby session for library browsing",
        wsEmbySessionOk, wsReady);

    WsSendJson(remoteWs, "{\"type\":\"command\",\"id\":\"cmd-1\",\"command\":\"volume.up\"}");
    var wsResult = WsReceiveMatching(remoteWs, "result", "cmd-1");
    Check("Remote WebSocket command executes the configured binding and returns id/result",
        wsResult.Contains("\"type\":\"result\"") && wsResult.Contains("\"id\":\"cmd-1\"") &&
        wsResult.Contains("\"ok\":true") &&
        remoteInjector.LastKeyGesture is { } wsKey && wsKey.ToShortcutString() == "F10" &&
        remoteInjector.LastKeyGestureCount == 2, wsResult);
    WsSendJson(remoteWs, "{\"type\":\"ping\"}");
    var wsPong = WsReceiveMatching(remoteWs, "pong");
    WsSendJson(remoteWs, "{\"type\":\"status\"}");
    var wsStatus = WsReceiveMatching(remoteWs, "status");
    Check("Remote WebSocket supports ping and playback status",
        wsPong.Contains("\"type\":\"pong\"") && wsStatus.Contains("\"type\":\"status\"") &&
        wsStatus.Contains("\"playback\"") && wsStatus.Contains("\"livePreview\"") &&
        wsStatus.Contains("/api/live/frame"), wsPong + " | " + wsStatus);

    WsSendJson(remoteWs, "{\"type\":\"playerSettings\",\"id\":\"ps1\"}");
    var wsPlayer = WsReceiveMatching(remoteWs, "playerSettings", "ps1");
    WsSendJson(remoteWs, "{\"type\":\"setPlayerSettings\",\"id\":\"ps2\",\"settings\":{\"enabled\":true,\"preferredPlayer\":\"PotPlayer\"}}");
    var wsPlayerSet = WsReceiveMatching(remoteWs, "playerSettings", "ps2");
    WsSendJson(remoteWs, "{\"type\":\"playItem\",\"id\":\"pi1\",\"itemId\":\"library-ws-1\",\"queueItemIds\":[\"library-ws-1\",\"library-ws-2\"]}");
    var wsPlay = WsReceiveMatching(remoteWs, "playItemResult", "pi1");
    WsSendJson(remoteWs, "{\"type\":\"playItem\",\"id\":\"pi2\"}");
    var wsPlayBad = WsReceiveMatching(remoteWs, "playItemResult", "pi2");
    Check("Remote WebSocket supports external player settings and library item playback requests",
        wsPlayer.Contains("\"ok\":true") && wsPlayer.Contains("\"recommendedPlayer\":\"PotPlayer\"") &&
        wsPlayerSet.Contains("\"ok\":true") && remoteLibrary.LastUpdate is not null &&
        wsPlay.Contains("\"ok\":true") && wsPlay.Contains("Library Movie") &&
        remoteLibrary.LastPlayItemId == "library-ws-1" && wsPlayBad.Contains("BAD_REQUEST"),
        wsPlayer + " | " + wsPlayerSet + " | " + wsPlay + " | " + wsPlayBad);
    Check("Remote server reports the authenticated Android device",
        remoteServer.GetConnectedDevices().Any(d => d.DeviceName == "Test Phone" && d.UserName == "alice" && d.AuthMode == "emby"));

    RemoteKeyGesture spaceGesture = default, comboGesture = default,
        winGesture = default, altGesture = default, f10Gesture = default;
    Check("Remote key gesture parser handles single keys and modifier combinations",
        RemoteKeyGesture.TryParse("Space", out spaceGesture) &&
        spaceGesture.Modifiers == RemoteKeyModifiers.None && spaceGesture.KeyToken == "Space" &&
        spaceGesture.ToDisplayString() == "Space" &&
        RemoteKeyGesture.TryParse("Ctrl+Shift+F", out comboGesture) &&
        comboGesture.Modifiers == (RemoteKeyModifiers.Ctrl | RemoteKeyModifiers.Shift) &&
        comboGesture.KeyToken == "F" && comboGesture.ToDisplayString() == "Ctrl + Shift + F" &&
        RemoteKeyGesture.TryParse("Win + Up", out winGesture) &&
        winGesture.Modifiers == RemoteKeyModifiers.Win && winGesture.KeyToken == "Up" &&
        RemoteKeyGesture.TryParse("Alt+Left", out altGesture) &&
        altGesture.ToDisplayString() == "Alt + Left" &&
        RemoteKeyGesture.TryParse("F10", out f10Gesture) && f10Gesture.ToShortcutString() == "F10" &&
        !RemoteKeyGesture.TryParse("Ctrl", out _) &&
        !RemoteKeyGesture.TryParse("Ctrl+Shift", out _) &&
        !RemoteKeyGesture.TryParse("Ctrl+", out _) &&
        !RemoteKeyGesture.TryParse("NotAKey", out _));
    var chordEvents = RemoteKeyChordBuilder.Build(comboGesture);
    Check("Remote key chord compiler orders modifiers down, key down/up, modifiers up",
        chordEvents.Count == 6 &&
        chordEvents[0] == new RemoteKeyChordEvent(0x11, false, false) &&
        chordEvents[1] == new RemoteKeyChordEvent(0x10, false, false) &&
        chordEvents[2] == new RemoteKeyChordEvent(0x46, false, false) &&
        chordEvents[3] == new RemoteKeyChordEvent(0x46, false, true) &&
        chordEvents[4] == new RemoteKeyChordEvent(0x10, false, true) &&
        chordEvents[5] == new RemoteKeyChordEvent(0x11, false, true) &&
        RemoteKeyTokens.FromVirtualKey(0x11, RemoteKeyModifiers.None) is null &&
        RemoteKeyTokens.FromVirtualKey(0x20, RemoteKeyModifiers.Ctrl) is { } fromVk &&
        fromVk.ToDisplayString() == "Ctrl + Space" &&
        RemoteKeyChordBuilder.ReleaseAllModifiers().Count == 4 &&
        WindowsInputInjector.NativeInputSize == (Environment.Is64BitProcess ? 40 : 28),
        $"inputSize={WindowsInputInjector.NativeInputSize}");
    Check("Default remote key bindings cover all categories with unique gestures and aligned chapters",
        RemoteKeyBindingStore.Defaults().Count == RemoteCommands.All.Count &&
        RemoteCommands.All.Select(c => c.Category).Distinct().OrderBy(c => c)
            .SequenceEqual(new[] { "Audio", "Audio Tracks", "Chapters", "Display", "Navigation", "Playback", "Subtitles" }) &&
        RemoteCommands.Get("NEXT_CHAPTER")?.Id == "chapter.next" &&
        RemoteCommands.Get("PREVIOUS_CHAPTER")?.Id == "chapter.previous" &&
        RemoteCommands.Get("chapter.next")?.DefaultGesture == "Ctrl+PageDown" &&
        RemoteCommands.Get("chapter.previous")?.DefaultGesture == "Ctrl+PageUp" &&
        RemoteKeyBindingStore.Defaults().Values.Select(v => RemoteKeyGesture.Parse(v).ToShortcutString())
            .Distinct(StringComparer.Ordinal).Count() == RemoteCommands.All.Count);

    var updatedBindings = RemoteKeyBindingStore.Defaults();
    updatedBindings["play.toggle"] = "Ctrl+Alt+Space";
    remoteBindingStore.UpdateFromSettings(updatedBindings);
    var bindingsPush = WsReceiveMatching(remoteWs, "bindings");
    string pushedPlayToggleShortcut = string.Empty;
    try
    {
        using var bindingsDoc = JsonDocument.Parse(bindingsPush);
        pushedPlayToggleShortcut = bindingsDoc.RootElement.GetProperty("commands")
            .GetProperty("play.toggle").GetProperty("shortcut").GetString() ?? string.Empty;
    }
    catch { /* checked below */ }
    var catalogEntry = RemoteCommands.Catalog(remoteBindingStore)["play.toggle"].ToString() ?? string.Empty;
    Check("Key binding updates broadcast to connected Android clients without restart/APK rebuild",
        pushedPlayToggleShortcut == "Ctrl + Alt + Space" &&
        remoteBindingStore.GetShortcutDisplay("play.toggle") == "Ctrl + Alt + Space" &&
        catalogEntry.Contains("Ctrl + Alt + Space", StringComparison.Ordinal),
        bindingsPush);
    WsSendJson(remoteWs, "{\"type\":\"command\",\"id\":\"cmd-alias\",\"command\":\"PLAY_PAUSE\"}");
    var aliasResult = WsReceiveMatching(remoteWs, "result", "cmd-alias");
    Check("Logical action aliases resolve to the updated saved binding before injection",
        aliasResult.Contains("\"ok\":true") &&
        remoteInjector.LastKeyGesture is { } aliasGesture &&
        aliasGesture.ToShortcutString() == "Ctrl+Alt+Space" &&
        remoteInjector.LastKeyGestureCount == 3, aliasResult);

    var unboundMap = RemoteKeyBindingStore.Defaults();
    unboundMap["nav.home"] = "";
    unboundMap["chapter.next"] = "PageDown";
    remoteBindingStore.UpdateFromSettings(unboundMap);
    var unboundPush = WsReceiveMatching(remoteWs, "bindings");
    var beforeUnboundCount = remoteInjector.LastKeyGestureCount;
    WsSendJson(remoteWs, "{\"type\":\"command\",\"id\":\"cmd-unbound\",\"command\":\"nav.home\"}");
    var unboundResult = WsReceiveMatching(remoteWs, "result", "cmd-unbound");
    Check("Cleared key bindings are rejected honestly and never inject a default",
        unboundPush.Contains("Not set") &&
        unboundResult.Contains("\"ok\":false") && unboundResult.Contains("NO_BINDING") &&
        remoteInjector.LastKeyGestureCount == beforeUnboundCount, unboundResult);

    WsSendJson(remoteWs, "{\"type\":\"mouse\",\"id\":\"mv1\",\"action\":\"move\",\"dx\":12,\"dy\":-4}");
    var mouseMoveReply = WsReceiveMatching(remoteWs, "mouseResult", "mv1");
    Check("Remote mouse move action is validated and reaches Windows mouse injector",
        mouseMoveReply.Contains("\"ok\":true") &&
        remoteInjector.LastMouseCommand == new RemoteMouseCommand(RemoteMouseAction.Move, 12, -4),
        mouseMoveReply);
    WsSendJson(remoteWs, "{\"type\":\"mouse\",\"id\":\"md1\",\"action\":\"leftDown\"}");
    var mouseDownReply = WsReceiveMatching(remoteWs, "mouseResult", "md1");
    Check("Remote mouse left button down tracks a held drag state",
        mouseDownReply.Contains("\"ok\":true") && remoteInjector.LeftDown);
    WsSendJson(remoteWs, "{\"type\":\"mouse\",\"id\":\"mu1\",\"action\":\"leftUp\"}");
    var mouseUpReply = WsReceiveMatching(remoteWs, "mouseResult", "mu1");
    WsSendJson(remoteWs, "{\"type\":\"mouse\",\"id\":\"mdbl\",\"action\":\"doubleClick\"}");
    var mouseDoubleReply = WsReceiveMatching(remoteWs, "mouseResult", "mdbl");
    WsSendJson(remoteWs, "{\"type\":\"mouse\",\"id\":\"mr1\",\"action\":\"rightClick\"}");
    var mouseRightReply = WsReceiveMatching(remoteWs, "mouseResult", "mr1");
    WsSendJson(remoteWs, "{\"type\":\"mouse\",\"id\":\"mw1\",\"action\":\"wheel\",\"delta\":-120}");
    var mouseWheelReply = WsReceiveMatching(remoteWs, "mouseResult", "mw1");
    Check("Remote mouse click, double-click, right-click and scroll actions execute",
        mouseUpReply.Contains("\"ok\":true") && !remoteInjector.LeftDown &&
        mouseDoubleReply.Contains("\"ok\":true") &&
        mouseRightReply.Contains("\"ok\":true") &&
        mouseWheelReply.Contains("\"ok\":true") &&
        remoteInjector.MouseCommands.Any(c => c.Action == RemoteMouseAction.DoubleClick) &&
        remoteInjector.MouseCommands.Any(c => c.Action == RemoteMouseAction.RightClick) &&
        remoteInjector.MouseCommands.Any(c => c.Action == RemoteMouseAction.Wheel && c.Delta == -120));
    var mouseCountBeforeBad = remoteInjector.MouseCommands.Count;
    WsSendJson(remoteWs, "{\"type\":\"mouse\",\"id\":\"mbad1\",\"action\":\"drag\"}");
    var mouseBadActionReply = WsReceiveMatching(remoteWs, "mouseResult", "mbad1");
    WsSendJson(remoteWs, "{\"type\":\"mouse\",\"id\":\"mbad2\",\"action\":\"move\",\"dx\":5000,\"dy\":0}");
    var mouseBadRangeReply = WsReceiveMatching(remoteWs, "mouseResult", "mbad2");
    WsSendJson(remoteWs, "{\"type\":\"mouse\",\"id\":\"mbad3\",\"action\":\"move\",\"dx\":\"x\",\"dy\":0}");
    var mouseBadTypeReply = WsReceiveMatching(remoteWs, "mouseResult", "mbad3");
    Check("Unknown and out-of-range mouse commands are rejected without injection",
        mouseBadActionReply.Contains("BAD_REQUEST") && mouseBadRangeReply.Contains("BAD_REQUEST") &&
        mouseBadTypeReply.Contains("BAD_REQUEST") &&
        remoteInjector.MouseCommands.Count == mouseCountBeforeBad);

    WsSendJson(remoteWs, "{\"type\":\"mouse\",\"id\":\"hold1\",\"action\":\"leftDown\"}");
    WsReceiveMatching(remoteWs, "mouseResult", "hold1");
    remoteWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "disconnect during drag", CancellationToken.None)
        .GetAwaiter().GetResult();
    for (var i = 0; i < 20 && remoteInjector.ReleaseAllInputsCount == 0; i++) Thread.Sleep(50);
    Check("Disconnecting during a drag releases held mouse buttons safely",
        remoteInjector.ReleaseAllInputsCount > 0 && !remoteInjector.LeftDown,
        $"releases={remoteInjector.ReleaseAllInputsCount}, leftDown={remoteInjector.LeftDown}");

    using (var badTokenWs = new ClientWebSocket())
    {
        badTokenWs.ConnectAsync(new Uri($"ws://127.0.0.1:{remoteServer.Port}/ws"), CancellationToken.None)
            .GetAwaiter().GetResult();
        WsReceiveJson(badTokenWs);
        WsSendJson(badTokenWs, "{\"type\":\"auth\",\"token\":\"invalid-token\"}");
        var badTokenReply = WsReceiveJson(badTokenWs);
        Check("Remote WebSocket rejects invalid/expired session token",
            badTokenReply.Contains("AUTH_EXPIRED"), badTokenReply);
    }
    using (var badCredWs = new ClientWebSocket())
    {
        badCredWs.ConnectAsync(new Uri($"ws://127.0.0.1:{remoteServer.Port}/ws"), CancellationToken.None)
            .GetAwaiter().GetResult();
        WsReceiveJson(badCredWs);
        WsSendJson(badCredWs, "{\"type\":\"auth\",\"username\":\"alice\",\"password\":\"wrong\"}");
        var badCredReply = WsReceiveJson(badCredWs);
        Check("Remote WebSocket rejects invalid Emby credentials",
            badCredReply.Contains("AUTH_FAILED"), badCredReply);
    }

    var persistedSessions = new RemoteSessionStore(remoteSessionPath, remoteLogger);
    var sessionFileText = File.ReadAllText(remoteSessionPath);
    Check("Remote session tokens are hashed and persist for reconnect after restart",
        persistedSessions.TryValidate(wsToken, out var storedSession) &&
        storedSession is not null && storedSession.UserName == "alice" &&
        !sessionFileText.Contains(wsToken));

    using (var discoveryUdp = new UdpClient(AddressFamily.InterNetwork))
    {
        discoveryUdp.Client.ReceiveTimeout = 2500;
        var probe = Encoding.UTF8.GetBytes(EmbyLauncher.Core.Remote.RemoteCommands.DiscoveryProbe);
        discoveryUdp.Send(probe, probe.Length, new IPEndPoint(IPAddress.Loopback, remoteServer.Port));
        IPEndPoint? discoverySender = null;
        string discoveryText = string.Empty;
        try
        {
            var received = discoveryUdp.Receive(ref discoverySender);
            discoveryText = Encoding.UTF8.GetString(received);
        }
        catch (SocketException) { /* reported below */ }
        Check("Remote UDP LAN discovery answers with non-secret service metadata",
            discoveryText.Contains("emby-launcher-remote") && discoveryText.Contains("remote-test-instance") &&
            discoveryText.Contains("\"port\":") && !discoveryText.Contains("secret") &&
            !discoveryText.Contains(remoteToken), discoveryText);
    }

    // PIN regeneration: the SettingsManager forces a new per-install PIN and persists it.
    var beforePin = remoteSettings.Current.Remote.Pin;
    var regenResult = remoteSettings.RegenerateRemotePin();
    var afterPin = remoteSettings.Current.Remote.Pin;
    Check("Regenerating the remote PIN produces a new 8-digit persisted PIN",
        regenResult.Success && !string.IsNullOrWhiteSpace(afterPin) && afterPin.Length == 8 &&
        beforePin != afterPin && !afterPin.Equals("4321"), regenResult.Error ?? string.Empty);
    // A regenerated PIN is not written plainly into settings.json (it lives in DPAPI).
    var settingsText = File.ReadAllText(remoteSettings.SettingsFilePath);
    Check("Regenerated PIN is never serialized into settings.json",
        !settingsText.Contains(afterPin) && !settingsText.Contains("\"Pin\""), settingsText);

    // Pairing info endpoint returns structured, usable connection data (no hardcoded address).
    var pairing = RemoteHttp(remoteServer.Port, "GET", "/api/pairing-info");
    bool pairingOk = false;
    try
    {
        using var pairingDoc = JsonDocument.Parse(pairing.Body);
        var p = pairingDoc.RootElement.GetProperty("pairing");
        pairingOk = pairing.Status == 200 &&
            p.GetProperty("service").GetString() == "emby-launcher-remote" &&
            p.GetProperty("protocol").GetInt32() == 2 &&
            p.GetProperty("version").GetString() == "1.0.0" &&
            p.GetProperty("id").GetString() == "remote-test-instance" &&
            p.GetProperty("pin").GetString() == "4321" &&
            p.GetProperty("pinRegenerable").GetBoolean() &&
            p.GetProperty("tls").GetBoolean() == false &&
            (p.GetProperty("url").GetString() ?? string.Empty).StartsWith("http://127.0.0.1:") &&
            p.GetProperty("authModes").EnumerateArray().Any() &&
            p.GetProperty("lanAddresses").EnumerateArray().Any();
    }
    catch { /* checked below */ }
    Check("Pairing info endpoint exposes receiver address, port, id, protocol version and PIN",
        pairingOk, pairing.Body);

    // Device disconnect: an authenticated Android controller can be force-disconnected.
    using (var disconnectWs = new ClientWebSocket())
    {
        disconnectWs.ConnectAsync(new Uri($"ws://127.0.0.1:{remoteServer.Port}/ws"), CancellationToken.None)
            .GetAwaiter().GetResult();
        WsReceiveJson(disconnectWs);
        WsSendJson(disconnectWs, "{\"type\":\"auth\",\"pin\":\"4321\",\"client\":\"disconnect-test\",\"deviceName\":\"Disconnect Phone\"}");
        _ = WsReceiveJson(disconnectWs);
        var target = remoteServer.GetConnectedDevices()
            .FirstOrDefault(d => d.DeviceName == "Disconnect Phone")?.ConnectionId;
        var didDisconnect = target is not null &&
            remoteServer.DisconnectDeviceAsync(target).GetAwaiter().GetResult();
        for (var i = 0; i < 40 && target is not null &&
             remoteServer.GetConnectedDevices().Any(d => d.ConnectionId == target); i++)
            Thread.Sleep(50);
        Check("Force-disconnect removes an authenticated Android device from the receiver",
            didDisconnect && (target is null || !remoteServer.GetConnectedDevices().Any(d => d.ConnectionId == target)));
        try { disconnectWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).GetAwaiter().GetResult(); }
        catch { /* ignore */ }
    }
    Check("Disconnecting a non-existent device returns false",
        remoteServer.DisconnectDeviceAsync("does-not-exist").GetAwaiter().GetResult() == false);

    try { remoteWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).GetAwaiter().GetResult(); }
    catch { /* ignore */ }
    remoteServer.StopAsync().GetAwaiter().GetResult();
    bool remoteRefusedAfterStop = false;
    try { RemoteHttp(remoteServer.Port, "GET", "/api/health"); }
    catch { remoteRefusedAfterStop = true; }
    Check("Remote Stop closes the listener and rejects new connections",
        !remoteServer.IsRunning && remoteRefusedAfterStop);
    remoteServer.Dispose();
    try { Directory.Delete(remoteDir, true); } catch { /* best effort */ }
}
catch (Exception ex)
{
    Check("Emby Remote protocol tests execute", false, ex.ToString());
}

var remoteXaml = Read("src", "EmbyLauncher.App", "Views", "RemoteView.xaml");
Check("Emby Remote page exposes toggle, status, start/stop, addresses, QR, PIN and devices",
    remoteXaml.Contains("IsEnabledSetting") && remoteXaml.Contains("StatusText") &&
    remoteXaml.Contains("StartCommand") && remoteXaml.Contains("StopCommand") &&
    remoteXaml.Contains("RegeneratePinCommand") && remoteXaml.Contains("DisconnectDeviceCommand") &&
    remoteXaml.Contains("ServerAddress") && remoteXaml.Contains("LanUrls") &&
    remoteXaml.Contains("QrCodeImage") && remoteXaml.Contains("ConnectedDevices") &&
    remoteXaml.Contains("PinText") && remoteXaml.Contains("SecurityText"));
Check("Emby Remote QR encodes structured pairing info, not just a bare address",
    remoteXaml.Contains("QrPayload") && remoteXaml.Contains("PairingInfoJson"));
Check("Emby Remote connected-device Run bindings are one-way (no read-only TwoWay crash)",
    remoteXaml.Contains("Binding Address, Mode=OneWay") &&
    remoteXaml.Contains("Binding ConnectedText, Mode=OneWay") &&
    !remoteXaml.Contains("Run Text=\"{Binding Address}\"") &&
    !remoteXaml.Contains("Run Text=\"{Binding ConnectedText}\""));
var bottomNavXaml = Read("src", "EmbyLauncher.App", "MainWindow.xaml");
Check("Floating bottom navigation keeps only media destinations and moves technical pages into Settings",
    bottomNavXaml.Contains("x:Name=\"BottomNavPill\"") &&
    bottomNavXaml.Contains("NavigateDashboardCommand") &&
    bottomNavXaml.Contains("NavigateLibrariesCommand") &&
    bottomNavXaml.Contains("NavigateSearchCommand") &&
    bottomNavXaml.Contains("NavigateSettingsCommand") &&
    !bottomNavXaml.Contains("NavigateRemoteCommand") &&
    !bottomNavXaml.Contains("NavigateServerCommand") &&
    !bottomNavXaml.Contains("NavigatePlayersCommand") &&
    !bottomNavXaml.Contains("NavigateDiagnosticsCommand") &&
    !bottomNavXaml.Contains("NavigateSetupCommand") &&
    !bottomNavXaml.Contains("SidebarPanel") &&
    bottomNavXaml.Contains("OpenAccountSettingsCommand") &&
    Read("src", "EmbyLauncher.App", "ViewModels", "SettingsViewModels.cs").Contains("SettingsSections.RemoteApp"));

var settingsEditorXaml = Read("src", "EmbyLauncher.App", "Views", "SettingsView.xaml");
Check("Settings exposes Remote Controls key-binding editor with record/clear/reset/save controls",
    settingsEditorXaml.Contains("app-remote-controls") &&
    settingsEditorXaml.Contains("RemoteBindingGroups") &&
    settingsEditorXaml.Contains("RemoteRecordingHint") &&
    settingsEditorXaml.Contains("RecordButtonText") &&
    settingsEditorXaml.Contains("ResetRemoteBindingCommand") &&
    settingsEditorXaml.Contains("ClearRemoteBindingCommand") &&
    settingsEditorXaml.Contains("SaveRemoteBindingsCommand") &&
    settingsEditorXaml.Contains("CancelRemoteBindingsCommand") &&
    settingsEditorXaml.Contains("RestoreDefaultRemoteBindingsCommand"));

// Android UI assertions live in the standalone EMBY-External-Launcher-Mobile repository.

Console.WriteLine();
Console.WriteLine("== WPF view smoke test ==");
try
{
    if (System.Windows.Application.Current is null)
    {
        var wpfApp = new System.Windows.Application();
        wpfApp.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/EmbyLauncher.App;component/Themes/DarkTheme.xaml")
        });
        wpfApp.Resources["MediaMetadataVisibility"] = Visibility.Visible;
        wpfApp.Resources["PosterTileWidth"] = 164.0;
    }

    var smokeDir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "smoke-" + Guid.NewGuid().ToString("N"));
    var smokeLogger = new AppLogger(smokeDir);
    var smokeSettings = new SettingsManager(smokeLogger, smokeDir);
    using var smokeConnection = new ConnectionManager(smokeSettings, smokeLogger);

    var setupView = new EmbyLauncher.App.Views.SetupView();
    var dashboardView = new EmbyLauncher.App.Views.DashboardView();
    var libraryView = new EmbyLauncher.App.Views.LibraryView();
    var detailsSmoke = new EmbyLauncher.App.Views.DetailsView();
    var serverSmoke = new EmbyLauncher.App.Views.ServerView();
    var playersView = new EmbyLauncher.App.Views.PlayersView();
    var diagnosticsView = new EmbyLauncher.App.Views.DiagnosticsView();
    var settingsView = new EmbyLauncher.App.Views.SettingsView();
    var searchView = new EmbyLauncher.App.Views.SearchView();
    var remoteView = new EmbyLauncher.App.Views.RemoteView();
    var serverSetupView = new EmbyLauncher.App.Views.ServerSetupView();
    var serverDashboardView = new EmbyLauncher.App.Views.ServerDashboardView();

    // MainViewModel resolves pages from the application's view registry.
    EmbyLauncher.App.App.Views.Clear();
    foreach (var registered in new object[]
             { setupView, dashboardView, libraryView, detailsSmoke, serverSmoke,
               playersView, diagnosticsView, settingsView, searchView, remoteView,
               serverSetupView, serverDashboardView })
        EmbyLauncher.App.App.Views.Add(registered);

    var smokeMain = new EmbyLauncher.App.ViewModels.MainViewModel(
        smokeLogger, smokeSettings, smokeConnection,
        setupView, dashboardView, libraryView, detailsSmoke,
        serverSmoke, playersView, diagnosticsView, settingsView, searchView, remoteView,
        serverSetupView, serverDashboardView);

    // DataContexts are now attached; force a layout pass so every binding is
    // evaluated (this is what catches TwoWay bindings on read-only properties).
    var views = new UserControl[]
    {
        setupView, dashboardView, libraryView, detailsSmoke,
        serverSmoke, playersView, diagnosticsView, settingsView, searchView, remoteView,
        serverSetupView, serverDashboardView
    };
    foreach (var view in views)
    {
        try
        {
            view.Measure(new Size(1200, 820));
            view.Arrange(new Rect(0, 0, 1200, 820));
            view.UpdateLayout();
            Check($"View {view.GetType().Name} lays out with its view model", true);
        }
        catch (Exception ex)
        {
            Check($"View {view.GetType().Name} lays out with its view model", false, ex.Message);
        }
    }

    // The settings center must expose every requested section.
    var sectionKeys = smokeMain.SettingsVm.Navigation.Select(n => n.Key).ToList();
    Check("Settings center exposes all groups and sections",
        sectionKeys.Count == 28 &&
        sectionKeys.Contains("server-storage") &&
        sectionKeys.Contains("app-general") && sectionKeys.Contains("app-playback") &&
        sectionKeys.Contains("app-keyboard") && sectionKeys.Contains("app-remote-controls") &&
        sectionKeys.Contains("app-users") && sectionKeys.Contains("app-players") &&
        sectionKeys.Contains("app-remote") && sectionKeys.Contains("app-server-info") &&
        sectionKeys.Contains("app-diagnostics") &&
        sectionKeys.Contains("user-display") &&
        sectionKeys.Contains("user-home") && sectionKeys.Contains("user-playback") &&
        sectionKeys.Contains("user-subtitles") && sectionKeys.Contains("user-profile") &&
        sectionKeys.Contains("user-notifications") && sectionKeys.Contains("server-dashboard") &&
        sectionKeys.Contains("server-general") && sectionKeys.Contains("server-users") &&
        sectionKeys.Contains("server-premiere") && sectionKeys.Contains("server-library") &&
        sectionKeys.Contains("server-livetv") && sectionKeys.Contains("server-network") &&
        sectionKeys.Contains("server-transcoding") && sectionKeys.Contains("server-database") &&
        sectionKeys.Contains("server-conversions") && sectionKeys.Contains("server-tasks") &&
        sectionKeys.Contains("server-logs"), string.Join(", ", sectionKeys));
    Check("Users settings exposes saved account management and empty state",
        smokeMain.SettingsVm.Users.IsEmpty && smokeMain.SettingsVm.Users.AddAccountCommand is not null &&
        smokeMain.SettingsVm.Users.SwitchAccountCommand is not null);
    smokeMain.SettingsVm.SelectSection("app-remote");
    Check("Technical pages are hosted inside the Settings center",
        smokeMain.SettingsVm.IsEmbeddedSection &&
        ReferenceEquals(smokeMain.SettingsVm.EmbeddedView, remoteView) &&
        !smokeMain.SettingsVm.ShowSettingsHeader);
    smokeMain.SettingsVm.SelectSection("app-users");
    Check("Settings Users section is a first-class category",
        smokeMain.SettingsVm.SelectedSectionKey == "app-users" &&
        smokeMain.SettingsVm.SelectedSectionTitle == "Users");
    smokeMain.SettingsVm.SelectSection("app-general");

    // Homepage artwork-first layout with real tiles + live artwork size setting.
    try
    {
        var movieTile = new EmbyLauncher.App.ViewModels.ItemTile(new BaseItemDto
        {
            Id = "home-movie", Name = "A Very Long Movie Title That Should Marquee Smoothly",
            Type = "Movie", MediaType = "Video", ProductionYear = 2024,
            RunTimeTicks = TimeSpan.FromMinutes(112).Ticks,
            ImageTags = new Dictionary<string, string> { ["Primary"] = "tag-m" }
        });
        var episodeTile = new EmbyLauncher.App.ViewModels.ItemTile(new BaseItemDto
        {
            Id = "home-episode", Name = "Pilot", Type = "Episode", MediaType = "Video",
            ParentIndexNumber = 1, IndexNumber = 2, SeriesName = "Stub Show",
            RunTimeTicks = TimeSpan.FromMinutes(42).Ticks
        });
        var homeSection = new EmbyLauncher.App.ViewModels.HomeSection("test", "Continue Watching", false, "Empty");
        homeSection.Items.Add(movieTile);
        homeSection.Items.Add(episodeTile);
        homeSection.NotifyContents();
        smokeMain.Dashboard.Sections.Add(homeSection);
        smokeMain.Dashboard.RefreshArtworkMetrics();
        Check("Homepage tiles use poster and wide artwork dimensions",
            Math.Abs(movieTile.ArtworkWidth - movieTile.ArtworkHeight / 1.5) < 0.6 &&
            episodeTile.ArtworkWidth > episodeTile.ArtworkHeight &&
            episodeTile.ArtworkWidth > movieTile.ArtworkWidth,
            $"{movieTile.ArtworkWidth}x{movieTile.ArtworkHeight}, {episodeTile.ArtworkWidth}x{episodeTile.ArtworkHeight}");
        var artworkBefore = movieTile.ArtworkWidth;
        smokeMain.SettingsVm.HomeArtworkSize = "Large";
        smokeMain.Dashboard.RefreshArtworkMetrics();
        Check("Artwork size setting applies immediately to homepage tiles",
            movieTile.ArtworkWidth > artworkBefore &&
            Math.Abs(movieTile.ArtworkWidth - 280) < 0.6 &&
            Math.Abs(episodeTile.ArtworkWidth - Math.Round(280 * 1.8)) < 0.6,
            $"{movieTile.ArtworkWidth}, {episodeTile.ArtworkWidth}");
        smokeMain.SettingsVm.HomeArtworkWidth = 250;
        smokeMain.Dashboard.RefreshArtworkMetrics();
        Check("Precise artwork width slider updates tiles and persists",
            Math.Abs(movieTile.ArtworkWidth - 250) < 0.6 &&
            smokeSettings.Current.Display.HomeArtworkWidth == 250,
            $"{movieTile.ArtworkWidth}/{smokeSettings.Current.Display.HomeArtworkWidth}");
        dashboardView.Measure(new Size(1200, 820));
        dashboardView.Arrange(new Rect(0, 0, 1200, 820));
        dashboardView.UpdateLayout();
        Check("Homepage with media tiles lays out without errors", true);

        // Library tile metrics, 16:9 ratio and grid/list persistence.
        Check("Emby Remote view model starts stopped in the smoke environment",
            !smokeMain.Remote.IsRunning && smokeMain.Remote.StatusText == "Stopped" &&
            smokeMain.Remote.IsEnabledSetting == false &&
            smokeMain.Remote.ConnectedDevices.Count == 0);

        var bindingVm = smokeMain.SettingsVm;
        var bindingRows = bindingVm.RemoteBindingGroups.SelectMany(g => g.Items).ToList();
        Check("Remote Controls key-binding editor lists all actions in organized categories",
            bindingVm.RemoteBindingGroups.Count == 7 &&
            bindingVm.RemoteBindingGroups.Select(g => g.Title).SequenceEqual(
                new[] { "Navigation", "Playback", "Chapters", "Audio", "Audio Tracks", "Subtitles", "Display" }) &&
            bindingRows.Count == EmbyLauncher.Core.Remote.RemoteCommands.All.Count &&
            bindingRows.All(r => !string.IsNullOrWhiteSpace(r.Label) && !string.IsNullOrWhiteSpace(r.DisplayGesture)),
            $"groups={bindingVm.RemoteBindingGroups.Count}, rows={bindingRows.Count}");
        var navHomeRow = bindingRows.First(r => r.ActionId == "nav.home");
        var skipForwardRow = bindingRows.First(r => r.ActionId == "play.skipForward");
        bindingVm.ToggleRecordRemoteBinding(navHomeRow);
        Check("Record Key enters recording mode with a clear prompt",
            navHomeRow.IsRecording && bindingVm.IsRecordingRemoteBinding &&
            navHomeRow.DisplayGesture.Contains("Press a key") &&
            bindingVm.RemoteRecordingHint.Contains("press a key"));
        var modifierOnly = bindingVm.CaptureRemoteWpfKey(Key.LeftShift, ModifierKeys.Shift, out _);
        Check("Modifier-only input is not saved as a binding",
            modifierOnly == EmbyLauncher.App.ViewModels.RemoteBindingCaptureOutcome.ModifierOnly &&
            navHomeRow.IsRecording && navHomeRow.Gesture == "Home" &&
            bindingVm.RemoteRecordingHint.Contains("modifiers held"));
        var conflictOutcome = bindingVm.CaptureRemoteWpfKey(Key.F,
            ModifierKeys.Control | ModifierKeys.Shift, out var conflictRow);
        Check("Duplicate binding raises a conflict without overwriting either action",
            conflictOutcome == EmbyLauncher.App.ViewModels.RemoteBindingCaptureOutcome.Conflict &&
            conflictRow?.ActionId == "play.skipForward" &&
            navHomeRow.Gesture == "Home" && navHomeRow.IsRecording &&
            conflictRow!.Gesture == "Ctrl+Shift+F");
        bindingVm.ConfirmReplacePendingRemoteBinding(conflictRow!);
        Check("Confirming conflict replaces the old binding and shows recorded combination immediately",
            navHomeRow.Gesture == "Ctrl+Shift+F" && navHomeRow.DisplayGesture == "Ctrl + Shift + F" &&
            skipForwardRow.Gesture == string.Empty && !navHomeRow.IsRecording &&
            bindingVm.HasRemoteBindingChanges);
        bindingVm.SaveRemoteBindings();
        var reloadedRemoteSettings = new SettingsManager(smokeLogger, smokeDir);
        var reloadedMap = reloadedRemoteSettings.Current.Remote.KeyBindings;
        Check("Saved remote key bindings persist across restarts and update live store",
            reloadedMap.TryGetValue("nav.home", out var reloadedNavHome) && reloadedNavHome == "Ctrl+Shift+F" &&
            reloadedMap.TryGetValue("play.skipForward", out var reloadedSkipForward) && reloadedSkipForward == string.Empty &&
            smokeMain.Remote.KeyBindings.GetGesture("nav.home")?.ToShortcutString() == "Ctrl+Shift+F" &&
            !bindingVm.HasRemoteBindingChanges,
            $"keys={reloadedMap.Count}, nav.home={(reloadedMap.TryGetValue("nav.home", out var v) ? v : "<missing>")}");
        bindingVm.ClearRemoteBinding(navHomeRow);
        Check("Clear binding displays Not set in the editor",
            navHomeRow.Gesture == string.Empty && navHomeRow.DisplayGesture == "Not set" &&
            bindingVm.HasRemoteBindingChanges);
        bindingVm.ResetRemoteBinding(navHomeRow);
        Check("Reset individual binding restores its default immediately",
            navHomeRow.Gesture == "Home" && navHomeRow.DisplayGesture == "Home");
        bindingVm.RestoreDefaultRemoteBindings();
        Check("Restore Default Bindings restores every action in the editor",
            bindingRows.All(r =>
            {
                var def = EmbyLauncher.Core.Remote.RemoteCommands.Get(r.ActionId);
                return def is not null &&
                       r.Gesture == EmbyLauncher.Core.Remote.RemoteKeyGesture.Parse(def.DefaultGesture).ToShortcutString();
            }));
        bindingVm.SaveRemoteBindings();
        bindingVm.ToggleRecordRemoteBinding(navHomeRow);
        bindingVm.CaptureRemoteWpfKey(Key.K, ModifierKeys.Control, out _);
        bindingVm.CancelRemoteBindings();
        var refreshedNavHome = bindingVm.RemoteBindingGroups.SelectMany(g => g.Items)
            .First(r => r.ActionId == "nav.home");
        Check("Cancel Changes discards unsaved bindings and ends recording",
            refreshedNavHome.Gesture == "Home" && !bindingVm.HasRemoteBindingChanges &&
            !bindingVm.IsRecordingRemoteBinding && refreshedNavHome.DisplayGesture == "Home");

        var libraryTile = new EmbyLauncher.App.ViewModels.ItemTile(new BaseItemDto
        {
            Id = "lib-movie", Name = "Sample Movie", Type = "Movie", MediaType = "Video",
            ProductionYear = 2024, RunTimeTicks = TimeSpan.FromMinutes(95).Ticks
        });
        smokeMain.Library.Items.Add(libraryTile);
        smokeMain.Library.UpdateViewport(1664, 770);
        smokeMain.Library.RefreshLibraryMetrics();
        var effectiveLibraryDensity = smokeSettings.Current.Display.ResolveLibraryDensity();
        var initialLibraryMetrics = EmbyLauncher.App.ViewModels.LibraryLayoutMetrics.Calculate(
            1664, 770, effectiveLibraryDensity);
        Check("Library tiles use responsive density-based 16:9 metrics",
            effectiveLibraryDensity == 5 &&
            smokeMain.Library.ColumnCount == initialLibraryMetrics.Columns &&
            Math.Abs(libraryTile.ArtworkWidth - initialLibraryMetrics.TileWidth) < 0.6 &&
            Math.Abs(libraryTile.ArtworkHeight - initialLibraryMetrics.TileHeight) < 0.6 &&
            Math.Abs(libraryTile.ArtworkWidth / libraryTile.ArtworkHeight - 16.0 / 9.0) < 0.01,
            $"{libraryTile.ArtworkWidth:0.##}x{libraryTile.ArtworkHeight:0.##}, cols={smokeMain.Library.ColumnCount}");

        smokeMain.SettingsVm.LibraryDensity = 1;
        Check("Library density minimum creates one large artwork per row immediately",
            smokeMain.Library.ColumnCount == 1 &&
            smokeSettings.Current.Display.LibraryDensity == 1 &&
            Math.Abs(libraryTile.ArtworkWidth - 1648) < 0.6 &&
            Math.Abs(libraryTile.ArtworkHeight / libraryTile.ArtworkWidth - 9.0 / 16.0) < 0.001,
            $"{libraryTile.ArtworkWidth:0.##}x{libraryTile.ArtworkHeight:0.##}, cols={smokeMain.Library.ColumnCount}");

        smokeMain.SettingsVm.LibraryDensity = 10;
        Check("Library density maximum creates a dense multi-column 16:9 grid",
            smokeMain.Library.ColumnCount > initialLibraryMetrics.Columns &&
            smokeMain.Library.VisibleRowCount > 1 &&
            libraryTile.ArtworkWidth < initialLibraryMetrics.TileWidth &&
            Math.Abs(libraryTile.ArtworkWidth / libraryTile.ArtworkHeight - 16.0 / 9.0) < 0.01 &&
            smokeSettings.Current.Display.LibraryDensity == 10,
            $"cols={smokeMain.Library.ColumnCount}, rows={smokeMain.Library.VisibleRowCount}, tile={libraryTile.ArtworkWidth:0.##}");

        smokeMain.SettingsVm.LibraryDensity = 4;
        Check("Library density intermediate value applies immediately and persists",
            smokeMain.Library.ColumnCount == 4 &&
            Math.Abs(libraryTile.ArtworkWidth - 400) < 0.6 &&
            Math.Abs(libraryTile.ArtworkHeight - 225) < 0.6 &&
            smokeMain.SettingsVm.LibraryDensityText == "4 / 10" &&
            smokeSettings.Current.Display.LibraryDensity == 4,
            $"{libraryTile.ArtworkWidth:0.##}x{libraryTile.ArtworkHeight:0.##}, cols={smokeMain.Library.ColumnCount}");

        smokeMain.Library.UpdateViewport(1824, 770);
        var collapsedMetrics = EmbyLauncher.App.ViewModels.LibraryLayoutMetrics.Calculate(1824, 770, 4);
        Check("Library grid reflows when the available width grows",
            smokeMain.Library.ColumnCount == collapsedMetrics.Columns &&
            Math.Abs(libraryTile.ArtworkWidth - collapsedMetrics.TileWidth) < 0.6,
            $"cols={smokeMain.Library.ColumnCount}, tile={libraryTile.ArtworkWidth:0.##}");

        smokeMain.SettingsVm.LibraryDensity = 6;
        smokeMain.Library.UpdateViewport(1664, 770);
        var listBefore = smokeSettings.Current.Display.ListViewByDefault;
        smokeMain.Library.IsGrid = !smokeMain.Library.IsGrid;
        Check("Library grid/list toggle persists to settings",
            smokeSettings.Current.Display.ListViewByDefault != listBefore &&
            smokeSettings.Current.Display.ListViewByDefault == !smokeMain.Library.IsGrid);
        smokeMain.Library.IsGrid = true;
    }
    catch (Exception ex)
    {
        Check("Homepage with media tiles lays out without errors", false, ex.Message);
    }

    try
    {
        var mainWindow = new EmbyLauncher.App.MainWindow { DataContext = smokeMain };
        Check("Main window is borderless content-first with floating nav pill and no sidebar panel",
            mainWindow.WindowStyle == WindowStyle.None &&
            mainWindow.ResizeMode == ResizeMode.NoResize &&
            mainWindow.WindowState == WindowState.Maximized &&
            mainWindow.FindName("BottomNavPill") is Border &&
            mainWindow.FindName("SidebarPanel") is null &&
            smokeMain.IsSidebarCollapsed == smokeSettings.Current.General.SidebarCollapsed &&
            smokeMain.SidebarToggleLabel is "Collapse" or "Expand");
        mainWindow.Close();
    }
    catch (Exception ex)
    {
        Check("Main window is borderless content-first with floating nav pill and no sidebar panel", false, ex.Message);
    }

    Check("Keyboard shortcut gestures parse", ShortcutService.TryParseGesture("Ctrl+F", out _) &&
                                              ShortcutService.TryParseGesture("Alt+Left", out _) &&
                                              !ShortcutService.TryParseGesture("not+a+key", out _));
    Check("Configurable player video-navigation shortcuts parse",
        ShortcutService.TryParseGesture("Ctrl+Left", out var prevVideoGesture) &&
        prevVideoGesture.Key == Key.Left && prevVideoGesture.Modifiers == ModifierKeys.Control &&
        ShortcutService.TryParseGesture("Alt+Shift+Right", out var nextVideoGesture) &&
        nextVideoGesture.Key == Key.Right &&
        nextVideoGesture.Modifiers == (ModifierKeys.Alt | ModifierKeys.Shift) &&
        !ShortcutService.TryParseGesture("Ctrl+NotAKey", out _));

    var setupVm = smokeMain.Setup;
    setupVm.Host = "192.168.0.104";
    setupVm.Port = "8096";
    setupVm.UseHttps = false;
    setupVm.BasePath = string.Empty;
    Check("Setup view model resolves bare host and port",
        setupVm.EffectiveUrl == "http://192.168.0.104:8096", setupVm.EffectiveUrl);
    setupVm.Host = "192.168.0.104:8096";
    setupVm.Port = "9999";
    Check("Setup view model respects an explicit port in the host field",
        setupVm.EffectiveUrl == "http://192.168.0.104:8096", setupVm.EffectiveUrl);
    Check("Setup view model exposes the Emby Connect and manual sign-in modes",
        setupVm.IsEmbyConnectMode != setupVm.IsManualMode);
    Check("First-launch wizard starts on Welcome with no saved connection",
        setupVm.IsWelcomeStep && !setupVm.CanDismissWizard);
    smokeMain.OpenSetupForAddServer();
    Check("Adding a server opens method selection without the first-launch welcome",
        setupVm.IsChooseMethodStep && !setupVm.IsWelcomeStep && setupVm.CanDismissWizard);
    setupVm.BeginOnboarding();
    Check("Onboarding can be reset to the Welcome step",
        setupVm.IsWelcomeStep);
    setupVm.BeginAddServer();
    setupVm.GoToManualAddressCommand.Execute(null);
    setupVm.ServerUrlInput = "not a valid address";
    setupVm.ManualContinueCommand.Execute(null);
    Check("Manual address stage validates input before contacting a server",
        setupVm.IsManualAddressStep && setupVm.HasWizardError && !setupVm.IsBusy);
    setupVm.BeginOnboarding();

    // Settings → Users account management and recovery flows.
    var manageProfile = new ServerProfile
    {
        Name = "Living Room", ServerName = "Living Room Emby", Url = "http://127.0.0.1:8096",
        Username = "alice", UserDisplayName = "Alice", AuthMethod = AuthMethod.UserPassword
    };
    smokeSettings.AddOrUpdateProfile(manageProfile);
    Check("Users settings lists saved accounts",
        smokeMain.SettingsVm.Users.Accounts.Count == 1 &&
        smokeMain.SettingsVm.Users.Accounts[0].Name == "Living Room Emby" &&
        smokeMain.SettingsVm.Users.Accounts[0].Username == "Alice");
    smokeMain.OpenSetupForEdit(manageProfile);
    Check("Editing a saved server opens the address step without onboarding",
        setupVm.IsManualAddressStep && setupVm.ServerUrlInput == manageProfile.Url &&
        setupVm.AuthMethod == AuthMethod.UserPassword && setupVm.CanDismissWizard);
    smokeMain.OpenSetupForReauthenticate(manageProfile, "Session expired");
    Check("Reauthentication opens sign-in with the saved username and no password",
        setupVm.IsSignInStep && setupVm.Username == "alice" && setupVm.Password == string.Empty &&
        setupVm.WizardError.Contains("Session expired", StringComparison.Ordinal));
    setupVm.BeginRestoreProblem(manageProfile, new AuthResult
    {
        Issue = AuthIssue.ServerUnreachable, Error = "offline"
    });
    Check("Temporary server outage keeps the saved profile and does not show onboarding",
        setupVm.IsConnectionProblemStep && setupVm.CanDismissWizard &&
        smokeSettings.Current.Profiles.Count == 1 &&
        setupVm.ConnectionProblemMessage.Contains("safe", StringComparison.OrdinalIgnoreCase));
    setupVm.BeginRestoreProblem(manageProfile, new AuthResult
    {
        Issue = AuthIssue.InvalidCredential, Error = "rejected"
    });
    Check("Expired or rejected saved session shows reauthentication",
        setupVm.IsSignInStep && smokeSettings.Current.Profiles.Count == 1);
    smokeMain.SettingsVm.Users.Refresh();
    var manageCard = smokeMain.SettingsVm.Users.Accounts.First();
    smokeMain.SettingsVm.Users.RemoveAccountCommand.Execute(manageCard);
    Check("Removing a saved account requests confirmation",
        smokeMain.SettingsVm.Users.IsRemoveConfirmVisible);
    smokeMain.SettingsVm.Users.CancelRemoveCommand.Execute(null);
    Check("Removal confirmation can be cancelled",
        !smokeMain.SettingsVm.Users.IsRemoveConfirmVisible &&
        smokeSettings.Current.Profiles.Count == 1);
    smokeMain.SettingsVm.Users.RemoveAccountCommand.Execute(manageCard);
    smokeMain.SettingsVm.Users.ConfirmRemoveCommand.Execute(null);
    Check("Confirmed account removal deletes the saved profile",
        smokeSettings.Current.Profiles.All(p => p.Id != manageProfile.Id) &&
        smokeMain.SettingsVm.Users.IsEmpty);

    try { Directory.Delete(smokeDir, true); } catch { /* best effort */ }
}
catch (Exception ex)
{
    Check("WPF views can be created", false, ex.Message);
}

// Opt-in live Emby Connect endpoint probe with deliberately invalid
// credentials. It verifies request shape/endpoint reachability only; a real
// account sign-in is never automated.
if (Environment.GetEnvironmentVariable("EMBY_TEST_LIVE_CONNECT") == "1")
{
    Console.WriteLine();
    Console.WriteLine("== Live Emby Connect endpoint (invalid-credential probe) ==");
    var connectProbeLogger = new AppLogger(Path.Combine(Path.GetTempPath(), "emby-launcher-tests",
        "live-connect-" + Guid.NewGuid().ToString("N")));
    using var liveConnect = new EmbyConnectService(connectProbeLogger, timeout: TimeSpan.FromSeconds(15));
    var invalid = liveConnect.SignInAsync("emby-launcher-invalid-" + Guid.NewGuid().ToString("N"),
        "not-a-real-password").GetAwaiter().GetResult();
    Check("Live Emby Connect endpoint is reachable and rejects invalid credentials",
        !invalid.Success && invalid.Issue is AuthIssue.InvalidCredential or AuthIssue.Forbidden or AuthIssue.HttpError,
        $"issue={invalid.Issue} error={invalid.Error}");
    if (!invalid.Success && invalid.Issue != AuthIssue.InvalidCredential)
        Console.WriteLine("      note: unexpected cloud status: " + invalid.Error);
}

// Opt-in real internal-player verification: play a live Emby audio stream in
// the LibVLC engine and exercise the shared Emby playback session.
if (Environment.GetEnvironmentVariable("EMBY_TEST_INTERNAL_PLAYBACK") == "1" && serverReachable)
{
    Console.WriteLine();
    Console.WriteLine("== Internal playback engine (live Emby stream) ==");
    var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Emby External Launcher");
    var playLogger = new AppLogger(Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "internal-playback"));
    var playSettings = new SettingsManager(playLogger, appData);
    var playProfile = playSettings.ActiveProfile ?? playSettings.Current.Profiles.FirstOrDefault();
    var playBundle = playProfile is null ? null : playSettings.LoadCredentials(playProfile.Id);
    var playSecret = playBundle?.ApiKey ?? playBundle?.AccessToken;

    if (playProfile is not null && (!string.IsNullOrWhiteSpace(playSecret) || !string.IsNullOrWhiteSpace(playBundle?.Password)))
    {
        var playUrl = string.IsNullOrWhiteSpace(playProfile.Url) ? testUrl : playProfile.Url;
        using var api = new EmbyApiClient(playUrl, "tests-internal-device", playLogger, 30);
        var auth = playProfile.AuthMethod == AuthMethod.UserPassword && !string.IsNullOrWhiteSpace(playBundle?.Password)
            ? api.AuthenticatePasswordAsync(playProfile.Username ?? string.Empty, playBundle!.Password).GetAwaiter().GetResult()
            : playBundle?.ApiKey is not null
                ? api.AuthenticateApiKeyAsync(playBundle.ApiKey, playProfile.UserId).GetAwaiter().GetResult()
                : api.AuthenticateTokenAsync(playBundle?.AccessToken ?? string.Empty, playProfile.UserId).GetAwaiter().GetResult();
        Check("Internal playback authenticates against the live server", auth.Success, auth.Error);
        if (auth.Success)
        {
            var tracks = api.GetItemsAsync(new ItemQuery
            {
                Recursive = true, IncludeItemTypes = "Audio", Limit = 5, SortBy = "DateCreated"
            }).GetAwaiter().GetResult();
            if (tracks?.Items?.Count is null or 0)
                tracks = api.GetItemsAsync(new ItemQuery
                {
                    Recursive = true, IncludeItemTypes = "Movie", Limit = 1, SortBy = "DateCreated"
                }).GetAwaiter().GetResult();
            var playItem = tracks?.Items?.FirstOrDefault();
            Check("Live audio items are available for internal playback", playItem is not null,
                $"count={tracks?.Items?.Count ?? 0}");

            if (playItem is not null)
            {
                var resolver = new MediaSourceResolver(api, playLogger);
                var source = resolver.ResolveAsync(playItem, playSettings.Current.Playback).GetAwaiter().GetResult();
                Check("Internal source resolves from verified Emby data",
                    source is not null && !string.IsNullOrWhiteSpace(source.Url), source?.DisplayNote);

                if (source is not null)
                {
                    using var engine = new LibVlcEngine(playLogger, audioOnly: true, hardwareAcceleration: false);
                    Check("Internal engine opens the Emby audio stream",
                        engine.PlayAsync(source, 0).GetAwaiter().GetResult());
                    var deadline = DateTime.UtcNow.AddSeconds(12);
                    while (engine.Player.Time <= 0 && DateTime.UtcNow < deadline) Thread.Sleep(200);
                    Check("Internal engine advances playback position",
                        engine.Player.Time > 0, $"time={engine.Player.Time}ms, state={engine.Player.State}");

                    using var session = new PlaybackSessionManager(api, playLogger, playSettings);
                    session.StartAsync(playItem, source, 0, null).GetAwaiter().GetResult();
                    session.PushStatusAsync(new PlaybackStatusSnapshot
                    {
                        State = PlaybackStateKind.Playing,
                        PositionTicks = TimeSpan.FromSeconds(2).Ticks,
                        DurationTicks = source.RunTimeTicks,
                        VolumeLevel = 80,
                        IsMuted = false,
                        CanSeek = true
                    }).GetAwaiter().GetResult();
                    session.StopAsync(TimeSpan.FromSeconds(3).Ticks, false).GetAwaiter().GetResult();
                    Check("Emby session reports start/progress/stop without conflict", !session.HasSession);
                    engine.StopAsync().GetAwaiter().GetResult();
                }
            }
        }
    }
    else Console.WriteLine("SKIP  internal playback (no stored credential)");
}
else Console.WriteLine("SKIP  internal playback (set EMBY_TEST_INTERNAL_PLAYBACK=1)");

Console.WriteLine();
Console.WriteLine("== Percentage playback sync ==");
PlaybackSyncTests.Run(Check);

Console.WriteLine();
Console.WriteLine("== Persistence, security, migration & backup regression tests ==");
PersistenceRegressionTests.Run(Check);

Console.WriteLine();
Console.WriteLine("== Playback navigation, queue ordering & library preferences ==");
EmbyLauncher.Tests.PlaybackNavigationTests.Run(Check);

Console.WriteLine();
Console.WriteLine("== Storage manager, deletion and library refresh ==");
EmbyLauncher.Tests.StorageFeatureTests.Run(Check);

Console.WriteLine();
Console.WriteLine($"RESULT: {passed} passed, {failures.Count} failed");
if (failures.Count > 0)
{
    Console.WriteLine("Failures: " + string.Join("; ", failures));
    return 1;
}
return 0;
}

// small helper used above to keep the action-set assertions readable
internal static class LinqExtensions
{
    public static bool ContainsAll(this IEnumerable<string> source, params string[] expected) =>
        expected.All(source.Contains);
}

/// <summary>
/// Minimal Emby-protocol server over real HTTP on loopback, used to exercise
/// the shipping authentication code end to end. It is deliberately NOT a real
/// Emby server: passing against it proves protocol handling, not live-server
/// compatibility.
/// </summary>
internal sealed class StubEmbyServer : IDisposable
{
    public const string ServerName = "Stub Emby";
    public const string ServerId = "server-abc";
    public const string UserId = "user-1";
    public const string Username = "alice";
    public const string Password = "secret";
    public const string ValidApiKey = "valid-api-key";
    public const string ServerOnlyApiKey = "server-only-key";
    public const string ValidToken = "token-123";
    public const string ConnectExchangeToken = "connect-exchange-token";

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly object _requestSync = new();
    private readonly List<(string Method, string Path, string Body)> _requests = new();

    public StubEmbyServer(int port = 0)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public int Port { get; }
    public string Url => $"http://127.0.0.1:{Port}";
    public volatile bool FailPlaybackReports;
    public volatile int PlaybackReportDelayMs;
    public IReadOnlyList<(string Method, string Path, string Body)> Requests
    {
        get { lock (_requestSync) return _requests.ToList(); }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(client, ct), ct);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        using (var stream = client.GetStream())
        {
            var received = new List<byte>();
            var buffer = new byte[8192];
            var headerEnd = -1;
            while (headerEnd < 0)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read <= 0) return;
                received.AddRange(buffer.Take(read));
                headerEnd = IndexOfHeaderEnd(received);
            }

            var headerText = Encoding.ASCII.GetString(received.Take(headerEnd).ToArray());
            var lines = headerText.Split("\r\n");
            var requestLine = lines[0].Split(' ');
            var method = requestLine[0];
            var path = requestLine[1].Split('?')[0];

            var headers = lines.Skip(1)
                .Select(l => l.Split(':', 2))
                .Where(parts => parts.Length == 2)
                .ToDictionary(parts => parts[0].Trim().ToLowerInvariant(), parts => parts[1].Trim());

            var contentLength = headers.TryGetValue("content-length", out var lengthText) &&
                                int.TryParse(lengthText, out var parsed) ? parsed : 0;
            var body = received.Skip(headerEnd + 4).ToList();
            while (body.Count < contentLength)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read <= 0) break;
                body.AddRange(buffer.Take(read));
            }
            var bodyText = Encoding.UTF8.GetString(body.ToArray());

            var token = headers.TryGetValue("x-emby-token", out var apiKey)
                ? apiKey
                : headers.TryGetValue("authorization", out var authorization)
                    ? ExtractToken(authorization)
                    : null;

            lock (_requestSync) _requests.Add((method, path, bodyText));
            var (status, json) = Route(method, path, token, bodyText);
            var reportDelay = PlaybackReportDelayMs;
            if (reportDelay > 0 && method == "POST" &&
                path.StartsWith("/Sessions/Playing", StringComparison.OrdinalIgnoreCase))
            {
                try { await Task.Delay(reportDelay, ct); }
                catch (OperationCanceledException) { return; }
            }
            var payload = Encoding.UTF8.GetBytes(json);
            var reason = status switch
            {
                200 => "OK",
                400 => "Bad Request",
                401 => "Unauthorized",
                403 => "Forbidden",
                500 => "Internal Server Error",
                _ => "Not Found"
            };
            var head = $"HTTP/1.1 {status} {reason}\r\n" +
                       "Content-Type: application/json\r\n" +
                       $"Content-Length: {payload.Length}\r\n" +
                       "Connection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
            await stream.WriteAsync(payload, ct);
            await stream.FlushAsync(ct);
        }
    }

    private static int IndexOfHeaderEnd(List<byte> data)
    {
        for (var i = 3; i < data.Count; i++)
            if (data[i - 3] == '\r' && data[i - 2] == '\n' && data[i - 1] == '\r' && data[i] == '\n')
                return i - 3;
        return -1;
    }

    private static string? ExtractToken(string authorization)
    {
        const string marker = "Token=\"";
        var index = authorization.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return null;
        var start = index + marker.Length;
        var end = authorization.IndexOf('"', start);
        return end < 0 ? null : authorization[start..end];
    }

    private (int Status, string Json) Route(string method, string path, string? token, string body)
    {
        // The stub does not implement a WebSocket upgrade; answer with a
        // non-401 error so the client sees a transport failure (and retries)
        // rather than a session revocation.
        if (path.Equals("/embywebsocket", StringComparison.OrdinalIgnoreCase))
            return (400, "{}");

        if (path.Equals("/System/Info/Public", StringComparison.OrdinalIgnoreCase))
            return (200, "{\"ServerName\":\"" + ServerName + "\",\"Version\":\"4.8.0.0\",\"Id\":\"" + ServerId +
                        "\",\"LocalAddresses\":[\"127.0.0.1\"]}");

        // Login is anonymous by definition: it must be routed before the
        // authorization gate (the request carries an empty Token).
        if (path.Equals("/Users/AuthenticateByName", StringComparison.OrdinalIgnoreCase))
            return body.Contains(Username, StringComparison.Ordinal) &&
                   body.Contains(Password, StringComparison.Ordinal)
                ? (200, "{\"User\":" + UserJson + ",\"AccessToken\":\"" + ValidToken + "\",\"ServerId\":\"" +
                        ServerId + "\",\"SessionInfo\":{\"Id\":\"session-1\",\"UserId\":\"" + UserId +
                        "\",\"DeviceId\":\"test-device\"}}")
                : (401, "{}");

        // Server-side Emby Connect exchange (GET /Connect/Exchange): the
        // exchange key from Emby Connect is sent as X-Emby-Token.
        if (path.Equals("/Connect/Exchange", StringComparison.OrdinalIgnoreCase))
            return token == ConnectExchangeToken
                ? (200, "{\"LocalUserId\":\"" + UserId + "\",\"AccessToken\":\"" + ValidToken + "\"}")
                : (401, "{}");

        var authorized = token is ValidApiKey or ServerOnlyApiKey or ValidToken;
        if (!authorized) return (401, "{}");

        if (path.Equals("/System/Info", StringComparison.OrdinalIgnoreCase))
            return (200, "{\"ServerName\":\"" + ServerName + "\",\"Version\":\"4.8.0.0\",\"Id\":\"" + ServerId +
                        "\",\"OperatingSystemDisplayName\":\"Windows Stub\",\"OperatingSystem\":\"Windows\"}");

        if (path.Equals("/Users/Query", StringComparison.OrdinalIgnoreCase))
            return token == ServerOnlyApiKey
                ? (403, "{}")
                : (200, "{\"Items\":[" + UserJson + "],\"TotalRecordCount\":1}");

        if (path.Equals($"/Users/{UserId}/HomeSections", StringComparison.OrdinalIgnoreCase))
            return (200, """
                [
                  {"Id":"sec-resume","Name":"Continue Watching","SectionType":"resume"},
                  {"Id":"sec-libs","Name":"My Libraries","SectionType":"librarytiles","ScrollDirection":"Horizontal"}
                ]
                """);

        if (path.Equals($"/Users/{UserId}/Sections/sec-resume/Items", StringComparison.OrdinalIgnoreCase))
            return (200, """
                {"Items":[{"Id":"item-1","Name":"Stub Movie","Type":"Movie","ProductionYear":2024,"MediaType":"Video"}],"TotalRecordCount":1}
                """);

        if (path.Equals($"/Users/{UserId}/Sections/sec-libs/Items", StringComparison.OrdinalIgnoreCase))
            return (200, """
                {"Items":[{"Id":"lib-1","Name":"Movies","Type":"CollectionFolder","IsFolder":true,"CollectionType":"movies"}],"TotalRecordCount":1}
                """);

        if (path.Equals("/Shows/NextUp", StringComparison.OrdinalIgnoreCase))
            return (200, """
                {"Items":[{"Id":"ep-1","Name":"Pilot","Type":"Episode","SeriesName":"Stub Show"}],"TotalRecordCount":1}
                """);

        if (method == "POST" && path.Equals("/Items/item-1/PlaybackInfo", StringComparison.OrdinalIgnoreCase))
            return (200, """
                {
                  "PlaySessionId": "pi-session-123",
                  "MediaSources": [
                    {
                      "Id": "source-pi",
                      "Container": "mkv",
                      "RunTimeTicks": 72000000000,
                      "SupportsDirectPlay": true,
                      "SupportsDirectStream": true,
                      "SupportsTranscoding": true,
                      "DirectStreamUrl": "/videos/item-1/stream.mkv?Static=true&MediaSourceId=source-pi",
                      "TranscodingUrl": "/videos/item-1/master.m3u8?MediaSourceId=source-pi",
                      "DefaultAudioStreamIndex": 1,
                      "DefaultSubtitleStreamIndex": 2,
                      "MediaStreams": [
                        {"Index":0,"Type":"Video","Codec":"h264","Width":1920,"Height":1080},
                        {"Index":1,"Type":"Audio","Codec":"aac","Language":"eng","IsDefault":true},
                        {"Index":2,"Type":"Subtitle","Codec":"srt","Language":"eng","IsExternal":true,"DeliveryUrl":"/Videos/item-1/source-pi/Subtitles/2/Stream.srt"}
                      ],
                      "Chapters": [
                        {"StartPositionTicks": 0, "Name": "Intro"},
                        {"StartPositionTicks": 300000000, "Name": "Scene"}
                      ]
                    }
                  ]
                }
                """);

        if (method == "POST" && (path.Equals("/Sessions/Playing", StringComparison.OrdinalIgnoreCase) ||
                                 path.Equals("/Sessions/Playing/Progress", StringComparison.OrdinalIgnoreCase) ||
                                 path.Equals("/Sessions/Playing/Stopped", StringComparison.OrdinalIgnoreCase)))
        {
            if (FailPlaybackReports) return (500, "{\"error\":\"simulated playback report failure\"}");
            return (200, "{}");
        }

        if (path.Equals($"/Users/{UserId}/Items/Latest", StringComparison.OrdinalIgnoreCase))
            return (200, """
                [{"Id":"item-1","Name":"Stub Movie","Type":"Movie","ProductionYear":2024,"MediaType":"Video"}]
                """);

        if (path.Equals("/Users/Public", StringComparison.OrdinalIgnoreCase))
            return token == ServerOnlyApiKey
                ? (401, "{}")
                : (200, $"[{UserJson}]");

        if (path.Equals($"/Users/{UserId}", StringComparison.OrdinalIgnoreCase))
            return (200, UserJson);

        if (path.Equals($"/Users/{UserId}/Views", StringComparison.OrdinalIgnoreCase))
            return (200, """
                {"Items":[
                  {"Id":"lib-1","Name":"Movies","Type":"CollectionFolder","IsFolder":true,"CollectionType":"movies","ChildCount":42},
                  {"Id":"lib-2","Name":"TV Shows","Type":"CollectionFolder","IsFolder":true,"CollectionType":"tvshows","ChildCount":10}
                ],"TotalRecordCount":2}
                """);

        return (404, "{}");
    }

    private static string UserJson =>
        "{\"Id\":\"" + UserId + "\",\"Name\":\"" + Username + "\",\"ServerId\":\"" + ServerId +
        "\",\"HasPassword\":true,\"Policy\":{\"EnableMediaPlayback\":true}}";

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { /* ignore */ }
        try { _acceptLoop.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
        _cts.Dispose();
    }
}

/// <summary>
/// Minimal HTTP server used by the non-Emby and Emby Connect cloud stubs.
/// It is a protocol stub for automated tests only, never a real service.
/// </summary>
internal sealed class StubHttpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly Func<string, string, string, Dictionary<string, string>, string, (int Status, string ContentType, string Body)> _handler;
    private readonly object _sync = new();
    private readonly List<(string Method, string Path, string Body, Dictionary<string, string> Headers)> _requests = new();

    public StubHttpServer(Func<string, string, string, Dictionary<string, string>, string, (int Status, string ContentType, string Body)> handler)
    {
        _handler = handler;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public int Port { get; }
    public string Url => $"http://127.0.0.1:{Port}";
    public int RequestCount { get { lock (_sync) return _requests.Count; } }
    public IReadOnlyList<(string Method, string Path, string Body, Dictionary<string, string> Headers)> Requests
    {
        get { lock (_sync) return _requests.ToList(); }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(client, ct), ct);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        using (var stream = client.GetStream())
        {
            var received = new List<byte>();
            var buffer = new byte[8192];
            var headerEnd = -1;
            while (headerEnd < 0)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read <= 0) return;
                for (var i = 0; i < read; i++) received.Add(buffer[i]);
                headerEnd = IndexOfHeaderEnd(received);
            }

            var headerText = Encoding.ASCII.GetString(received.Take(headerEnd).ToArray());
            var lines = headerText.Split("\r\n");
            var requestLine = lines[0].Split(' ');
            var method = requestLine[0];
            var rawTarget = requestLine.Length > 1 ? requestLine[1] : "/";
            var queryIndex = rawTarget.IndexOf('?');
            var path = queryIndex >= 0 ? rawTarget[..queryIndex] : rawTarget;
            var query = queryIndex >= 0 ? rawTarget[(queryIndex + 1)..] : string.Empty;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                var parts = line.Split(':', 2);
                if (parts.Length == 2) headers[parts[0].Trim().ToLowerInvariant()] = parts[1].Trim();
            }

            var contentLength = headers.TryGetValue("content-length", out var lengthText) &&
                                int.TryParse(lengthText, out var parsed) ? parsed : 0;
            var body = received.Skip(headerEnd + 4).ToList();
            while (body.Count < contentLength)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read <= 0) break;
                for (var i = 0; i < read; i++) body.Add(buffer[i]);
            }
            var bodyText = Encoding.UTF8.GetString(body.Take(contentLength).ToArray());

            lock (_sync) _requests.Add((method, path, bodyText, headers));
            var (status, contentType, responseBody) = _handler(method, path, query, headers, bodyText);
            var payload = Encoding.UTF8.GetBytes(responseBody);
            var reason = status switch
            {
                200 => "OK",
                400 => "Bad Request",
                401 => "Unauthorized",
                403 => "Forbidden",
                404 => "Not Found",
                _ => "Error"
            };
            var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\n" +
                       $"Content-Length: {payload.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
            await stream.WriteAsync(payload, ct);
            await stream.FlushAsync(ct);
        }
    }

    private static int IndexOfHeaderEnd(List<byte> data)
    {
        for (var i = 3; i < data.Count; i++)
            if (data[i - 3] == '\r' && data[i - 2] == '\n' && data[i - 1] == '\r' && data[i] == '\n')
                return i - 3;
        return -1;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { /* ignore */ }
        try { _acceptLoop.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
        _cts.Dispose();
    }
}

internal sealed class FakeRemoteInputInjector : EmbyLauncher.Core.Remote.IRemoteInputInjector
{
    public List<EmbyLauncher.Core.Remote.RemoteKeyGesture> KeyGestures { get; } = new();
    public List<EmbyLauncher.Core.Remote.RemoteMouseCommand> MouseCommands { get; } = new();
    public bool LeftDown { get; private set; }
    public bool RightDown { get; private set; }
    public int ReleaseAllInputsCount { get; private set; }
    public int LastKeyGestureCount => KeyGestures.Count;
    public EmbyLauncher.Core.Remote.RemoteKeyGesture? LastKeyGesture =>
        KeyGestures.Count == 0 ? null : KeyGestures[^1];
    public EmbyLauncher.Core.Remote.RemoteMouseCommand? LastMouseCommand =>
        MouseCommands.Count == 0 ? null : MouseCommands[^1];

    public EmbyLauncher.Core.Remote.RemoteInputResult InjectKeyChord(
        EmbyLauncher.Core.Remote.RemoteKeyGesture gesture)
    {
        KeyGestures.Add(gesture);
        return EmbyLauncher.Core.Remote.RemoteInputResult.Success();
    }

    public EmbyLauncher.Core.Remote.RemoteInputResult InjectMouse(
        EmbyLauncher.Core.Remote.RemoteMouseCommand command)
    {
        MouseCommands.Add(command);
        switch (command.Action)
        {
            case EmbyLauncher.Core.Remote.RemoteMouseAction.LeftDown: LeftDown = true; break;
            case EmbyLauncher.Core.Remote.RemoteMouseAction.LeftUp: LeftDown = false; break;
            case EmbyLauncher.Core.Remote.RemoteMouseAction.RightDown: RightDown = true; break;
            case EmbyLauncher.Core.Remote.RemoteMouseAction.RightUp: RightDown = false; break;
        }
        return EmbyLauncher.Core.Remote.RemoteInputResult.Success();
    }

    public void ReleaseAllInputs()
    {
        ReleaseAllInputsCount++;
        LeftDown = false;
        RightDown = false;
    }
}

internal sealed class TestRemotePlaybackController : EmbyLauncher.Core.Remote.IRemotePlaybackController
{
    private readonly object _sync = new();
    private readonly EmbyLauncher.Core.Remote.RemotePlaybackState _state = new()
    {
        HasMedia = true,
        IsPlaying = true,
        IsPaused = false,
        CanSeek = true,
        PositionTicks = TimeSpan.FromSeconds(20).Ticks,
        DurationTicks = TimeSpan.FromSeconds(120).Ticks,
        Volume = 50,
        IsMuted = false,
        ItemId = "remote-item-1",
        Title = "Stub Movie",
        Subtitle = "Remote test",
        MediaType = "Video",
        State = "playing"
    };

    public string? LastCommand { get; private set; }
    public List<string> Commands { get; } = new();

    public void SetPaused(bool paused)
    {
        lock (_sync)
        {
            _state.HasMedia = true;
            _state.IsPaused = paused;
            _state.IsPlaying = !paused;
            _state.IsAudio = false;
            _state.State = paused ? "paused" : "playing";
        }
    }

    public void SetAudio(bool audio)
    {
        lock (_sync)
        {
            _state.HasMedia = true;
            _state.IsAudio = audio;
            _state.MediaType = audio ? "Audio" : "Video";
            _state.IsPaused = false;
            _state.IsPlaying = true;
            _state.State = "playing";
        }
    }

    public void SetItem(string itemId, long positionTicks, bool paused)
    {
        lock (_sync)
        {
            _state.HasMedia = true;
            _state.IsAudio = false;
            _state.MediaType = "Video";
            _state.ItemId = itemId;
            _state.Title = "Item " + itemId;
            _state.PositionTicks = positionTicks;
            _state.IsPaused = paused;
            _state.IsPlaying = !paused;
            _state.State = paused ? "paused" : "playing";
        }
    }

    public void SetNoMedia()
    {
        lock (_sync)
        {
            _state.HasMedia = false;
            _state.IsPlaying = false;
            _state.IsPaused = false;
            _state.IsAudio = false;
            _state.State = "idle";
            _state.PositionTicks = 0;
        }
    }

    public Task<EmbyLauncher.Core.Remote.RemotePlaybackState> GetStateAsync(CancellationToken ct = default)
    {
        lock (_sync) return Task.FromResult(Clone());
    }

    public Task<EmbyLauncher.Core.Remote.RemoteCommandResult> ExecuteAsync(string commandId, CancellationToken ct = default)
    {
        lock (_sync)
        {
            LastCommand = commandId;
            Commands.Add(commandId);
            switch (commandId)
            {
                case "play.toggle":
                case "play.toggleAlt":
                    if (!_state.HasMedia) break;
                    if (_state.IsPaused) { _state.IsPaused = false; _state.IsPlaying = true; }
                    else if (_state.IsPlaying) { _state.IsPlaying = false; _state.IsPaused = true; }
                    else { _state.IsPlaying = true; }
                    _state.State = _state.IsPaused ? "paused" : _state.IsPlaying ? "playing" : "stopped";
                    break;
                case "play.stop":
                    _state.HasMedia = false;
                    _state.IsPlaying = false;
                    _state.IsPaused = false;
                    _state.State = "idle";
                    break;
                case "play.rewind":
                case "play.rewindArrow":
                    _state.PositionTicks = Math.Max(0, _state.PositionTicks - TimeSpan.FromSeconds(10).Ticks);
                    break;
                case "play.fastForward":
                case "play.fastForwardArrow":
                    _state.PositionTicks = Math.Min(_state.DurationTicks, _state.PositionTicks + TimeSpan.FromSeconds(10).Ticks);
                    break;
                case "volume.up":
                    _state.Volume = Math.Min(100, _state.Volume + 5);
                    break;
                case "volume.down":
                    _state.Volume = Math.Max(0, _state.Volume - 5);
                    break;
                case "volume.mute":
                case "volume.muteAlt":
                    _state.IsMuted = !_state.IsMuted;
                    break;
                default:
                    return Task.FromResult(EmbyLauncher.Core.Remote.RemoteCommandResult.Success(Clone()));
            }
            return Task.FromResult(EmbyLauncher.Core.Remote.RemoteCommandResult.Success(Clone()));
        }
    }

    private EmbyLauncher.Core.Remote.RemotePlaybackState Clone() => new()
    {
        HasMedia = _state.HasMedia,
        IsPlaying = _state.IsPlaying,
        IsPaused = _state.IsPaused,
        IsAudio = _state.IsAudio,
        CanSeek = _state.CanSeek,
        PositionTicks = _state.PositionTicks,
        DurationTicks = _state.DurationTicks,
        Volume = _state.Volume,
        IsMuted = _state.IsMuted,
        ItemId = _state.ItemId,
        Title = _state.Title,
        Subtitle = _state.Subtitle,
        MediaType = _state.MediaType,
        AudioStreamIndex = _state.AudioStreamIndex,
        SubtitleStreamIndex = _state.SubtitleStreamIndex,
        ChapterTitle = _state.ChapterTitle,
        State = _state.State
    };
}

/// <summary>Test stub implementing the live preview contract with controllable failures.</summary>
internal sealed class TestRemoteLivePreview : EmbyLauncher.Core.Remote.IRemoteLivePreview
{
    public int CaptureCalls { get; private set; }
    public EmbyLauncher.Core.Remote.RemotePlaybackState? LastState { get; private set; }
    public string? FailNextCode { get; set; }
    public string? FailNextMessage { get; set; }

    public EmbyLauncher.Core.Remote.RemoteLivePreviewCapability GetCapability(
        EmbyLauncher.Core.Remote.RemotePlaybackState state)
    {
        if (!state.HasMedia) return new()
        {
            Supported = true, Available = false, Code = "NO_PLAYBACK",
            Message = "Nothing is playing on the PC.", Mode = "snapshot",
            FramesPerSecond = 2, MaxWidth = 480, ItemId = state.ItemId,
            PositionTicks = state.PositionTicks
        };
        if (state.IsAudio) return new()
        {
            Supported = true, Available = false, Code = "AUDIO_ONLY",
            Message = "Live video background is only available for video playback.", Mode = "snapshot",
            FramesPerSecond = 2, MaxWidth = 480, ItemId = state.ItemId,
            PositionTicks = state.PositionTicks
        };
        return new()
        {
            Supported = true, Available = true, Mode = "snapshot",
            FramesPerSecond = 2, MaxWidth = 480, ItemId = state.ItemId,
            PositionTicks = state.PositionTicks
        };
    }

    public Task<EmbyLauncher.Core.Remote.RemoteLivePreviewFrame> CaptureFrameAsync(
        EmbyLauncher.Core.Remote.RemotePlaybackState state, CancellationToken ct = default)
    {
        CaptureCalls++;
        LastState = new EmbyLauncher.Core.Remote.RemotePlaybackState
        {
            HasMedia = state.HasMedia, IsPlaying = state.IsPlaying, IsPaused = state.IsPaused,
            IsAudio = state.IsAudio, ItemId = state.ItemId, PositionTicks = state.PositionTicks,
            MediaType = state.MediaType, State = state.State
        };
        if (!string.IsNullOrEmpty(FailNextCode))
        {
            var code = FailNextCode;
            var message = FailNextMessage ?? "Preview failed.";
            FailNextCode = null;
            return Task.FromResult(EmbyLauncher.Core.Remote.RemoteLivePreviewFrame.Fail(code, message));
        }
        return Task.FromResult(new EmbyLauncher.Core.Remote.RemoteLivePreviewFrame
        {
            Ok = true,
            Data = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 },
            ContentType = "image/jpeg",
            Width = 480,
            Height = 270,
            PositionTicks = state.PositionTicks,
            ItemId = state.ItemId,
            Source = "internal"
        });
    }
}

/// <summary>Reachable HTTP server that is deliberately not an Emby Server.</summary>
internal sealed class StubHtmlServer : IDisposable
{
    private readonly StubHttpServer _server;

    public StubHtmlServer()
    {
        _server = new StubHttpServer((_, _, _, _, _) =>
            (200, "text/html; charset=utf-8", "<!doctype html><html><head><title>Other service</title></head><body>Hello</body></html>"));
    }

    public string Url => _server.Url;
    public int RequestCount => _server.RequestCount;
    public IReadOnlyList<(string Method, string Path, string Body, Dictionary<string, string> Headers)> Requests => _server.Requests;
    public void Dispose() => _server.Dispose();
}

/// <summary>
/// Loopback protocol stub for connect.emby.media/service/*. It verifies the
/// documented request shapes (form fields, headers) but is not the real cloud.
/// </summary>
internal sealed class StubConnectServer : IDisposable
{
    public const string ConnectUserId = "connect-user-1";
    public const string ConnectAccessToken = "connect-token-1";
    public const string ExchangeKey = "connect-exchange-token";
    public const string Username = "alice";
    public const string Password = "secret";

    private readonly StubHttpServer _server;

    public StubConnectServer(string embyBaseUrl)
    {
        _server = new StubHttpServer((method, path, query, headers, body) =>
        {
            if (!headers.TryGetValue("x-application", out var app) ||
                !app.StartsWith("Emby External Launcher/", StringComparison.OrdinalIgnoreCase))
                return (400, "application/json", "{\"error\":\"missing X-Application\"}");

            if (method == "POST" && path.Equals("/service/user/authenticate", StringComparison.OrdinalIgnoreCase))
            {
                var form = ParseForm(body);
                var ok = form.TryGetValue("nameOrEmail", out var user) && user == Username &&
                         form.TryGetValue("rawpw", out var pw) && pw == Password;
                return ok
                    ? (200, "application/json",
                        "{\"AccessToken\":\"" + ConnectAccessToken + "\",\"User\":{\"Id\":\"" + ConnectUserId +
                        "\",\"Name\":\"alice\",\"DisplayName\":\"Alice\",\"Email\":\"alice@example.com\"}}")
                    : (401, "application/json", "{}");
            }

            var tokenOk = headers.TryGetValue("x-connect-usertoken", out var token) && token == ConnectAccessToken;
            if (method == "GET" && path.Equals("/service/user", StringComparison.OrdinalIgnoreCase))
                return tokenOk
                    ? (200, "application/json",
                        "{\"Id\":\"" + ConnectUserId + "\",\"Name\":\"alice\",\"Email\":\"alice@example.com\"}")
                    : (401, "application/json", "{}");

            if (method == "GET" && path.Equals("/service/servers", StringComparison.OrdinalIgnoreCase))
            {
                if (!tokenOk) return (401, "application/json", "{}");
                return (200, "application/json",
                    "[{\"Id\":\"connect-server-1\",\"SystemId\":\"" + StubEmbyServer.ServerId +
                    "\",\"Name\":\"Stub Emby\",\"AccessKey\":\"" + ExchangeKey + "\",\"Url\":\"" + embyBaseUrl +
                    "\",\"LocalAddress\":\"" + embyBaseUrl + "\"}]");
            }

            return (404, "application/json", "{}");
        });
    }

    public string BaseUrl => _server.Url + "/service/";
    public void Dispose() => _server.Dispose();

    private static Dictionary<string, string> ParseForm(string body)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(parts[0].Replace('+', ' '));
            var value = parts.Length > 1 ? Uri.UnescapeDataString(parts[1].Replace('+', ' ')) : string.Empty;
            values[key] = value;
        }
        return values;
    }
}


/// <summary>Test double that records whether the internal engine was asked to play.</summary>
internal sealed class RecordingPlaybackEngine : IPlaybackEngine
{
    public int PlayCalls;
    public bool IsPlaying => false;
    public PlaybackStatusSnapshot Snapshot() => new() { State = PlaybackStateKind.Stopped };
    public event EventHandler<PlaybackStatusSnapshot>? StatusChanged { add { } remove { } }
    public event EventHandler<string>? Error { add { } remove { } }
    public Task<bool> PlayAsync(PlaybackSource source, long startTicks, CancellationToken ct = default)
    {
        PlayCalls++;
        return Task.FromResult(true);
    }
    public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task ResumeAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task SeekAsync(long ticks, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetVolumeAsync(int level, bool muted, CancellationToken ct = default) => Task.CompletedTask;
    public Task SelectAudioTrackAsync(int index, CancellationToken ct = default) => Task.CompletedTask;
    public Task SelectSubtitleTrackAsync(int index, CancellationToken ct = default) => Task.CompletedTask;
    public Task<bool> SetRateAsync(float rate, CancellationToken ct = default) => Task.FromResult(false);
}

/// <summary>Test stub controller for Media Remote library playback and player settings endpoints.</summary>
internal sealed class TestRemoteLibraryController : EmbyLauncher.Core.Remote.IRemoteLibraryController
{
    public EmbyLauncher.Core.Remote.RemotePlayerConfiguration Configuration { get; set; } = new()
    {
        Enabled = false,
        PreferredPlayer = "PotPlayer",
        RecommendedPlayer = "PotPlayer",
        RecommendedDownloadUrl = "https://potplayer.tv/",
        CanEnable = true,
        Players =
        {
            new EmbyLauncher.Core.Remote.RemotePlayerOption
            {
                Id = "PotPlayer", Name = "PotPlayer", Recommended = true, Installed = true, Available = true,
                Selected = true, SupportsInstanceReuse = true, DownloadUrl = "https://potplayer.tv/"
            }
        }
    };

    public EmbyLauncher.Core.Remote.RemoteCommandResult UpdateResult { get; set; } =
        EmbyLauncher.Core.Remote.RemoteCommandResult.Success();

    public EmbyLauncher.Core.Remote.RemoteCommandResult PlayResult { get; set; } =
        EmbyLauncher.Core.Remote.RemoteCommandResult.Success(new EmbyLauncher.Core.Remote.RemotePlaybackState
        {
            HasMedia = true, IsPlaying = true, Title = "Library Movie", State = "playing", MediaType = "Video"
        });

    public EmbyLauncher.Core.Remote.RemotePlayerSettingsUpdate? LastUpdate { get; private set; }
    public string? LastPlayItemId { get; private set; }
    public IReadOnlyList<string>? LastPlayQueue { get; private set; }

    public Task<EmbyLauncher.Core.Remote.RemotePlayerConfiguration> GetPlayerConfigurationAsync(
        CancellationToken ct = default) => Task.FromResult(Configuration);

    public Task<EmbyLauncher.Core.Remote.RemoteCommandResult> UpdatePlayerConfigurationAsync(
        EmbyLauncher.Core.Remote.RemotePlayerSettingsUpdate? update, CancellationToken ct = default)
    {
        LastUpdate = update;
        if (UpdateResult.Ok && update is not null)
        {
            Configuration.Enabled = update.Enabled ?? Configuration.Enabled;
            if (!string.IsNullOrWhiteSpace(update.PreferredPlayer))
                Configuration.PreferredPlayer = update.PreferredPlayer!;
        }
        return Task.FromResult(UpdateResult);
    }

    public Task<EmbyLauncher.Core.Remote.RemoteCommandResult> PlayItemAsync(string itemId,
        IReadOnlyList<string>? queueItemIds, CancellationToken ct = default)
    {
        LastPlayItemId = itemId;
        LastPlayQueue = queueItemIds;
        return Task.FromResult(PlayResult);
    }
}
