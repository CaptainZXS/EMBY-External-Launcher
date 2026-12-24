using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Owns local settings, profiles, DPAPI credentials and the playback outbox.
/// Settings JSON contains no secrets; sensitive values are loaded into runtime
/// properties from the encrypted credential store and are never serialized.
/// </summary>
public sealed class SettingsManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    private const string ConnectSessionKey = "__embyconnect__";
    private const string AppSecretsKey = "__app__";

    private readonly StorageLocation _storage;
    private readonly string _settingsPath;
    private readonly string _settingsBackupPath;
    private readonly string _settingsSecondBackupPath;
    private readonly string _secretsPath;
    private readonly AppLogger _logger;
    private readonly CredentialProtectionService _protection = new();
    private readonly PersistenceStateStore _stateStore;
    private readonly PersistenceDatabase _database;
    private readonly PlaybackReportQueue _playbackQueue;
    private readonly object _secretsLock = new();
    private readonly object _settingsLock = new();
    private readonly object _stateLock = new();

    private Dictionary<string, CredentialBundle>? _secretCache;
    private bool _secretsLoadAttempted;
    private bool _secretsReadFailed;
    private bool _settingsLoadFailed;
    private bool _unsupportedSchema;
    private string? _secretsLoadError;
    private PersistenceState _state = new();
    private string? _activeUserScopeKey;
    private string? _activeServerScopeKey;

    public AppSettings Current { get; private set; } = new();
    public StorageLocation Storage => _storage;
    public string DataDirectory => _storage.RootDirectory;
    public string SettingsFilePath => _settingsPath;
    public string SecretsFilePath => _secretsPath;
    public string RemoteSessionsPath => _storage.RemoteSessionsFilePath;
    public string BackupsDirectory => _storage.BackupsDirectory;
    public string CredentialsDirectory => _storage.CredentialsDirectory;
    public string RecoveryDirectory => _storage.RecoveryDirectory;
    public string CacheDirectory => _storage.CacheDirectory;
    public string LogsDirectory => _storage.LogsDirectory;
    public string DatabaseFilePath => _storage.DatabaseFilePath;
    public PersistenceDatabase Database => _database;
    public PlaybackReportQueue PlaybackQueue => _playbackQueue;
    public int SettingsSchemaVersion => AppSettings.CurrentSettingsSchemaVersion;
    public string StorageMode => _storage.Mode.ToString();
    public string StorageLayout => _storage.LegacyFlatLayout ? "Legacy flat (test/explicit folder)" : "Structured data v2";
    public bool SettingsLoadFailed => _settingsLoadFailed;
    public bool UnsupportedSchemaDetected => _unsupportedSchema;
    public bool SecretsLoadFailed => _secretsReadFailed;
    public string CredentialProtectionStatus => _secretsReadFailed
        ? "Unavailable: " + (_secretsLoadError ?? "could not decrypt secrets.dat")
        : _protection.ProtectionDescription;
    public string? ActivePreferenceScopeKey => _activeUserScopeKey;

    public DateTime? LastSuccessfulSettingsSaveUtc { get { lock (_stateLock) return _state.LastSuccessfulSettingsSaveUtc; } }
    public DateTime? LastSuccessfulBackupUtc { get { lock (_stateLock) return _state.LastSuccessfulBackupUtc; } }
    public DateTime? LastSuccessfulMigrationUtc { get { lock (_stateLock) return _state.LastSuccessfulMigrationUtc; } }
    public DateTime? LastSuccessfulEmbySyncUtc { get { lock (_stateLock) return _state.LastSuccessfulEmbySyncUtc; } }

    /// <summary>Raised after settings.json has been saved successfully.</summary>
    public event EventHandler? SettingsSaved;

    public SettingsManager(AppLogger logger, string? folder = null)
        : this(logger, folder is null
            ? StorageLocationResolver.Resolve().Location
            : StorageLocation.ForExplicitLegacyFolder(folder))
    {
    }

    public SettingsManager(AppLogger logger, StorageLocation storage)
    {
        _logger = logger;
        _storage = storage;
        _storage.EnsureDirectories();
        _settingsPath = _storage.SettingsFilePath;
        _settingsBackupPath = _storage.SettingsBackupPath;
        _settingsSecondBackupPath = _storage.SettingsSecondBackupPath;
        _secretsPath = _storage.SecretsFilePath;
        _stateStore = new PersistenceStateStore(_storage.RecoveryStateFilePath);
        _database = new PersistenceDatabase(_storage.DatabaseFilePath, logger);
        _playbackQueue = new PlaybackReportQueue(_database, logger);
        _state = _stateStore.Load();
        Load();
    }

    public void Load()
    {
        lock (_settingsLock)
        {
            lock (_secretsLock)
            {
                _secretsLoadAttempted = false;
                _secretsReadFailed = false;
                _secretsLoadError = null;
                _secretCache = null;
            }
            _settingsLoadFailed = false;
            _unsupportedSchema = false;
            _activeUserScopeKey = null;
            _activeServerScopeKey = null;
            var hadPrimary = File.Exists(_settingsPath);
            AppSettings? loaded = null;
            string? loadedJson = null;
            string? primaryJson = null;
            string? primaryError = null;
            var recoveredFromBackup = false;
            var primaryUnsupported = false;

            if (hadPrimary)
            {
                try
                {
                    primaryJson = File.ReadAllText(_settingsPath);
                    if (TryParseSettings(primaryJson, out loaded, out primaryError, out primaryUnsupported))
                    {
                        loadedJson = primaryJson;
                    }
                    else
                    {
                        _settingsLoadFailed = true;
                        _unsupportedSchema = primaryUnsupported;
                        _logger.Error("Settings",
                            "Could not load settings.json (" + primaryError + "); preserving the existing file and trying backups.");
                        PreserveUnreadablePrimary(primaryUnsupported);
                    }
                }
                catch (Exception ex)
                {
                    _settingsLoadFailed = true;
                    primaryError = ex.Message;
                    _logger.Error("Settings", "Could not read settings.json; preserving the existing file and trying backups.", ex);
                    PreserveUnreadablePrimary(unsupported: false);
                }
            }

            // If no primary exists, or the primary was invalid, try backups.
            if (loaded is null)
            {
                foreach (var backupPath in new[] { _settingsBackupPath, _settingsSecondBackupPath })
                {
                    if (!File.Exists(backupPath)) continue;
                    try
                    {
                        var backupJson = File.ReadAllText(backupPath);
                        if (TryParseSettings(backupJson, out var restored, out var backupError, out var backupUnsupported))
                        {
                            loaded = restored;
                            loadedJson = backupJson;
                            recoveredFromBackup = true;
                            _settingsLoadFailed = false;
                            _unsupportedSchema = false;
                            _logger.Warning("Settings", "Recovered settings from " + backupPath);
                            break;
                        }
                        _logger.Error("Settings", $"Could not read backup '{Path.GetFileName(backupPath)}': {backupError}");
                    }
                    catch (Exception backupEx)
                    {
                        _logger.Error("Settings", $"Could not read backup '{Path.GetFileName(backupPath)}'.", backupEx);
                    }
                }
            }

            Current = loaded ?? new AppSettings();
            var layoutMigrated = EnsureValidStructure(Current);
            _activeUserScopeKey = Current.LastActiveUserScopeKey;
            _activeServerScopeKey = Current.LastActiveServerScopeKey;

            var primaryVersion = TryGetSchemaVersion(loadedJson);
            var needsMigration = Current.Version != AppSettings.CurrentSettingsSchemaVersion.ToString();
            var hadLegacySecrets = TryExtractLegacySecrets(loadedJson, out var legacyVlcPassword, out _);
            if (!hadLegacySecrets) legacyVlcPassword = string.Empty;

            if (needsMigration && loaded is not null && !_settingsLoadFailed)
            {
                if (!recoveredFromBackup && !string.IsNullOrWhiteSpace(loadedJson))
                    PersistPreMigrationBackup(loadedJson, primaryVersion);
                else if (!string.IsNullOrWhiteSpace(primaryJson) && !_settingsLoadFailed)
                    PersistPreMigrationBackup(primaryJson, TryGetSchemaVersion(primaryJson));
                var migrationMessage = MigrateSettingsToCurrent(Current, legacyVlcPassword);
                _logger.Info("Settings", migrationMessage);
                RecordMigration(DateTime.UtcNow, migrationMessage);
            }
            else
            {
                // Always normalize structural defaults even for current files.
                NormalizeProfiles(Current);
            }

            // Load encrypted secrets and move any legacy plaintext launcher
            // values into DPAPI. On decryption failure the encrypted store is
            // preserved and never overwritten.
            bool secretMigrationChanged = false;
            lock (_secretsLock)
            {
                EnsureSecretsLoadedLocked();
                if (!_secretsReadFailed)
                {
                    SwampOrphanedSecretsLocked();
                    secretMigrationChanged = MigrateAppSecretsLocked(legacyVlcPassword);
                    // Honor retention choices stored on disk: profiles with
                    // remember=false and all profiles when global remember is
                    // off must not keep old DPAPI credential records.
                    var secrets = LoadAllSecretsLocked();
                    if (!Current.RememberCredentials)
                    {
                        foreach (var key in secrets.Keys.ToList())
                        {
                            if (key is AppSecretsKey or ConnectSessionKey) continue;
                            if (secrets.Remove(key)) secretMigrationChanged = true;
                        }
                        if (secrets.Remove(ConnectSessionKey)) secretMigrationChanged = true;
                    }
                    else
                    {
                        foreach (var profile in Current.Profiles.Where(p => !p.RememberCredentials))
                            if (secrets.Remove(profile.Id)) secretMigrationChanged = true;
                    }
                    var saveSecrets = SaveAllSecretsLocked();
                    if (!saveSecrets.Success)
                        RecordStorageError(saveSecrets.Error ?? "Could not save migrated credentials.");
                }
                else
                {
                    _logger.Error("Settings",
                        "Credential protection is unavailable; existing secrets.dat was preserved. " +
                        "Sign in again after resolving the Windows user/DPAPI issue.");
                }
            }

            if (Current.Profiles.Count == 0)
            {
                Current.ActiveProfileId = null;
            }
            else if (string.IsNullOrWhiteSpace(Current.ActiveProfileId) ||
                     Current.Profiles.All(p => p.Id != Current.ActiveProfileId))
            {
                Current.ActiveProfileId = Current.Profiles[0].Id;
            }

            var shouldSave = loaded is not null && !_settingsLoadFailed &&
                             (needsMigration || hadLegacySecrets || secretMigrationChanged ||
                              layoutMigrated ||
                              Current.Version != AppSettings.CurrentSettingsSchemaVersion.ToString());
            if (shouldSave)
            {
                var save = SaveCoreLocked();
                if (!save.Success)
                    _logger.Warning("Settings", "Migrated settings kept in memory but could not be written: " + save.Error);
                else if (needsMigration)
                    RecordMigration(DateTime.UtcNow, "Configuration schema migrated to v" + AppSettings.CurrentSettingsSchemaVersion);
            }
            else if (!hadPrimary && loaded is null)
            {
                // Fresh installation: leave defaults in memory. A save occurs
                // when the first profile/preference is changed or secrets are
                // generated. Make sure generated app secrets are durable.
                lock (_secretsLock)
                {
                    if (!_secretsReadFailed && (_secretCache?.ContainsKey(AppSecretsKey) ?? false))
                    {
                        var saveSecrets = SaveAllSecretsLocked();
                        if (!saveSecrets.Success) RecordStorageError(saveSecrets.Error ?? "Could not save credentials.");
                    }
                }
            }
            PersistState();
        }
    }

    public SettingsSaveResult Save()
    {
        SettingsSaveResult result;
        lock (_settingsLock)
        {
            result = SaveCoreLocked();
        }
        if (!result.Success) return result;
        try { SettingsSaved?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { _logger.Warning("Settings", $"A settings change listener failed: {ex.Message}"); }
        return result;
    }

    private SettingsSaveResult SaveCoreLocked()
    {
        if (_settingsLoadFailed)
        {
            const string message = "Settings were not loaded safely; refusing to overwrite the existing settings file.";
            _logger.Error("Settings", message);
            return new SettingsSaveResult { Success = false, Error = message, Path = _settingsPath };
        }

        try
        {
            EnsureValidStructure(Current);
            NormalizeProfiles(Current);
            Current.Version = AppSettings.CurrentSettingsSchemaVersion.ToString();

            bool secretsUpdated = false;
            lock (_secretsLock)
            {
                if (!_secretsReadFailed)
                {
                    // Enforce retention choices as a final guard on every save.
                    var secrets = LoadAllSecretsLocked();
                    if (!Current.RememberCredentials)
                    {
                        foreach (var key in secrets.Keys.ToList())
                            if (key is not AppSecretsKey) secrets.Remove(key);
                    }
                    else
                    {
                        foreach (var profile in Current.Profiles.Where(p => !p.RememberCredentials))
                            secrets.Remove(profile.Id);
                    }
                    var sync = SyncRuntimeAppSecretsLocked();
                    if (!sync.Success)
                        return new SettingsSaveResult
                        {
                            Success = false,
                            Error = sync.Error ?? "Could not save credentials.",
                            Path = _settingsPath
                        };
                    var secretsSave = SaveAllSecretsLocked();
                    if (!secretsSave.Success)
                        return new SettingsSaveResult
                        {
                            Success = false,
                            Error = secretsSave.Error ?? "Could not save credentials.",
                            Path = _settingsPath
                        };
                    secretsUpdated = true;
                }
            }

            var json = JsonSerializer.Serialize(Current, JsonOptions);
            var bytes = Encoding.UTF8.GetBytes(json);
            if (!TryParseSettings(json, out _, out var validationError, out _))
                throw new InvalidDataException("Serialized settings failed validation: " + validationError);

            var backupUpdated = false;
            if (File.Exists(_settingsPath))
            {
                try
                {
                    var existingBytes = File.ReadAllBytes(_settingsPath);
                    var existingText = Encoding.UTF8.GetString(existingBytes);
                    if (TryParseSettings(existingText, out _, out var existingError, out _))
                    {
                        RotateBackupsLocked(existingBytes);
                        backupUpdated = true;
                        RecordBackup(DateTime.UtcNow);
                    }
                    else
                    {
                        _logger.Warning("Settings",
                            "Existing settings.json was invalid and was not promoted to backup: " + existingError);
                    }
                }
                catch (Exception backupEx)
                {
                    _logger.Warning("Settings", "Could not rotate settings backup: " + backupEx.Message);
                    RecordStorageError("Could not rotate settings backup: " + backupEx.Message);
                }
            }

            WriteSettingsValidated(bytes);
            var now = DateTime.UtcNow;
            RecordSettingsSaved(now);
            PersistState();
            return new SettingsSaveResult
            {
                Success = true,
                Path = _settingsPath,
                BackupUpdated = backupUpdated,
                SecretsUpdated = secretsUpdated,
                CompletedUtc = now
            };
        }
        catch (Exception ex)
        {
            _logger.Error("Settings", "Could not write settings.json; previous valid settings were preserved.", ex);
            RecordStorageError("Could not write settings: " + ex.Message);
            PersistState();
            return new SettingsSaveResult
            {
                Success = false,
                Error = "Could not save settings: " + ex.Message,
                Path = _settingsPath
            };
        }
    }

    private void WriteSettingsValidated(byte[] bytes)
    {
        var directory = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temp = _settingsPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       64 * 1024, FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }
            // Validate the temporary file before replacing the primary.
            var tempText = File.ReadAllText(temp);
            if (!TryParseSettings(tempText, out _, out var error, out _))
                throw new InvalidDataException("Temporary settings validation failed: " + error);

            if (File.Exists(_settingsPath))
            {
                try { File.Replace(temp, _settingsPath, destinationBackupFileName: null, ignoreMetadataErrors: true); }
                catch (PlatformNotSupportedException) { File.Move(temp, _settingsPath, overwrite: true); }
                catch (IOException) { File.Move(temp, _settingsPath, overwrite: true); }
            }
            else
            {
                File.Move(temp, _settingsPath);
            }
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best effort */ }
        }
    }

    private void RotateBackupsLocked(byte[] validPrimaryBytes)
    {
        if (File.Exists(_settingsBackupPath))
        {
            try
            {
                var previousBackup = File.ReadAllBytes(_settingsBackupPath);
                var previousText = Encoding.UTF8.GetString(previousBackup);
                if (TryParseSettings(previousText, out _, out _, out _))
                    AtomicFile.WriteAllBytes(_settingsSecondBackupPath, previousBackup);
            }
            catch (Exception ex)
            {
                _logger.Warning("Settings", "Could not rotate second settings backup: " + ex.Message);
            }
        }
        AtomicFile.WriteAllBytes(_settingsBackupPath, validPrimaryBytes);
    }

    private void PersistPreMigrationBackup(string json, int? fromVersion)
    {
        try
        {
            var folder = _storage.LegacyFlatLayout ? _storage.RootDirectory : _storage.BackupsDirectory;
            Directory.CreateDirectory(folder);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var file = Path.Combine(folder, $"settings.pre-v{fromVersion ?? 1}-{stamp}.json");
            if (File.Exists(file)) file = Path.Combine(folder, $"settings.pre-v{fromVersion ?? 1}-{stamp}-{Guid.NewGuid():N}.json");
            File.WriteAllText(file, json, Encoding.UTF8);
            _logger.Info("Settings", "Saved pre-migration configuration backup at " + file);
        }
        catch (Exception ex)
        {
            _logger.Warning("Settings", "Could not save pre-migration backup: " + ex.Message);
        }
    }

    private void PreserveUnreadablePrimary(bool unsupported)
    {
        try
        {
            var prefix = unsupported ? "settings.json.unsupported-" : "settings.json.corrupt-";
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var corruptCopy = Path.Combine(Path.GetDirectoryName(_settingsPath)!, prefix + stamp);
            if (File.Exists(corruptCopy))
                corruptCopy = Path.Combine(Path.GetDirectoryName(_settingsPath)!, prefix + stamp + "-" + Guid.NewGuid().ToString("N")[..6]);
            File.Copy(_settingsPath, corruptCopy, overwrite: false);
            _logger.Warning("Settings", "Preserved unreadable configuration at " + corruptCopy);
        }
        catch (Exception copyEx)
        {
            _logger.Warning("Settings", "Could not preserve unreadable settings.json: " + copyEx.Message);
        }
    }

    private static bool TryParseSettings(string? json, out AppSettings? settings, out string? error,
        out bool unsupportedVersion)
    {
        settings = null;
        error = null;
        unsupportedVersion = false;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "configuration is empty";
            return false;
        }
        try
        {
            using (var doc = JsonDocument.Parse(json, new JsonDocumentOptions
                   {
                       AllowTrailingCommas = true,
                       CommentHandling = JsonCommentHandling.Skip
                   }))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    error = "configuration root is not an object";
                    return false;
                }
                var versionText = doc.RootElement.TryGetProperty("Version", out var versionEl) &&
                                  versionEl.ValueKind == JsonValueKind.String
                    ? versionEl.GetString()
                    : "1";
                if (!int.TryParse(versionText, out var version) || version < 0)
                {
                    error = $"unsupported configuration schema version '{versionText}'";
                    unsupportedVersion = true;
                    return false;
                }
                if (version > AppSettings.CurrentSettingsSchemaVersion)
                {
                    unsupportedVersion = true;
                    error = $"configuration schema v{version} is newer than supported v{AppSettings.CurrentSettingsSchemaVersion}";
                    return false;
                }
            }

            var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (parsed is null)
            {
                error = "configuration deserialized to null";
                return false;
            }
            settings = parsed;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static int? TryGetSchemaVersion(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var text = doc.RootElement.TryGetProperty("Version", out var el) && el.ValueKind == JsonValueKind.String
                ? el.GetString() : "1";
            return int.TryParse(text, out var version) ? version : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryExtractLegacySecrets(string? json, out string legacyVlcPassword, out string? legacyPin)
    {
        legacyVlcPassword = string.Empty;
        legacyPin = null;
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var found = false;
            if (root.TryGetProperty("Players", out var players) && players.ValueKind == JsonValueKind.Object &&
                players.TryGetProperty("VlcHttpPassword", out var vlcEl) && vlcEl.ValueKind == JsonValueKind.String)
            {
                legacyVlcPassword = vlcEl.GetString() ?? string.Empty;
                found |= !string.IsNullOrWhiteSpace(legacyVlcPassword);
            }
            if (root.TryGetProperty("Remote", out var remote) && remote.ValueKind == JsonValueKind.Object &&
                remote.TryGetProperty("Pin", out var pinEl) && pinEl.ValueKind == JsonValueKind.String)
            {
                legacyPin = pinEl.GetString();
                found |= !string.IsNullOrWhiteSpace(legacyPin);
            }
            return found;
        }
        catch
        {
            return false;
        }
    }

    private static bool EnsureValidStructure(AppSettings settings)
    {
        settings.Profiles ??= new();
        settings.PathMappings ??= new();
        settings.Players ??= new();
        settings.Performance ??= new();
        settings.General ??= new();
        settings.Display ??= new();
        settings.HomeScreen ??= new();
        settings.Playback ??= new();
        settings.Subtitles ??= new();
        settings.Notifications ??= new();
        settings.Keyboard ??= new();
        settings.Remote ??= new();
        settings.PictureInPicture ??= new();
        settings.Window ??= new();
        settings.UserPreferences = settings.UserPreferences is null
            ? new(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, UserPreferenceScope>(settings.UserPreferences, StringComparer.OrdinalIgnoreCase);
        settings.ServerPreferences = settings.ServerPreferences is null
            ? new(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, ServerPreferenceScope>(settings.ServerPreferences, StringComparer.OrdinalIgnoreCase);
        foreach (var scope in settings.UserPreferences.Values)
        {
            if (scope is null) continue;
            scope.Storage ??= new StoragePagePreferences();
            scope.Storage.ExpandedFolders ??= new List<string>();
            scope.Library ??= new LibraryBrowsingPreferences();
        }
        settings.General.Language = string.Equals(settings.General.Language, "English", StringComparison.OrdinalIgnoreCase)
            ? "en-US" : settings.General.Language;
        settings.HomeScreen.SectionOrder ??= new();
        settings.HomeScreen.HiddenLibraryIds ??= new();
        settings.Remote.KeyBindings = settings.Remote.KeyBindings is null
            ? new(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(settings.Remote.KeyBindings, StringComparer.OrdinalIgnoreCase);
        settings.Remote.Pin ??= string.Empty;
        settings.Players.VlcHttpPassword ??= string.Empty;

        // One-time content-first layout migration: existing compact default
        // artwork sizes are mapped to the larger redesign presets, without
        // touching later user adjustments.
        var layoutMigrated = false;
        if (settings.Display.LayoutRevision < 1)
        {
            var display = settings.Display;
            var preset = display.HomeArtworkSize?.Trim() ?? string.Empty;
            var oldWidth = display.HomeArtworkWidth;
            double? upgraded = preset.ToLowerInvariant() switch
            {
                "small" when Math.Abs(oldWidth - 125) < 0.01 => 170,
                "medium" when Math.Abs(oldWidth - 170) < 0.01 => 220,
                "large" when Math.Abs(oldWidth - 220) < 0.01 => 280,
                "extralarge" when Math.Abs(oldWidth - 280) < 0.01 => 340,
                _ => null
            };
            if (upgraded is { } width)
            {
                display.HomeArtworkWidth = width;
            }
            else if (!double.IsFinite(display.HomeArtworkWidth) || display.HomeArtworkWidth <= 0)
            {
                display.HomeArtworkSize = "Medium";
                display.HomeArtworkWidth = 220;
            }
            if (display.LibraryDensity <= 0 &&
                string.Equals(display.LibraryArtworkSize?.Trim(), "Medium", StringComparison.OrdinalIgnoreCase))
            {
                display.LibraryDensity = DisplaySettings.DefaultLibraryDensity;
            }
            display.LayoutRevision = 1;
            layoutMigrated = true;
        }
        return layoutMigrated;
    }

    private static void NormalizeProfiles(AppSettings settings)
    {
        var seenDeviceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in settings.Profiles)
        {
            if (string.IsNullOrWhiteSpace(profile.DeviceId) || !seenDeviceIds.Add(profile.DeviceId))
            {
                profile.DeviceId = "E2EL-" + Guid.NewGuid().ToString("N");
                seenDeviceIds.Add(profile.DeviceId);
            }
        }
        if (settings.Profiles.Count == 0) settings.ActiveProfileId = null;
        else if (string.IsNullOrWhiteSpace(settings.ActiveProfileId) ||
                 settings.Profiles.All(p => p.Id != settings.ActiveProfileId))
            settings.ActiveProfileId = settings.Profiles[0].Id;
    }

    private static string MigrateSettingsToCurrent(AppSettings settings, string legacyVlcPassword)
    {
        // v1 -> v2:
        // - plaintext VLC password and remote PIN move to DPAPI (handled by caller)
        // - all-interface + predictable PIN default becomes loopback + generated PIN
        // - duplicate DeviceIds get unique identities
        // - new recovery/cache/log/data structures are used by StorageLocation
        // v2 -> v3:
        // - account-scoped Storage page preferences (filters, sorting, expansion)
        //   are added to UserPreferenceScope with default values; no existing
        //   profile, credential or preference is overwritten.
        // v3 -> v4:
        // - account-scoped Library browsing preferences (filters, sort fields and
        //   the Sequential / Random / Date Edited playback order) are added to
        //   UserPreferenceScope with defaults; existing data is preserved.
        if (settings.Remote.BindAddress is null or "" or "0.0.0.0" or "::")
        {
            settings.Remote.BindAddress = "127.0.0.1";
            settings.Remote.LanAccessEnabled = false;
        }
        settings.Remote.UseTls = true;
        settings.Remote.AllowLegacyPinAuth = true;
        if (string.Equals(settings.General.Language, "English", StringComparison.OrdinalIgnoreCase))
            settings.General.Language = "en-US";
        NormalizeProfiles(settings);
        settings.Version = AppSettings.CurrentSettingsSchemaVersion.ToString();
        return "Migrated local configuration to schema v" + AppSettings.CurrentSettingsSchemaVersion + ".";
    }

    // ------------------------------------------------------- DPAPI secret store

    private void EnsureSecretsLoadedLocked()
    {
        if (_secretsLoadAttempted) return;
        _secretsLoadAttempted = true;
        if (_protection.TryLoad(_secretsPath, out var data, out var error, out _))
        {
            _secretCache = data;
            _secretsReadFailed = false;
            _secretsLoadError = null;
        }
        else
        {
            _secretCache = new Dictionary<string, CredentialBundle>(StringComparer.Ordinal);
            _secretsReadFailed = true;
            _secretsLoadError = error;
            _logger.Warning("Settings", "Could not decrypt secret store: " + error);
        }
    }

    private Dictionary<string, CredentialBundle> LoadAllSecretsLocked()
    {
        EnsureSecretsLoadedLocked();
        return _secretCache ??= new Dictionary<string, CredentialBundle>(StringComparer.Ordinal);
    }

    private PersistenceResult SaveAllSecretsLocked()
    {
        EnsureSecretsLoadedLocked();
        if (_secretsReadFailed)
        {
            const string message = "Refusing to overwrite secrets.dat because it could not be read/decrypted. Existing encrypted credentials were preserved.";
            _logger.Error("Settings", message);
            return PersistenceResult.Fail(message, _secretsPath);
        }
        var result = _protection.Save(_secretsPath, _secretCache ?? new Dictionary<string, CredentialBundle>());
        if (!result.Success) _logger.Error("Settings", result.Error ?? "Could not encrypt secret store.");
        return result;
    }

    private bool MigrateAppSecretsLocked(string legacyVlcPassword)
    {
        var all = LoadAllSecretsLocked();
        var changed = false;
        if (!all.TryGetValue(AppSecretsKey, out var app) || app is null)
        {
            app = new CredentialBundle { ProfileId = AppSecretsKey };
            all[AppSecretsKey] = app;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(app.VlcHttpPassword))
        {
            app.VlcHttpPassword = string.IsNullOrWhiteSpace(legacyVlcPassword)
                ? GenerateVlcPassword()
                : legacyVlcPassword;
            changed = true;
        }
        Current.Players.VlcHttpPassword = app.VlcHttpPassword!;

        // Legacy PINs were plaintext and commonly a short predictable value.
        // Always generate a fresh per-install PIN during migration; users see
        // it on the Emby Remote page and pair with it explicitly.
        if (string.IsNullOrWhiteSpace(app.RemotePin))
        {
            app.RemotePin = GenerateRemotePin();
            changed = true;
        }
        Current.Remote.Pin = app.RemotePin!;

        // If the store was loaded but had older plaintext fields, ensure the
        // caller knows a settings rewrite is needed to remove them.
        return changed;
    }

    private PersistenceResult SyncRuntimeAppSecretsLocked()
    {
        EnsureSecretsLoadedLocked();
        if (_secretsReadFailed)
            return PersistenceResult.Ok(); // never overwrite an unreadable encrypted store
        var all = LoadAllSecretsLocked();
        if (!all.TryGetValue(AppSecretsKey, out var app) || app is null)
        {
            app = new CredentialBundle { ProfileId = AppSecretsKey };
            all[AppSecretsKey] = app;
        }

        var runtimeVlc = Current.Players.VlcHttpPassword ?? string.Empty;
        if (string.IsNullOrEmpty(runtimeVlc))
        {
            if (!string.IsNullOrEmpty(app.VlcHttpPassword))
                Current.Players.VlcHttpPassword = app.VlcHttpPassword!;
            else
            {
                app.VlcHttpPassword = GenerateVlcPassword();
                Current.Players.VlcHttpPassword = app.VlcHttpPassword!;
            }
        }
        else if (!FixedTimeEquals(runtimeVlc, app.VlcHttpPassword ?? string.Empty))
        {
            app.VlcHttpPassword = runtimeVlc;
        }

        var runtimePin = Current.Remote.Pin ?? string.Empty;
        if (string.IsNullOrEmpty(runtimePin))
        {
            if (!string.IsNullOrEmpty(app.RemotePin))
                Current.Remote.Pin = app.RemotePin!;
            else
            {
                app.RemotePin = GenerateRemotePin();
                Current.Remote.Pin = app.RemotePin!;
            }
        }
        else if (!FixedTimeEquals(runtimePin, app.RemotePin ?? string.Empty))
        {
            app.RemotePin = runtimePin;
        }
        return PersistenceResult.Ok();
    }

    private static bool FixedTimeEquals(string a, string b)
    {
        var left = Encoding.UTF8.GetBytes(a);
        var right = Encoding.UTF8.GetBytes(b);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static string GenerateRemotePin()
    {
        // Eight unpredictable digits. Generated per installation; never a
        // shipped default and never stored in settings.json.
        return RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8");
    }

    /// <summary>
    /// Forces a new per-install remote pairing PIN. The new PIN is written to
    /// both the runtime setting and the DPAPI-protected credential bundle, then
    /// persisted. Invalidates all previously issued remote sessions so the new
    /// PIN is required for fresh pairing. Safe to call while the remote server
    /// is running; the in-process server reads <see cref="RemoteSettings.Pin"/>
    /// on each authentication attempt.
    /// </summary>
    public CredentialOperationResult RegenerateRemotePin()
    {
        lock (_secretsLock)
        {
            EnsureSecretsLoadedLocked();
            if (_secretsReadFailed)
            {
                return new CredentialOperationResult
                {
                    Success = false,
                    Error = "The encrypted credential store could not be read; the PIN was not regenerated.",
                    Path = _secretsPath
                };
            }

            var newPin = GenerateRemotePin();
            var all = LoadAllSecretsLocked();
            if (!all.TryGetValue(AppSecretsKey, out var app) || app is null)
            {
                app = new CredentialBundle { ProfileId = AppSecretsKey };
                all[AppSecretsKey] = app;
            }
            app.RemotePin = newPin;
            Current.Remote.Pin = newPin;

            var snapshot = SnapshotSecretsLocked();
            var result = SaveAllSecretsLocked();
            if (!result.Success)
            {
                _secretCache = snapshot;
                return new CredentialOperationResult
                {
                    Success = false,
                    Error = result.Error ?? "Could not persist the regenerated PIN.",
                    Path = _secretsPath
                };
            }
            var settingsSave = Save();
            if (!settingsSave.Success)
            {
                return new CredentialOperationResult
                {
                    Success = false,
                    Error = settingsSave.Error ?? "Could not save settings after PIN regeneration.",
                    Path = _settingsPath
                };
            }
            _logger.Info("Remote", "Remote pairing PIN regenerated; previous remote sessions invalidated on next save.");
            return new CredentialOperationResult { Success = true, Path = _secretsPath };
        }
    }

    private static string GenerateVlcPassword()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private void SwampOrphanedSecretsLocked()
    {
        var all = LoadAllSecretsLocked();
        var valid = new HashSet<string>(Current.Profiles.Select(p => p.Id), StringComparer.Ordinal);
        var removedAny = false;
        foreach (var key in all.Keys.ToList())
        {
            if (key is AppSecretsKey or ConnectSessionKey) continue;
            if (!valid.Contains(key))
            {
                all.Remove(key);
                removedAny = true;
            }
        }
        if (removedAny) _logger.Info("Settings", "Removed orphaned credential records for deleted profiles.");
    }

    public CredentialBundle LoadCredentials(string profileId)
    {
        lock (_secretsLock)
        {
            EnsureSecretsLoadedLocked();
            if (_secretsReadFailed)
                return new CredentialBundle { ProfileId = profileId };
            var all = LoadAllSecretsLocked();
            return all.TryGetValue(profileId, out var bundle) && bundle is not null
                ? CloneBundle(bundle)
                : new CredentialBundle { ProfileId = profileId };
        }
    }

    public CredentialOperationResult SaveCredentials(CredentialBundle bundle)
    {
        if (!RememberingCredentialsAllowed(bundle.ProfileId))
        {
            ClearCredentials(bundle.ProfileId);
            return new CredentialOperationResult
            {
                Success = true,
                ProfileId = bundle.ProfileId,
                Path = _secretsPath
            };
        }
        lock (_secretsLock)
        {
            EnsureSecretsLoadedLocked();
            if (_secretsReadFailed)
                return new CredentialOperationResult
                {
                    Success = false,
                    ProfileId = bundle.ProfileId,
                    Error = "The encrypted credential store could not be read; it was not overwritten.",
                    Path = _secretsPath
                };
            var snapshot = SnapshotSecretsLocked();
            var all = LoadAllSecretsLocked();
            all[bundle.ProfileId] = CloneBundle(bundle);
            var result = SaveAllSecretsLocked();
            if (!result.Success) _secretCache = snapshot;
            return new CredentialOperationResult
            {
                Success = result.Success,
                ProfileId = bundle.ProfileId,
                Path = _secretsPath,
                Error = result.Error
            };
        }
    }

    private bool RememberingCredentialsAllowed(string profileId)
    {
        if (!Current.RememberCredentials) return false;
        if (profileId == ConnectSessionKey || profileId == AppSecretsKey) return true;
        var profile = FindProfile(profileId);
        return profile is null || profile.RememberCredentials;
    }

    public CredentialOperationResult ClearCredentials(string profileId)
    {
        lock (_secretsLock)
        {
            EnsureSecretsLoadedLocked();
            if (_secretsReadFailed)
                return new CredentialOperationResult
                {
                    Success = false,
                    ProfileId = profileId,
                    Error = "The encrypted credential store could not be read.",
                    Path = _secretsPath
                };
            var snapshot = SnapshotSecretsLocked();
            var all = LoadAllSecretsLocked();
            if (!all.Remove(profileId))
                return new CredentialOperationResult { Success = true, ProfileId = profileId, Path = _secretsPath };
            var result = SaveAllSecretsLocked();
            if (!result.Success) _secretCache = snapshot;
            return new CredentialOperationResult
            {
                Success = result.Success,
                ProfileId = profileId,
                Path = _secretsPath,
                Error = result.Error
            };
        }
    }

    /// <summary>
    /// Recovery path for an unreadable/corrupted DPAPI store. The unreadable
    /// file is archived (never deleted), a fresh protected store is created,
    /// and the user is expected to sign in again so credentials can be saved.
    /// </summary>
    public CredentialOperationResult RecoverCredentialStore()
    {
        lock (_secretsLock)
        {
            try
            {
                if (File.Exists(_secretsPath))
                {
                    var archive = _secretsPath + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    if (File.Exists(archive)) archive += "-" + Guid.NewGuid().ToString("N")[..6];
                    File.Move(_secretsPath, archive);
                    _logger.Warning("Settings", "Archived unreadable credential store at " + archive);
                }
                _secretsLoadAttempted = false;
                _secretsReadFailed = false;
                _secretsLoadError = null;
                _secretCache = new Dictionary<string, CredentialBundle>(StringComparer.Ordinal);
                MigrateAppSecretsLocked(string.Empty);
                var saved = SaveAllSecretsLocked();
                return new CredentialOperationResult
                {
                    Success = saved.Success,
                    Path = _secretsPath,
                    Error = saved.Error
                };
            }
            catch (Exception ex)
            {
                return new CredentialOperationResult
                {
                    Success = false,
                    Path = _secretsPath,
                    Error = "Could not reset the credential store: " + ex.Message
                };
            }
        }
    }

    public CredentialOperationResult ClearAllProfileCredentials()
    {
        lock (_secretsLock)
        {
            EnsureSecretsLoadedLocked();
            if (_secretsReadFailed)
                return new CredentialOperationResult
                {
                    Success = false,
                    Error = "The encrypted credential store could not be read.",
                    Path = _secretsPath
                };
            var snapshot = SnapshotSecretsLocked();
            var all = LoadAllSecretsLocked();
            foreach (var key in all.Keys.ToList())
            {
                if (key is AppSecretsKey or ConnectSessionKey) continue;
                all.Remove(key);
            }
            var result = SaveAllSecretsLocked();
            if (!result.Success) _secretCache = snapshot;
            return new CredentialOperationResult { Success = result.Success, Path = _secretsPath, Error = result.Error };
        }
    }

    // ------------------------------------------------------- Emby Connect session

    public EmbyConnectSession? LoadConnectSession()
    {
        lock (_secretsLock)
        {
            EnsureSecretsLoadedLocked();
            if (_secretsReadFailed) return null;
            var all = LoadAllSecretsLocked();
            if (!all.TryGetValue(ConnectSessionKey, out var bundle) || bundle is null)
                return null;
            if (string.IsNullOrWhiteSpace(bundle.ConnectAccessToken) ||
                string.IsNullOrWhiteSpace(bundle.ConnectUserId))
                return null;
            return new EmbyConnectSession
            {
                ConnectUserId = bundle.ConnectUserId!,
                ConnectAccessToken = bundle.ConnectAccessToken!,
                UserName = bundle.ConnectUserName ?? string.Empty,
                DisplayName = bundle.ConnectUserName
            };
        }
    }

    public CredentialOperationResult SaveConnectSession(EmbyConnectSession session)
    {
        if (session is null || !session.IsValid)
            return new CredentialOperationResult { Success = false, Error = "The Emby Connect session is not valid." };
        if (!Current.RememberCredentials)
        {
            ClearConnectSession();
            return new CredentialOperationResult { Success = true };
        }
        lock (_secretsLock)
        {
            EnsureSecretsLoadedLocked();
            if (_secretsReadFailed)
                return new CredentialOperationResult
                {
                    Success = false,
                    Error = "The encrypted credential store could not be read; it was not overwritten.",
                    Path = _secretsPath
                };
            var snapshot = SnapshotSecretsLocked();
            var all = LoadAllSecretsLocked();
            all[ConnectSessionKey] = new CredentialBundle
            {
                ProfileId = ConnectSessionKey,
                ConnectUserId = session.ConnectUserId,
                ConnectAccessToken = session.ConnectAccessToken,
                ConnectUserName = session.UserName
            };
            var result = SaveAllSecretsLocked();
            if (!result.Success) _secretCache = snapshot;
            return new CredentialOperationResult { Success = result.Success, Error = result.Error, Path = _secretsPath };
        }
    }

    public CredentialOperationResult ClearConnectSession()
    {
        lock (_secretsLock)
        {
            EnsureSecretsLoadedLocked();
            if (_secretsReadFailed)
                return new CredentialOperationResult
                {
                    Success = false,
                    Error = "The encrypted credential store could not be read.",
                    Path = _secretsPath
                };
            var snapshot = SnapshotSecretsLocked();
            var all = LoadAllSecretsLocked();
            if (!all.Remove(ConnectSessionKey))
                return new CredentialOperationResult { Success = true, Path = _secretsPath };
            var result = SaveAllSecretsLocked();
            if (!result.Success) _secretCache = snapshot;
            return new CredentialOperationResult { Success = result.Success, Error = result.Error, Path = _secretsPath };
        }
    }

    private Dictionary<string, CredentialBundle> SnapshotSecretsLocked()
    {
        var current = LoadAllSecretsLocked();
        return current.ToDictionary(pair => pair.Key, pair => CloneBundle(pair.Value), StringComparer.Ordinal);
    }

    private static CredentialBundle CloneBundle(CredentialBundle source) => new()
    {
        ProfileId = source.ProfileId,
        ApiKey = source.ApiKey,
        Password = source.Password,
        AccessToken = source.AccessToken,
        ConnectAccessToken = source.ConnectAccessToken,
        ConnectUserId = source.ConnectUserId,
        ConnectExchangeToken = source.ConnectExchangeToken,
        ConnectServerId = source.ConnectServerId,
        ConnectUserName = source.ConnectUserName,
        VlcHttpPassword = source.VlcHttpPassword,
        RemotePin = source.RemotePin
    };

    // ------------------------------------------------------- profile management

    public ServerProfile? ActiveProfile =>
        Current.Profiles.FirstOrDefault(p => p.Id == Current.ActiveProfileId);

    public ServerProfile? FindProfile(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : Current.Profiles.FirstOrDefault(p => p.Id == id);

    public SettingsSaveResult AddOrUpdateProfile(ServerProfile profile)
    {
        var index = Current.Profiles.FindIndex(p => p.Id == profile.Id);
        if (index >= 0) Current.Profiles[index] = profile;
        else Current.Profiles.Add(profile);
        Current.ActiveProfileId = profile.Id;
        return Save();
    }

    /// <summary>Persist profile changes without changing which profile is active.</summary>
    public SettingsSaveResult UpdateProfile(ServerProfile profile)
    {
        var index = Current.Profiles.FindIndex(p => p.Id == profile.Id);
        if (index >= 0) Current.Profiles[index] = profile;
        else Current.Profiles.Add(profile);
        return Save();
    }

    public SettingsSaveResult SetActiveProfile(string? id)
    {
        if (id is not null && Current.Profiles.All(p => p.Id != id))
            return new SettingsSaveResult { Success = false, Error = "Profile not found." };
        Current.ActiveProfileId = id;
        if (id is not null)
        {
            foreach (var profile in Current.Profiles)
                if (profile.Id == id) profile.IsDefault = true;
        }
        return Save();
    }

    public SettingsSaveResult RenameProfile(string id, string name)
    {
        var profile = FindProfile(id);
        if (profile is null || string.IsNullOrWhiteSpace(name))
            return new SettingsSaveResult { Success = false, Error = "Profile or name is invalid." };
        profile.Name = name.Trim();
        return Save();
    }

    public ServerProfile? DuplicateProfile(string id)
    {
        var source = FindProfile(id);
        if (source is null) return null;

        var copy = new ServerProfile
        {
            Name = source.Name + " (copy)",
            Url = source.Url,
            AuthMethod = source.AuthMethod,
            Username = source.Username,
            UserId = source.UserId,
            UserDisplayName = source.UserDisplayName,
            ServerId = source.ServerId,
            ServerName = source.ServerName,
            ServerVersion = source.ServerVersion,
            LibraryCount = source.LibraryCount,
            IsEmbyConnect = source.IsEmbyConnect,
            ConnectServerId = source.ConnectServerId,
            ConnectUserId = source.ConnectUserId,
            ConnectUserName = source.ConnectUserName,
            LocalAddress = source.LocalAddress,
            RemoteAddress = source.RemoteAddress,
            // Each logical profile is a distinct Emby client identity.
            DeviceId = "E2EL-" + Guid.NewGuid().ToString("N"),
            AllowInsecureHttp = source.AllowInsecureHttp,
            RememberCredentials = false,
            PreferredPlayer = source.PreferredPlayer,
            LastStatus = ConnectionStatus.Disconnected,
            LastStatusMessage = "Not yet signed in."
        };
        Current.Profiles.Add(copy);
        Current.ActiveProfileId = copy.Id;
        var save = Save();
        if (!save.Success)
        {
            Current.Profiles.Remove(copy);
            Current.ActiveProfileId = source.Id;
            return null;
        }
        return copy;
    }

    public SettingsSaveResult SetDefaultProfile(string id)
    {
        if (FindProfile(id) is null)
            return new SettingsSaveResult { Success = false, Error = "Profile not found." };
        foreach (var profile in Current.Profiles)
            profile.IsDefault = profile.Id == id;
        Current.ActiveProfileId = id;
        return Save();
    }

    public SettingsSaveResult RemoveProfile(string id)
    {
        var snapshotProfiles = Current.Profiles.ToList();
        var snapshotActive = Current.ActiveProfileId;
        var removed = Current.Profiles.FirstOrDefault(p => p.Id == id);
        if (removed is null) return new SettingsSaveResult { Success = true };
        Current.Profiles.RemoveAll(p => p.Id == id);
        if (Current.ActiveProfileId == id)
            Current.ActiveProfileId = Current.Profiles.FirstOrDefault()?.Id;

        if (removed.IsDefault && Current.Profiles.Count > 0 &&
            Current.Profiles.All(p => !p.IsDefault))
            Current.Profiles[0].IsDefault = true;

        var saved = Save();
        if (!saved.Success)
        {
            Current.Profiles = snapshotProfiles;
            Current.ActiveProfileId = snapshotActive;
            return saved;
        }

        var cleared = ClearCredentials(id);
        if (!cleared.Success)
        {
            // Credential cleanup failed: roll back the profile deletion so the
            // saved profile and its encrypted credential remain consistent.
            Current.Profiles = snapshotProfiles;
            Current.ActiveProfileId = snapshotActive;
            var rollback = Save();
            var message = "Could not remove stored credentials for the profile; deletion was rolled back: " + cleared.Error;
            _logger.Warning("Settings", message);
            RecordStorageError(message);
            return new SettingsSaveResult
            {
                Success = false,
                Error = message,
                Path = _settingsPath
            };
        }
        return saved;
    }

    // ------------------------------------------------------- preference scopes

    public static string BuildUserScopeKey(ServerProfile? profile, string? serverId, string? userId)
    {
        var server = !string.IsNullOrWhiteSpace(serverId) ? serverId : profile?.ServerId;
        var user = !string.IsNullOrWhiteSpace(userId) ? userId : profile?.UserId;
        if (!string.IsNullOrWhiteSpace(server) && !string.IsNullOrWhiteSpace(user))
            return server.Trim() + "|" + user.Trim();
        if (!string.IsNullOrWhiteSpace(profile?.Id))
            return profile!.Id + "|" + (user ?? "default");
        return "global|default";
    }

    public static string BuildServerScopeKey(ServerProfile? profile, string? serverId) =>
        !string.IsNullOrWhiteSpace(serverId) ? serverId.Trim() :
        !string.IsNullOrWhiteSpace(profile?.ServerId) ? profile!.ServerId!.Trim() :
        profile?.Id ?? "global";

    /// <summary>Returns the active account-scoped Storage page preferences, creating defaults on first use.</summary>
    public StoragePagePreferences GetStoragePreferences(ServerProfile? profile = null, string? serverId = null, string? userId = null)
    {
        var key = BuildUserScopeKey(profile ?? ActiveProfile, serverId, userId);
        if (!Current.UserPreferences.TryGetValue(key, out var scope) || scope is null)
        {
            scope = new UserPreferenceScope();
            Current.UserPreferences[key] = scope;
        }
        scope.Storage ??= new StoragePagePreferences();
        scope.Storage.ExpandedFolders ??= new List<string>();
        return scope.Storage;
    }

    /// <summary>Returns the active account-scoped Library browsing preferences, creating defaults on first use.</summary>
    public LibraryBrowsingPreferences GetLibraryPreferences(ServerProfile? profile = null, string? serverId = null, string? userId = null)
    {
        var key = BuildUserScopeKey(profile ?? ActiveProfile, serverId, userId);
        if (!Current.UserPreferences.TryGetValue(key, out var scope) || scope is null)
        {
            scope = new UserPreferenceScope();
            Current.UserPreferences[key] = scope;
        }
        scope.Library ??= new LibraryBrowsingPreferences();
        return scope.Library;
    }

    /// <summary>
    /// Activates per-user/per-server personalization for the connected account.
    /// The previous account's Home/Playback/Subtitles and path mappings are
    /// captured into their own scope before the target scope is applied.
    /// </summary>
    public SettingsSaveResult ActivatePreferenceScope(ServerProfile? profile, string? serverId, string? userId)
    {
        var userKey = BuildUserScopeKey(profile, serverId, userId);
        var serverKey = BuildServerScopeKey(profile, serverId);
        if (string.Equals(_activeUserScopeKey, userKey, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(_activeServerScopeKey, serverKey, StringComparison.OrdinalIgnoreCase))
            return new SettingsSaveResult { Success = true };

        var hadPreviousScope = _activeUserScopeKey is not null;
        if (_activeUserScopeKey is not null)
        {
            Current.UserPreferences[_activeUserScopeKey] = new UserPreferenceScope
            {
                HomeScreen = Clone(Current.HomeScreen),
                Playback = Clone(Current.Playback),
                Subtitles = Clone(Current.Subtitles),
                Storage = Clone(Current.UserPreferences.GetValueOrDefault(_activeUserScopeKey)?.Storage ?? new StoragePagePreferences()),
                Library = Clone(Current.UserPreferences.GetValueOrDefault(_activeUserScopeKey)?.Library ?? new LibraryBrowsingPreferences())
            };
        }
        if (_activeServerScopeKey is not null)
        {
            Current.ServerPreferences[_activeServerScopeKey] = new ServerPreferenceScope
            {
                PathMappings = Current.PathMappings.Select(Clone).ToList()
            };
        }

        if (!hadPreviousScope && !Current.UserPreferences.ContainsKey(userKey))
        {
            // First scope after upgrade: keep the user's existing global
            // personalization as the initial scope instead of resetting it.
            Current.UserPreferences[userKey] = new UserPreferenceScope
            {
                HomeScreen = Clone(Current.HomeScreen),
                Playback = Clone(Current.Playback),
                Subtitles = Clone(Current.Subtitles),
                Storage = new StoragePagePreferences(),
                Library = new LibraryBrowsingPreferences()
            };
        }
        if (Current.UserPreferences.TryGetValue(userKey, out var userScope) && userScope is not null)
        {
            Current.HomeScreen = Clone(userScope.HomeScreen ?? new HomeScreenSettings());
            Current.Playback = Clone(userScope.Playback ?? new PlaybackPreferences());
            Current.Subtitles = Clone(userScope.Subtitles ?? new SubtitlePreferences());
            userScope.Storage ??= new StoragePagePreferences();
            userScope.Library ??= new LibraryBrowsingPreferences();
        }
        else
        {
            Current.HomeScreen = new HomeScreenSettings();
            Current.Playback = new PlaybackPreferences();
            Current.Subtitles = new SubtitlePreferences();
        }

        if (!hadPreviousScope && !Current.ServerPreferences.ContainsKey(serverKey))
        {
            Current.ServerPreferences[serverKey] = new ServerPreferenceScope
            {
                PathMappings = Current.PathMappings.Select(Clone).ToList()
            };
        }
        if (Current.ServerPreferences.TryGetValue(serverKey, out var serverScope) && serverScope is not null)
            Current.PathMappings = (serverScope.PathMappings ?? new()).Select(Clone).ToList();
        else
            Current.PathMappings = new List<PathMapping>();

        _activeUserScopeKey = userKey;
        _activeServerScopeKey = serverKey;
        Current.LastActiveUserScopeKey = userKey;
        Current.LastActiveServerScopeKey = serverKey;
        _logger.Info("Settings", $"Activated preference scope user='{userKey}' server='{serverKey}'.");
        var save = Save();
        if (!save.Success) _logger.Warning("Settings", "Preference scope changed in memory but could not be saved: " + save.Error);
        return save;
    }

    public void CaptureActivePreferenceScope()
    {
        if (_activeUserScopeKey is null) return;
        Current.UserPreferences[_activeUserScopeKey] = new UserPreferenceScope
        {
            HomeScreen = Clone(Current.HomeScreen),
            Playback = Clone(Current.Playback),
            Subtitles = Clone(Current.Subtitles),
            Storage = Clone(Current.UserPreferences.GetValueOrDefault(_activeUserScopeKey)?.Storage ?? new StoragePagePreferences()),
            Library = Clone(Current.UserPreferences.GetValueOrDefault(_activeUserScopeKey)?.Library ?? new LibraryBrowsingPreferences())
        };
        if (_activeServerScopeKey is not null)
            Current.ServerPreferences[_activeServerScopeKey] = new ServerPreferenceScope
            {
                PathMappings = Current.PathMappings.Select(Clone).ToList()
            };
    }

    // ------------------------------------------------------- persistence status

    private void RecordSettingsSaved(DateTime utc)
    {
        lock (_stateLock)
        {
            _state.LastSuccessfulSettingsSaveUtc = utc;
            _state.LastSettingsSchemaVersion = AppSettings.CurrentSettingsSchemaVersion;
            _state.LastStorageError = null;
        }
    }

    private void RecordBackup(DateTime utc)
    {
        lock (_stateLock) _state.LastSuccessfulBackupUtc = utc;
    }

    private void RecordMigration(DateTime utc, string message)
    {
        lock (_stateLock)
        {
            _state.LastSuccessfulMigrationUtc = utc;
            _state.LastMigrationMessage = message;
            _state.LastSettingsSchemaVersion = AppSettings.CurrentSettingsSchemaVersion;
        }
    }

    public void RecordEmbySync(DateTime? utc = null)
    {
        lock (_stateLock)
        {
            _state.LastSuccessfulEmbySyncUtc = utc ?? DateTime.UtcNow;
        }
        PersistState();
    }

    private void RecordStorageError(string message)
    {
        var sanitized = SensitiveDataSanitizer.Redact(message);
        lock (_stateLock)
        {
            _state.LastStorageError = sanitized;
            _state.RecentStorageErrors.Add($"{DateTime.UtcNow:O} {sanitized}");
            if (_state.RecentStorageErrors.Count > 20)
                _state.RecentStorageErrors.RemoveRange(0, _state.RecentStorageErrors.Count - 20);
        }
    }

    public void RecordStorageFallbackReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return;
        lock (_stateLock) _state.LastStorageFallbackReason = SensitiveDataSanitizer.Redact(reason);
        PersistState();
    }

    private void PersistState()
    {
        lock (_stateLock)
        {
            var result = _stateStore.Save(_state);
            if (!result.Success) _logger.Debug("Settings", result.Error ?? "Could not save persistence state.");
        }
    }

    public PersistenceDiagnosticsSnapshot GetDiagnostics()
    {
        _database.EnsureInitialized();
        var pending = _playbackQueue.GetPendingCount();
        long cacheBytes = 0;
        try
        {
            if (Directory.Exists(_storage.CacheDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(_storage.CacheDirectory, "*", SearchOption.AllDirectories))
                {
                    try { cacheBytes += new FileInfo(file).Length; } catch { /* best effort */ }
                }
            }
        }
        catch { /* diagnostics are best effort */ }

        string errors;
        lock (_stateLock)
        {
            var all = new List<string>();
            if (!string.IsNullOrWhiteSpace(_state.LastStorageError)) all.Add(_state.LastStorageError!);
            all.AddRange(_state.RecentStorageErrors);
            if (!string.IsNullOrWhiteSpace(_state.LastStorageFallbackReason))
                all.Add("Storage fallback: " + _state.LastStorageFallbackReason);
            errors = string.Join(" | ", all.Distinct().TakeLast(5));
        }
        return new PersistenceDiagnosticsSnapshot
        {
            DataDirectory = _storage.RootDirectory,
            StorageMode = _storage.Mode.ToString(),
            StorageLayout = StorageLayout,
            SettingsSchemaVersion = AppSettings.CurrentSettingsSchemaVersion,
            DatabaseSchemaVersion = _database.SchemaVersion,
            DatabaseAvailable = _database.IsAvailable,
            DatabaseStatus = _database.StatusText,
            LastSuccessfulSettingsSaveUtc = LastSuccessfulSettingsSaveUtc,
            LastSuccessfulBackupUtc = LastSuccessfulBackupUtc,
            LastSuccessfulMigrationUtc = LastSuccessfulMigrationUtc,
            LastSuccessfulEmbySyncUtc = LastSuccessfulEmbySyncUtc,
            PendingPlaybackReports = pending,
            CacheSizeBytes = cacheBytes,
            StorageErrors = errors,
            CredentialProtectionStatus = CredentialProtectionStatus,
            SettingsLoadFailed = _settingsLoadFailed,
            SecretsLoadFailed = _secretsReadFailed,
            LastMigrationMessage = GetLastMigrationMessage()
        };
    }

    private string? GetLastMigrationMessage()
    {
        lock (_stateLock) return _state.LastMigrationMessage;
    }

    private static T Clone<T>(T value) where T : new()
    {
        var json = JsonSerializer.Serialize(value, JsonOptions);
        return JsonSerializer.Deserialize<T>(json, JsonOptions) ?? new T();
    }
}
