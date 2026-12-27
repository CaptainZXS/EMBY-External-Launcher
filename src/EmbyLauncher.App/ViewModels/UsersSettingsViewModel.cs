using System.Collections.ObjectModel;
using System.Windows.Input;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App.ViewModels;

/// <summary>One saved server/account card in Settings → Users.</summary>
public sealed class UserAccountCard
{
    public UserAccountCard(ServerProfile profile, bool isActive)
    {
        Profile = profile;
        IsActive = isActive;
    }

    public ServerProfile Profile { get; }
    public bool IsActive { get; }

    public string Name => !string.IsNullOrWhiteSpace(Profile.ServerName)
        ? Profile.ServerName!
        : (string.IsNullOrWhiteSpace(Profile.Name) ? "Emby server" : Profile.Name);

    public string Username => !string.IsNullOrWhiteSpace(Profile.UserDisplayName)
        ? Profile.UserDisplayName!
        : (!string.IsNullOrWhiteSpace(Profile.Username) ? Profile.Username! : "No account");

    public string Address => string.IsNullOrWhiteSpace(Profile.Url) ? "No address" : Profile.Url;

    public string Initial
    {
        get
        {
            var value = string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim();
            return value[..1].ToUpperInvariant();
        }
    }

    public bool IsDefault => Profile.IsDefault || IsActive;
    public bool IsEmbyConnect => Profile.IsEmbyConnect;
    public bool NeedsReauthentication => !IsActive && Profile.LastStatus is
        ConnectionStatus.AuthenticationRequired or ConnectionStatus.InvalidCredentials or
        ConnectionStatus.NotAuthorized;
    public bool CanSwitch => !IsActive;

    public string AccountKindText => Profile.IsEmbyConnect ? "Emby Connect" : "Local account";

    public string StatusText => IsActive
        ? "Connected"
        : Profile.LastStatus switch
        {
            ConnectionStatus.Connected => "Connected",
            ConnectionStatus.Connecting => "Connecting…",
            ConnectionStatus.AuthenticationRequired => "Sign in required",
            ConnectionStatus.InvalidCredentials => "Invalid credentials",
            ConnectionStatus.ServerUnreachable => "Server offline",
            ConnectionStatus.ConnectionError => "Connection error",
            ConnectionStatus.NotEmbyServer => "Not an Emby server",
            ConnectionStatus.TlsError => "HTTPS error",
            ConnectionStatus.NotAuthorized => "Not authorized",
            ConnectionStatus.ServerIdentityMismatch => "Server identity mismatch",
            ConnectionStatus.Disconnected => "Disconnected",
            _ => "Not connected"
        };

    public string StatusKind => IsActive
        ? "ok"
        : Profile.LastStatus switch
        {
            ConnectionStatus.Connected => "ok",
            ConnectionStatus.Connecting => "accent",
            ConnectionStatus.AuthenticationRequired or ConnectionStatus.InvalidCredentials or
                ConnectionStatus.NotAuthorized => "warn",
            ConnectionStatus.ServerUnreachable or ConnectionStatus.ConnectionError or
                ConnectionStatus.NotEmbyServer or ConnectionStatus.TlsError or
                ConnectionStatus.ServerIdentityMismatch => "error",
            _ => "muted"
        };

    public string LastConnectedText => Profile.LastConnected is { } date
        ? "Last connected " + date.ToString("yyyy-MM-dd HH:mm")
        : "Never connected";

    public string SwitchButtonText => IsActive ? "Connected" : "Connect";
}

/// <summary>
/// Settings → Users: manage saved Emby servers and accounts. Supports adding a
/// server through the simplified connection wizard, switching the active
/// account, editing connection details, reauthenticating and removing a saved
/// connection (with confirmation).
/// </summary>
public sealed class UsersSettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private bool _isBusy;
    private string _statusMessage = string.Empty;
    private string _errorMessage = string.Empty;
    private bool _isRemoveConfirmVisible;
    private ServerProfile? _pendingRemoval;

    public UsersSettingsViewModel(MainViewModel main)
    {
        _main = main;

        AddAccountCommand = new RelayCommand(_ => _main.OpenSetupForAddServer());
        SwitchAccountCommand = new RelayCommand(async obj =>
        {
            if (obj is UserAccountCard card) await SwitchAsync(card);
        });
        EditAccountCommand = new RelayCommand(obj =>
        {
            if (obj is UserAccountCard card) _main.OpenSetupForEdit(card.Profile);
        });
        ReauthenticateAccountCommand = new RelayCommand(obj =>
        {
            if (obj is UserAccountCard card)
                _main.OpenSetupForReauthenticate(card.Profile, "Sign in again to renew this account.");
        });
        RemoveAccountCommand = new RelayCommand(obj =>
        {
            if (obj is UserAccountCard card)
            {
                _pendingRemoval = card.Profile;
                PendingRemovalName = card.Name;
                IsRemoveConfirmVisible = true;
            }
        });
        CancelRemoveCommand = new RelayCommand(_ =>
        {
            IsRemoveConfirmVisible = false;
            _pendingRemoval = null;
        });
        ConfirmRemoveCommand = new RelayCommand(async _ => await RemoveAsync());
        SwitchToLocalServerCommand = new RelayCommand(async _ => await _main.SwitchToLocalServerAsync(),
            _ => _main.HasLocalServer && !_main.IsLocalServerActive);
        SwitchToEmbyServerCommand = new RelayCommand(async _ => await _main.SwitchToEmbyServerAsync(),
            _ => _main.HasEmbyServerProfile && _main.IsLocalServerActive);

        _main.Settings.SettingsSaved += (_, _) => OnUi(Refresh);
        _main.Connection.StateChanged += (_, _) => OnUi(Refresh);
        Refresh();
    }

    public ObservableCollection<UserAccountCard> Accounts { get; } = new();
    public bool HasAccounts => Accounts.Count > 0;
    public bool IsEmpty => Accounts.Count == 0;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!Set(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(IsIdle));
        }
    }

    public bool IsIdle => !IsBusy;
    public string StatusMessage { get => _statusMessage; private set { if (Set(ref _statusMessage, value)) OnPropertyChanged(nameof(HasStatusMessage)); } }
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (!Set(ref _errorMessage, value)) return;
            OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool IsRemoveConfirmVisible { get => _isRemoveConfirmVisible; private set => Set(ref _isRemoveConfirmVisible, value); }
    public string PendingRemovalName { get; private set; } = string.Empty;

    public RelayCommand AddAccountCommand { get; }
    public RelayCommand SwitchAccountCommand { get; }
    public RelayCommand EditAccountCommand { get; }
    public RelayCommand ReauthenticateAccountCommand { get; }
    public RelayCommand RemoveAccountCommand { get; }
    public RelayCommand CancelRemoveCommand { get; }
    public RelayCommand ConfirmRemoveCommand { get; }
    public RelayCommand SwitchToLocalServerCommand { get; }
    public RelayCommand SwitchToEmbyServerCommand { get; }
    public bool HasLocalServer => _main.HasLocalServer;
    public bool IsLocalServerActive => _main.IsLocalServerActive;
    public bool HasEmbyProfile => _main.HasEmbyServerProfile;
    public string LocalServerStatusText => _main.HasLocalServer
        ? (_main.IsLocalServerActive
            ? $"Active · {_main.ServerDisplayName} ({App.Server.BaseUrl})"
            : $"Configured at {App.Server.BaseUrl} · not currently active")
        : "Not set up yet — create one from the connection screen.";
    public string ServerModeText => _main.IsLocalServerActive ? "Local Server" : "Emby Server";

    public void Refresh()
    {
        var activeId = _main.Connection.Profile?.Id;
        var connected = _main.Connection.IsConnected;
        Accounts.Clear();
        foreach (var profile in _main.Settings.Current.Profiles
                     .OrderByDescending(p => p.Id == activeId)
                     .ThenByDescending(p => p.IsDefault)
                     .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            Accounts.Add(new UserAccountCard(profile, connected && profile.Id == activeId));

        if (_pendingRemoval is not null &&
            _main.Settings.Current.Profiles.All(p => p.Id != _pendingRemoval.Id))
        {
            _pendingRemoval = null;
            IsRemoveConfirmVisible = false;
            OnPropertyChanged(nameof(PendingRemovalName));
        }

        foreach (var name in new[]
                 {
                     nameof(HasAccounts), nameof(IsEmpty), nameof(HasLocalServer),
                     nameof(IsLocalServerActive), nameof(HasEmbyProfile),
                     nameof(LocalServerStatusText), nameof(ServerModeText)
                 })
            OnPropertyChanged(name);
        SwitchToLocalServerCommand.RaiseCanExecuteChanged();
        SwitchToEmbyServerCommand.RaiseCanExecuteChanged();
    }

    private async Task SwitchAsync(UserAccountCard card)
    {
        if (IsBusy) return;
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
        if (card.IsActive)
        {
            StatusMessage = $"Already connected to {card.Name}.";
            return;
        }

        IsBusy = true;
        StatusMessage = $"Connecting to {card.Name}…";
        var openSignIn = false;
        var switchError = string.Empty;
        var previousDefault = _main.Settings.Current.Profiles.FirstOrDefault(p => p.IsDefault)?.Id
                              ?? _main.Settings.Current.ActiveProfileId;
        var previousActive = _main.Settings.Current.ActiveProfileId;
        try
        {
            // Switching accounts also makes this the default connection; roll
            // back the selection if reconnect fails so the prior saved account
            // remains the active/default one.
            _main.Settings.SetDefaultProfile(card.Profile.Id);
            var result = await _main.Connection.ReconnectAsync(card.Profile);
            if (!result.Success)
            {
                if (previousDefault is not null)
                    _main.Settings.SetDefaultProfile(previousDefault);
                else if (previousActive is not null)
                    _main.Settings.SetActiveProfile(previousActive);
                if (result.Issue is AuthIssue.MissingCredential or AuthIssue.InvalidCredential or
                    AuthIssue.RevokedCredential or AuthIssue.ServerNotLinked or AuthIssue.Forbidden)
                {
                    openSignIn = true;
                    switchError = result.Issue == AuthIssue.InvalidCredential
                        ? "The saved credentials were rejected. Sign in again to reconnect."
                        : "This account needs to be signed in again.";
                }
                else
                {
                    switchError = result.Issue switch
                    {
                        AuthIssue.ServerUnreachable or AuthIssue.Timeout or AuthIssue.NetworkError =>
                            $"We couldn't reach {card.Name}. Your saved connection and credentials are safe.",
                        AuthIssue.TlsError => $"The secure connection to {card.Name} failed. Check the server address.",
                        AuthIssue.NotEmbyServer => $"The address for {card.Name} didn't respond as an Emby server.",
                        AuthIssue.ServerIdentityMismatch => $"The server at the saved address identifies as a different Emby server than {card.Name}.",
                        _ => $"{card.Name} isn't responding right now. Please try again."
                    };
                }
                return;
            }

            await _main.Connection.RefreshServerInformationAsync();
            Refresh();
            await _main.OnConnectedAsync(preferHome: true);
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Users", "Account switch failed: " + ex.Message);
            switchError = "We couldn't switch accounts. Please try again.";
        }
        finally
        {
            IsBusy = false;
            if (!string.IsNullOrWhiteSpace(switchError)) ErrorMessage = switchError;
            StatusMessage = string.Empty;
            Refresh();
        }

        if (openSignIn)
            _main.OpenSetupForReauthenticate(card.Profile, switchError);
    }

    private async Task RemoveAsync()
    {
        var profile = _pendingRemoval;
        if (profile is null || IsBusy) return;
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            if (_main.Connection.Profile?.Id == profile.Id)
                await _main.Connection.DisconnectAsync(revokeToken: false, clearSecrets: true);
            var removed = _main.Settings.RemoveProfile(profile.Id);
            if (!removed.Success)
            {
                ErrorMessage = "The saved connection could not be removed: " + (removed.Error ?? "storage error");
                return;
            }
            _main.Logger.Info("Users", $"Removed saved connection '{profile.Name}'.");
            StatusMessage = $"Removed {profile.Name}.";
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Users", "Could not remove the saved connection: " + ex.Message);
            ErrorMessage = "The saved connection could not be removed.";
        }
        finally
        {
            PendingRemovalName = string.Empty;
            _pendingRemoval = null;
            IsRemoveConfirmVisible = false;
            IsBusy = false;
            Refresh();
        }
    }

    private static void OnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }
}
