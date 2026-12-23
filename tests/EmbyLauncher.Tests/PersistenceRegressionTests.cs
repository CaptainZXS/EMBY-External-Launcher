using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using Emby.ApiClient.Model;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Remote;
using EmbyLauncher.Core.Services;

internal static class PersistenceRegressionTests
{
    private static Action<string, bool, string?> _report = (_, _, _) => { };

    private static void Check(string name, bool condition, string? detail = null) =>
        _report(name, condition, detail);

    public static void Run(Action<string, bool, string?> check)
    {
        _report = check;
        var root = Path.Combine(Path.GetTempPath(), "emby-launcher-tests", "persistence-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            RunStorageResolver(check, Path.Combine(root, "storage"));
            RunLegacyMigration(check, Path.Combine(root, "legacy"));
            RunSettingsMigrationAndSecurity(check, Path.Combine(root, "settings-migration"));
            RunSaveFailureAndBackupSafety(check, Path.Combine(root, "settings-safety"));
            RunRetentionAndScopes(check, Path.Combine(root, "accounts"));
            RunPlaybackQueue(check, Path.Combine(root, "playback-queue"));
            RunPlaybackFailureRetry(check, Path.Combine(root, "playback-failure"));
            RunLogSecurityAndRotation(check, Path.Combine(root, "logs"));
            RunRemoteSecurityDefaults(check, Path.Combine(root, "remote"));
            RunWindowAndCacheMaintenance(check, Path.Combine(root, "misc"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    private static StorageLocation Structured(string root) => new()
    {
        RootDirectory = Path.GetFullPath(root),
        Mode = StorageMode.Portable,
        LegacyFlatLayout = false
    };

    private static void RunStorageResolver(Action<string, bool, string?> check, string root)
    {
        Directory.CreateDirectory(root);
        var project = Path.Combine(root, "project");
        var devBase = Path.Combine(project, "artifacts", "debug");
        Directory.CreateDirectory(devBase);
        File.WriteAllText(Path.Combine(project, "EmbyExternalLauncher.slnx"), "<Solution/>");
        var local = Path.Combine(root, "local");
        var dev = StorageLocationResolver.Resolve(devBase, project, local, "", persistLocator: true);
        Check("Storage resolver uses project-root data in development", 
            dev.Location.Mode == StorageMode.Development &&
            PathsEqual(dev.Location.RootDirectory, Path.Combine(project, "data")) &&
            Directory.Exists(dev.Location.ConfigDirectory) && Directory.Exists(dev.Location.CredentialsDirectory) &&
            Directory.Exists(dev.Location.ArtworkCacheDirectory) && Directory.Exists(dev.Location.DatabaseDirectory),
            dev.Location.RootDirectory);

        var portableBase = Path.Combine(root, "portable-install");
        Directory.CreateDirectory(portableBase);
        var locator = Path.Combine(root, "portable-locator.json");
        var portable = StorageLocationResolver.Resolve(portableBase, Path.Combine(root, "not-under"), local,
            "", persistLocator: true, explicitLocatorPath: locator);
        Check("Storage resolver uses installation data directory for writable portable installs",
            portable.Location.Mode == StorageMode.Portable &&
            PathsEqual(portable.Location.RootDirectory, Path.Combine(portableBase, "data")),
            portable.Location.RootDirectory);

        var protectedBase = Path.Combine(root, "protected-install");
        Directory.CreateDirectory(protectedBase);
        File.WriteAllText(Path.Combine(protectedBase, "data"), "not a directory");
        var protLocal = Path.Combine(root, "protected-local");
        var protectedLocator = Path.Combine(root, "protected-locator.json");
        var fallback = StorageLocationResolver.Resolve(protectedBase, Path.Combine(root, "not-under"), protLocal,
            "", persistLocator: true, explicitLocatorPath: protectedLocator);
        Check("Protected install directories fall back to LocalAppData data",
            fallback.Location.Mode == StorageMode.Installed &&
            PathsEqual(fallback.Location.RootDirectory, Path.Combine(protLocal, "data")) &&
            !string.IsNullOrWhiteSpace(fallback.FallbackReason) && File.Exists(protectedLocator),
            fallback.Location.RootDirectory + " / " + fallback.FallbackReason);
        var secondFallback = StorageLocationResolver.Resolve(protectedBase, Path.Combine(root, "not-under"), protLocal,
            "", persistLocator: true, explicitLocatorPath: protectedLocator);
        Check("Storage resolver persists and reuses the selected fallback location",
            secondFallback.UsedPersistedLocator &&
            PathsEqual(secondFallback.Location.RootDirectory, fallback.Location.RootDirectory),
            secondFallback.Location.RootDirectory);

        var overridePath = Path.Combine(root, "override-data");
        var overridden = StorageLocationResolver.Resolve(devBase, project, local, overridePath, persistLocator: true,
            explicitLocatorPath: Path.Combine(root, "override-locator.json"));
        Check("Explicit data-directory override wins for isolated testing",
            overridden.Location.Mode == StorageMode.Portable &&
            PathsEqual(overridden.Location.RootDirectory, overridePath) &&
            !File.Exists(Path.Combine(root, "override-locator.json")),
            overridden.Location.RootDirectory);
    }

    private static void RunLegacyMigration(Action<string, bool, string?> check, string root)
    {
        Directory.CreateDirectory(root);
        var legacyRoaming = Path.Combine(root, "roaming");
        Directory.CreateDirectory(legacyRoaming);
        File.WriteAllText(Path.Combine(legacyRoaming, "settings.json"), "{\"Version\":\"2\",\"Profiles\":[]}");
        File.WriteAllText(Path.Combine(legacyRoaming, "settings.json.bak"), "{\"Version\":\"2\",\"Profiles\":[]}");
        File.WriteAllBytes(Path.Combine(legacyRoaming, "secrets.dat"), new byte[] { 1, 2, 3, 4 });
        File.WriteAllText(Path.Combine(legacyRoaming, "remote_sessions.json"), "{}");
        var legacyLocal = Path.Combine(root, "local", "Emby External Launcher");
        Directory.CreateDirectory(Path.Combine(legacyLocal, "ImageCache"));
        File.WriteAllBytes(Path.Combine(legacyLocal, "ImageCache", "old.jpg"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });

        var target = Structured(Path.Combine(root, "data"));
        target.EnsureDirectories();
        var logger = new AppLogger(target.LogsDirectory);
        var result = LegacyStorageMigrator.MigrateIfNeeded(target, logger, legacyRoaming, legacyLocal);
        Check("Legacy roaming settings, backups, secrets and sessions migrate into structured data",
            result.MigratedAnything &&
            File.Exists(target.SettingsFilePath) && File.Exists(target.SettingsBackupPath) &&
            File.Exists(target.SecretsFilePath) && File.Exists(target.RemoteSessionsFilePath) &&
            File.ReadAllBytes(target.SecretsFilePath).SequenceEqual(new byte[] { 1, 2, 3, 4 }) &&
            File.Exists(Path.Combine(legacyRoaming, "settings.json")),
            string.Join(",", result.MigratedFiles));
    }

    private static void RunSettingsMigrationAndSecurity(Action<string, bool, string?> check, string root)
    {
        var loc = Structured(Path.Combine(root, "data"));
        loc.EnsureDirectories();
        var logger = new AppLogger(loc.LogsDirectory);
        var v1 = """
            {
              "Version": "1",
              "Players": { "VlcHttpPassword": "legacy-vlc-secret-value", "VlcHttpPort": 8080 },
              "Remote": { "Enabled": false, "BindAddress": "0.0.0.0", "Pin": "1234" },
              "Profiles": [
                { "Id": "p1", "Name": "First", "Url": "http://127.0.0.1:8096", "DeviceId": "duplicate-device" },
                { "Id": "p2", "Name": "Second", "Url": "http://127.0.0.1:8097", "DeviceId": "duplicate-device" }
              ],
              "ActiveProfileId": "p1"
            }
            """;
        File.WriteAllText(loc.SettingsFilePath, v1, Encoding.UTF8);
        var settings = new SettingsManager(logger, loc);
        var json = File.ReadAllText(loc.SettingsFilePath);
        var secretBytes = File.ReadAllBytes(loc.SecretsFilePath);
        var secretText = Encoding.UTF8.GetString(secretBytes);
        var pin = settings.Current.Remote.Pin;
        Check("v1 configuration migrates to schema v2 without losing profiles",
            settings.Current.Version == AppSettings.CurrentSettingsSchemaVersion.ToString() &&
            settings.Current.Profiles.Count == 2 &&
            Directory.GetFiles(loc.BackupsDirectory, "settings.pre-v1-*.json").Length == 1,
            json);
        Check("Legacy plaintext launcher secrets move into DPAPI and disappear from settings.json",
            settings.Current.Players.VlcHttpPassword == "legacy-vlc-secret-value" &&
            !json.Contains("legacy-vlc-secret-value", StringComparison.Ordinal) &&
            !json.Contains("VlcHttpPassword", StringComparison.Ordinal) &&
            !json.Contains("\"Pin\"", StringComparison.Ordinal) &&
            !secretText.Contains("legacy-vlc-secret-value", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(pin) && pin != "1234" && !json.Contains(pin, StringComparison.Ordinal) &&
            !secretText.Contains(pin, StringComparison.Ordinal),
            "settings/secret redaction");
        Check("Legacy remote defaults migrate to loopback and unique profile DeviceIds",
            settings.Current.Remote.BindAddress == "127.0.0.1" &&
            !settings.Current.Remote.LanAccessEnabled && settings.Current.Remote.UseTls &&
            settings.Current.Profiles[0].DeviceId != settings.Current.Profiles[1].DeviceId,
            $"{settings.Current.Remote.BindAddress}, {settings.Current.Profiles[0].DeviceId}, {settings.Current.Profiles[1].DeviceId}");

        var reloaded = new SettingsManager(logger, loc);
        Check("Encrypted launcher secrets restore after restart",
            reloaded.Current.Players.VlcHttpPassword == "legacy-vlc-secret-value" &&
            reloaded.Current.Remote.Pin == pin,
            reloaded.CredentialProtectionStatus);

        // Corrupt secret store: report safely and never overwrite it with empty data.
        File.WriteAllBytes(loc.SecretsFilePath, Encoding.UTF8.GetBytes("this is not a DPAPI credential file"));
        var corruptBytes = File.ReadAllBytes(loc.SecretsFilePath);
        var corruptSettings = new SettingsManager(logger, loc);
        corruptSettings.Current.General.ConfirmBeforeExit = true;
        var saveWhileCorrupt = corruptSettings.Save();
        Check("Unreadable credentials are reported and the encrypted file is preserved",
            corruptSettings.SecretsLoadFailed &&
            corruptSettings.CredentialProtectionStatus.StartsWith("Unavailable", StringComparison.Ordinal) &&
            corruptSettings.LoadCredentials("p1").AccessToken is null &&
            File.ReadAllBytes(loc.SecretsFilePath).SequenceEqual(corruptBytes) &&
            saveWhileCorrupt.Success,
            corruptSettings.CredentialProtectionStatus);
    }

    private static void RunSaveFailureAndBackupSafety(Action<string, bool, string?> check, string root)
    {
        var loc = Structured(Path.Combine(root, "backup"));
        loc.EnsureDirectories();
        var logger = new AppLogger(loc.LogsDirectory);
        var settings = new SettingsManager(logger, loc);
        settings.AddOrUpdateProfile(new ServerProfile { Name = "First", Url = "http://127.0.0.1:8096" });
        settings.AddOrUpdateProfile(new ServerProfile { Name = "Second", Url = "http://127.0.0.1:8097" });
        Check("Valid settings save creates a known-good backup",
            File.Exists(loc.SettingsBackupPath) && File.ReadAllText(loc.SettingsBackupPath).Contains("First", StringComparison.Ordinal),
            loc.SettingsBackupPath);

        // Failed write must return failure and leave the previous file intact.
        settings.Current.General.ConfirmBeforeExit = false;
        using (var lockHandle = new FileStream(loc.SettingsFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            settings.Current.General.ConfirmBeforeExit = true;
            var failed = settings.Save();
            var stillOriginal = !new SettingsManager(logger, loc).Current.General.ConfirmBeforeExit;
            Check("Failed settings write returns failure and preserves the previous primary",
                !failed.Success && !string.IsNullOrWhiteSpace(failed.Error) && stillOriginal,
                failed.Error);
        }
        var retry = settings.Save();
        Check("Settings save succeeds again after the lock is released", retry.Success, retry.Error);

        // Corrupt primary then save: never promote invalid bytes over the good backup.
        var goodBackup = File.ReadAllBytes(loc.SettingsBackupPath);
        File.WriteAllText(loc.SettingsFilePath, "{ this is not valid JSON !!");
        var recovered = new SettingsManager(logger, loc);
        recovered.Current.General.ConfirmBeforeExit = true;
        var savedAfterRecovery = recovered.Save();
        var backupReadable = false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(loc.SettingsBackupPath));
            backupReadable = true;
        }
        catch { /* reported below */ }
        Check("Corrupt primary is preserved and never overwrites a valid backup",
            !recovered.SettingsLoadFailed && recovered.Current.Profiles.Any(p => p.Name == "First") &&
            Directory.GetFiles(loc.ConfigDirectory, "settings.json.corrupt-*").Length >= 1 &&
            savedAfterRecovery.Success && backupReadable &&
            File.ReadAllText(loc.SettingsBackupPath).Contains("First", StringComparison.Ordinal),
            savedAfterRecovery.Error);

        // Corrupt both primary and backup: refuse to overwrite anything.
        var both = Structured(Path.Combine(root, "both-corrupt"));
        both.EnsureDirectories();
        var bothLogger = new AppLogger(both.LogsDirectory);
        File.WriteAllText(both.SettingsFilePath, "{ invalid primary");
        File.WriteAllText(both.SettingsBackupPath, "{ invalid backup");
        var bothPrimary = File.ReadAllBytes(both.SettingsFilePath);
        var bothManager = new SettingsManager(bothLogger, both);
        var bothSave = bothManager.Save();
        Check("Unrecoverable configuration blocks writes instead of starting empty over it",
            bothManager.SettingsLoadFailed && !bothSave.Success &&
            File.ReadAllBytes(both.SettingsFilePath).SequenceEqual(bothPrimary),
            bothSave.Error);

        // Missing primary recovers from backup.
        var missing = Structured(Path.Combine(root, "missing"));
        missing.EnsureDirectories();
        var missingLogger = new AppLogger(missing.LogsDirectory);
        var missingSeed = new SettingsManager(missingLogger, missing);
        missingSeed.AddOrUpdateProfile(new ServerProfile { Name = "Recovered", Url = "http://127.0.0.1:8096" });
        missingSeed.AddOrUpdateProfile(new ServerProfile { Name = "Second", Url = "http://127.0.0.1:8097" });
        missingSeed.Current.General.ConfirmBeforeExit = true;
        missingSeed.Save();
        missingSeed.AddOrUpdateProfile(new ServerProfile { Name = "Third", Url = "http://127.0.0.1:8098" });
        File.Delete(missing.SettingsFilePath);
        var missingReloaded = new SettingsManager(missingLogger, missing);
        Check("Missing primary configuration recovers from the newest valid backup",
            !missingReloaded.SettingsLoadFailed && missingReloaded.Current.Profiles.Any(p => p.Name == "Second"),
            string.Join(",", missingReloaded.Current.Profiles.Select(p => p.Name)));

        // Unsupported newer schema is preserved and blocks overwrite.
        var unsupported = Structured(Path.Combine(root, "unsupported"));
        unsupported.EnsureDirectories();
        var unsupportedLogger = new AppLogger(unsupported.LogsDirectory);
        var unsupportedJson = "{\"Version\":\"999\",\"Profiles\":[]}";
        File.WriteAllText(unsupported.SettingsFilePath, unsupportedJson);
        var unsupportedManager = new SettingsManager(unsupportedLogger, unsupported);
        var unsupportedSave = unsupportedManager.Save();
        Check("Unsupported future configuration is preserved and not overwritten",
            unsupportedManager.SettingsLoadFailed && unsupportedManager.UnsupportedSchemaDetected &&
            !unsupportedSave.Success &&
            File.ReadAllText(unsupported.SettingsFilePath) == unsupportedJson &&
            Directory.GetFiles(unsupported.ConfigDirectory, "settings.json.unsupported-*").Length == 1,
            unsupportedSave.Error);
    }

    private static void RunRetentionAndScopes(Action<string, bool, string?> check, string root)
    {
        var loc = Structured(Path.Combine(root, "data"));
        loc.EnsureDirectories();
        var logger = new AppLogger(loc.LogsDirectory);
        var settings = new SettingsManager(logger, loc);
        var profile = new ServerProfile { Name = "Account", Url = "http://127.0.0.1:8096", RememberCredentials = true };
        settings.AddOrUpdateProfile(profile);
        settings.SaveCredentials(new CredentialBundle { ProfileId = profile.Id, AccessToken = "token-secret-1" });
        Check("Remembered credentials persist via DPAPI",
            settings.LoadCredentials(profile.Id).AccessToken == "token-secret-1");

        profile.RememberCredentials = false;
        settings.Save();
        Check("Disabling profile remember removes its stored credential",
            settings.LoadCredentials(profile.Id).AccessToken is null);

        settings.SaveCredentials(new CredentialBundle { ProfileId = profile.Id, AccessToken = "must-not-save" });
        Check("Credential save is ignored for a remember-off profile",
            settings.LoadCredentials(profile.Id).AccessToken is null);

        var connect = new EmbyConnectSession
        {
            ConnectUserId = "connect-user",
            ConnectAccessToken = "connect-secret-token",
            UserName = "connect-name"
        };
        settings.SaveConnectSession(connect);
        Check("Emby Connect session is stored when global remember is enabled",
            settings.LoadConnectSession()?.ConnectAccessToken == "connect-secret-token");
        settings.Current.RememberCredentials = false;
        settings.Save();
        Check("Disabling global remember clears profile and Connect secrets",
            settings.LoadConnectSession() is null &&
            settings.LoadCredentials(profile.Id).AccessToken is null);
        settings.Current.RememberCredentials = true;
        settings.Save();

        var pA = new ServerProfile
        {
            Name = "User A", Url = "http://127.0.0.1:8096", ServerId = "server-A",
            UserId = "user-A", DeviceId = "dev-A"
        };
        var pB = new ServerProfile
        {
            Name = "User B", Url = "http://127.0.0.1:8096", ServerId = "server-B",
            UserId = "user-B", DeviceId = "dev-B"
        };
        settings.Current.Profiles.Clear();
        settings.Current.Profiles.Add(pA);
        settings.Current.Profiles.Add(pB);
        settings.Current.ActiveProfileId = pA.Id;
        settings.Current.LastActiveUserScopeKey = null;
        settings.Current.LastActiveServerScopeKey = null;
        settings.Current.UserPreferences.Clear();
        settings.Current.ServerPreferences.Clear();
        settings.Save();

        settings.ActivatePreferenceScope(pA, "server-A", "user-A");
        settings.Current.HomeScreen.ShowNextUp = false;
        settings.Current.Playback.DefaultVolume = 0.42f;
        settings.Current.Subtitles.FontSize = 30;
        settings.Current.PathMappings.Add(new PathMapping { ServerPrefix = "/A", ClientPrefix = "A:\\" });
        var saveA = settings.Save();
        settings.ActivatePreferenceScope(pB, "server-B", "user-B");
        var bIsolated = settings.Current.HomeScreen.ShowNextUp &&
                        Math.Abs(settings.Current.Playback.DefaultVolume - 0.8f) < 0.001f &&
                        settings.Current.Subtitles.FontSize == 18 &&
                        settings.Current.PathMappings.Count == 0;
        settings.Current.Playback.DefaultVolume = 0.25f;
        settings.Current.HomeScreen.ShowNextUp = true;
        settings.Save();
        settings.ActivatePreferenceScope(pA, "server-A", "user-A");
        Check("Per-user and per-server preferences stay isolated across account switches",
            saveA.Success && bIsolated &&
            !settings.Current.HomeScreen.ShowNextUp &&
            Math.Abs(settings.Current.Playback.DefaultVolume - 0.42f) < 0.001f &&
            settings.Current.Subtitles.FontSize == 30 &&
            settings.Current.PathMappings.Count == 1 && settings.Current.PathMappings[0].ServerPrefix == "/A",
            $"B-isolated={bIsolated}, A-nextup={settings.Current.HomeScreen.ShowNextUp}, A-vol={settings.Current.Playback.DefaultVolume}");

        var reloaded = new SettingsManager(logger, loc);
        var restoredA = !reloaded.Current.HomeScreen.ShowNextUp &&
                        Math.Abs(reloaded.Current.Playback.DefaultVolume - 0.42f) < 0.001f;
        reloaded.ActivatePreferenceScope(pB, "server-B", "user-B");
        Check("Scoped preferences and last active scope restore after restart",
            restoredA && Math.Abs(reloaded.Current.Playback.DefaultVolume - 0.25f) < 0.001f &&
            reloaded.Current.HomeScreen.ShowNextUp,
            $"A={restoredA}, B-vol={reloaded.Current.Playback.DefaultVolume}");
    }

    private static void RunPlaybackQueue(Action<string, bool, string?> check, string root)
    {
        var loc = Structured(Path.Combine(root, "data"));
        loc.EnsureDirectories();
        var logger = new AppLogger(loc.LogsDirectory);
        var settings = new SettingsManager(logger, loc);
        var db = settings.Database;
        db.EnsureInitialized();
        var queue = settings.PlaybackQueue;
        Check("Playback outbox database initializes with a schema version",
            db.IsAvailable && db.SchemaVersion == PersistenceDatabase.CurrentSchemaVersion,
            db.StatusText);

        PendingPlaybackReport Report(PlaybackReportKind kind, string session, long position, string profile = "profile-x") => new()
        {
            ProfileId = profile, ServerId = "server-x", UserId = "user-x", ItemId = "item-1",
            MediaSourceId = "source-1", PlaySessionId = session, Kind = kind, PositionTicks = position,
            RunTimeTicks = 1_000_000_000, PlayMethod = (int)Emby.ApiClient.Model.PlayMethod.DirectStream,
            CanSeek = true, VolumeLevel = 80, EventName = kind == PlaybackReportKind.Progress ? "TimeUpdate" : null
        };

        var start = queue.EnqueueAsync(Report(PlaybackReportKind.Start, "session-1", 0)).GetAwaiter().GetResult();
        var progress = queue.EnqueueAsync(Report(PlaybackReportKind.Progress, "session-1", 100)).GetAwaiter().GetResult();
        var progress2 = queue.EnqueueAsync(Report(PlaybackReportKind.Progress, "session-1", 200)).GetAwaiter().GetResult();
        var pending = queue.GetPendingAsync("profile-x").GetAwaiter().GetResult();
        Check("Progress reports upsert per session and keep deterministic start/progress order",
            start.Success && progress.Success && progress2.Success &&
            pending.Count == 2 &&
            pending[0].Kind == PlaybackReportKind.Start && pending[1].Kind == PlaybackReportKind.Progress &&
            pending[1].PositionTicks == 200,
            string.Join(",", pending.Select(p => $"{p.Kind}:{p.PositionTicks}")));

        queue.MarkSendingAsync(pending[0].Id).GetAwaiter().GetResult();
        queue.MarkRetryAsync(pending[0].Id, "simulated failure", DateTime.UtcNow.AddMinutes(5)).GetAwaiter().GetResult();
        var retry = queue.GetReport(pending[0].Id);
        var dueNow = queue.GetPendingAsync("profile-x", dueOnly: true).GetAwaiter().GetResult();
        var allPending = queue.GetPendingAsync("profile-x", dueOnly: false).GetAwaiter().GetResult();
        Check("Failed reports remain durable as RetryRequired with backoff",
            retry?.StatusValue == PlaybackReportStatus.RetryRequired && retry.AttemptCount == 1 &&
            !dueNow.Any(p => p.Id == pending[0].Id) && allPending.Any(p => p.Id == pending[0].Id),
            retry?.LastError);

        var stop = queue.EnqueueAsync(Report(PlaybackReportKind.Stop, "session-1", 300)).GetAwaiter().GetResult();
        var afterStop = queue.GetReportsForSession("profile-x", "session-1");
        var stopRow = afterStop.SingleOrDefault(r => r.Kind == PlaybackReportKind.Stop);
        Check("Stop is Pending until acknowledged and supersedes queued progress",
            stop.Success && stopRow is not null &&
            stopRow.StatusValue == PlaybackReportStatus.Pending &&
            afterStop.All(r => r.Kind != PlaybackReportKind.Progress),
            string.Join(",", afterStop.Select(r => $"{r.Kind}:{r.Status}")));

        queue.MarkSendingAsync(stopRow!.Id).GetAwaiter().GetResult();
        queue.MarkAcknowledgedAsync(stopRow.Id).GetAwaiter().GetResult();
        var acknowledged = queue.GetReport(stopRow.Id);
        Check("Report becomes Acknowledged only after the server acknowledgement step",
            acknowledged?.StatusValue == PlaybackReportStatus.Acknowledged);

        // Duplicate stop/enqueue does not create a second row, and an
        // interrupted SENDING row is retried after database reopen.
        var interrupted = queue.EnqueueAsync(Report(PlaybackReportKind.Start, "session-2", 0)).GetAwaiter().GetResult();
        var session2 = queue.GetReportsForSession("profile-x", "session-2").Single();
        queue.MarkSendingAsync(session2.Id).GetAwaiter().GetResult();
        var db2 = new PersistenceDatabase(loc.DatabaseFilePath, logger);
        db2.EnsureInitialized();
        var queue2 = new PlaybackReportQueue(db2, logger);
        var reopened = queue2.GetReportsForSession("profile-x", "session-2").Single();
        Check("Interrupted SENDING reports return to retry after restart",
            interrupted.Success && reopened.StatusValue == PlaybackReportStatus.RetryRequired,
            reopened.Status);

        var dup1 = queue2.EnqueueAsync(Report(PlaybackReportKind.Stop, "session-3", 10)).GetAwaiter().GetResult();
        var dup2 = queue2.EnqueueAsync(Report(PlaybackReportKind.Stop, "session-3", 20)).GetAwaiter().GetResult();
        var dupRows = queue2.GetReportsForSession("profile-x", "session-3");
        Check("Duplicate playback reports are deduplicated transactionally",
            dup1.Success && dup2.Success && dupRows.Count == 1 && dupRows[0].PositionTicks == 20);
    }

    private static void RunPlaybackFailureRetry(Action<string, bool, string?> check, string root)
    {
        var loc = Structured(Path.Combine(root, "data"));
        loc.EnsureDirectories();
        var logger = new AppLogger(loc.LogsDirectory);
        var settings = new SettingsManager(logger, loc);
        using var stub = new StubEmbyServer();
        using var api = new EmbyApiClient(stub.Url, "failure-test-device", logger, 5);
        var auth = api.AuthenticateApiKeyAsync(StubEmbyServer.ValidApiKey, StubEmbyServer.UserId)
            .GetAwaiter().GetResult();
        Check("Playback failure test client authenticates", auth.Success, auth.Error);

        stub.FailPlaybackReports = true;
        using var session = new PlaybackSessionManager(api, logger, settings);
        var item = new BaseItemDto { Id = "item-1", Name = "Flaky Network Movie" };
        var source = new PlaybackSource
        {
            ItemId = "item-1", MediaSourceId = "source-1", PlaySessionId = "flaky-session-1",
            Method = PlayMethod.DirectStream, RunTimeTicks = 60_000_000_000
        };
        session.StartAsync(item, source, 0, null, CancellationToken.None, 80, false).GetAwaiter().GetResult();
        session.PushStatusAsync(new PlaybackStatusSnapshot
        {
            State = PlaybackStateKind.Paused, PositionTicks = 600_000_000,
            DurationTicks = 60_000_000_000, VolumeLevel = 80, CanSeek = true
        }).GetAwaiter().GetResult();
        session.StopAsync(1_234_000_000, false).GetAwaiter().GetResult();
        var acknowledgedBeforeRecovery = session.StopReportAcknowledged;
        var stopRequestsBeforeRecovery = stub.Requests.Count(r => r.Path == "/Sessions/Playing/Stopped");
        var pendingBeforeRecovery = settings.PlaybackQueue.GetReportsForSession("", "flaky-session-1");
        var stopPendingBeforeRecovery = pendingBeforeRecovery.Any(r =>
            r.Kind == PlaybackReportKind.Stop && r.StatusValue != PlaybackReportStatus.Acknowledged);
        Check("Failed playback stop is not marked acknowledged and remains in the durable queue",
            !acknowledgedBeforeRecovery && stopRequestsBeforeRecovery == 0 && stopPendingBeforeRecovery,
            string.Join(",", pendingBeforeRecovery.Select(r => $"{r.Kind}:{r.Status}")));

        stub.FailPlaybackReports = false;
        var flushed = session.FlushPendingReportsAsync(dueOnly: false).GetAwaiter().GetResult();
        var pendingAfterRecovery = settings.PlaybackQueue.GetReportsForSession("", "flaky-session-1");
        var stoppedRequest = stub.Requests.FirstOrDefault(r => r.Path == "/Sessions/Playing/Stopped");
        Check("Retry delivers queued start and stop reports without duplicate stop and acknowledges only on success",
            flushed && session.StopReportAcknowledged &&
            pendingAfterRecovery.All(r => r.StatusValue == PlaybackReportStatus.Acknowledged) &&
            stub.Requests.Count(r => r.Path == "/Sessions/Playing/Stopped") == 1 &&
            stoppedRequest.Body.Contains("1234000000", StringComparison.Ordinal),
            string.Join(",", pendingAfterRecovery.Select(r => $"{r.Kind}:{r.Status}")));
    }

    private static void RunLogSecurityAndRotation(Action<string, bool, string?> check, string root)
    {
        var sample = "Authorization: Bearer supersecrettoken12345\n" +
                     "X-Pairing-Pin: 87654321\n" +
                     "GET /x?api_key=ABCDEF1234567890&foo=bar\n" +
                     "{\"AccessToken\":\"json-secret\",\"Password\":\"pw-secret\",\"RemotePin\":\"pin-secret\"}\n" +
                     "token=\"emby-secret-token\" api_key=url-secret-pw";
        var redacted = AppLogger.Redact(sample);
        Check("Structured log redaction removes headers, tokens, query secrets and JSON secret fields",
            !redacted.Contains("supersecrettoken12345", StringComparison.Ordinal) &&
            !redacted.Contains("emby-secret-token", StringComparison.Ordinal) &&
            !redacted.Contains("ABCDEF1234567890", StringComparison.Ordinal) &&
            !redacted.Contains("87654321", StringComparison.Ordinal) &&
            !redacted.Contains("json-secret", StringComparison.Ordinal) &&
            !redacted.Contains("pw-secret", StringComparison.Ordinal) &&
            !redacted.Contains("pin-secret", StringComparison.Ordinal) &&
            !redacted.Contains("url-secret-pw", StringComparison.Ordinal) &&
            redacted.Contains("foo=bar", StringComparison.Ordinal),
            redacted);

        var logger = new AppLogger(root, maxLogBytes: 64 * 1024, retainedLogFiles: 2);
        logger.Info("Test", sample);
        var logText = File.ReadAllText(logger.LogPath);
        Check("No secrets are written to the persisted log file",
            !logText.Contains("supersecrettoken12345", StringComparison.Ordinal) &&
            !logText.Contains("ABCDEF1234567890", StringComparison.Ordinal) &&
            !logText.Contains("pw-secret", StringComparison.Ordinal) &&
            logText.Contains("<redacted>", StringComparison.Ordinal));

        for (var i = 0; i < 400; i++)
            logger.Info("Rotation", "entry " + i + " " + new string('x', 220));
        var files = Directory.GetFiles(root, "launcher.log*");
        Check("Log rotation enforces file-size and retained-file limits",
            files.Length is >= 2 and <= 3 &&
            files.Any(f => f.EndsWith(".1", StringComparison.Ordinal)) &&
            new FileInfo(logger.LogPath).Length <= 72 * 1024,
            string.Join(", ", files.Select(Path.GetFileName)));
    }

    private static void RunRemoteSecurityDefaults(Action<string, bool, string?> check, string root)
    {
        var defaults = new RemoteSettings();
        Check("Remote defaults use loopback, TLS, no LAN opt-in and no shipped PIN",
            defaults.BindAddress == "127.0.0.1" && !defaults.LanAccessEnabled &&
            defaults.UseTls && string.IsNullOrEmpty(defaults.Pin),
            $"{defaults.BindAddress}/{defaults.UseTls}/{defaults.Pin}");

        Directory.CreateDirectory(root);
        var loc = Structured(Path.Combine(root, "data"));
        loc.EnsureDirectories();
        var logger = new AppLogger(loc.LogsDirectory);
        var settings = new SettingsManager(logger, loc);
        using var connection = new ConnectionManager(settings, logger);
        var sessions = new RemoteSessionStore(loc.RemoteSessionsFilePath, logger);
        var auth = new RemoteAuthService(connection, settings, logger);
        var playback = new TestRemotePlaybackController();
        var insecure = new EmbyRemoteServer(new RemoteServerOptions
        {
            BindAddress = "0.0.0.0", Port = 0, Pin = "87654321", UseTls = false,
            AllowInsecureLan = false, DiscoveryEnabled = false
        }, auth, playback, sessions, logger);
        var insecureStarted = insecure.StartAsync().GetAwaiter().GetResult();
        Check("Remote server refuses insecure all-interface LAN startup",
            !insecureStarted && !insecure.IsRunning &&
            (insecure.LastError ?? string.Empty).Contains("TLS", StringComparison.OrdinalIgnoreCase),
            insecure.LastError);
        insecure.Dispose();

        var cert = RemoteTlsCertificateStore.GetOrCreate(loc.CredentialsDirectory, logger);
        var tls = new EmbyRemoteServer(new RemoteServerOptions
        {
            BindAddress = "127.0.0.1", Port = 0, Pin = "87654321", UseTls = true,
            TlsCertificate = cert, AllowLegacyPinAuth = false, DiscoveryEnabled = false
        }, auth, playback, sessions, logger);
        var tlsStarted = tls.StartAsync().GetAwaiter().GetResult();
        var healthOk = false;
        var healthError = string.Empty;
        if (tlsStarted)
        {
            try
            {
                using var handler = new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (_, _, _, _) => true
                };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
                var response = client.GetAsync($"https://127.0.0.1:{tls.Port}/api/health")
                    .GetAwaiter().GetResult();
                var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                healthOk = response.IsSuccessStatusCode && body.Contains("\"ok\":true", StringComparison.Ordinal);
                healthError = $"status={response.StatusCode} body={body}";
            }
            catch (Exception ex)
            {
                healthError = ex.ToString();
                logger.Debug("Test", "TLS health request failed: " + ex.Message);
            }
        }
        var tlsLog = string.Join(" | ", logger.Entries.Where(e => e.Category == "Remote").Take(5).Select(e => e.Message));
        Check("Remote TLS listener serves HTTPS when a protected certificate is configured",
            tlsStarted && tls.IsTlsActive && healthOk,
            (tls.LastError ?? tls.StatusMessage) + " | " + healthError + " | " + tlsLog);
        tls.StopAsync().GetAwaiter().GetResult();
        tls.Dispose();

        settings.Current.Remote.Pin = "runtime-pin-value";
        var save = settings.Save();
        var json = File.ReadAllText(loc.SettingsFilePath);
        Check("Remote PIN is never serialized into settings.json",
            save.Success && !json.Contains("runtime-pin-value", StringComparison.Ordinal) &&
            !json.Contains("\"Pin\"", StringComparison.Ordinal));
    }

    private static void RunWindowAndCacheMaintenance(Action<string, bool, string?> check, string root)
    {
        var loc = Structured(Path.Combine(root, "data"));
        loc.EnsureDirectories();
        var logger = new AppLogger(loc.LogsDirectory);
        var settings = new SettingsManager(logger, loc);
        var window = settings.Current.Window;
        window.IsMaximized = false;
        window.Left = 120;
        window.Top = 80;
        window.Width = 1400;
        window.Height = 900;
        settings.Current.General.Theme = ThemeMode.Light;
        var save = settings.Save();
        var reloaded = new SettingsManager(logger, loc);
        Check("Window layout and personalization persist across restart",
            save.Success && !reloaded.Current.Window.IsMaximized &&
            reloaded.Current.Window.Left == 120 && reloaded.Current.Window.Top == 80 &&
            reloaded.Current.Window.Width == 1400 && reloaded.Current.Window.Height == 900 &&
            reloaded.Current.General.Theme == ThemeMode.Light);

        var cacheRoot = loc.ArtworkCacheDirectory;
        var scopeA = ImageCacheMaintenance.ScopeFolder(cacheRoot, "server-A|user-A");
        var scopeB = ImageCacheMaintenance.ScopeFolder(cacheRoot, "server-B|user-B");
        Directory.CreateDirectory(scopeA);
        Directory.CreateDirectory(scopeB);
        File.WriteAllBytes(Path.Combine(scopeA, "a.jpg"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
        File.WriteAllBytes(Path.Combine(scopeB, "b.jpg"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
        var separated = !string.Equals(scopeA, scopeB, StringComparison.OrdinalIgnoreCase);
        ImageCacheMaintenance.Clear(loc.CacheDirectory, logger);
        Check("Artwork cache scopes are account-specific and support account-switch cleanup",
            separated && Directory.Exists(scopeA) == false && Directory.Exists(scopeB) == false);
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
}
