using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using EmbyLauncher.App.Services;
using EmbyLauncher.Server;
using EmbyLauncher.Server.Models;

namespace EmbyLauncher.App.ViewModels;

public sealed class StandaloneServerLibraryRow
{
    public LibraryDto Library { get; }
    public string Name => Library.Name;
    public string Type => Library.Type;
    public string FolderText { get; set; } = string.Empty;
    public int ItemCount { get; set; }
    public string ScanText { get; set; } = "Not scanned";
    public StandaloneServerLibraryRow(LibraryDto library) => Library = library;
}

/// <summary>
/// Integrated in-app control panel for the independently running standalone
/// server engine. All state comes from <see cref="ServerManager"/> and its
/// /api/v1 endpoints — no engine lifetime is tied to this ViewModel or view.
/// </summary>
public sealed class ServerDashboardViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly ServerManager _manager;
    private readonly DispatcherTimer _pollTimer;
    private string _libraryName = "Movies";
    private string _libraryType = "movies";
    private string _statusText = string.Empty;
    private string _error = string.Empty;
    private bool _busy;
    private bool _isRunning;
    private bool _isInitialized;

    public ServerDashboardViewModel(MainViewModel main)
    {
        _main = main;
        _manager = App.Server;
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _pollTimer.Tick += async (_, _) => await RefreshAsync();

        StartCommand = new RelayCommand(async _ => await SetRunningAsync(true), _ => !Busy && IsInitialized && !IsRunning);
        StopCommand = new RelayCommand(async _ => await SetRunningAsync(false), _ => !Busy && IsRunning);
        RestartCommand = new RelayCommand(async _ => await RestartAsync(), _ => !Busy && IsInitialized);
        RefreshCommand = new RelayCommand(async _ => await RefreshAsync(), _ => !Busy);
        CopyAddressCommand = new RelayCommand(_ => CopyAddress(), _ => IsInitialized);
        AddFoldersCommand = new RelayCommand(_ => AddFolders(), _ => !Busy && IsInitialized);
        RemoveFolderCommand = new RelayCommand(async obj =>
        {
            if (obj is RegisteredFolderDto folder) await RemoveFolderAsync(folder);
        }, _ => !Busy && IsInitialized);
        CreateLibraryCommand = new RelayCommand(async _ => await CreateLibraryAsync(), _ => !Busy && IsInitialized);
        DeleteLibraryCommand = new RelayCommand(async obj =>
        {
            if (obj is StandaloneServerLibraryRow row) await DeleteLibraryAsync(row.Library);
        }, _ => !Busy && IsInitialized);
        ScanLibraryCommand = new RelayCommand(async obj =>
        {
            if (obj is StandaloneServerLibraryRow row) await ScanLibraryAsync(row.Library);
        }, _ => !Busy && IsInitialized);
        GenerateArtworkCommand = new RelayCommand(async obj =>
        {
            if (obj is StandaloneServerLibraryRow row) await GenerateArtworkAsync(row.Library);
        }, _ => !Busy && IsInitialized);
        OpenSetupCommand = new RelayCommand(_ => _main.OpenServerSetup());
        BackCommand = new RelayCommand(_ => _main.ReturnFromSetup());
    }

    public bool IsInitialized { get => _isInitialized; private set { if (Set(ref _isInitialized, value)) RaiseCommands(); } }
    public bool IsRunning { get => _isRunning; private set { if (Set(ref _isRunning, value)) { OnPropertyChanged(nameof(StatusKind)); RaiseCommands(); } } }
    public string StatusKind => IsRunning ? "ok" : "warn";
    public bool Busy { get => _busy; private set { if (Set(ref _busy, value)) RaiseCommands(); } }

    private void RaiseCommands()
    {
        StartCommand?.RaiseCanExecuteChanged();
        StopCommand?.RaiseCanExecuteChanged();
        RestartCommand?.RaiseCanExecuteChanged();
        RefreshCommand?.RaiseCanExecuteChanged();
        CopyAddressCommand?.RaiseCanExecuteChanged();
        AddFoldersCommand?.RaiseCanExecuteChanged();
        RemoveFolderCommand?.RaiseCanExecuteChanged();
        CreateLibraryCommand?.RaiseCanExecuteChanged();
        DeleteLibraryCommand?.RaiseCanExecuteChanged();
        ScanLibraryCommand?.RaiseCanExecuteChanged();
        GenerateArtworkCommand?.RaiseCanExecuteChanged();
        OpenSetupCommand?.RaiseCanExecuteChanged();
        BackCommand?.RaiseCanExecuteChanged();
    }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public string Error { get => _error; private set => Set(ref _error, value); }

    public string ServerName => IsInitialized ? _manager.Config.ServerName : "Not initialized";
    public string ServerIdentity => IsInitialized ? _manager.Config.ServerId : string.Empty;
    public string LocalAddress => IsInitialized ? _manager.BaseUrl : string.Empty;
    public string LanAddresses => IsInitialized ? string.Join("   ", _manager.Info.LanAddresses) : string.Empty;
    public int Port => _manager.Config.Port;
    public string NetworkScope => _manager.Config.LocalNetworkOnly ? "Local network only" : "Unrestricted (LAN)";
    public string DataDirectory => System.IO.Path.GetFullPath(System.IO.Path.Combine(App.Storage.RootDirectory, "server"));
    public string DatabaseSizeText => FormatDbSize();
    public string ArtworkCountText => FormatArtworkCount();

    public string LibraryName { get => _libraryName; set => Set(ref _libraryName, value); }
    public string LibraryType { get => _libraryType; set => Set(ref _libraryType, value); }
    public string[] LibraryTypes { get; } = { "movies", "tvshows", "music", "othervideos" };

    public ObservableCollection<RegisteredFolderDto> Folders { get; } = new();
    public ObservableCollection<StandaloneServerLibraryRow> Libraries { get; } = new();
    public ObservableCollection<ScanProgressDto> Scans { get; } = new();
    public bool HasNoFolders => Folders.Count == 0;
    public bool HasNoLibraries => Libraries.Count == 0;

    public RelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand RestartCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand CopyAddressCommand { get; }
    public RelayCommand AddFoldersCommand { get; }
    public RelayCommand RemoveFolderCommand { get; }
    public RelayCommand CreateLibraryCommand { get; }
    public RelayCommand DeleteLibraryCommand { get; }
    public RelayCommand ScanLibraryCommand { get; }
    public RelayCommand GenerateArtworkCommand { get; }
    public RelayCommand OpenSetupCommand { get; }
    public RelayCommand BackCommand { get; }

    public void Refresh()
    {
        IsInitialized = _manager.Config.Initialized;
        IsRunning = _manager.IsRunning;
        StatusText = IsRunning ? "Running" : (IsInitialized ? "Stopped" : "Not initialized");
        foreach (var name in new[]
                 {
                     nameof(ServerName), nameof(ServerIdentity), nameof(LocalAddress), nameof(LanAddresses),
                     nameof(Port), nameof(NetworkScope), nameof(DataDirectory), nameof(DatabaseSizeText),
                     nameof(ArtworkCountText)
                 })
            OnPropertyChanged(name);
        if (IsInitialized && IsRunning) _ = RefreshAsync();
        else if (!IsRunning) _pollTimer.Stop();
    }

    private async Task RefreshAsync()
    {
        if (!_manager.IsRunning || !_manager.Config.Initialized)
        {
            IsRunning = false;
            StatusText = _manager.Config.Initialized ? "Stopped" : "Not initialized";
            _pollTimer.Stop();
            return;
        }
        var token = _manager.EnsureLocalAdminToken();
        try
        {
            var folderData = await _manager.GetAsync<FolderListDto>("/api/v1/folders", token);
            var libraryData = await _manager.GetAsync<LibraryListDto>("/api/v1/libraries", token);
            var scanData = await _manager.GetAsync<ScanListDto>("/api/v1/scans", token);

            Folders.Clear();
            foreach (var f in folderData.Folders) Folders.Add(f);

            ScanProgressDto? LatestScan(LibraryDto lib) =>
                scanData.Scans.Where(s => s.LibraryId == lib.Id)
                    .OrderByDescending(s => s.StartedAt).FirstOrDefault();

            var rows = new List<StandaloneServerLibraryRow>();
            foreach (var lib in libraryData.Libraries)
            {
                var row = new StandaloneServerLibraryRow(lib)
                {
                    FolderText = string.Join(", ", lib.FolderIds
                        .Select(id => folderData.Folders.FirstOrDefault(f => f.Id == id)?.Name)
                        .Where(n => !string.IsNullOrWhiteSpace(n)))
                };
                var items = await _manager.GetAsync<ItemsResponseDto>(
                    "/api/v1/items?libraryId=" + Uri.EscapeDataString(lib.Id) + "&limit=1", token);
                row.ItemCount = items.TotalCount;
                var scan = LatestScan(lib);
                row.ScanText = scan is null
                    ? "Not scanned"
                    : scan.Completed
                        ? $"{scan.Status} · {scan.FilesProcessed} files · {scan.Errors} errors"
                        : $"Scanning… {scan.FilesProcessed}/{scan.FilesDiscovered}";
                rows.Add(row);
            }
            Libraries.Clear();
            foreach (var row in rows) Libraries.Add(row);

            Scans.Clear();
            foreach (var scan in scanData.Scans.Take(12)) Scans.Add(scan);

            if (scanData.Scans.Any(s => !s.Completed)) _pollTimer.Start();
            else _pollTimer.Stop();

            IsRunning = true;
            IsInitialized = true;
            StatusText = "Running";
            Error = string.Empty;
            foreach (var name in new[]
                     {
                         nameof(LocalAddress), nameof(LanAddresses), nameof(DatabaseSizeText),
                         nameof(ArtworkCountText), nameof(HasNoFolders), nameof(HasNoLibraries)
                     })
                OnPropertyChanged(name);
        }
        catch (Exception ex)
        {
            Error = "Could not query server status: " + ex.Message;
        }
    }

    private async Task SetRunningAsync(bool start)
    {
        Error = string.Empty;
        Busy = true;
        try
        {
            if (start)
            {
                _manager.Start();
                StatusText = "Running";
            }
            else
            {
                _manager.Stop();
                _pollTimer.Stop();
                Folders.Clear();
                Libraries.Clear();
                Scans.Clear();
                StatusText = "Stopped";
            }
            IsRunning = _manager.IsRunning;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Error = (start ? "Could not start server: " : "Could not stop server: ") + ex.Message;
        }
        finally { Busy = false; }
    }

    private async Task RestartAsync()
    {
        Error = string.Empty;
        Busy = true;
        try
        {
            _manager.Stop();
            _pollTimer.Stop();
            _manager.Start();
            IsRunning = _manager.IsRunning;
            StatusText = IsRunning ? "Running" : "Stopped";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Error = "Could not restart server: " + ex.Message;
        }
        finally { Busy = false; }
    }

    private void CopyAddress()
    {
        if (string.IsNullOrWhiteSpace(LocalAddress)) return;
        try
        {
            Clipboard.SetText(LocalAddress);
            _main.ShowToast("Server address copied: " + LocalAddress);
        }
        catch (Exception ex)
        {
            Error = "Could not copy address: " + ex.Message;
        }
    }

    private void AddFolders()
    {
        Error = string.Empty;
        var paths = ServerFolderPicker.PickFolders(System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle);
        if (paths.Count == 0) return;
        Busy = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var token = _manager.EnsureLocalAdminToken();
                foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var name = System.IO.Path.GetFileName(path.TrimEnd(System.IO.Path.DirectorySeparatorChar,
                        System.IO.Path.AltDirectorySeparatorChar));
                    await _manager.PostAsync<RegisteredFolderDto>("/api/v1/folders",
                        new FolderRequest { Name = string.IsNullOrWhiteSpace(name) ? path : name, Reference = path, Kind = "path" },
                        token);
                }
            }
            catch (Exception ex) { SetError(ex.Message); }
            finally { SetBusy(false); _ = RefreshAsync(); }
        });
    }

    private async Task RemoveFolderAsync(RegisteredFolderDto folder)
    {
        Error = string.Empty;
        Busy = true;
        try
        {
            await _manager.SendAsync<object>(HttpMethod.Delete,
                "/api/v1/folders/" + Uri.EscapeDataString(folder.Id), null, _manager.EnsureLocalAdminToken());
            await RefreshAsync();
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { Busy = false; }
    }

    private async Task CreateLibraryAsync()
    {
        Error = string.Empty;
        var ids = Folders.Select(f => f.Id).ToList();
        if (string.IsNullOrWhiteSpace(LibraryName) || ids.Count == 0)
        {
            Error = "Enter a library name and register at least one folder first.";
            return;
        }
        Busy = true;
        try
        {
            var token = _manager.EnsureLocalAdminToken();
            await _manager.PostAsync<LibraryDto>("/api/v1/libraries",
                new LibraryRequest { Name = LibraryName.Trim(), Type = LibraryType, FolderIds = ids }, token);
            await RefreshAsync();
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { Busy = false; }
    }

    private async Task DeleteLibraryAsync(LibraryDto library)
    {
        Error = string.Empty;
        Busy = true;
        try
        {
            await _manager.SendAsync<object>(HttpMethod.Delete,
                "/api/v1/libraries/" + Uri.EscapeDataString(library.Id), null, _manager.EnsureLocalAdminToken());
            await RefreshAsync();
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { Busy = false; }
    }

    private async Task ScanLibraryAsync(LibraryDto library)
    {
        Error = string.Empty;
        Busy = true;
        try
        {
            await _manager.PostAsync<ScanProgressDto>(
                "/api/v1/libraries/" + Uri.EscapeDataString(library.Id) + "/scan", null,
                _manager.EnsureLocalAdminToken());
            await RefreshAsync();
            _pollTimer.Start();
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { Busy = false; }
    }

    private async Task GenerateArtworkAsync(LibraryDto library)
    {
        Error = string.Empty;
        Busy = true;
        try
        {
            await _manager.PostAsync<ArtworkJobDto>(
                "/api/v1/libraries/" + Uri.EscapeDataString(library.Id) + "/artwork", new { },
                _manager.EnsureLocalAdminToken());
            _main.ShowToast("Manual landscape/portrait artwork generation started.");
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { Busy = false; }
    }

    private void SetError(string message) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => Error = message));
    private void SetBusy(bool value) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => Busy = value));

    private string FormatDbSize()
    {
        try
        {
            var db = System.IO.Path.Combine(DataDirectory, "server.db");
            return System.IO.File.Exists(db)
                ? $"{new System.IO.FileInfo(db).Length / 1024.0:F1} KB"
                : "No database file";
        }
        catch { return "Unavailable"; }
    }

    private string FormatArtworkCount()
    {
        try
        {
            var dir = System.IO.Path.Combine(DataDirectory, "artwork");
            return System.IO.Directory.Exists(dir)
                ? $"{System.IO.Directory.EnumerateFiles(dir, "*.jpg").Count()} image(s)"
                : "0 images";
        }
        catch { return "Unavailable"; }
    }
}
