using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EmbyLauncher.App.Services.Remote;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Remote;
using QRCoder;

namespace EmbyLauncher.App.ViewModels;

public sealed class RemoteDeviceRow
{
    public RemoteDeviceRow(RemoteDeviceInfo device) => Device = device;
    public RemoteDeviceInfo Device { get; }
    public string Name => string.IsNullOrWhiteSpace(Device.DeviceName) ? Device.Client : Device.DeviceName;
    public string Address => Device.RemoteAddress;
    public string AuthText => Device.AuthMode switch
    {
        "emby" => "Emby account",
        "token" => "Saved Emby session",
        "pin" => "Legacy pairing PIN",
        _ => Device.AuthMode
    };
    public string UserText => string.IsNullOrWhiteSpace(Device.UserName)
        ? "Authenticated remote session"
        : "Emby user: " + Device.UserName;
    public string ConnectedText => "Connected " + Device.ConnectedAt.ToString("HH:mm:ss");
}

/// <summary>Backs the Emby Remote page; owns the in-process server lifecycle and QR/status display.</summary>
public sealed class RemoteViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly EmbyRemoteServer _server;
    private RemoteServerOptions _serverOptions;
    private X509Certificate2? _tlsCertificate;
    private readonly EmbyRemotePlaybackController _playbackController;
    private readonly LiveVideoPreviewService _livePreview;
    private readonly RemoteCommandRouter _commandRouter;
    private readonly RemoteKeyBindingStore _bindings;
    private readonly RemoteSessionStore _sessions;
    private string _statusText = "Stopped";
    private string _statusDetail = "Remote server is stopped.";
    private string _statusKind = "muted";
    private Brush _statusBrush = Frozen(0x8B, 0x94, 0x9E);
    private string _primaryUrl = string.Empty;
    private string _qrCaption = "Start the remote server to show a connection QR code.";
    private ImageSource? _qrCodeImage;
    private string _playbackText = "Nothing is playing on this PC.";
    private bool _isBusy;
    private bool _isInitialized;

    public RemoteViewModel(MainViewModel main)
    {
        _main = main;
        var remote = main.Settings.Current.Remote;
        if (string.IsNullOrWhiteSpace(remote.InstanceId))
        {
            remote.InstanceId = Guid.NewGuid().ToString("N");
            if (!main.Settings.Save().Success)
                main.Logger.Warning("Remote", "Could not save the remote instance id.");
        }

        var storePath = main.Settings.RemoteSessionsPath;
        _sessions = new RemoteSessionStore(storePath, main.Logger);
        var auth = new RemoteAuthService(main.Connection, main.Settings, main.Logger);
        _bindings = new RemoteKeyBindingStore(main.Settings.Current.Remote.KeyBindings);
        _playbackController = new EmbyRemotePlaybackController(main);
        _livePreview = new LiveVideoPreviewService(main);
        _commandRouter = new RemoteCommandRouter(main, _bindings, new WindowsInputInjector());
        if (string.IsNullOrWhiteSpace(remote.Pin))
        {
            var pinSave = main.Settings.Save();
            if (!pinSave.Success)
                main.Logger.Warning("Remote", "Could not generate/save the remote pairing PIN: " + pinSave.Error);
        }
        EnsureTlsCertificate();
        _serverOptions = new RemoteServerOptions
        {
            BindAddress = remote.BindAddress,
            Port = remote.Port,
            Pin = remote.Pin,
            InstanceId = remote.InstanceId,
            DiscoveryEnabled = remote.DiscoveryEnabled,
            SessionStorePath = storePath,
            UseTls = remote.UseTls,
            TlsCertificate = _tlsCertificate,
            AllowLegacyPinAuth = remote.AllowLegacyPinAuth
        };
        _server = new EmbyRemoteServer(_serverOptions, auth, _playbackController, _sessions, main.Logger,
            _commandRouter, _bindings, new EmbyRemoteLibraryController(main), _livePreview);

        _server.StatusChanged += (_, _) => OnUi(Refresh);
        _server.DevicesChanged += (_, _) => OnUi(Refresh);
        main.Settings.SettingsSaved += (_, _) => OnUi(() =>
        {
            _bindings.UpdateFromSettings(main.Settings.Current.Remote.KeyBindings);
        });

        StartCommand = new RelayCommand(async _ => await StartAsync(), _ => !IsRunning && !_isBusy);
        StopCommand = new RelayCommand(async _ => await StopAsync(), _ => !IsStopped || _isBusy);
        RefreshCommand = new RelayCommand(_ => { Refresh(); _ = RefreshPlaybackAsync(); });
        CopyAddressCommand = new RelayCommand(_ =>
        {
            try { Clipboard.SetText(string.IsNullOrWhiteSpace(PrimaryUrl) ? ServerAddress : PrimaryUrl); } catch { /* ignore */ }
        });
        RegeneratePinCommand = new RelayCommand(async _ => await RegeneratePinAsync(), _ => !_isBusy);
        DisconnectDeviceCommand = new RelayCommand(async id => await DisconnectDevice(id as string), _ => !_isBusy);
        Refresh();
    }

    public EmbyRemoteServer Server => _server;
    public RemoteKeyBindingStore KeyBindings => _bindings;
    public ObservableCollection<string> LanUrls { get; } = new();
    public ObservableCollection<RemoteDeviceRow> ConnectedDevices { get; } = new();

    public RelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand CopyAddressCommand { get; }
    public RelayCommand RegeneratePinCommand { get; }
    public RelayCommand DisconnectDeviceCommand { get; }

    public string? PairingInfoJson { get; private set; }
    public string QrPayload { get; private set; } = string.Empty;

    public bool IsEnabledSetting
    {
        get => _main.Settings.Current.Remote.Enabled;
        set
        {
            if (_main.Settings.Current.Remote.Enabled == value) return;
            _main.Settings.Current.Remote.Enabled = value;
            if (!SaveRemoteSettings("remote enabled state"))
            {
                _main.Settings.Current.Remote.Enabled = !value;
                OnPropertyChanged();
                return;
            }
            OnPropertyChanged();
            if (value) _ = StartAsync();
            else _ = StopAsync();
        }
    }

    public bool AllowLanAccess
    {
        get => _main.Settings.Current.Remote.LanAccessEnabled;
        set
        {
            var remote = _main.Settings.Current.Remote;
            if (remote.LanAccessEnabled == value) return;
            remote.LanAccessEnabled = value;
            remote.BindAddress = value ? "0.0.0.0" : "127.0.0.1";
            remote.UseTls = true;
            if (!SaveRemoteSettings("remote network settings"))
            {
                remote.LanAccessEnabled = !value;
                remote.BindAddress = value ? "127.0.0.1" : "0.0.0.0";
                OnPropertyChanged();
                return;
            }
            EnsureTlsCertificate();
            _serverOptions.BindAddress = remote.BindAddress;
            _serverOptions.UseTls = remote.UseTls;
            _serverOptions.TlsCertificate = _tlsCertificate;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SecurityText));
            OnPropertyChanged(nameof(ServerAddress));
            if (_server.IsRunning) _ = RestartAsync();
        }
    }

    public bool IsRunning => _server.Status == RemoteServerStatus.Running;
    public bool IsStopped => _server.Status == RemoteServerStatus.Stopped;
    public bool IsError => _server.Status == RemoteServerStatus.Error;
    public bool HasError => IsError && !string.IsNullOrWhiteSpace(_server.LastError ?? StatusDetail);
    public bool IsBusy => _isBusy;

    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public string StatusDetail { get => _statusDetail; private set => Set(ref _statusDetail, value); }
    public string StatusKind { get => _statusKind; private set => Set(ref _statusKind, value); }
    public Brush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }
    public string BindAddressText => _server.BindAddress;
    public string PortText => _server.Port.ToString();
    public string ServerAddress => $"{_server.BindAddress}:{_server.Port}";
    public string PrimaryUrl { get => _primaryUrl; private set => Set(ref _primaryUrl, value); }
    public ImageSource? QrCodeImage { get => _qrCodeImage; private set => Set(ref _qrCodeImage, value); }
    public string QrCaption { get => _qrCaption; private set => Set(ref _qrCaption, value); }
    public string PinText => _server.Pin;
    public string DiscoveryText
    {
        get
        {
            if (_main.Settings.Current.Remote.DiscoveryEnabled)
                return IsRunning ? $"LAN discovery active on UDP {_server.Port}" : "LAN discovery starts with the server";
            return "LAN discovery disabled";
        }
    }
    public string SecurityText => _main.Settings.Current.Remote.LanAccessEnabled
        ? "LAN access enabled with TLS. Pairing uses a generated per-install PIN or your Emby account; never expose this port to the internet."
        : "Loopback only (127.0.0.1). Enable LAN access to allow devices on your local network; LAN uses TLS with a protected self-signed certificate.";
    public string ConnectedDevicesSummary => ConnectedDevices.Count == 0
        ? "No devices connected"
        : ConnectedDevices.Count == 1 ? "1 device connected" : $"{ConnectedDevices.Count} devices connected";
    public bool HasConnectedDevices => ConnectedDevices.Count > 0;
    public bool NoConnectedDevices => !HasConnectedDevices;
    public string PlaybackText { get => _playbackText; private set => Set(ref _playbackText, value); }
    public string UserNameHint => string.IsNullOrWhiteSpace(_main.Connection.User?.Name)
        ? "The Android app signs in with your Emby username and password."
        : $"Sign in on Android with your Emby account ({_main.Connection.User!.Name}).";

    public async Task InitializeAsync()
    {
        if (_isInitialized) return;
        _isInitialized = true;
        if (_main.Settings.Current.Remote.Enabled)
            await _server.StartAsync();
        Refresh();
    }

    public async Task ShutdownAsync()
    {
        try { await _server.StopAsync(); } catch { /* best effort */ }
        try { _livePreview.Dispose(); } catch { /* best effort */ }
    }

    public async Task StartAsync()
    {
        if (_isBusy || _server.IsRunning) return;
        SetBusy(true);
        try
        {
            if (!_main.Settings.Current.Remote.Enabled)
            {
                _main.Settings.Current.Remote.Enabled = true;
                if (!SaveRemoteSettings("remote enabled state"))
                {
                    _main.Settings.Current.Remote.Enabled = false;
                    OnPropertyChanged(nameof(IsEnabledSetting));
                    return;
                }
                OnPropertyChanged(nameof(IsEnabledSetting));
            }
            await _server.StartAsync();
        }
        finally
        {
            SetBusy(false);
            Refresh();
        }
    }

    public async Task StopAsync()
    {
        if (_isBusy) return;
        SetBusy(true);
        try
        {
            if (_main.Settings.Current.Remote.Enabled)
            {
                _main.Settings.Current.Remote.Enabled = false;
                if (!SaveRemoteSettings("remote enabled state"))
                    _main.Settings.Current.Remote.Enabled = true;
                OnPropertyChanged(nameof(IsEnabledSetting));
            }
            await _server.StopAsync();
            _livePreview.Reset();
        }
        finally
        {
            SetBusy(false);
            Refresh();
        }
    }

    private bool SaveRemoteSettings(string what)
    {
        var result = _main.Settings.Save();
        if (result.Success) return true;
        var message = $"Could not save {what}: {result.Error}";
        _main.Logger.Warning("Remote", message);
        _main.ShowToast(message);
        return false;
    }

    public async Task RegeneratePinAsync()
    {
        if (_isBusy) return;
        SetBusy(true);
        try
        {
            var result = _main.Settings.RegenerateRemotePin();
            if (!result.Success)
            {
                _main.ShowToast(result.Error ?? "Could not regenerate the pairing PIN.");
                return;
            }
            _serverOptions.Pin = _main.Settings.Current.Remote.Pin;
            OnPropertyChanged(nameof(PinText));
            _main.Logger.Info("Remote", "Pairing PIN regenerated via the Remote page.");
            _main.ShowToast("Pairing PIN regenerated. Show the new QR code to the Android app.");
        }
        finally
        {
            SetBusy(false);
            Refresh();
        }
    }

    public async Task DisconnectDevice(string? connectionId)
    {
        if (string.IsNullOrWhiteSpace(connectionId) || _isBusy) return;
        SetBusy(true);
        try
        {
            var disconnected = await _server.DisconnectDeviceAsync(connectionId).ConfigureAwait(false);
            if (disconnected)
            {
                _main.Logger.Info("Remote", $"Disconnected remote device {connectionId}.");
                _main.ShowToast("Device disconnected.");
            }
        }
        finally
        {
            SetBusy(false);
            Refresh();
        }
    }

    private void UpdatePairingInfo()
    {
        if (!IsRunning)
        {
            PairingInfoJson = null;
            QrPayload = string.Empty;
            return;
        }
        try
        {
            var info = _server.GetPairingInfo();
            var options = new JsonSerializerOptions { WriteIndented = true };
            PairingInfoJson = JsonSerializer.Serialize(info, options);
            QrPayload = PairingInfoJson;
        }
        catch (Exception ex)
        {
            _main.Logger.Debug("Remote", $"Could not build pairing info: {ex.Message}");
            PairingInfoJson = null;
            QrPayload = string.Empty;
        }
    }

    private void EnsureTlsCertificate()
    {
        if (!_main.Settings.Current.Remote.UseTls) return;
        if (_tlsCertificate is { HasPrivateKey: true } && _tlsCertificate.NotAfter > DateTime.Now.AddDays(7)) return;
        try
        {
            _tlsCertificate = RemoteTlsCertificateStore.GetOrCreate(
                _main.Settings.CredentialsDirectory, _main.Logger);
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Remote", "Could not prepare remote TLS certificate: " + ex.Message);
        }
    }

    private async Task RestartAsync()
    {
        try
        {
            await _server.StopAsync();
            await _server.StartAsync();
        }
        finally
        {
            Refresh();
        }
    }

    public void Refresh()
    {
        var status = _server.Status;
        var (text, kind, brush) = status switch
        {
            RemoteServerStatus.Running => ("Running", "ok", Frozen(0x3F, 0xB9, 0x50)),
            RemoteServerStatus.Starting => ("Starting...", "accent", Frozen(0x3F, 0x8E, 0xFF)),
            RemoteServerStatus.Stopping => ("Stopping...", "accent", Frozen(0x3F, 0x8E, 0xFF)),
            RemoteServerStatus.Error => ("Error", "error", Frozen(0xF8, 0x51, 0x49)),
            _ => ("Stopped", "muted", Frozen(0x8B, 0x94, 0x9E))
        };
        StatusText = text;
        StatusKind = kind;
        StatusBrush = brush;
        StatusDetail = status == RemoteServerStatus.Error
            ? _server.LastError ?? _server.StatusMessage
            : _server.StatusMessage;

        LanUrls.Clear();
        foreach (var endpoint in _server.GetLanEndpoints())
            LanUrls.Add(endpoint.Url);
        PrimaryUrl = LanUrls.FirstOrDefault() ?? string.Empty;

        ConnectedDevices.Clear();
        foreach (var device in _server.GetConnectedDevices())
            ConnectedDevices.Add(new RemoteDeviceRow(device));
        OnPropertyChanged(nameof(HasConnectedDevices));
        OnPropertyChanged(nameof(NoConnectedDevices));
        OnPropertyChanged(nameof(ConnectedDevicesSummary));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsStopped));
        OnPropertyChanged(nameof(IsError));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(PortText));
        OnPropertyChanged(nameof(ServerAddress));
        OnPropertyChanged(nameof(DiscoveryText));
        OnPropertyChanged(nameof(PinText));
        OnPropertyChanged(nameof(AllowLanAccess));
        OnPropertyChanged(nameof(SecurityText));
        OnPropertyChanged(nameof(UserNameHint));
        OnPropertyChanged(nameof(QrPayload));
        OnPropertyChanged(nameof(PairingInfoJson));
        UpdatePairingInfo();
        UpdateQrCode();
        StartCommand.RaiseCanExecuteChanged();
        StopCommand.RaiseCanExecuteChanged();
        RegeneratePinCommand.RaiseCanExecuteChanged();
        DisconnectDeviceCommand.RaiseCanExecuteChanged();
    }

    private void UpdateQrCode()
    {
        if (!IsRunning || string.IsNullOrWhiteSpace(QrPayload))
        {
            QrCodeImage = null;
            QrCaption = IsRunning
                ? "Pairing information is not available yet."
                : "Start the remote server to show a connection QR code.";
            return;
        }
        try
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(QrPayload, QRCodeGenerator.ECCLevel.M);
            var png = new PngByteQRCode(data).GetGraphic(8);
            using var stream = new MemoryStream(png);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            QrCodeImage = image;
            var address = _server.GetLanEndpoints().FirstOrDefault()?.Address ?? "127.0.0.1";
            QrCaption = $"QR contains the receiver address, ID, protocol version and pairing PIN for {address}:{PortText}. Scan it with the Emby Remote Android app.";
        }
        catch (Exception ex)
        {
            _main.Logger.Debug("Remote", $"QR code could not be generated: {ex.Message}");
            QrCodeImage = null;
            QrCaption = "QR code unavailable.";
        }
    }

    private async Task RefreshPlaybackAsync()
    {
        try
        {
            var state = await _playbackController.GetStateAsync();
            PlaybackText = state.HasMedia
                ? $"{(state.IsPaused ? "Paused" : state.IsPlaying ? "Playing" : "Stopped")}: {state.Title}" +
                  (string.IsNullOrWhiteSpace(state.Subtitle) ? string.Empty : $" · {state.Subtitle}")
                : "Nothing is playing on this PC.";
        }
        catch (Exception ex)
        {
            _main.Logger.Debug("Remote", $"Could not refresh remote playback status: {ex.Message}");
        }
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        OnPropertyChanged(nameof(IsBusy));
        StartCommand.RaiseCanExecuteChanged();
        StopCommand.RaiseCanExecuteChanged();
    }

    private void OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
