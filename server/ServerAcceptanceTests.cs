using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EmbyLauncher.Server;
using EmbyLauncher.Server.Core;
using EmbyLauncher.Server.Models;
using EmbyLauncher.Server.Ui;

namespace EmbyLauncher.Tests;

/// <summary>
/// Real end-to-end acceptance checks for the Windows standalone server.
/// Uses generated video/audio files (real ffmpeg/ffprobe), real HTTP requests,
/// real SQLite persistence and real restart cycles. No mocks or sample data.
/// </summary>
public static class ServerAcceptanceTests
{
    public static void Run(Action<string, bool, string?> checkFn)
    {
        void check(string name, bool condition, string? detail = null) => checkFn(name, condition, detail);
        var temp = Path.Combine(Path.GetTempPath(), "emby-server-accept-" + Guid.NewGuid().ToString("N")[..10]);
        var mediaA = Path.Combine(temp, "mediaA");
        var mediaB = Path.Combine(temp, "mediaB");
        var serverRoot = Path.Combine(temp, "data", "server");
        Directory.CreateDirectory(mediaA);
        Directory.CreateDirectory(mediaB);
        Directory.CreateDirectory(serverRoot);

        var ffmpeg = EmbyLauncher.Server.Services.MediaProbeService.FindTool("ffmpeg");
        if (ffmpeg is null)
        {
            check("ffmpeg available", false, "ffmpeg executable not found");
            return;
        }
        check("ffmpeg found", true, ffmpeg);

        var videoPath = Path.Combine(mediaA, "Demo.Film.2026.mp4");
        var seasonDir = Path.Combine(mediaA, "Demo.Show", "Season 1");
        Directory.CreateDirectory(seasonDir);
        var episodePath = Path.Combine(seasonDir, "Demo.Show.S01E02.mp4");
        var audioPath = Path.Combine(mediaB, "Track01.mp3");

        // Generate a 10-second distinguishable video with a test pattern and tone.
        RunTool(ffmpeg, $"-hide_banner -loglevel error -f lavfi -i testsrc2=size=640x360:rate=24:duration=10 " +
                        $"-f lavfi -i sine=frequency=440:duration=10 -c:v libx264 -preset ultrafast -pix_fmt yuv420p " +
                        $"-c:a aac -shortest -y \"{videoPath}\"");
        File.Copy(videoPath, episodePath, overwrite: true);
        RunTool(ffmpeg, $"-hide_banner -loglevel error -f lavfi -i sine=frequency=660:duration=4 " +
                        $"-c:a libmp3lame -y \"{audioPath}\"");
        check("generated real media files", File.Exists(videoPath) && File.Exists(episodePath) && File.Exists(audioPath));

        using var manager = new ServerManager(serverRoot, message => Console.WriteLine("SERVER: " + message));
        var auth = manager.CreateServerAsync("Acceptance Server", "admin", "Str0ngPass!").GetAwaiter().GetResult();
        var token = auth.Token;
        var serverId = auth.Server.ServerId;
        check("server initialized with identity", auth.Server.Initialized && serverId.Length >= 32);
        check("server.json persisted", File.Exists(Path.Combine(serverRoot, "server.json")));
        check("database created", File.Exists(Path.Combine(serverRoot, "server.db")));

        using var http = NewClient();
        check("public info without auth", Get<ServerInfoDto>(http, manager.BaseUrl + "/api/v1/system/info/public").ServerId == serverId);
        check("protected endpoint requires auth", RawStatus(http, HttpMethod.Get, manager.BaseUrl + "/api/v1/libraries") == 401);

        var badLogin = RawStatus(http, HttpMethod.Post, manager.BaseUrl + "/api/v1/auth/login",
            new { username = "admin", password = "wrong-password" });
        check("invalid password rejected", badLogin == 401);

        var folderA = Post<RegisteredFolderDto>(http, manager.BaseUrl + "/api/v1/folders",
            new { name = "Media A", reference = mediaA, kind = "path" }, token);
        var folderB = Post<RegisteredFolderDto>(http, manager.BaseUrl + "/api/v1/folders",
            new { name = "Media B", reference = mediaB, kind = "path" }, token);
        check("multiple folders registered", folderA.Id.Length > 0 && folderB.Id.Length > 0);

        var movies = Post<LibraryDto>(http, manager.BaseUrl + "/api/v1/libraries",
            new { name = "Movies", type = "movies", folderIds = new[] { folderA.Id } }, token);
        var tv = Post<LibraryDto>(http, manager.BaseUrl + "/api/v1/libraries",
            new { name = "TV Shows", type = "tvshows", folderIds = new[] { folderA.Id } }, token);
        var music = Post<LibraryDto>(http, manager.BaseUrl + "/api/v1/libraries",
            new { name = "Music", type = "music", folderIds = new[] { folderB.Id } }, token);
        check("multiple libraries created", movies.Type == "movies" && tv.Type == "tvshows" && music.Type == "music");

        var scan = Post<ScanProgressDto>(http, manager.BaseUrl + "/api/v1/libraries/" + movies.Id + "/scan", null, token);
        scan = WaitScan(http, manager.BaseUrl, scan.ScanId, token);
        check("movie library scan completed", scan.Status == "completed", scan.Status + " " + string.Join("; ", scan.ErrorDetails));
        check("scan progress reported", scan.FilesDiscovered == 2 && scan.FilesProcessed == 2,
            $"discovered={scan.FilesDiscovered} processed={scan.FilesProcessed}");

        var tvScan = Post<ScanProgressDto>(http, manager.BaseUrl + "/api/v1/libraries/" + tv.Id + "/scan", null, token);
        WaitScan(http, manager.BaseUrl, tvScan.ScanId, token);
        var musicScan = Post<ScanProgressDto>(http, manager.BaseUrl + "/api/v1/libraries/" + music.Id + "/scan", null, token);
        WaitScan(http, manager.BaseUrl, musicScan.ScanId, token);
        var musicItems = Get<ItemsResponseDto>(http, manager.BaseUrl + "/api/v1/libraries/" + music.Id + "/items", token).Items;
        check("music library scanned", musicItems.Count == 1);

        var items = Get<ItemsResponseDto>(http, manager.BaseUrl + "/api/v1/libraries/" + movies.Id + "/items", token).Items;
        var tvItems = Get<ItemsResponseDto>(http, manager.BaseUrl + "/api/v1/libraries/" + tv.Id + "/items", token).Items;
        var episode = tvItems.FirstOrDefault(i => i.OriginalFileName == "Demo.Show.S01E02.mp4");
        var film = items.FirstOrDefault(i => i.OriginalFileName == "Demo.Film.2026.mp4");
        check("video items indexed", film is not null && episode is not null &&
            items.Any(i => i.OriginalFileName == "Demo.Show.S01E02.mp4"));
        check("technical metadata extracted",
            film?.DurationSeconds is > 9 and < 11 && film.Width == 640 && film.Height == 360 &&
            film.VideoCodec == "h264" && film.AudioCodec == "aac" && film.FrameRate > 23,
            $"dur={film?.DurationSeconds} {film?.Width}x{film?.Height} {film?.VideoCodec}/{film?.AudioCodec} fps={film?.FrameRate}");
        check("audio and subtitle track arrays present", film?.AudioTracks?.Count >= 1);
        check("TV hierarchy extracted",
            episode?.SeriesName == "Demo.Show" && episode.SeasonNumber == 1 && episode.EpisodeNumber == 2,
            $"series={episode?.SeriesName} S{episode?.SeasonNumber}E{episode?.EpisodeNumber}");
        check("no media copied into server storage",
            !Directory.EnumerateFiles(serverRoot, "*.mp4", SearchOption.AllDirectories).Any());

        // Manual artwork (must not be automatic)
        check("artwork absent before manual trigger", !film!.ArtworkLandscape && !film.ArtworkPortrait);
        var job = Post<ArtworkJobDto>(http, manager.BaseUrl + "/api/v1/items/" + film.Id + "/artwork", new { }, token);
        job = WaitJob(http, manager.BaseUrl, job.JobId, token);
        check("manual artwork job succeeded", job.Status == "completed" && job.Succeeded == 1 && job.Failed == 0,
            job.Status + " " + string.Join("; ", job.Errors));
        var detail = Get<MediaItemDto>(http, manager.BaseUrl + "/api/v1/items/" + film.Id, token);
        check("artwork metadata persisted", detail.ArtworkLandscape && detail.ArtworkPortrait &&
            detail.ArtworkSourcePositionSeconds is > 6.3 and < 6.7,
            $"pos={detail.ArtworkSourcePositionSeconds}");

        foreach (var variant in new[] { "landscape", "portrait" })
        {
            var bytes = RawBytes(http, manager.BaseUrl + $"/api/v1/items/{film.Id}/artwork?variant={variant}", token);
            check($"{variant} artwork jpeg <=50KB",
                bytes.Length > 100 && bytes.Length <= 50 * 1024 && bytes[0] == 0xFF && bytes[1] == 0xD8,
                $"{bytes.Length} bytes");
        }

        var libJob = Post<ArtworkJobDto>(http, manager.BaseUrl + "/api/v1/libraries/" + movies.Id + "/artwork", new { }, token);
        libJob = WaitJob(http, manager.BaseUrl, libJob.JobId, token);
        check("library artwork trigger works", libJob.Total == 2 && libJob.Succeeded == 2, libJob.Status);

        // Streaming + Range seeking
        var full = RawBytes(http, manager.BaseUrl + "/api/v1/items/" + film.Id + "/stream", token);
        check("stream returns full original file", full.Length == new FileInfo(videoPath).Length);
        using (var rangeReq = new HttpRequestMessage(HttpMethod.Get, manager.BaseUrl + "/api/v1/items/" + film.Id + "/stream"))
        {
            rangeReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            rangeReq.Headers.Range = new RangeHeaderValue(1000, 1999);
            using var rangeRes = http.Send(rangeReq);
            var chunk = rangeRes.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            var original = File.ReadAllBytes(videoPath);
            check("HTTP range 206 with correct bytes",
                rangeRes.StatusCode == HttpStatusCode.PartialContent &&
                rangeRes.Content.Headers.ContentRange?.ToString() == $"bytes 1000-1999/{original.Length}" &&
                chunk.SequenceEqual(original.Skip(1000).Take(1000)),
                rangeRes.StatusCode.ToString());
        }
        check("invalid range 416", RangeStatus(http, manager.BaseUrl + "/api/v1/items/" + film.Id + "/stream",
            "bytes=999999999-", token) == 416);
        check("browser UI served", RawText(http, manager.BaseUrl + "/").Contains("Standalone Media Server"));
        check("browser app.js served", RawText(http, manager.BaseUrl + "/web/app.js").Contains("/api/v1/auth/login"));

        // Emby-compatible client adapter
        var publicObj = JsonDocument.Parse(RawText(http, manager.BaseUrl + "/System/Info/Public")).RootElement;
        check("Emby public info", publicObj.GetProperty("Id").GetString() == serverId && publicObj.GetProperty("ServerName").GetString() == "Acceptance Server");
        var embyLogin = JsonDocument.Parse(RawText(http, HttpMethod.Post, manager.BaseUrl + "/Users/AuthenticateByName",
            new { Username = "admin", Pw = "Str0ngPass!" })).RootElement;
        var embyToken = embyLogin.GetProperty("AccessToken").GetString()!;
        check("Emby AuthenticateByName", !string.IsNullOrWhiteSpace(embyToken));
        var views = JsonDocument.Parse(RawText(http, manager.BaseUrl + "/Users/" + embyLogin.GetProperty("User").GetProperty("Id").GetString() + "/Views", embyToken)).RootElement;
        check("Emby Views returns libraries", views.GetProperty("Items").GetArrayLength() == 3);
        var itemsObj = JsonDocument.Parse(RawText(http, manager.BaseUrl + "/Users/" + embyLogin.GetProperty("User").GetProperty("Id").GetString() + "/Items?ParentId=" + movies.Id, embyToken)).RootElement;
        check("Emby Items returns indexed media", itemsObj.GetProperty("Items").GetArrayLength() == 2);
        var playback = JsonDocument.Parse(RawText(http, HttpMethod.Post, manager.BaseUrl + "/Items/" + film.Id + "/PlaybackInfo", new { }, embyToken)).RootElement;
        check("Emby PlaybackInfo exposes stream URL",
            playback.GetProperty("MediaSources")[0].GetProperty("Path").GetString()!.Contains("/api/v1/items/"));
        check("Emby artwork endpoint", RawBytes(http, manager.BaseUrl + "/Items/" + film.Id + "/Images/Primary", embyToken).Length > 100);

        // LAN-only guard unit check
        check("LAN guard rejects public IP", !NetworkGuard.IsLocalNetwork(IPAddress.Parse("8.8.8.8")));
        check("LAN guard allows private IP", NetworkGuard.IsLocalNetwork(IPAddress.Parse("192.168.1.20")));

        // Persistence across restart
        manager.Dispose();
        using var restarted = new ServerManager(serverRoot, null);
        restarted.Start();
        var info = Get<ServerInfoDto>(http, restarted.BaseUrl + "/api/v1/system/info/public");
        check("server identity survives restart", info.ServerId == serverId && info.Initialized);
        var relogin = Post<AuthResponseDto>(http, restarted.BaseUrl + "/api/v1/auth/login",
            new LoginRequest { Username = "admin", Password = "Str0ngPass!" });
        var token2 = relogin.Token;
        var libsAfter = Get<Dictionary<string, List<LibraryDto>>>(http, restarted.BaseUrl + "/api/v1/libraries", token2);
        var itemsAfter = Get<ItemsResponseDto>(http, restarted.BaseUrl + "/api/v1/items?libraryId=" + movies.Id, token2);
        check("libraries and indexed media survive restart",
            libsAfter["libraries"].Count == 3 && itemsAfter.Items.Count == 2 &&
            itemsAfter.Items.Any(i => i.ArtworkLandscape && i.ArtworkPortrait));

        // Wizard view-model flow (account -> folders -> library -> scan -> done)
        var wizard = new ServerCreationViewModel(restarted, (_, _, _, _) => { }, existingServer: true);
        wizard.Username = "admin";
        wizard.Password = "Str0ngPass!";
        wizard.NextAccountCommand.Execute(null);
        var wizardReady = WaitUntil(() => wizard.Step == CreationStep.Folders && wizard.Folders.Count == 2, 10_000);
        check("wizard account step loads existing folders", wizardReady, wizard.Step.ToString());
        if (wizardReady)
        {
            wizard.LibraryName = "Wizard Library";
            wizard.LibraryType = "movies";
            wizard.CreateLibraryCommand.Execute(null);
            var wizardDone = WaitUntil(() => wizard.Step == CreationStep.Done, 20_000);
            check("wizard creates library and reports scan progress",
                wizardDone && wizard.ScanCompleted && wizard.FilesDiscovered == 3 && wizard.FilesProcessed == 3,
                $"step={wizard.Step} discovered={wizard.FilesDiscovered} processed={wizard.FilesProcessed}");
        }

        // Unavailable registered folder behavior
        var moved = mediaB + ".moved";
        Directory.Move(mediaB, moved);
        var missingScan = Post<ScanProgressDto>(http, restarted.BaseUrl + "/api/v1/libraries/" + music.Id + "/scan", null, token2);
        missingScan = WaitScan(http, restarted.BaseUrl, missingScan.ScanId, token2);
        var missingItems = Get<ItemsResponseDto>(http, restarted.BaseUrl + "/api/v1/libraries/" + music.Id + "/items", token2).Items;
        check("unavailable folder reported without aborting scan",
            missingScan.ErrorDetails.Count > 0 && missingItems.Count == 1 && missingItems[0].Unavailable,
            missingScan.Status + " errors=" + missingScan.Errors);
        check("stream of inaccessible media returns 410",
            RawStatus(http, HttpMethod.Get, restarted.BaseUrl + "/api/v1/items/" + missingItems[0].Id + "/stream", null, token2) == 410);
        Directory.Move(moved, mediaB);
        var recoverScan = Post<ScanProgressDto>(http, restarted.BaseUrl + "/api/v1/libraries/" + music.Id + "/scan", null, token2);
        WaitScan(http, restarted.BaseUrl, recoverScan.ScanId, token2);
        var recovered = Get<ItemsResponseDto>(http, restarted.BaseUrl + "/api/v1/libraries/" + music.Id + "/items", token2).Items;
        check("restored folder reindexes cleanly", recovered.Count == 1 && !recovered[0].Unavailable);

        try { Directory.Delete(temp, true); } catch { /* best effort */ }
    }

    /// <summary>Starts a live server with real generated media for interactive browser/client tests.</summary>
    public static void StartInteractiveLiveServer()
    {
        var root = Path.Combine(Path.GetTempPath(), "emby-live-server");
        var media = Path.Combine(root, "media");
        var serverRoot = Path.Combine(root, "data", "server");
        Directory.CreateDirectory(media);
        Directory.CreateDirectory(serverRoot);
        var ffmpeg = EmbyLauncher.Server.Services.MediaProbeService.FindTool("ffmpeg")
            ?? throw new InvalidOperationException("ffmpeg not found");
        var video = Path.Combine(media, "Browser.Demo.2026.mp4");
        if (!File.Exists(video))
            RunTool(ffmpeg, $"-hide_banner -loglevel error -f lavfi -i testsrc2=size=640x360:rate=24:duration=12 " +
                            $"-f lavfi -i sine=frequency=440:duration=12 -c:v libx264 -preset ultrafast -pix_fmt yuv420p " +
                            $"-c:a aac -shortest -y \"{video}\"");
        using var manager = new ServerManager(serverRoot, m => Console.WriteLine(m));
        manager.Start();
        if (!manager.Config.Initialized)
        {
            var auth = manager.CreateServerAsync("Browser Test Server", "admin", "Str0ngPass!").GetAwaiter().GetResult();
            using var c = NewClient();
            Post<RegisteredFolderDto>(c, manager.BaseUrl + "/api/v1/folders",
                new { name = "Demo Media", reference = media, kind = "path" }, auth.Token);
            var lib = Post<LibraryDto>(c, manager.BaseUrl + "/api/v1/libraries",
                new { name = "Demo Movies", type = "movies", folderIds = new[] {
                    Get<FolderListDto>(c, manager.BaseUrl + "/api/v1/folders", auth.Token).Folders[0].Id
                } }, auth.Token);
            Post<ScanProgressDto>(c, manager.BaseUrl + "/api/v1/libraries/" + lib.Id + "/scan", null, auth.Token);
            Thread.Sleep(1500);
            var items = Get<ItemsResponseDto>(c, manager.BaseUrl + "/api/v1/libraries/" + lib.Id + "/items", auth.Token).Items;
            if (items.Count > 0)
            {
                Post<ArtworkJobDto>(c, manager.BaseUrl + "/api/v1/items/" + items[0].Id + "/artwork", new { }, auth.Token);
                Thread.Sleep(1500);
            }
        }
        Console.WriteLine("LIVE_URL=" + manager.BaseUrl);
        Console.WriteLine("LIVE_LOGIN=admin / Str0ngPass!");
        Console.WriteLine("Press Ctrl+C to stop.");
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; manager.Stop(); };
        Thread.Sleep(Timeout.Infinite);
    }

    private static HttpClient NewClient() => new() { Timeout = TimeSpan.FromSeconds(60) };

    private static bool WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(100);
        }
        return condition();
    }

    private static void RunTool(string exe, string args)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start " + exe);
        var err = p.StandardError.ReadToEnd();
        p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(60000) || p.ExitCode != 0)
            throw new InvalidOperationException($"{exe} failed: {err}");
    }

    private static HttpRequestMessage Req(HttpMethod method, string url, object? body, string? token)
    {
        var r = new HttpRequestMessage(method, url);
        if (!string.IsNullOrWhiteSpace(token)) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) r.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return r;
    }

    private static T Get<T>(HttpClient c, string url, string? token = null) =>
        JsonSerializer.Deserialize<T>(RawText(c, url, token), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    private static T Post<T>(HttpClient c, string url, object? body, string? token = null) =>
        JsonSerializer.Deserialize<T>(RawText(c, HttpMethod.Post, url, body, token),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    private static string RawText(HttpClient c, string url, string? token = null) =>
        RawText(c, HttpMethod.Get, url, null, token);

    private static string RawText(HttpClient c, HttpMethod method, string url, object? body = null, string? token = null)
    {
        using var r = Req(method, url, body, token);
        using var res = c.Send(r);
        var text = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)res.StatusCode} {url}: {text}");
        return text;
    }

    private static byte[] RawBytes(HttpClient c, string url, string? token = null)
    {
        using var r = Req(HttpMethod.Get, url, null, token);
        using var res = c.Send(r);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)res.StatusCode} {url}");
        return res.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
    }

    private static int RawStatus(HttpClient c, HttpMethod method, string url, object? body = null, string? token = null)
    {
        using var r = Req(method, url, body, token);
        using var res = c.Send(r);
        return (int)res.StatusCode;
    }

    private static int RangeStatus(HttpClient c, string url, string range, string? token)
    {
        using var r = Req(HttpMethod.Get, url, null, token);
        r.Headers.TryAddWithoutValidation("Range", range);
        using var res = c.Send(r);
        return (int)res.StatusCode;
    }

    private static ScanProgressDto WaitScan(HttpClient c, string baseUrl, string id, string token)
    {
        for (var i = 0; i < 120; i++)
        {
            var s = Get<ScanProgressDto>(c, baseUrl + "/api/v1/scans/" + id, token);
            if (s.Completed) return s;
            Thread.Sleep(100);
        }
        throw new TimeoutException("Scan did not complete");
    }

    private static ArtworkJobDto WaitJob(HttpClient c, string baseUrl, string id, string token)
    {
        for (var i = 0; i < 200; i++)
        {
            var j = Get<ArtworkJobDto>(c, baseUrl + "/api/v1/artwork/jobs/" + id, token);
            if (j.Completed) return j;
            Thread.Sleep(100);
        }
        throw new TimeoutException("Artwork job did not complete");
    }
}
