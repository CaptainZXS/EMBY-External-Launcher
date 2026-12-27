using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using EmbyLauncher.Server.Models;

namespace EmbyLauncher.Server.Ui;

public enum CreationStep
{
    Account,
    Initializing,
    Folders,
    Library,
    Scanning,
    Done
}

public sealed class CreationFolderItem : INotifyPropertyChanged
{
    private bool _selected = true;
    public RegisteredFolderDto Folder { get; }
    public string Name => Folder.Name;
    public string Reference => Folder.Reference;
    public bool Selected
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; OnPropertyChanged(); } }
    }
    public CreationFolderItem(RegisteredFolderDto folder) => Folder = folder;
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Wizard state for creating a standalone server from the Windows app.</summary>
public sealed class ServerCreationViewModel : INotifyPropertyChanged
{
    private readonly ServerManager _manager;
    private readonly Action<bool, string, string, string> _onFinished;
    private readonly bool _existingServer;
    private CreationStep _step = CreationStep.Account;
    private string _serverName = "My Media Server";
    private string _username = "admin";
    private string _password = string.Empty;
    private string _confirmPassword = string.Empty;
    private string _error = string.Empty;
    private string _status = string.Empty;
    private bool _busy;
    private string _libraryName = "Movies";
    private string _libraryType = "movies";
    private string? _token;
    private string _scanSummary = string.Empty;
    private int _filesDiscovered, _filesProcessed, _filesRemaining, _errors;
    private string _currentLibrary = string.Empty;
    private bool _scanCompleted;

    public ServerCreationViewModel(ServerManager manager, Action<bool, string, string, string> onFinished,
        bool existingServer = false)
    {
        _manager = manager;
        _onFinished = onFinished;
        _existingServer = existingServer;
        if (existingServer)
        {
            _serverName = manager.Config.ServerName;
            _username = string.Empty;
        }
        AddFoldersCommand = new RelayCommand(_ => AddFolders(), _ => !Busy);
        CreateLibraryCommand = new RelayCommand(async _ => await CreateLibraryAndScanAsync(), _ => !Busy);
        NextAccountCommand = new RelayCommand(async _ => await InitializeAsync(), _ => !Busy);
        FinishCommand = new RelayCommand(_ => Finish(), _ => Step == CreationStep.Done || Step == CreationStep.Folders);
        SkipLibraryCommand = new RelayCommand(_ => Finish(), _ => Step == CreationStep.Library);
        BackCommand = new RelayCommand(_ => GoBack(), _ => !Busy && Step is CreationStep.Folders or CreationStep.Library);
        RemoveFolderCommand = new RelayCommand(obj =>
        {
            if (obj is CreationFolderItem item) _ = RemoveFolderAsync(item);
        }, _ => !Busy);
    }

    public CreationStep Step
    {
        get => _step;
        private set { if (_step == value) return; _step = value; OnPropertyChanged(); NotifySteps(); }
    }
    public bool IsAccountStep => Step == CreationStep.Account;
    public bool IsInitializingStep => Step == CreationStep.Initializing;
    public bool IsFoldersStep => Step == CreationStep.Folders;
    public bool IsLibraryStep => Step == CreationStep.Library;
    public bool IsScanningStep => Step == CreationStep.Scanning;
    public bool IsDoneStep => Step == CreationStep.Done;

    public string ServerName { get => _serverName; set { if (Set(ref _serverName, value)) OnPropertyChanged(nameof(CanSubmitAccount)); } }
    public string Username { get => _username; set { if (Set(ref _username, value)) OnPropertyChanged(nameof(CanSubmitAccount)); } }
    public string Password { get => _password; set { if (Set(ref _password, value)) OnPropertyChanged(nameof(CanSubmitAccount)); } }
    public string ConfirmPassword { get => _confirmPassword; set { if (Set(ref _confirmPassword, value)) OnPropertyChanged(nameof(CanSubmitAccount)); } }
    public bool IsExistingServer => _existingServer;
    public string AccountActionLabel => _existingServer
        ? "Sign in and manage folders →"
        : "Create and initialize server →";
    public bool CanSubmitAccount => !Busy && !string.IsNullOrWhiteSpace(ServerName) &&
        Username.Trim().Length >= 3 &&
        (_existingServer
            ? Password.Length > 0
            : Password.Length >= 8 && Password == ConfirmPassword);

    public string Error { get => _error; private set => Set(ref _error, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool Busy { get => _busy; private set { if (Set(ref _busy, value)) { OnPropertyChanged(nameof(CanSubmitAccount)); CommandManager.InvalidateRequerySuggested(); } } }
    public string LibraryName { get => _libraryName; set => Set(ref _libraryName, value); }
    public string LibraryType { get => _libraryType; set => Set(ref _libraryType, value); }
    public string[] LibraryTypes { get; } = { "movies", "tvshows", "music", "othervideos" };
    public string ScanSummary { get => _scanSummary; private set => Set(ref _scanSummary, value); }
    public string CurrentLibrary { get => _currentLibrary; private set => Set(ref _currentLibrary, value); }
    public int FilesDiscovered { get => _filesDiscovered; private set => Set(ref _filesDiscovered, value); }
    public int FilesProcessed { get => _filesProcessed; private set => Set(ref _filesProcessed, value); }
    public int FilesRemaining { get => _filesRemaining; private set => Set(ref _filesRemaining, value); }
    public int Errors { get => _errors; private set => Set(ref _errors, value); }
    public bool ScanCompleted { get => _scanCompleted; private set => Set(ref _scanCompleted, value); }
    public string ServerIdentity => _manager.Info.ServerId;
    public string ServerAddress => _manager.BaseUrl;
    public string LanAddresses => string.Join("   ", _manager.Info.LanAddresses);

    public ObservableCollection<CreationFolderItem> Folders { get; } = new();
    public bool HasFolders => Folders.Count > 0;
    public int SelectedFolderCount => Folders.Count(f => f.Selected);
    public string SelectedFolderText => $"{SelectedFolderCount} of {Folders.Count} folder(s) selected";

    public ICommand NextAccountCommand { get; }
    public ICommand AddFoldersCommand { get; }
    public ICommand RemoveFolderCommand { get; }
    public ICommand CreateLibraryCommand { get; }
    public ICommand SkipLibraryCommand { get; }
    public ICommand FinishCommand { get; }
    public ICommand BackCommand { get; }

    private async Task InitializeAsync()
    {
        Error = string.Empty;
        if (!CanSubmitAccount) return;
        Busy = true;
        Step = CreationStep.Initializing;
        Status = "Generating server identity, initializing database, administrator account and API…";
        try
        {
            AuthResponseDto auth;
            if (_existingServer)
            {
                _manager.Start();
                auth = await _manager.PostAsync<AuthResponseDto>("/api/v1/auth/login",
                    new LoginRequest { Username = Username.Trim(), Password = Password });
            }
            else
            {
                auth = await _manager.CreateServerAsync(ServerName.Trim(), Username.Trim(), Password);
            }
            _token = auth.Token;
            Status = $"Server '{auth.Server.ServerName}' is running at {_manager.BaseUrl} (ID {auth.Server.ServerId}).";
            await RefreshFoldersAsync();
            Step = CreationStep.Folders;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Step = CreationStep.Account;
        }
        finally { Busy = false; OnPropertyChanged(nameof(ServerIdentity)); OnPropertyChanged(nameof(ServerAddress)); OnPropertyChanged(nameof(LanAddresses)); }
    }

    private async Task RefreshFoldersAsync()
    {
        if (string.IsNullOrWhiteSpace(_token)) return;
        var data = await _manager.GetAsync<FolderListDto>("/api/v1/folders", _token);
        Folders.Clear();
        foreach (var folder in data.Folders)
            Folders.Add(new CreationFolderItem(folder));
        NotifyFolders();
    }

    private void AddFolders()
    {
        Error = string.Empty;
        var paths = NativeFolderPicker.PickFolders(System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle);
        if (paths.Count == 0) return;
        Busy = true;
        try
        {
            foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(name)) name = path;
                var folder = _manager.PostAsync<RegisteredFolderDto>("/api/v1/folders",
                    new FolderRequest { Name = name, Reference = path, Kind = "path" }, _token).GetAwaiter().GetResult();
                Folders.Add(new CreationFolderItem(folder));
            }
            NotifyFolders();
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { Busy = false; }
    }

    private async Task RemoveFolderAsync(CreationFolderItem item)
    {
        try
        {
            await _manager.SendAsync<object>(System.Net.Http.HttpMethod.Delete,
                "/api/v1/folders/" + Uri.EscapeDataString(item.Folder.Id), null, _token);
            Folders.Remove(item);
            NotifyFolders();
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    private async Task CreateLibraryAndScanAsync()
    {
        Error = string.Empty;
        var ids = Folders.Where(f => f.Selected).Select(f => f.Folder.Id).ToList();
        if (string.IsNullOrWhiteSpace(LibraryName) || ids.Count == 0)
        {
            Error = "Enter a library name and select at least one registered folder.";
            return;
        }
        Busy = true;
        try
        {
            var library = await _manager.PostAsync<LibraryDto>("/api/v1/libraries",
                new LibraryRequest { Name = LibraryName.Trim(), Type = LibraryType, FolderIds = ids }, _token);
            var scan = await _manager.PostAsync<ScanProgressDto>(
                "/api/v1/libraries/" + Uri.EscapeDataString(library.Id) + "/scan", null, _token);
            CurrentLibrary = library.Name;
            Step = CreationStep.Scanning;
            await PollScanAsync(scan.ScanId);
            Step = CreationStep.Done;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Step = CreationStep.Library;
        }
        finally { Busy = false; }
    }

    private async Task PollScanAsync(string scanId)
    {
        while (true)
        {
            var progress = await _manager.GetAsync<ScanProgressDto>("/api/v1/scans/" + Uri.EscapeDataString(scanId), _token);
            CurrentLibrary = progress.CurrentLibrary;
            FilesDiscovered = progress.FilesDiscovered;
            FilesProcessed = progress.FilesProcessed;
            FilesRemaining = progress.FilesRemaining;
            Errors = progress.Errors;
            ScanCompleted = progress.Completed;
            ScanSummary = progress.Status switch
            {
                "completed" => $"Scan complete — {progress.FilesProcessed} file(s) indexed.",
                "completed_with_errors" => $"Scan finished with {progress.Errors} error(s).",
                "failed" => "Scan failed: " + (progress.ErrorDetails.FirstOrDefault() ?? "unknown error"),
                _ => $"Scanning {progress.CurrentLibrary}… {progress.FilesProcessed}/{progress.FilesDiscovered}"
            };
            if (progress.Completed) return;
            await Task.Delay(600);
        }
    }

    private void GoBack()
    {
        Error = string.Empty;
        if (Step == CreationStep.Folders) Step = CreationStep.Account;
        else if (Step == CreationStep.Library) Step = CreationStep.Folders;
    }

    private void Finish()
    {
        var username = Username.Trim();
        _onFinished(true, _manager.BaseUrl, username, Password);
        _password = string.Empty;
        _confirmPassword = string.Empty;
        System.Windows.Application.Current?.Windows.OfType<ServerCreationWindow>().FirstOrDefault()?.Close();
    }

    private void NotifyFolders()
    {
        OnPropertyChanged(nameof(Folders));
        OnPropertyChanged(nameof(HasFolders));
        OnPropertyChanged(nameof(SelectedFolderCount));
        OnPropertyChanged(nameof(SelectedFolderText));
    }

    private void NotifySteps()
    {
        foreach (var name in new[] { nameof(IsAccountStep), nameof(IsInitializingStep), nameof(IsFoldersStep),
                     nameof(IsLibraryStep), nameof(IsScanningStep), nameof(IsDoneStep), nameof(CanSubmitAccount) })
            OnPropertyChanged(name);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;
    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }
    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
}
