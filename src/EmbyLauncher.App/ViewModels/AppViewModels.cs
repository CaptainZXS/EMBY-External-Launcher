using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

public sealed class RelayCommand : ICommand
{
    private readonly Func<object?, bool>? _canExecute;
    private readonly Action<object?> _execute;

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public enum AppPage { Setup, Dashboard, Libraries, Details, Server, Players, Diagnostics }

public sealed class MainViewModel : ObservableObject
{
    private readonly AppLogger _logger;
    private readonly SettingsManager _settings;
    private readonly ConnectionManager _connection;
    private object? _currentView;
    private string _pageTitle = "Setup";
    private string _statusText = "Not connected";
    private bool _isConnected;

    public AppLogger Logger => _logger;
    public SettingsManager Settings => _settings;
    public ConnectionManager Connection => _connection;

    public SetupViewModel Setup { get; }
    public DashboardViewModel Dashboard { get; }
    public LibraryViewModel Library { get; }
    public DetailsViewModel Details { get; }
    public ServerViewModel Server { get; }
    public PlayersViewModel Players { get; }
    public DiagnosticsViewModel Diagnostics { get; }

    public object? CurrentView
    {
        get => _currentView;
        private set => Set(ref _currentView, value);
    }

    public string PageTitle
    {
        get => _pageTitle;
        private set => Set(ref _pageTitle, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (Set(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(CanBrowse));
                NavigateDashboardCommand.RaiseCanExecuteChanged();
                NavigateLibrariesCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanBrowse => IsConnected;

    public ICommand NavigateSetupCommand { get; }
    public RelayCommand NavigateDashboardCommand { get; }
    public RelayCommand NavigateLibrariesCommand { get; }
    public ICommand NavigateServerCommand { get; }
    public ICommand NavigatePlayersCommand { get; }
    public ICommand NavigateDiagnosticsCommand { get; }
    public ICommand DisconnectCommand { get; }

    public MainViewModel(AppLogger logger, SettingsManager settings, ConnectionManager connection,
        Views.SetupView setupView, Views.DashboardView dashboardView, Views.LibraryView libraryView,
        Views.DetailsView detailsView, Views.ServerView serverView, Views.PlayersView playersView,
        Views.DiagnosticsView diagnosticsView)
    {
        _logger = logger;
        _settings = settings;
        _connection = connection;

        Setup = new SetupViewModel(this);
        Dashboard = new DashboardViewModel(this);
        Library = new LibraryViewModel(this);
        Details = new DetailsViewModel(this);
        Server = new ServerViewModel(this);
        Players = new PlayersViewModel(this);
        Diagnostics = new DiagnosticsViewModel(this);

        setupView.DataContext = Setup;
        dashboardView.DataContext = Dashboard;
        libraryView.DataContext = Library;
        detailsView.DataContext = Details;
        serverView.DataContext = Server;
        playersView.DataContext = Players;
        diagnosticsView.DataContext = Diagnostics;

        NavigateSetupCommand = new RelayCommand(_ => Navigate(AppPage.Setup));
        NavigateDashboardCommand = new RelayCommand(_ => Navigate(AppPage.Dashboard), _ => IsConnected);
        NavigateLibrariesCommand = new RelayCommand(_ => Navigate(AppPage.Libraries), _ => IsConnected);
        NavigateServerCommand = new RelayCommand(_ => Navigate(AppPage.Server), _ => IsConnected);
        NavigatePlayersCommand = new RelayCommand(_ => Navigate(AppPage.Players));
        NavigateDiagnosticsCommand = new RelayCommand(_ => Navigate(AppPage.Diagnostics));
        DisconnectCommand = new RelayCommand(async _ => await DisconnectAsync());

        connection.StatusChanged += (_, text) =>
        {
            StatusText = text;
            IsConnected = connection.IsConnected;
        };

        Navigate(AppPage.Setup);
    }

    public void Navigate(AppPage page)
    {
        switch (page)
        {
            case AppPage.Setup: CurrentView = GetView<Views.SetupView>(); break;
            case AppPage.Dashboard:
                CurrentView = GetView<Views.DashboardView>();
                _ = Dashboard.LoadAsync();
                break;
            case AppPage.Libraries:
                CurrentView = GetView<Views.LibraryView>();
                _ = Library.LoadAsync();
                break;
            case AppPage.Details: CurrentView = GetView<Views.DetailsView>(); break;
            case AppPage.Server:
                CurrentView = GetView<Views.ServerView>();
                Server.Refresh();
                break;
            case AppPage.Players: CurrentView = GetView<Views.PlayersView>(); break;
            case AppPage.Diagnostics: CurrentView = GetView<Views.DiagnosticsView>(); break;
        }
        PageTitle = page switch
        {
            AppPage.Setup => "Connect to server",
            AppPage.Dashboard => "Dashboard",
            AppPage.Libraries => "Library",
            AppPage.Details => "Details",
            AppPage.Server => "Server information",
            AppPage.Players => "Player settings",
            _ => "Diagnostics"
        };
    }

    private T GetView<T>() where T : class
    {
        // Views are created once in App.xaml.cs and registered via the service locator
        // below; this keeps navigation instant and preserves scroll state.
        return App.Views.OfType<T>().First();
    }

    public void ShowDetails(BaseItemDto item)
    {
        Details.Load(item);
        Navigate(AppPage.Details);
    }

    public async Task OnConnectedAsync()
    {
        IsConnected = _connection.IsConnected;
        StatusText = "Connected";
        await Dashboard.LoadAsync();
        Navigate(AppPage.Dashboard);
    }

    private async Task DisconnectAsync()
    {
        await _connection.DisconnectAsync(revokeToken: false, clearSecrets: false);
        IsConnected = false;
        StatusText = "Disconnected";
        Navigate(AppPage.Setup);
    }
}

public sealed class SetupViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string _serverUrl = string.Empty;
    private string _username = string.Empty;
    private string _password = string.Empty;
    private string _apiKey = string.Empty;
    private string _accessToken = string.Empty;
    private AuthMethod _authMethod = AuthMethod.UserPassword;
    private bool _allowInsecureHttp;
    private bool _isBusy;
    private string _resultText = string.Empty;
    private string _resultKind = string.Empty;
    private ServerProfile? _selectedProfile;

    public SetupViewModel(MainViewModel main) => _main = main;

    public IList<ServerProfile> Profiles => _main.Settings.Current.Profiles;

    public ServerProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!Set(ref _selectedProfile, value) || value is null) return;
            ServerUrl = value.Url;
            Username = value.Username ?? string.Empty;
            AuthMethod = value.AuthMethod;
            AllowInsecureHttp = value.AllowInsecureHttp;
            var creds = _main.Settings.LoadCredentials(value.Id);
            ApiKey = creds.ApiKey ?? string.Empty;
            AccessToken = creds.AccessToken ?? string.Empty;
            Password = creds.Password ?? string.Empty;
            ResultText = string.Empty;
        }
    }

    public string ServerUrl { get => _serverUrl; set => Set(ref _serverUrl, value); }
    public string Username { get => _username; set => Set(ref _username, value); }
    public string Password { get => _password; set => Set(ref _password, value); }
    public string ApiKey { get => _apiKey; set => Set(ref _apiKey, value); }
    public string AccessToken { get => _accessToken; set => Set(ref _accessToken, value); }
    public AuthMethod AuthMethod
    {
        get => _authMethod;
        set { if (Set(ref _authMethod, value)) NotifyAuthChanged(); }
    }
    public bool AllowInsecureHttp { get => _allowInsecureHttp; set => Set(ref _allowInsecureHttp, value); }
    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }
    public string ResultText { get => _resultText; set => Set(ref _resultText, value); }
    public string ResultKind { get => _resultKind; set => Set(ref _resultKind, value); }

    public Array AuthMethods => Enum.GetValues<AuthMethod>();

    public bool IsPasswordMode => AuthMethod == AuthMethod.UserPassword;
    public bool IsApiKeyMode => AuthMethod == AuthMethod.ApiKey;
    public bool IsTokenMode => AuthMethod == AuthMethod.AccessToken;

    public void NotifyAuthChanged()
    {
        OnPropertyChanged(nameof(IsPasswordMode));
        OnPropertyChanged(nameof(IsApiKeyMode));
        OnPropertyChanged(nameof(IsTokenMode));
    }

    public ICommand TestConnectionCommand => new RelayCommand(async _ => await TestAsync());
    public ICommand ConnectCommand => new RelayCommand(async _ => await ConnectAsync());
    public ICommand SaveProfileCommand => new RelayCommand(_ => SaveProfile());
    public ICommand DeleteProfileCommand => new RelayCommand(_ => DeleteProfile());

    private void Report(string message, bool success)
    {
        ResultText = message;
        ResultKind = success ? "ok" : "error";
    }

    private async Task TestAsync()
    {
        IsBusy = true;
        try
        {
            var test = await _main.Connection.TestAsync(ServerUrl);
            Report(test.Success
                    ? $"Connected to {test.Info?.ServerName} · Emby {test.Info?.Version} · {test.DurationMs} ms"
                    : test.Error ?? "Connection failed.",
                test.Success);
        }
        finally { IsBusy = false; }
    }

    private async Task ConnectAsync()
    {
        IsBusy = true;
        try
        {
            var profile = SelectedProfile ?? new ServerProfile();
            profile.Name = string.IsNullOrWhiteSpace(profile.Name) ? DeriveName(ServerUrl) : profile.Name;
            profile.Url = ServerUrl;
            profile.Username = Username;
            profile.AuthMethod = AuthMethod;
            profile.AllowInsecureHttp = AllowInsecureHttp;

            var secret = AuthMethod switch
            {
                AuthMethod.ApiKey => ApiKey,
                AuthMethod.UserPassword => Password,
                _ => AccessToken
            };
            if (string.IsNullOrWhiteSpace(secret))
            {
                Report("Enter a credential for the selected authentication method.", false);
                return;
            }

            var test = await _main.Connection.TestAsync(ServerUrl);
            if (!test.Success)
            {
                Report(test.Error ?? "Server is unreachable.", false);
                return;
            }

            var uri = new Uri(EmbyApiClient.NormalizeUrl(ServerUrl));
            if (uri.Scheme == Uri.UriSchemeHttp && !AllowInsecureHttp && !IsLocal(uri.Host))
            {
                Report("Insecure HTTP to a remote server requires explicit approval. Tick the checkbox to continue.", false);
                return;
            }

            var result = await _main.Connection.ConnectAsync(profile, secret);
            if (!result.Success)
            {
                Report(result.Error ?? "Authentication failed.", false);
                return;
            }

            SelectedProfile = profile;
            Report($"Authenticated as {result.User?.Name ?? Username}.", true);
            _main.Logger.Info("Setup", $"Saved profile '{profile.Name}'.");
            await _main.OnConnectedAsync();
        }
        finally { IsBusy = false; }
    }

    private void SaveProfile()
    {
        var profile = SelectedProfile ?? new ServerProfile();
        profile.Name = string.IsNullOrWhiteSpace(profile.Name) ? DeriveName(ServerUrl) : profile.Name;
        profile.Url = ServerUrl;
        profile.Username = Username;
        profile.AuthMethod = AuthMethod;
        profile.AllowInsecureHttp = AllowInsecureHttp;
        _main.Settings.AddOrUpdateProfile(profile);
        SelectedProfile = profile;
        OnPropertyChanged(nameof(Profiles));
        Report("Server profile saved.", true);
    }

    private void DeleteProfile()
    {
        if (SelectedProfile is null) return;
        _main.Settings.RemoveProfile(SelectedProfile.Id);
        _selectedProfile = null;
        OnPropertyChanged(nameof(SelectedProfile));
        OnPropertyChanged(nameof(Profiles));
        Report("Server profile removed.", true);
    }

    private static bool IsLocal(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("127.0.0.1", StringComparison.Ordinal) ||
        host.Equals("::1", StringComparison.Ordinal);

    private static string DeriveName(string url)
    {
        if (Uri.TryCreate(EmbyApiClient.NormalizeUrl(url), UriKind.Absolute, out var uri))
            return uri.Host + (uri.Port == 80 || uri.Port == 443 ? string.Empty : ":" + uri.Port);
        return "Emby server";
    }
}
