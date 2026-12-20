using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows.Input;
using EmbyLauncher.App.Services;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Players;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App.ViewModels;

public sealed class ItemTile : ObservableObject
{
    private bool _isImageLoading;

    public BaseItemDto Item { get; }
    public string Name => Item.Name ?? "(untitled)";
    public string Subtitle { get; private set; } = string.Empty;
    public string? ImagePath { get; private set; }

    /// <summary>True while artwork is queued/downloading, so the template can show a placeholder.</summary>
    public bool IsImageLoading { get => _isImageLoading; private set => Set(ref _isImageLoading, value); }
    /// <summary>True once artwork has been published to disk.</summary>
    public bool HasImage => ImagePath is not null;
    /// <summary>True once loading has finished and no artwork was available (shows a glyph).</summary>
    public bool NoImage => !_isImageLoading && ImagePath is null;

    public bool IsFolder => Item.IsFolder == true;
    public bool Played => Item.UserData?.Played == true;
    public bool Favorite => Item.UserData?.IsFavorite == true;
    public bool IsPlayable => !IsFolder && Item.Type is not ("Series" or "Season" or "CollectionFolder"
        or "Folder" or "MusicArtist" or "MusicAlbum" or "Person" or "Studio" or "Genre");

    /// <summary>0-100 resume indicator (0 hides the bar).</summary>
    public double ProgressPercent
    {
        get
        {
            var data = Item.UserData;
            if (data is null) return 0;
            if (data.PlayedPercentage is { } pct) return Math.Clamp(pct, 0, 100);
            if (data.PlaybackPositionTicks is { } pos && Item.RunTimeTicks is { } runtime && runtime > 0)
                return Math.Clamp(pos * 100.0 / runtime, 0, 100);
            return 0;
        }
    }

    public string ProgressText
    {
        get
        {
            var data = Item.UserData;
            if (data?.PlaybackPositionTicks is not { } pos || pos <= 0) return string.Empty;
            if (Item.RunTimeTicks is not { } runtime || runtime <= 0) return string.Empty;
            var remaining = TimeSpan.FromTicks(Math.Max(0, runtime - pos));
            return remaining.TotalHours >= 1
                ? $"{(int)remaining.TotalHours}h {remaining.Minutes}m left"
                : $"{remaining.Minutes}m left";
        }
    }

    public bool HasProgress => ProgressPercent > 0;

    public ItemTile(BaseItemDto item)
    {
        Item = item;
        Subtitle = BuildSubtitle(item);
    }

    public async Task LoadImageAsync(ImageCache cache)
    {
        // Signal the placeholder synchronously so tiles show something useful
        // while their (throttled) image request is queued in ImageCache.
        IsImageLoading = true;
        OnPropertyChanged(nameof(HasImage));
        OnPropertyChanged(nameof(NoImage));
        try
        {
            var type = Item.Type == "Episode" ? "Thumb" : "Primary";
            ImagePath = await cache.GetImageAsync(Item, type, 320, type == "Thumb" ? 180 : 0);
            if (ImagePath is null && type != "Primary")
                ImagePath = await cache.GetImageAsync(Item, "Primary", 320);
        }
        finally
        {
            IsImageLoading = false;
            OnPropertyChanged(nameof(ImagePath));
            OnPropertyChanged(nameof(HasImage));
            OnPropertyChanged(nameof(NoImage));
        }
    }

    /// <summary>Update the local user-data flags after a favorite/played change.</summary>
    public void ApplyUserData(bool? favorite = null, bool? played = null)
    {
        Item.UserData ??= new UserItemDataDto();
        if (favorite.HasValue) Item.UserData.IsFavorite = favorite.Value;
        if (played.HasValue)
        {
            Item.UserData.Played = played.Value;
            if (played.Value) Item.UserData.PlaybackPositionTicks = 0;
        }
        OnPropertyChanged(nameof(Played));
        OnPropertyChanged(nameof(Favorite));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(HasProgress));
    }

    private static string BuildSubtitle(BaseItemDto item)
    {
        if (item.Type == "Episode")
            return $"S{item.ParentIndexNumber:00}E{item.IndexNumber:00} · {item.Name}";
        if (item.Type == "Series")
            return item.ChildCount is { } seasons
                ? $"TV series · {seasons} season{(seasons == 1 ? string.Empty : "s")}"
                : "TV series";
        if (item.Type == "Season")
        {
            var label = string.IsNullOrWhiteSpace(item.Name) ? $"Season {item.IndexNumber}" : item.Name;
            return item.ChildCount is { } episodes
                ? $"{label} · {episodes} episode{(episodes == 1 ? string.Empty : "s")}"
                : label!;
        }
        if (item.Type == "MusicAlbum") return item.AlbumArtist ?? item.SeriesName ?? "Album";
        if (item.Type == "MusicArtist") return "Artist";
        if (item.Type == "Audio") return string.Join(" · ", new[] { item.AlbumArtist, item.Album }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (item.Type == "BoxSet") return "Collection";
        if (item.Type == "Person") return item.PrimaryImageTag is null ? "Person" : item.Type!;
        if (item.CollectionType is { } collection)
            return item.ChildCount is { } count
                ? $"{FriendlyCollection(collection)} · {count} items"
                : FriendlyCollection(collection);
        if (item.IsFolder == true) return $"{item.ChildCount ?? 0} items";
        var runtime = item.RunTimeTicks.HasValue ? $"{TimeSpan.FromTicks(item.RunTimeTicks.Value):hh\\:mm} · " : string.Empty;
        var rating = item.CommunityRating is { } score ? $" · ★ {score:0.0}" : string.Empty;
        return runtime + (item.ProductionYear?.ToString() ?? item.MediaType ?? string.Empty) + rating;
    }

    public static string FriendlyCollection(string collectionType) => collectionType.ToLowerInvariant() switch
    {
        "movies" => "Movies",
        "tvshows" => "TV Shows",
        "music" => "Music",
        "musicvideos" => "Music Videos",
        "homevideos" => "Home Videos",
        "boxsets" => "Collections",
        "books" => "Books",
        "photos" => "Photos",
        "playlists" => "Playlists",
        "livetv" => "Live TV",
        _ => collectionType
    };
}

/// <summary>Builds an ImageCache wired to the current performance tunables.</summary>
internal static class ImageCacheFactory
{
    public static ImageCache Create(EmbyApiClient api, MainViewModel main)
    {
        var perf = main.Settings.Current.Performance;
        return new ImageCache(api, main.Logger, perf.ConcurrentImageRequests, perf.ImageCacheLimitMb);
    }
}

/// <summary>One configurable block on the home page.</summary>
public sealed class HomeSection : ObservableObject
{
    public string Key { get; }
    public string Title { get; }
    public bool IsLibrary { get; }
    public string EmptyText { get; }
    public ObservableCollection<ItemTile> Items { get; } = new();

    /// <summary>Libraries use their own tile template, so they are kept apart
    /// from media items to avoid rendering the same section twice.</summary>
    public ObservableCollection<ItemTile> LibraryItems { get; } = new();

    public HomeSection(string key, string title, bool isLibrary, string emptyText)
    {
        Key = key;
        Title = title;
        IsLibrary = isLibrary;
        EmptyText = emptyText;
    }

    public bool HasItems => Items.Count > 0;
    public bool HasLibraryItems => LibraryItems.Count > 0;
    public bool IsEmpty => Items.Count == 0 && LibraryItems.Count == 0;

    public void NotifyContents()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasLibraryItems));
        OnPropertyChanged(nameof(IsEmpty));
    }
}

public sealed class UserOption
{
    public UserOption(Emby.ApiClient.Model.UserDto user) => User = user;
    public Emby.ApiClient.Model.UserDto User { get; }
    public string Id => User.Id;
    public string Name => User.Name ?? User.Id;
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[0].ToString().ToUpperInvariant();
}

public sealed class DashboardViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string _serverName = "—";
    private string _version = "—";
    private string _userName = "—";
    private string _summary = string.Empty;
    private string _errorText = string.Empty;
    private bool _isLoading;
    private bool _isLoaded;
    private bool _needsUserSelection;

    // TTL + in-flight dedupe. Navigation (and OnConnectedAsync) both call
    // LoadAsync(); without this gate the same Emby queries would run twice.
    private readonly object _loadSync = new();
    private Task? _inFlightLoad;
    private DateTime _lastLoadedUtc;
    private bool _hasLoaded;

    public DashboardViewModel(MainViewModel main) => _main = main;

    private int HomeCacheSeconds => Math.Max(0, _main.Settings.Current.Performance?.HomeCacheSeconds ?? 30);

    public ObservableCollection<HomeSection> Sections { get; } = new();
    public ObservableCollection<UserOption> AvailableUsers { get; } = new();

    public string ServerName { get => _serverName; set => Set(ref _serverName, value); }
    public string Version { get => _version; set => Set(ref _version, value); }
    public string UserName { get => _userName; set { if (Set(ref _userName, value)) OnPropertyChanged(nameof(UserInitial)); } }
    public string UserInitial => string.IsNullOrWhiteSpace(_userName) || _userName == "—" ? "?" : _userName.Trim()[0].ToString().ToUpperInvariant();
    public string Summary { get => _summary; set => Set(ref _summary, value); }
    public string ErrorText { get => _errorText; set { if (Set(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrWhiteSpace(_errorText);
    public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }
    public bool IsLoaded { get => _isLoaded; set => Set(ref _isLoaded, value); }
    public bool NeedsUserSelection { get => _needsUserSelection; set => Set(ref _needsUserSelection, value); }
    public bool HasSections => Sections.Count > 0;

    // Cinematic hero: always built from real resume / recently-added data.
    private BaseItemDto? _featured;
    private string _featuredTitle = string.Empty;
    private string _featuredOverview = string.Empty;
    private string _featuredMeta = string.Empty;
    private string? _featuredBackdrop;
    public BaseItemDto? FeaturedItem
    {
        get => _featured;
        private set { if (Set(ref _featured, value)) OnPropertyChanged(nameof(HasFeatured)); }
    }
    public string FeaturedTitle { get => _featuredTitle; private set => Set(ref _featuredTitle, value); }
    public string FeaturedOverview { get => _featuredOverview; private set => Set(ref _featuredOverview, value); }
    public string FeaturedMeta { get => _featuredMeta; private set => Set(ref _featuredMeta, value); }
    public string? FeaturedBackdropPath { get => _featuredBackdrop; private set => Set(ref _featuredBackdrop, value); }
    public bool HasFeatured => FeaturedItem is not null;

    public ICommand FeaturedPlayCommand => new RelayCommand(async _ =>
    {
        if (FeaturedItem is not null) await _main.PlayItemAsync(FeaturedItem);
    });
    public ICommand FeaturedDetailsCommand => new RelayCommand(_ =>
    {
        if (FeaturedItem is not null) _main.ShowDetails(FeaturedItem);
    });

    public ICommand OpenLibraryCommand => new RelayCommand(obj =>
    {
        if (obj is not ItemTile tile) return;
        _main.Navigate(AppPage.Libraries);
        _ = _main.Library.OpenLibrary(tile.Item);
    });
    public ICommand OpenItemCommand => new RelayCommand(obj =>
    {
        if (obj is ItemTile tile) _main.ShowDetails(tile.Item);
    });
    public ICommand PlayCommand => new RelayCommand(async obj =>
    {
        if (obj is ItemTile tile && _main.Connection.Playback is not null)
            await _main.PlayItemAsync(tile.Item);
    });
    public ICommand ToggleFavoriteCommand => new RelayCommand(async obj =>
    {
        if (obj is not ItemTile tile || tile.Item.Id is null || _main.Connection.Api is null) return;
        var next = !(tile.Item.UserData?.IsFavorite ?? false);
        await _main.Connection.Api.SetFavoriteAsync(tile.Item.Id, next);
        tile.ApplyUserData(favorite: next);
    });
    public ICommand TogglePlayedCommand => new RelayCommand(async obj =>
    {
        if (obj is not ItemTile tile || tile.Item.Id is null || _main.Connection.Api is null) return;
        var next = !(tile.Item.UserData?.Played ?? false);
        await _main.Connection.Api.SetPlayedAsync(tile.Item.Id, next);
        tile.ApplyUserData(played: next);
    });
    public ICommand SelectUserCommand => new RelayCommand(async obj =>
    {
        var id = obj is UserOption option ? option.Id : obj as string;
        if (string.IsNullOrWhiteSpace(id)) return;
        var result = await _main.Connection.SelectUserAsync(id);
        if (result.Success) await RefreshAsync(force: true);
        else ErrorText = result.Error ?? "Could not select the user.";
    });
    public ICommand RefreshCommand => new RelayCommand(async _ => await RefreshAsync(force: true));

    /// <summary>Navigation-safe entry point. Cheap repeat calls within the TTL
    /// window are served from the existing sections instead of hitting Emby.</summary>
    public Task LoadAsync() => LoadInternalAsync(force: false);

    /// <summary>Alias kept for callers that want the navigation-safe semantics explicitly.</summary>
    public Task LoadIfStaleAsync() => LoadInternalAsync(force: false);

    /// <summary>Forced path used by manual refresh and user switching.</summary>
    public Task RefreshAsync(bool force = true) => LoadInternalAsync(force);

    private Task LoadInternalAsync(bool force)
    {
        if (!force && _hasLoaded &&
            DateTime.UtcNow - _lastLoadedUtc < TimeSpan.FromSeconds(HomeCacheSeconds))
            return Task.CompletedTask;

        lock (_loadSync)
        {
            // A load already running: join it rather than starting a second
            // set of queries. (Covers simultaneous navigation events.)
            if (_inFlightLoad is not null && !_inFlightLoad.IsCompleted)
                return _inFlightLoad;
            _inFlightLoad = LoadCoreAsync(force);
            return _inFlightLoad;
        }
    }

    private void MarkLoaded()
    {
        _lastLoadedUtc = DateTime.UtcNow;
        _hasLoaded = true;
        IsLoaded = true;
    }

    private static async Task<QueryResultBaseItemDto?> QuerySafeAsync(
        Func<Task<QueryResultBaseItemDto?>> query, string errorPrefix, ConcurrentBag<string> errors)
    {
        try { return await query(); }
        catch (Exception ex) { errors.Add(errorPrefix + " " + ex.Message); return null; }
    }

    private async Task LoadCoreAsync(bool force)
    {
        var api = _main.Connection.Api;
        if (api is null)
        {
            ErrorText = "Not connected to a server.";
            return;
        }

        IsLoading = true;
        IsLoaded = false;
        ErrorText = string.Empty;
        Sections.Clear();
        try
        {
            var serverVersion = _main.Connection.ServerInfo?.Version ?? _main.Connection.Profile?.ServerVersion;
            ServerName = _main.Connection.ServerInfo?.ServerName ?? _main.Connection.Profile?.ServerName ?? "Emby server";
            Version = serverVersion ?? "—";
            UserName = _main.Connection.User?.Name ?? _main.Connection.Profile?.UserDisplayName
                       ?? _main.Connection.Profile?.Username ?? "User";

            AvailableUsers.Clear();
            NeedsUserSelection = _main.Connection.RequiresUserSelection;
            if (NeedsUserSelection)
            {
                foreach (var user in _main.Connection.AvailableUsers)
                    AvailableUsers.Add(new UserOption(user));
                Summary = "The API key is valid. Choose which Emby user to browse as.";
                MarkLoaded();
                return;
            }

            var prefs = _main.Settings.Current.HomeScreen;
            var errors = new ConcurrentBag<string>();
            var limit = Math.Max(1, prefs.ItemLimit);
            var cache = ImageCacheFactory.Create(api, _main);
            var hidden = new HashSet<string>(prefs.HiddenLibraryIds ?? new List<string>());
            var viewsTask = QuerySafeAsync(() => api.GetUserViewsAsync(),
                "Libraries could not be loaded:", errors);

            BaseItemDto? featured = null;
            var usedServerSections = false;

            // Server-provided home sections (Emby Server 4.10.0.4+) are the
            // reference behavior: the server owns section order, names and
            // contents. Only fall back to the legacy fixed queries when the
            // server does not support or does not return sections.
            if (IsVersionAtLeast(serverVersion, 4, 10, 0, 4))
            {
                List<ContentSection>? serverSections = null;
                try { serverSections = await api.GetHomeSectionsAsync(); }
                catch (Exception ex) { errors.Add("Home sections could not be loaded: " + ex.Message); }

                if (serverSections is { Count: > 0 })
                {
                    usedServerSections = true;
                    var sectionQueries = new List<(ContentSection Section, Task<QueryResultBaseItemDto?> Task)>();
                    foreach (var section in serverSections)
                    {
                        if (string.IsNullOrWhiteSpace(section.Id)) continue;
                        var sectionType = section.SectionType ?? string.Empty;
                        if (sectionType.Equals("latestdownloads", StringComparison.OrdinalIgnoreCase)) continue;
                        var sectionId = section.Id;
                        var sectionName = section.Name ?? sectionId;
                        sectionQueries.Add((section,
                            QuerySafeAsync(() => api.GetHomeSectionItemsAsync(sectionId, limit),
                                $"Home section '{sectionName}' could not be loaded:", errors)));
                    }

                    await Task.WhenAll(sectionQueries.Select(s => s.Task));

                    var featuredPool = new List<BaseItemDto>();
                    var index = 0;
                    foreach (var (section, task) in sectionQueries)
                    {
                        var items = (await task)?.Items ?? new List<BaseItemDto>();
                        var isLibrary = IsLibrarySection(section, items);
                        if (isLibrary)
                            items = items.Where(v => v.Id is null || !hidden.Contains(v.Id)).ToList();
                        var title = !string.IsNullOrWhiteSpace(section.CustomName) ? section.CustomName!
                            : !string.IsNullOrWhiteSpace(section.Name) ? section.Name!
                            : "Home";
                        var key = "server:" + (section.Id ?? (index + 1).ToString());
                        await AddSectionAsync(key, title, isLibrary, items,
                            isLibrary ? "No libraries are shared with this account." : "Nothing to show here yet.",
                            cache);
                        if (!isLibrary) featuredPool.AddRange(items);
                        index++;
                    }

                    featured = featuredPool.FirstOrDefault(i => i.UserData?.PlaybackPositionTicks > 0)
                               ?? featuredPool.FirstOrDefault(i => i.IsFolder != true);
                    _main.Logger.Info("Home", $"Loaded {sectionQueries.Count} server home section(s).");
                }
            }

            if (!usedServerSections)
            {
                // Legacy fallback for older servers: fixed sections driven by
                // the local HomeScreen preferences.
                Task<QueryResultBaseItemDto?>? resumeTask = null, recentTask = null,
                    favoritesTask = null, watchedTask = null;
                if (prefs.ShowContinueWatching)
                    resumeTask = QuerySafeAsync(() => api.GetResumeItemsAsync(limit),
                        "Continue Watching could not be loaded:", errors);
                if (prefs.ShowRecentlyAdded)
                    recentTask = QuerySafeAsync(() => api.GetLatestItemsAsync(limit),
                        "Recently Added could not be loaded:", errors);
                if (prefs.ShowFavorites)
                    favoritesTask = QuerySafeAsync(() => api.GetFavoritesAsync(limit),
                        "Favorites could not be loaded:", errors);
                if (prefs.ShowRecommended)
                    watchedTask = QuerySafeAsync(() => api.GetItemsAsync(new ItemQuery
                    {
                        Recursive = true, IsPlayed = true, Limit = limit,
                        SortBy = "DatePlayed", SortOrder = "Descending", MediaTypes = "Video,Audio"
                    }), "Recently Watched could not be loaded:", errors);

                var pending = new List<Task> { viewsTask };
                if (resumeTask is not null) pending.Add(resumeTask);
                if (recentTask is not null) pending.Add(recentTask);
                if (favoritesTask is not null) pending.Add(favoritesTask);
                if (watchedTask is not null) pending.Add(watchedTask);
                await Task.WhenAll(pending);

                var resume = resumeTask is null ? null : await resumeTask;
                var recent = recentTask is null ? null : await recentTask;
                var favorites = favoritesTask is null ? null : await favoritesTask;
                var watched = watchedTask is null ? null : await watchedTask;

                var libraryItems = (await viewsTask)?.Items ?? new List<BaseItemDto>();
                libraryItems = libraryItems.Where(v => v.Id is null || !hidden.Contains(v.Id)).ToList();

                var order = prefs.SectionOrder is { Count: > 0 }
                    ? prefs.SectionOrder
                    : new List<string> { "Libraries", "ContinueWatching", "RecentlyAdded", "Favorites", "Recommended" };

                foreach (var key in order)
                {
                    switch (key)
                    {
                        case "Libraries" when prefs.ShowLibraries:
                            await AddSectionAsync("Libraries", "My Libraries", isLibrary: true, libraryItems,
                                "No libraries are shared with this account.", cache);
                            break;
                        case "ContinueWatching" when prefs.ShowContinueWatching:
                            await AddSectionAsync("ContinueWatching", "Continue Watching", false, resume?.Items,
                                "Nothing in progress.", cache);
                            break;
                        case "RecentlyAdded" when prefs.ShowRecentlyAdded:
                            await AddSectionAsync("RecentlyAdded", "Recently Added", false, recent?.Items,
                                "No recently added media.", cache);
                            break;
                        case "Favorites" when prefs.ShowFavorites:
                            await AddSectionAsync("Favorites", "Favorites", false, favorites?.Items,
                                "No favorites yet.", cache);
                            break;
                        case "Recommended" when prefs.ShowRecommended:
                            await AddSectionAsync("Recommended", "Recently Watched", false, watched?.Items,
                                "Nothing watched yet.", cache);
                            break;
                    }
                }

                featured = resume?.Items?.FirstOrDefault()
                           ?? recent?.Items?.FirstOrDefault()
                           ?? watched?.Items?.FirstOrDefault();
            }

            // Hero fallback when server sections contain no playable item.
            if (featured is null)
            {
                var hero = await QuerySafeAsync(() => api.GetResumeItemsAsync(1),
                    "Continue Watching could not be loaded:", errors);
                featured = hero?.Items?.FirstOrDefault();
            }

            FeaturedItem = featured;
            if (featured is not null)
            {
                FeaturedTitle = featured.Name ?? "Featured";
                FeaturedOverview = featured.Overview ?? string.Empty;
                FeaturedMeta = string.Join(" · ", new[]
                {
                    featured.Type ?? string.Empty,
                    featured.ProductionYear?.ToString() ?? string.Empty,
                    featured.CommunityRating is { } rating ? $"★ {rating:0.0}" : string.Empty
                }.Where(s => !string.IsNullOrWhiteSpace(s)));
                FeaturedBackdropPath = await cache.GetImageAsync(featured, "Backdrop",
                    _main.Settings.Current.Performance.BackdropRequestWidth);
            }

            var views = await viewsTask;
            var libraryItemsForSummary = (views?.Items ?? new List<BaseItemDto>())
                .Where(v => v.Id is null || !hidden.Contains(v.Id)).ToList();
            var mediaCount = views?.Items.Sum(v => v.RecursiveItemCount ?? v.ChildCount ?? 0) ?? 0;
            Summary = $"{libraryItemsForSummary.Count} libraries · {mediaCount} items indexed";
            ErrorText = errors.Count == 0 ? string.Empty : string.Join(Environment.NewLine, errors);
            OnPropertyChanged(nameof(HasSections));
            MarkLoaded();
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Home", $"Could not load the home page: {ex.Message}");
            ErrorText = "The home page could not be loaded: " + ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private static bool IsVersionAtLeast(string? version, int major, int minor, int build, int revision)
    {
        if (string.IsNullOrWhiteSpace(version)) return false;
        var parts = version.Split('.', 4);
        int Parse(int index) => index < parts.Length && int.TryParse(parts[index], out var value) ? value : 0;
        var actual = new[] { Parse(0), Parse(1), Parse(2), Parse(3) };
        var expected = new[] { major, minor, build, revision };
        for (var i = 0; i < 4; i++)
        {
            if (actual[i] > expected[i]) return true;
            if (actual[i] < expected[i]) return false;
        }
        return true;
    }

    private static bool IsLibrarySection(ContentSection section, IReadOnlyList<BaseItemDto> items)
    {
        var type = (section.SectionType ?? string.Empty).ToLowerInvariant();
        if (type.Contains("library") || type.Contains("folder")) return true;
        if (items.Count == 0) return false;
        return items.All(i => i.Type is "CollectionFolder" or "UserView");
    }

    private async Task AddSectionAsync(string key, string title, bool isLibrary,
        IEnumerable<BaseItemDto>? items, string emptyText, ImageCache cache)
    {
        var section = new HomeSection(key, title, isLibrary, emptyText);
        foreach (var item in items ?? Enumerable.Empty<BaseItemDto>())
        {
            var tile = new ItemTile(item);
            if (isLibrary) section.LibraryItems.Add(tile);
            else section.Items.Add(tile);
            _ = tile.LoadImageAsync(cache);
        }
        section.NotifyContents();
        Sections.Add(section);
        await Task.CompletedTask;
    }
}

public sealed class LibraryViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly List<BaseItemDto> _path = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _viewsKey;
    private string _searchText = string.Empty;
    private string _sortBy = "SortName";
    private string _sortOrder = "Ascending";
    private string _status = string.Empty;
    private string _errorText = string.Empty;
    private string _breadcrumb = "Libraries";
    private bool _isGrid = true;
    private bool _isLoading;
    private int _pageIndex;
    private int _totalItems;
    private int _pageSize = 60;
    private BaseItemDto? _currentFolder;
    private ItemTile? _selectedLibrary;
    private bool _viewsLoaded;
    private string _selectedFilterType = "All";
    private string _selectedPlayedFilter = "All";
    private string _genreFilter = string.Empty;
    private string _yearFilter = string.Empty;

    public LibraryViewModel(MainViewModel main)
    {
        _main = main;
        _isGrid = !main.Settings.Current.Display.ListViewByDefault;
        var preferredSort = main.Settings.Current.HomeScreen.DefaultSort;
        if (!string.IsNullOrWhiteSpace(preferredSort)) _sortBy = preferredSort;
        _pageSize = Math.Max(1, main.Settings.Current.Performance?.LibraryPageSize ?? 60);
    }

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

    public string[] SortOptions => new[] { "SortName", "ProductionYear", "DateCreated", "CommunityRating", "RunTimeTicks", "DatePlayed" };
    public string[] SortOrders => new[] { "Ascending", "Descending" };
    public string[] FilterTypes => new[] { "All", "Movies", "Series", "Episodes", "Albums", "Songs", "Music Videos", "Box Sets", "Videos" };
    public string[] PlayedFilters => new[] { "All", "Unplayed", "Played", "Favorites" };

    public string SearchText { get => _searchText; set => Set(ref _searchText, value); }
    public string SortBy { get => _sortBy; set => Set(ref _sortBy, value); }
    public string SortOrder { get => _sortOrder; set => Set(ref _sortOrder, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string ErrorText { get => _errorText; set { if (Set(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrWhiteSpace(_errorText);
    public string Breadcrumb { get => _breadcrumb; set => Set(ref _breadcrumb, value); }
    public bool IsGrid { get => _isGrid; set => Set(ref _isGrid, value); }
    public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }
    public int PageIndex { get => _pageIndex; set => Set(ref _pageIndex, value); }
    public int PageSize { get => _pageSize; set => Set(ref _pageSize, value); }
    public int PageCount => Math.Max(1, (int)Math.Ceiling(_totalItems / (double)Math.Max(1, _pageSize)));
    public bool CanGoNext => PageIndex + 1 < PageCount;
    public bool CanGoPrev => PageIndex > 0;
    public bool CanGoBack => _path.Count > 1;

    public string SelectedFilterType { get => _selectedFilterType; set => Set(ref _selectedFilterType, value); }
    public string SelectedPlayedFilter { get => _selectedPlayedFilter; set => Set(ref _selectedPlayedFilter, value); }
    public string GenreFilter { get => _genreFilter; set => Set(ref _genreFilter, value); }
    public string YearFilter { get => _yearFilter; set => Set(ref _yearFilter, value); }

    public ICommand OpenLibraryCommand => new RelayCommand(obj => { if (obj is ItemTile tile) _ = OpenLibrary(tile.Item); });
    public ICommand OpenItemCommand => new RelayCommand(obj => { if (obj is ItemTile tile) _ = OpenItem(tile.Item); });
    public ICommand PlayCommand => new RelayCommand(async obj =>
    {
        if (obj is ItemTile tile && _main.Connection.Playback is not null)
            await _main.PlayItemAsync(tile.Item);
    });

    /// <summary>Play all audio tracks in the current folder/album in the dedicated music player.</summary>
    public ICommand PlayAllCommand => new RelayCommand(async _ =>
    {
        var api = _main.Connection.Api;
        if (api is null) return;
        var tracks = Items.Where(t => string.Equals(t.Item.MediaType, "Audio", StringComparison.OrdinalIgnoreCase))
                          .Select(t => t.Item).ToList();
        if (tracks.Count == 0 && _currentFolder?.Id is not null)
        {
            try
            {
                var result = await api.GetItemsAsync(new ItemQuery
                {
                    ParentId = _currentFolder.Id, Recursive = true, IncludeItemTypes = "Audio",
                    Limit = Math.Max(20, _main.Settings.Current.Performance.LibraryPageSize * 8),
                    SortBy = "IndexNumber", SortOrder = "Ascending"
                });
                tracks = result?.Items?.ToList() ?? new List<BaseItemDto>();
            }
            catch (Exception ex) { _main.Logger.Warning("Audio", $"Could not load tracks: {ex.Message}"); }
        }
        if (tracks.Count > 0) await _main.PlayAudioQueueAsync(tracks);
    });

    public ICommand ToggleFavoriteCommand => new RelayCommand(async obj =>
    {
        if (obj is not ItemTile tile || tile.Item.Id is null || _main.Connection.Api is null) return;
        var next = !(tile.Item.UserData?.IsFavorite ?? false);
        await _main.Connection.Api.SetFavoriteAsync(tile.Item.Id, next);
        tile.ApplyUserData(favorite: next);
    });
    public ICommand TogglePlayedCommand => new RelayCommand(async obj =>
    {
        if (obj is not ItemTile tile || tile.Item.Id is null || _main.Connection.Api is null) return;
        var next = !(tile.Item.UserData?.Played ?? false);
        await _main.Connection.Api.SetPlayedAsync(tile.Item.Id, next);
        tile.ApplyUserData(played: next);
    });
    public ICommand SearchCommand => new RelayCommand(async _ => { PageIndex = 0; await LoadItemsAsync(); });
    public ICommand ApplyFiltersCommand => new RelayCommand(async _ => { PageIndex = 0; await LoadItemsAsync(); });
    public ICommand ClearFiltersCommand => new RelayCommand(async _ =>
    {
        SelectedFilterType = "All";
        SelectedPlayedFilter = "All";
        GenreFilter = string.Empty;
        YearFilter = string.Empty;
        SearchText = string.Empty;
        PageIndex = 0;
        await LoadItemsAsync();
    });
    public ICommand RefreshCommand => new RelayCommand(async _ =>
    {
        _viewsKey = null;
        _viewsLoaded = false;
        await LoadAsync();
    });
    public ICommand HomeCommand => new RelayCommand(async _ =>
    {
        _path.Clear();
        _currentFolder = null;
        PageIndex = 0;
        await LoadAsync();
    });
    public ICommand NextPageCommand => new RelayCommand(async _ => { if (CanGoNext) { PageIndex++; await LoadItemsAsync(); } });
    public ICommand PrevPageCommand => new RelayCommand(async _ => { if (CanGoPrev) { PageIndex--; await LoadItemsAsync(); } });
    public ICommand BackCommand => new RelayCommand(async _ =>
    {
        if (_path.Count <= 1) return;
        _path.RemoveAt(_path.Count - 1);
        _currentFolder = _path[^1];
        PageIndex = 0;
        await LoadItemsAsync();
    });
    public ICommand ToggleViewCommand => new RelayCommand(_ => IsGrid = !IsGrid);

    public async Task LoadAsync() => await RunExclusiveAsync(async () =>
    {
        if (!await EnsureViewsAsync()) return;
        await LoadItemsCoreAsync();
    });

    private async Task RunExclusiveAsync(Func<Task> action)
    {
        await _gate.WaitAsync();
        try { await action(); }
        finally { _gate.Release(); }
    }

    private async Task<bool> EnsureViewsAsync()
    {
        var api = _main.Connection.Api;
        if (api is null) { ErrorText = "Not connected to a server."; return false; }
        if (_main.Connection.RequiresUserSelection)
        {
            ErrorText = "Choose an Emby user before browsing libraries.";
            return false;
        }

        // A different server or user invalidates every cached view; otherwise
        // switching profiles would show another server's libraries.
        var key = $"{_main.Connection.ServerId}|{api.UserId}";
        if (_viewsKey != key)
        {
            _viewsKey = key;
            _viewsLoaded = false;
            _path.Clear();
            _currentFolder = null;
            Items.Clear();
        }
        if (_viewsLoaded) return true;

        try
        {
            var views = await api.GetUserViewsAsync();
            Libraries.Clear();
            var viewCache = ImageCacheFactory.Create(api, _main);
            foreach (var view in views?.Items ?? new List<BaseItemDto>())
            {
                var tile = new ItemTile(view);
                Libraries.Add(tile);
                _ = tile.LoadImageAsync(viewCache);
            }
            _viewsLoaded = true;
            if (_path.Count == 0 && Libraries.Count > 0)
            {
                _selectedLibrary = Libraries[0];
                OnPropertyChanged(nameof(SelectedLibrary));
                _currentFolder = Libraries[0].Item;
                _path.Add(Libraries[0].Item);
            }
            return true;
        }
        catch (Exception ex)
        {
            ErrorText = "Libraries could not be loaded: " + ex.Message;
            Status = ErrorText;
            _main.Logger.Warning("Library", ErrorText);
            return false;
        }
    }

    public Task OpenLibrary(BaseItemDto library) => RunExclusiveAsync(async () =>
    {
        if (!await EnsureViewsAsync()) return;
        _path.Clear();
        _path.Add(library);
        _currentFolder = library;
        PageIndex = 0;
        SearchText = string.Empty;
        await LoadItemsCoreAsync();
    });

    private async Task OpenItem(BaseItemDto item)
    {
        if (item.IsFolder == true)
        {
            _path.Add(item);
            _currentFolder = item;
            PageIndex = 0;
            await LoadItemsAsync();
        }
        else _main.ShowDetails(item);
    }

    private static string? MapFilterType(string filter) => filter switch
    {
        "Movies" => "Movie",
        "Series" => "Series",
        "Episodes" => "Episode",
        "Albums" => "MusicAlbum",
        "Songs" => "Audio",
        "Music Videos" => "MusicVideo",
        "Box Sets" => "BoxSet",
        "Videos" => "Video",
        _ => null
    };

    public async Task LoadItemsAsync() => await RunExclusiveAsync(LoadItemsCoreAsync);

    private async Task LoadItemsCoreAsync()
    {
        var api = _main.Connection.Api;
        if (api is null || _currentFolder is null) return;

        IsLoading = true;
        Status = "Loading…";
        ErrorText = string.Empty;
        try
        {
            var searching = !string.IsNullOrWhiteSpace(SearchText);
            var filtered = SelectedFilterType != "All" || SelectedPlayedFilter != "All"
                           || !string.IsNullOrWhiteSpace(GenreFilter) || !string.IsNullOrWhiteSpace(YearFilter);
            var query = new ItemQuery
            {
                ParentId = _currentFolder.Id,
                StartIndex = PageIndex * PageSize,
                Limit = PageSize,
                SortBy = SortBy,
                SortOrder = SortOrder,
                SearchTerm = searching ? SearchText.Trim() : null,
                IncludeItemTypes = MapFilterType(SelectedFilterType),
                IsPlayed = SelectedPlayedFilter == "Played" ? true
                    : SelectedPlayedFilter == "Unplayed" ? false : null,
                IsFavorite = SelectedPlayedFilter == "Favorites" ? true : null,
                Genres = string.IsNullOrWhiteSpace(GenreFilter) ? null : GenreFilter.Trim(),
                Years = string.IsNullOrWhiteSpace(YearFilter) ? null : YearFilter.Trim(),
                Recursive = searching || filtered
            };

            var result = await api.GetItemsAsync(query);
            Items.Clear();
            var cache = ImageCacheFactory.Create(api, _main);
            if (result is not null)
            {
                _totalItems = result.TotalRecordCount ?? result.Items.Count;
                foreach (var item in result.Items)
                {
                    var tile = new ItemTile(item);
                    Items.Add(tile);
                    _ = tile.LoadImageAsync(cache);
                }
            }
            else _totalItems = 0;

            Breadcrumb = _path.Count == 0
                ? "Libraries"
                : string.Join("  ›  ", _path.Select(p => p.Name));
            Status = _totalItems == 0
                ? "No items match the current filters."
                : $"{_totalItems} item(s) · page {PageIndex + 1}/{PageCount}";
            OnPropertyChanged(nameof(PageCount));
            RaiseNavigation();
        }
        catch (Exception ex)
        {
            ErrorText = "Could not load items: " + ex.Message;
            Status = ErrorText;
            _main.Logger.Warning("Library", ErrorText);
        }
        finally { IsLoading = false; }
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
    private string _tagline = string.Empty;
    private string _genres = string.Empty;
    private string _ratings = string.Empty;
    private string _studios = string.Empty;
    private string _directors = string.Empty;
    private string _writers = string.Empty;
    private string _cast = string.Empty;
    private string _fileInfo = string.Empty;
    private string _technical = string.Empty;
    private string _playbackStats = string.Empty;
    private string _providerIds = string.Empty;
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
    public string Tagline { get => _tagline; set => Set(ref _tagline, value); }
    public string Genres { get => _genres; set => Set(ref _genres, value); }
    public string Ratings { get => _ratings; set => Set(ref _ratings, value); }
    public string Studios { get => _studios; set => Set(ref _studios, value); }
    public string Directors { get => _directors; set => Set(ref _directors, value); }
    public string Writers { get => _writers; set => Set(ref _writers, value); }
    public string Cast { get => _cast; set => Set(ref _cast, value); }
    public string FileInfo { get => _fileInfo; set => Set(ref _fileInfo, value); }
    public string Technical { get => _technical; set => Set(ref _technical, value); }
    public string PlaybackStats { get => _playbackStats; set => Set(ref _playbackStats, value); }
    public string ProviderIds { get => _providerIds; set => Set(ref _providerIds, value); }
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
    public ICommand ToggleFavoriteCommand => new RelayCommand(async obj =>
    {
        var target = (obj as ItemTile)?.Item ?? Item;
        if (target?.Id is null || _main.Connection.Api is null) return;
        var next = !(target.UserData?.IsFavorite ?? false);
        await _main.Connection.Api.SetFavoriteAsync(target.Id, next);
        if (obj is ItemTile tile) tile.ApplyUserData(favorite: next);
        if (ReferenceEquals(target, Item)) Load(target);
    });
    public ICommand TogglePlayedCommand => new RelayCommand(async obj =>
    {
        var target = (obj as ItemTile)?.Item ?? Item;
        if (target?.Id is null || _main.Connection.Api is null) return;
        var next = !(target.UserData?.Played ?? false);
        await _main.Connection.Api.SetPlayedAsync(target.Id, next);
        if (obj is ItemTile tile) tile.ApplyUserData(played: next);
        if (ReferenceEquals(target, Item)) Load(target);
    });
    // Backwards-compatible alias used by the existing details view.
    public ICommand MarkPlayedCommand => TogglePlayedCommand;

    public void Load(BaseItemDto item)
    {
        Item = item;
        Title = item.Name ?? "(untitled)";
        Subtitle = string.Join(" · ", new[]
        {
            item.Type ?? string.Empty,
            item.ProductionYear?.ToString() ?? string.Empty
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        Overview = string.IsNullOrWhiteSpace(item.Overview) ? "No description available." : item.Overview;
        Tagline = item.Taglines?.FirstOrDefault() ?? string.Empty;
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
            Item = full;
            var cache = ImageCacheFactory.Create(api, _main);
            var perf = _main.Settings.Current.Performance;
            PosterPath = await cache.GetImageAsync(full, "Primary", Math.Max(1, perf.PosterRequestWidth));
            BackdropPath = await cache.GetImageAsync(full, "Backdrop", Math.Max(1, perf.BackdropRequestWidth));

            var source = full.MediaSources?.FirstOrDefault();
            var video = source?.MediaStreams?.FirstOrDefault(s => s.Type == MediaStreamType.Video)
                        ?? full.MediaStreams?.FirstOrDefault(s => s.Type == MediaStreamType.Video);
            var audioStreams = source?.MediaStreams?.Where(s => s.Type == MediaStreamType.Audio).ToList()
                              ?? full.MediaStreams?.Where(s => s.Type == MediaStreamType.Audio).ToList()
                              ?? new List<MediaStream>();
            var subtitleStreams = source?.MediaStreams?.Where(s => s.Type == MediaStreamType.Subtitle).ToList()
                                  ?? full.MediaStreams?.Where(s => s.Type == MediaStreamType.Subtitle).ToList()
                                  ?? new List<MediaStream>();

            Specs = string.Join(" · ", new[]
            {
                video is null ? string.Empty : $"{video.Width}x{video.Height}",
                video?.Codec?.ToUpperInvariant() ?? string.Empty,
                video?.AverageFrameRate is { } fps ? $"{fps:0.00} fps" : string.Empty,
                source?.Container?.ToUpperInvariant() ?? full.Container?.ToUpperInvariant() ?? string.Empty,
                source?.Size.HasValue == true ? $"{source.Size.Value / 1024 / 1024} MB" : string.Empty
            }.Where(x => !string.IsNullOrWhiteSpace(x)));

            Technical = string.Join(Environment.NewLine, new[]
            {
                video?.Width is { } w && video.Height is { } h ? $"Resolution: {w} x {h}" : string.Empty,
                string.IsNullOrWhiteSpace(video?.Codec) ? string.Empty : $"Video codec: {video!.Codec!.ToUpperInvariant()}",
                video?.AverageFrameRate is { } frame ? $"Frame rate: {frame:0.00} fps" : string.Empty,
                video?.BitRate is { } vbitrate ? $"Video bitrate: {vbitrate / 1000} kbps" : string.Empty,
                string.IsNullOrWhiteSpace(full.VideoCodec) ? string.Empty : $"Item video codec: {full.VideoCodec!.ToUpperInvariant()}",
                string.IsNullOrWhiteSpace(full.AudioCodec) ? string.Empty : $"Item audio codec: {full.AudioCodec!.ToUpperInvariant()}",
                source?.Bitrate is { } bitrate ? $"Overall bitrate: {bitrate / 1000} kbps" : string.Empty,
                string.IsNullOrWhiteSpace(source?.Container) ? string.Empty : $"Container: {source!.Container!.ToUpperInvariant()}"
            }.Where(x => !string.IsNullOrWhiteSpace(x)));

            FileInfo = string.Join(Environment.NewLine, new[]
            {
                string.IsNullOrWhiteSpace(source?.Path) ? full.Path ?? "Not reported" : source!.Path!,
                source?.Size is { } size ? $"{size / 1024.0 / 1024.0 / 1024.0:0.00} GB" : string.Empty,
                source?.Protocol is { } protocol ? $"Protocol: {protocol}" : string.Empty
            }.Where(x => !string.IsNullOrWhiteSpace(x)));

            Audio = audioStreams.Count == 0 ? "None reported" : string.Join("\n", audioStreams.Select(s =>
                $"#{s.Index} {s.DisplayTitle ?? s.Codec} ({s.Channels}ch, {s.Language ?? "und"}{(s.IsDefault == true ? ", default" : string.Empty)})"));
            Subtitles = subtitleStreams.Count == 0 ? "None reported" : string.Join("\n", subtitleStreams.Select(s =>
                $"#{s.Index} {s.DisplayTitle ?? s.Codec} ({s.Language ?? "und"}){(s.IsForced == true ? ", forced" : string.Empty)}{(s.IsExternal == true ? ", external" : string.Empty)}"));

            Genres = full.Genres is { Count: > 0 } genres ? string.Join(" · ", genres) : "No genres";
            Ratings = string.Join(" · ", new[]
            {
                full.CommunityRating is { } community ? $"Community {community:0.0}/10" : string.Empty,
                full.CriticRating is { } critic ? $"Critic {critic:0}%" : string.Empty,
                string.IsNullOrWhiteSpace(full.OfficialRating) ? string.Empty : $"Rated {full.OfficialRating}"
            }.Where(x => !string.IsNullOrWhiteSpace(x)));
            Studios = full.Studios is { Count: > 0 } studios ? string.Join(", ", studios.Select(s => s.Name)) : "Not reported";

            var people = full.People ?? new List<BaseItemPerson>();
            Directors = JoinPeople(people, PersonType.Director);
            Writers = JoinPeople(people, PersonType.Writer);
            Cast = people.Where(p => p.Type == PersonType.Actor).Take(15)
                .Select(p => $"{p.Name}{(string.IsNullOrWhiteSpace(p.Role) ? string.Empty : " as " + p.Role)}")
                .DefaultIfEmpty("Not reported") is { } cast ? string.Join("\n", cast) : "Not reported";

            PlaybackStats = string.Join(" · ", new[]
            {
                $"Plays: {full.UserData?.PlayCount ?? 0}",
                full.UserData?.Played == true ? "Watched" : "Unwatched",
                full.UserData?.LastPlayedDate is { } last ? "Last played " + PresentationFormat.DateTime(last.LocalDateTime) : string.Empty,
                full.UserData?.IsFavorite == true ? "Favorite" : string.Empty
            }.Where(x => !string.IsNullOrWhiteSpace(x)));

            ProviderIds = full.ProviderIds is { Count: > 0 } ids
                ? string.Join(" · ", ids.Select(kv => $"{kv.Key}: {kv.Value}"))
                : "No external ids";

            Children.Clear();
            if (full.IsFolder == true)
            {
                var query = full.Type == "Series"
                    ? new ItemQuery { ParentId = full.Id, IncludeItemTypes = "Season", SortBy = "SortName", Limit = 100 }
                    : full.Type == "Season"
                        ? new ItemQuery { ParentId = full.Id, IncludeItemTypes = "Episode", SortBy = "IndexNumber", Limit = 200 }
                        : new ItemQuery { ParentId = full.Id, Limit = 200 };
                var children = await api.GetItemsAsync(query);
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

    private static string JoinPeople(List<BaseItemPerson> people, PersonType type) =>
        people.Where(p => p.Type == type)
            .Select(p => p.Name).Distinct().DefaultIfEmpty("Not reported") is { } names
            ? string.Join(", ", names)
            : "Not reported";

    private async Task PlayAsync(bool transcode)
    {
        var api = _main.Connection.Api;
        if (api is null || Item?.Id is null) return;

        if (_main.Settings.Current.Playback.ConfirmBeforePlay)
        {
            var confirm = System.Windows.MessageBox.Show(
                $"Play '{Item.Name}' now?", "Confirm playback",
                System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);
            if (confirm != System.Windows.MessageBoxResult.Yes) return;
        }

        var item = await api.GetItemAsync(Item.Id) ?? Item;
        if (string.Equals(item.MediaType, "Audio", StringComparison.OrdinalIgnoreCase))
        {
            await _main.PlayAudioQueueAsync(new[] { item });
            return;
        }
        await _main.PlayVideoAsync(item, transcode);
    }

    private static string BuildMetadata(BaseItemDto item)
    {
        var lines = new List<string>();
        if (item.Genres?.Count > 0) lines.Add("Genres: " + string.Join(", ", item.Genres.Take(4)));
        if (item.CommunityRating.HasValue) lines.Add($"Rating: {item.CommunityRating.Value:0.0}/10");
        if (!string.IsNullOrWhiteSpace(item.OfficialRating)) lines.Add("Certificate: " + item.OfficialRating);
        if (item.RunTimeTicks.HasValue) lines.Add("Runtime: " + TimeSpan.FromTicks(item.RunTimeTicks.Value).ToString(@"hh\:mm"));
        if (item.PremiereDate.HasValue) lines.Add("Released: " + PresentationFormat.Date(item.PremiereDate.Value));
        if (item.UserData is { } data) lines.Add($"Plays: {data.PlayCount ?? 0} · {(data.Played == true ? "Watched" : "Unwatched")}");
        return string.Join("   ·   ", lines);
    }
}

public sealed class SearchViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string _term = string.Empty;
    private string _status = "Search the connected Emby server for movies, shows, episodes, music and people.";
    private string _errorText = string.Empty;
    private bool _isLoading;

    public SearchViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<ItemTile> Results { get; } = new();
    public string Term { get => _term; set => Set(ref _term, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string ErrorText { get => _errorText; set { if (Set(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrWhiteSpace(_errorText);
    public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }
    public bool HasResults => Results.Count > 0;

    public ICommand SearchCommand => new RelayCommand(async _ => await SearchAsync());
    public ICommand ClearCommand => new RelayCommand(_ =>
    {
        Term = string.Empty;
        Results.Clear();
        Status = "Search the connected Emby server for movies, shows, episodes, music and people.";
        ErrorText = string.Empty;
        OnPropertyChanged(nameof(HasResults));
    });
    public ICommand OpenItemCommand => new RelayCommand(obj =>
    {
        if (obj is ItemTile tile) _main.ShowDetails(tile.Item);
    });
    public ICommand PlayCommand => new RelayCommand(async obj =>
    {
        if (obj is ItemTile tile && _main.Connection.Playback is not null)
            await _main.PlayItemAsync(tile.Item);
    });
    public ICommand ToggleFavoriteCommand => new RelayCommand(async obj =>
    {
        if (obj is not ItemTile tile || tile.Item.Id is null || _main.Connection.Api is null) return;
        var next = !(tile.Item.UserData?.IsFavorite ?? false);
        await _main.Connection.Api.SetFavoriteAsync(tile.Item.Id, next);
        tile.ApplyUserData(favorite: next);
    });
    public ICommand TogglePlayedCommand => new RelayCommand(async obj =>
    {
        if (obj is not ItemTile tile || tile.Item.Id is null || _main.Connection.Api is null) return;
        var next = !(tile.Item.UserData?.Played ?? false);
        await _main.Connection.Api.SetPlayedAsync(tile.Item.Id, next);
        tile.ApplyUserData(played: next);
    });

    public async Task SearchAsync()
    {
        var api = _main.Connection.Api;
        if (api is null) { ErrorText = "Not connected to a server."; return; }
        if (string.IsNullOrWhiteSpace(Term)) { Status = "Enter a search term."; return; }

        IsLoading = true;
        ErrorText = string.Empty;
        Status = "Searching…";
        try
        {
            var result = await api.SearchAsync(Term.Trim());
            Results.Clear();
            var cache = ImageCacheFactory.Create(api, _main);
            foreach (var item in result?.Items ?? new List<BaseItemDto>())
            {
                var tile = new ItemTile(item);
                Results.Add(tile);
                _ = tile.LoadImageAsync(cache);
            }
            Status = Results.Count == 0
                ? $"No results for '{Term.Trim()}'."
                : $"{result?.TotalRecordCount ?? Results.Count} result(s) for '{Term.Trim()}'.";
            OnPropertyChanged(nameof(HasResults));
        }
        catch (Exception ex)
        {
            ErrorText = "Search failed: " + ex.Message;
            Status = ErrorText;
            _main.Logger.Warning("Search", ErrorText);
        }
        finally { IsLoading = false; }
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
