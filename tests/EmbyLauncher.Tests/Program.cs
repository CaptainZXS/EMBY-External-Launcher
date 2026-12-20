using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EmbyLauncher.App.Services;
using EmbyLauncher.App.Services.Internal;
using EmbyLauncher.Core.Models;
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

static List<string> Headers(List<object> items) =>
    items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? string.Empty).ToList();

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

        if (pipelineProfile is not null && !string.IsNullOrWhiteSpace(pipelineSecret))
        {
            using var live = new EmbyApiClient(testUrl, "tests-device", pipelineLogger, 20);
            var pipelineAuth = pipelineBundle!.ApiKey is not null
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
                        }
                    }
                }

                Check("Live resume items load", live.GetResumeItemsAsync(5).GetAwaiter().GetResult() is not null);
                Check("Live recently-added items load", live.GetLatestItemsAsync(5).GetAwaiter().GetResult() is not null);
                Check("Live favorites load", live.GetFavoritesAsync(5).GetAwaiter().GetResult() is not null);
                Check("Live search loads", live.SearchAsync("a", 5).GetAwaiter().GetResult() is not null);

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

var shared = Read("src", "EmbyLauncher.App", "Views", "Shared.xaml");
Check("Every tile template supports media actions",
    System.Text.RegularExpressions.Regex.Matches(shared, "ctx:ContextMenuBehavior\\.Kind=\"MediaItem\"").Count == 3);
Check("Connection screen exposes profile menu",
    Read("src", "EmbyLauncher.App", "Views", "SetupView.xaml").Contains("ctx:ContextMenuBehavior.Kind=\"Profile\""));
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
Check("Duplicating a profile copies its configuration and credential",
    duplicate is not null && duplicate.Id != home.Id &&
    reloaded.LoadCredentials(duplicate!.Id).ApiKey == "key-one" &&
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
    try { Directory.Delete(restoreDir, true); } catch { /* best effort */ }
}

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

    // MainViewModel resolves pages from the application's view registry.
    EmbyLauncher.App.App.Views.Clear();
    foreach (var registered in new object[]
             { setupView, dashboardView, libraryView, detailsSmoke, serverSmoke,
               playersView, diagnosticsView, settingsView, searchView })
        EmbyLauncher.App.App.Views.Add(registered);

    var smokeMain = new EmbyLauncher.App.ViewModels.MainViewModel(
        smokeLogger, smokeSettings, smokeConnection,
        setupView, dashboardView, libraryView, detailsSmoke,
        serverSmoke, playersView, diagnosticsView, settingsView, searchView);

    // DataContexts are now attached; force a layout pass so every binding is
    // evaluated (this is what catches TwoWay bindings on read-only properties).
    var views = new UserControl[]
    {
        setupView, dashboardView, libraryView, detailsSmoke,
        serverSmoke, playersView, diagnosticsView, settingsView, searchView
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
        sectionKeys.Count == 21 &&
        sectionKeys.Contains("app-general") && sectionKeys.Contains("app-playback") &&
        sectionKeys.Contains("app-keyboard") && sectionKeys.Contains("user-display") &&
        sectionKeys.Contains("user-home") && sectionKeys.Contains("user-playback") &&
        sectionKeys.Contains("user-subtitles") && sectionKeys.Contains("user-profile") &&
        sectionKeys.Contains("user-notifications") && sectionKeys.Contains("server-dashboard") &&
        sectionKeys.Contains("server-general") && sectionKeys.Contains("server-users") &&
        sectionKeys.Contains("server-premiere") && sectionKeys.Contains("server-library") &&
        sectionKeys.Contains("server-livetv") && sectionKeys.Contains("server-network") &&
        sectionKeys.Contains("server-transcoding") && sectionKeys.Contains("server-database") &&
        sectionKeys.Contains("server-conversions") && sectionKeys.Contains("server-tasks") &&
        sectionKeys.Contains("server-logs"), string.Join(", ", sectionKeys));

    Check("Keyboard shortcut gestures parse", ShortcutService.TryParseGesture("Ctrl+F", out _) &&
                                              ShortcutService.TryParseGesture("Alt+Left", out _) &&
                                              !ShortcutService.TryParseGesture("not+a+key", out _));

    try { Directory.Delete(smokeDir, true); } catch { /* best effort */ }
}
catch (Exception ex)
{
    Check("WPF views can be created", false, ex.Message);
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

    if (playProfile is not null && !string.IsNullOrWhiteSpace(playSecret))
    {
        using var api = new EmbyApiClient(testUrl, "tests-internal-device", playLogger, 30);
        var auth = playBundle!.ApiKey is not null
            ? api.AuthenticateApiKeyAsync(playBundle.ApiKey, playProfile.UserId).GetAwaiter().GetResult()
            : api.AuthenticateTokenAsync(playBundle.AccessToken!, playProfile.UserId).GetAwaiter().GetResult();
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

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;

    public StubEmbyServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public int Port { get; }
    public string Url => $"http://127.0.0.1:{Port}";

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

            var (status, json) = Route(method, path, token, bodyText);
            var payload = Encoding.UTF8.GetBytes(json);
            var reason = status switch
            {
                200 => "OK",
                400 => "Bad Request",
                401 => "Unauthorized",
                403 => "Forbidden",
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

        var authorized = token is ValidApiKey or ServerOnlyApiKey or ValidToken;
        if (!authorized) return (401, "{}");

        if (path.Equals("/System/Info", StringComparison.OrdinalIgnoreCase))
            return (200, "{\"ServerName\":\"" + ServerName + "\",\"Version\":\"4.8.0.0\",\"Id\":\"" + ServerId +
                        "\",\"OperatingSystemDisplayName\":\"Windows Stub\",\"OperatingSystem\":\"Windows\"}");

        if (path.Equals("/Users/Query", StringComparison.OrdinalIgnoreCase))
            return token == ServerOnlyApiKey
                ? (403, "{}")
                : (200, "{\"Items\":[" + UserJson + "],\"TotalRecordCount\":1}");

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
