using System.Collections.ObjectModel;
using System.Windows.Input;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Players;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App.ViewModels;

public sealed class ItemTile : ObservableObject
{
    public BaseItemDto Item { get; }
    public string Name => Item.Name ?? "(untitled)";
    public string Subtitle { get; private set; } = string.Empty;
    public string? ImagePath { get; private set; }
    public bool IsFolder => Item.IsFolder == true;
    public bool Played => Item.UserData?.Played == true;

    public ItemTile(BaseItemDto item)
    {
        Item = item;
        Subtitle = BuildSubtitle(item);
    }

    public async Task LoadImageAsync(ImageCache cache)
    {
        var type = Item.Type == "Episode" ? "Thumb" : "Primary";
        ImagePath = await cache.GetImageAsync(Item, type, 300, type == "Thumb" ? 170 : 0);
        OnPropertyChanged(nameof(ImagePath));
    }

    private static string BuildSubtitle(BaseItemDto item)
    {
        if (item.Type == "Episode")
            return $"S{item.ParentIndexNumber:00}E{item.IndexNumber:00} · {item.Name}";
        if (item.Type == "Series") return "TV series";
        if (item.Type == "Season") return $"Season {item.ParentIndexNumber}";
        if (item.Type == "Album") return item.SeriesName ?? "Album";
        if (item.IsFolder == true) return $"{item.ChildCount ?? 0} items";
        var runtime = item.RunTimeTicks.HasValue ? $"{TimeSpan.FromTicks(item.RunTimeTicks.Value):hh\\:mm} · " : string.Empty;
        return runtime + (item.ProductionYear?.ToString() ?? item.MediaType ?? string.Empty);
    }
}

public sealed class DashboardViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string _serverName = "—";
    private string _version = "—";
    private string _userName = "—";
    private string _summary = string.Empty;

    public DashboardViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<ItemTile> Libraries { get; } = new();
    public ObservableCollection<ItemTile> ContinueWatching { get; } = new();
    public ObservableCollection<ItemTile> RecentlyAdded { get; } = new();

    public string ServerName { get => _serverName; set => Set(ref _serverName, value); }
    public string Version { get => _version; set => Set(ref _version, value); }
    public string UserName { get => _userName; set => Set(ref _userName, value); }
    public string Summary { get => _summary; set => Set(ref _summary, value); }

    public ICommand OpenLibraryCommand => new RelayCommand(obj =>
    {
        if (obj is ItemTile tile) _ = _main.Library.OpenLibrary(tile.Item);
    });
    public ICommand OpenItemCommand => new RelayCommand(obj =>
    {
        if (obj is ItemTile tile) _main.ShowDetails(tile.Item);
    });
    public ICommand PlayCommand => new RelayCommand(async obj =>
    {
        if (obj is ItemTile tile && _main.Connection.Playback is not null)
            await _main.Connection.Playback.StartAsync(tile.Item);
    });

    public async Task LoadAsync()
    {
        var api = _main.Connection.Api;
        if (api is null) return;
        try
        {
            var system = await api.GetSystemInfoAsync();
            var views = await api.GetUserViewsAsync();
            var resume = await api.GetResumeItemsAsync(12);
            var recent = await api.GetRecentItemsAsync(12);

            ServerName = system?.ServerName ?? "—";
            Version = system?.Version ?? "—";
            var user = _main.Connection.Profile?.Username;
            UserName = user ?? api.UserId ?? "—";
            Summary = $"{views?.Items.Count ?? 0} libraries · {views?.Items.Sum(v => v.ChildCount ?? 0) ?? 0} top-level items";

            var cache = new ImageCache(api, _main.Logger);
            await FillAsync(Libraries, views?.Items, cache);
            await FillAsync(ContinueWatching, resume?.Items, cache);
            await FillAsync(RecentlyAdded, recent?.Items, cache);
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Dashboard", $"Could not load dashboard: {ex.Message}");
            Summary = "Could not load dashboard data: " + ex.Message;
        }
    }

    private static async Task FillAsync(ObservableCollection<ItemTile> target, IEnumerable<BaseItemDto>? items, ImageCache cache)
    {
        target.Clear();
        if (items is null) return;
        foreach (var item in items)
        {
            var tile = new ItemTile(item);
            target.Add(tile);
            _ = tile.LoadImageAsync(cache);
        }
        await Task.CompletedTask;
    }
}

public sealed class LibraryViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Stack<BaseItemDto> _history = new();
    private string _searchText = string.Empty;
    private string _sortBy = "SortName";
    private string _sortOrder = "Ascending";
    private string _status = string.Empty;
    private string _breadcrumb = "Libraries";
    private bool _isGrid = true;
    private int _pageIndex;
    private int _totalItems;
    private int _pageSize = 48;
    private BaseItemDto? _currentFolder;
    private ItemTile? _selectedLibrary;
    private bool _viewsLoaded;

    public LibraryViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<ItemTile> Libraries { get; } = new();
    public ObservableCollection<ItemTile> Items { get; } = new();

    public ItemTile? SelectedLibrary
    {
        get => _selectedLibrary;
        set
        {
            if (!Set(ref _selectedLibrary, value) || value is null) return;
            _ = OpenLibrary(value.Item);
        }
    }

    public string[] SortOptions => new[] { "SortName", "ProductionYear", "DateCreated", "CommunityRating", "RunTimeTicks" };
    public string[] SortOrders => new[] { "Ascending", "Descending" };

    public string SearchText { get => _searchText; set => Set(ref _searchText, value); }
    public string SortBy { get => _sortBy; set => Set(ref _sortBy, value); }
    public string SortOrder { get => _sortOrder; set => Set(ref _sortOrder, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string Breadcrumb { get => _breadcrumb; set => Set(ref _breadcrumb, value); }
    public bool IsGrid { get => _isGrid; set => Set(ref _isGrid, value); }
    public int PageIndex { get => _pageIndex; set => Set(ref _pageIndex, value); }
    public int PageSize { get => _pageSize; set => Set(ref _pageSize, value); }
    public int PageCount => Math.Max(1, (int)Math.Ceiling(_totalItems / (double)Math.Max(1, _pageSize)));
    public bool CanGoBack => _history.Count > 0;
    public bool CanGoNext => PageIndex + 1 < PageCount;
    public bool CanGoPrev => PageIndex > 0;

    public ICommand OpenLibraryCommand => new RelayCommand(obj => { if (obj is ItemTile tile) _ = OpenLibrary(tile.Item); });
    public ICommand OpenItemCommand => new RelayCommand(obj => { if (obj is ItemTile tile) _ = OpenItem(tile.Item); });
    public ICommand PlayCommand => new RelayCommand(async obj =>
    {
        if (obj is ItemTile tile && _main.Connection.Playback is not null)
            await _main.Connection.Playback.StartAsync(tile.Item);
    });
    public ICommand SearchCommand => new RelayCommand(async _ => { PageIndex = 0; await LoadItemsAsync(); });
    public ICommand RefreshCommand => new RelayCommand(async _ => await LoadItemsAsync());
    public ICommand NextPageCommand => new RelayCommand(async _ => { if (CanGoNext) { PageIndex++; await LoadItemsAsync(); } });
    public ICommand PrevPageCommand => new RelayCommand(async _ => { if (CanGoPrev) { PageIndex--; await LoadItemsAsync(); } });
    public ICommand BackCommand => new RelayCommand(async _ => { if (_history.Count > 0) { _currentFolder = _history.Pop(); PageIndex = 0; await LoadItemsAsync(); } });
    public ICommand ToggleViewCommand => new RelayCommand(_ => IsGrid = !IsGrid);

    public async Task LoadAsync()
    {
        var api = _main.Connection.Api;
        if (api is null) return;
        try
        {
            if (!_viewsLoaded)
            {
                var views = await api.GetUserViewsAsync();
                Libraries.Clear();
                if (views is not null)
                {
                    foreach (var view in views.Items)
                    {
                        var tile = new ItemTile(view);
                        Libraries.Add(tile);
                        _ = tile.LoadImageAsync(new ImageCache(api, _main.Logger));
                    }
                }
                _viewsLoaded = true;
            }
            if (_currentFolder is null && Libraries.Count > 0)
            {
                _selectedLibrary = Libraries[0];
                OnPropertyChanged(nameof(SelectedLibrary));
                _currentFolder = Libraries[0].Item;
            }
            await LoadItemsAsync();
        }
        catch (Exception ex)
        {
            Status = ex.Message;
        }
    }

    public async Task OpenLibrary(BaseItemDto library)
    {
        _history.Clear();
        _currentFolder = library;
        PageIndex = 0;
        SearchText = string.Empty;
        await LoadItemsAsync();
    }

    private async Task OpenItem(BaseItemDto item)
    {
        if (item.IsFolder == true)
        {
            if (_currentFolder is not null) _history.Push(_currentFolder);
            _currentFolder = item;
            PageIndex = 0;
            await LoadItemsAsync();
        }
        else _main.ShowDetails(item);
    }

    public async Task LoadItemsAsync()
    {
        var api = _main.Connection.Api;
        if (api is null || _currentFolder is null) return;
        Status = "Loading...";
        try
        {
            var query = new ItemQuery
            {
                ParentId = _currentFolder.Id,
                StartIndex = PageIndex * PageSize,
                Limit = PageSize,
                SortBy = SortBy,
                SortOrder = SortOrder,
                SearchTerm = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText
            };
            var result = await api.GetItemsAsync(query);
            Items.Clear();
            var cache = new ImageCache(api, _main.Logger);
            if (result is not null)
            {
                _totalItems = result.TotalRecordCount ?? 0;
                foreach (var item in result.Items)
                {
                    var tile = new ItemTile(item);
                    Items.Add(tile);
                    _ = tile.LoadImageAsync(cache);
                }
            }
            Breadcrumb = _currentFolder.Name ?? "Library";
            Status = $"{_totalItems} item(s) · page {PageIndex + 1}/{PageCount}";
            OnPropertyChanged(nameof(PageCount));
            RaiseNavigation();
        }
        catch (Exception ex)
        {
            Status = "Could not load items: " + ex.Message;
        }
    }

    private void RaiseNavigation()
    {
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(CanGoPrev));
        OnPropertyChanged(nameof(CanGoBack));
    }
}

public sealed class DetailsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private BaseItemDto? _item;
    private string _title = string.Empty;
    private string _subtitle = string.Empty;
    private string _overview = string.Empty;
    private string _metadata = string.Empty;
    private string _specs = string.Empty;
    private string _audio = string.Empty;
    private string _subtitles = string.Empty;
    private string? _posterPath;
    private string? _backdropPath;

    public DetailsViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<ItemTile> Children { get; } = new();
    public BaseItemDto? Item { get => _item; private set => Set(ref _item, value); }
    public string Title { get => _title; set => Set(ref _title, value); }
    public string Subtitle { get => _subtitle; set => Set(ref _subtitle, value); }
    public string Overview { get => _overview; set => Set(ref _overview, value); }
    public string Metadata { get => _metadata; set => Set(ref _metadata, value); }
    public string Specs { get => _specs; set => Set(ref _specs, value); }
    public string Audio { get => _audio; set => Set(ref _audio, value); }
    public string Subtitles { get => _subtitles; set => Set(ref _subtitles, value); }
    public string? PosterPath { get => _posterPath; set => Set(ref _posterPath, value); }
    public string? BackdropPath { get => _backdropPath; set => Set(ref _backdropPath, value); }
    public bool IsFolder => Item?.IsFolder == true;
    public ICommand PlayCommand => new RelayCommand(async _ => await PlayAsync(transcode: false));
    public ICommand PlayTranscodeCommand => new RelayCommand(async _ => await PlayAsync(transcode: true));
    public ICommand OpenChildCommand => new RelayCommand(obj =>
    {
        if (obj is ItemTile tile)
        {
            if (tile.Item.IsFolder == true) Load(tile.Item);
            else _main.ShowDetails(tile.Item);
        }
    });
    public ICommand BackToLibraryCommand => new RelayCommand(_ => _main.Navigate(AppPage.Libraries));
    public ICommand ToggleFavoriteCommand => new RelayCommand(async _ =>
    {
        if (Item?.Id is null || _main.Connection.Api is null) return;
        await _main.Connection.Api.SetFavoriteAsync(Item.Id, !(Item.UserData?.IsFavorite ?? false));
        Load(Item);
    });
    public ICommand MarkPlayedCommand => new RelayCommand(async _ =>
    {
        if (Item?.Id is null || _main.Connection.Api is null) return;
        await _main.Connection.Api.SetPlayedAsync(Item.Id, !(Item.UserData?.Played ?? false));
        Load(Item);
    });

    public void Load(BaseItemDto item)
    {
        Item = item;
        Title = item.Name ?? "(untitled)";
        Subtitle = string.Join(" · ", new[]
        {
            item.Type ?? string.Empty,
            (item.ProductionYear)?.ToString() ?? string.Empty
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        Overview = item.Overview ?? "No description available.";
        Metadata = BuildMetadata(item);
        _ = LoadDetailsAsync(item);
        OnPropertyChanged(nameof(IsFolder));
    }

    private async Task LoadDetailsAsync(BaseItemDto item)
    {
        var api = _main.Connection.Api;
        if (api is null) return;
        try
        {
            var full = await api.GetItemAsync(item.Id!) ?? item;
            var cache = new ImageCache(api, _main.Logger);
            PosterPath = await cache.GetImageAsync(full, "Primary", 500);
            BackdropPath = await cache.GetImageAsync(full, "Backdrop", 1280);

            var source = full.MediaSources?.FirstOrDefault();
            var video = source?.MediaStreams?.FirstOrDefault(s => s.Type == MediaStreamType.Video);
            var audioStreams = source?.MediaStreams?.Where(s => s.Type == MediaStreamType.Audio).ToList() ?? new();
            var subtitleStreams = source?.MediaStreams?.Where(s => s.Type == MediaStreamType.Subtitle).ToList() ?? new();

            Specs = string.Join(" · ", new[]
            {
                video is null ? string.Empty : $"{video.Width}x{video.Height}",
                video?.Codec?.ToUpperInvariant() ?? string.Empty,
                video?.AverageFrameRate is { } fps ? $"{fps:0.00} fps" : string.Empty,
                source?.Container?.ToUpperInvariant() ?? string.Empty,
                source?.Size.HasValue == true ? $"{source.Size.Value / 1024 / 1024} MB" : string.Empty
            }.Where(x => !string.IsNullOrWhiteSpace(x)));
            Audio = audioStreams.Count == 0 ? "None reported" : string.Join("\n", audioStreams.Select(s =>
                $"#{s.Index} {s.DisplayTitle ?? s.Codec} ({s.Channels}ch, {s.Language ?? "und"})"));
            Subtitles = subtitleStreams.Count == 0 ? "None reported" : string.Join("\n", subtitleStreams.Select(s =>
                $"#{s.Index} {s.DisplayTitle ?? s.Codec} ({s.Language ?? "und"}){(s.IsForced == true ? ", forced" : string.Empty)}"));

            Children.Clear();
            if (full.IsFolder == true)
            {
                var children = await api.GetItemsAsync(new ItemQuery { ParentId = full.Id, Limit = 200 });
                if (children is not null)
                {
                    foreach (var child in children.Items)
                    {
                        var tile = new ItemTile(child);
                        Children.Add(tile);
                        _ = tile.LoadImageAsync(cache);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Details", $"Could not load item details: {ex.Message}");
        }
    }

    private async Task PlayAsync(bool transcode)
    {
        var api = _main.Connection.Api;
        var playback = _main.Connection.Playback;
        if (api is null || playback is null || Item?.Id is null) return;

        var item = await api.GetItemAsync(Item.Id) ?? Item;
        if (transcode)
        {
            var resolver = new MediaResolver(api, _main.Settings.Current, _main.Logger);
            var url = resolver.GetTranscodeUrl(item);
            await playback.StartWithUrlAsync(item, url);
            return;
        }
        await playback.StartAsync(item);
    }

    private static string BuildMetadata(BaseItemDto item)
    {
        var lines = new List<string>();
        if (item.Genres?.Count > 0) lines.Add("Genres: " + string.Join(", ", item.Genres.Take(4)));
        if (item.CommunityRating.HasValue) lines.Add($"Rating: {item.CommunityRating.Value:0.0}/10");
        if (!string.IsNullOrWhiteSpace(item.OfficialRating)) lines.Add("Certificate: " + item.OfficialRating);
        if (item.RunTimeTicks.HasValue) lines.Add("Runtime: " + TimeSpan.FromTicks(item.RunTimeTicks.Value).ToString(@"hh\:mm"));
        if (item.PremiereDate.HasValue) lines.Add("Released: " + item.PremiereDate.Value.ToString("yyyy-MM-dd"));
        if (item.UserData is { } data) lines.Add($"Plays: {data.PlayCount ?? 0} · {(data.Played == true ? "Watched" : "Unwatched")}");
        return string.Join("   ·   ", lines);
    }
}

public sealed class ServerViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string _status = string.Empty;
    public ServerViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<KeyValuePair<string, string>> InfoRows { get; } = new();
    public string Status { get => _status; set => Set(ref _status, value); }

    public ICommand RefreshCommand => new RelayCommand(_ => Refresh());

    public void Refresh()
    {
        InfoRows.Clear();
        var api = _main.Connection.Api;
        if (api is null) { Status = "Not connected."; return; }
        var profile = _main.Connection.Profile;
        var serverInfo = _main.Connection.ServerInfo;
        var user = _main.Connection.User;
        InfoRows.Add(new("Server name", serverInfo?.ServerName ?? profile?.ServerName ?? _main.Dashboard.ServerName));
        InfoRows.Add(new("Server ID", _main.Connection.ServerId ?? profile?.ServerId ?? "Not reported"));
        InfoRows.Add(new("Version", serverInfo?.Version ?? profile?.ServerVersion ?? _main.Dashboard.Version));
        InfoRows.Add(new("Operating system", serverInfo?.OperatingSystemDisplayName ?? "Not reported"));
        InfoRows.Add(new("Server URL", api.BaseUrl));
        InfoRows.Add(new("Connection", _main.Connection.State.ToString()));
        InfoRows.Add(new("Authentication", profile?.AuthMethod.ToString() ?? "Not configured"));
        InfoRows.Add(new("Credential", api.CredentialKind switch
        {
            EmbyCredentialKind.ApiKey => "API key (server-level)",
            EmbyCredentialKind.UserAccessToken => "User access token",
            _ => "Anonymous"
        }));
        InfoRows.Add(new("User", user?.Name ?? _main.Dashboard.UserName));
        InfoRows.Add(new("User ID", api.UserId ?? "Not available"));
        InfoRows.Add(new("Device ID", profile?.DeviceId ?? "Not available"));
        InfoRows.Add(new("WebSocket", _main.Connection.WebSocket?.Status ?? "Not connected"));
        InfoRows.Add(new("Libraries", profile?.LibraryCount?.ToString() ?? _main.Dashboard.Summary));
        Status = "Updated " + DateTime.Now.ToString("HH:mm:ss");
    }
}

public sealed class PlayersViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    public PlayersViewModel(MainViewModel main) => _main = main;

    public PlayerSettings Players => _main.Settings.Current.Players;
    public AppSettings Settings => _main.Settings.Current;
    public Array PlayerChoices => Enum.GetValues<PreferredPlayer>();

    public ICommand DetectMpcHcCommand => new RelayCommand(_ => Detect(PlayerKind.MpcHc));
    public ICommand DetectVlcCommand => new RelayCommand(_ => Detect(PlayerKind.Vlc));
    public ICommand DetectMpvCommand => new RelayCommand(_ => Detect(PlayerKind.Mpv));
    public ICommand SaveCommand => new RelayCommand(_ =>
    {
        _main.Settings.Save();
        _main.Logger.Info("Settings", "Player settings saved.");
    });
    public ICommand AddMappingCommand => new RelayCommand(_ =>
    {
        Settings.PathMappings.Add(new PathMapping());
        OnPropertyChanged(nameof(Settings));
    });
    public ICommand RemoveMappingCommand => new RelayCommand(obj =>
    {
        if (obj is PathMapping mapping) Settings.PathMappings.Remove(mapping);
    });

    private void Detect(PlayerKind kind)
    {
        var path = PlayerFactory.DetectExecutable(kind);
        if (path is null)
        {
            _main.Logger.Warning("Players", $"{PlayerFactory.DisplayName(kind)} was not found automatically.");
            return;
        }
        switch (kind)
        {
            case PlayerKind.MpcHc: Players.MpcHcExecutable = path; break;
            case PlayerKind.Vlc: Players.VlcExecutable = path; break;
            case PlayerKind.Mpv: Players.MpvExecutable = path; break;
        }
        _main.Settings.Save();
        _main.Logger.Info("Players", $"Detected {PlayerFactory.DisplayName(kind)}: {path}");
        OnPropertyChanged(nameof(Players));
    }
}

public sealed class DiagnosticsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string _status = string.Empty;

    public DiagnosticsViewModel(MainViewModel main)
    {
        _main = main;
        _main.Logger.EntryAdded += (_, _) => OnPropertyChanged(nameof(LogCount));
        _main.Connection.StatusChanged += (_, text) => Status = text;
    }

    public int LogCount => _main.Logger.Entries.Count;
    public System.Collections.ObjectModel.ObservableCollection<LogEntry> Entries => _main.Logger.Entries;
    public string Status { get => _status; set => Set(ref _status, value); }
    public string ApiStatus => _main.Connection.Api?.IsAuthenticated == true ? "OK" : "Not connected";
    public string WebSocketStatus => _main.Connection.WebSocket?.Status ?? "Not connected";
    public string PlaybackStatus => _main.Connection.Playback?.CurrentItem?.Name ?? "Idle";
    public int ReconnectSeconds => _main.Settings.Current.ReconnectIntervalSeconds;
    public int ProgressSeconds => _main.Settings.Current.ProgressIntervalSeconds;

    public ICommand ClearLogCommand => new RelayCommand(_ => _main.Logger.Clear());
    public ICommand RefreshCommand => new RelayCommand(_ =>
    {
        OnPropertyChanged(nameof(ApiStatus));
        OnPropertyChanged(nameof(WebSocketStatus));
        OnPropertyChanged(nameof(PlaybackStatus));
        OnPropertyChanged(nameof(LogCount));
    });
}
