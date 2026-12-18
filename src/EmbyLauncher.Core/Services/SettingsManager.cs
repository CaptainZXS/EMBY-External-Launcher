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

    public void RemoveProfile(string id)
    {
        Current.Profiles.RemoveAll(p => p.Id == id);
        if (Current.ActiveProfileId == id)
            Current.ActiveProfileId = Current.Profiles.FirstOrDefault()?.Id;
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
