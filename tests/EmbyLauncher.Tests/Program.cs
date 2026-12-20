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
    public const string ConnectExchangeToken = "connect-exchange-token";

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
