using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Settings are plain JSON; secrets are stored separately and protected with
/// Windows DPAPI (CurrentUser scope), so a copied config file is useless.
/// </summary>
public sealed class SettingsManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _folder;
    private readonly string _settingsPath;
    private readonly string _secretsPath;
    private readonly byte[] _entropy = Encoding.UTF8.GetBytes("EmbyExternalLauncher.v1");
    private readonly AppLogger _logger;

    public AppSettings Current { get; private set; } = new();

    public SettingsManager(AppLogger logger, string? folder = null)
    {
        _logger = logger;
        _folder = folder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Emby External Launcher");
        Directory.CreateDirectory(_folder);
        _settingsPath = Path.Combine(_folder, "settings.json");
        _secretsPath = Path.Combine(_folder, "secrets.dat");
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                Current = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Settings", "Could not read settings.json; using defaults.", ex);
            Current = new AppSettings();
        }

        // Migration: early builds stored a display name instead of a culture.
        if (string.Equals(Current.General.Language, "English", StringComparison.OrdinalIgnoreCase))
            Current.General.Language = "en-US";

        if (Current.Profiles.Count == 0)
        {
            Current.ActiveProfileId = null;
            return;
        }

        if (string.IsNullOrWhiteSpace(Current.ActiveProfileId) ||
            Current.Profiles.All(p => p.Id != Current.ActiveProfileId))
            Current.ActiveProfileId = Current.Profiles[0].Id;
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(Current, JsonOptions), Encoding.UTF8);
        }
        catch (Exception ex)
        {
            _logger.Error("Settings", "Could not write settings.json.", ex);
        }
    }

    public ServerProfile? ActiveProfile =>
        Current.Profiles.FirstOrDefault(p => p.Id == Current.ActiveProfileId);

    public void AddOrUpdateProfile(ServerProfile profile)
    {
        var index = Current.Profiles.FindIndex(p => p.Id == profile.Id);
        if (index >= 0) Current.Profiles[index] = profile;
        else Current.Profiles.Add(profile);
        Current.ActiveProfileId = profile.Id;
        Save();
    }

    /// <summary>Persist profile changes without changing which profile is active.</summary>
    public void UpdateProfile(ServerProfile profile)
    {
        var index = Current.Profiles.FindIndex(p => p.Id == profile.Id);
        if (index >= 0) Current.Profiles[index] = profile;
        else Current.Profiles.Add(profile);
        Save();
    }

    public ServerProfile? FindProfile(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : Current.Profiles.FirstOrDefault(p => p.Id == id);

    public void SetActiveProfile(string? id)
    {
        if (id is not null && Current.Profiles.All(p => p.Id != id)) return;
        Current.ActiveProfileId = id;
        Save();
    }

    public void RenameProfile(string id, string name)
    {
        var profile = FindProfile(id);
        if (profile is null || string.IsNullOrWhiteSpace(name)) return;
        profile.Name = name.Trim();
        Save();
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
            DeviceId = source.DeviceId,
            AllowInsecureHttp = source.AllowInsecureHttp,
            RememberCredentials = source.RememberCredentials,
            PreferredPlayer = source.PreferredPlayer,
            LastStatus = source.LastStatus,
            LastStatusMessage = source.LastStatusMessage
        };
        Current.Profiles.Add(copy);

        // The duplicate is an explicit copy of the same server, so its stored
        // credentials are copied too; a new DeviceId keeps sessions distinct.
        var bundle = LoadCredentials(source.Id);
        bundle.ProfileId = copy.Id;
        SaveCredentials(bundle);

        Current.ActiveProfileId = copy.Id;
        Save();
        return copy;
    }

    public void SetDefaultProfile(string id)
    {
        foreach (var profile in Current.Profiles)
            profile.IsDefault = profile.Id == id;
        Current.ActiveProfileId = id;
        Save();
    }

    public void RemoveProfile(string id)
    {
        var removed = Current.Profiles.FirstOrDefault(p => p.Id == id);
        Current.Profiles.RemoveAll(p => p.Id == id);
        if (Current.ActiveProfileId == id)
            Current.ActiveProfileId = Current.Profiles.FirstOrDefault()?.Id;

        // Keep exactly one default connection after a deletion.
        if (removed?.IsDefault == true && Current.Profiles.Count > 0 &&
            Current.Profiles.All(p => !p.IsDefault))
            Current.Profiles[0].IsDefault = true;

        Save();
        try
        {
            var secrets = LoadAllSecrets();
            secrets.Remove(id);
            SaveAllSecrets(secrets);
        }
        catch
        {
            _logger.Warning("Settings", "Could not remove stored secret for deleted profile.");
        }
    }

    public CredentialBundle LoadCredentials(string profileId)
    {
        var all = LoadAllSecrets();
        return all.TryGetValue(profileId, out var bundle)
            ? bundle
            : new CredentialBundle { ProfileId = profileId };
    }

    public void SaveCredentials(CredentialBundle bundle)
    {
        var all = LoadAllSecrets();
        all[bundle.ProfileId] = bundle;
        SaveAllSecrets(all);
    }

    public void ClearCredentials(string profileId)
    {
        var all = LoadAllSecrets();
        all.Remove(profileId);
        SaveAllSecrets(all);
    }

    private Dictionary<string, CredentialBundle> LoadAllSecrets()
    {
        if (!File.Exists(_secretsPath)) return new();
        try
        {
            var protectedBytes = File.ReadAllBytes(_secretsPath);
            var plain = ProtectedData.Unprotect(protectedBytes, _entropy, DataProtectionScope.CurrentUser);
            var json = Encoding.UTF8.GetString(plain);
            return JsonSerializer.Deserialize<Dictionary<string, CredentialBundle>>(json, JsonOptions) ?? new();
        }
        catch (Exception ex)
        {
            _logger.Warning("Settings", $"Could not decrypt secret store: {ex.Message}");
            return new();
        }
    }

    private void SaveAllSecrets(Dictionary<string, CredentialBundle> all)
    {
        try
        {
            var json = JsonSerializer.Serialize(all, JsonOptions);
            var plain = Encoding.UTF8.GetBytes(json);
            var protectedBytes = ProtectedData.Protect(plain, _entropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(_secretsPath, protectedBytes);
        }
        catch (Exception ex)
        {
            _logger.Error("Settings", "Could not encrypt secret store.", ex);
        }
    }
}
