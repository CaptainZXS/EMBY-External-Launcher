using System.Text;
using System.Text.Json;

namespace EmbyLauncher.Core.Services;

public enum StorageMode
{
    Development,
    Portable,
    Installed
}

/// <summary>
/// Centralized layout for every persisted launcher artifact. Important user
/// data always lives under one discoverable data root, never under bin/obj or
/// build output directories.
/// </summary>
public sealed class StorageLocation
{
    public const int CurrentLayoutVersion = 2;

    public string RootDirectory { get; init; } = string.Empty;
    public StorageMode Mode { get; init; } = StorageMode.Installed;
    public bool LegacyFlatLayout { get; init; }

    public string ConfigDirectory => Path.Combine(RootDirectory, "config");
    public string BackupsDirectory => Path.Combine(RootDirectory, "backups");
    public string CredentialsDirectory => Path.Combine(RootDirectory, "credentials");
    public string CacheDirectory => Path.Combine(RootDirectory, "cache");
    public string ArtworkCacheDirectory => Path.Combine(CacheDirectory, "artwork");
    public string MetadataCacheDirectory => Path.Combine(CacheDirectory, "metadata");
    public string TemporaryCacheDirectory => Path.Combine(CacheDirectory, "temporary");
    public string LogsDirectory => Path.Combine(RootDirectory, "logs");
    public string RecoveryDirectory => Path.Combine(RootDirectory, "recovery");
    public string DatabaseDirectory => Path.Combine(RootDirectory, "database");

    public string SettingsFilePath => LegacyFlatLayout
        ? Path.Combine(RootDirectory, "settings.json")
        : Path.Combine(ConfigDirectory, "settings.json");
    public string SettingsBackupPath => LegacyFlatLayout
        ? SettingsFilePath + ".bak"
        : Path.Combine(BackupsDirectory, "settings.json.bak");
    public string SettingsSecondBackupPath => SettingsBackupPath + ".2";
    public string SecretsFilePath => LegacyFlatLayout
        ? Path.Combine(RootDirectory, "secrets.dat")
        : Path.Combine(CredentialsDirectory, "secrets.dat");
    public string RemoteSessionsFilePath => LegacyFlatLayout
        ? Path.Combine(RootDirectory, "remote_sessions.json")
        : Path.Combine(ConfigDirectory, "remote_sessions.json");
    public string DatabaseFilePath => Path.Combine(DatabaseDirectory, "launcher.db");
    public string RecoveryStateFilePath => Path.Combine(RecoveryDirectory, "persistence-state.json");
    public string DataMarkerFilePath => Path.Combine(RootDirectory, "storage-format.json");

    public IReadOnlyList<string> RequiredDirectories => new[]
    {
        RootDirectory,
        ConfigDirectory,
        BackupsDirectory,
        CredentialsDirectory,
        CacheDirectory,
        ArtworkCacheDirectory,
        MetadataCacheDirectory,
        TemporaryCacheDirectory,
        LogsDirectory,
        RecoveryDirectory,
        DatabaseDirectory
    };

    public void EnsureDirectories()
    {
        foreach (var directory in RequiredDirectories)
            Directory.CreateDirectory(directory);
    }

    public static StorageLocation ForExplicitLegacyFolder(string folder) => new()
    {
        RootDirectory = Path.GetFullPath(folder),
        Mode = StorageMode.Portable,
        LegacyFlatLayout = true
    };
}

public sealed class StorageResolutionResult
{
    public StorageLocation Location { get; init; } = new();
    public bool UsedPersistedLocator { get; init; }
    public string? FallbackReason { get; init; }
    public string? LocatorPath { get; init; }
}

/// <summary>
/// Resolves the active data directory:
/// 1. explicit EMBY_LAUNCHER_DATA_DIR override (tests/operations),
/// 2. project-root data directory when running from a development workspace,
/// 3. installation-directory data directory when writable (portable),
/// 4. %LOCALAPPDATA%\EMBY External Launcher\data for protected installs.
/// The selected location is recorded in a locator file so restarts keep using
/// the same store instead of silently creating a new empty one.
/// </summary>
public static class StorageLocationResolver
{
    public const string DataDirectoryEnvironmentVariable = "EMBY_LAUNCHER_DATA_DIR";
    public const string SolutionMarkerFileName = "EmbyExternalLauncher.slnx";
    private const string LocatorFileName = "storage-location.json";

    public static StorageResolutionResult Resolve(
        string? baseDirectory = null,
        string? projectRoot = null,
        string? localAppData = null,
        string? environmentOverride = null,
        bool persistLocator = true,
        string? explicitLocatorPath = null)
    {
        baseDirectory = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory);
        var localData = Path.GetFullPath(localAppData ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EMBY External Launcher"));
        var env = environmentOverride ?? Environment.GetEnvironmentVariable(DataDirectoryEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(env))
        {
            var overrideLocation = new StorageLocation
            {
                RootDirectory = Path.GetFullPath(env),
                Mode = StorageMode.Portable,
                LegacyFlatLayout = false
            };
            overrideLocation.EnsureDirectories();
            WriteDataMarker(overrideLocation);
            return new StorageResolutionResult
            {
                Location = overrideLocation,
                LocatorPath = null
            };
        }

        var locatorPath = explicitLocatorPath ?? Path.Combine(localData, LocatorFileName);
        var root = !string.IsNullOrWhiteSpace(projectRoot)
            ? Path.GetFullPath(projectRoot)
            : FindProjectRoot(baseDirectory, Directory.GetCurrentDirectory());
        var isDevelopment = root is not null && IsUnderDirectory(baseDirectory, root);
        if (isDevelopment)
        {
            var devLocation = new StorageLocation
            {
                RootDirectory = Path.Combine(root ?? baseDirectory, "data"),
                Mode = StorageMode.Development,
                LegacyFlatLayout = false
            };
            devLocation.EnsureDirectories();
            WriteDataMarker(devLocation);
            WriteLocator(locatorPath, baseDirectory, devLocation, persistLocator);
            return new StorageResolutionResult
            {
                Location = devLocation,
                LocatorPath = locatorPath
            };
        }

        // Reuse a previously selected fallback/location for the same install
        // directory when it is still usable. This prevents an existing store
        // from seeming to vanish after a restart.
        var persisted = ReadLocator(locatorPath);
        if (persisted is not null &&
            StringsEqual(persisted.BaseDirectory, baseDirectory) &&
            IsUsableDirectory(persisted.RootDirectory))
        {
            var existing = new StorageLocation
            {
                RootDirectory = Path.GetFullPath(persisted.RootDirectory!),
                Mode = ParseMode(persisted.Mode),
                LegacyFlatLayout = false
            };
            existing.EnsureDirectories();
            WriteDataMarker(existing);
            return new StorageResolutionResult
            {
                Location = existing,
                UsedPersistedLocator = true,
                LocatorPath = locatorPath
            };
        }

        var portableRoot = Path.Combine(baseDirectory, "data");
        string? fallbackReason = null;
        StorageLocation selected;
        if (TryPrepareWritableDirectory(portableRoot, out var portableError))
        {
            selected = new StorageLocation
            {
                RootDirectory = portableRoot,
                Mode = StorageMode.Portable,
                LegacyFlatLayout = false
            };
        }
        else
        {
            fallbackReason = "Installation directory is not writable: " + portableError;
            var installedRoot = Path.Combine(localData, "data");
            Directory.CreateDirectory(installedRoot);
            selected = new StorageLocation
            {
                RootDirectory = installedRoot,
                Mode = StorageMode.Installed,
                LegacyFlatLayout = false
            };
        }

        selected.EnsureDirectories();
        WriteDataMarker(selected);
        WriteLocator(locatorPath, baseDirectory, selected, persistLocator);
        return new StorageResolutionResult
        {
            Location = selected,
            FallbackReason = fallbackReason,
            LocatorPath = locatorPath
        };
    }

    private static string? FindProjectRoot(string baseDirectory, string currentDirectory)
    {
        foreach (var start in new[] { baseDirectory, currentDirectory })
        {
            try
            {
                var dir = new DirectoryInfo(start);
                for (var depth = 0; dir is not null && depth < 10; depth++, dir = dir.Parent)
                {
                    if (File.Exists(Path.Combine(dir.FullName, SolutionMarkerFileName)))
                        return dir.FullName;
                }
            }
            catch
            {
                // Best effort discovery only.
            }
        }
        return null;
    }

    private static bool IsUnderDirectory(string path, string root)
    {
        var normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                             Path.DirectorySeparatorChar;
        var normalizedPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                             Path.DirectorySeparatorChar;
        return normalizedPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUsableDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            Directory.CreateDirectory(path);
            var probe = Path.Combine(path, ".write-probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryPrepareWritableDirectory(string path, out string error)
    {
        error = string.Empty;
        try
        {
            Directory.CreateDirectory(path);
            var probe = Path.Combine(path, ".write-probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void WriteDataMarker(StorageLocation location)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                layoutVersion = StorageLocation.CurrentLayoutVersion,
                mode = location.Mode.ToString(),
                createdAtUtc = DateTime.UtcNow.ToString("O")
            }, new JsonSerializerOptions { WriteIndented = true });
            var temp = location.DataMarkerFilePath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, payload, Encoding.UTF8);
            File.Move(temp, location.DataMarkerFilePath, overwrite: true);
        }
        catch
        {
            // Marker is diagnostic only; the locator and directories are authoritative.
        }
    }

    private sealed class LocatorRecord
    {
        public string? BaseDirectory { get; set; }
        public string? RootDirectory { get; set; }
        public string? Mode { get; set; }
        public int LayoutVersion { get; set; }
        public string? UpdatedUtc { get; set; }
    }

    private static LocatorRecord? ReadLocator(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<LocatorRecord>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch
        {
            return null;
        }
    }

    private static void WriteLocator(string path, string baseDirectory, StorageLocation location, bool enabled)
    {
        if (!enabled) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var record = new LocatorRecord
            {
                BaseDirectory = baseDirectory,
                RootDirectory = location.RootDirectory,
                Mode = location.Mode.ToString(),
                LayoutVersion = StorageLocation.CurrentLayoutVersion,
                UpdatedUtc = DateTime.UtcNow.ToString("O")
            };
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }),
                Encoding.UTF8);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            // If the locator cannot be written, the deterministic resolver still
            // selects the same path on the next launch.
        }
    }

    private static StorageMode ParseMode(string? mode) =>
        Enum.TryParse<StorageMode>(mode, true, out var parsed) ? parsed : StorageMode.Installed;

    private static bool StringsEqual(string? a, string? b) =>
        string.Equals(a is null ? null : Path.GetFullPath(a), b is null ? null : Path.GetFullPath(b),
            StringComparison.OrdinalIgnoreCase);
}

public sealed class LegacyStorageMigrationResult
{
    public bool MigratedAnything { get; init; }
    public IReadOnlyList<string> MigratedFiles { get; init; } = Array.Empty<string>();
    public string? Warning { get; init; }
}

/// <summary>
/// Copies pre-v2 roaming configuration into the new data directory without
/// deleting the originals. If anything fails the existing files stay where
/// they were and a warning is recorded for diagnostics.
/// </summary>
public static class LegacyStorageMigrator
{
    public static LegacyStorageMigrationResult MigrateIfNeeded(
        StorageLocation location,
        AppLogger? logger = null,
        string? legacyRoamingDirectory = null,
        string? legacyLocalDirectory = null)
    {
        if (location.LegacyFlatLayout) return new LegacyStorageMigrationResult();
        var migrated = new List<string>();
        var warnings = new List<string>();
        try
        {
            location.EnsureDirectories();
            var roaming = legacyRoamingDirectory ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Emby External Launcher");
            if (Directory.Exists(roaming))
            {
                CopyIfMissing(Path.Combine(roaming, "settings.json"), location.SettingsFilePath, migrated, warnings);
                CopyIfMissing(Path.Combine(roaming, "settings.json.bak"), location.SettingsBackupPath, migrated, warnings);
                CopyIfMissing(Path.Combine(roaming, "secrets.dat"), location.SecretsFilePath, migrated, warnings);
                CopyIfMissing(Path.Combine(roaming, "remote_sessions.json"), location.RemoteSessionsFilePath, migrated, warnings);
            }

            // Artwork is a derived cache, not user data. It is intentionally
            // not copied or deleted during migration; the new account-scoped
            // cache repopulates on demand while the legacy cache remains intact.
            _ = legacyLocalDirectory;
        }
        catch (Exception ex)
        {
            warnings.Add("Legacy storage migration failed: " + ex.Message);
        }

        if (migrated.Count > 0)
            logger?.Info("Storage", "Migrated legacy storage into " + location.RootDirectory + ": " + string.Join(", ", migrated));
        if (warnings.Count > 0)
            logger?.Warning("Storage", string.Join(" | ", warnings));
        return new LegacyStorageMigrationResult
        {
            MigratedAnything = migrated.Count > 0,
            MigratedFiles = migrated,
            Warning = warnings.Count == 0 ? null : string.Join(" | ", warnings)
        };
    }

    private static void CopyIfMissing(string source, string destination, List<string> migrated, List<string> warnings)
    {
        try
        {
            if (!File.Exists(source) || File.Exists(destination)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination, overwrite: false);
            migrated.Add(Path.GetFileName(source));
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not migrate {Path.GetFileName(source)}: {ex.Message}");
        }
    }

    private static void TryCopyDirectory(string source, string destination, List<string> warnings)
    {
        try
        {
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                var target = Path.Combine(destination, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (!File.Exists(target)) File.Copy(file, target);
            }
        }
        catch (Exception ex)
        {
            warnings.Add("Legacy artwork cache was not copied: " + ex.Message);
        }
    }
}
