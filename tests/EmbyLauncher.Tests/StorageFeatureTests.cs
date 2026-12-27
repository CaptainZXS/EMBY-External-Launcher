using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using Emby.ApiClient.Model;
using EmbyLauncher.App.Demo;
using EmbyLauncher.App.ViewModels;
using EmbyLauncher.Core.Demo;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.Tests;

/// <summary>
/// Deterministic HTTP protocol stub for the Emby storage/delete/scan endpoints.
/// Tests use the real EmbyApiClient and real service code against this loopback
/// stub; they are protocol tests, NOT verified live-server behavior.
/// </summary>
internal sealed class StorageProtocolStub : IDisposable
{
    public const string ServerId = "storage-stub-server";
    public const string UserId = "storage-stub-user";
    public const string ValidToken = "storage-stub-token";
    public const string ScanTaskId = "task-refresh-library";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly StubHttpServer _server;
    private readonly object _sync = new();
    private readonly List<string> _requests = new();

    public List<BaseItemDto> Libraries { get; } = new();
    public List<BaseItemDto> Items { get; } = new();
    public HashSet<string> FailDeleteIds { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool DenyDelete { get; set; }
    public bool DenyRefresh { get; set; }
    public bool DenyDeleteInfo { get; set; }
    public bool ExposeLocations { get; set; } = true;
    public int PageSize { get; set; } = 1000;
    public string ScanOutcome { get; set; } = "Completed";
    public int ScanPollsBeforeComplete { get; set; } = 3;
    public bool ScanInitiallyRunning { get; set; }
    public int RefreshRequests { get; private set; }
    public int DeleteRequests { get; private set; }
    public int DeleteInfoRequests { get; private set; }
    public bool ScanRunning { get; private set; }
    public double? ScanProgress { get; private set; }
    public IReadOnlyList<string> Requests { get { lock (_sync) return _requests.ToList(); } }

    public StorageProtocolStub()
    {
        _server = new StubHttpServer(Route);
    }

    public string Url => _server.Url;

    public void TriggerScan(bool alreadyRunning = false)
    {
        lock (_sync)
        {
            RefreshRequests++;
            ScanRunning = true;
            ScanProgress = alreadyRunning ? 25 : 5;
            _scanPolls = 0;
        }
    }

    private int _scanPolls;

    private (int Status, string ContentType, string Body) Route(
        string method, string path, string query, Dictionary<string, string> headers, string body)
    {
        if (path == "/System/Info/Public")
            return (200, "application/json", JsonSerializer.Serialize(new SystemInfo
            {
                Id = ServerId, ServerName = "Storage Protocol Stub", Version = "4.10.3.0",
                OperatingSystemDisplayName = "Stub"
            }, JsonOptions));
        var token = headers.TryGetValue("x-emby-token", out var key)
            ? key
            : headers.TryGetValue("authorization", out var auth) && auth.Contains("Token=\"")
                ? auth.Split("Token=\"", 2)[1].Split('"')[0]
                : null;
        if (!string.Equals(token, ValidToken, StringComparison.Ordinal))
            return (401, "application/json", "{}");

        lock (_sync) _requests.Add(method + " " + path + (string.IsNullOrEmpty(query) ? string.Empty : "?" + query));
        var q = ParseQuery(query);
        string Json(object value) => JsonSerializer.Serialize(value, JsonOptions);

        if (path == "/System/Info/Public" || path == "/System/Info")
            return (200, "application/json", Json(new SystemInfo
            {
                Id = ServerId, ServerName = "Storage Protocol Stub", Version = "4.10.3.0",
                OperatingSystemDisplayName = "Stub"
            }));
        if (path == "/Users/Query")
            return (200, "application/json", Json(new QueryResultUserDto
            {
                Items = new List<UserDto> { BuildUser(true) }, TotalRecordCount = 1
            }));
        if (path == "/Users/" + UserId)
            return (200, "application/json", Json(BuildUser(true)));
        if (path == "/Users/" + UserId + "/Views")
            return (200, "application/json", Json(new QueryResultBaseItemDto
            {
                Items = Libraries.ToList(), TotalRecordCount = Libraries.Count
            }));
        if (path == "/Library/VirtualFolders/Query")
        {
            if (!ExposeLocations) return (403, "application/json", "{}");
            return (200, "application/json", Json(new QueryResultVirtualFolderInfo
            {
                Items = Libraries.Select(l => new VirtualFolderInfo
                {
                    Id = l.Id, Name = l.Name,
                    Locations = new List<string> { "/media/" + l.Id }
                }).ToList(),
                TotalRecordCount = Libraries.Count
            }));
        }
        if (method == "GET" && path == "/Users/" + UserId + "/Items")
        {
            string? GetQ(string name) => q.TryGetValue(name, out var value) ? value : null;
            var parentId = GetQ("ParentId");
            var start = GetQ("StartIndex") is { } s && int.TryParse(s, out var si) ? si : 0;
            var limit = GetQ("Limit") is { } l && int.TryParse(l, out var li) ? li : PageSize;
            var include = (GetQ("IncludeItemTypes") ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var items = Items
                .Where(i => string.IsNullOrEmpty(parentId) ||
                            string.Equals(i.ParentId, parentId, StringComparison.OrdinalIgnoreCase))
                .Where(i => include.Count == 0 || include.Contains(i.Type ?? string.Empty))
                .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var page = items.Skip(start).Take(Math.Max(1, limit)).ToList();
            return (200, "application/json", Json(new QueryResultBaseItemDto
            {
                Items = page, TotalRecordCount = items.Count
            }));
        }
        if (method == "GET" && path.StartsWith("/Items/", StringComparison.OrdinalIgnoreCase) &&
            path.EndsWith("/DeleteInfo", StringComparison.OrdinalIgnoreCase))
        {
            DeleteInfoRequests++;
            if (DenyDeleteInfo) return (403, "application/json", "{}");
            var id = path.Split('/', StringSplitOptions.RemoveEmptyEntries)[1];
            var item = Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
            if (item is null) return (404, "application/json", "{}");
            return (200, "application/json", Json(new LibraryDeleteInfo
            {
                Paths = string.IsNullOrEmpty(item.Path) ? new List<string>() : new List<string> { item.Path! }
            }));
        }
        if (method == "DELETE" && path.StartsWith("/Items/", StringComparison.OrdinalIgnoreCase))
        {
            DeleteRequests++;
            if (DenyDelete) return (403, "application/json", "{}");
            var id = path.Split('/', StringSplitOptions.RemoveEmptyEntries)[1];
            if (FailDeleteIds.Contains(id)) return (500, "application/json", "{\"Error\":\"simulated delete failure\"}");
            var removed = Items.RemoveAll(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
            return removed > 0 ? (204, string.Empty, string.Empty) : (404, "application/json", "{}");
        }
        if (method == "POST" && path == "/Library/Refresh")
        {
            if (DenyRefresh) return (403, "application/json", "{}");
            TriggerScan();
            return (204, string.Empty, string.Empty);
        }
        if (method == "POST" && path == "/ScheduledTasks/Running/" + ScanTaskId)
        {
            if (DenyRefresh) return (403, "application/json", "{}");
            TriggerScan();
            return (204, string.Empty, string.Empty);
        }
        if (method == "DELETE" && path == "/ScheduledTasks/Running/" + ScanTaskId)
        {
            ScanRunning = false;
            ScanOutcome = "Cancelled";
            return (204, string.Empty, string.Empty);
        }
        if (method == "GET" && (path == "/ScheduledTasks" || path == "/ScheduledTasks/" + ScanTaskId))
        {
            var task = BuildScanTask();
            return (200, "application/json", Json(path == "/ScheduledTasks"
                ? (object)new List<TaskInfo> { task } : task));
        }
        return (404, "application/json", "{}");
    }

    private TaskInfo BuildScanTask()
    {
        if (ScanRunning)
        {
            _scanPolls++;
            if (_scanPolls >= ScanPollsBeforeComplete)
            {
                ScanRunning = false;
                ScanProgress = 100;
            }
            else ScanProgress = Math.Min(95, 10 + _scanPolls * 30);
        }
        var status = ScanOutcome switch
        {
            "Failed" => TaskCompletionStatus.Failed,
            "Cancelled" => TaskCompletionStatus.Cancelled,
            _ => TaskCompletionStatus.Completed
        };
        return new TaskInfo
        {
            Id = ScanTaskId, Key = "RefreshLibrary", Name = "Scan Media Library",
            Category = "Library",
            State = ScanRunning ? TaskState.Running : TaskState.Idle,
            CurrentProgressPercentage = ScanRunning ? ScanProgress : null,
            LastExecutionResult = ScanRunning ? null : new TaskResult
            {
                Id = ScanTaskId, Key = "RefreshLibrary", Name = "Scan Media Library",
                StartTimeUtc = DateTimeOffset.UtcNow.AddSeconds(-5),
                EndTimeUtc = DateTimeOffset.UtcNow,
                Status = status,
                ErrorMessage = status == TaskCompletionStatus.Failed ? "Simulated scan failure" : null
            }
        };
    }

    private static UserDto BuildUser(bool admin) => new()
    {
        Id = UserId, Name = "Storage Tester", ServerId = ServerId, HasPassword = true,
        Policy = new UserPolicy
        {
            IsAdministrator = admin, EnableContentDeletion = admin,
            EnableMediaPlayback = true, EnableAllFolders = true
        }
    };

    private static Dictionary<string, string> ParseQuery(string raw)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in raw.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            result[Uri.UnescapeDataString(pair[0])] = pair.Length > 1 ? Uri.UnescapeDataString(pair[1]) : string.Empty;
        }
        return result;
    }

    public void Dispose() => _server.Dispose();
}

public delegate void StorageCheck(string name, bool condition, string? detail = null);

public static class StorageFeatureTests
{
    public static void Run(StorageCheck check)
    {
        Console.WriteLine("== Storage: classification, aggregation, filters and sorting ==");
        RunPureChecks(check);
        Console.WriteLine("== Storage: Emby API protocol stub (authenticated client) ==");
        RunServiceChecks(check);
        Console.WriteLine("== Storage: desktop settings page (VM, cache, preferences) ==");
        RunViewModelChecks(check);
        Console.WriteLine("== Storage: demo Emby server (development simulation) ==");
        RunDemoChecks(check);
        RunLiveReadOnlyChecks(check);
    }

    private static void RunPureChecks(StorageCheck check)
    {
        check("Storage resolution buckets derive from real dimensions",
            StorageFormat.ClassifyResolution(3840, 2160) == StorageResolution.P4K &&
            StorageFormat.ClassifyResolution(1920, 1080) == StorageResolution.P1080 &&
            StorageFormat.ClassifyResolution(1280, 720) == StorageResolution.P720 &&
            StorageFormat.ClassifyResolution(720, 480) == StorageResolution.SD &&
            StorageFormat.ClassifyResolution(null, null) == StorageResolution.Unknown &&
            StorageFormat.ResolutionLabel(StorageResolution.P4K) == "4K" &&
            StorageFormat.Bytes(2L * 1024 * 1024 * 1024) == "2 GB" &&
            StorageFormat.Bytes(null) == "—" &&
            StorageFormat.Runtime(TimeSpan.FromMinutes(95).Ticks) == "1h 35m");

        var files = new List<StorageItemRecord>
        {
            MakeFile("m1", "Alpha", "lib-movies", "Action/2024", 2_000_000_000, 1920, 1080, 120, "Movie", "Video"),
            MakeFile("m2", "Beta", "lib-movies", "Action/2024", 1_000_000_000, 3840, 2160, 90, "Movie", "Video"),
            MakeFile("m3", "Gamma", "lib-movies", "Drama", 500_000_000, 1280, 720, 45, "Movie", "Video"),
            MakeFile("m4", "Delta", "lib-movies", "Drama", null, null, null, 0, "Movie", "Video"),
            MakeFile("e1", "Pilot", "lib-tv", "Show A/Season 1", 800_000_000, 1920, 1080, 42, "Episode", "Video"),
            MakeFile("a1", "Track 1", "lib-music", "Artist/Album", 12_000_000, null, null, 4, "Audio", "Audio")
        };
        var libraries = new List<StorageLibrarySummary>
        {
            new() { Id = "lib-movies", Name = "Movies" },
            new() { Id = "lib-tv", Name = "TV Shows" },
            new() { Id = "lib-music", Name = "Music" }
        };
        var snapshot = new StorageSnapshot { Libraries = libraries, Files = files };
        snapshot.Roots = StorageTreeBuilder.Build(libraries, files);
        snapshot.TotalIndexedBytes = files.Sum(f => f.EffectiveSizeBytes);
        snapshot.FolderCount = snapshot.Roots.Sum(r => r.FolderCount);
        snapshot.FileCount = files.Count;
        snapshot.UnknownSizeCount = files.Count(f => !f.HasSize);

        var actionNode = FindNode(snapshot.Roots, "lib-movies", "Action/2024");
        check("Nested folders aggregate real child sizes and counts",
            actionNode is not null && actionNode.TotalBytes == 3_000_000_000 && actionNode.FileCount == 2 &&
            FindNode(snapshot.Roots, "lib-tv", "Show A/Season 1")?.TotalBytes == 800_000_000 &&
            snapshot.Roots.First(r => r.LibraryId == "lib-movies").TotalBytes == 3_500_000_000 &&
            snapshot.UnknownSizeCount == 1 && snapshot.FileCount == 6,
            $"action={actionNode?.TotalBytes}, total={snapshot.TotalIndexedBytes}");

        var combined = StorageTreeBuilder.Apply(snapshot, new StorageFilterCriteria
        {
            LibraryId = "lib-movies", Resolution = "1080p", MediaType = "Video",
            MinSizeMb = "1500", MaxSizeMb = "2500", MinRuntimeMinutes = "100",
            SortBy = StorageSortField.Size, SortDescending = true
        });
        check("Multiple simultaneous filters compose (library + resolution + type + size + runtime)",
            combined.Files.Count == 1 && combined.Files[0].Id == "m1" &&
            combined.TotalBytes == 2_000_000_000 && combined.Roots.Count == 1,
            string.Join(",", combined.Files.Select(f => f.Id)));

        var by4k = StorageTreeBuilder.Apply(snapshot, new StorageFilterCriteria { Resolution = "4K" });
        var byAudio = StorageTreeBuilder.Apply(snapshot, new StorageFilterCriteria { MediaType = "Audio" });
        var byFolder = StorageTreeBuilder.Apply(snapshot, new StorageFilterCriteria { FolderPath = "Action" });
        var sorted = StorageTreeBuilder.Apply(snapshot, new StorageFilterCriteria
        {
            SortBy = StorageSortField.Size, SortDescending = false
        });
        check("Resolution, media-type and folder filters plus size sorting work together",
            by4k.Files.Single().Id == "m2" && byAudio.Files.Single().Id == "a1" &&
            byFolder.Files.Count == 2 &&
            sorted.Files.First().Id == "m4" && sorted.Files.Last().Id == "m1" &&
            StorageTreeBuilder.Apply(snapshot, new StorageFilterCriteria { MinSizeMb = "500", MaxSizeMb = "100" })
                .ValidationError is not null);
    }

    private static void RunServiceChecks(StorageCheck check)
    {
        using var stub = new StorageProtocolStub();
        SeedStub(stub);
        var logDir = Isolated("storage-service");
        var logger = new AppLogger(logDir);
        using var api = new EmbyApiClient(stub.Url, "storage-tests", logger, 8);
        var auth = api.AuthenticateApiKeyAsync(StorageProtocolStub.ValidToken, StorageProtocolStub.UserId)
            .GetAwaiter().GetResult();
        check("Storage service authenticates through the real Emby API client",
            auth.Success && api.UserId == StorageProtocolStub.UserId, auth.Error);

        var cache = new StorageCacheStore(Path.Combine(logDir, "cache"));
        var scope = "server-a|user-a";
        var service = new StorageManagementService(api, logger, cache, scope, pageSize: 2)
        {
            Policy = new UserPolicy { IsAdministrator = true, EnableContentDeletion = true }
        };
        var loads = new List<StorageLoadProgress>();
        var progress = new Progress<StorageLoadProgress>(loads.Add);
        var snapshot = service.LoadSnapshotAsync(progress, CancellationToken.None, StorageProtocolStub.ServerId)
            .GetAwaiter().GetResult();

        var itemPageRequests = stub.Requests.Count(r => r.Contains("/Users/" + StorageProtocolStub.UserId + "/Items", StringComparison.OrdinalIgnoreCase));
        check("Paged Emby item queries return exact indexed totals",
            snapshot.FileCount == 6 && snapshot.TotalIndexedBytes == 4_312_000_000 &&
            snapshot.UnknownSizeCount == 1 && snapshot.LibraryCount == 2 &&
            loads.Count == 2 && itemPageRequests >= 3,
            $"files={snapshot.FileCount}, bytes={snapshot.TotalIndexedBytes}, loads={loads.Count}, pages={itemPageRequests} :: {string.Join(" | ", stub.Requests)}");
        check("Folder hierarchy derives nested paths from real Emby metadata",
            FindNode(snapshot.Roots, "lib-movies", "Action/2024") is { FileCount: 2, TotalBytes: 3_000_000_000 } &&
            FindNode(snapshot.Roots, "lib-tv", "Show A/Season 1") is { FileCount: 2, TotalBytes: 812_000_000 } &&
            snapshot.Roots.Sum(r => r.FolderCount) == 5,
            $"folders={snapshot.FolderCount}");
        check("Account-scoped cache restores only for the matching server and user",
            cache.Load(scope, StorageProtocolStub.ServerId, StorageProtocolStub.UserId)?.FileCount == 6 &&
            cache.Load("server-b|user-b", StorageProtocolStub.ServerId, StorageProtocolStub.UserId) is null &&
            cache.Load(scope, "other-server", StorageProtocolStub.UserId) is null);

        var info = service.GetDeleteInfoAsync("m1", "Alpha").GetAwaiter().GetResult();
        check("DeleteInfo exposes server-reported physical paths before confirmation",
            info.InfoAvailable && info.Paths.Count == 1 &&
            info.Paths[0].Contains("Alpha.mkv", StringComparison.OrdinalIgnoreCase),
            string.Join(",", info.Paths));

        var ok = service.DeleteItemAsync("m1", "Alpha").GetAwaiter().GetResult();
        check("Single delete uses authenticated DELETE Items/{Id} and confirms server response",
            ok.Success && stub.DeleteRequests == 1 &&
            stub.Items.All(i => i.Id != "m1") &&
            stub.Requests.Any(r => r == "DELETE /Items/m1"), ok.Message);

        stub.FailDeleteIds.Add("m2");
        var deleteRecords = snapshot.Files.Where(f => f.Id is "m2" or "m3").ToList();
        var outcome = service.DeleteItemsAsync(deleteRecords).GetAwaiter().GetResult();
        check("Bulk deletion reports exact partial failure without claiming failed item succeeded",
            outcome.Succeeded == 1 && outcome.Failed == 1 &&
            outcome.Results.Single(r => !r.Success).ItemId == "m2" &&
            stub.Items.All(i => i.Id != "m3"), outcome.Summary);
        service.InvalidateCache();
        check("Cache invalidation removes stale derived storage data",
            cache.Load(scope, StorageProtocolStub.ServerId, StorageProtocolStub.UserId) is null);

        stub.DenyDelete = true;
        var denied = service.DeleteItemAsync("e1", "Pilot").GetAwaiter().GetResult();
        check("HTTP 403 from Emby delete is reported as permission denied",
            !denied.Success && denied.PermissionDenied && stub.Items.Any(i => i.Id == "e1"), denied.Message);
        stub.DenyDelete = false;

        var noPermission = new StorageManagementService(api, logger)
        {
            Policy = new UserPolicy { EnableContentDeletion = false }
        };
        var beforeDenied = stub.DeleteRequests;
        var blocked = noPermission.DeleteItemAsync("e1", "Pilot").GetAwaiter().GetResult();
        check("Missing EnableContentDeletion policy blocks client-side delete without sending a request",
            !blocked.Success && blocked.PermissionDenied && stub.DeleteRequests == beforeDenied, blocked.Message);

        // Real scan task progress: POST /Library/Refresh -> Running % -> Completed.
        stub.ScanPollsBeforeComplete = 3;
        stub.ScanOutcome = "Completed";
        var refresher = new LibraryRefreshService(api, logger, pollMilliseconds: 50);
        var states = new List<LibraryRefreshProgress>();
        var refreshProgress = new Progress<LibraryRefreshProgress>(states.Add);
        var final = refresher.RefreshAsync(refreshProgress).GetAwaiter().GetResult();
        check("Library refresh sends POST /Library/Refresh and polls real task progress",
            stub.RefreshRequests == 1 && stub.Requests.Contains("POST /Library/Refresh") &&
            states.Any(s => s.State == LibraryRefreshState.Scanning && s.ProgressPercent is > 0) &&
            final.State == LibraryRefreshState.Completed && final.ProgressPercent == 100,
            $"states={string.Join(",", states.Select(s => s.State))}, final={final.State}");

        stub.ScanOutcome = "Failed";
        var failed = refresher.RefreshAsync(new Progress<LibraryRefreshProgress>(_ => { })).GetAwaiter().GetResult();
        check("Server-reported scan failure is detected instead of claiming success",
            failed.State == LibraryRefreshState.Failed && failed.ServerReportedFailure &&
            failed.Message.Contains("Simulated scan failure", StringComparison.OrdinalIgnoreCase), failed.Message);

        stub.ScanOutcome = "Cancelled";
        var cancelled = refresher.RefreshAsync(new Progress<LibraryRefreshProgress>(_ => { })).GetAwaiter().GetResult();
        check("Server-reported scan cancellation is detected",
            cancelled.State == LibraryRefreshState.Cancelled && cancelled.ServerReportedCancellation, cancelled.Message);

        stub.TriggerScan(alreadyRunning: true);
        var postsBefore = stub.Requests.Count(r => r == "POST /Library/Refresh");
        var attached = refresher.RefreshAsync(new Progress<LibraryRefreshProgress>(_ => { })).GetAwaiter().GetResult();
        check("Already-running scan is identified and monitored without a duplicate refresh request",
            stub.Requests.Count(r => r == "POST /Library/Refresh") == postsBefore &&
            attached.State is LibraryRefreshState.Completed or LibraryRefreshState.Failed or LibraryRefreshState.Cancelled,
            attached.Message);

        stub.ScanPollsBeforeComplete = 0;
        stub.ScanOutcome = "Completed";
        var fast = refresher.RefreshAsync(new Progress<LibraryRefreshProgress>(_ => { })).GetAwaiter().GetResult();
        check("A scan that finishes before the first poll is still detected as completed",
            fast.State == LibraryRefreshState.Completed, fast.Message);

        stub.ScanPollsBeforeComplete = 2;
        stub.TriggerScan(alreadyRunning: true);
        var monitorPosts = stub.RefreshRequests;
        var monitored = refresher.MonitorRunningAsync(new Progress<LibraryRefreshProgress>(_ => { }))
            .GetAwaiter().GetResult();
        check("Monitoring an already-running scan reports real progress without posting a refresh",
            monitored.State == LibraryRefreshState.Completed && stub.RefreshRequests == monitorPosts,
            monitored.Message);
        var noScan = refresher.MonitorRunningAsync(new Progress<LibraryRefreshProgress>(_ => { }))
            .GetAwaiter().GetResult();
        check("Monitoring when no scan is running returns Idle honestly",
            noScan.State == LibraryRefreshState.Idle, noScan.Message);

        stub.DenyRefresh = true;
        var deniedRefresh = refresher.RefreshAsync(new Progress<LibraryRefreshProgress>(_ => { })).GetAwaiter().GetResult();
        check("HTTP 403 on library refresh is reported as insufficient permission",
            deniedRefresh.State == LibraryRefreshState.Failed && deniedRefresh.ServerReportedFailure,
            deniedRefresh.Message);
    }

    private static void RunViewModelChecks(StorageCheck check)
    {
        if (System.Windows.Application.Current is null)
        {
            var app = new System.Windows.Application();
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/EmbyLauncher.App;component/Themes/DarkTheme.xaml")
            });
            app.Resources["MediaMetadataVisibility"] = Visibility.Visible;
            app.Resources["PosterTileWidth"] = 164.0;
        }

        var root = Isolated("storage-vm");
        var logger = new AppLogger(Path.Combine(root, "logs"));
        var settings = new SettingsManager(logger, root);
        using var connection = new ConnectionManager(settings, logger);
        var views = CreateViews();
        EmbyLauncher.App.App.Views.Clear();
        foreach (var v in views) EmbyLauncher.App.App.Views.Add(v);
        var main = new MainViewModel(logger, settings, connection,
            (EmbyLauncher.App.Views.SetupView)views[0], (EmbyLauncher.App.Views.DashboardView)views[1],
            (EmbyLauncher.App.Views.LibraryView)views[2], (EmbyLauncher.App.Views.DetailsView)views[3],
            (EmbyLauncher.App.Views.ServerView)views[4], (EmbyLauncher.App.Views.PlayersView)views[5],
            (EmbyLauncher.App.Views.DiagnosticsView)views[6], (EmbyLauncher.App.Views.SettingsView)views[7],
            (EmbyLauncher.App.Views.SearchView)views[8], (EmbyLauncher.App.Views.RemoteView)views[9],
            new EmbyLauncher.App.Views.ServerSetupView(), new EmbyLauncher.App.Views.ServerDashboardView());

        var cache = new StorageCacheStore(Path.Combine(root, "cache", "metadata"));
        var storage = new StorageSettingsViewModel(main, cache);

        using var stub = new StorageProtocolStub();
        SeedStub(stub);
        var profile = new ServerProfile
        {
            Id = "storage-profile", Name = "Stub", Url = stub.Url,
            ServerId = StorageProtocolStub.ServerId, UserId = StorageProtocolStub.UserId,
            AuthMethod = AuthMethod.ApiKey, RememberCredentials = false
        };
        settings.AddOrUpdateProfile(profile);
        var auth = connection.ConnectAsync(profile, StorageProtocolStub.ValidToken).GetAwaiter().GetResult();
        check("Storage VM host connects to the authenticated protocol stub",
            auth.Success && connection.IsConnected, auth.Error);

        main.SettingsVm.SelectSection(SettingsSections.Storage);
        check("Storage is a dedicated section inside Desktop Settings",
            main.SettingsVm.SelectedSectionKey == SettingsSections.Storage &&
            ReferenceEquals(main.SettingsVm.EmbeddedView, main.StoragePage) &&
            main.SettingsVm.IsEmbeddedSection &&
            main.SettingsVm.Navigation.Any(n => n.Key == SettingsSections.Storage && n.Label == "Storage"));

        storage.OnActivatedAsync().GetAwaiter().GetResult();
        check("Storage VM loads live data into an expandable library/folder/file tree",
            storage.FileCountText == "6" && storage.LibraryCountText == "2" &&
            storage.LibraryBars.Count == 2 && storage.FolderBars.Count > 0 &&
            storage.Rows.Any(r => r.IsFolder && r.Name == "Movies") &&
            storage.Rows.Any(r => r.IsFolder && r.Name == "Action"),
            $"rows={storage.Rows.Count}, status={storage.StatusText}");

        storage.ExpandAllCommand.Execute(null);
        check("Nested library expansion reveals folder levels and individual media files",
            storage.Rows.Any(r => r.IsFolder && r.Name == "2024") &&
            storage.Rows.Count(r => r.File is not null) == 6,
            $"files={storage.Rows.Count(r => r.File is not null)}, rows={storage.Rows.Count}");

        storage.FilterResolution = "4K";
        check("Resolution filter narrows both tree and summary",
            storage.Rows.Count(r => r.File is not null) == 1 && storage.HasActiveFilters &&
            storage.FilteredSummaryText.Contains("1 matching file", StringComparison.OrdinalIgnoreCase),
            $"files={storage.Rows.Count(r => r.File is not null)}, summary={storage.FilteredSummaryText}");

        // Custom range validation keeps the last valid result visible.
        storage.MaxSizeMb = "2000";
        check("A valid custom size range filters files by real indexed size",
            !storage.HasRangeValidationError && storage.Rows.Count(r => r.File is not null) == 1,
            storage.RangeValidationError);
        storage.MinSizeMb = "3000";
        check("Reversed custom size range reports a validation error without hiding valid results",
            storage.HasRangeValidationError && storage.Rows.Count(r => r.File is not null) == 1,
            $"{storage.RangeValidationError} / {storage.Rows.Count(r => r.File is not null)}");
        storage.MinSizeMb = "abc";
        storage.MaxSizeMb = string.Empty;
        check("Non-numeric custom range reports a validation error and remains actionable",
            storage.HasRangeValidationError && storage.Rows.Count(r => r.File is not null) == 1,
            storage.RangeValidationError);
        storage.MinSizeMb = string.Empty;
        check("Clearing an invalid range clears the validation error",
            !storage.HasRangeValidationError && storage.Rows.Count(r => r.File is not null) == 1,
            storage.RangeValidationError);

        storage.ClearFiltersCommand.Execute(null);
        storage.ExpandAllCommand.Execute(null);

        // Selection is pruned when a filter excludes previously selected files.
        storage.SelectVisibleCommand.Execute(null);
        var selectedBeforeFilter = storage.SelectedCount;
        storage.FilterResolution = "4K";
        check("Changing a filter prunes selection to the visible matching files",
            selectedBeforeFilter == 6 && storage.SelectedCount == 1,
            $"before={selectedBeforeFilter}, after={storage.SelectedCount}");
        storage.ClearSelectionCommand.Execute(null);
        storage.ClearFiltersCommand.Execute(null);
        storage.ExpandAllCommand.Execute(null);

        storage.SelectVisibleCommand.Execute(null);
        check("Multi-selection computes item count and combined indexed size",
            storage.SelectedCount == 6 &&
            storage.SelectedSizeText == StorageFormat.Bytes(4_312_000_000) &&
            storage.CanDeleteSelection, $"{storage.SelectedCount} / {storage.SelectedSizeText}");

        // Persist filters + sorting, restart settings, verify restore.
        storage.FilterResolution = "1080p";
        storage.SortBy = "Name";
        storage.SortDescending = false;
        var save = settings.Save();
        var reloaded = new SettingsManager(logger, root);
        var restored = reloaded.GetStoragePreferences(profile, StorageProtocolStub.ServerId, StorageProtocolStub.UserId);
        check("Storage filters and sorting persist across application restarts",
            save.Success && restored.Resolution == "1080p" && restored.SortBy == "Name" && !restored.SortDescending,
            $"{restored.Resolution}/{restored.SortBy}/{restored.SortDescending}");

        // Confirmation + deletion on the server.
        storage.ClearSelectionCommand.Execute(null);
        var alpha = storage.Rows.First(r => r.File?.Id == "m1").File!;
        storage.BeginDeleteAsync(new[] { alpha }).GetAwaiter().GetResult();
        check("Destructive delete requires explicit confirmation showing server-reported paths",
            storage.IsConfirmingDelete && storage.ConfirmMessage.Contains("permanently delete", StringComparison.OrdinalIgnoreCase) &&
            storage.ConfirmMessage.Contains("Alpha.mkv", StringComparison.OrdinalIgnoreCase));
        storage.CancelDeleteCommand.Execute(null);
        check("Cancelling confirmation sends no deletion request",
            !storage.IsConfirmingDelete && stub.DeleteRequests == 0);

        storage.BeginDeleteAsync(new[] { alpha }).GetAwaiter().GetResult();
        storage.ConfirmDeleteCommand.Execute(null);
        // RelayCommand async void executes on the UI thread; wait briefly for completion.
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (storage.IsDeleting && DateTime.UtcNow < deadline) Thread.Sleep(50);
        check("Confirmed delete removes item on Emby and reloads storage totals",
            stub.DeleteRequests == 1 && stub.Items.All(i => i.Id != "m1") &&
            storage.FileCountText == "5" && !storage.SelectedSummaryText.StartsWith("1 selected"),
            $"files={storage.FileCountText}, outcome={storage.DeleteOutcomeText}");

        // Cache/offline: disconnect and ensure cached snapshot is labelled stale.
        connection.DisconnectAsync(revokeToken: false, clearSecrets: true).GetAwaiter().GetResult();
        storage.OnActivatedAsync().GetAwaiter().GetResult();
        check("Offline state shows cached data explicitly as not current",
            storage.IsCachedOnly && storage.IsOffline &&
            storage.StatusText.Contains("not current", StringComparison.OrdinalIgnoreCase),
            storage.StatusText);

        // XAML + Settings wiring assertions
        var xaml = ReadRepoFile("src", "EmbyLauncher.App", "Views", "StorageSettingsView.xaml");
        check("Storage page exposes tree, filters, selection, refresh progress and confirmation states",
            xaml.Contains("RefreshLibraryCommand") && xaml.Contains("IsConfirmingDelete") &&
            xaml.Contains("ToggleRowCommand") && xaml.Contains("DeleteSelectedCommand") &&
            xaml.Contains("ResolutionOptions") && xaml.Contains("MinSizeMb") &&
            xaml.Contains("MinRuntimeMinutes") && xaml.Contains("SortDescending") &&
            xaml.Contains("VirtualizingStackPanel.IsVirtualizing=\"True\"") &&
            xaml.Contains("Indexed size") == false && xaml.Contains("DiskUsageNoteText"));
        var settingsXaml = ReadRepoFile("src", "EmbyLauncher.App", "Views", "SettingsView.xaml");
        check("Settings Refresh Library button drives real refresh workflow with progress",
            settingsXaml.Contains("Refresh Library") &&
            settingsXaml.Contains("Storage.IsLibraryScanRunning") &&
            settingsXaml.Contains("Storage.ScanProgressPercent") &&
            ReadRepoFile("src", "EmbyLauncher.App", "ViewModels", "SettingsViewModels.cs")
                .Contains("_main.Storage.RefreshLibraryAsync()"));

        try
        {
            var storageView = new EmbyLauncher.App.Views.StorageSettingsView { DataContext = storage };
            storageView.Measure(new Size(1200, 820));
            storageView.Arrange(new Rect(0, 0, 1200, 820));
            storageView.UpdateLayout();
            check("Storage page lays out with its view model without binding errors", true);
        }
        catch (Exception ex)
        {
            check("Storage page lays out with its view model without binding errors", false, ex.Message);
        }

        try
        {
            main.SettingsVm.SelectSection(SettingsSections.Storage);
            var shell = new EmbyLauncher.App.Views.SettingsView { DataContext = main.SettingsVm };
            shell.Measure(new Size(1360, 820));
            shell.Arrange(new Rect(0, 0, 1360, 820));
            shell.UpdateLayout();
            check("Settings shell lays out the embedded Storage section without binding errors",
                main.SettingsVm.IsEmbeddedSection && main.SettingsVm.ShowSettingsHeader == false);
        }
        catch (Exception ex)
        {
            check("Settings shell lays out the embedded Storage section without binding errors", false, ex.Message);
        }
    }

    private static void RunDemoChecks(StorageCheck check)
    {
        var catalog = DemoCatalog.Create();
        using var demo = DemoEmbyServer.Start(catalog);
        var root = Isolated("storage-demo");
        var logger = new AppLogger(root);
        using var api = new EmbyApiClient(demo.BaseUrl, "storage-demo-device", logger, 8);
        api.AttachDemoSession(StorageProtocolStub.ValidToken, DemoCatalog.UserId);
        var service = new StorageManagementService(api, logger);
        var snapshot = service.LoadSnapshotAsync(serverId: DemoCatalog.ServerId)
            .GetAwaiter().GetResult();
        check("Demo Emby server provides real indexed sizes, paths and nested folders",
            snapshot.FileCount > 20 && snapshot.TotalIndexedBytes > 0 &&
            snapshot.Files.Any(f => f.Resolution == StorageResolution.P4K) &&
            snapshot.Files.Any(f => f.FolderPath.Contains('/')),
            $"files={snapshot.FileCount}, bytes={snapshot.TotalIndexedBytes}");
        var before = snapshot.FileCount;
        var deleteInfo = service.GetDeleteInfoAsync(snapshot.Files[0].Id, snapshot.Files[0].Name)
            .GetAwaiter().GetResult();
        var deleted = service.DeleteItemAsync(snapshot.Files[0].Id, snapshot.Files[0].Name)
            .GetAwaiter().GetResult();
        var after = service.LoadSnapshotAsync(serverId: DemoCatalog.ServerId)
            .GetAwaiter().GetResult();
        var missing = snapshot.Files.Select(f => f.Id).Except(after.Files.Select(f => f.Id)).ToList();
        check("Demo server deletion updates its catalog and storage totals",
            deleteInfo.InfoAvailable && deleted.Success && after.FileCount == before - 1,
            $"before={before}, after={after.FileCount}, id={snapshot.Files[0].Id}, missing={string.Join(",", missing)}");
        var refresher = new LibraryRefreshService(api, logger, pollMilliseconds: 60);
        var final = refresher.RefreshAsync(new Progress<LibraryRefreshProgress>(_ => { }))
            .GetAwaiter().GetResult();
        check("Demo server scan task reports real progress and completion",
            final.State == LibraryRefreshState.Completed && final.ProgressPercent == 100, final.Message);
    }

    private static void RunLiveReadOnlyChecks(StorageCheck check)
    {
        if (Environment.GetEnvironmentVariable("EMBY_TEST_STORAGE_LIVE") != "1") return;
        var logger = new AppLogger(Isolated("storage-live"));
        var candidates = new List<string>();
        SettingsManager? settings = null;
        ServerProfile? profile = null;
        try
        {
            var resolved = StorageLocationResolver.Resolve().Location;
            candidates.Add(resolved.RootDirectory);
            var resolvedSettings = new SettingsManager(logger, resolved);
            var resolvedProfile = resolvedSettings.ActiveProfile ?? resolvedSettings.Current.Profiles.FirstOrDefault();
            var resolvedBundle = resolvedProfile is null ? null : resolvedSettings.LoadCredentials(resolvedProfile.Id);
            if (resolvedProfile is not null && resolvedBundle is not null &&
                (!string.IsNullOrWhiteSpace(resolvedBundle.ApiKey) || !string.IsNullOrWhiteSpace(resolvedBundle.AccessToken)))
            {
                settings = resolvedSettings;
                profile = resolvedProfile;
            }
        }
        catch (Exception ex) { candidates.Add("resolve-error:" + ex.Message); }
        if (settings is null)
        {
            var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Emby External Launcher");
            candidates.Add(legacy);
            try
            {
                var probe = new SettingsManager(logger, legacy);
                var candidateProfile = probe.ActiveProfile ?? probe.Current.Profiles.FirstOrDefault();
                var probeBundle = candidateProfile is null ? null : probe.LoadCredentials(candidateProfile.Id);
                if (candidateProfile is not null && probeBundle is not null &&
                    (!string.IsNullOrWhiteSpace(probeBundle.ApiKey) || !string.IsNullOrWhiteSpace(probeBundle.AccessToken)))
                {
                    settings = probe;
                    profile = candidateProfile;
                }
            }
            catch (Exception ex) { candidates.Add("legacy-error:" + ex.Message); }
        }
        var bundle = profile is null || settings is null ? null : settings.LoadCredentials(profile.Id);
        if (profile is null || bundle is null)
        {
            check("Live storage read-only verification has a saved credential", false,
                $"no saved credential; tried={string.Join(",", candidates)}, secretsFailed={settings?.SecretsLoadFailed}");
            return;
        }
        using var api = new EmbyApiClient(profile.Url, "tests-storage-live", logger, 30);
        var auth = !string.IsNullOrWhiteSpace(bundle.ApiKey)
            ? api.AuthenticateApiKeyAsync(bundle.ApiKey, profile.UserId).GetAwaiter().GetResult()
            : api.AuthenticateTokenAsync(bundle.AccessToken ?? string.Empty, profile.UserId).GetAwaiter().GetResult();
        check("Live Emby server authenticates for read-only storage verification",
            auth.Success, auth.Error);
        if (!auth.Success) return;
        var service = new StorageManagementService(api, logger)
        {
            Policy = auth.User?.Policy
        };
        var snapshot = service.LoadSnapshotAsync(serverId: auth.ServerId ?? string.Empty)
            .GetAwaiter().GetResult();
        check("Live Emby indexed storage totals match summed library totals",
            snapshot.FileCount > 0 &&
            snapshot.TotalIndexedBytes == snapshot.Libraries.Sum(l => (long)l.TotalBytes) &&
            snapshot.FolderCount >= 0,
            $"libraries={snapshot.LibraryCount}, files={snapshot.FileCount}, bytes={snapshot.TotalIndexedBytes}");
    }

    private static StorageItemRecord MakeFile(string id, string name, string libraryId, string folder,
        long? bytes, int? width, int? height, int minutes, string type, string mediaType) => new()
    {
        Id = id, Name = name, LibraryId = libraryId, LibraryName = libraryId,
        FolderPath = folder, Path = "/media/" + libraryId + "/" + folder + "/" + name + ".mkv",
        SizeBytes = bytes, Width = width, Height = height,
        RunTimeTicks = TimeSpan.FromMinutes(minutes).Ticks, Type = type, MediaType = mediaType
    };

    private static StorageFolderNode? FindNode(List<StorageFolderNode> roots, string libraryId, string path)
    {
        foreach (var root in roots)
        {
            if (string.Equals(root.LibraryId, libraryId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(root.FolderPath, path, StringComparison.OrdinalIgnoreCase))
                return root;
            var found = FindNode(root.Children, libraryId, path);
            if (found is not null) return found;
        }
        return null;
    }

    private static void SeedStub(StorageProtocolStub stub)
    {
        stub.Libraries.Clear();
        stub.Libraries.Add(new BaseItemDto { Id = "lib-movies", Name = "Movies", CollectionType = "movies", Type = "CollectionFolder", IsFolder = true });
        stub.Libraries.Add(new BaseItemDto { Id = "lib-tv", Name = "TV Shows", CollectionType = "tvshows", Type = "CollectionFolder", IsFolder = true });
        stub.Items.Clear();
        void Add(string id, string name, string libraryId, string folder, long? size,
            int? w, int? h, int minutes, string type, string mediaType)
        {
            stub.Items.Add(new BaseItemDto
            {
                Id = id, Name = name, ParentId = libraryId, Type = type, MediaType = mediaType,
                Path = "/media/" + libraryId + "/" + folder + "/" + name + (mediaType == "Audio" ? ".mp3" : ".mkv"),
                Size = size, Width = w, Height = h,
                RunTimeTicks = TimeSpan.FromMinutes(minutes).Ticks,
                MediaSources = new List<MediaSourceInfo>
                {
                    new() { Id = id, Path = "/media/" + libraryId + "/" + folder + "/" + name + ".mkv",
                            Size = size, Container = "mkv" }
                }
            });
        }
        Add("m1", "Alpha", "lib-movies", "Action/2024", 2_000_000_000, 1920, 1080, 120, "Movie", "Video");
        Add("m2", "Beta", "lib-movies", "Action/2024", 1_000_000_000, 3840, 2160, 90, "Movie", "Video");
        Add("m3", "Gamma", "lib-movies", "Drama", 500_000_000, 1280, 720, 45, "Movie", "Video");
        Add("m4", "Delta", "lib-movies", "Drama", null, null, null, 0, "Movie", "Video");
        Add("e1", "Pilot", "lib-tv", "Show A/Season 1", 800_000_000, 1920, 1080, 42, "Episode", "Video");
        Add("a1", "Track 1", "lib-tv", "Show A/Season 1", 12_000_000, null, null, 4, "Audio", "Audio");
    }

    private static object[] CreateViews() => new object[]
    {
        new EmbyLauncher.App.Views.SetupView(),
        new EmbyLauncher.App.Views.DashboardView(),
        new EmbyLauncher.App.Views.LibraryView(),
        new EmbyLauncher.App.Views.DetailsView(),
        new EmbyLauncher.App.Views.ServerView(),
        new EmbyLauncher.App.Views.PlayersView(),
        new EmbyLauncher.App.Views.DiagnosticsView(),
        new EmbyLauncher.App.Views.SettingsView(),
        new EmbyLauncher.App.Views.SearchView(),
        new EmbyLauncher.App.Views.RemoteView()
    };

    private static string Isolated(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string ReadRepoFile(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { AppContext.BaseDirectory }.Concat(SegmentRoot()).Concat(parts).ToArray()));

    /// <summary>Locates the repository root from the test binary path.</summary>
    private static string[] SegmentRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EmbyExternalLauncher.slnx")))
                return new[] { dir.FullName };
            dir = dir.Parent;
        }
        return new[] { Environment.CurrentDirectory };
    }
}
