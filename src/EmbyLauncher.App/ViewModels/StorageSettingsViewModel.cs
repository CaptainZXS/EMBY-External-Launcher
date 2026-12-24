using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App.ViewModels;

public sealed class StorageOption
{
    public StorageOption(string id, string label) { Id = id; Label = label; }
    public string Id { get; }
    public string Label { get; }
    public override string ToString() => Label;
}

public sealed class StorageTreeRow : ObservableObject
{
    private readonly Action<string, bool>? _onSelectionChanged;
    private bool _isExpanded;
    private bool _isSelected;

    public StorageTreeRow(StorageFolderNode? folder, StorageItemRecord? file, int depth,
        Action<string, bool>? onSelectionChanged = null)
    {
        Folder = folder;
        File = file;
        Depth = depth;
        _onSelectionChanged = onSelectionChanged;
        _isExpanded = folder is not null && folder.IsLibraryRoot;
    }

    public StorageFolderNode? Folder { get; }
    public StorageItemRecord? File { get; }
    public bool IsFolder => Folder is not null;
    public int Depth { get; }
    public Thickness Indent => new(10 + Depth * 18, 0, 0, 0);

    public bool IsExpanded
    {
        get => _isExpanded;
        set { if (IsFolder && Set(ref _isExpanded, value)) OnPropertyChanged(nameof(Glyph)); }
    }

    public bool IsSelected
    {
        get => File is not null && _isSelected;
        set
        {
            if (File is null) return;
            if (!Set(ref _isSelected, value)) return;
            _onSelectionChanged?.Invoke(File.Id, value);
        }
    }

    public string Key => Folder?.Key ?? File?.Id ?? string.Empty;
    public string Name => Folder?.Name ?? File?.Name ?? string.Empty;
    public string SizeText => Folder is not null ? Folder.SizeText : File?.SizeText ?? "—";
    public string ResolutionText => Folder is not null
        ? Folder.CountText
        : (File?.Resolution == StorageResolution.Unknown ? string.Empty : File?.ResolutionLabel ?? string.Empty);
    public string RuntimeText => Folder is not null ? string.Empty : File?.RuntimeText ?? "—";
    public string MetaText => Folder is not null
        ? Folder.DetailText
        : string.Join(" · ", new[] { File?.DisplayMediaType, File?.MetaText }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
    public string KindText => Folder is null ? "File" : Folder.IsLibraryRoot ? "Library" : "Folder";
    public string Glyph => Folder is null ? "\uE7C3" : IsExpanded ? "\uE970" : "\uE971";
    public string Tooltip => File?.Path ?? Folder?.FolderPath ?? Name;
}

public sealed class StorageLibraryBar
{
    public StorageLibraryBar(StorageLibrarySummary summary)
    {
        Summary = summary;
        BarWidth = Math.Min(320, Math.Max(0, summary.SharePercent * 3.2));
    }
    public StorageLibrarySummary Summary { get; }
    public string Name => Summary.Name;
    public string SizeText => Summary.SizeText;
    public string CountText => Summary.CountText;
    public string ShareText => Summary.SharePercent > 0
        ? Summary.SharePercent.ToString("0.#", CultureInfo.InvariantCulture) + "%"
        : "—";
    public double BarWidth { get; }
    public string LocationsText => Summary.LocationsText;
}

public sealed class StorageFolderBar
{
    public StorageFolderBar(StorageFolderNode folder, double maxBytes)
    {
        Folder = folder;
        BarWidth = maxBytes > 0 ? Math.Min(320, Math.Max(2, 320.0 * folder.TotalBytes / maxBytes)) : 0;
    }
    public StorageFolderNode Folder { get; }
    public string Name => Folder.Name;
    public string PathText => string.IsNullOrWhiteSpace(Folder.FolderPath) ? Folder.LibraryName : Folder.FolderPath;
    public string LibraryName => Folder.LibraryName;
    public string SizeText => Folder.SizeText;
    public string CountText => Folder.CountText;
    public double BarWidth { get; }
}

/// <summary>
/// Storage settings page state: real Emby-backed storage index, compact
/// expandable tree, multi-filter/sort/multi-selection, server-side deletion
/// and real library-refresh progress.
/// </summary>
public sealed partial class StorageSettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly StorageCacheStore? _cache;
    private readonly DispatcherTimer _prefsTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    private StorageSnapshot? _snapshot;
    private StorageFilterResult _filtered = new();
    private StorageFilterCriteria _criteria = new();
    private StoragePagePreferences? _prefs;
    private StorageManagementService? _storageService;
    private LibraryRefreshService? _refreshService;

    private readonly HashSet<string> _selectedIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expandedKeys = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _refreshCts;
    private int _loadGeneration;
    private bool _isLoading;
    private bool _isDeleting;
    private bool _isRefreshRunning;
    private bool _suppressPrefs;
    private string _currentScopeKey = string.Empty;
    private string _lastStatusText = "Not loaded.";
    private string _errorText = string.Empty;
    private string _deleteOutcomeText = string.Empty;
    private string _failedDeleteDetails = string.Empty;
    private string _scanStatusText = "Idle";
    private string _scanDetailText = "Library refresh uses the real Emby library scan task. The server exposes progress percentage, not per-item processed counts; indexed counts are compared after the scan finishes.";
    private string _scanCountDeltaText = string.Empty;
    private double _scanProgressPercent;
    private bool _isScanIndeterminate;
    private bool _isCachedOnly;
    private bool _isOffline;
    private bool _isConfirmingDelete;
    private string _confirmHeading = string.Empty;
    private string _confirmMessage = string.Empty;
    private IReadOnlyList<StorageItemRecord> _pendingDeleteItems = Array.Empty<StorageItemRecord>();
    private IReadOnlyList<string> _deleteInfoPaths = Array.Empty<string>();

    private string _rangeError = string.Empty;
    private string _filterResolution = "All";
    private string _filterMediaType = "All";
    private string _minSizeMb = string.Empty;
    private string _maxSizeMb = string.Empty;
    private string _minRuntimeMinutes = string.Empty;
    private string _maxRuntimeMinutes = string.Empty;
    private string _searchText = string.Empty;
    private string _sortBy = "Size";
    private bool _sortDescending = true;
    private StorageOption? _selectedLibrary;
    private StorageOption? _selectedFolder;

    public StorageSettingsViewModel(MainViewModel main, StorageCacheStore? cache = null)
    {
        _main = main;
        _cache = cache ?? (App.Storage is not null
            ? new StorageCacheStore(App.Storage.MetadataCacheDirectory)
            : null);
        _prefsTimer.Tick += (_, _) =>
        {
            _prefsTimer.Stop();
            SavePreferences();
        };
        ReloadCommand = new RelayCommand(async _ => await ReloadAsync());
        RefreshLibraryCommand = new RelayCommand(async _ => await RefreshLibraryAsync(), _ => CanRefreshLibrary);
        StopLibraryScanCommand = new RelayCommand(async _ => await StopLibraryScanAsync(), _ => CanStopServerScan);
        ClearFiltersCommand = new RelayCommand(_ => ClearFilters());
        SelectVisibleCommand = new RelayCommand(_ => SelectVisible(), _ => _filtered.Files.Count > 0);
        ClearSelectionCommand = new RelayCommand(_ => ClearSelection(), _ => HasSelection);
        DeleteSelectedCommand = new RelayCommand(async _ => await BeginDeleteAsync(SelectedItems()), _ => CanDeleteSelection);
        DeleteItemCommand = new RelayCommand(async obj =>
        {
            if (obj is StorageTreeRow { File: { } file }) await BeginDeleteAsync(new[] { file });
        });
        ConfirmDeleteCommand = new RelayCommand(async _ => await ExecutePendingDeleteAsync(), _ => IsConfirmingDelete && !IsDeleting);
        CancelDeleteCommand = new RelayCommand(_ => CancelDelete());
        ToggleRowCommand = new RelayCommand(obj =>
        {
            if (obj is not StorageTreeRow row || !row.IsFolder) return;
            row.IsExpanded = !row.IsExpanded;
            if (row.IsExpanded) _expandedKeys.Add(row.Key);
            else _expandedKeys.Remove(row.Key);
            RebuildRows();
        });
        SelectLibraryBarCommand = new RelayCommand(obj =>
        {
            if (obj is StorageLibraryBar bar) FilterLibraryId = bar.Summary.Id;
        });
        SelectFolderBarCommand = new RelayCommand(obj =>
        {
            if (obj is StorageFolderBar bar) FilterFolderPath = bar.Folder.FolderPath;
        });
        ExpandAllCommand = new RelayCommand(_ => SetAllExpanded(true));
        CollapseAllCommand = new RelayCommand(_ => SetAllExpanded(false));

        _main.Connection.StateChanged += (_, _) => RunOnUi(OnConnectionStateChanged);
        _main.Connection.SessionExpired += (_, _) => RunOnUi(OnConnectionStateChanged);
        LoadPreferences();
    }

    // -------------------------------------------------------------- options

    public string[] ResolutionOptions { get; } =
        { "All", "4K", "1080p", "720p", "SD", "Other", "Unknown" };
    public string[] MediaTypeOptions { get; } =
        { "All", "Video", "Audio", "Photo", "Book", "Other" };
    public string[] SortOptions { get; } =
        { "Name", "Size", "Runtime", "Resolution", "Library", "Folder", "DateAdded", "MediaType" };

    public ObservableCollection<StorageOption> LibraryOptions { get; } = new();
    public ObservableCollection<StorageOption> FolderOptions { get; } = new();
    public ObservableCollection<StorageLibraryBar> LibraryBars { get; } = new();
    public ObservableCollection<StorageFolderBar> FolderBars { get; } = new();
    public ObservableCollection<StorageTreeRow> Rows { get; } = new();

    // -------------------------------------------------------------- commands

    public RelayCommand ReloadCommand { get; }
    public RelayCommand RefreshLibraryCommand { get; }
    public RelayCommand StopLibraryScanCommand { get; }
    public RelayCommand ClearFiltersCommand { get; }
    public RelayCommand SelectVisibleCommand { get; }
    public RelayCommand ClearSelectionCommand { get; }
    public RelayCommand DeleteSelectedCommand { get; }
    public RelayCommand DeleteItemCommand { get; }
    public RelayCommand ConfirmDeleteCommand { get; }
    public RelayCommand CancelDeleteCommand { get; }
    public RelayCommand ToggleRowCommand { get; }
    public RelayCommand SelectLibraryBarCommand { get; }
    public RelayCommand SelectFolderBarCommand { get; }
    public RelayCommand ExpandAllCommand { get; }
    public RelayCommand CollapseAllCommand { get; }

    // -------------------------------------------------------------- state

    public bool IsConnected => _main.Connection.IsConnected;
    public bool IsAdministrator => _main.Connection.IsAdministrator;
    public bool IsLoading { get => _isLoading; private set { if (Set(ref _isLoading, value)) RaiseCommands(); } }
    public bool IsDeleting { get => _isDeleting; private set { if (Set(ref _isDeleting, value)) RaiseCommands(); } }
    public bool IsCachedOnly { get => _isCachedOnly; private set => Set(ref _isCachedOnly, value); }
    public bool IsOffline { get => _isOffline; private set => Set(ref _isOffline, value); }
    public string StatusText => _lastStatusText;
    public string ErrorText { get => _errorText; private set { if (Set(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public string IndexedSizeText => StorageFormat.Bytes(_snapshot?.TotalIndexedBytes);
    public string LibraryCountText => (_snapshot?.LibraryCount ?? 0).ToString(CultureInfo.InvariantCulture);
    public string FolderCountText => (_snapshot?.FolderCount ?? 0).ToString(CultureInfo.InvariantCulture);
    public string FileCountText => (_snapshot?.FileCount ?? 0).ToString(CultureInfo.InvariantCulture);
    public string UnknownSizeCountText => (_snapshot?.UnknownSizeCount ?? 0).ToString(CultureInfo.InvariantCulture);
    public bool HasUnknownSizes => (_snapshot?.UnknownSizeCount ?? 0) > 0;
    public bool HasSnapshot => _snapshot is not null;
    public string LastUpdatedText => _snapshot is null
        ? "No storage data loaded"
        : (IsCachedOnly ? "Cached " : "Updated ") +
          _snapshot.GeneratedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    public string FilteredSummaryText => _filtered.Files.Count == (_snapshot?.FileCount ?? 0) && !_criteria.HasActiveFilter
        ? string.Empty
        : $"{_filtered.Files.Count} matching file{(_filtered.Files.Count == 1 ? string.Empty : "s")} · {StorageFormat.Bytes(_filtered.TotalBytes)}" +
          (_filtered.UnknownSizeCount > 0 ? $" · {_filtered.UnknownSizeCount} without reported size" : string.Empty);
    public bool HasFilteredSummary => !string.IsNullOrWhiteSpace(FilteredSummaryText);
    public bool IsEmptyRows => !IsLoading && Rows.Count == 0;
    public string EmptyMessage => !IsConnected
        ? "Connect to an Emby server to view indexed storage."
        : _snapshot is null
            ? "No storage information is available from this server yet."
            : _criteria.HasActiveFilter
                ? "No indexed media matches the current filters."
                : "This server has no indexed media files.";

    /// <summary>Honest scope note: Emby reports indexed metadata, not physical disk usage.</summary>
    public const string DiskUsageNote =
        "Indexed media size is the sum of file sizes reported by Emby item metadata (Size / MediaSources.Size). " +
        "It is not physical disk usage: unindexed files, metadata, artwork and free disk space are not exposed by the Emby API. " +
        "Folder totals are calculated from indexed child items, not from a disk scan.";
    public string DiskUsageNoteText => DiskUsageNote;

    public const string DeleteWarning =
        "Deletion is executed by the Emby server using each item's real Emby ID. Depending on the server's permissions, library settings and filesystem access, this may permanently delete the physical media file from the server's disk. " +
        "Only items for which Emby reports success are marked as deleted.";

    // -------------------------------------------------------------- filters

    public string FilterResolution
    {
        get => _filterResolution;
        set { if (Set(ref _filterResolution, value)) OnFilterChanged(); }
    }
    public string FilterMediaType
    {
        get => _filterMediaType;
        set { if (Set(ref _filterMediaType, value)) OnFilterChanged(); }
    }
    public string MinSizeMb
    {
        get => _minSizeMb;
        set { if (Set(ref _minSizeMb, value)) OnFilterChanged(); }
    }
    public string MaxSizeMb
    {
        get => _maxSizeMb;
        set { if (Set(ref _maxSizeMb, value)) OnFilterChanged(); }
    }
    public string MinRuntimeMinutes
    {
        get => _minRuntimeMinutes;
        set { if (Set(ref _minRuntimeMinutes, value)) OnFilterChanged(); }
    }
    public string MaxRuntimeMinutes
    {
        get => _maxRuntimeMinutes;
        set { if (Set(ref _maxRuntimeMinutes, value)) OnFilterChanged(); }
    }
    public string SearchText
    {
        get => _searchText;
        set { if (Set(ref _searchText, value)) OnFilterChanged(); }
    }
    public string SortBy
    {
        get => _sortBy;
        set { if (Set(ref _sortBy, value)) OnFilterChanged(); }
    }
    public bool SortDescending
    {
        get => _sortDescending;
        set { if (Set(ref _sortDescending, value)) OnFilterChanged(); }
    }
    public StorageOption? SelectedLibraryOption
    {
        get => _selectedLibrary;
        set { if (Set(ref _selectedLibrary, value)) { FilterLibraryId = value?.Id ?? string.Empty; OnFilterChanged(); } }
    }
    public StorageOption? SelectedFolderOption
    {
        get => _selectedFolder;
        set { if (Set(ref _selectedFolder, value)) { FilterFolderPath = value?.Id ?? string.Empty; OnFilterChanged(); } }
    }
    public string FilterLibraryId
    {
        get => _selectedLibrary?.Id ?? string.Empty;
        set
        {
            var option = LibraryOptions.FirstOrDefault(o => string.Equals(o.Id, value, StringComparison.OrdinalIgnoreCase));
            if (Set(ref _selectedLibrary, option ?? LibraryOptions.FirstOrDefault()))
            {
                OnPropertyChanged(nameof(SelectedLibraryOption));
                PopulateFolderOptions();
            }
        }
    }
    public string FilterFolderPath
    {
        get => _selectedFolder?.Id ?? string.Empty;
        set
        {
            var option = FolderOptions.FirstOrDefault(o => string.Equals(o.Id, value, StringComparison.OrdinalIgnoreCase));
            Set(ref _selectedFolder, option ?? FolderOptions.FirstOrDefault());
            OnPropertyChanged(nameof(SelectedFolderOption));
        }
    }
    public bool HasActiveFilters => _criteria.HasActiveFilter;
    public string ActiveFilterText => _criteria.HasActiveFilter ? "Filters active" : "No filters applied";
    public string RangeValidationError => _rangeError;
    public bool HasRangeValidationError => !string.IsNullOrWhiteSpace(RangeValidationError);

    // -------------------------------------------------------------- selection

    public int SelectedCount => _selectedIds.Count;
    public bool HasSelection => _selectedIds.Count > 0;
    public string SelectedSizeText
    {
        get
        {
            if (_selectedIds.Count == 0) return "0 B";
            var files = _snapshot?.Files.Where(f => _selectedIds.Contains(f.Id)).ToList() ?? new List<StorageItemRecord>();
            return StorageFormat.Bytes(files.Sum(f => f.EffectiveSizeBytes));
        }
    }
    public string SelectedSummaryText => SelectedCount == 0
        ? "Select files to delete them from the Emby server."
        : $"{SelectedCount} selected · {SelectedSizeText}";
    public IReadOnlyList<StorageItemRecord> SelectedItems() =>
        _snapshot?.Files.Where(f => _selectedIds.Contains(f.Id)).ToList() ?? new List<StorageItemRecord>();
    public bool CanDeleteSelection => IsConnected && (_storageService?.CanDeleteContent ?? true) &&
                                      !IsDeleting && !IsLoading && HasSelection;
    public bool CanDeleteContent => IsConnected && (_storageService?.CanDeleteContent ?? true);
    public string DeletionPermissionNote => !IsConnected
        ? "Connect to an Emby server to manage media."
        : CanDeleteContent
            ? "Deletion requires the EnableContentDeletion permission on your Emby account; the server enforces it for every request."
            : "Your Emby account does not have content deletion permission. Ask a server administrator to enable it.";

    // -------------------------------------------------------------- refresh

    public bool IsLibraryScanRunning { get => _isRefreshRunning; private set { if (Set(ref _isRefreshRunning, value)) RaiseCommands(); } }
    public bool CanRefreshLibrary => IsConnected && IsAdministrator && !IsLibraryScanRunning && !IsDeleting;
    public bool CanStopServerScan => IsConnected && IsAdministrator && IsLibraryScanRunning && _refreshCts is not null;
    public string ScanStatusText { get => _scanStatusText; private set => Set(ref _scanStatusText, value); }
    public string ScanDetailText { get => _scanDetailText; private set => Set(ref _scanDetailText, value); }
    public string ScanCountDeltaText { get => _scanCountDeltaText; private set => Set(ref _scanCountDeltaText, value); }
    public double ScanProgressPercent { get => _scanProgressPercent; private set => Set(ref _scanProgressPercent, value); }
    public bool IsScanIndeterminate { get => _isScanIndeterminate; private set => Set(ref _isScanIndeterminate, value); }
    public string RefreshPermissionNote => !IsConnected
        ? "Connect to an Emby server to refresh libraries."
        : IsAdministrator
            ? "Library refresh requires an Emby administrator account."
            : "Library refresh requires administrator permission on the Emby server.";

    // -------------------------------------------------------------- delete UI

    public bool IsConfirmingDelete { get => _isConfirmingDelete; private set { if (Set(ref _isConfirmingDelete, value)) RaiseCommands(); } }
    public string ConfirmHeading { get => _confirmHeading; private set => Set(ref _confirmHeading, value); }
    public string ConfirmMessage { get => _confirmMessage; private set => Set(ref _confirmMessage, value); }
    public string DeleteOutcomeText { get => _deleteOutcomeText; private set { if (Set(ref _deleteOutcomeText, value)) OnPropertyChanged(nameof(HasDeleteOutcome)); } }
    public bool HasDeleteOutcome => !string.IsNullOrWhiteSpace(DeleteOutcomeText);
    public string FailedDeleteDetails { get => _failedDeleteDetails; private set => Set(ref _failedDeleteDetails, value); }
    public bool HasFailedDeleteDetails => !string.IsNullOrWhiteSpace(FailedDeleteDetails);

    private void RaiseCommands()
    {
        OnPropertyChanged(nameof(CanDeleteSelection));
        OnPropertyChanged(nameof(CanDeleteContent));
        OnPropertyChanged(nameof(CanRefreshLibrary));
        OnPropertyChanged(nameof(CanStopServerScan));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsAdministrator));
        foreach (var command in new ICommand[] { DeleteSelectedCommand, RefreshLibraryCommand,
                     StopLibraryScanCommand, ConfirmDeleteCommand, SelectVisibleCommand,
                     ClearSelectionCommand, ReloadCommand })
            (command as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action, DispatcherPriority.Normal);
    }

    // -------------------------------------------------------------- lifecycle

    public async Task OnActivatedAsync()
    {
        EnsureService();
        if (IsConnected)
        {
            var cached = LoadCachedSnapshot();
            if (cached is not null)
            {
                _snapshot = cached;
                IsCachedOnly = true;
                IsOffline = false;
                SetStatus("Cached Emby data — refreshing from the server.");
                OnSnapshotChanged();
            }
            await ReloadAsync();
            _ = AttachToRunningServerScanAsync();
        }
        else
        {
            var cached = LoadCachedSnapshot();
            if (cached is not null)
            {
                _snapshot = cached;
                IsCachedOnly = true;
                IsOffline = true;
                SetStatus(OfflineStatus(cached));
            }
            else
            {
                SetStatus("Not connected to an Emby server.");
            }
            OnSnapshotChanged();
        }
    }

    private void OnConnectionStateChanged()
    {
        // EnsureService clears data only when switching to a different
        // connected account; disconnecting preserves the scoped cache with a
        // clear offline/stale banner.
        EnsureService();
        if (!IsConnected)
        {
            if (_snapshot is null)
            {
                var cached = LoadCachedSnapshot();
                if (cached is not null)
                {
                    _snapshot = cached;
                    OnSnapshotChanged();
                }
            }
            IsCachedOnly = _snapshot is not null;
            IsOffline = _snapshot is not null;
            IsLibraryScanRunning = false;
            SetStatus(IsOffline ? OfflineStatus(_snapshot!) : "Disconnected from Emby.");
        }
        else
        {
            IsOffline = false;
            SetStatus("Connected to Emby — refresh storage data to see current sizes.");
        }
        RaiseCommands();
    }

    private static string OfflineStatus(StorageSnapshot cached) =>
        "Offline — showing cached data from " +
        cached.GeneratedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) +
        ". This is not current server data.";

    private StorageSnapshot? LoadCachedSnapshot() => _cache?.Load(
        _currentScopeKey,
        _main.Connection.ServerId ?? string.Empty,
        _main.Connection.User?.Id ?? string.Empty);

    private string CurrentScopeKey() => SettingsManager.BuildUserScopeKey(
        _main.Connection.Profile, _main.Connection.ServerId, _main.Connection.User?.Id);

    private void EnsureService()
    {
        var scope = CurrentScopeKey();
        if (IsConnected && !string.Equals(scope, _currentScopeKey, StringComparison.OrdinalIgnoreCase))
        {
            _currentScopeKey = scope;
            _snapshot = null;
            _selectedIds.Clear();
            _expandedKeys.Clear();
            _filtered = new StorageFilterResult();
            LoadPreferences();
        }
        if (_prefs is null) LoadPreferences();
        if (_main.Connection.Api is not { } api) { _storageService = null; _refreshService = null; return; }
        _storageService = new StorageManagementService(api, _main.Logger, _cache, _currentScopeKey)
        {
            Policy = _main.Connection.User?.Policy
        };
        _refreshService = new LibraryRefreshService(api, _main.Logger);
    }

    // -------------------------------------------------------------- loading

    public async Task ReloadAsync()
    {
        EnsureService();
        var generation = ++_loadGeneration;
        try { _loadCts?.Cancel(); _loadCts?.Dispose(); } catch { /* already disposed */ }
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        IsLoading = true;
        ErrorText = string.Empty;
        try
        {
            if (!IsConnected || _storageService is null)
            {
                var cached = LoadCachedSnapshot();
                if (cached is not null)
                {
                    _snapshot = cached;
                    IsCachedOnly = true;
                    IsOffline = true;
                    SetStatus(OfflineStatus(cached));
                }
                else
                {
                    _snapshot = null;
                    IsCachedOnly = false;
                    IsOffline = false;
                    SetStatus("Connect to an Emby server to view indexed storage.");
                }
                OnSnapshotChanged();
                return;
            }

            var progress = new Progress<StorageLoadProgress>(p => RunOnUi(() =>
                SetStatus(p.Message)));
            var snapshot = await _storageService.LoadSnapshotAsync(progress, ct,
                _main.Connection.ServerId ?? string.Empty).ConfigureAwait(false);
            if (generation != _loadGeneration || ct.IsCancellationRequested) return;
            _snapshot = snapshot;
            IsCachedOnly = false;
            IsOffline = false;
            SetStatus("Live data from Emby · " + snapshot.FileCount + " indexed files across " +
                      snapshot.LibraryCount + " libraries.");
            OnSnapshotChanged();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (generation != _loadGeneration) return;
            _main.Logger.Warning("Storage", "Could not load storage snapshot: " + ex.Message);
            ErrorText = "Could not load storage information from Emby: " + ex.Message;
            var cached = LoadCachedSnapshot();
            if (cached is not null)
            {
                _snapshot = cached;
                IsCachedOnly = true;
                IsOffline = !IsConnected;
                SetStatus(IsOffline ? OfflineStatus(cached) : "Showing cached data — not current server information.");
            }
            else
            {
                IsCachedOnly = false;
                SetStatus("Storage information is unavailable.");
            }
            OnSnapshotChanged();
        }
        finally
        {
            if (generation == _loadGeneration)
            {
                IsLoading = false;
                RaiseCommands();
            }
        }
    }

    // -------------------------------------------------------------- filters & tree

    private void LoadPreferences()
    {
        _suppressPrefs = true;
        try
        {
            _prefs = _main.Settings.GetStoragePreferences(_main.Connection.Profile,
                _main.Connection.ServerId, _main.Connection.User?.Id);
            _filterResolution = NormalizeChoice(ResolutionOptions, _prefs.Resolution, "All");
            _filterMediaType = NormalizeChoice(MediaTypeOptions, _prefs.MediaType, "All");
            _minSizeMb = _prefs.MinSizeMb ?? string.Empty;
            _maxSizeMb = _prefs.MaxSizeMb ?? string.Empty;
            _minRuntimeMinutes = _prefs.MinRuntimeMinutes ?? string.Empty;
            _maxRuntimeMinutes = _prefs.MaxRuntimeMinutes ?? string.Empty;
            _searchText = _prefs.SearchText ?? string.Empty;
            _sortBy = SortOptions.Contains(_prefs.SortBy) ? _prefs.SortBy : "Size";
            _sortDescending = _prefs.SortDescending;
            foreach (var key in _prefs.ExpandedFolders ?? new List<string>())
                if (!string.IsNullOrWhiteSpace(key)) _expandedKeys.Add(key);
            BuildCriteria();
            OnPropertyChanged(nameof(FilterResolution));
            OnPropertyChanged(nameof(FilterMediaType));
            OnPropertyChanged(nameof(MinSizeMb));
            OnPropertyChanged(nameof(MaxSizeMb));
            OnPropertyChanged(nameof(MinRuntimeMinutes));
            OnPropertyChanged(nameof(MaxRuntimeMinutes));
            OnPropertyChanged(nameof(SearchText));
            OnPropertyChanged(nameof(SortBy));
            OnPropertyChanged(nameof(SortDescending));
        }
        finally { _suppressPrefs = false; }
    }

    private static string NormalizeChoice(IEnumerable<string> options, string? value, string fallback) =>
        options.Contains(value ?? string.Empty, StringComparer.OrdinalIgnoreCase) ? value! : fallback;

    private void OnFilterChanged()
    {
        BuildCriteria();
        ApplyFilter();
        if (!_suppressPrefs)
        {
            SyncPreferences();
            _prefsTimer.Stop();
            _prefsTimer.Start();
        }
    }

    private void BuildCriteria()
    {
        _criteria = new StorageFilterCriteria
        {
            Resolution = _filterResolution,
            MediaType = _filterMediaType,
            LibraryId = _selectedLibrary?.Id ?? string.Empty,
            FolderPath = _selectedFolder?.Id ?? string.Empty,
            MinSizeMb = _minSizeMb,
            MaxSizeMb = _maxSizeMb,
            MinRuntimeMinutes = _minRuntimeMinutes,
            MaxRuntimeMinutes = _maxRuntimeMinutes,
            SearchText = _searchText,
            SortBy = Enum.TryParse<StorageSortField>(_sortBy, out var sort) ? sort : StorageSortField.Size,
            SortDescending = _sortDescending
        };
    }

    public void ClearFilters()
    {
        _suppressPrefs = true;
        try
        {
            _filterResolution = "All";
            _filterMediaType = "All";
            _minSizeMb = string.Empty;
            _maxSizeMb = string.Empty;
            _minRuntimeMinutes = string.Empty;
            _maxRuntimeMinutes = string.Empty;
            _searchText = string.Empty;
            _selectedLibrary = LibraryOptions.FirstOrDefault();
            _selectedFolder = FolderOptions.FirstOrDefault();
            OnPropertyChanged(nameof(FilterResolution));
            OnPropertyChanged(nameof(FilterMediaType));
            OnPropertyChanged(nameof(MinSizeMb));
            OnPropertyChanged(nameof(MaxSizeMb));
            OnPropertyChanged(nameof(MinRuntimeMinutes));
            OnPropertyChanged(nameof(MaxRuntimeMinutes));
            OnPropertyChanged(nameof(SearchText));
            OnPropertyChanged(nameof(SelectedLibraryOption));
            OnPropertyChanged(nameof(SelectedFolderOption));
        }
        finally { _suppressPrefs = false; }
        OnFilterChanged();
        SyncPreferences();
        SavePreferences();
    }

    private void SyncPreferences()
    {
        if (_prefs is null) return;
        _prefs.Resolution = _filterResolution;
        _prefs.MediaType = _filterMediaType;
        _prefs.LibraryId = _selectedLibrary?.Id ?? string.Empty;
        _prefs.FolderPath = _selectedFolder?.Id ?? string.Empty;
        _prefs.MinSizeMb = _minSizeMb;
        _prefs.MaxSizeMb = _maxSizeMb;
        _prefs.MinRuntimeMinutes = _minRuntimeMinutes;
        _prefs.MaxRuntimeMinutes = _maxRuntimeMinutes;
        _prefs.SearchText = _searchText;
        _prefs.SortBy = _sortBy;
        _prefs.SortDescending = _sortDescending;
        _prefs.ExpandedFolders = _expandedKeys.Take(500).ToList();
    }

    private void SavePreferences()
    {
        if (_prefs is null) return;
        var result = _main.Settings.Save();
        if (!result.Success)
            _main.Logger.Warning("Storage", "Could not save storage preferences: " + result.Error);
    }

    private void OnSnapshotChanged()
    {
        PopulateLibraryOptions();
        PopulateFolderOptions();
        ApplyFilter();
        OnPropertyChanged(nameof(IndexedSizeText));
        OnPropertyChanged(nameof(LibraryCountText));
        OnPropertyChanged(nameof(FolderCountText));
        OnPropertyChanged(nameof(FileCountText));
        OnPropertyChanged(nameof(UnknownSizeCountText));
        OnPropertyChanged(nameof(HasUnknownSizes));
        OnPropertyChanged(nameof(HasSnapshot));
        OnPropertyChanged(nameof(LastUpdatedText));
        OnPropertyChanged(nameof(SelectedSizeText));
        OnPropertyChanged(nameof(SelectedSummaryText));
        OnPropertyChanged(nameof(CanDeleteSelection));
        RaiseCommands();
    }

    private void PopulateLibraryOptions()
    {
        var selected = _selectedLibrary?.Id;
        LibraryOptions.Clear();
        LibraryOptions.Add(new StorageOption(string.Empty, "All libraries"));
        foreach (var library in _snapshot?.Libraries ?? new List<StorageLibrarySummary>())
            LibraryOptions.Add(new StorageOption(library.Id, library.Name));
        _selectedLibrary = LibraryOptions.FirstOrDefault(o => string.Equals(o.Id, selected, StringComparison.OrdinalIgnoreCase))
                           ?? LibraryOptions.First();
        OnPropertyChanged(nameof(SelectedLibraryOption));
    }

    private void PopulateFolderOptions()
    {
        var selected = _selectedFolder?.Id;
        FolderOptions.Clear();
        FolderOptions.Add(new StorageOption(string.Empty, "All folders"));
        var roots = _snapshot?.Roots ?? new List<StorageFolderNode>();
        if (!string.IsNullOrEmpty(_selectedLibrary?.Id))
            roots = roots.Where(r => string.Equals(r.LibraryId, _selectedLibrary.Id, StringComparison.OrdinalIgnoreCase)).ToList();
        var folders = new List<StorageFolderNode>();
        void Walk(StorageFolderNode node)
        {
            if (!node.IsLibraryRoot) folders.Add(node);
            foreach (var child in node.Children) Walk(child);
        }
        foreach (var root in roots) Walk(root);
        foreach (var folder in folders.OrderBy(f => f.FolderPath, StringComparer.OrdinalIgnoreCase).Take(800))
            FolderOptions.Add(new StorageOption(folder.FolderPath, folder.LibraryName + " / " + folder.FolderPath));
        _selectedFolder = FolderOptions.FirstOrDefault(o => string.Equals(o.Id, selected, StringComparison.OrdinalIgnoreCase))
                          ?? FolderOptions.First();
        OnPropertyChanged(nameof(SelectedFolderOption));
    }

    private void ApplyFilter()
    {
        if (_snapshot is null)
        {
            _rangeError = string.Empty;
            _filtered = new StorageFilterResult();
        }
        else
        {
            var next = StorageTreeBuilder.Apply(_snapshot, _criteria);
            if (next.ValidationError is not null)
            {
                // Keep showing the last valid result while the user types an
                // incomplete or reversed range; show the validation message.
                _rangeError = next.ValidationError;
                OnPropertyChanged(nameof(RangeValidationError));
                OnPropertyChanged(nameof(HasRangeValidationError));
                return;
            }
            _rangeError = string.Empty;
            _filtered = next;
        }
        var visibleIds = _filtered.Files.Select(f => f.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (_selectedIds.Count > 0 && _selectedIds.RemoveWhere(id => !visibleIds.Contains(id)) > 0)
        {
            OnPropertyChanged(nameof(SelectedCount));
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(SelectedSizeText));
            OnPropertyChanged(nameof(SelectedSummaryText));
            OnPropertyChanged(nameof(CanDeleteSelection));
            (DeleteSelectedCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ClearSelectionCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
        LibraryBars.Clear();
        foreach (var library in _filtered.Libraries.OrderByDescending(l => l.TotalBytes))
            LibraryBars.Add(new StorageLibraryBar(library));
        FolderBars.Clear();
        var folders = new List<StorageFolderNode>();
        void Walk(StorageFolderNode node)
        {
            if (!node.IsLibraryRoot) folders.Add(node);
            foreach (var child in node.Children) Walk(child);
        }
        foreach (var root in _filtered.Roots) Walk(root);
        var maxBytes = folders.Count > 0 ? folders.Max(f => f.TotalBytes) : 0;
        foreach (var folder in folders.OrderByDescending(f => f.TotalBytes).Take(12))
            FolderBars.Add(new StorageFolderBar(folder, maxBytes));
        RebuildRows();
        OnPropertyChanged(nameof(FilteredSummaryText));
        OnPropertyChanged(nameof(HasFilteredSummary));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(ActiveFilterText));
        OnPropertyChanged(nameof(RangeValidationError));
        OnPropertyChanged(nameof(HasRangeValidationError));
        (SelectVisibleCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void RebuildRows()
    {
        Rows.Clear();
        foreach (var root in SortFolders(_filtered.Roots))
        {
            AddFolderRow(root, 0);
        }
        OnPropertyChanged(nameof(IsEmptyRows));
        OnPropertyChanged(nameof(EmptyMessage));
    }

    private void SetAllExpanded(bool expanded)
    {
        _expandedKeys.Clear();
        if (expanded)
        {
            void Walk(StorageFolderNode node)
            {
                _expandedKeys.Add(node.Key);
                foreach (var child in node.Children) Walk(child);
            }
            foreach (var root in _filtered.Roots) Walk(root);
        }
        else
        {
            foreach (var root in _filtered.Roots) _expandedKeys.Add(root.Key);
        }
        RebuildRows();
        SyncPreferences();
        _prefsTimer.Stop();
        _prefsTimer.Start();
    }

    private void AddFolderRow(StorageFolderNode folder, int depth)
    {
        var row = new StorageTreeRow(folder, null, depth, OnRowSelectionChanged)
        {
            IsExpanded = _expandedKeys.Contains(folder.Key) || (folder.IsLibraryRoot && _expandedKeys.Count == 0)
        };
        Rows.Add(row);
        if (!row.IsExpanded) return;
        foreach (var child in SortFolders(folder.Children))
            AddFolderRow(child, depth + 1);
        foreach (var file in folder.Files)
            Rows.Add(new StorageTreeRow(null, file, depth + 1, OnRowSelectionChanged)
            {
                IsSelected = _selectedIds.Contains(file.Id)
            });
    }

    private IEnumerable<StorageFolderNode> SortFolders(IEnumerable<StorageFolderNode> folders)
    {
        var list = folders.ToList();
        return _criteria.SortBy == StorageSortField.Size
            ? (_criteria.SortDescending
                ? list.OrderByDescending(f => f.TotalBytes).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                : list.OrderBy(f => f.TotalBytes).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            : (_criteria.SortDescending
                ? list.OrderByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
                : list.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase));
    }

    private void OnRowSelectionChanged(string itemId, bool selected)
    {
        if (selected) _selectedIds.Add(itemId);
        else _selectedIds.Remove(itemId);
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedSizeText));
        OnPropertyChanged(nameof(SelectedSummaryText));
        RaiseCommands();
    }

    private void SelectVisible()
    {
        foreach (var file in _filtered.Files) _selectedIds.Add(file.Id);
        foreach (var row in Rows) if (row.File is not null) row.IsSelected = true;
        OnRowSelectionChanged(string.Empty, false);
    }

    private void ClearSelection()
    {
        _selectedIds.Clear();
        foreach (var row in Rows) if (row.File is not null) row.IsSelected = false;
        OnRowSelectionChanged(string.Empty, false);
    }

    private void SetStatus(string text)
    {
        _lastStatusText = text;
        OnPropertyChanged(nameof(StatusText));
    }

    // -------------------------------------------------------------- refresh workflow

    private async Task AttachToRunningServerScanAsync()
    {
        if (!IsConnected || !IsAdministrator || _refreshService is null || IsLibraryScanRunning) return;
        try
        {
            var running = await _refreshService.CheckExistingScanAsync().ConfigureAwait(false);
            if (running is null) return;
            await RunRefreshMonitoringAsync(
                "An Emby library scan is already running — monitoring real server progress.",
                (progress, token) => _refreshService!.MonitorRunningAsync(progress, token)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _main.Logger.Debug("Storage", "Could not attach to a running scan: " + ex.Message);
        }
    }

    public async Task RefreshLibraryAsync()
    {
        if (IsLibraryScanRunning || !IsConnected) return;
        EnsureService();
        if (_refreshService is null) return;
        await RunRefreshMonitoringAsync(
            "Requesting Emby library refresh...",
            (progress, token) => _refreshService!.RefreshAsync(progress, token)).ConfigureAwait(false);
    }

    private async Task RunRefreshMonitoringAsync(string initialStatus,
        Func<IProgress<LibraryRefreshProgress>, CancellationToken, Task<LibraryRefreshProgress>> run)
    {
        if (_refreshService is null) return;
        try { _refreshCts?.Cancel(); _refreshCts?.Dispose(); } catch { /* ignore */ }
        _refreshCts = new CancellationTokenSource();
        var ct = _refreshCts.Token;
        var filesBefore = _snapshot?.FileCount ?? 0;
        var bytesBefore = _snapshot?.TotalIndexedBytes ?? 0;
        RunOnUi(() =>
        {
            IsLibraryScanRunning = true;
            IsScanIndeterminate = true;
            ScanProgressPercent = 0;
            ScanStatusText = initialStatus;
            ScanCountDeltaText = string.Empty;
            ScanDetailText = "Waiting for the server to report the scan task and its real progress.";
            RaiseCommands();
        });
        try
        {
            var progress = new Progress<LibraryRefreshProgress>(p => RunOnUi(() =>
            {
                ScanStatusText = string.IsNullOrWhiteSpace(p.Message) ? p.State.ToString() : p.Message;
                if (p.ProgressPercent is { } percent)
                {
                    IsScanIndeterminate = false;
                    ScanProgressPercent = Math.Clamp(percent, 0, 100);
                }
                else IsScanIndeterminate = true;
                if (p.State == LibraryRefreshState.Scanning)
                    ScanDetailText = "Emby task progress is reported as a percentage; processed item counts are not exposed by the task API. Indexed totals are compared after the scan.";
            }));
            var final = await run(progress, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                ScanStatusText = final.Message;
                IsScanIndeterminate = false;
                if (final.State == LibraryRefreshState.Completed) ScanProgressPercent = 100;
                if (final.State == LibraryRefreshState.MonitoringStopped) ScanDetailText = final.Message;
            });
            if (final.State is LibraryRefreshState.Completed or LibraryRefreshState.Cancelled or LibraryRefreshState.Failed)
            {
                // Only after the server reports completion do we reload the catalog.
                _storageService?.InvalidateCache();
                await ReloadAsync().ConfigureAwait(false);
                var filesAfter = _snapshot?.FileCount ?? 0;
                var bytesAfter = _snapshot?.TotalIndexedBytes ?? 0;
                RunOnUi(() =>
                {
                    ScanCountDeltaText = $"Indexed items before: {filesBefore} ({StorageFormat.Bytes(bytesBefore)}) · " +
                                         $"after: {filesAfter} ({StorageFormat.Bytes(bytesAfter)}) · " +
                                         $"net change: {((filesAfter - filesBefore) >= 0 ? "+" : string.Empty)}{filesAfter - filesBefore}";
                    ScanDetailText = final.State switch
                    {
                        LibraryRefreshState.Completed => "Server scan completed. Storage totals, library contents and file information were reloaded from Emby.",
                        LibraryRefreshState.Cancelled => "The server cancelled the scan. Storage totals reflect the current indexed state.",
                        _ => "The server reported a scan failure. Storage totals reflect the last successful index."
                    };
                });
                await RefreshRelatedPagesAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            RunOnUi(() =>
            {
                ScanStatusText = "Stopped monitoring the library scan; the server scan may still be running.";
                ScanDetailText = "No completion is claimed because the server did not report one.";
            });
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Storage", "Library refresh failed: " + ex.Message);
            RunOnUi(() =>
            {
                ErrorText = "Library refresh failed: " + ex.Message;
                ScanStatusText = "Library refresh failed.";
            });
        }
        finally
        {
            RunOnUi(() =>
            {
                IsLibraryScanRunning = false;
                IsScanIndeterminate = false;
                RaiseCommands();
            });
        }
    }

    public async Task StopLibraryScanAsync()
    {
        if (_refreshService is null) return;
        var stopped = await _refreshService.StopScanAsync().ConfigureAwait(false);
        RunOnUi(() =>
        {
            ScanStatusText = stopped
                ? "Cancellation requested from the Emby server. Waiting for the task to confirm..."
                : "The server did not accept a scan cancellation request.";
            RaiseCommands();
        });
    }

    private async Task RefreshRelatedPagesAsync()
    {
        try
        {
            await _main.Dashboard.RefreshAsync(force: true).ConfigureAwait(false);
        }
        catch (Exception ex) { _main.Logger.Debug("Storage", "Dashboard refresh after scan: " + ex.Message); }
        try
        {
            _main.Library.RefreshCommand.Execute(null);
        }
        catch (Exception ex) { _main.Logger.Debug("Storage", "Library refresh after scan: " + ex.Message); }
        try
        {
            if (_main.CurrentPage == AppPage.Settings)
                await _main.SettingsVm.LoadSectionAsync(SettingsSections.Library).ConfigureAwait(false);
        }
        catch (Exception ex) { _main.Logger.Debug("Storage", "Settings library refresh after scan: " + ex.Message); }
    }

    // -------------------------------------------------------------- deletion workflow

    public async Task BeginDeleteAsync(IReadOnlyList<StorageItemRecord> items)
    {
        if (items.Count == 0 || IsDeleting) return;
        EnsureService();
        if (_storageService is null) return;
        if (!_storageService.CanDeleteContent)
        {
            ErrorText = "The connected Emby account does not have content deletion permission.";
            return;
        }
        IsDeleting = true;
        ErrorText = string.Empty;
        try
        {
            var paths = new List<string>();
            var failedInfo = 0;
            var sample = items.Take(10).ToList();
            foreach (var item in sample)
            {
                var info = await _storageService.GetDeleteInfoAsync(item.Id, item.Name).ConfigureAwait(false);
                if (info.InfoAvailable)
                    paths.AddRange(info.Paths);
                else failedInfo++;
            }
            _deleteInfoPaths = paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();
            var combined = StorageFormat.Bytes(items.Sum(i => i.EffectiveSizeBytes));
            var preview = string.Join("\n", items.Take(8).Select(i => "  • " + i.Name + " (" + i.SizeText + ")"));
            if (items.Count > 8) preview += $"\n  … and {items.Count - 8} more";
            var pathText = _deleteInfoPaths.Count > 0
                ? "\n\nServer-reported paths (GetItems/{Id}/DeleteInfo):\n" +
                  string.Join("\n", _deleteInfoPaths.Select(p => "  " + p))
                : "\n\nThe server did not report target paths through DeleteInfo.";
            ConfirmHeading = items.Count == 1 ? "Delete media from Emby?" : $"Delete {items.Count} media items from Emby?";
            ConfirmMessage =
                $"{items.Count} item{(items.Count == 1 ? string.Empty : "s")} · indexed size {combined}\n" +
                preview + "\n\n" + DeleteWarning + pathText +
                (failedInfo > 0 ? $"\n\nDeleteInfo was unavailable for {failedInfo} of the sampled items; the delete request will still be sent for every selected Emby item ID." : string.Empty);
            _pendingDeleteItems = items;
            IsConfirmingDelete = true;
            RaiseCommands();
        }
        catch (Exception ex)
        {
            ErrorText = "Could not read deletion information from Emby: " + ex.Message;
        }
        finally { IsDeleting = false; }
    }

    private void CancelDelete()
    {
        IsConfirmingDelete = false;
        _pendingDeleteItems = Array.Empty<StorageItemRecord>();
        DeleteOutcomeText = "Deletion cancelled. No changes were sent to the server.";
        RaiseCommands();
    }

    private async Task ExecutePendingDeleteAsync()
    {
        var items = _pendingDeleteItems;
        IsConfirmingDelete = false;
        _pendingDeleteItems = Array.Empty<StorageItemRecord>();
        await ExecuteDeleteAsync(items).ConfigureAwait(false);
    }

    public async Task ExecuteDeleteAsync(IReadOnlyList<StorageItemRecord> items)
    {
        if (items.Count == 0 || _storageService is null) return;
        IsDeleting = true;
        ErrorText = string.Empty;
        DeleteOutcomeText = "Sending deletion requests to Emby...";
        FailedDeleteDetails = string.Empty;
        RaiseCommands();
        try
        {
            var progress = new Progress<StorageDeleteOutcome>(o => RunOnUi(() =>
            {
                DeleteOutcomeText = o.Summary + (o.AnyPermissionDenied
                    ? " One or more requests were denied by the server."
                    : string.Empty);
                FailedDeleteDetails = string.Join("\n", o.Results.Where(r => !r.Success)
                    .Select(r => "  • " + r.Name + ": " + r.Message));
            }));
            var outcome = await _storageService.DeleteItemsAsync(items, progress).ConfigureAwait(false);
            RunOnUi(() =>
            {
                DeleteOutcomeText = outcome.Summary + (outcome.AnyPermissionDenied
                    ? " One or more requests were denied by the server."
                    : string.Empty) + (outcome.Succeeded > 0
                    ? " Storage data is being refreshed from Emby."
                    : string.Empty);
                FailedDeleteDetails = string.Join("\n", outcome.Results.Where(r => !r.Success)
                    .Select(r => "  • " + r.Name + ": " + r.Message));
            });
            if (outcome.Succeeded > 0)
            {
                foreach (var success in outcome.Results.Where(r => r.Success))
                    _selectedIds.Remove(success.ItemId);
                _storageService.InvalidateCache();
                await ReloadAsync().ConfigureAwait(false);
                await RefreshRelatedPagesAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { /* keep honest partial progress shown */ }
        catch (Exception ex)
        {
            _main.Logger.Warning("Storage", "Deletion failed: " + ex.Message);
            ErrorText = "Deletion could not be completed: " + ex.Message;
        }
        finally
        {
            RunOnUi(() =>
            {
                IsDeleting = false;
                OnRowSelectionChanged(string.Empty, false);
                RaiseCommands();
            });
        }
    }
}
