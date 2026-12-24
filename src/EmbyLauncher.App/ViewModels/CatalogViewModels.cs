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
    public bool IsContainer => IsFolder || Item.Type is "Series" or "Season" or "MusicArtist"
        or "MusicAlbum" or "BoxSet" or "Playlist" or "CollectionFolder" or "Folder" or "UserView";
    public bool Played => Item.UserData?.Played == true;
    public bool Favorite => Item.UserData?.IsFavorite == true;
    public bool IsPlayable => !IsFolder && Item.Type is not ("Series" or "Season" or "CollectionFolder"
        or "Folder" or "MusicArtist" or "MusicAlbum" or "Person" or "Studio" or "Genre");

    /// <summary>Artwork aspect group: episodes use wide (16:9) thumbnails, music uses square art.</summary>
    public bool IsWideArtwork => string.Equals(Item.Type, "Episode", StringComparison.OrdinalIgnoreCase);
    public bool IsSquareArtwork =>
        string.Equals(Item.Type, "Audio", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Item.Type, "MusicAlbum", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Item.Type, "MusicArtist", StringComparison.OrdinalIgnoreCase);

    private double _artworkWidth = 170;
    private double _artworkHeight = 255;
    public double ArtworkWidth { get => _artworkWidth; private set => Set(ref _artworkWidth, value); }
    public double ArtworkHeight { get => _artworkHeight; private set => Set(ref _artworkHeight, value); }

    public void SetArtworkSize(double width, double height)
    {
        ArtworkWidth = Math.Max(1, width);
        ArtworkHeight = Math.Max(1, height);
    }

    /// <summary>Secondary line displayed over the artwork (progress, year, episode, runtime).</summary>
    public string OverlayMeta
    {
        get
        {
            var progress = ProgressText;
            if (IsWideArtwork)
            {
                var code = Item.ParentIndexNumber.HasValue && Item.IndexNumber.HasValue
                    ? $"S{Item.ParentIndexNumber:00}E{Item.IndexNumber:00}"
                    : string.Empty;
                var extra = !string.IsNullOrWhiteSpace(progress)
                    ? progress
                    : !string.IsNullOrWhiteSpace(Item.SeriesName)
                        ? Item.SeriesName!
                        : FormatRuntime(Item.RunTimeTicks);
                return string.Join(" · ", new[] { code, extra }.Where(s => !string.IsNullOrWhiteSpace(s)));
            }
            if (IsSquareArtwork)
            {
                var artist = Item.AlbumArtist ?? Item.SeriesName ?? string.Join(", ", Item.Artists ?? new List<string>());
                return string.IsNullOrWhiteSpace(artist) ? progress : artist;
            }
            if (!string.IsNullOrWhiteSpace(progress))
            {
                return string.Join(" · ", new[]
                {
                    Item.ProductionYear?.ToString(),
                    progress
                }.Where(s => !string.IsNullOrWhiteSpace(s)));
            }
            return string.Join(" · ", new[]
            {
                Item.ProductionYear?.ToString(),
                FormatRuntime(Item.RunTimeTicks),
                Item.Type is "Series" ? "TV series" : string.Empty
            }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
    }

    private static string FormatRuntime(long? ticks)
    {
        if (ticks is not { } value || value <= 0) return string.Empty;
        var time = TimeSpan.FromTicks(value);
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}h {time.Minutes}m"
            : $"{Math.Max(1, time.Minutes)}m";
    }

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

    /// <summary>
    /// Load the artwork suitable for a homepage artwork-first tile at the size
    /// chosen in Settings (episodes use Thumb, other media use Primary).
    /// </summary>
    public async Task LoadHomeImageAsync(ImageCache cache, int width, CancellationToken ct = default)
    {
        IsImageLoading = true;
        OnPropertyChanged(nameof(HasImage));
        OnPropertyChanged(nameof(NoImage));
        try
        {
            var requestedWidth = Math.Max(120, width);
            var type = IsWideArtwork ? "Thumb" : "Primary";
            ImagePath = await cache.GetImageAsync(Item, type, requestedWidth, 0, ct);
            if (ImagePath is null && type != "Primary")
                ImagePath = await cache.GetImageAsync(Item, "Primary", requestedWidth, 0, ct);
        }
        catch (OperationCanceledException) { /* load cancelled with the page */ }
        finally
        {
            IsImageLoading = false;
            OnPropertyChanged(nameof(ImagePath));
            OnPropertyChanged(nameof(HasImage));
            OnPropertyChanged(nameof(NoImage));
        }
    }

    /// <summary>
    /// Load landscape artwork for the Library page (Backdrop/Thumb/Primary
    /// fallback, cropped to 16:9 by the tile template).
    /// </summary>
    public async Task LoadLibraryImageAsync(ImageCache cache, int width, CancellationToken ct = default)
    {
        IsImageLoading = true;
        OnPropertyChanged(nameof(HasImage));
        OnPropertyChanged(nameof(NoImage));
        try
        {
            ImagePath = await cache.GetLandscapeImageAsync(Item, Math.Max(160, width), ct);
        }
        catch (OperationCanceledException) { /* cancelled when the page changes */ }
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
        OnPropertyChanged(nameof(OverlayMeta));
    }

    private static string BuildSubtitle(BaseItemDto item)
    {
        if (item.Type == "Episode")
        {
            var code = item.ParentIndexNumber.HasValue && item.IndexNumber.HasValue
                ? $"S{item.ParentIndexNumber:00}E{item.IndexNumber:00}"
                : string.Empty;
            var series = item.SeriesName ?? string.Empty;
            var runtime = FormatRuntime(item.RunTimeTicks);
            return string.Join(" · ", new[] { code, series, runtime }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
        }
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
        if (item.Type == "Audio")
            return string.Join(" · ", new[] { item.AlbumArtist, item.Album }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (item.Type == "BoxSet") return "Collection";
        if (item.Type == "Person") return item.PrimaryImageTag is null ? "Person" : item.Type!;
        if (item.CollectionType is { } collection)
            return item.ChildCount is { } count
                ? $"{FriendlyCollection(collection)} · {count} items"
                : FriendlyCollection(collection);
        if (item.IsFolder == true) return $"{item.ChildCount ?? 0} items";
        var runtimeText = FormatRuntime(item.RunTimeTicks);
        var rating = item.CommunityRating is { } score ? $"★ {score:0.0}" : string.Empty;
        var yearOrType = item.ProductionYear?.ToString() ?? item.MediaType ?? string.Empty;
        return string.Join(" · ", new[] { runtimeText, yearOrType, rating }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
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
        "mixed" => "Mixed media",
        _ => collectionType
    };
}

/// <summary>Builds an ImageCache wired to the current performance tunables.</summary>
internal static class ImageCacheFactory
{
    public static ImageCache Create(EmbyApiClient api, MainViewModel main)
    {
        var perf = main.Settings.Current.Performance;
        var profile = main.Connection.Profile ?? main.Settings.ActiveProfile;
        var scope = SettingsManager.BuildUserScopeKey(
            profile, main.Connection.ServerId, main.Connection.User?.Id ?? profile?.UserId);
        return new ImageCache(api, main.Logger, perf.ConcurrentImageRequests, perf.ImageCacheLimitMb,
            main.Settings.Storage.ArtworkCacheDirectory, scope);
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

    /// <summary>Resolved Emby library for the section heading (null = libraries root).</summary>
    public BaseItemDto? NavigationTarget { get; private set; }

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

    /// <summary>Headings are functional navigation targets whenever the section has content.</summary>
    public bool CanNavigate => !IsEmpty || IsLibrary;

    public string NavigationToolTip => NavigationTarget?.Name is { Length: > 0 } name
        ? $"Open the {name} library"
        : "Open Libraries";

    public void SetNavigationTarget(BaseItemDto? target)
    {
        NavigationTarget = target;
        OnPropertyChanged(nameof(NavigationTarget));
        OnPropertyChanged(nameof(NavigationToolTip));
        OnPropertyChanged(nameof(CanNavigate));
    }

    public void NotifyContents()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasLibraryItems));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanNavigate));
        OnPropertyChanged(nameof(NavigationToolTip));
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
    private bool _animationsEnabled = true;

    // TTL + in-flight dedupe. Navigation (and OnConnectedAsync) both call
    // LoadAsync(); without this gate the same Emby queries would run twice.
    private readonly object _loadSync = new();
    private Task? _inFlightLoad;
    private DateTime _lastLoadedUtc;
    private bool _hasLoaded;
    private CancellationTokenSource? _loadCts;
    private int _loadGeneration;

    // Homepage artwork metrics driven by Display.HomeArtworkWidth/Settings.
    private double _posterWidth = 170;
    private double _posterHeight = 255;
    private double _wideWidth = 306;
    private double _wideHeight = 172;
    private double _squareSize = 170;

    public DashboardViewModel(MainViewModel main)
    {
        _main = main;
        _animationsEnabled = main.Settings.Current.Display.AnimationsEnabled;
        RefreshArtworkMetrics(notify: false);
        _main.Settings.SettingsSaved += OnSettingsSaved;
    }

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
    public bool AnimationsEnabled => _animationsEnabled;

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
        if (FeaturedItem is not null)
        {
            var queue = Sections
                .FirstOrDefault(s => s.Items.Any(t =>
                    string.Equals(t.Item.Id, FeaturedItem.Id, StringComparison.OrdinalIgnoreCase)))?
                .Items.Select(t => t.Item).ToList();
            await _main.PlayItemAsync(FeaturedItem, false, queue);
        }
    });
    public bool ShowFeaturedDetailsButton => _main.IsDetailsPageEnabled;
    // Details is hidden for now; kept for later. Remove the button when hidden.
    public ICommand FeaturedDetailsCommand => new RelayCommand(_ =>
    {
        if (FeaturedItem is not null) _main.ShowDetails(FeaturedItem);
    });

    public ICommand OpenLibraryCommand => new RelayCommand(async obj =>
    {
        if (obj is not ItemTile tile) return;
        await _main.OpenLibraryAsync(tile.Item);
    });

    /// <summary>Navigate a Home section heading to its resolved library (or the Libraries root).</summary>
    public ICommand OpenSectionCommand => new RelayCommand(obj =>
    {
        if (obj is HomeSection section) _ = OpenSectionAsync(section);
    });

    public async Task OpenSectionAsync(HomeSection section)
    {
        // Do not let Library auto-open the first library while we are opening
        // this section's explicit target; that race lost the library ID.
        if (section.NavigationTarget is { } target)
        {
            if (target.Type is "CollectionFolder" or "UserView" && target.IsFolder == true &&
                !string.IsNullOrWhiteSpace(target.CollectionType))
                await _main.OpenLibraryAsync(target);
            else
                await _main.OpenLibraryContainerAsync(target);
        }
        else
            _main.ShowLibraryRoot();
    }

    public ICommand OpenItemCommand => new RelayCommand(async obj =>
    {
        if (obj is not ItemTile tile) return;
        if (tile.IsPlayable)
        {
            var queue = Sections
                .SelectMany(s => s.Items)
                .Where(t => t.IsPlayable)
                .Select(t => t.Item)
                .ToList();
            await _main.PlayItemAsync(tile.Item, false, queue);
        }
        else
        {
            // Collections, series, seasons and folders open on the Library page.
            await _main.OpenLibraryContainerAsync(tile.Item);
        }
    });
    public ICommand PlayCommand => new RelayCommand(async obj =>
    {
        if (obj is not ItemTile tile || _main.Connection.Playback is null) return;
        // Provide the surrounding row as the standalone-video queue so the
        // player can offer Previous/Next when no series context exists.
        var queue = Sections.FirstOrDefault(s => s.Items.Contains(tile))?.Items
            .Select(t => t.Item).ToList();
        await _main.PlayItemAsync(tile.Item, false, queue);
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
            {
                if (!force) return _inFlightLoad;
                try { _loadCts?.Cancel(); } catch { /* already disposed */ }
            }
            try { _loadCts?.Dispose(); } catch { /* ignore */ }
            _loadCts = new CancellationTokenSource();
            var generation = ++_loadGeneration;
            _inFlightLoad = LoadCoreAsync(force, generation, _loadCts.Token);
            return _inFlightLoad;
        }
    }

    private void MarkLoaded()
    {
        _lastLoadedUtc = DateTime.UtcNow;
        _hasLoaded = true;
        IsLoaded = true;
    }

    /// <summary>Remembers the Home scroll offset for Back restoration.</summary>
    public void UpdateHomeScroll(double offset) => _main.RememberHomeScroll(offset);

    /// <summary>Returns a pending Home scroll restore offset (null when not restoring).</summary>
    public double? ConsumeHomeScrollRestore() => _main.ConsumeHomeScrollRestore();

    private static async Task<QueryResultBaseItemDto?> QuerySafeAsync(
        Func<CancellationToken, Task<QueryResultBaseItemDto?>> query, string errorPrefix,
        ConcurrentBag<string> errors, CancellationToken ct)
    {
        try { return await query(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { errors.Add(errorPrefix + " " + ex.Message); return null; }
    }

    private async Task LoadCoreAsync(bool force, int generation, CancellationToken ct)
    {
        var api = _main.Connection.Api;
        if (api is null)
        {
            ErrorText = "Not connected to a server.";
            return;
        }

        if (generation == _loadGeneration)
        {
            IsLoading = true;
            ErrorText = string.Empty;
        }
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
                if (generation == _loadGeneration)
                {
                    Sections.Clear();
                    OnPropertyChanged(nameof(HasSections));
                    MarkLoaded();
                }
                return;
            }

            var prefs = _main.Settings.Current.HomeScreen;
            var errors = new ConcurrentBag<string>();
            var limit = Math.Max(1, prefs.ItemLimit);
            var cache = ImageCacheFactory.Create(api, _main);
            var hidden = new HashSet<string>(prefs.HiddenLibraryIds ?? new List<string>());
            var viewsTask = QuerySafeAsync(ct => api.GetUserViewsAsync(ct),
                "Libraries could not be loaded:", errors, ct);

            BaseItemDto? featured = null;
            var newSections = new List<HomeSection>();
            var usedServerSections = false;
            QueryResultBaseItemDto? views = null;

            // Server-provided home sections (Emby Server 4.10.0.4+) are the
            // reference behavior: the server owns section order, names and
            // contents. Only fall back to the legacy fixed queries when the
            // server does not support or does not return sections.
            if (IsVersionAtLeast(serverVersion, 4, 10, 0, 4))
            {
                List<ContentSection>? serverSections = null;
                try { serverSections = await api.GetHomeSectionsAsync(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { errors.Add("Home sections could not be loaded: " + ex.Message); }

                if (serverSections is { Count: > 0 })
                {
                    usedServerSections = true;
                    var sectionQueries = new List<(ContentSection Section, Task<QueryResultBaseItemDto?> Task)>();
                    foreach (var section in serverSections)
                    {
                        if (string.IsNullOrWhiteSpace(section.Id)) continue;
                        var sectionType = section.SectionType ?? string.Empty;
                        if (sectionType.Equals("latestdownloads", StringComparison.OrdinalIgnoreCase) ||
                            sectionType.Equals("appinfo", StringComparison.OrdinalIgnoreCase)) continue;
                        var sectionId = section.Id;
                        var sectionName = section.Name ?? sectionId;
                        sectionQueries.Add((section,
                            QuerySafeAsync(innerCt => api.GetHomeSectionItemsAsync(sectionId, limit, innerCt),
                                $"Home section '{sectionName}' could not be loaded:", errors, ct)));
                    }

                    await Task.WhenAll(sectionQueries.Select(s => s.Task));
                    views = await viewsTask;
                    var visibleLibraries = (views?.Items ?? new List<BaseItemDto>())
                        .Where(v => v.Id is null || !hidden.Contains(v.Id)).ToList();
                    // Known collections (BoxSets) let collection headings open the
                    // collection itself rather than the whole owning library.
                    List<BaseItemDto> knownCollections = new();
                    try
                    {
                        var collections = await api.GetItemsAsync(new ItemQuery
                        {
                            Recursive = true,
                            IncludeItemTypes = "BoxSet",
                            SortBy = "SortName",
                            SortOrder = "Ascending",
                            Limit = 200
                        }, ct);
                        knownCollections = collections?.Items ?? new List<BaseItemDto>();
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex) { errors.Add("Collections could not be loaded: " + ex.Message); }

                    var featuredPool = new List<BaseItemDto>();
                    var index = 0;
                    foreach (var (section, task) in sectionQueries)
                    {
                        ct.ThrowIfCancellationRequested();
                        var items = (await task)?.Items ?? new List<BaseItemDto>();
                        var isLibrary = IsLibrarySection(section, items);
                        if (isLibrary)
                            items = items.Where(v => v.Id is null || !hidden.Contains(v.Id)).ToList();
                        var title = !string.IsNullOrWhiteSpace(section.CustomName) ? section.CustomName!
                            : !string.IsNullOrWhiteSpace(section.Name) ? section.Name!
                            : "Home";
                        var key = "server:" + (section.Id ?? (index + 1).ToString());
                        var sectionParentId = !string.IsNullOrWhiteSpace(section.ParentId)
                            ? section.ParentId
                            : section.ParentItem?.Id;
                        var sectionCollectionType = !string.IsNullOrWhiteSpace(section.CollectionType)
                            ? section.CollectionType
                            : !string.IsNullOrWhiteSpace(section.ViewType)
                                ? section.ViewType
                                : section.ParentItem?.CollectionType;
                        // Server-provided ParentItem identifies the exact container
                        // (for example a BoxSet collection) for the heading target.
                        BaseItemDto? explicitTarget = null;
                        if (section.ParentItem is { Id: not null } parentItem &&
                            (string.IsNullOrWhiteSpace(sectionParentId) ||
                             string.Equals(parentItem.Id, sectionParentId, StringComparison.OrdinalIgnoreCase)))
                        {
                            explicitTarget = parentItem;
                        }
                        await AddSectionAsync(newSections, key, title, isLibrary, items,
                            isLibrary ? "No libraries are shared with this account." : "Nothing to show here yet.",
                            cache, ct, visibleLibraries, sectionCollectionType, sectionParentId,
                            explicitTarget, knownCollections);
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
                    favoritesTask = null, watchedTask = null, nextUpTask = null;
                if (prefs.ShowContinueWatching)
                    resumeTask = QuerySafeAsync(innerCt => api.GetResumeItemsAsync(limit, innerCt),
                        "Continue Watching could not be loaded:", errors, ct);
                if (prefs.ShowNextUp)
                    nextUpTask = QuerySafeAsync(innerCt => api.GetNextUpAsync(limit, innerCt),
                        "Next Up could not be loaded:", errors, ct);
                if (prefs.ShowRecentlyAdded)
                    recentTask = QuerySafeAsync(innerCt => api.GetLatestItemsAsync(limit, innerCt),
                        "Recently Added could not be loaded:", errors, ct);
                if (prefs.ShowFavorites)
                    favoritesTask = QuerySafeAsync(innerCt => api.GetFavoritesAsync(limit, innerCt),
                        "Favorites could not be loaded:", errors, ct);
                if (prefs.ShowRecommended)
                    watchedTask = QuerySafeAsync(innerCt => api.GetItemsAsync(new ItemQuery
                    {
                        Recursive = true, IsPlayed = true, Limit = limit,
                        SortBy = "DatePlayed", SortOrder = "Descending", MediaTypes = "Video,Audio"
                    }, innerCt), "Recently Watched could not be loaded:", errors, ct);

                var pending = new List<Task> { viewsTask };
                if (resumeTask is not null) pending.Add(resumeTask);
                if (nextUpTask is not null) pending.Add(nextUpTask);
                if (recentTask is not null) pending.Add(recentTask);
                if (favoritesTask is not null) pending.Add(favoritesTask);
                if (watchedTask is not null) pending.Add(watchedTask);
                await Task.WhenAll(pending);

                var resume = resumeTask is null ? null : await resumeTask;
                var nextUp = nextUpTask is null ? null : await nextUpTask;
                var recent = recentTask is null ? null : await recentTask;
                var favorites = favoritesTask is null ? null : await favoritesTask;
                var watched = watchedTask is null ? null : await watchedTask;

                views = await viewsTask;
                var libraryItems = views?.Items ?? new List<BaseItemDto>();
                libraryItems = libraryItems.Where(v => v.Id is null || !hidden.Contains(v.Id)).ToList();

                var order = (prefs.SectionOrder is { Count: > 0 }
                    ? prefs.SectionOrder
                    : new List<string> { "Libraries", "ContinueWatching", "NextUp", "RecentlyAdded", "Favorites", "Recommended" }).ToList();
                if (prefs.ShowNextUp &&
                    !order.Any(k => string.Equals(k, "NextUp", StringComparison.OrdinalIgnoreCase)))
                {
                    var resumeIndex = order.FindIndex(k =>
                        string.Equals(k, "ContinueWatching", StringComparison.OrdinalIgnoreCase));
                    order.Insert(resumeIndex >= 0 ? resumeIndex + 1 : 0, "NextUp");
                }

                foreach (var key in order)
                {
                    ct.ThrowIfCancellationRequested();
                    switch (key)
                    {
                        case "Libraries" when prefs.ShowLibraries:
                            await AddSectionAsync(newSections, "Libraries", "My Libraries", isLibrary: true, libraryItems,
                                "No libraries are shared with this account.", cache, ct, libraryItems);
                            break;
                        case "ContinueWatching" when prefs.ShowContinueWatching:
                            await AddSectionAsync(newSections, "ContinueWatching", "Continue Watching", false, resume?.Items,
                                "Nothing in progress.", cache, ct, libraryItems);
                            break;
                        case "NextUp" when prefs.ShowNextUp:
                            await AddSectionAsync(newSections, "NextUp", "Next Up", false, nextUp?.Items,
                                "No episodes are up next.", cache, ct, libraryItems);
                            break;
                        case "RecentlyAdded" when prefs.ShowRecentlyAdded:
                            await AddSectionAsync(newSections, "RecentlyAdded", "Recently Added", false, recent?.Items,
                                "No recently added media.", cache, ct, libraryItems);
                            break;
                        case "Favorites" when prefs.ShowFavorites:
                            await AddSectionAsync(newSections, "Favorites", "Favorites", false, favorites?.Items,
                                "No favorites yet.", cache, ct, libraryItems);
                            break;
                        case "Recommended" when prefs.ShowRecommended:
                            await AddSectionAsync(newSections, "Recommended", "Recently Watched", false, watched?.Items,
                                "Nothing watched yet.", cache, ct, libraryItems);
                            break;
                    }
                }

                featured = resume?.Items?.FirstOrDefault()
                           ?? nextUp?.Items?.FirstOrDefault()
                           ?? recent?.Items?.FirstOrDefault()
                           ?? watched?.Items?.FirstOrDefault();
            }

            // Hero fallback when server sections contain no playable item.
            if (featured is null)
            {
                var hero = await QuerySafeAsync(innerCt => api.GetResumeItemsAsync(1, innerCt),
                    "Continue Watching could not be loaded:", errors, ct);
                featured = hero?.Items?.FirstOrDefault();
            }

            string? featuredBackdrop = null;
            if (featured is not null)
            {
                featuredBackdrop = await cache.GetImageAsync(featured, "Backdrop",
                    _main.Settings.Current.Performance.BackdropRequestWidth, 0, ct);
                if (featuredBackdrop is null)
                    featuredBackdrop = await cache.GetImageAsync(featured, "Thumb",
                        (int)Math.Round(_wideWidth * 2), 0, ct);
                if (featuredBackdrop is null)
                    featuredBackdrop = await cache.GetImageAsync(featured, "Primary",
                        (int)Math.Round(_posterWidth * 2), 0, ct);
            }

            views ??= await viewsTask;
            var libraryItemsForSummary = (views?.Items ?? new List<BaseItemDto>())
                .Where(v => v.Id is null || !hidden.Contains(v.Id)).ToList();
            var mediaCount = views?.Items.Sum(v => v.RecursiveItemCount ?? v.ChildCount ?? 0) ?? 0;

            ct.ThrowIfCancellationRequested();
            if (generation != _loadGeneration) return;

            Sections.Clear();
            foreach (var section in newSections) Sections.Add(section);

            FeaturedItem = featured;
            if (featured is not null)
            {
                FeaturedTitle = featured.Name ?? "Featured";
                FeaturedOverview = TruncateHeroOverview(featured.Overview);
                FeaturedMeta = string.Join(" · ", new[]
                {
                    featured.Type ?? string.Empty,
                    featured.ProductionYear?.ToString() ?? string.Empty,
                    featured.CommunityRating is { } rating ? $"★ {rating:0.0}" : string.Empty
                }.Where(s => !string.IsNullOrWhiteSpace(s)));
                FeaturedBackdropPath = featuredBackdrop;
            }
            else
            {
                FeaturedTitle = string.Empty;
                FeaturedOverview = string.Empty;
                FeaturedMeta = string.Empty;
                FeaturedBackdropPath = null;
            }

            Summary = $"{libraryItemsForSummary.Count} libraries · {mediaCount} items indexed";
            ErrorText = errors.Count == 0 ? string.Empty : string.Join(Environment.NewLine, errors);
            OnPropertyChanged(nameof(HasSections));
            MarkLoaded();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Superseded by a newer load/refresh or navigation; keep old sections.
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Home", $"Could not load the home page: {ex.Message}");
            if (generation == _loadGeneration)
                ErrorText = "The home page could not be loaded: " + ex.Message;
        }
        finally
        {
            if (generation == _loadGeneration) IsLoading = false;
        }
    }

    /// <summary>Keeps the cinematic hero overview to a clean 3-4 line block with an ellipsis.</summary>
    private static string TruncateHeroOverview(string? overview, int maxLength = 300)
    {
        if (string.IsNullOrWhiteSpace(overview)) return string.Empty;
        var text = string.Join(" ", overview.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length <= maxLength) return text;
        var cut = text.LastIndexOf(' ', Math.Min(maxLength, text.Length - 1));
        if (cut < maxLength / 2) cut = maxLength;
        return text[..cut].TrimEnd(' ', ',', '.', ';', ':') + "…";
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

    private async Task AddSectionAsync(List<HomeSection> target, string key, string title, bool isLibrary,
        IEnumerable<BaseItemDto>? items, string emptyText, ImageCache cache, CancellationToken ct,
        IReadOnlyList<BaseItemDto>? libraries = null, string? collectionType = null, string? parentId = null,
        BaseItemDto? explicitTarget = null, IReadOnlyList<BaseItemDto>? collections = null)
    {
        var itemList = (items ?? Enumerable.Empty<BaseItemDto>()).ToList();
        var section = new HomeSection(key, title, isLibrary, emptyText);
        var navigationTarget = isLibrary
            ? null
            : explicitTarget
              ?? HomeSectionNavigation.ResolveCollectionTarget(collections, parentId, title)
              ?? HomeSectionNavigation.ResolveLibraryTarget(libraries, collectionType, parentId, title, itemList);
        section.SetNavigationTarget(navigationTarget);
        foreach (var item in itemList)
        {
            ct.ThrowIfCancellationRequested();
            var tile = new ItemTile(item);
            ApplyArtworkMetrics(tile);
            if (isLibrary) section.LibraryItems.Add(tile);
            else section.Items.Add(tile);
            var requestWidth = tile.IsWideArtwork
                ? (int)Math.Round(_wideWidth * 2)
                : (int)Math.Round(_posterWidth * 2);
            _ = tile.LoadHomeImageAsync(cache, requestWidth, ct);
        }
        section.NotifyContents();
        target.Add(section);
        await Task.CompletedTask;
    }

    // ----------------------------------------------------- artwork sizing

    private void OnSettingsSaved(object? sender, EventArgs e)
    {
        void Apply()
        {
            RefreshArtworkMetrics();
            var enabled = _main.Settings.Current.Display.AnimationsEnabled;
            if (_animationsEnabled != enabled)
            {
                _animationsEnabled = enabled;
                OnPropertyChanged(nameof(AnimationsEnabled));
            }
        }
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Apply();
        else dispatcher.BeginInvoke(Apply);
    }

    /// <summary>Recompute homepage tile dimensions from the persisted artwork size setting.</summary>
    public void RefreshArtworkMetrics(bool notify = true)
    {
        var display = _main.Settings.Current.Display;
        var width = Math.Clamp(display.HomeArtworkWidth > 0 ? display.HomeArtworkWidth : 220, 96, 420);
        var posterHeight = Math.Round(width * 1.5);
        var wideWidth = Math.Round(width * 1.8);
        var wideHeight = Math.Round(wideWidth * 9.0 / 16.0);
        var changed = Math.Abs(width - _posterWidth) >= 0.01 ||
                      Math.Abs(posterHeight - _posterHeight) >= 0.01 ||
                      Math.Abs(wideWidth - _wideWidth) >= 0.01 ||
                      Math.Abs(wideHeight - _wideHeight) >= 0.01;

        _posterWidth = width;
        _posterHeight = posterHeight;
        _wideWidth = wideWidth;
        _wideHeight = wideHeight;
        _squareSize = width;

        foreach (var section in Sections)
        {
            foreach (var tile in section.Items) ApplyArtworkMetrics(tile);
            foreach (var tile in section.LibraryItems) ApplyArtworkMetrics(tile);
        }
        if (notify && changed)
        {
            OnPropertyChanged(nameof(ArtworkWidth));
            OnPropertyChanged(nameof(ArtworkHeight));
        }
    }

    public double ArtworkWidth => _posterWidth;
    public double ArtworkHeight => _posterHeight;

    // ---- navigation affordances (delegated to the shell view model) ----
    public bool CanNavigateBack => _main.CanNavigateBack;
    public bool IsDemoMode => _main.IsDemoMode;
    public string BackTargetTitle => _main.BackTargetTitle;
    public ICommand BackCommand => _main.BackCommand;

    public void NotifyNavigationChanged()
    {
        OnPropertyChanged(nameof(CanNavigateBack));
        OnPropertyChanged(nameof(IsDemoMode));
        OnPropertyChanged(nameof(BackTargetTitle));
        OnPropertyChanged(nameof(BackCommand));
    }

    private void ApplyArtworkMetrics(ItemTile tile)
    {
        if (tile.IsWideArtwork) tile.SetArtworkSize(_wideWidth, _wideHeight);
        else if (tile.IsSquareArtwork) tile.SetArtworkSize(_squareSize, _squareSize);
        else tile.SetArtworkSize(_posterWidth, _posterHeight);
    }
}
public sealed class LibraryLocationChangedEventArgs : EventArgs
{
    public LibraryLocationChangedEventArgs(LibraryNavState state, bool pushHistory)
    {
        State = state;
        PushHistory = pushHistory;
    }

    public LibraryNavState State { get; }
    public bool PushHistory { get; }
}

public sealed class LibraryCrumb
{
    public LibraryCrumb(string title, int pathIndex, bool isCurrent)
    {
        Title = title;
        PathIndex = pathIndex;
        IsCurrent = isCurrent;
    }

    public string Title { get; }
    public int PathIndex { get; }
    public bool IsCurrent { get; }
    public string Separator => PathIndex < 0 ? string.Empty : "›";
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
    private string _playbackSort = PlaybackOrdering.SequentialLabel;
    private int _playbackOrderSeed = Random.Shared.Next();
    private List<BaseItemDto>? _orderedCollection;
    private string? _orderedCollectionKey;
    private string? _libraryPrefsKey;
    private CancellationTokenSource? _loadCts;
    private int _loadGeneration;
    private bool _suppressCriteriaReload;
    private double _viewportWidth;
    private double _viewportHeight;
    private double _tileWidth = 256;
    private double _tileHeight = 144;
    private double _libraryDensity = 6;
    private int _columnCount = 1;
    private int _visibleRowCount = 1;
    private CancellationTokenSource? _artworkReloadCts;
    private int _loadedArtworkRequestWidth;
    private int _pendingArtworkRequestWidth;
    private double _scrollOffset;
    private readonly Dictionary<string, LibraryFolderCacheEntry> _folderCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan FolderCacheLifetime = TimeSpan.FromMinutes(3);

    private sealed class LibraryFolderCacheEntry
    {
        public List<ItemTile> Tiles { get; init; } = new();
        public int TotalItems { get; init; }
        public int PageIndex { get; init; }
        public double ScrollOffset { get; init; }
        public int RequestWidth { get; init; }
        public DateTime LoadedUtc { get; init; }
    }

    /// <summary>Raised whenever the Library page changes location (root, library, folder, page).</summary>
    public event EventHandler<LibraryLocationChangedEventArgs>? LocationChanged;

    /// <summary>Raised after items are published so the view can restore its scroll offset.</summary>
    public event EventHandler<double>? ScrollRestoreRequested;

    public LibraryViewModel(MainViewModel main)
    {
        _main = main;
        _isGrid = !main.Settings.Current.Display.ListViewByDefault;
        var preferredSort = main.Settings.Current.HomeScreen.DefaultSort;
        if (!string.IsNullOrWhiteSpace(preferredSort)) _sortBy = preferredSort;
        _pageSize = Math.Max(1, main.Settings.Current.Performance?.LibraryPageSize ?? 60);
        RefreshLibraryMetrics(notify: false);
        _main.Settings.SettingsSaved += OnSettingsSaved;
    }

    public ObservableCollection<ItemTile> Libraries { get; } = new();
    public ObservableCollection<ItemTile> Items { get; } = new();
    public ObservableCollection<LibraryCrumb> Breadcrumbs { get; } = new();

    public ItemTile? SelectedLibrary
    {
        get => _selectedLibrary;
        set
        {
            if (!Set(ref _selectedLibrary, value) || value is null) return;
            _ = OpenLibrary(value.Item, userInitiated: true);
        }
    }

    public string[] SortOptions => new[]
    {
        "SortName", "ProductionYear", "DateCreated", "CommunityRating",
        "RunTimeTicks", "DatePlayed", "ParentIndexNumber,IndexNumber"
    };
    public string[] SortOrders => new[] { "Ascending", "Descending" };
    public string[] FilterTypes => new[] { "All", "Movies", "Series", "Episodes", "Albums", "Songs", "Music Videos", "Box Sets", "Videos" };
    public string[] PlayedFilters => new[] { "All", "Unplayed", "Played", "Favorites" };

    /// <summary>Sort By options controlling the actual collection and playback queue order.</summary>
    public string[] PlaybackSortOptions => PlaybackOrdering.Options;

    /// <summary>
    /// Playback ordering for the current collection: Sequential (original
    /// Library/folder order), Random (seeded shuffle without repetitions) or
    /// Date Edited (most recently modified first). Applied to both the loaded
    /// collection and the ordered queue passed to Previous/Next.
    /// </summary>
    public string PlaybackSort
    {
        get => _playbackSort;
        set
        {
            var normalized = PlaybackOrdering.Normalize(value);
            if (!Set(ref _playbackSort, normalized)) return;
            if (PlaybackOrdering.Parse(normalized) == PlaybackSortMode.Random)
                _playbackOrderSeed = NewPlaybackOrderSeed();
            InvalidateOrderedCollection();
            PersistLibraryPreferences();
            TriggerCriteriaReload();
        }
    }

    public string SearchText { get => _searchText; set => Set(ref _searchText, value); }

    public string SortBy
    {
        get => _sortBy;
        set
        {
            if (!Set(ref _sortBy, value)) return;
            TriggerCriteriaReload();
        }
    }

    public string SortOrder
    {
        get => _sortOrder;
        set
        {
            if (!Set(ref _sortOrder, value)) return;
            TriggerCriteriaReload();
        }
    }

    public string Status { get => _status; set => Set(ref _status, value); }
    public string ErrorText
    {
        get => _errorText;
        set
        {
            if (!Set(ref _errorText, value)) return;
            OnPropertyChanged(nameof(HasError));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(EmptyMessage));
        }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(_errorText);
    public string Breadcrumb { get => _breadcrumb; set => Set(ref _breadcrumb, value); }

    public bool IsGrid
    {
        get => _isGrid;
        set
        {
            if (!Set(ref _isGrid, value)) return;
            var display = _main.Settings.Current.Display;
            var wantList = !value;
            if (display.ListViewByDefault != wantList)
            {
                var previous = display.ListViewByDefault;
                display.ListViewByDefault = wantList;
                var save = _main.Settings.Save();
                if (!save.Success)
                {
                    display.ListViewByDefault = previous;
                    _isGrid = previous;
                    _main.Logger.Warning("Settings", "Could not save library view mode: " + save.Error);
                    _main.ShowToast("Could not save the library view mode.");
                }
            }
            OnPropertyChanged(nameof(IsList));
            OnPropertyChanged(nameof(ViewModeLabel));
        }
    }
    public bool IsList => !_isGrid;
    public string ViewModeLabel => IsGrid ? "List view" : "Grid view";

    public bool IsLoading
    {
        get => _isLoading;
        set
        {
            if (!Set(ref _isLoading, value)) return;
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(EmptyMessage));
        }
    }
    public int PageIndex { get => _pageIndex; set => Set(ref _pageIndex, value); }
    public int PageSize { get => _pageSize; set => Set(ref _pageSize, value); }
    public int PageCount => Math.Max(1, (int)Math.Ceiling(_totalItems / (double)Math.Max(1, _pageSize)));
    public bool CanGoNext => PageIndex + 1 < PageCount;
    public bool CanGoPrev => PageIndex > 0;
    public bool CanGoBack => _path.Count > 1;
    public bool HasItems => Items.Count > 0;
    public bool IsEmpty => !IsLoading && !HasError && Items.Count == 0;
    public string EmptyMessage
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(SearchText)) return "No items match this search.";
            if (SelectedFilterType != "All" || SelectedPlayedFilter != "All" ||
                !string.IsNullOrWhiteSpace(GenreFilter) || !string.IsNullOrWhiteSpace(YearFilter))
                return "No items match the current filters.";
            return "This library is empty.";
        }
    }
    public double LibraryArtworkWidth => _tileWidth;
    public double LibraryArtworkHeight => _tileHeight;
    public double LibraryDensity => _libraryDensity;
    public int ColumnCount => _columnCount;
    public int VisibleRowCount => _visibleRowCount;
    public string LayoutSummary => $"{_columnCount} column{(_columnCount == 1 ? string.Empty : "s")} · {_visibleRowCount} row{(_visibleRowCount == 1 ? string.Empty : "s")} visible";

    public string SelectedFilterType
    {
        get => _selectedFilterType;
        set
        {
            if (!Set(ref _selectedFilterType, value)) return;
            TriggerCriteriaReload();
        }
    }

    public string SelectedPlayedFilter
    {
        get => _selectedPlayedFilter;
        set
        {
            if (!Set(ref _selectedPlayedFilter, value)) return;
            TriggerCriteriaReload();
        }
    }

    public string GenreFilter { get => _genreFilter; set => Set(ref _genreFilter, value); }
    public string YearFilter { get => _yearFilter; set => Set(ref _yearFilter, value); }

    public ICommand OpenLibraryCommand => new RelayCommand(obj =>
    {
        if (obj is ItemTile tile) _ = OpenLibraryOrContainerAsync(tile.Item);
    });
    public ICommand OpenItemCommand => new RelayCommand(obj => { if (obj is ItemTile tile) _ = OpenItemAsync(tile.Item); });
    public ICommand PlayCommand => new RelayCommand(async obj =>
    {
        if (obj is ItemTile tile && _main.Connection.Playback is not null)
        {
            await EnsurePlaybackCollectionLoadedAsync();
            var context = CurrentFolderContext();
            await _main.PlayItemAsync(tile.Item, false, PlayableVideoItems(), context);
        }
    });

    /// <summary>
    /// Ordered video items for Previous/Next. Uses the whole filtered collection
    /// in the selected Playback Sort order when available (so the queue matches
    /// the loaded collection rather than only the current page), falling back
    /// to the visible page before the collection has been fetched.
    /// </summary>
    public List<BaseItemDto> PlayableVideoItems()
    {
        var source = _orderedCollection is not null &&
                     string.Equals(_orderedCollectionKey, BuildOrderedCollectionKey(), StringComparison.Ordinal)
            ? _orderedCollection
            : Items.Select(t => t.Item).ToList();
        return PlaybackQueueNavigator.NormalizeVideoQueue(source);
    }

    private BaseItemDto? CurrentFolderContext() =>
        _currentFolder is { Id: not null } folder ? folder : null;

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
    public ICommand ApplyFiltersCommand => new RelayCommand(async _ =>
    {
        PageIndex = 0;
        PersistLibraryPreferences();
        await LoadItemsAsync();
    });
    public ICommand ClearFiltersCommand => new RelayCommand(async _ =>
    {
        _suppressCriteriaReload = true;
        try
        {
            SelectedFilterType = "All";
            SelectedPlayedFilter = "All";
            GenreFilter = string.Empty;
            YearFilter = string.Empty;
            SearchText = string.Empty;
            PageIndex = 0;
        }
        finally { _suppressCriteriaReload = false; }
        PersistLibraryPreferences();
        OnPropertyChanged(nameof(EmptyMessage));
        await LoadItemsAsync();
    });
    public ICommand RefreshCommand => new RelayCommand(async _ =>
    {
        _folderCache.Clear();
        InvalidateOrderedCollection();
        _playbackOrderSeed = NewPlaybackOrderSeed();
        CancelCurrentLoad();
        await RunExclusiveAsync(async () =>
        {
            if (!await EnsureViewsAsync(reloadViews: true)) return;
            if (_currentFolder is null) { await ShowRootCoreAsync(); return; }
            await LoadItemsCoreAsync(pushHistory: false);
        });
    });
    public ICommand HomeCommand => new RelayCommand(async _ => await GoHomeAsync());
    public ICommand NavigateBreadcrumbCommand => new RelayCommand(async obj =>
    {
        if (obj is not LibraryCrumb crumb) return;
        if (crumb.PathIndex < 0) { await GoHomeAsync(); return; }
        if (crumb.PathIndex >= _path.Count) return;
        if (crumb.PathIndex + 1 < _path.Count)
            _path.RemoveRange(crumb.PathIndex + 1, _path.Count - (crumb.PathIndex + 1));
        _currentFolder = _path[^1];
        PageIndex = 0;
        InvalidateOrderedCollection();
        UpdateBreadcrumbs();
        await RestoreCurrentOrLoadAsync(pushHistory: false);
    });
    public ICommand NextPageCommand => new RelayCommand(async _ =>
    {
        if (!CanGoNext) return;
        SaveCurrentCache();
        PageIndex++;
        await LoadItemsAsync(pushHistory: false);
    });
    public ICommand PrevPageCommand => new RelayCommand(async _ =>
    {
        if (!CanGoPrev) return;
        SaveCurrentCache();
        PageIndex--;
        await LoadItemsAsync(pushHistory: false);
    });
    public ICommand BackCommand => new RelayCommand(_ => _ = _main.GoBackAsync());
    public ICommand ToggleViewCommand => new RelayCommand(_ => IsGrid = !IsGrid);

    /// <summary>True when Back can pop a folder or return to the previous page.</summary>
    public bool CanNavigateBack => _main.CanNavigateBack;
    public string BackTargetTitle => _main.BackTargetTitle;
    public void NotifyNavigationChanged()
    {
        OnPropertyChanged(nameof(CanNavigateBack));
        OnPropertyChanged(nameof(BackTargetTitle));
    }

    /// <summary>Pops one internal folder level (used by the global Back system).</summary>
    public Task GoBackAsync() => RunExclusiveAsync(async () =>
    {
        if (_path.Count <= 1) return;
        SaveCurrentCache();
        _path.RemoveAt(_path.Count - 1);
        _currentFolder = _path[^1];
        PageIndex = 0;
        InvalidateOrderedCollection();
        UpdateBreadcrumbs();
        await RestoreCurrentOrLoadAsync(pushHistory: false);
    });

    /// <summary>Snapshot of the current library location for the global history.</summary>
    public LibraryNavState CaptureNavState() => new()
    {
        Path = _path.ToList(),
        PageIndex = PageIndex,
        ScrollOffset = _scrollOffset
    };

    /// <summary>Called by the Library view as its scroll position changes.</summary>
    public void UpdateScrollOffset(double offset) => _scrollOffset = Math.Max(0, offset);

    /// <summary>Restores a library location captured by the global history.</summary>
    public Task RestoreLocationAsync(LibraryNavState? state) => RunExclusiveAsync(async () =>
    {
        if (!await EnsureViewsAsync()) return;
        CancelCurrentLoad();
        SaveCurrentCache();
        _path.Clear();
        if (state?.Path is { Count: > 0 } path) _path.AddRange(path);
        _currentFolder = _path.Count > 0 ? _path[^1] : null;
        var root = _path.Count > 0 ? _path[0] : null;
        _selectedLibrary = root is null ? null : Libraries.FirstOrDefault(t =>
            string.Equals(t.Item.Id, root.Id, StringComparison.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(SelectedLibrary));
        PageIndex = state?.PageIndex ?? 0;
        _scrollOffset = state?.ScrollOffset ?? 0;
        UpdateBreadcrumbs();
        OnPropertyChanged(nameof(EmptyMessage));
        if (_path.Count == 0)
        {
            await ShowRootCoreAsync();
            return;
        }
        await RestoreCurrentOrLoadAsync(pushHistory: false);
    });

    private string CurrentCriteriaKey() =>
        string.Join("|", SearchText.Trim(), SelectedFilterType, SelectedPlayedFilter,
            GenreFilter.Trim(), YearFilter.Trim(), SortBy, SortOrder, _playbackSort,
            PlaybackOrdering.Parse(_playbackSort) == PlaybackSortMode.Random ? _playbackOrderSeed : 0);

    private string CacheKeyFor(IReadOnlyList<BaseItemDto> path, int pageIndex) =>
        string.Join("/", path.Select(p => p.Id ?? string.Empty)) + "#" + pageIndex + "#" +
        CurrentCriteriaKey();

    private void SaveCurrentCache()
    {
        if (_currentFolder is null || Items.Count == 0) return;
        var key = CacheKeyFor(_path, PageIndex);
        _folderCache[key] = new LibraryFolderCacheEntry
        {
            Tiles = Items.ToList(),
            TotalItems = _totalItems,
            PageIndex = PageIndex,
            ScrollOffset = _scrollOffset,
            RequestWidth = _loadedArtworkRequestWidth,
            LoadedUtc = DateTime.UtcNow
        };
    }

    private bool TryRestoreFromCache(int pageIndex)
    {
        var key = CacheKeyFor(_path, pageIndex);
        if (!_folderCache.TryGetValue(key, out var entry)) return false;
        if (DateTime.UtcNow - entry.LoadedUtc > FolderCacheLifetime) return false;
        CancelCurrentLoad();
        CancelArtworkReload();
        _totalItems = entry.TotalItems;
        Items.Clear();
        foreach (var tile in entry.Tiles)
        {
            ApplyLibraryMetrics(tile);
            Items.Add(tile);
        }
        _loadedArtworkRequestWidth = entry.RequestWidth;
        _scrollOffset = entry.ScrollOffset;
        Status = _totalItems == 0
            ? "No items to show."
            : $"{_totalItems} item(s) · page {PageIndex + 1}/{PageCount}";
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyMessage));
        OnPropertyChanged(nameof(PageCount));
        RaiseNavigation();
        ScrollRestoreRequested?.Invoke(this, entry.ScrollOffset);
        return true;
    }

    private async Task RestoreCurrentOrLoadAsync(bool pushHistory)
    {
        if (_currentFolder is null) return;
        if (TryRestoreFromCache(PageIndex))
        {
            RaiseLocationChanged(pushHistory);
            return;
        }
        _scrollOffset = 0;
        await LoadItemsCoreAsync(pushHistory: pushHistory);
    }

    private void RaiseLocationChanged(bool pushHistory)
    {
        LocationChanged?.Invoke(this, new LibraryLocationChangedEventArgs(CaptureNavState(), pushHistory));
    }

    private void TriggerCriteriaReload()
    {
        if (_suppressCriteriaReload || _currentFolder is null) return;
        if (PlaybackOrdering.Parse(_playbackSort) == PlaybackSortMode.Random)
            _playbackOrderSeed = NewPlaybackOrderSeed();
        InvalidateOrderedCollection();
        PersistLibraryPreferences();
        SaveCurrentCache();
        PageIndex = 0;
        OnPropertyChanged(nameof(EmptyMessage));
        _ = LoadItemsAsync();
    }

    // ---------------------------------------------- library preferences / ordering

    private static int NewPlaybackOrderSeed() => Random.Shared.Next(1, int.MaxValue);

    private void InvalidateOrderedCollection()
    {
        _orderedCollection = null;
        _orderedCollectionKey = null;
    }

    private string BuildOrderedCollectionKey() =>
        string.Join("/", _path.Select(p => p.Id ?? string.Empty)) + "#" + CurrentCriteriaKey();

    private void LoadLibraryPreferences()
    {
        var prefs = _main.Settings.GetLibraryPreferences(_main.Connection.Profile,
            _main.Connection.ServerId, _main.Connection.User?.Id);
        _suppressCriteriaReload = true;
        try
        {
            _sortBy = SortOptions.Contains(prefs.SortBy) ? prefs.SortBy : "DateCreated";
            _sortOrder = SortOrders.Contains(prefs.SortOrder) ? prefs.SortOrder : "Ascending";
            _selectedFilterType = FilterTypes.Contains(prefs.FilterType) ? prefs.FilterType : "All";
            _selectedPlayedFilter = PlayedFilters.Contains(prefs.PlayedFilter) ? prefs.PlayedFilter : "All";
            _genreFilter = prefs.Genre ?? string.Empty;
            _yearFilter = prefs.Year ?? string.Empty;
            _playbackSort = PlaybackOrdering.Normalize(prefs.PlaybackSort);
            _playbackOrderSeed = NewPlaybackOrderSeed();
        }
        finally { _suppressCriteriaReload = false; }
        InvalidateOrderedCollection();
        OnPropertyChanged(nameof(SortBy));
        OnPropertyChanged(nameof(SortOrder));
        OnPropertyChanged(nameof(SelectedFilterType));
        OnPropertyChanged(nameof(SelectedPlayedFilter));
        OnPropertyChanged(nameof(GenreFilter));
        OnPropertyChanged(nameof(YearFilter));
        OnPropertyChanged(nameof(PlaybackSort));
    }

    private void PersistLibraryPreferences()
    {
        try
        {
            var prefs = _main.Settings.GetLibraryPreferences(_main.Connection.Profile,
                _main.Connection.ServerId, _main.Connection.User?.Id);
            prefs.FilterType = _selectedFilterType;
            prefs.PlayedFilter = _selectedPlayedFilter;
            prefs.Genre = _genreFilter ?? string.Empty;
            prefs.Year = _yearFilter ?? string.Empty;
            prefs.SortBy = _sortBy;
            prefs.SortOrder = _sortOrder;
            prefs.PlaybackSort = _playbackSort;
            var save = _main.Settings.Save();
            if (!save.Success)
                _main.Logger.Warning("Library", "Could not save library preferences: " + save.Error);
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Library", "Could not save library preferences: " + ex.Message);
        }
    }

    private Task GoHomeAsync() => ShowRootAsync();

    public async Task LoadAsync()
    {
        CancelCurrentLoad();
        await RunExclusiveAsync(async () =>
        {
            if (!await EnsureViewsAsync()) return;
            if (_currentFolder is null) { await ShowRootCoreAsync(); return; }
            await LoadItemsCoreAsync(pushHistory: false);
        });
    }

    public Task OpenLibraryOrContainerAsync(BaseItemDto item)
    {
        if (IsLibraryRoot(item) || Libraries.Any(t =>
                string.Equals(t.Item.Id, item.Id, StringComparison.OrdinalIgnoreCase)))
            return OpenLibrary(item, userInitiated: true);
        return OpenContainerAsync(item, userInitiated: true);
    }

    /// <summary>
    /// Shows the Libraries root (one artwork tile per Emby library) without
    /// fetching any whole-library item list. Used by the Home "My Libraries"
    /// heading and the Library breadcrumb root.
    /// </summary>
    public Task ShowRootAsync() => RunExclusiveAsync(ShowRootCoreAsync);

    private async Task ShowRootCoreAsync()
    {
        CancelCurrentLoad();
        var api = _main.Connection.Api;
        if (api is null) { ErrorText = "Not connected to a server."; return; }
        if (!await EnsureViewsAsync(autoOpenFirst: false)) return;
        SaveCurrentCache();

        _path.Clear();
        _currentFolder = null;
        PageIndex = 0;
        _scrollOffset = 0;
        _selectedLibrary = null;
        InvalidateOrderedCollection();
        OnPropertyChanged(nameof(SelectedLibrary));
        // Filter preferences (media type, played, genre, year, sort and the
        // playback Sort By mode) persist across navigation; only the transient
        // search text is cleared when returning to the library root.
        _suppressCriteriaReload = true;
        try
        {
            SearchText = string.Empty;
        }
        finally { _suppressCriteriaReload = false; }
        UpdateBreadcrumbs();
        OnPropertyChanged(nameof(EmptyMessage));

        CancelArtworkReload();
        var cache = ImageCacheFactory.Create(api, _main);
        var requestWidth = ComputeArtworkRequestWidth(_tileWidth);
        Items.Clear();
        foreach (var library in Libraries)
        {
            var tile = new ItemTile(library.Item);
            ApplyLibraryMetrics(tile);
            Items.Add(tile);
            _ = tile.LoadLibraryImageAsync(cache, requestWidth);
        }
        _loadedArtworkRequestWidth = requestWidth;
        _totalItems = Items.Count;
        ErrorText = string.Empty;
        IsLoading = false;
        Status = _totalItems == 0
            ? "No libraries are available."
            : $"{_totalItems} librar{(_totalItems == 1 ? "y" : "ies")}";
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyMessage));
        OnPropertyChanged(nameof(PageCount));
        RaiseNavigation();
        ScrollRestoreRequested?.Invoke(this, 0);
        RaiseLocationChanged(pushHistory: false);
    }

    private async Task RunExclusiveAsync(Func<Task> action)
    {
        await _gate.WaitAsync();
        try { await action(); }
        finally { _gate.Release(); }
    }

    private void CancelCurrentLoad()
    {
        try { _loadCts?.Cancel(); } catch { /* already disposed */ }
    }

    private async Task<bool> EnsureViewsAsync(bool autoOpenFirst = false, bool reloadViews = false)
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
        var identityChanged = _viewsKey != key;
        if (identityChanged)
        {
            _viewsKey = key;
            _viewsLoaded = false;
            _folderCache.Clear();
            _path.Clear();
            _currentFolder = null;
            Items.Clear();
            Breadcrumbs.Clear();
            InvalidateOrderedCollection();
        }
        if (!string.Equals(_libraryPrefsKey, key, StringComparison.OrdinalIgnoreCase))
        {
            _libraryPrefsKey = key;
            LoadLibraryPreferences();
        }
        if (_viewsLoaded && !reloadViews) return true;

        try
        {
            var views = await api.GetUserViewsAsync();
            Libraries.Clear();
            foreach (var view in views?.Items ?? new List<BaseItemDto>())
                Libraries.Add(new ItemTile(view));
            _viewsLoaded = true;
            if (autoOpenFirst && _path.Count == 0 && Libraries.Count > 0)
            {
                _selectedLibrary = Libraries[0];
                OnPropertyChanged(nameof(SelectedLibrary));
                _currentFolder = Libraries[0].Item;
                _path.Add(Libraries[0].Item);
                UpdateBreadcrumbs();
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

    public Task OpenLibrary(BaseItemDto library, bool userInitiated = false) =>
        OpenContainerAsync(library, userInitiated);

    /// <summary>
    /// Open a folder/series/season/box set on the Library page using the same
    /// context and breadcrumb path as Library navigation. A user-initiated
    /// switch to another library root records a new history entry so Back
    /// returns to the previous library; nested folders use the internal path.
    /// </summary>
    public Task OpenContainerAsync(BaseItemDto item, bool userInitiated = false) => RunExclusiveAsync(async () =>
    {
        if (!await EnsureViewsAsync()) return;
        SaveCurrentCache();
        var previousPath = _path.ToList();
        var wasAtRoot = previousPath.Count == 0;
        var previousLibraryId = previousPath.Count > 0 ? previousPath[0].Id : null;
        var targetIsLibrary = IsLibraryRoot(item) || Libraries.Any(t =>
            string.Equals(t.Item.Id, item.Id, StringComparison.OrdinalIgnoreCase));
        var pushHistory = userInitiated && targetIsLibrary &&
                          (wasAtRoot || !string.Equals(previousLibraryId, item.Id, StringComparison.OrdinalIgnoreCase));
        _path.Clear();
        if (targetIsLibrary)
        {
            var known = Libraries.FirstOrDefault(t =>
                string.Equals(t.Item.Id, item.Id, StringComparison.OrdinalIgnoreCase))?.Item ?? item;
            _path.Add(known);
            _currentFolder = known;
            _selectedLibrary = Libraries.FirstOrDefault(t =>
                string.Equals(t.Item.Id, item.Id, StringComparison.OrdinalIgnoreCase));
            OnPropertyChanged(nameof(SelectedLibrary));
        }
        else if (userInitiated && previousPath.Count > 0 &&
                 !previousPath.Any(p => string.Equals(p.Id, item.Id, StringComparison.OrdinalIgnoreCase)))
        {
            // Entering a child of the currently displayed folder/series/collection:
            // keep the full breadcrumb chain so Back walks up one level at a time.
            _path.AddRange(previousPath);
            _path.Add(item);
            _currentFolder = item;
            _selectedLibrary = Libraries.FirstOrDefault(t =>
                string.Equals(t.Item.Id, previousPath[0].Id, StringComparison.OrdinalIgnoreCase));
            OnPropertyChanged(nameof(SelectedLibrary));
        }
        else
        {
            // Opening from another page (Home/Search/context menu): reconstruct a
            // breadcrumb path rooted at the real library so Back can leave the folder.
            var library = ResolveLibraryForContainer(item);
            if (library is not null) _path.Add(library);
            _path.Add(item);
            _currentFolder = item;
            _selectedLibrary = library is null ? null : Libraries.FirstOrDefault(t =>
                string.Equals(t.Item.Id, library.Id, StringComparison.OrdinalIgnoreCase));
            OnPropertyChanged(nameof(SelectedLibrary));
        }
        PageIndex = 0;
        _scrollOffset = 0;
        InvalidateOrderedCollection();
        // Keep the applied filter and Sort By preferences across folder /
        // library navigation; only transient search text is cleared.
        _suppressCriteriaReload = true;
        try
        {
            SearchText = string.Empty;
        }
        finally { _suppressCriteriaReload = false; }
        UpdateBreadcrumbs();
        OnPropertyChanged(nameof(EmptyMessage));
        await RestoreCurrentOrLoadAsync(pushHistory: pushHistory);
    });

    private async Task OpenItemAsync(BaseItemDto item)
    {
        if (!IsNavigableContainer(item))
        {
            if (_main.Connection.Playback is not null)
            {
                await EnsurePlaybackCollectionLoadedAsync();
                var context = CurrentFolderContext();
                await _main.PlayItemAsync(item, false, PlayableVideoItems(), context);
            }
            return;
        }
        await OpenContainerAsync(item, userInitiated: true);
    }

    private static bool IsNavigableContainer(BaseItemDto item) =>
        item.IsFolder == true || item.Type is "Series" or "Season" or "MusicArtist"
            or "MusicAlbum" or "BoxSet" or "Playlist" or "CollectionFolder" or "Folder" or "UserView";

    /// <summary>Folder currently displayed by the Library page (used as playback context).</summary>
    public BaseItemDto? CurrentFolder => _currentFolder;

    /// <summary>
    /// Resolve the Emby library root that owns a collection/folder. ParentId is
    /// preferred; otherwise the collection/media family selects the real view.
    /// </summary>
    private BaseItemDto? ResolveLibraryForContainer(BaseItemDto item)
    {
        if (!string.IsNullOrWhiteSpace(item.ParentId))
        {
            var byParent = Libraries.FirstOrDefault(t =>
                string.Equals(t.Item.Id, item.ParentId, StringComparison.OrdinalIgnoreCase));
            if (byParent is not null) return byParent.Item;
        }

        var family = (item.CollectionType ?? string.Empty).Trim().ToLowerInvariant();
        if (family.Length == 0)
        {
            family = (item.Type ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "movie" => "movies",
                "series" or "season" or "episode" => "tvshows",
                "audio" or "musicalbum" or "musicartist" => "music",
                "musicvideo" => "musicvideos",
                "boxset" => "boxsets",
                "book" => "books",
                "photo" => "photos",
                "playlist" => "playlists",
                "homevideo" or "video" => "homevideos",
                _ => string.Empty
            };
        }
        if (family.Length > 0)
        {
            var byFamily = Libraries.FirstOrDefault(t =>
            {
                var type = (t.Item.CollectionType ?? string.Empty).Trim().ToLowerInvariant();
                return string.Equals(type, family, StringComparison.OrdinalIgnoreCase) ||
                       (family == "movies" && type == "movie") ||
                       (family == "tvshows" && type is "tv" or "series") ||
                       (family == "music" && type == "audio") ||
                       (family == "boxsets" && type is "boxset" or "collection");
            });
            if (byFamily is not null) return byFamily.Item;
        }
        return null;
    }

    private void UpdateBreadcrumbs()
    {
        Breadcrumbs.Clear();
        Breadcrumbs.Add(new LibraryCrumb("Libraries", -1, _path.Count == 0));
        for (var i = 0; i < _path.Count; i++)
        {
            var title = string.IsNullOrWhiteSpace(_path[i].Name) ? "Library" : _path[i].Name!;
            Breadcrumbs.Add(new LibraryCrumb(title, i, i == _path.Count - 1));
        }
        Breadcrumb = _path.Count == 0
            ? "Libraries"
            : string.Join("  ›  ", _path.Select(p => string.IsNullOrWhiteSpace(p.Name) ? "Library" : p.Name));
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

    private static string? DefaultChildType(BaseItemDto folder)
    {
        var type = folder.Type ?? string.Empty;
        if (string.Equals(type, "Series", StringComparison.OrdinalIgnoreCase)) return "Season";
        if (string.Equals(type, "Season", StringComparison.OrdinalIgnoreCase)) return "Episode";
        if (string.Equals(type, "MusicArtist", StringComparison.OrdinalIgnoreCase)) return "MusicAlbum";
        if (string.Equals(type, "MusicAlbum", StringComparison.OrdinalIgnoreCase)) return "Audio";
        if (string.IsNullOrWhiteSpace(folder.CollectionType)) return null;
        return folder.CollectionType.ToLowerInvariant() switch
        {
            "movies" => "Movie",
            "tvshows" => "Series",
            "music" => "MusicArtist",
            "musicvideos" => "MusicVideo",
            "homevideos" => "Video",
            "boxsets" => "BoxSet",
            "books" => "Book",
            "photos" => "Photo",
            _ => null
        };
    }

    private static bool IsLibraryRoot(BaseItemDto folder) =>
        !string.IsNullOrWhiteSpace(folder.CollectionType) &&
        folder.Type is "CollectionFolder" or "UserView";

    public Task LoadItemsAsync(bool pushHistory = false)
    {
        CancelCurrentLoad();
        _scrollOffset = 0;
        return RunExclusiveAsync(() => LoadItemsCoreAsync(pushHistory));
    }

    /// <summary>Builds the Emby query for the current folder and filter criteria.</summary>
    private ItemQuery? CreateItemsQuery(int startIndex, int limit)
    {
        if (_currentFolder is null) return null;
        var searching = !string.IsNullOrWhiteSpace(SearchText);
        var filtered = SelectedFilterType != "All" || SelectedPlayedFilter != "All"
                       || !string.IsNullOrWhiteSpace(GenreFilter) || !string.IsNullOrWhiteSpace(YearFilter);
        var includeType = MapFilterType(SelectedFilterType) ?? DefaultChildType(_currentFolder);
        var recursive = searching || filtered || (IsLibraryRoot(_currentFolder) && includeType is not null);
        return new ItemQuery
        {
            ParentId = _currentFolder.Id,
            StartIndex = startIndex,
            Limit = limit,
            SortBy = SortBy,
            SortOrder = SortOrder,
            SearchTerm = searching ? SearchText.Trim() : null,
            IncludeItemTypes = includeType,
            IsPlayed = SelectedPlayedFilter == "Played" ? true
                : SelectedPlayedFilter == "Unplayed" ? false : null,
            IsFavorite = SelectedPlayedFilter == "Favorites" ? true : null,
            Genres = string.IsNullOrWhiteSpace(GenreFilter) ? null : GenreFilter.Trim(),
            Years = string.IsNullOrWhiteSpace(YearFilter) ? null : YearFilter.Trim(),
            Recursive = recursive
        };
    }

    /// <summary>
    /// Fetch every item matching the current collection criteria using paged
    /// Emby queries. Used for Random / Date Edited ordering and for building the
    /// full ordered queue passed to the player.
    /// </summary>
    private async Task<List<BaseItemDto>> FetchAllFilteredItemsAsync(EmbyApiClient api, CancellationToken ct)
    {
        var all = new List<BaseItemDto>();
        const int chunk = 500;
        for (var start = 0; start < 100_000; start += chunk)
        {
            ct.ThrowIfCancellationRequested();
            var query = CreateItemsQuery(start, chunk);
            if (query is null) break;
            var result = await api.GetItemsAsync(query, ct);
            ct.ThrowIfCancellationRequested();
            var items = result?.Items ?? new List<BaseItemDto>();
            if (items.Count == 0) break;
            all.AddRange(items);
            var total = result?.TotalRecordCount ?? all.Count;
            if (all.Count >= total) break;
        }
        return all;
    }

    /// <summary>
    /// Prepare the full ordered collection for the current filters and Sort By
    /// mode before launching playback. When the mode is Sequential the Emby
    /// server order is preserved; Random and Date Edited apply the same pure
    /// ordering used by the Library view.
    /// </summary>
    public async Task EnsurePlaybackCollectionLoadedAsync()
    {
        var api = _main.Connection.Api;
        if (api is null || _currentFolder is null)
        {
            InvalidateOrderedCollection();
            return;
        }
        var key = BuildOrderedCollectionKey();
        if (_orderedCollection is not null &&
            string.Equals(_orderedCollectionKey, key, StringComparison.Ordinal))
            return;
        try
        {
            var all = await FetchAllFilteredItemsAsync(api, CancellationToken.None);
            var ordered = PlaybackOrdering.Order(all, PlaybackOrdering.Parse(_playbackSort), _playbackOrderSeed);
            if (!string.Equals(BuildOrderedCollectionKey(), key, StringComparison.Ordinal)) return;
            _orderedCollection = ordered;
            _orderedCollectionKey = key;
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Library", "Could not build the playback queue: " + ex.Message);
        }
    }

    private async Task LoadItemsCoreAsync(bool pushHistory = false)
    {
        var api = _main.Connection.Api;
        if (api is null || _currentFolder is null) return;
        CancelArtworkReload();

        var generation = ++_loadGeneration;
        var cts = new CancellationTokenSource();
        var previous = _loadCts;
        _loadCts = cts;
        try { previous?.Dispose(); } catch { /* already disposed */ }
        var ct = cts.Token;

        IsLoading = true;
        Status = "Loading…";
        ErrorText = string.Empty;
        try
        {
            var query = CreateItemsQuery(PageIndex * PageSize, PageSize);
            if (query is null) return;
            var sortMode = PlaybackOrdering.Parse(_playbackSort);
            List<BaseItemDto> pageItems;
            if (sortMode == PlaybackSortMode.Sequential)
            {
                var result = await api.GetItemsAsync(query, ct);
                ct.ThrowIfCancellationRequested();
                pageItems = result?.Items ?? new List<BaseItemDto>();
                _totalItems = result?.TotalRecordCount ?? pageItems.Count;
                InvalidateOrderedCollection();
            }
            else
            {
                // Random and Date Edited need the whole filtered collection so
                // paging and the playback queue share the same real ordering.
                var all = await FetchAllFilteredItemsAsync(api, ct);
                ct.ThrowIfCancellationRequested();
                var ordered = PlaybackOrdering.Order(all, sortMode, _playbackOrderSeed);
                _orderedCollection = ordered;
                _orderedCollectionKey = BuildOrderedCollectionKey();
                _totalItems = ordered.Count;
                pageItems = ordered.Skip(PageIndex * PageSize).Take(PageSize).ToList();
            }

            var cache = ImageCacheFactory.Create(api, _main);
            var requestWidth = ComputeArtworkRequestWidth(_tileWidth);
            var newTiles = new List<ItemTile>();
            foreach (var item in pageItems)
            {
                var tile = new ItemTile(item);
                ApplyLibraryMetrics(tile);
                newTiles.Add(tile);
            }

            if (generation != _loadGeneration) return;
            CancelArtworkReload();
            Items.Clear();
            foreach (var tile in newTiles)
            {
                Items.Add(tile);
                _ = tile.LoadLibraryImageAsync(cache, requestWidth, ct);
            }
            _loadedArtworkRequestWidth = requestWidth;

            UpdateBreadcrumbs();
            Status = _totalItems == 0
                ? "No items to show."
                : $"{_totalItems} item(s) · page {PageIndex + 1}/{PageCount}";
            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(EmptyMessage));
            OnPropertyChanged(nameof(PageCount));
            RaiseNavigation();
            SaveCurrentCache();
            ScrollRestoreRequested?.Invoke(this, _scrollOffset);
            RaiseLocationChanged(pushHistory);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // A newer navigation/load or criteria change superseded this request.
        }
        catch (Exception ex)
        {
            if (generation == _loadGeneration)
            {
                ErrorText = "Could not load items: " + ex.Message;
                Status = ErrorText;
                _main.Logger.Warning("Library", ErrorText);
            }
        }
        finally
        {
            if (generation == _loadGeneration) IsLoading = false;
        }
    }

    private void RaiseNavigation()
    {
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(CanGoPrev));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanNavigateBack));
        OnPropertyChanged(nameof(BackTargetTitle));
    }

    // ---------------------------------------------- library artwork metrics

    private void OnSettingsSaved(object? sender, EventArgs e)
    {
        void Apply()
        {
            RefreshLibraryMetrics();
            var wantGrid = !_main.Settings.Current.Display.ListViewByDefault;
            if (_isGrid != wantGrid)
            {
                _isGrid = wantGrid;
                OnPropertyChanged(nameof(IsGrid));
                OnPropertyChanged(nameof(IsList));
                OnPropertyChanged(nameof(ViewModeLabel));
            }
        }
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Apply();
        else dispatcher.BeginInvoke(Apply);
    }

    /// <summary>
    /// Called by the Library view whenever its scroll viewport changes size
    /// (sidebar collapse/expand, window size, mini-player visibility).
    /// </summary>
    public void UpdateViewport(double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height)) return;
        width = Math.Max(0, width);
        height = Math.Max(0, height);
        if (Math.Abs(width - _viewportWidth) < 0.5 && Math.Abs(height - _viewportHeight) < 0.5) return;
        _viewportWidth = width;
        _viewportHeight = height;
        RefreshLibraryMetrics();
    }

    /// <summary>Recompute grid columns and 16:9 tile dimensions from viewport + density.</summary>
    public void RefreshLibraryMetrics(bool notify = true)
    {
        var density = _main.Settings.Current.Display.ResolveLibraryDensity();
        var metrics = LibraryLayoutMetrics.Calculate(_viewportWidth, _viewportHeight, density);
        var changed = Math.Abs(metrics.TileWidth - _tileWidth) >= 0.01 ||
                      Math.Abs(metrics.TileHeight - _tileHeight) >= 0.01 ||
                      metrics.Columns != _columnCount ||
                      metrics.VisibleRows != _visibleRowCount ||
                      Math.Abs(density - _libraryDensity) >= 0.01;

        _libraryDensity = density;
        _columnCount = metrics.Columns;
        _visibleRowCount = metrics.VisibleRows;
        _tileWidth = metrics.TileWidth;
        _tileHeight = metrics.TileHeight;

        foreach (var tile in Items) ApplyLibraryMetrics(tile);

        if (notify && changed)
        {
            OnPropertyChanged(nameof(LibraryArtworkWidth));
            OnPropertyChanged(nameof(LibraryArtworkHeight));
            OnPropertyChanged(nameof(LibraryDensity));
            OnPropertyChanged(nameof(ColumnCount));
            OnPropertyChanged(nameof(VisibleRowCount));
            OnPropertyChanged(nameof(LayoutSummary));
            EnsureArtworkResolutionForMetrics();
        }
    }

    private static int ComputeArtworkRequestWidth(double tileWidth) =>
        Math.Clamp((int)Math.Round(tileWidth * 1.5), 384, 1920);

    /// <summary>
    /// When the density slider or sidebar makes tiles larger, existing lower
    /// resolution artwork would look soft. Reload current items at the new
    /// request width after a short debounce so dragging stays smooth.
    /// </summary>
    private void EnsureArtworkResolutionForMetrics()
    {
        if (_main.Connection.Api is null || Items.Count == 0) return;
        var desired = ComputeArtworkRequestWidth(_tileWidth);
        if (desired <= _loadedArtworkRequestWidth + 24)
        {
            if (desired <= _loadedArtworkRequestWidth) CancelArtworkReload();
            return;
        }
        if (_pendingArtworkRequestWidth >= desired && _artworkReloadCts is not null) return;
        ScheduleArtworkReload(desired);
    }

    private void ScheduleArtworkReload(int requestWidth)
    {
        CancelArtworkReload();
        var cts = new CancellationTokenSource();
        _artworkReloadCts = cts;
        _pendingArtworkRequestWidth = requestWidth;
        _ = DelayThenReloadArtworkAsync(requestWidth, cts);
    }

    private async Task DelayThenReloadArtworkAsync(int requestWidth, CancellationTokenSource cts)
    {
        CancellationToken token;
        try { token = cts.Token; }
        catch (ObjectDisposedException) { return; }
        try
        {
            await Task.Delay(300, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null) return;
        try
        {
            await dispatcher.InvokeAsync(() => ReloadArtworkOnUiAsync(requestWidth, token, cts));
        }
        catch (OperationCanceledException) { /* slider moved again or page changed */ }
        catch (Exception ex)
        {
            _main.Logger.Warning("Library", $"Could not refresh artwork for the new density: {ex.Message}");
        }
    }

    private async Task ReloadArtworkOnUiAsync(int requestWidth, CancellationToken token, CancellationTokenSource cts)
    {
        if (token.IsCancellationRequested) return;
        var api = _main.Connection.Api;
        if (api is null) return;
        var cache = ImageCacheFactory.Create(api, _main);
        var generation = _loadGeneration;
        var snapshot = Items.ToList();
        try
        {
            await Task.WhenAll(snapshot.Select(tile => tile.LoadLibraryImageAsync(cache, requestWidth, token)));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (generation == _loadGeneration && !token.IsCancellationRequested)
            _loadedArtworkRequestWidth = requestWidth;
        if (ReferenceEquals(_artworkReloadCts, cts))
        {
            _artworkReloadCts = null;
            _pendingArtworkRequestWidth = 0;
            cts.Dispose();
        }
    }

    private void CancelArtworkReload()
    {
        var cts = _artworkReloadCts;
        _artworkReloadCts = null;
        _pendingArtworkRequestWidth = 0;
        if (cts is null) return;
        try { cts.Cancel(); } catch { /* already disposed */ }
        try { cts.Dispose(); } catch { /* best effort */ }
    }

    private void ApplyLibraryMetrics(ItemTile tile) => tile.SetArtworkSize(_tileWidth, _tileHeight);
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

    public ICommand PlayCommand => new RelayCommand(async obj =>
    {
        if (obj is ItemTile tile) await PlayChildAsync(tile, transcode: false);
        else await PlayAsync(transcode: false);
    });
    public ICommand PlayTranscodeCommand => new RelayCommand(async obj =>
    {
        if (obj is ItemTile tile) await PlayChildAsync(tile, transcode: true);
        else await PlayAsync(transcode: true);
    });
    public ICommand OpenItemCommand => OpenChildCommand;
    public ICommand OpenChildCommand => new RelayCommand(async obj =>
    {
        if (obj is not ItemTile tile) return;
        if (tile.IsFolder || tile.IsContainer) Load(tile.Item);
        else await PlayChildAsync(tile, transcode: false);
    });

    private async Task PlayChildAsync(ItemTile tile, bool transcode)
    {
        var queue = PlaybackQueueNavigator.NormalizeVideoQueue(
            Children.Where(c => c.IsPlayable).Select(c => c.Item), Item);
        if (queue.Count == 0 || !queue.Any(i =>
                string.Equals(i.Id, tile.Item.Id, StringComparison.OrdinalIgnoreCase)))
            queue.Add(tile.Item);
        await _main.PlayItemAsync(tile.Item, transcode, queue, Item);
    }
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
        await _main.PlayItemAsync(item, transcode);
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
        return string.Join(" · ", lines);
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

    /// <summary>Clears account-scoped search state (used when switching servers/users).</summary>
    public void Reset()
    {
        Term = string.Empty;
        Results.Clear();
        Status = "Search the connected Emby server for movies, shows, episodes, music and people.";
        ErrorText = string.Empty;
        OnPropertyChanged(nameof(HasResults));
    }

    public ICommand SearchCommand => new RelayCommand(async _ => await SearchAsync());
    public ICommand ClearCommand => new RelayCommand(_ =>
    {
        Term = string.Empty;
        Results.Clear();
        Status = "Search the connected Emby server for movies, shows, episodes, music and people.";
        ErrorText = string.Empty;
        OnPropertyChanged(nameof(HasResults));
    });
    // Details is hidden from normal navigation; kept in the codebase for later use.
    public ICommand OpenDetailsCommand => new RelayCommand(async obj =>
    {
        if (obj is ItemTile tile) await OpenDetailsAsync(tile.Item);
    });

    private async Task OpenDetailsAsync(BaseItemDto item)
    {
        if (item is null) return;
        if (item.Type is "Series" or "Season" or "MusicAlbum" or "BoxSet" or "Playlist")
        {
            await _main.OpenLibraryContainerAsync(item);
            return;
        }
        _main.ShowDetails(item);
    }

    public ICommand OpenItemCommand => new RelayCommand(async obj =>
    {
        if (obj is not ItemTile tile) return;
        if (tile.IsPlayable)
        {
            var queue = Results.Where(t => t.IsPlayable).Select(t => t.Item).ToList();
            await _main.PlayItemAsync(tile.Item, false, queue);
        }
        else if (tile.IsContainer)
        {
            await _main.OpenLibraryContainerAsync(tile.Item);
        }
        else
        {
            await OpenDetailsAsync(tile.Item);
        }
    });
    public ICommand PlayCommand => new RelayCommand(async obj =>
    {
        if (obj is ItemTile tile && _main.Connection.Playback is not null)
        {
            var queue = Results.Where(t => t.IsPlayable).Select(t => t.Item).ToList();
            await _main.PlayItemAsync(tile.Item, false, queue);
        }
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
                if (tile.IsWideArtwork) tile.SetArtworkSize(360, 202.5);
                else if (tile.IsSquareArtwork) tile.SetArtworkSize(200, 200);
                else tile.SetArtworkSize(200, 300);
                Results.Add(tile);
                _ = tile.LoadHomeImageAsync(cache, 400);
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

    public bool EnableExternalPlayer
    {
        get => !_main.Settings.Current.Playback.UseInternalVideoPlayer;
        set
        {
            if (_main.Settings.Current.Playback.UseInternalVideoPlayer == !value) return;
            var previous = _main.Settings.Current.Playback.UseInternalVideoPlayer;
            _main.Settings.Current.Playback.UseInternalVideoPlayer = !value;
            var save = _main.Settings.Save();
            if (!save.Success)
            {
                _main.Settings.Current.Playback.UseInternalVideoPlayer = previous;
                _main.Logger.Warning("Settings", "Could not save external player preference: " + save.Error);
                _main.ShowToast("Could not save the external player preference.");
                return;
            }
            OnPropertyChanged();
        }
    }
    public string PotPlayerDetectedPath =>
        PlayerFactory.DetectExecutable(PlayerKind.PotPlayer) ?? "Not found - install PotPlayer or enter its path";

    public ICommand DetectPotPlayerCommand => new RelayCommand(_ => Detect(PlayerKind.PotPlayer));
    public ICommand OpenPotPlayerWebsiteCommand => new RelayCommand(_ =>
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PlayerFactory.PotPlayerDownloadUrl)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Players", $"Could not open PotPlayer website: {ex.Message}");
        }
    });
    public ICommand DetectMpcHcCommand => new RelayCommand(_ => Detect(PlayerKind.MpcHc));
    public ICommand DetectVlcCommand => new RelayCommand(_ => Detect(PlayerKind.Vlc));
    public ICommand DetectMpvCommand => new RelayCommand(_ => Detect(PlayerKind.Mpv));
    public ICommand SaveCommand => new RelayCommand(_ =>
    {
        var save = _main.Settings.Save();
        if (!save.Success)
        {
            _main.Logger.Warning("Settings", "Player settings could not be saved: " + save.Error);
            _main.ShowToast("Could not save player settings: " + (save.Error ?? "storage error"));
            return;
        }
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
            case PlayerKind.PotPlayer: Players.PotPlayerExecutable = path; break;
        }
        var save = _main.Settings.Save();
        if (!save.Success)
        {
            _main.Logger.Warning("Players", "Detected player could not be saved: " + save.Error);
            _main.ShowToast("Could not save the detected player path.");
        }
        else
        {
            _main.Logger.Info("Players", $"Detected {PlayerFactory.DisplayName(kind)}: {path}");
        }
        OnPropertyChanged(nameof(Players));
        OnPropertyChanged(nameof(PotPlayerDetectedPath));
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

    public PersistenceDiagnosticsSnapshot Persistence => _main.Settings.GetDiagnostics();
    public string DataDirectory => Persistence.DataDirectory;
    public string StorageMode => Persistence.StorageMode;
    public string StorageLayout => Persistence.StorageLayout;
    public string ConfigurationSchemaVersion => "v" + Persistence.SettingsSchemaVersion;
    public string DatabaseSchemaVersion => Persistence.DatabaseAvailable
        ? "v" + Persistence.DatabaseSchemaVersion : "Unavailable";
    public string DatabaseStatus => Persistence.DatabaseStatus;
    public string LastSettingsSave => FormatUtc(Persistence.LastSuccessfulSettingsSaveUtc);
    public string LastBackup => FormatUtc(Persistence.LastSuccessfulBackupUtc);
    public string LastMigration => FormatUtc(Persistence.LastSuccessfulMigrationUtc);
    public string LastEmbySync => FormatUtc(Persistence.LastSuccessfulEmbySyncUtc);
    public string PendingPlaybackReports => Persistence.PendingPlaybackReports.ToString();
    public string CacheSize => FormatBytes(Persistence.CacheSizeBytes);
    public string StorageErrors => string.IsNullOrWhiteSpace(Persistence.StorageErrors)
        ? "None" : Persistence.StorageErrors!;
    public string CredentialProtectionStatus => Persistence.CredentialProtectionStatus;
    public string StorageHealth => Persistence.SettingsLoadFailed
        ? "Settings load failed; writes are blocked to protect the original file."
        : Persistence.SecretsLoadFailed
            ? "Credential protection unavailable; encrypted secrets were preserved."
            : Persistence.DatabaseAvailable ? "Healthy" : "Database unavailable";
    public bool CanRecoverCredentials => Persistence.SecretsLoadFailed;

    private static string FormatUtc(DateTime? value) =>
        value is { } utc ? utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "Never";

    private static string FormatBytes(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024.0):0.0} MB" :
        bytes >= 1024 ? $"{bytes / 1024.0:0.0} KB" : $"{bytes} B";

    public ICommand ClearLogCommand => new RelayCommand(_ => _main.Logger.Clear());
    public ICommand RecoverCredentialsCommand => new RelayCommand(_ =>
    {
        var result = _main.Settings.RecoverCredentialStore();
        _main.ShowToast(result.Success
            ? "Credential store archived and reset. Sign in again to save credentials."
            : "Credential store recovery failed: " + (result.Error ?? "unknown error"));
        RefreshCommand.Execute(null);
    });
    public ICommand RefreshCommand => new RelayCommand(_ =>
    {
        OnPropertyChanged(nameof(ApiStatus));
        OnPropertyChanged(nameof(WebSocketStatus));
        OnPropertyChanged(nameof(PlaybackStatus));
        OnPropertyChanged(nameof(LogCount));
        foreach (var name in new[]
                 {
                     nameof(Persistence), nameof(DataDirectory), nameof(StorageMode), nameof(StorageLayout),
                     nameof(ConfigurationSchemaVersion), nameof(DatabaseSchemaVersion), nameof(DatabaseStatus),
                     nameof(LastSettingsSave), nameof(LastBackup), nameof(LastMigration), nameof(LastEmbySync),
                     nameof(PendingPlaybackReports), nameof(CacheSize), nameof(StorageErrors),
                     nameof(CredentialProtectionStatus), nameof(StorageHealth), nameof(CanRecoverCredentials)
                 })
            OnPropertyChanged(name);
    });
}
