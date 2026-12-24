using Emby.ApiClient.Model;

namespace EmbyLauncher.Core.Demo;

/// <summary>
/// Development-only simulated Emby library. Every item is a real
/// <see cref="BaseItemDto"/> served through a loopback HTTP server, so the
/// application's normal API client, view models and views are exercised
/// without any real Emby account or server.
/// </summary>
public sealed class DemoCatalog
{
    public const string ServerId = "demo-aurora-cinema";
    public const string ServerName = "Aurora Cinema (Demo)";
    public const string ServerVersion = "4.10.3.0";
    public const string UserId = "demo-user";
    public const string UserName = "Alex";

    private readonly Dictionary<string, BaseItemDto> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _children = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BaseItemDto> _parents = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _libraryIds = new();
    private readonly List<DemoSection> _sections = new();

    // Library ids
    public const string MoviesLibraryId = "lib-movies";
    public const string ShowsLibraryId = "lib-shows";
    public const string CollectionsLibraryId = "lib-collections";
    public const string VaultLibraryId = "lib-vault";
    public const string MusicLibraryId = "lib-music";

    // Collection (BoxSet) ids
    public const string TrendingCollectionId = "col-trending";
    public const string RecentlyAddedCollectionId = "col-recent";
    public const string ActionCollectionId = "col-action";
    public const string SciFiCollectionId = "col-scifi";
    public const string ContinueCollectionId = "col-continue";
    public const string RecommendedCollectionId = "col-recommended";
    public const string MixedCollectionId = "col-mixed";

    // Library folders inside the Vault library
    public const string VaultDirectorsId = "fld-directors";
    public const string VaultSciFiId = "fld-scifi-classics";
    public const string VaultNoirId = "fld-noir";
    public const string VaultAnthologyId = "fld-anthology";
    public const string VaultShortsId = "fld-short-films";

    private DemoCatalog()
    {
        ServerInfo = new SystemInfo
        {
            Id = ServerId,
            ServerName = ServerName,
            Version = ServerVersion,
            OperatingSystem = "Windows",
            OperatingSystemDisplayName = "Demo Mode",
            HasPendingRestart = false,
            IsShuttingDown = false,
            SupportsLibraryMonitor = false,
            LocalAddress = "127.0.0.1",
            HttpServerPortNumber = 0,
            WebSocketPortNumber = 0
        };
        PublicInfo = new PublicSystemInfo
        {
            Id = ServerId,
            ServerName = ServerName,
            Version = ServerVersion,
            LocalAddress = "127.0.0.1"
        };
        User = new UserDto
        {
            Id = UserId,
            Name = UserName,
            ServerId = ServerId,
            ServerName = ServerName,
            HasPassword = false,
            HasConfiguredPassword = false,
            EnableAutoLogin = true,
            Policy = new UserPolicy
            {
                IsAdministrator = true,
                IsDisabled = false,
                EnableMediaPlayback = true,
                EnableAudioPlaybackTranscoding = true,
                EnableVideoPlaybackTranscoding = true,
                EnableRemoteControlOfOtherUsers = true,
                EnableSharedDeviceControl = true,
                EnableContentDownloading = true,
                EnableAllFolders = true,
                EnableAllChannels = true,
                EnableAllDevices = true
            }
        };
    }

    public static DemoCatalog Create()
    {
        var catalog = new DemoCatalog();
        catalog.Build();
        return catalog;
    }

    public SystemInfo ServerInfo { get; }
    public PublicSystemInfo PublicInfo { get; }
    public UserDto User { get; }
    public IReadOnlyList<BaseItemDto> Libraries => _libraryIds.Select(id => _items[id]).ToList();
    public IReadOnlyList<DemoSection> Sections => _sections;
    public IEnumerable<BaseItemDto> AllItems => _items.Values;

    public BaseItemDto? GetItem(string? id) =>
        id is not null && _items.TryGetValue(id, out var item) ? item : null;

    /// <summary>Demo-only library scan tracker used by the development demo server.</summary>
    public DateTimeOffset? LastScanStartedUtc { get; private set; }
    public int ScanGeneration { get; private set; }

    public void TriggerLibraryScan()
    {
        LastScanStartedUtc = DateTimeOffset.UtcNow;
        ScanGeneration++;
    }

    /// <summary>Demo-only removal of an indexed item (does not touch any real filesystem).</summary>
    public bool DeleteItem(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !_items.Remove(id)) return false;
        _parents.Remove(id);
        foreach (var list in _children.Values) list.RemoveAll(child => string.Equals(child, id, StringComparison.OrdinalIgnoreCase));
        _children.Remove(id);
        foreach (var section in _sections) section.ItemIds.RemoveAll(child => string.Equals(child, id, StringComparison.OrdinalIgnoreCase));
        return true;
    }

    public IReadOnlyList<BaseItemDto> GetChildren(string? parentId) =>
        parentId is not null && _children.TryGetValue(parentId, out var list)
            ? list.Select(id => _items[id]).ToList()
            : Array.Empty<BaseItemDto>();

    public bool IsDescendantOf(string itemId, string ancestorId)
    {
        var current = _parents.GetValueOrDefault(itemId);
        var guard = 0;
        while (current is not null && guard++ < 32)
        {
            if (string.Equals(current.Id, ancestorId, StringComparison.OrdinalIgnoreCase)) return true;
            current = _parents.GetValueOrDefault(current.Id!);
        }
        return false;
    }

    /// <summary>Collection (BoxSet) membership is defined by its child list.</summary>
    public IReadOnlyList<BaseItemDto> GetCollectionMembers(string boxSetId) => GetChildren(boxSetId);

    // ----------------------------------------------------------- construction

    private void Build()
    {
        // -------- libraries
        AddLibrary(MoviesLibraryId, "Movies", "movies");
        AddLibrary(ShowsLibraryId, "TV Shows", "tvshows");
        AddLibrary(CollectionsLibraryId, "Collections", "boxsets");
        AddLibrary(VaultLibraryId, "Cinema Vault", "mixed");
        AddLibrary(MusicLibraryId, "Music", "music");

        // -------- movies (18)
        var movies = new Dictionary<string, BaseItemDto>(StringComparer.OrdinalIgnoreCase);
        void Movie(string id, string title, int year, double rating, string[] genres, int minutes,
            string overview, string tagline, double? progress = null, bool played = false,
            bool favorite = false, int daysAgo = 30, string? ratingCert = "PG-13")
        {
            var item = CreateBase(id, title, "Movie", "Video", false, year, rating, genres, minutes,
                overview, tagline, daysAgo, ratingCert);
            item.IsFolder = false;
            item.PrimaryImageAspectRatio = 2.0 / 3.0;
            ApplyState(item, played, favorite, progress);
            _items[id] = item;
            movies[id] = item;
        }

        Movie("mv-01", "The Glass Meridian", 2024, 8.6, new[] { "Sci-Fi", "Drama" }, 132,
            "A cartographer of orbital weather charts a storm that should not exist, and finds the signal at its centre is a message from her own future.",
            "Every horizon remembers you.", progress: 0.42, favorite: true, daysAgo: 4);
        Movie("mv-02", "Neon Tides", 2023, 7.9, new[] { "Action", "Thriller" }, 118,
            "A harbour courier is pulled into a midnight chase across flooded districts when a routine delivery turns out to be the last clean copy of a city's memory.",
            "The water keeps every secret.", progress: 0.65, daysAgo: 9);
        Movie("mv-03", "Orbital Drift", 2025, 8.2, new[] { "Sci-Fi", "Adventure" }, 141,
            "Two salvage pilots wake from cryosleep to find their station has drifted a decade off course, with a passenger manifest nobody remembers boarding.",
            "Somewhere is still ahead.", daysAgo: 1);
        Movie("mv-04", "The Quiet Cartographer Who Mapped the Last Uncharted Coastline of the Northern Sea", 2022, 7.6,
            new[] { "Drama", "Mystery" }, 109,
            "An ageing surveyor returns to the coastline that ended her career and discovers the maps she drew were more accurate than the shore itself.",
            "The edge of the map is only a beginning.", favorite: true, daysAgo: 40);
        Movie("mv-05", "Ember & Ash", 2024, 8.0, new[] { "Action", "Fantasy" }, 127,
            "A firekeeper and a disgraced knight cross a burning kingdom to relight the last beacon before the long winter closes in.",
            "One spark changes everything.", daysAgo: 2);
        Movie("mv-06", "Signal Lost", 2023, 7.4, new[] { "Thriller", "Sci-Fi" }, 104,
            "When a deep-space relay goes silent, the operator left listening begins to receive transmissions from a station that was never built.",
            "Static is never empty.", played: true, daysAgo: 55);
        Movie("mv-07", "Midnight at Kestrel Bay", 2021, 7.8, new[] { "Mystery", "Crime" }, 115,
            "A lighthouse keeper with a talent for observation becomes the only witness in a disappearance that the tide keeps returning to.",
            "The night remembers.", daysAgo: 70);
        Movie("mv-08", "Paper Moons", 2024, 8.4, new[] { "Drama", "Romance" }, 121,
            "Two letter-writers in a small coastal town build an entire correspondence by mistake and discover each other between the lines.",
            "Some letters are meant to be lost.", favorite: true, daysAgo: 3);
        Movie("mv-09", "The Last Lighthouse", 2022, 7.7, new[] { "Drama", "Adventure" }, 112,
            "A decommissioned lighthouse keeps one light burning for ships that no longer pass, until a storm proves the light still matters.",
            "Keep it lit.", progress: 0.25, daysAgo: 120);
        Movie("mv-10", "Static Bloom", 2025, 7.2, new[] { "Sci-Fi", "Horror" }, 98,
            "A botanist in an isolated greenhouse begins to suspect her plants are listening to the radio frequencies in the soil.",
            "Something is growing in the noise.", daysAgo: 6);
        Movie("mv-11", "Cinder Road", 2023, 7.5, new[] { "Action", "Crime" }, 108,
            "A getaway driver takes one final route through a city closing in around a witness who refuses to stay rescued.",
            "The road ends when you do.", played: true, daysAgo: 75);
        Movie("mv-12", "Aurora Protocol", 2025, 8.8, new[] { "Sci-Fi", "Action" }, 146,
            "A polar research team unlocks a signal buried in the ice and must decide what to do before the aurora reaches the mainland.",
            "The sky is a door.", favorite: true, daysAgo: 5);
        Movie("mv-13", "Saltwater Symphony", 2021, 8.1, new[] { "Drama", "Music" }, 124,
            "A retired conductor returns to the fishing village where she grew up to compose one last performance built entirely from the sounds of the harbour.",
            "Listen to the tide.", favorite: true, daysAgo: 90);
        Movie("mv-14", "The Ninth Door", 2024, 7.3, new[] { "Thriller", "Mystery" }, 101,
            "An engineer hired to repair an old hotel discovers eight numbered doors and a ninth that answers when knocked.",
            "Count them twice.", daysAgo: 20);
        Movie("mv-15", "Velvet Horizon", 2022, 7.9, new[] { "Drama", "Sci-Fi" }, 117,
            "A pilot ferrying a lone passenger across an endless dusk sky realizes the destination has been moving ahead of them all along.",
            "The horizon keeps its promise.", daysAgo: 60);
        Movie("mv-16", "Winter Circuit", 2024, 7.6, new[] { "Action", "Sci-Fi" }, 113,
            "A frozen relay station crew runs a race against their own replacements to keep a signal alive through the coldest night on record.",
            "Stay on the line.", daysAgo: 8);
        Movie("mv-17", "Lumen", 2025, 8.5, new[] { "Sci-Fi", "Drama" }, 136,
            "A light technician maintaining a city's artificial sun discovers a message written into its daily dimming schedule.",
            "There is a message in the light.", daysAgo: 4);
        Movie("mv-18", "The Hollow Crown", 2023, 8.3, new[] { "Action", "Adventure" }, 139,
            "An exiled ranger returns for a coronation and finds the crown itself has been missing, along with everyone who ever wore it.",
            "Heavy is the head.", played: true, daysAgo: 45);

        // -------- movies library root: all movies recursively, plus nothing else
        foreach (var id in movies.Keys) AddChild(MoviesLibraryId, id);

        // -------- Vault library: nested folders with sample movies
        AddFolder(VaultDirectorsId, "Director's Cuts", VaultLibraryId, "Folder");
        AddChild(VaultLibraryId, VaultDirectorsId);
        AddFolder(VaultSciFiId, "Sci-Fi Classics", VaultDirectorsId, "Folder");
        AddChild(VaultDirectorsId, VaultSciFiId);
        AddFolder(VaultNoirId, "Noir Nights", VaultDirectorsId, "Folder");
        AddChild(VaultDirectorsId, VaultNoirId);
        AddFolder(VaultAnthologyId, "Anthology", VaultLibraryId, "Folder");
        AddChild(VaultLibraryId, VaultAnthologyId);
        AddFolder(VaultShortsId, "Short Films", VaultAnthologyId, "Folder");
        AddChild(VaultAnthologyId, VaultShortsId);

        void VaultMovie(string id, string title, int year, double rating, string[] genres, int minutes,
            string overview, string parentId)
        {
            var item = CreateBase(id, title, "Movie", "Video", false, year, rating, genres, minutes,
                overview, "A Cinema Vault presentation.", 14, "PG");
            item.IsFolder = false;
            item.PrimaryImageAspectRatio = 2.0 / 3.0;
            ApplyState(item, played: false, favorite: false, progress: null);
            _items[id] = item;
            AddChild(parentId, id);
        }

        VaultMovie("vm-01", "The Vault: First Light", 2023, 7.8, new[] { "Sci-Fi", "Drama" }, 96,
            "The first film in the Vault collection follows a surveyor who finds an abandoned observatory still tracking a star.", VaultSciFiId);
        VaultMovie("vm-02", "The Vault: Red Shift", 2024, 8.0, new[] { "Sci-Fi", "Adventure" }, 104,
            "A survey team returns to the observatory years later, only to find its instruments have been repaired from the inside.", VaultSciFiId);
        VaultMovie("vm-03", "The Vault: Event Horizon", 2025, 8.1, new[] { "Sci-Fi", "Thriller" }, 112,
            "The final chapter of the Vault trilogy brings the survey team to the edge of what their instruments can measure.", VaultSciFiId);
        VaultMovie("vm-04", "Rain on Marlow Street", 2022, 7.5, new[] { "Crime", "Mystery" }, 101,
            "A nighttime detective story told almost entirely through reflections in wet shop windows.", VaultNoirId);
        VaultMovie("vm-05", "The Long Encounter", 2022, 7.7, new[] { "Crime", "Drama" }, 108,
            "Two strangers share a train carriage for one evening and realize they have been investigating the same case.", VaultNoirId);
        VaultMovie("vm-06", "Short Wave", 2024, 7.2, new[] { "Drama", "Sci-Fi" }, 24,
            "A short film about the last radio operator on a frozen coast.", VaultShortsId);

        // -------- TV shows (6 series, 2-3 seasons, 4-6 episodes each)
        int[] seasonCounts = { 2, 2, 2, 3, 2, 2 };
        int[] episodeCounts = { 5, 4, 5, 4, 6, 4 };
        var shows = new (string Id, string Title, int Year, double Rating, string[] Genres, string Overview, string Tagline, bool Favorite, double? ProgressEp)[]
        {
            ("sr-01", "Northern Lights", 2023, 8.7, new[] { "Drama", "Mystery" },
                "When the aurora appears over a fishing town for the first time in decades, the residents begin remembering nights none of them lived.",
                "The sky remembers what we forget.", true, 0.55),
            ("sr-02", "The Archive", 2024, 8.3, new[] { "Sci-Fi", "Thriller" },
                "A junior archivist discovers that the national record is being quietly rewritten, one page at a time.",
                "Everything is written down. Once.", false, null),
            ("sr-03", "Deep Signal", 2022, 8.1, new[] { "Sci-Fi", "Drama" },
                "A listening station on the ocean floor picks up a pattern that repeats every eleven hours, and never in the same place twice.",
                "Listen below.", false, 0.72),
            ("sr-04", "Copper Street", 2021, 7.9, new[] { "Crime", "Drama" },
                "A neighbourhood constable keeps the peace on a street where every family knows everyone else's secrets, except their own.",
                "A quiet street is never quiet.", false, null),
            ("sr-05", "Starlight Motel", 2025, 7.6, new[] { "Comedy", "Drama" },
                "The manager of a fading roadside motel tries to keep the lights on and the guests from staying forever.",
                "Vacancy. Mostly.", false, null),
            ("sr-06", "The Botanist", 2024, 8.0, new[] { "Mystery", "Thriller" },
                "A botanist cataloguing a private estate's garden finds a plant that should not exist and a family that insists it always has.",
                "Some things only grow in the dark.", false, null)
        };
        for (var s = 0; s < shows.Length; s++)
        {
            var show = shows[s];
            var series = CreateBase(show.Id, show.Title, "Series", "Video", true, show.Year, show.Rating,
                show.Genres, 45, show.Overview, show.Tagline, 10 + s, "TV-14");
            series.IsFolder = true;
            series.CollectionType = null;
            series.Status = "Continuing";
            series.SeasonCount = seasonCounts[s];
            series.ChildCount = seasonCounts[s];
            ApplyState(series, played: false, favorite: show.Favorite, progress: null);
            _items[series.Id!] = series;
            AddChild(ShowsLibraryId, series.Id!);

            var totalEpisodes = 0;
            for (var seasonNo = 1; seasonNo <= seasonCounts[s]; seasonNo++)
            {
                var seasonId = $"se-{show.Id}-{seasonNo}";
                var season = CreateBase(seasonId, $"Season {seasonNo}", "Season", "Video", true,
                    show.Year + seasonNo - 1, show.Rating, show.Genres, 45,
                    $"Season {seasonNo} of {show.Title}.", show.Tagline, 10 + s, "TV-14");
                season.IsFolder = true;
                season.IndexNumber = seasonNo;
                season.SeriesId = series.Id;
                season.SeriesName = show.Title;
                season.ChildCount = episodeCounts[s];
                ApplyState(season, played: false, favorite: false, progress: null);
                _items[seasonId] = season;
                AddChild(series.Id!, seasonId);

                for (var ep = 1; ep <= episodeCounts[s]; ep++)
                {
                    totalEpisodes++;
                    var episodeId = $"ep-{show.Id}-{seasonNo}-{ep}";
                    var durationMinutes = 42 + ((ep * 3 + s) % 8);
                    var epTitle = EpisodeTitle(s, seasonNo, ep);
                    var episode = CreateBase(episodeId, epTitle, "Episode", "Video", false,
                        show.Year + seasonNo - 1, show.Rating, show.Genres, durationMinutes,
                        $"{show.Title} S{seasonNo:00}E{ep:00} — {epTitle}. {show.Overview}",
                        show.Tagline, 6 + s + ep, "TV-14");
                    episode.IsFolder = false;
                    episode.IndexNumber = ep;
                    episode.ParentIndexNumber = seasonNo;
                    episode.SeriesId = series.Id;
                    episode.SeriesName = show.Title;
                    episode.SeasonId = seasonId;
                    episode.ChildCount = null;
                    episode.RunTimeTicks = TimeSpan.FromMinutes(durationMinutes).Ticks;
                    ApplyState(episode, played: ep < 2 || (seasonNo == 1 && ep <= 2), favorite: false, progress: null);
                    _items[episodeId] = episode;
                    AddChild(seasonId, episodeId);

                    if (show.ProgressEp is { } p && ep == 2 && seasonNo == 1)
                        ApplyState(episode, played: false, favorite: false, progress: p, forceProgress: true);
                }
            }
            series.RecursiveItemCount = totalEpisodes;
            series.RunTimeTicks = null;
        }

        // Library counters shown by library tiles.
        SetCount(_items[MoviesLibraryId], 18, 18);
        SetCount(_items[ShowsLibraryId], 6, 6);
        SetCount(_items[CollectionsLibraryId], 7, 7);
        SetCount(_items[VaultLibraryId], 2, 2);
        SetCount(_items[MusicLibraryId], 2, 2);

        // Folder counts for nested library folders.
        foreach (var folder in _items.Values.Where(i => i.Type == "Folder"))
        {
            var direct = GetChildIds(folder.Id!).Count;
            var recursive = EnumerateUnder(folder.Id!, recursive: true).Count(i => i.Type is not ("Folder" or "Season"));
            folder.ChildCount = direct;
            folder.RecursiveItemCount = recursive;
        }

        // -------- Collections (BoxSets)
        AddCollection(TrendingCollectionId, "Trending Movies",
            "The films everyone is watching right now.", 6,
            "mv-01", "mv-02", "mv-03", "mv-05", "mv-09", "mv-12", "mv-17", "mv-18");
        AddCollection(RecentlyAddedCollectionId, "Recently Added",
            "Fresh additions across the library.", 3,
            "mv-03", "mv-05", "mv-08", "mv-10", "mv-12", "mv-16", "mv-17");
        AddCollection(ActionCollectionId, "Action Collection",
            "High-stakes chases, heists and showdowns.", 20,
            "mv-02", "mv-05", "mv-06", "mv-11", "mv-12", "mv-16", "mv-18");
        AddCollection(SciFiCollectionId, "Sci-Fi Collection",
            "Signals, storms and strange horizons.", 12,
            "mv-01", "mv-03", "mv-06", "mv-10", "mv-12", "mv-15", "mv-16", "mv-17");
        AddCollection(ContinueCollectionId, "Continue Watching",
            "Pick up where you left off.", 2,
            "mv-01", "mv-02", "mv-09", "ep-sr-01-1-2", "ep-sr-03-1-2");
        AddCollection(RecommendedCollectionId, "Recommended for You",
            "Hand-picked for your next movie night.", 5,
            "mv-01", "mv-04", "mv-07", "mv-08", "mv-13", "mv-14");
        AddCollection(MixedCollectionId, "Mixed Media Showcase",
            "Movies, series and episodes in one place.", 4,
            "mv-12", "mv-17", "sr-01", "sr-02", "mv-05", "sr-06", "ep-sr-05-1-1");

        // -------- Music library (albums + tracks)
        AddMusicLibrary();

        // -------- Home sections (server-provided sections, Emby 4.10+)
        AddSection("sec-libraries", "My Libraries", "library",
            _libraryIds.ToArray(), null, null);
        AddSection("sec-continue", "Continue Watching", "resume",
            new[] { "mv-01", "mv-02", "mv-09", "ep-sr-01-1-2", "ep-sr-03-1-2" },
            ContinueCollectionId, _items[ContinueCollectionId]);
        AddSection("sec-trending", "Trending Movies", "latestmedia",
            new[] { "mv-01", "mv-02", "mv-03", "mv-05", "mv-09", "mv-12", "mv-17", "mv-18" },
            TrendingCollectionId, _items[TrendingCollectionId]);
        AddSection("sec-action", "Action Collection", "latestmedia",
            new[] { "mv-02", "mv-05", "mv-06", "mv-11", "mv-12", "mv-16", "mv-18" },
            ActionCollectionId, _items[ActionCollectionId]);
        AddSection("sec-scifi", "Sci-Fi Collection", "latestmedia",
            new[] { "mv-01", "mv-03", "mv-06", "mv-10", "mv-12", "mv-15", "mv-16", "mv-17" },
            SciFiCollectionId, _items[SciFiCollectionId]);
        AddSection("sec-recommended", "Recommended for You", "latestmedia",
            new[] { "mv-01", "mv-04", "mv-07", "mv-08", "mv-13", "mv-14" },
            RecommendedCollectionId, _items[RecommendedCollectionId]);
        AddSection("sec-recent", "Recently Added", "latestmedia",
            new[] { "mv-03", "mv-05", "mv-08", "mv-10", "mv-12", "mv-16", "mv-17" },
            RecentlyAddedCollectionId, _items[RecentlyAddedCollectionId]);
        AddSection("sec-recent-episodes", "Recently Added Episodes", "latestmedia",
            new[] { "ep-sr-05-1-1", "ep-sr-02-1-1", "ep-sr-06-1-1", "ep-sr-01-2-5", "ep-sr-04-1-1" },
            null, null, "tvshows");
        AddSection("sec-favorites", "Favorites", "latestmedia",
            new[] { "mv-04", "mv-08", "mv-12", "mv-13", "sr-01" },
            null, null);
        AddSection("sec-mixed", "Mixed Media Showcase", "latestmedia",
            new[] { "mv-12", "mv-17", "mv-05", "sr-01", "sr-02", "ep-sr-05-1-1", "sr-06" },
            MixedCollectionId, _items[MixedCollectionId]);
        AddSection("sec-shows", "TV Shows", "library",
            new[] { "sr-01", "sr-02", "sr-03", "sr-04", "sr-05", "sr-06" },
            null, null, "tvshows");
    }

    private static string EpisodeTitle(int showIndex, int season, int episode)
    {
        string[][] titles =
        {
            new[] { "First Light", "The Long Night", "Under the Ice", "Whiteout", "Polar Day", "Aurora" },
            new[] { "The Reading Room", "Margin Notes", "Redaction", "The Missing Page", "Index", "Colophon" },
            new[] { "Eleven Hours", "Pressure", "Echo Floor", "The Second Signal", "Surface", "Return" },
            new[] { "Opening Bell", "Small Favours", "The Corner Shop", "Night Shift", "Closing Time", "Copper" },
            new[] { "Vacancy", "Room 12", "The Ice Machine", "Late Checkout", "Lost & Found", "No Vacancy" },
            new[] { "Root System", "The Glasshouse", "Cuttings", "Night Bloom", "Herbarium", "Seed" }
        };
        var list = titles[Math.Clamp(showIndex, 0, titles.Length - 1)];
        return list[(episode - 1) % list.Length] + (season > 1 && episode > list.Length ? "" : "");
    }

    private void AddMusicLibrary()
    {
        var albums = new (string Id, string Title, string Artist, int Year, string[] Tracks, double[] Minutes)[]
        {
            ("al-01", "Ocean Lines", "Marina Vale", 2024,
                new[] { "Harbour Lights", "Salt & Glass", "Night Ferry", "Tidewater", "Open Water" },
                new[] { 3.8, 4.2, 3.5, 4.6, 5.1 }),
            ("al-02", "Paper Rooms", "The Long Winter", 2023,
                new[] { "Paper Rooms", "Corner Window", "Slow Static", "Attic Light", "Last Letter" },
                new[] { 4.0, 3.4, 4.8, 3.9, 4.4 })
        };
        foreach (var album in albums)
        {
            var albumItem = CreateBase(album.Id, album.Title, "MusicAlbum", "Audio", true, album.Year, 8.4,
                new[] { "Ambient", "Electronic" }, 20, $"{album.Artist} — {album.Title}.", "Album",
                18, null);
            albumItem.IsFolder = true;
            albumItem.AlbumArtist = album.Artist;
            albumItem.Artists = new List<string> { album.Artist };
            albumItem.ChildCount = album.Tracks.Length;
            ApplyState(albumItem, false, false, null);
            _items[album.Id] = albumItem;
            AddChild(MusicLibraryId, album.Id);

            for (var t = 0; t < album.Tracks.Length; t++)
            {
                var trackId = $"{album.Id}-t{t + 1}";
                var track = CreateBase(trackId, album.Tracks[t], "Audio", "Audio", false, album.Year, 8.2,
                    new[] { "Ambient", "Electronic" }, (int)Math.Round(album.Minutes[t]),
                    $"{album.Tracks[t]} from {album.Title} by {album.Artist}.", album.Title, 18, null);
                track.IsFolder = false;
                track.IndexNumber = t + 1;
                track.ParentIndexNumber = 1;
                track.Album = album.Title;
                track.AlbumArtist = album.Artist;
                track.Artists = new List<string> { album.Artist };
                track.AlbumId = album.Id;
                track.RunTimeTicks = TimeSpan.FromMinutes(album.Minutes[t]).Ticks;
                ApplyState(track, false, false, null);
                _items[trackId] = track;
                AddChild(album.Id, trackId);
            }
        }
    }

    private static void SetCount(BaseItemDto item, int childCount, int recursiveCount)
    {
        item.ChildCount = childCount;
        item.RecursiveItemCount = recursiveCount;
    }

    private void AddSection(string id, string name, string sectionType, string[] itemIds,
        string? parentId, BaseItemDto? parentItem, string? collectionType = null)
    {
        _sections.Add(new DemoSection(id, name, sectionType, itemIds.ToList(), parentId, parentItem, collectionType));
    }

    private void AddLibrary(string id, string name, string collectionType)
    {
        var item = CreateBase(id, name, "CollectionFolder", "Video", true, null, null,
            Array.Empty<string>(), 0, null, null, 365, null);
        item.IsFolder = true;
        item.CollectionType = collectionType;
        item.PrimaryImageAspectRatio = 2.0 / 3.0;
        _items[id] = item;
        _libraryIds.Add(id);
        _children[id] = new List<string>();
    }

    private void AddFolder(string id, string name, string parentId, string type)
    {
        var item = CreateBase(id, name, type, "Video", true, null, null,
            Array.Empty<string>(), 0, null, null, 200, null);
        item.IsFolder = true;
        item.ParentId = parentId;
        _items[id] = item;
        _children[id] = new List<string>();
        _parents[id] = _items[parentId];
    }

    private void AddCollection(string id, string name, string overview, int daysAgo, params string[] memberIds)
    {
        var item = CreateBase(id, name, "BoxSet", "Video", true, null, null,
            Array.Empty<string>(), 0, overview, null, daysAgo, null);
        item.IsFolder = true;
        item.PrimaryImageAspectRatio = 2.0 / 3.0;
        _items[id] = item;
        AddChild(CollectionsLibraryId, id);
        _children[id] = new List<string>();
        foreach (var memberId in memberIds)
        {
            if (!_items.ContainsKey(memberId)) continue;
            _children[id].Add(memberId);
        }
        var count = _children[id].Count;
        item.ChildCount = count;
        item.RecursiveItemCount = count;
    }

    private void AddChild(string parentId, string childId)
    {
        if (!_children.TryGetValue(parentId, out var list))
        {
            list = new List<string>();
            _children[parentId] = list;
        }
        if (!list.Contains(childId, StringComparer.OrdinalIgnoreCase)) list.Add(childId);
        if (_items.TryGetValue(parentId, out var parent) && _items.TryGetValue(childId, out var child))
        {
            child.ParentId ??= parentId;
            _parents[childId] = parent;
        }
    }

    private BaseItemDto CreateBase(string id, string title, string type, string mediaType, bool isFolder,
        int? year, double? rating, string[] genres, int minutes, string? overview, string? tagline,
        int daysAgo, string? officialRating)
    {
        var item = new BaseItemDto
        {
            Id = id,
            Name = title,
            SortName = title,
            ServerId = ServerId,
            Type = type,
            MediaType = mediaType,
            IsFolder = isFolder,
            ProductionYear = year,
            PremiereDate = year is { } y ? new DateTimeOffset(new DateTime(y, 1, 15, 0, 0, 0, DateTimeKind.Utc)) : null,
            DateCreated = DateTimeOffset.UtcNow.AddDays(-daysAgo),
            DateModified = DateTimeOffset.UtcNow.AddDays(-daysAgo)
                .AddHours(-(StableDemoHash(id) % 240)),
            CommunityRating = rating.HasValue ? (float)rating.Value : null,
            CriticRating = rating.HasValue ? (float)Math.Min(100, (rating.Value - 5) * 12) : null,
            OfficialRating = officialRating,
            Genres = genres.ToList(),
            Taglines = string.IsNullOrWhiteSpace(tagline) ? null : new List<string> { tagline! },
            Overview = overview,
            RunTimeTicks = minutes > 0 ? TimeSpan.FromMinutes(minutes).Ticks : null,
            ImageTags = new Dictionary<string, string> { ["Primary"] = "demo" },
            BackdropImageTags = new List<string> { "demo" },
            PrimaryImageTag = "demo",
            UserData = new UserItemDataDto
            {
                ItemId = id,
                Key = id,
                ServerId = ServerId,
                Played = false,
                IsFavorite = false,
                PlayCount = 0
            },
            Container = "mkv",
            VideoCodec = "h264",
            AudioCodec = "aac"
        };
        if (type == "Episode") item.ImageTags["Thumb"] = "demo";
        if (type is "Series" or "Season" or "Episode") item.ImageTags["Thumb"] = "demo";
        return item;
    }

    private static void ApplyState(BaseItemDto item, bool played, bool favorite, double? progress,
        bool forceProgress = false)
    {
        item.UserData ??= new UserItemDataDto { ItemId = item.Id, Key = item.Id, ServerId = ServerId };
        item.UserData.Played = played && !forceProgress;
        item.UserData.IsFavorite = favorite;
        item.UserData.PlayCount = played ? 1 : 0;
        if (progress is { } p && item.RunTimeTicks is { } runtime && runtime > 0)
        {
            item.UserData.PlaybackPositionTicks = (long)(runtime * Math.Clamp(p, 0, 1));
            item.UserData.PlayedPercentage = Math.Clamp(p, 0, 1) * 100;
            item.UserData.Played = false;
            item.UserData.LastPlayedDate = DateTimeOffset.UtcNow.AddDays(-1);
        }
        else if (played)
        {
            item.UserData.PlaybackPositionTicks = 0;
            item.UserData.LastPlayedDate = DateTimeOffset.UtcNow.AddDays(-5);
        }
    }

    // ------------------------------------------------------------- querying

    public QueryResultBaseItemDto Query(DemoItemQuery query)
    {
        IEnumerable<BaseItemDto> source;

        if (!string.IsNullOrWhiteSpace(query.Ids))
        {
            var ids = query.Ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            source = ids.Select(GetFullItem).Where(i => i is not null)!;
        }
        else if (!string.IsNullOrWhiteSpace(query.ParentId))
        {
            source = EnumerateUnder(query.ParentId!, query.Recursive == true);
        }
        else
        {
            source = EnumerateUnder(null, recursive: true);
        }

        if (query.Types.Count > 0)
            source = source.Where(i => i.Type is not null &&
                query.Types.Contains(i.Type, StringComparer.OrdinalIgnoreCase));
        if (query.ExcludeTypes.Count > 0)
            source = source.Where(i => i.Type is null ||
                !query.ExcludeTypes.Contains(i.Type, StringComparer.OrdinalIgnoreCase));
        if (query.MediaTypes.Count > 0)
            source = source.Where(i => i.MediaType is not null &&
                query.MediaTypes.Contains(i.MediaType, StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(query.SearchTerm))
        {
            var term = query.SearchTerm.Trim();
            source = source.Where(i =>
                (i.Name?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (i.SeriesName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (i.Overview?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (i.Genres?.Any(g => g.Contains(term, StringComparison.OrdinalIgnoreCase)) ?? false));
        }
        if (query.IsPlayed is { } played)
            source = source.Where(i => (i.UserData?.Played ?? false) == played);
        if (query.IsFavorite is { } favorite)
            source = source.Where(i => (i.UserData?.IsFavorite ?? false) == favorite);
        if (!string.IsNullOrWhiteSpace(query.Genres))
        {
            var genres = query.Genres.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            source = source.Where(i => genres.Any(g =>
                i.Genres?.Contains(g, StringComparer.OrdinalIgnoreCase) == true));
        }
        if (!string.IsNullOrWhiteSpace(query.Years))
        {
            var years = query.Years.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(y => int.TryParse(y, out var v) ? v : -1).Where(v => v > 0).ToHashSet();
            source = source.Where(i => i.ProductionYear is { } y && years.Contains(y));
        }
        if (string.Equals(query.Filters, "IsResumable", StringComparison.OrdinalIgnoreCase))
            source = source.Where(i => (i.UserData?.PlaybackPositionTicks ?? 0) > 0 && i.UserData?.Played != true);
        if (string.Equals(query.Filters, "IsNotFolder", StringComparison.OrdinalIgnoreCase))
            source = source.Where(i => i.IsFolder != true);

        var list = ApplySort(source, query.SortBy, query.SortOrder).ToList();
        var total = list.Count;
        var start = Math.Max(0, query.StartIndex ?? 0);
        var limit = query.Limit is > 0 ? query.Limit.Value : list.Count;
        var page = list.Skip(start).Take(limit)
            .Select(i => i.IsFolder == true ? i : GetFullItem(i.Id!) ?? i)
            .ToList();
        return new QueryResultBaseItemDto { Items = page, TotalRecordCount = total };
    }

    private IEnumerable<BaseItemDto> EnumerateUnder(string? parentId, bool recursive)
    {
        if (parentId is null)
        {
            return _items.Values.Where(i => i.Type is not ("Season" or "Episode"));
        }
        var result = new List<BaseItemDto>();
        void Walk(string id)
        {
            foreach (var childId in GetChildIds(id))
            {
                if (!_items.TryGetValue(childId, out var child)) continue;
                result.Add(child);
                if (recursive) Walk(childId);
            }
        }
        Walk(parentId);
        return result;
    }

    private IReadOnlyList<string> GetChildIds(string parentId) =>
        _children.TryGetValue(parentId, out var list) ? list : Array.Empty<string>();

    private static IEnumerable<BaseItemDto> ApplySort(IEnumerable<BaseItemDto> items, string? sortBy, string? order)
    {
        var desc = string.Equals(order, "Descending", StringComparison.OrdinalIgnoreCase);
        var key = (sortBy ?? "SortName").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IOrderedEnumerable<BaseItemDto> ordered = items.OrderBy(i => i.SortName ?? i.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        foreach (var field in key)
        {
            switch (field.ToLowerInvariant())
            {
                case "productionyear":
                    ordered = desc
                        ? ordered.ThenByDescending(i => i.ProductionYear ?? 0)
                        : ordered.ThenBy(i => i.ProductionYear ?? 0);
                    break;
                case "datecreated":
                    ordered = desc
                        ? ordered.ThenByDescending(i => i.DateCreated ?? DateTimeOffset.MinValue)
                        : ordered.ThenBy(i => i.DateCreated ?? DateTimeOffset.MinValue);
                    break;
                case "communityrating":
                    ordered = desc
                        ? ordered.ThenByDescending(i => i.CommunityRating ?? 0)
                        : ordered.ThenBy(i => i.CommunityRating ?? 0);
                    break;
                case "runtimeticks":
                    ordered = desc
                        ? ordered.ThenByDescending(i => i.RunTimeTicks ?? 0)
                        : ordered.ThenBy(i => i.RunTimeTicks ?? 0);
                    break;
                case "dateplayed":
                    ordered = desc
                        ? ordered.ThenByDescending(i => i.UserData?.LastPlayedDate ?? DateTimeOffset.MinValue)
                        : ordered.ThenBy(i => i.UserData?.LastPlayedDate ?? DateTimeOffset.MinValue);
                    break;
                case "parentindexnumber":
                    ordered = desc
                        ? ordered.ThenByDescending(i => i.ParentIndexNumber ?? 0)
                        : ordered.ThenBy(i => i.ParentIndexNumber ?? 0);
                    break;
                case "indexnumber":
                    ordered = desc
                        ? ordered.ThenByDescending(i => i.IndexNumber ?? 0)
                        : ordered.ThenBy(i => i.IndexNumber ?? 0);
                    break;
                case "sortname":
                    ordered = desc
                        ? ordered.ThenByDescending(i => i.SortName ?? i.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                        : ordered.ThenBy(i => i.SortName ?? i.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase);
                    break;
            }
        }
        if (desc && key.Length == 1 && string.Equals(key[0], "SortName", StringComparison.OrdinalIgnoreCase))
            return items.OrderByDescending(i => i.SortName ?? i.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        return ordered;
    }

    public QueryResultBaseItemDto GetResumeItems(int startIndex, int limit)
    {
        var list = _items.Values
            .Where(i => i.IsFolder != true && i.Type != "Audio" &&
                        (i.UserData?.PlaybackPositionTicks ?? 0) > 0 && i.UserData?.Played != true)
            .OrderByDescending(i => i.UserData?.LastPlayedDate ?? DateTimeOffset.MinValue)
            .ToList();
        return new QueryResultBaseItemDto
        {
            Items = list.Skip(startIndex).Take(limit).ToList(),
            TotalRecordCount = list.Count
        };
    }

    public QueryResultBaseItemDto GetNextUp(int limit)
    {
        var list = _items.Values
            .Where(i => i.Type == "Episode" && (i.UserData?.Played ?? false) == false)
            .OrderBy(i => i.SeriesId).ThenBy(i => i.ParentIndexNumber).ThenBy(i => i.IndexNumber)
            .GroupBy(i => i.SeriesId)
            .Select(g => g.First())
            .Take(limit)
            .ToList();
        return new QueryResultBaseItemDto { Items = list, TotalRecordCount = list.Count };
    }

    public List<BaseItemDto> GetLatestItems(int limit)
    {
        var list = new List<BaseItemDto>();
        foreach (var id in new[] { "mv-03", "mv-17", "mv-12", "ep-sr-05-1-1", "mv-16", "ep-sr-02-1-1", "mv-10" })
        {
            if (_items.TryGetValue(id, out var item) && list.Count < limit) list.Add(item);
        }
        return list;
    }

    public List<ContentSection> GetHomeSections()
    {
        var result = new List<ContentSection>();
        foreach (var section in _sections)
        {
            result.Add(new ContentSection
            {
                Id = section.Id,
                Name = section.Name,
                CustomName = section.Name,
                SectionType = section.SectionType,
                CollectionType = section.CollectionType,
                ParentId = section.ParentId,
                ParentItem = section.ParentItem,
                ImageType = "Backdrop",
                ScrollDirection = ScrollDirection.Horizontal
            });
        }
        return result;
    }

    public QueryResultBaseItemDto GetSectionItems(string sectionId, int limit)
    {
        var section = _sections.FirstOrDefault(s => string.Equals(s.Id, sectionId, StringComparison.OrdinalIgnoreCase));
        if (section is null) return new QueryResultBaseItemDto { Items = new List<BaseItemDto>(), TotalRecordCount = 0 };
        var items = section.ItemIds.Select(GetItem).Where(i => i is not null).Take(limit > 0 ? limit : int.MaxValue)
            .Cast<BaseItemDto>().ToList();
        return new QueryResultBaseItemDto { Items = items, TotalRecordCount = items.Count };
    }

    public bool SetFavorite(string itemId, bool favorite)
    {
        var item = GetItem(itemId);
        if (item is null) return false;
        item.UserData ??= new UserItemDataDto { ItemId = item.Id, Key = item.Id, ServerId = ServerId };
        item.UserData.IsFavorite = favorite;
        return true;
    }

    public bool SetPlayed(string itemId, bool played)
    {
        var item = GetItem(itemId);
        if (item is null) return false;
        item.UserData ??= new UserItemDataDto { ItemId = item.Id, Key = item.Id, ServerId = ServerId };
        item.UserData.Played = played;
        if (played)
        {
            item.UserData.PlaybackPositionTicks = 0;
            item.UserData.PlayedPercentage = null;
            item.UserData.LastPlayedDate = DateTimeOffset.UtcNow;
        }
        return true;
    }

    public BaseItemDto? GetFullItem(string itemId)
    {
        var item = GetItem(itemId);
        if (item is null) return null;
        if (item.IsFolder == true) return item;
        item.MediaSources = BuildMediaSources(item);
        item.MediaStreams = item.MediaSources[0].MediaStreams;
        item.Path = item.MediaSources[0].Path;
        item.Container = item.MediaSources[0].Container;
        item.VideoCodec = "h264";
        item.AudioCodec = "aac";
        var videoStream = item.MediaStreams?.FirstOrDefault(s => s.Type == MediaStreamType.Video);
        item.Width = videoStream?.Width;
        item.Height = videoStream?.Height;
        item.Size = item.MediaSources[0].Size;
        if (item.Chapters is null)
        {
            // Demo playback uses a generated 90-second local clip; chapter
            // positions match that real duration so markers and chapter seeks
            // line up with the timeline.
            item.Chapters = new List<ChapterInfo>
            {
                new() { ChapterIndex = 0, Name = "Opening", StartPositionTicks = 0 },
                new() { ChapterIndex = 1, Name = "Act One", StartPositionTicks = 30 * TimeSpan.TicksPerSecond },
                new() { ChapterIndex = 2, Name = "Act Two", StartPositionTicks = 60 * TimeSpan.TicksPerSecond }
            };
        }
        if (item.People is null && item.Type is "Movie" or "Series")
        {
            item.People = new List<BaseItemPerson>
            {
                new() { Name = "Mara Ellison", Role = "Lead", Type = PersonType.Actor },
                new() { Name = "Jonah Reyes", Role = "Co-star", Type = PersonType.Actor },
                new() { Name = "Iris Tan", Type = PersonType.Director },
                new() { Name = "Owen Kessler", Type = PersonType.Writer }
            };
            item.Studios = new List<NameLongIdPair> { new() { Name = "Aurora Demo Studios", Id = 1 } };
            item.ProviderIds = new ProviderIdDictionary { ["Tmdb"] = item.Id };
        }
        return item;
    }

    public MediaSourceInfo BuildMediaSource(BaseItemDto item)
    {
        var duration = item.RunTimeTicks ?? TimeSpan.FromMinutes(42).Ticks;
        var minutes = Math.Max(1, (int)Math.Ceiling(TimeSpan.FromTicks(duration).TotalMinutes));
        var isAudio = string.Equals(item.MediaType, "Audio", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(item.Type, "Audio", StringComparison.OrdinalIgnoreCase);
        // Deterministic demo-only metadata so storage filtering and hierarchy
        // can be exercised against the in-process demo Emby server.
        var hash = Math.Abs((item.Id ?? string.Empty).GetHashCode());
        var (width, height, label, mbPerMinute, bitrate) = (hash % 4) switch
        {
            0 => (3840, 2160, "4K H264", 210, 28_000_000),
            1 => (1920, 1080, "1080p H264", 85, 8_000_000),
            2 => (1280, 720, "720p H264", 38, 2_500_000),
            _ => (720, 480, "SD H264", 14, 1_200_000)
        };
        var container = isAudio ? "mp3" : "mkv";
        var size = isAudio ? (long)minutes * 1_600_000 + (hash % 7) * 100_000
                           : (long)minutes * mbPerMinute * 1024 * 1024 + (hash % 97) * 1_000_000;
        var extension = isAudio ? "mp3" : "mkv";
        var libraryFolder = item.Id?.StartsWith("ep-", StringComparison.OrdinalIgnoreCase) == true
            ? "TV Shows"
            : item.Id?.StartsWith("mu-", StringComparison.OrdinalIgnoreCase) == true ||
              item.Id?.StartsWith("so-", StringComparison.OrdinalIgnoreCase) == true
                ? "Music"
                : item.Id?.StartsWith("vm-", StringComparison.OrdinalIgnoreCase) == true
                    ? "Cinema Vault"
                    : "Movies";
        var safeSeries = string.IsNullOrWhiteSpace(item.SeriesName)
            ? (item.Genres?.FirstOrDefault() ?? "Feature")
            : item.SeriesName!;
        var subfolder = item.Type == "Episode"
            ? $"{SanitizeDemoName(safeSeries)}/Season {item.ParentIndexNumber ?? 1}"
            : isAudio
                ? SanitizeDemoName(item.Album ?? safeSeries)
                : SanitizeDemoName(safeSeries);
        var path = $"/media/demo/{libraryFolder}/{subfolder}/{SanitizeDemoName(item.Name ?? item.Id ?? "item")}.{extension}";

        var streams = new List<MediaStream>();
        if (!isAudio)
        {
            streams.Add(new MediaStream
            {
                Index = 0, Type = MediaStreamType.Video, Codec = "h264", Width = width, Height = height,
                AverageFrameRate = 24f, RealFrameRate = 24f, BitRate = bitrate,
                DisplayTitle = label, IsDefault = true, AspectRatio = "16:9"
            });
        }
        streams.Add(new MediaStream
        {
            Index = 1, Type = MediaStreamType.Audio, Codec = isAudio ? "mp3" : "aac",
            Channels = 2, Language = "eng", DisplayTitle = "English", IsDefault = true,
            BitRate = isAudio ? 192_000 : 128_000
        });
        return new MediaSourceInfo
        {
            Id = item.Id,
            ItemId = item.Id,
            Name = isAudio ? "Demo Audio" : "Demo " + label,
            Container = container,
            Path = path,
            RunTimeTicks = duration,
            SupportsDirectPlay = true,
            SupportsDirectStream = true,
            SupportsTranscoding = false,
            Type = MediaSourceType.Default,
            Protocol = MediaProtocol.File,
            Bitrate = isAudio ? 192_000 : bitrate,
            Size = size,
            IsRemote = false,
            MediaStreams = streams
        };
    }

    /// <summary>Deterministic process-independent hash for demo metadata (never used for security).</summary>
    private static int StableDemoHash(string? value)
    {
        var hash = 17;
        foreach (var c in value ?? string.Empty) hash = unchecked(hash * 31 + c);
        return Math.Abs(hash);
    }

    private static string SanitizeDemoName(string value)
    {
        var chars = value.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray();
        return new string(chars).Trim('_');
    }

    public List<MediaSourceInfo> BuildMediaSources(BaseItemDto item) => new() { BuildMediaSource(item) };
}

public sealed class DemoSection
{
    public DemoSection(string id, string name, string sectionType, List<string> itemIds,
        string? parentId, BaseItemDto? parentItem, string? collectionType)
    {
        Id = id;
        Name = name;
        SectionType = sectionType;
        ItemIds = itemIds;
        ParentId = parentId;
        ParentItem = parentItem;
        CollectionType = collectionType;
    }

    public string Id { get; }
    public string Name { get; }
    public string SectionType { get; }
    public List<string> ItemIds { get; }
    public string? ParentId { get; }
    public BaseItemDto? ParentItem { get; }
    public string? CollectionType { get; }
}

/// <summary>Parsed query parameters for the demo item endpoint.</summary>
public sealed class DemoItemQuery
{
    public string? ParentId { get; set; }
    public bool? Recursive { get; set; }
    public int? StartIndex { get; set; }
    public int? Limit { get; set; }
    public string? SortBy { get; set; }
    public string? SortOrder { get; set; }
    public string? SearchTerm { get; set; }
    public bool? IsPlayed { get; set; }
    public bool? IsFavorite { get; set; }
    public string? Genres { get; set; }
    public string? Years { get; set; }
    public string? Ids { get; set; }
    public string? Filters { get; set; }
    public List<string> Types { get; } = new();
    public List<string> ExcludeTypes { get; } = new();
    public List<string> MediaTypes { get; } = new();
}
