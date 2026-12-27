using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows.Input;
using EmbyLauncher.App.Services;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;
using EmbyLauncher.Server;
using EmbyLauncher.Server.Models;

namespace EmbyLauncher.App.ViewModels;

public enum ServerSetupStep
{
    Introduction,
    Configuration,
    Initializing,
    Ready
}

public sealed class PendingServerFolder
{
    public string Name { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
}

/// <summary>
/// Drives the integrated in-app "Create New Server" flow (introduction,
/// configuration, initialization, ready). The server engine itself lives in
/// <see cref="ServerManager"/> and continues running independently of this page.
/// </summary>
public sealed class ServerSetupViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private ServerSetupStep _step = ServerSetupStep.Introduction;
    private string _serverName = "My Media Server";
    private string _username = "admin";
    private string _password = string.Empty;
    private string _confirmPassword = string.Empty;
    private int _port = 8098;
    private bool _localNetworkOnly = true;
    private bool _createInitialLibrary = true;
    private string _initialLibraryName = "Movies";
    private string _initialLibraryType = "movies";
    private string _status = string.Empty;
    private string _error = string.Empty;
    private bool _busy;

    public ServerSetupViewModel(MainViewModel main)
    {
        _main = main;
        Begin();

        StartConfigurationCommand = new RelayCommand(_ => Step = ServerSetupStep.Configuration,
            _ => !IsInitialized);
        AddFoldersCommand = new RelayCommand(_ => AddFolders(), _ => !Busy && Step == ServerSetupStep.Configuration);
        RemoveFolderCommand = new RelayCommand(obj =>
        {
            if (obj is PendingServerFolder folder) PendingFolders.Remove(folder);
        }, _ => !Busy);
        InitializeCommand = new RelayCommand(async _ => await InitializeAsync(),
            _ => !Busy && Step == ServerSetupStep.Configuration && CanInitialize);
        OpenDashboardCommand = new RelayCommand(_ => _main.OpenServerDashboard(), _ => IsInitialized);
        OpenHomeCommand = new RelayCommand(async _ => await _main.OnConnectedAsync(preferHome: true),
            _ => IsInitialized && _main.Connection.IsConnected);
        BackCommand = new RelayCommand(_ => GoBack(), _ => !Busy && Step != ServerSetupStep.Initializing);
    }

    public void Begin()
    {
        IsInitialized = App.Server.Config.Initialized;
        ServerName = App.Server.Config.ServerName;
        Username = string.Empty;
        Password = string.Empty;
        ConfirmPassword = string.Empty;
        Port = App.Server.Config.Port > 0 ? App.Server.Config.Port : 8098;
        LocalNetworkOnly = App.Server.Config.LocalNetworkOnly;
        Error = string.Empty;
        Status = IsInitialized
            ? "A standalone server already exists in this application's data directory. It keeps its identity, database and libraries after restarts."
            : string.Empty;
        Step = IsInitialized ? ServerSetupStep.Ready : ServerSetupStep.Introduction;
    }

    public ServerSetupStep Step
    {
        get => _step;
        private set
        {
            if (!Set(ref _step, value)) return;
            foreach (var name in new[]
                     {
                         nameof(IsIntroductionStep), nameof(IsConfigurationStep),
                         nameof(IsInitializingStep), nameof(IsReadyStep), nameof(CanInitialize)
                     })
                OnPropertyChanged(name);
            RaiseCommands();
        }
    }

    public bool IsInitialized { get; private set; }
    public bool IsIntroductionStep => Step == ServerSetupStep.Introduction;
    public bool IsConfigurationStep => Step == ServerSetupStep.Configuration;
    public bool IsInitializingStep => Step == ServerSetupStep.Initializing;
    public bool IsReadyStep => Step == ServerSetupStep.Ready;

    private void NotifyCanInitialize()
    {
        OnPropertyChanged(nameof(CanInitialize));
        RaiseCommands();
    }

    public void RefreshCommands()
    {
        OnPropertyChanged(nameof(IsInitialized));
        RaiseCommands();
    }

    private void RaiseCommands()
    {
        StartConfigurationCommand?.RaiseCanExecuteChanged();
        AddFoldersCommand?.RaiseCanExecuteChanged();
        RemoveFolderCommand?.RaiseCanExecuteChanged();
        InitializeCommand?.RaiseCanExecuteChanged();
        OpenDashboardCommand?.RaiseCanExecuteChanged();
        OpenHomeCommand?.RaiseCanExecuteChanged();
        BackCommand?.RaiseCanExecuteChanged();
    }

    public string ServerName { get => _serverName; set { if (Set(ref _serverName, value)) NotifyCanInitialize(); } }
    public string Username { get => _username; set { if (Set(ref _username, value)) NotifyCanInitialize(); } }
    public string Password { get => _password; set { if (Set(ref _password, value)) NotifyCanInitialize(); } }
    public string ConfirmPassword { get => _confirmPassword; set { if (Set(ref _confirmPassword, value)) NotifyCanInitialize(); } }
    public int Port { get => _port; set { if (Set(ref _port, value)) NotifyCanInitialize(); } }
    public bool LocalNetworkOnly { get => _localNetworkOnly; set => Set(ref _localNetworkOnly, value); }
    public bool CreateInitialLibrary { get => _createInitialLibrary; set => Set(ref _createInitialLibrary, value); }
    public string InitialLibraryName { get => _initialLibraryName; set => Set(ref _initialLibraryName, value); }
    public string InitialLibraryType { get => _initialLibraryType; set => Set(ref _initialLibraryType, value); }
    public string[] LibraryTypes { get; } = { "movies", "tvshows", "music", "othervideos" };
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Error { get => _error; private set => Set(ref _error, value); }
    public bool Busy { get => _busy; private set { if (Set(ref _busy, value)) RaiseCommands(); } }
    public string DataDirectory => App.Server.Info.ServerId.Length == 0
        ? System.IO.Path.Combine(App.Storage.RootDirectory, "server")
        : System.IO.Path.GetFullPath(System.IO.Path.Combine(App.Storage.RootDirectory, "server"));
    public string LocalAddress => IsInitialized ? App.Server.BaseUrl : "Not started yet";
    public string LanAddresses => IsInitialized ? string.Join("   ", App.Server.Info.LanAddresses) : string.Empty;
    public string ServerIdentity => App.Server.Config.ServerId;

    public bool CanInitialize => !Busy && !IsInitialized &&
        !string.IsNullOrWhiteSpace(ServerName) && ServerName.Trim().Length <= 100 &&
        Username.Trim().Length is >= 3 and <= 64 &&
        Password.Length is >= 8 and <= 256 &&
        Password == ConfirmPassword && Port is >= 1 and <= 65535;

    public ObservableCollection<PendingServerFolder> PendingFolders { get; } = new();
    public bool HasPendingFolders => PendingFolders.Count > 0;
    public string PendingFolderCountText => $"{PendingFolders.Count} folder(s) selected";

    public RelayCommand StartConfigurationCommand { get; }
    public RelayCommand AddFoldersCommand { get; }
    public RelayCommand RemoveFolderCommand { get; }
    public RelayCommand InitializeCommand { get; }
    public RelayCommand OpenDashboardCommand { get; }
    public RelayCommand OpenHomeCommand { get; }
    public RelayCommand BackCommand { get; }

    private void AddFolders()
    {
        Error = string.Empty;
        var paths = ServerFolderPicker.PickFolders(System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle);
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (PendingFolders.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
            var name = System.IO.Path.GetFileName(path.TrimEnd(System.IO.Path.DirectorySeparatorChar,
                System.IO.Path.AltDirectorySeparatorChar));
            PendingFolders.Add(new PendingServerFolder
            {
                Name = string.IsNullOrWhiteSpace(name) ? path : name,
                Path = path
            });
        }
        OnPropertyChanged(nameof(HasPendingFolders));
        OnPropertyChanged(nameof(PendingFolderCountText));
    }

    private async Task InitializeAsync()
    {
        Error = string.Empty;
        if (!CanInitialize) return;
        Busy = true;
        Step = ServerSetupStep.Initializing;
        Status = "Generating server identity, creating database and administrator account…";
        try
        {
            // Apply only settings supported by the existing server engine.
            App.Server.Config.Port = Port;
            App.Server.Config.LocalNetworkOnly = LocalNetworkOnly;
            var auth = await App.Server.CreateServerAsync(ServerName.Trim(), Username.Trim(), Password);
            Status = $"Server '{auth.Server.ServerName}' initialized (ID {auth.Server.ServerId}). Registering folders and starting API…";
            var token = auth.Token;
            var registeredIds = new List<string>();
            foreach (var folder in PendingFolders)
            {
                var created = await App.Server.PostAsync<RegisteredFolderDto>("/api/v1/folders",
                    new FolderRequest
                    {
                        Name = folder.Name,
                        Reference = folder.Path,
                        Kind = "path"
                    }, token);
                registeredIds.Add(created.Id);
            }
            if (CreateInitialLibrary && registeredIds.Count > 0 && !string.IsNullOrWhiteSpace(InitialLibraryName))
            {
                Status = "Creating initial library and starting background scan…";
                var library = await App.Server.PostAsync<LibraryDto>("/api/v1/libraries",
                    new LibraryRequest
                    {
                        Name = InitialLibraryName.Trim(),
                        Type = InitialLibraryType,
                        FolderIds = registeredIds
                    }, token);
                await App.Server.PostAsync<ScanProgressDto>(
                    "/api/v1/libraries/" + Uri.EscapeDataString(library.Id) + "/scan", null, token);
            }
            IsInitialized = true;
            var adminUsername = Username.Trim();
            var adminPassword = Password;
            Password = string.Empty;
            ConfirmPassword = string.Empty;

            // Register the local server as a normal connection profile so the
            // existing Home, Libraries, Search, Details and player pages work
            // against the local engine via the Emby-compatible adapter.
            var config = App.Server.Config;
            var localProfile = new ServerProfile
            {
                Name = string.IsNullOrWhiteSpace(config.ServerName) ? "Local Media Server" : config.ServerName,
                Url = App.Server.BaseUrl,
                ServerId = config.ServerId,
                ServerName = config.ServerName,
                ServerVersion = config.Version,
                Username = adminUsername,
                AuthMethod = AuthMethod.UserPassword,
                RememberCredentials = true,
                AllowInsecureHttp = true,
                IsLocalServer = true
            };
            var save = _main.Settings.AddOrUpdateProfile(localProfile);
            if (!save.Success)
                throw new InvalidOperationException("Server created, but saving the local connection failed: " + save.Error);
            _main.Settings.SetActiveProfile(localProfile.Id);
            var connected = await _main.Connection.ConnectAsync(localProfile, adminPassword);
            if (connected.Success)
            {
                try { await _main.Connection.RefreshServerInformationAsync(); }
                catch (Exception ex) { _main.Logger.Warning("Server", "Non-fatal server info refresh: " + ex.Message); }
                Status = $"Server is running at {App.Server.BaseUrl}. Home and Libraries are now connected to your local server.";
            }
            else
            {
                Status = $"Server is running at {App.Server.BaseUrl}. Sign in from Connect to open Home and Libraries.";
            }
            Step = ServerSetupStep.Ready;
            foreach (var name in new[] { nameof(LocalAddress), nameof(LanAddresses), nameof(ServerIdentity), nameof(DataDirectory) })
                OnPropertyChanged(name);
            _main.NotifyServerModeChanged();
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            _main.Logger.Warning("Server", "Standalone server initialization failed: " + ex.Message);
            Step = ServerSetupStep.Configuration;
        }
        finally { Busy = false; }
    }

    private void GoBack()
    {
        Error = string.Empty;
        switch (Step)
        {
            case ServerSetupStep.Configuration:
                Step = IsInitialized ? ServerSetupStep.Ready : ServerSetupStep.Introduction;
                break;
            case ServerSetupStep.Introduction:
            case ServerSetupStep.Ready:
                _main.Navigate(AppPage.Setup);
                _main.Setup.BeginOnboarding();
                break;
        }
    }
}
