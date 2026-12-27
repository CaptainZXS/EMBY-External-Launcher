using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Emby.ApiClient.Model;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.Tests;

/// <summary>
/// Pure and behavioural checks for playback ordering (Sequential / Random /
/// Date Edited), order-preserving queue navigation, in-player queue filter
/// navigation and repeated Timeline Sync switches. No desktop window is
/// opened and no media is started.
/// </summary>
public static class PlaybackNavigationTests
{
    public static void Run(StorageCheck check)
    {
        RunOrderingChecks(check);
        RunFilteredNavigationChecks(check);
        RunSuppliedQueueChecks(check);
        RunTimelineSequenceChecks(check);
        RunPreferencePersistenceChecks(check);
        RunSourceWiringChecks(check);
        RunLayoutSmoke(check);
        RunLibraryIntegrationChecks(check);
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMs = 8000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(25);
        }
        return condition();
    }

    private static void RunLibraryIntegrationChecks(StorageCheck check)
    {
        try
        {
            if (System.Windows.Application.Current is null)
            {
                var app = new System.Windows.Application();
                app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/EmbyLauncher.App;component/Themes/DarkTheme.xaml")
                });
                app.Resources["MediaMetadataVisibility"] = System.Windows.Visibility.Visible;
                app.Resources["PosterTileWidth"] = 164.0;
            }
            var root = Path.Combine(Path.GetTempPath(), "emby-launcher-tests",
                "playback-library-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            using var stub = new LibraryProtocolStub();
            var logger = new AppLogger(Path.Combine(root, "logs"));
            var settings = new SettingsManager(logger, root);
            settings.Current.Performance.LibraryPageSize = 2;
            var profile = new ServerProfile
            {
                Id = "lib-profile", Name = "Library Stub", Url = stub.Url,
                ServerId = LibraryProtocolStub.ServerId, UserId = LibraryProtocolStub.UserId,
                AuthMethod = AuthMethod.ApiKey, RememberCredentials = false
            };
            settings.AddOrUpdateProfile(profile);
            var prefs = settings.GetLibraryPreferences(profile, LibraryProtocolStub.ServerId, LibraryProtocolStub.UserId);
            prefs.SortBy = "SortName";
            prefs.SortOrder = "Ascending";
            prefs.PlaybackSort = "Sequential";
            prefs.FilterType = "All";
            prefs.PlayedFilter = "All";
            settings.Save();

            using var connection = new ConnectionManager(settings, logger);
            var views = new object[]
            {
                new EmbyLauncher.App.Views.SetupView(),
                new EmbyLauncher.App.Views.DashboardView(),
                new EmbyLauncher.App.Views.LibraryView(),
                new EmbyLauncher.App.Views.DetailsView(),
                new EmbyLauncher.App.Views.ServerView(),
                new EmbyLauncher.App.Views.PlayersView(),
                new EmbyLauncher.App.Views.DiagnosticsView(),
                new EmbyLauncher.App.Views.SettingsView(),
                new EmbyLauncher.App.Views.SearchView(),
                new EmbyLauncher.App.Views.RemoteView()
            };
            EmbyLauncher.App.App.Views.Clear();
            foreach (var view in views) EmbyLauncher.App.App.Views.Add(view);
            var main = new EmbyLauncher.App.ViewModels.MainViewModel(
                logger, settings, connection,
                (EmbyLauncher.App.Views.SetupView)views[0],
                (EmbyLauncher.App.Views.DashboardView)views[1],
                (EmbyLauncher.App.Views.LibraryView)views[2],
                (EmbyLauncher.App.Views.DetailsView)views[3],
                (EmbyLauncher.App.Views.ServerView)views[4],
                (EmbyLauncher.App.Views.PlayersView)views[5],
                (EmbyLauncher.App.Views.DiagnosticsView)views[6],
                (EmbyLauncher.App.Views.SettingsView)views[7],
                (EmbyLauncher.App.Views.SearchView)views[8],
                (EmbyLauncher.App.Views.RemoteView)views[9],
                new EmbyLauncher.App.Views.ServerSetupView(), new EmbyLauncher.App.Views.ServerDashboardView());
            var auth = connection.ConnectAsync(profile, "lib-token").GetAwaiter().GetResult();
            if (!auth.Success)
            {
                check("Library playback ordering integration connects to the Emby protocol stub",
                    false, auth.Error);
                return;
            }
            main.Library.LoadAsync().GetAwaiter().GetResult();
            var library = main.Library.Libraries.FirstOrDefault();
            if (library is null)
            {
                check("Library playback ordering integration loads the library", false, "no library loaded");
                return;
            }
            main.Library.OpenLibrary(library.Item).GetAwaiter().GetResult();

            // Sequential: visual page order and the full playback queue match the source order.
            main.Library.EnsurePlaybackCollectionLoadedAsync().GetAwaiter().GetResult();
            var sequentialQueue = main.Library.PlayableVideoItems().Select(i => i.Name).ToList();
            var sequentialPage = main.Library.Items.Select(t => t.Name).ToList();
            main.Library.PageIndex = 1;
            main.Library.LoadItemsAsync().GetAwaiter().GetResult();
            var sequentialPage2 = main.Library.Items.Select(t => t.Name).ToList();
            check("Sequential queue follows the original folder order across pages",
                sequentialQueue.SequenceEqual(new[] { "Alpha", "Bravo", "Charlie", "Delta", "Echo" }) &&
                sequentialPage.SequenceEqual(new[] { "Alpha", "Bravo" }) &&
                sequentialPage2.SequenceEqual(new[] { "Charlie", "Delta" }) &&
                main.Library.PageCount == 3,
                $"queue={string.Join(",", sequentialQueue)} p1={string.Join(",", sequentialPage)} p2={string.Join(",", sequentialPage2)}");

            // Date Edited: newest modified first in both the visual list and the queue.
            main.Library.PlaybackSort = "Date Edited";
            var editedLoaded = WaitUntil(() => !main.Library.IsLoading &&
                main.Library.Items.Count > 0 && main.Library.Items[0].Name == "Echo");
            main.Library.EnsurePlaybackCollectionLoadedAsync().GetAwaiter().GetResult();
            var editedQueue = main.Library.PlayableVideoItems().Select(i => i.Name).ToList();
            var editedPage = main.Library.Items.Select(t => t.Name).ToList();
            main.Library.PageIndex = 1;
            main.Library.LoadItemsAsync().GetAwaiter().GetResult();
            var editedPage2 = main.Library.Items.Select(t => t.Name).ToList();
            check("Date Edited sorts by most recent modification in the visual list and playback queue",
                editedLoaded &&
                editedQueue.SequenceEqual(new[] { "Echo", "Bravo", "Charlie", "Alpha", "Delta" }) &&
                editedPage.SequenceEqual(new[] { "Echo", "Bravo" }) &&
                editedPage2.SequenceEqual(new[] { "Charlie", "Alpha" }) &&
                settings.GetLibraryPreferences(profile, LibraryProtocolStub.ServerId,
                    LibraryProtocolStub.UserId).PlaybackSort == "Date Edited",
                $"queue={string.Join(",", editedQueue)} p1={string.Join(",", editedPage)} p2={string.Join(",", editedPage2)}");

            // Random: one seeded permutation drives the visual pages and the queue identically, with no repeats.
            main.Library.PlaybackSort = "Random";
            var randomLoaded = WaitUntil(() => !main.Library.IsLoading &&
                main.Library.Items.Count == 2);
            main.Library.EnsurePlaybackCollectionLoadedAsync().GetAwaiter().GetResult();
            var randomQueue = main.Library.PlayableVideoItems().Select(i => i.Name).ToList();
            var randomPage = main.Library.Items.Select(t => t.Name).ToList();
            main.Library.PageIndex = 1;
            main.Library.LoadItemsAsync().GetAwaiter().GetResult();
            var randomPage2 = main.Library.Items.Select(t => t.Name).ToList();
            var randomPage3Source = randomQueue.Skip(4).ToList();
            main.Library.PageIndex = 2;
            main.Library.LoadItemsAsync().GetAwaiter().GetResult();
            var randomPage3 = main.Library.Items.Select(t => t.Name).ToList();
            check("Random order has no repeats and drives both visuals and Next/Previous queue",
                randomLoaded && randomQueue.Count == 5 &&
                randomQueue.Distinct().Count() == 5 &&
                randomPage.SequenceEqual(randomQueue.Take(2)) &&
                randomPage2.SequenceEqual(randomQueue.Skip(2).Take(2)) &&
                randomPage3.SequenceEqual(randomPage3Source) &&
                settings.GetLibraryPreferences(profile, LibraryProtocolStub.ServerId,
                    LibraryProtocolStub.UserId).PlaybackSort == "Random",
                $"queue={string.Join(",", randomQueue)} p1={string.Join(",", randomPage)} p2={string.Join(",", randomPage2)} p3={string.Join(",", randomPage3)}");

            // Filters must reconnect to the collection and therefore to the playback queue.
            main.Library.SelectedPlayedFilter = "Favorites";
            var filteredLoaded = WaitUntil(() => !main.Library.IsLoading &&
                main.Library.Items.Count == 1 && main.Library.Items[0].Name == "Bravo");
            main.Library.EnsurePlaybackCollectionLoadedAsync().GetAwaiter().GetResult();
            var filteredQueue = main.Library.PlayableVideoItems().Select(i => i.Name).ToList();
            check("Library filters apply to the actual collection and the playback queue",
                filteredLoaded && filteredQueue.SequenceEqual(new[] { "Bravo" }) &&
                settings.GetLibraryPreferences(profile, LibraryProtocolStub.ServerId,
                    LibraryProtocolStub.UserId).PlayedFilter == "Favorites",
                $"filteredLoaded={filteredLoaded}, queue={string.Join(",", filteredQueue)}");

            // Preferences survive a fresh settings manager (application restart).
            var reloaded = new SettingsManager(logger, root);
            var persisted = reloaded.GetLibraryPreferences(profile, LibraryProtocolStub.ServerId,
                LibraryProtocolStub.UserId);
            check("Library ordering and filters persist to settings for application restart",
                persisted.PlaybackSort == "Random" && persisted.PlayedFilter == "Favorites" &&
                persisted.SortBy == "SortName" && persisted.SortOrder == "Ascending");
        }
        catch (Exception ex)
        {
            check("Library playback ordering integration checks execute", false, ex.ToString());
        }
    }

    private static void RunLayoutSmoke(StorageCheck check)
    {
        try
        {
            if (System.Windows.Application.Current is null)
            {
                var app = new System.Windows.Application();
                app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/EmbyLauncher.App;component/Themes/DarkTheme.xaml")
                });
                app.Resources["MediaMetadataVisibility"] = System.Windows.Visibility.Visible;
                app.Resources["PosterTileWidth"] = 164.0;
            }
            var root = Path.Combine(Path.GetTempPath(), "emby-launcher-tests",
                "playback-layout-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var logger = new AppLogger(Path.Combine(root, "logs"));
            var settings = new SettingsManager(logger, root);
            using var connection = new EmbyLauncher.Core.Services.ConnectionManager(settings, logger);
            var views = new object[]
            {
                new EmbyLauncher.App.Views.SetupView(),
                new EmbyLauncher.App.Views.DashboardView(),
                new EmbyLauncher.App.Views.LibraryView(),
                new EmbyLauncher.App.Views.DetailsView(),
                new EmbyLauncher.App.Views.ServerView(),
                new EmbyLauncher.App.Views.PlayersView(),
                new EmbyLauncher.App.Views.DiagnosticsView(),
                new EmbyLauncher.App.Views.SettingsView(),
                new EmbyLauncher.App.Views.SearchView(),
                new EmbyLauncher.App.Views.RemoteView()
            };
            EmbyLauncher.App.App.Views.Clear();
            foreach (var view in views) EmbyLauncher.App.App.Views.Add(view);
            var main = new EmbyLauncher.App.ViewModels.MainViewModel(
                logger, settings, connection,
                (EmbyLauncher.App.Views.SetupView)views[0],
                (EmbyLauncher.App.Views.DashboardView)views[1],
                (EmbyLauncher.App.Views.LibraryView)views[2],
                (EmbyLauncher.App.Views.DetailsView)views[3],
                (EmbyLauncher.App.Views.ServerView)views[4],
                (EmbyLauncher.App.Views.PlayersView)views[5],
                (EmbyLauncher.App.Views.DiagnosticsView)views[6],
                (EmbyLauncher.App.Views.SettingsView)views[7],
                (EmbyLauncher.App.Views.SearchView)views[8],
                (EmbyLauncher.App.Views.RemoteView)views[9],
                new EmbyLauncher.App.Views.ServerSetupView(), new EmbyLauncher.App.Views.ServerDashboardView());
            main.Library.PlaybackSort = "Random";
            main.Library.PlaybackSort = "Date Edited";
            var libraryView = (System.Windows.FrameworkElement)views[2];
            libraryView.Measure(new System.Windows.Size(1280, 820));
            libraryView.Arrange(new System.Windows.Rect(0, 0, 1280, 820));
            libraryView.UpdateLayout();
            check("Library page lays out with the Sort By control and order options",
                main.Library.PlaybackSortOptions.Length == 3 &&
                main.Library.PlaybackSort == "Date Edited",
                main.Library.PlaybackSort);
        }
        catch (Exception ex)
        {
            check("Library page lays out with the Sort By control and order options", false, ex.Message);
        }
    }

    private static BaseItemDto Item(string id, string name, DateTimeOffset? modified = null,
        DateTimeOffset? created = null, string type = "Movie", bool folder = false) => new()
    {
        Id = id,
        Name = name,
        Type = type,
        MediaType = "Video",
        IsFolder = folder,
        DateModified = modified,
        DateCreated = created
    };

    private static void RunOrderingChecks(StorageCheck check)
    {
        check("Sort By exposes the three required modes",
            PlaybackOrdering.Options.SequenceEqual(new[] { "Sequential", "Random", "Date Edited" }) &&
            PlaybackOrdering.Normalize("Sequential") == "Sequential" &&
            PlaybackOrdering.Normalize("random") == "Random" &&
            PlaybackOrdering.Normalize("DateEdited") == "Date Edited" &&
            PlaybackOrdering.Normalize("date edited") == "Date Edited" &&
            PlaybackOrdering.Normalize(null) == "Sequential" &&
            PlaybackOrdering.Normalize("unknown") == "Sequential" &&
            PlaybackOrdering.Parse("Random") == PlaybackSortMode.Random &&
            PlaybackOrdering.Parse("Date Edited") == PlaybackSortMode.DateEdited);

        var sequentialInput = new List<BaseItemDto>
        {
            Item("a", "Alpha"), Item("b", "Bravo"), Item("c", "Charlie"), Item("a", "Alpha duplicate")
        };
        var sequential = PlaybackOrdering.Order(sequentialInput, PlaybackSortMode.Sequential);
        check("Sequential keeps the original library/folder order and removes duplicate IDs",
            sequential.Select(i => i.Id).SequenceEqual(new[] { "a", "b", "c" }) &&
            sequential[0].Name == "Alpha");

        var edited = PlaybackOrdering.Order(new List<BaseItemDto>
        {
            Item("old", "Old", modified: new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            Item("newest", "Newest", modified: new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero)),
            Item("created-only", "Created fallback", created: new DateTimeOffset(2024, 9, 1, 0, 0, 0, TimeSpan.Zero)),
            Item("middle", "Middle", modified: new DateTimeOffset(2024, 12, 1, 0, 0, 0, TimeSpan.Zero)),
            Item("unknown", "Unknown date"),
            Item("tie-a", "Tie A", modified: new DateTimeOffset(2024, 12, 1, 0, 0, 0, TimeSpan.Zero))
        }, PlaybackSortMode.DateEdited);
        check("Date Edited orders by most recently modified media first with safe fallbacks",
            edited.Select(i => i.Id).SequenceEqual(new[]
            {
                "newest", "middle", "tie-a", "created-only", "old", "unknown"
            }),
            string.Join(",", edited.Select(i => i.Id)));

        var randomSource = Enumerable.Range(0, 24)
            .Select(n => Item("r" + n, "Random " + n))
            .ToList();
        var shuffledA = PlaybackOrdering.Order(randomSource, PlaybackSortMode.Random, seed: 42);
        var shuffledB = PlaybackOrdering.Order(randomSource, PlaybackSortMode.Random, seed: 42);
        var shuffledC = PlaybackOrdering.Order(randomSource, PlaybackSortMode.Random, seed: 43);
        check("Random uses a seeded shuffle without repetitions or missing items",
            shuffledA.Count == randomSource.Count &&
            shuffledA.Select(i => i.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == randomSource.Count &&
            shuffledA.Select(i => i.Id).OrderBy(id => id, StringComparer.Ordinal).SequenceEqual(
                randomSource.Select(i => i.Id).OrderBy(id => id, StringComparer.Ordinal)) &&
            shuffledA.Select(i => i.Id).SequenceEqual(shuffledB.Select(i => i.Id)) &&
            !shuffledA.Select(i => i.Id).SequenceEqual(shuffledC.Select(i => i.Id)),
            string.Join(",", shuffledA.Take(6).Select(i => i.Id)));

        var randomWithDuplicates = PlaybackOrdering.Order(
            randomSource.Concat(randomSource.Take(4)), PlaybackSortMode.Random, seed: 7);
        check("Random never repeats items even when the source lists duplicates",
            randomWithDuplicates.Count == randomSource.Count &&
            randomWithDuplicates.Select(i => i.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == randomSource.Count);

        var parallel = new List<string>[8];
        Parallel.For(0, parallel.Length, i =>
        {
            parallel[i] = PlaybackOrdering.Order(randomSource, PlaybackSortMode.Random, seed: 123)
                .Select(x => x.Id).ToList();
        });
        check("Random ordering is deterministic under concurrent calls",
            parallel.All(list => list.SequenceEqual(parallel[0])));
    }

    private static void RunFilteredNavigationChecks(StorageCheck check)
    {
        var queue = new List<BaseItemDto>
        {
            Item("ep1", "Episode One"),
            Item("mv1", "Movie Two"),
            Item("ep2", "Episode Three"),
            Item("mv2", "Movie Four"),
            Item("ep3", "Episode Five"),
            Item("mv3", "Movie Six")
        };
        var filtered = PlaybackOrdering.FilterByTitle(queue, "Episode");
        check("Queue title filter preserves original order and includes only matches",
            filtered.Select(i => i.Id).SequenceEqual(new[] { "ep1", "ep2", "ep3" }) &&
            PlaybackOrdering.FilterByTitle(queue, "  ").Count == queue.Count);

        check("Filtered Previous/Next follows the filtered order without repeating",
            PlaybackQueueNavigator.Navigate(queue, "ep1", 1, "Episode")?.Id == "ep2" &&
            PlaybackQueueNavigator.Navigate(queue, "ep2", 1, "Episode")?.Id == "ep3" &&
            PlaybackQueueNavigator.Navigate(queue, "ep3", 1, "Episode") is null &&
            PlaybackQueueNavigator.Navigate(queue, "ep3", -1, "Episode")?.Id == "ep2" &&
            PlaybackQueueNavigator.Navigate(queue, "ep1", -1, "Episode") is null);

        check("Filtered navigation from a hidden current item targets the nearest visible neighbour",
            PlaybackQueueNavigator.Navigate(queue, "mv1", 1, "Episode")?.Id == "ep2" &&
            PlaybackQueueNavigator.Navigate(queue, "mv1", -1, "Episode")?.Id == "ep1" &&
            PlaybackQueueNavigator.Navigate(queue, "mv2", 1, "Episode")?.Id == "ep3" &&
            PlaybackQueueNavigator.Navigate(queue, "mv2", -1, "Episode")?.Id == "ep2" &&
            PlaybackQueueNavigator.Navigate(queue, "mv3", 1, "Episode") is null &&
            PlaybackQueueNavigator.Navigate(queue, "mv3", -1, "Episode")?.Id == "ep3" &&
            PlaybackQueueNavigator.Navigate(queue, "ep1", 1, "No such title") is null);

        check("Unfiltered queue navigation stays strict and never wraps around",
            PlaybackQueueNavigator.Navigate(queue, "mv3", 1) is null &&
            PlaybackQueueNavigator.Navigate(queue, "ep1", -1) is null &&
            PlaybackQueueNavigator.Navigate(queue, "ep2", 1)?.Id == "mv2" &&
            PlaybackQueueNavigator.Navigate(queue, "missing", 1) is null);
    }

    private static void RunSuppliedQueueChecks(StorageCheck check)
    {
        var shuffledOrder = new List<BaseItemDto>
        {
            Item("c", "Charlie"), Item("a", "Alpha"), Item("b", "Bravo", type: "Episode"),
            Item("folder", "Container", folder: true), Item("audio", "Song", type: "Audio")
        };
        // Audio item is still Video media type in this fixture helper; make it audio explicitly.
        shuffledOrder[4].MediaType = "Audio";
        var current = Item("b", "Bravo", type: "Episode");
        var preserved = PlaybackQueueNavigator.TryPreserveSuppliedQueue(shuffledOrder, current, out var queue);
        check("Caller-supplied queue order is preserved exactly for Previous/Next",
            preserved && queue.Select(i => i.Id).SequenceEqual(new[] { "c", "a", "b" }) &&
            PlaybackQueueNavigator.Adjacent(queue, "a", 1)?.Id == "b" &&
            PlaybackQueueNavigator.Adjacent(queue, "b", -1)?.Id == "a");

        var withCurrent = new List<BaseItemDto> { Item("x", "X"), Item("y", "Y") };
        var addedCurrent = Item("z", "Z");
        var preservedWithCurrent = PlaybackQueueNavigator.TryPreserveSuppliedQueue(withCurrent, addedCurrent, out var q2);
        check("Supplied queue still includes the current item for navigation",
            preservedWithCurrent && q2.Select(i => i.Id).SequenceEqual(new[] { "x", "y", "z" }) &&
            PlaybackQueueNavigator.Adjacent(q2, "y", 1)?.Id == "z");

        check("Missing supplied queue signals fallback to folder/series resolution",
            !PlaybackQueueNavigator.TryPreserveSuppliedQueue(null, current, out _) &&
            !PlaybackQueueNavigator.TryPreserveSuppliedQueue(Array.Empty<BaseItemDto>(), current, out _));
    }

    private static void RunTimelineSequenceChecks(StorageCheck check)
    {
        const long Minute = TimeSpan.TicksPerMinute;
        var durations = new[] { 30 * Minute, 10 * Minute, 45 * Minute, 5 * Minute };

        // Forward through four videos, preserving 50% each step, then back.
        var position = 15 * Minute;
        var index = 0;
        var forwardTargets = new List<long>();
        for (var step = 0; step < durations.Length - 1; step++)
        {
            position = PlaybackPositionSync.CalculateSeekTarget(position, durations[index], durations[index + 1]);
            index++;
            forwardTargets.Add(position);
        }
        var backwardTargets = new List<long>();
        for (var step = durations.Length - 1; step > 0; step--)
        {
            position = PlaybackPositionSync.CalculateSeekTarget(position, durations[index], durations[index - 1]);
            index--;
            backwardTargets.Add(position);
        }
        check("Repeated Next then Previous across different durations preserves percentage in both directions",
            forwardTargets.SequenceEqual(new[] { 5 * Minute, 225 * Minute / 10, 25 * Minute / 10 }) &&
            backwardTargets.SequenceEqual(new[] { 225 * Minute / 10, 5 * Minute, 15 * Minute }) &&
            position == 15 * Minute,
            $"forward={string.Join(",", forwardTargets)} back={string.Join(",", backwardTargets)}");

        var rng = new Random(20261224);
        var allValid = true;
        var worstFractionError = 0.0;
        var currentDuration = (long)(rng.Next(20, 180) * Minute);
        var currentMs = rng.NextDouble() * 0.96;
        var currentPos = (long)(currentDuration * currentMs);
        for (var i = 0; i < 200; i++)
        {
            var targetDuration = (long)(rng.Next(20, 180) * Minute);
            var expectedFraction = PlaybackPositionSync.CaptureFraction(currentPos, currentDuration);
            var target = PlaybackPositionSync.CalculateSeekTarget(currentPos, currentDuration, targetDuration);
            if (target < 0 || target >= targetDuration)
            {
                allValid = false;
                break;
            }
            var actualFraction = target / (double)targetDuration;
            worstFractionError = Math.Max(worstFractionError, Math.Abs(actualFraction - expectedFraction));
            currentDuration = targetDuration;
            currentPos = target;
        }
        check("Repeated mixed-duration percentage switches stay inside every new duration",
            allValid && worstFractionError < 0.01, $"worstError={worstFractionError:0.00000}");

        check("Unknown or invalid durations and fractions fall back safely",
            PlaybackPositionSync.CalculateSeekTarget(5 * Minute, 10 * Minute, 0) == 0 &&
            PlaybackPositionSync.CalculateSeekTarget(5 * Minute, 0, 10 * Minute) == 0 &&
            PlaybackPositionSync.CalculateTargetTicks(double.NaN, 10 * Minute) == 0 &&
            PlaybackPositionSync.CalculateTargetTicks(double.PositiveInfinity, 10 * Minute) == 0 &&
            PlaybackPositionSync.CaptureFraction(0, 10 * Minute) == 0 &&
            PlaybackPositionSync.ClampSeekTarget(10 * Minute, 10 * Minute) == 10 * Minute - TimeSpan.TicksPerSecond);
    }

    private static void RunPreferencePersistenceChecks(StorageCheck check)
    {
        var root = Path.Combine(Path.GetTempPath(), "emby-launcher-tests",
            "playback-prefs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var logger = new AppLogger(Path.Combine(root, "logs"));
            var settings = new SettingsManager(logger, root);
            var profileA = new ServerProfile { Id = "pa", ServerId = "server-a", UserId = "user-a" };
            var profileB = new ServerProfile { Id = "pb", ServerId = "server-b", UserId = "user-b" };
            var prefsA = settings.GetLibraryPreferences(profileA, "server-a", "user-a");
            prefsA.FilterType = "Movies";
            prefsA.PlayedFilter = "Favorites";
            prefsA.Genre = "Drama";
            prefsA.Year = "2024";
            prefsA.SortBy = "ProductionYear";
            prefsA.SortOrder = "Descending";
            prefsA.PlaybackSort = "Date Edited";
            var prefsB = settings.GetLibraryPreferences(profileB, "server-b", "user-b");
            prefsB.PlaybackSort = "Random";
            var save = settings.Save();
            check("Library filters and Sort By mode save with the current schema version",
                save.Success && settings.Current.Version == "4" &&
                AppSettings.CurrentSettingsSchemaVersion == 4, save.Error);

            var reloaded = new SettingsManager(logger, root);
            var restoredA = reloaded.GetLibraryPreferences(profileA, "server-a", "user-a");
            var restoredB = reloaded.GetLibraryPreferences(profileB, "server-b", "user-b");
            check("Selected sorting mode and filter preferences restore after application restart",
                restoredA.FilterType == "Movies" && restoredA.PlayedFilter == "Favorites" &&
                restoredA.Genre == "Drama" && restoredA.Year == "2024" &&
                restoredA.SortBy == "ProductionYear" && restoredA.SortOrder == "Descending" &&
                restoredA.PlaybackSort == "Date Edited" &&
                restoredB.PlaybackSort == "Random" && restoredB.FilterType == "All");

            // Legacy v3 settings migrate additively without losing existing values.
            var legacyDir = Path.Combine(root, "legacy-v3");
            Directory.CreateDirectory(legacyDir);
            File.WriteAllText(Path.Combine(legacyDir, "settings.json"), """
                {
                  "Version": "3",
                  "Playback": { "TimelineSync": false, "WheelNavigationEnabled": false }
                }
                """);
            var legacy = new SettingsManager(logger, legacyDir);
            var legacyPrefs = legacy.GetLibraryPreferences(profileA, "server-a", "user-a");
            check("v3 configuration migrates to v4 with default library preferences and preserved playback settings",
                legacy.Current.Version == "4" &&
                legacyPrefs.PlaybackSort == "Sequential" &&
                legacyPrefs.FilterType == "All" &&
                !legacy.Current.Playback.TimelineSync &&
                !legacy.Current.Playback.WheelNavigationEnabled);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    private static void RunSourceWiringChecks(StorageCheck check)
    {
        var playerXaml = ReadRepoFile("src", "EmbyLauncher.App", "Views", "VideoPlayerView.xaml");
        var playerCode = ReadRepoFile("src", "EmbyLauncher.App", "Views", "VideoPlayerView.xaml.cs");
        var playerVm = ReadRepoFile("src", "EmbyLauncher.App", "ViewModels", "PlayerViewModels.cs");
        var libraryVm = ReadRepoFile("src", "EmbyLauncher.App", "ViewModels", "CatalogViewModels.cs");
        var libraryXaml = ReadRepoFile("src", "EmbyLauncher.App", "Views", "LibraryView.xaml");
        var dtos = ReadRepoFile("src", "EmbyLauncher.Core", "Models", "Dtos.cs");
        var settings = ReadRepoFile("src", "EmbyLauncher.Core", "Models", "Settings.cs");
        var settingsManager = ReadRepoFile("src", "EmbyLauncher.Core", "Services", "SettingsManager.cs");

        check("Player has invisible centered left/right Previous/Next edge zones with hover overlay",
            playerXaml.Contains("x:Name=\"PreviousEdgeZone\"") &&
            playerXaml.Contains("x:Name=\"NextEdgeZone\"") &&
            playerXaml.Contains("x:Name=\"EdgeNavZones\"") &&
            playerXaml.Contains("VerticalAlignment=\"Center\"") &&
            playerXaml.Contains("x:Key=\"PlayerEdgeNavZone\"") &&
            playerXaml.Contains("x:Name=\"HoverOverlay\"") &&
            playerXaml.Contains("Opacity=\"0\"") &&
            playerXaml.Contains("IsEnabled=\"{Binding CanPreviousVideo}\"") &&
            playerXaml.Contains("IsEnabled=\"{Binding CanNextVideo}\"") &&
            playerXaml.Contains("ToolTip=\"{Binding PreviousVideoOverlayToolTip}\"") &&
            playerXaml.Contains("ToolTip=\"{Binding NextVideoOverlayToolTip}\"") &&
            playerXaml.Contains("Click=\"OnPreviousEdgeClick\"") &&
            playerXaml.Contains("Click=\"OnNextEdgeClick\"") &&
            !playerXaml.Contains("PreviousVideoOverlayButton") &&
            !playerXaml.Contains("NextVideoOverlayButton"));

        check("Edge zone clicks invoke the existing Previous/Next commands safely",
            playerCode.Contains("OnPreviousEdgeClick") &&
            playerCode.Contains("OnNextEdgeClick") &&
            playerCode.Contains("_vm.PreviousVideoCommand.Execute(null)") &&
            playerCode.Contains("_vm.NextVideoCommand.Execute(null)") &&
            playerCode.Contains("_vm.HasOpenMenu") &&
            playerCode.Contains("_vm.HasError"));

        check("Player preserves supplied queue order and filters the actual navigation queue",
            playerVm.Contains("PlaybackQueueNavigator.TryPreserveSuppliedQueue") &&
            playerVm.Contains("PlaybackQueueNavigator.Navigate(_queue, _item.Id, delta,") &&
            playerVm.Contains("PlaybackOrdering.FilterByTitle(_queue, QueueFilterText)") &&
            playerVm.Contains("_canLazyResolveQueue") &&
            playerVm.Contains("_ = UpdateAdjacentStateAsync();") &&
            playerVm.Contains("IsTimelineSyncEnabled ? CaptureCurrentProgressFraction() : null"));

        check("Library adds Sort By beneath the date-related filter and applies it to queue order",
            libraryXaml.Contains("YearFilter") &&
            libraryXaml.Contains("Text=\"Sort By\"") &&
            libraryXaml.Contains("ItemsSource=\"{Binding PlaybackSortOptions}\"") &&
            libraryXaml.Contains("SelectedItem=\"{Binding PlaybackSort}\"") &&
            libraryXaml.IndexOf("YearFilter", StringComparison.Ordinal) <
                libraryXaml.IndexOf("PlaybackSortOptions", StringComparison.Ordinal) &&
            libraryVm.Contains("public string[] PlaybackSortOptions => PlaybackOrdering.Options;") &&
            libraryVm.Contains("public string PlaybackSort") &&
            libraryVm.Contains("PlaybackOrdering.Order(all, sortMode, _playbackOrderSeed)") &&
            libraryVm.Contains("EnsurePlaybackCollectionLoadedAsync()") &&
            libraryVm.Contains("_orderedCollection") &&
            libraryVm.Contains("CreateItemsQuery(PageIndex * PageSize, PageSize)") &&
            libraryVm.Contains("await _main.PlayItemAsync(item, false, PlayableVideoItems(), context);") &&
            libraryVm.Contains("await _main.PlayItemAsync(tile.Item, false, PlayableVideoItems(), context);"));

        check("Library filter and playback sort preferences are persisted per account",
            libraryVm.Contains("LoadLibraryPreferences()") &&
            libraryVm.Contains("PersistLibraryPreferences()") &&
            libraryVm.Contains("GetLibraryPreferences") &&
            settings.Contains("public LibraryBrowsingPreferences Library") &&
            settings.Contains("public sealed class LibraryBrowsingPreferences") &&
            settings.Contains("CurrentSettingsSchemaVersion = 4") &&
            settingsManager.Contains("GetLibraryPreferences") &&
            dtos.Contains("DateModified"));

        check("Existing timeline-sync and queue filter wiring remains intact",
            playerXaml.Contains("x:Name=\"TimelineSyncToggle\"") &&
            playerXaml.Contains("NextVideoStartText") &&
            playerXaml.Contains("PreviousVideoStartText") &&
            playerXaml.Contains("x:Name=\"QueueFilterPanel\"") &&
            playerVm.Contains("public bool IsTimelineSyncEnabled") &&
            playerVm.Contains("Playback.TimelineSync") &&
            playerVm.Contains("ResolvePlaybackQueueAsync") &&
            playerVm.Contains("GoPreviousVideoAsync") &&
            playerVm.Contains("GoNextVideoAsync"));
    }

    private static string ReadRepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string root = Environment.CurrentDirectory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EmbyExternalLauncher.slnx")))
            {
                root = dir.FullName;
                break;
            }
            dir = dir.Parent;
        }
        return File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));
    }
}

/// <summary>
/// Loopback Emby protocol stub used by the Library ordering integration checks.
/// It serves a small movie library with real BaseItemDto shapes and filtering.
/// </summary>
internal sealed class LibraryProtocolStub : IDisposable
{
    public const string ServerId = "lib-stub-server";
    public const string UserId = "lib-stub-user";
    public const string LibraryId = "lib-movies";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly StubHttpServer _server;
    private readonly List<BaseItemDto> _items = new();

    public string Url => _server.Url;

    public LibraryProtocolStub()
    {
        DateTimeOffset Stamp(int year, int month, int day) => new(year, month, day, 12, 0, 0, TimeSpan.Zero);
        void Add(string id, string name, DateTimeOffset created, DateTimeOffset modified, bool played, bool favorite)
        {
            _items.Add(new BaseItemDto
            {
                Id = id, Name = name, SortName = name, Type = "Movie", MediaType = "Video",
                IsFolder = false, ParentId = LibraryId, ProductionYear = 2020,
                RunTimeTicks = TimeSpan.FromMinutes(90).Ticks,
                DateCreated = created, DateModified = modified,
                UserData = new UserItemDataDto
                {
                    ItemId = id, Key = id, ServerId = ServerId, Played = played, IsFavorite = favorite
                }
            });
        }
        Add("m1", "Alpha", Stamp(2024, 1, 1), Stamp(2024, 1, 2), played: false, favorite: false);
        Add("m2", "Bravo", Stamp(2024, 2, 1), Stamp(2025, 5, 1), played: true, favorite: true);
        Add("m3", "Charlie", Stamp(2024, 3, 1), Stamp(2024, 8, 1), played: false, favorite: false);
        Add("m4", "Delta", Stamp(2024, 4, 1), Stamp(2023, 1, 1), played: false, favorite: false);
        Add("m5", "Echo", Stamp(2024, 5, 1), Stamp(2025, 6, 1), played: false, favorite: false);
        _server = new StubHttpServer(Route);
    }

    private UserDto User => new()
    {
        Id = UserId, Name = "Library Tester", ServerId = ServerId,
        Policy = new UserPolicy
        {
            IsAdministrator = true, EnableContentDeletion = true,
            EnableMediaPlayback = true, EnableAllFolders = true
        }
    };

    private (int Status, string ContentType, string Body) Route(string method, string path,
        string query, Dictionary<string, string> headers, string body)
    {
        string Json(object value) => JsonSerializer.Serialize(value, JsonOptions);
        var q = ParseQuery(query);

        if (path.Equals("/System/Info/Public", StringComparison.OrdinalIgnoreCase))
            return (200, "application/json", Json(new PublicSystemInfo
            {
                Id = ServerId, ServerName = "Library Stub", Version = "4.10.3.0"
            }));
        if (path.Equals("/System/Info", StringComparison.OrdinalIgnoreCase))
            return (200, "application/json", Json(new SystemInfo
            {
                Id = ServerId, ServerName = "Library Stub", Version = "4.10.3.0",
                OperatingSystemDisplayName = "Stub"
            }));
        if (path.Equals("/Users/Query", StringComparison.OrdinalIgnoreCase))
            return (200, "application/json", Json(new QueryResultUserDto
            {
                Items = new List<UserDto> { User }, TotalRecordCount = 1
            }));
        if (path.Equals("/Users/" + UserId, StringComparison.OrdinalIgnoreCase))
            return (200, "application/json", Json(User));
        if (path.Equals("/Users/" + UserId + "/Views", StringComparison.OrdinalIgnoreCase))
            return (200, "application/json", Json(new QueryResultBaseItemDto
            {
                Items = new List<BaseItemDto>
                {
                    new()
                    {
                        Id = LibraryId, Name = "Movies", Type = "CollectionFolder",
                        CollectionType = "movies", IsFolder = true
                    }
                },
                TotalRecordCount = 1
            }));
        if (path.Equals("/Sessions", StringComparison.OrdinalIgnoreCase))
            return (200, "application/json", "[]");
        if (path.Equals("/Users/" + UserId + "/Items", StringComparison.OrdinalIgnoreCase))
        {
            string? Get(string key) => q.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
                ? value : null;
            var parent = Get("ParentId");
            IEnumerable<BaseItemDto> source = _items;
            if (!string.IsNullOrWhiteSpace(parent))
                source = source.Where(i => string.Equals(i.ParentId, parent, StringComparison.OrdinalIgnoreCase));
            if (Get("SearchTerm") is { } term)
                source = source.Where(i => (i.Name ?? string.Empty)
                    .Contains(term, StringComparison.OrdinalIgnoreCase));
            if (Get("IncludeItemTypes") is { } types)
            {
                var wanted = types.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                source = source.Where(i => wanted.Contains(i.Type ?? string.Empty));
            }
            if (Get("IsPlayed") is { } playedText && bool.TryParse(playedText, out var played))
                source = source.Where(i => (i.UserData?.Played ?? false) == played);
            if (Get("IsFavorite") is { } favoriteText && bool.TryParse(favoriteText, out var favorite))
                source = source.Where(i => (i.UserData?.IsFavorite ?? false) == favorite);
            if (Get("Genres") is { } genres)
            {
                var wanted = genres.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                source = source.Where(i => wanted.Count == 0);
            }
            if (Get("Years") is { } years)
            {
                var wanted = years.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(y => int.TryParse(y, out var v) ? v : -1).ToHashSet();
                source = source.Where(i => i.ProductionYear is { } year && wanted.Contains(year));
            }
            var sortBy = Get("SortBy") ?? "SortName";
            var descending = string.Equals(Get("SortOrder") ?? "Ascending", "Descending",
                StringComparison.OrdinalIgnoreCase);
            var ordered = sortBy.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault()?.ToLowerInvariant() switch
            {
                "datecreated" => descending
                    ? source.OrderByDescending(i => i.DateCreated ?? DateTimeOffset.MinValue)
                    : source.OrderBy(i => i.DateCreated ?? DateTimeOffset.MinValue),
                "productionyear" => descending
                    ? source.OrderByDescending(i => i.ProductionYear ?? 0)
                    : source.OrderBy(i => i.ProductionYear ?? 0),
                _ => descending
                    ? source.OrderByDescending(i => i.SortName ?? i.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    : source.OrderBy(i => i.SortName ?? i.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            };
            var list = ordered.ToList();
            var start = int.TryParse(Get("StartIndex"), out var startIndex) ? Math.Max(0, startIndex) : 0;
            var limit = int.TryParse(Get("Limit"), out var limitValue) && limitValue > 0 ? limitValue : list.Count;
            var page = list.Skip(start).Take(limit).ToList();
            return (200, "application/json", Json(new QueryResultBaseItemDto
            {
                Items = page, TotalRecordCount = list.Count
            }));
        }
        return (404, "application/json", "{}");
    }

    private static Dictionary<string, string> ParseQuery(string raw)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in raw.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            result[Uri.UnescapeDataString(pair[0])] = pair.Length > 1 ? Uri.UnescapeDataString(pair[1]) : string.Empty;
        }
        return result;
    }

    public void Dispose() => _server.Dispose();
}
