# Navigation Audit Report — Emby External Launcher

**Date:** 2026-12-23
**Scope:** Windows WPF desktop shell (`src/EmbyLauncher.App`), navigation state, history/Back,
Home ↔ Library ↔ Collections ↔ Folder flows, floating navbar, and playback entry/exit.
**Method:** Static inspection of the current source tree, comparison with
`EMBY Theater APP REA Invastigation Docs/03-Application-Navigation.md`, `04-Design-System.md`,
and `glassomorphism.md`. Runtime verification follows in Phase 5.

> Read-only reference documentation was not modified.

---

## 1. Existing architecture

### 1.1 Shell and page host

- `src/EmbyLauncher.App/App.xaml.cs` creates every view **once** at startup and stores them in
  `App.Views` (`SetupView`, `DashboardView`, `LibraryView`, `DetailsView`, `ServerView`,
  `PlayersView`, `DiagnosticsView`, `SettingsView`, `SearchView`, `RemoteView`) – lines 83–107.
- `MainWindow.xaml` hosts the active page with a single
  `<ContentControl Content="{Binding CurrentView}"/>` (line 88). There is no frame/journal,
  no URL router and no navigation service abstraction.
- Page switching is implemented directly in `MainViewModel.Navigate(AppPage page, bool loadLibraries = true)`
  (`ViewModels/AppViewModels.cs`, lines 526–601):
  - selects a cached view instance via `GetView<T>()`;
  - calls page-specific load methods (`Dashboard.LoadAsync()`, `Library.LoadAsync()`,
    `SettingsVm.LoadSectionAsync()`, `Remote.Refresh()`, …);
  - sets `_currentPage`, raises active-flag properties and runs a 180 ms opacity fade.
- Active navbar flags are derived properties (`IsHomeActive`, `IsLibrariesActive`,
  `IsSearchActive`, `IsSettingsActive`, lines 352–360).

### 1.2 Library / container navigation

- `LibraryViewModel` (`ViewModels/CatalogViewModels.cs`, lines 994–1889) keeps:
  - `_path` – a stack of `BaseItemDto` library root → … → current folder;
  - `_currentFolder` – current parent for item queries;
  - `Breadcrumbs` (`LibraryCrumb`) rendered as clickable crumbs in `LibraryView.xaml` (lines 189–212);
  - `LibraryCommands`: `OpenLibraryCommand` → `OpenLibraryOrContainerAsync`;
    `OpenItemCommand` → `OpenItemAsync`; `BackCommand`; `HomeCommand`; `NavigateBreadcrumbCommand`;
    `SelectedLibrary` setter → `OpenLibrary(value.Item)`.
- Entry points into the Library page are scattered across `MainViewModel`
  (`OpenLibraryAsync`, `OpenLibraryContainerAsync`, `ShowLibraryRoot`), `DashboardViewModel`
  (`OpenLibraryCommand`, `OpenSectionAsync`, `OpenItemCommand`), `SearchViewModel`
  (`OpenItemCommand`/`OpenDetailsAsync`), `DetailsViewModel`, `LibraryViewModel` itself and
  `ContextMenuBehavior`. There is no shared navigation coordinator.

### 1.3 Back / history

- The only Back UI is the `← Back` button inside `LibraryView.xaml` (line 215) bound to
  `LibraryViewModel.BackCommand` (lines 1287–1295).
- `BackCommand` only pops `_path` while `_path.Count > 1`; `CanGoBack` is `_path.Count > 1`
  (line 1146). It never leaves the Library page.
- The `Home` toolbar button in `LibraryView` is labelled “Libraries” and calls
  `LibraryViewModel.HomeCommand` → `ShowRootAsync()` (the Libraries root).
- The default keyboard shortcut `"Back"` (`Alt+Left`, `Models/Settings.cs`) is bound by
  `ShortcutService.ResolveCommand` to `main.Library.BackCommand` only
  (`Services/ShortcutService.cs`, lines 31–38). It does nothing on Home, Search, Settings,
  player pages, or when the Library is at its root.
- No global history stack exists anywhere in the app.

### 1.4 Playback entry / exit

- Media cards call `MainViewModel.PlayItemAsync` → `PlayVideoAsync`
  (`AppViewModels.cs`, lines 183–219) which calls `Navigate(AppPage.VideoPlayer)` and then
  `VideoPlayerVm.OpenAsync(...)`.
- Video/audio player Back/Esc/Stop call `CloseAsync()` / `StopAndCloseAsync()`
  (`PlayerViewModels.cs`, lines 1382–1398) which **always** call `_main.Navigate(AppPage.Dashboard)`.
- The mini video bar `OpenVideoPlayerCommand` (`AppViewModels.cs`, lines 460–467) also jumps
  to the player without recording where the user came from.

### 1.5 Floating navbar (`MainWindow.xaml`)

- `BottomNavPill` (lines 196–272): bottom-center, `Margin="0,0,0,18"`, `CornerRadius=32`,
  `Padding=9,8`, `Panel.ZIndex=20`, dark layered glass gradient (`NavPillBrush`), 1 px rim
  (`NavPillBorderBrush`), inner highlight layer, `DropShadowEffect` (blur 36, depth 10).
- Items: Home, Libraries, Search | Settings | account avatar. Each uses `NavPillButton`
  (`Themes/DarkTheme.xaml`, lines 57–152) with hover fade (140 ms), green active capsule
  (`NavPillActiveBrush`), green underline dot with green glow, keyboard focus ring, and a
  disabled state for unauthenticated use.
- `NavPillButton` active state is driven by `Tag="{Binding IsHomeActive}"` etc.; the pill is
  hidden while `IsChromeVisible` is false (Setup/onboarding and immersive video player).
- Content areas reserve bottom space for the pill: Dashboard/DashboardView (118 px spacer),
  Library scroll `Padding="26,2,26,118"`, Search results `Margin="0,0,0,118"`,
  Details root `Margin="0,0,0,118"`.
- Mini player and persistent video mini-bar float at `Margin="…,94"` (just above the pill).
- Top-right window controls capsule and Dashboard hero identity capsule float over content.
- No real backdrop blur: WPF has no `backdrop-filter` for a small element; the pill uses
  layered translucent gradients, rim highlight and shadow (documented in `glassomorphism.md`).

---

## 2. Page hierarchy

```
Setup (onboarding / server sign-in / re-auth)      [no nav chrome]
└─ On connected ─────────────────────────────────────────────────────────────┐
                                                                            ▼
Home (Dashboard)  ── hero + server sections (libraries, movies, TV, collections)
 │  ├─ section heading (library / collection / list) ──► Libraries
 │  ├─ library tile ────────────────────────────────────► Library (specific library)
 │  ├─ collection / series / season / folder tile ──────► Library container
 │  └─ playable media tile ─────────────────────────────► VideoPlayer / AudioPlayer
 ├─ Libraries (nav pill) ──► Library page
 │      ├─ Libraries root (all library tiles)
 │      ├─ Library root ──► Folder ──► Subfolder (arbitrary depth, breadcrumbs, paging)
 │      ├─ Series ──► Season ──► Episode
 │      └─ BoxSet collection (CollectionFolder / BoxSet) ──► items
 ├─ Search ──► playable → player; container → Library container
 ├─ Settings (section center: General, Display, Home Screen, Playback, Users, Server, Remote, Players, Diagnostics)
 ├─ VideoPlayer (immersive) ──► Esc/Back → currently always Home
 ├─ AudioPlayer ──► Back → currently always Home
 └─ Remote
```

`DetailsView` / `DetailsViewModel` exist but are deliberately hidden
(`MainViewModel.IsDetailsPageEnabled => false`; `ShowDetails` logs and ignores; line 655–661).

---

## 3. Navigation flow (observed in source)

| Flow | Current implementation | Result |
|---|---|---|
| Home → Libraries (nav pill) | `NavigateLibrariesCommand` → `Navigate(Libraries)` → `Library.LoadAsync()` → `EnsureViewsAsync(autoOpenFirst:true)` | **Opens the first library automatically**, skipping the Libraries root. |
| Home → Libraries (section heading "My Libraries") | `OpenSectionAsync` → `ShowLibraryRoot()` → `ShowRootAsync()` | Correct root listing, but no history recorded. |
| Home → Individual library | `OpenLibraryAsync(target)` → `Navigate(Libraries, loadLibraries:false)` → `Library.OpenLibrary(target)` | Opens the requested library. |
| Home → Collection tile / series | `OpenLibraryContainerAsync(item)` → `Navigate(Libraries, loadLibraries:false)` → `Library.OpenContainerAsync(item)` | Reconstructs `[owning library, item]` path and loads children. |
| Collection heading (e.g. "Action Collection") | `HomeSectionNavigation.ResolveLibraryTarget` can only resolve a **library**, not a BoxSet/collection item | Heading opens the owning library (or Libraries root), not the collection. |
| Library → Folder / Subfolder | `OpenItemAsync` → `OpenContainerAsync` for folders/containers | Pushes `_path`, loads children, breadcrumbs rebuild. |
| Library → Home | Nav pill `Home` → `Navigate(Dashboard)` | `Dashboard.LoadAsync()` (30 s TTL) runs; Library state remains in memory. |
| Media card → Playback | `PlayItemAsync` → `Navigate(VideoPlayer)` + `OpenAsync` | Works. Player Back always goes to Dashboard, not the originating page. |
| Library Back | `LibraryViewModel.BackCommand` | Pops `_path` if depth > 1; otherwise disabled. |
| Player Back / Esc | `VideoPlayerViewModel.CloseAsync()` → `_main.Navigate(Dashboard)` | **Always Home**; loses Library/Search origin. |
| Keyboard Back (`Alt+Left`) | `ShortcutService` → `Library.BackCommand` | Only works inside a nested Library folder. |

---

## 4. Back-navigation behaviour (verified problems)

1. **Back cannot leave the Library page.** Disabled at library root and at the Libraries root.
   Home → Library → Back does nothing instead of returning Home.
2. **No page-level history.** Nothing records Home → Library, Search → Library, or
   Library → Home → Back.
3. **Playback exit discards origin.** Every `CloseAsync`/`StopAndCloseAsync` forces Dashboard.
   A user opening a movie from a library folder returns to Home.
4. **Global keyboard Back is scoped to one ViewModel.** `Alt+Left` resolves to
   `Library.BackCommand` even when on Home, Search, Settings or a player.
5. **Switching libraries overwrites context.** The `SelectedLibrary` combo swaps `_path` to the
   new library; Back has no memory of the previous library.
6. **Repeated back/forward navigation reloads.** Every re-entry into Libraries calls
   `Library.LoadAsync()`; navigating to the same folder re-queries the server and rebuilds
   tiles. Scroll position is lost when `Items` is cleared.
7. **No scroll/state restoration.** `LibraryScrollViewer` offset is never saved; Dashboard
   content is rebuilt when the TTL expires (Sections cleared/re-added) which resets scroll.

---

## 5. Navbar audit

| Aspect | Finding |
|---|---|
| Position | Bottom-center floating glass pill, 18 px above the client bottom. Content-first shell: no sidebar/header. |
| Dimensions | Height ≈ 62 px (46 px buttons + 8 px padding + border); width ≈ 550 px at default. Four labelled buttons + account avatar + 2 dividers. |
| Active state | Green translucent capsule (`#2E6CCF65`), green border, green glowing underline dot; foreground switches to `NavPillTextBrush`. Correctly reflects the current `AppPage` (Libraries stays lit for Details, but Details is hidden). |
| Hover | 140 ms opacity fade on translucent hover capsule; icon/text brightens. |
| Pressed | No dedicated pressed visual on nav buttons (only active/hover/focus). |
| Focus | `IsKeyboardFocused` shows 1.2 px Emby-green ring. No `AutomationProperties.Name` on icon-only/segmented controls. |
| Animation | 140–160 ms opacity storyboards; no transform/motion; otherwise restrained. |
| Transparency / blur | Layered gradient glass + inner rim + drop shadow; no native blur (WPF limitation). |
| Content relationship | Pages reserve ~118 px bottom clearance; pill does not cover final rows. Mini bar sits at 94 px above bottom and can overlap content not scrolled to the end. |
| Obstruction / layout shifts | No layout shifts (floating overlay, fixed margin). At `MinWidth=960` the pill fits comfortably. |
| Missing | No Back affordance outside Library; no visible history feedback; no motion on activation beyond opacity; no accessible names for buttons. |

---

## 6. Verified problems summary

| ID | Problem | Severity | Location |
|---|---|---|---|
| NAV-01 | Nav pill “Libraries” auto-opens the first library instead of the Libraries overview | High | `CatalogViewModels.cs` `EnsureViewsAsync(autoOpenFirst:true)`, `AppViewModels.cs:535-538` |
| NAV-02 | No centralized navigation history; Back only exists inside Library nested folders | High | `AppViewModels.cs`, `CatalogViewModels.cs:1287-1295` |
| NAV-03 | Back disabled at Library root instead of returning to previous destination | High | `CatalogViewModels.cs:1146` |
| NAV-04 | Player exit always navigates to Dashboard, losing origin page/scroll | High | `PlayerViewModels.cs:1382-1398` |
| NAV-05 | Global Back shortcut bound only to Library | Medium | `Services/ShortcutService.cs:31-38` |
| NAV-06 | Re-entering a folder/library always re-queries and rebuilds tiles; scroll lost | Medium | `CatalogViewModels.cs` `LoadItemsCoreAsync`, `LoadAsync`, `OpenContainerAsync` |
| NAV-07 | Collection headings resolve only to a library, not the corresponding BoxSet/collection | High | `HomeSectionNavigation.cs`, `CatalogViewModels.cs` `OpenSectionAsync` |
| NAV-08 | Switching libraries discards previous library context (no back memory) | Medium | `CatalogViewModels.cs` `OpenContainerAsync` |
| NAV-09 | Home scroll and Library scroll are not preserved on navigation | Medium | `LibraryView.xaml.cs`, `DashboardView.xaml.cs` |
| NAV-10 | Navbar lacks pressed feedback, consistent focus visuals for icon buttons, and automation names | Low | `MainWindow.xaml`, `DarkTheme.xaml` |
| NAV-11 | Details page hidden; direct playback works, but `DetailsViewModel.BackToLibraryCommand` would bypass history if re-enabled | Low | `CatalogViewModels.cs:1969`, `AppViewModels.cs:655-661` |
| NAV-12 | Library breadcrumb/back state not preserved when returning from Home/Search/Settings | High | `AppViewModels.cs` `Navigate`, `CatalogViewModels.cs` |

---

## 7. Relevant source files

- `src/EmbyLauncher.App/App.xaml.cs` (startup, view creation, session restore)
- `src/EmbyLauncher.App/MainWindow.xaml` / `.xaml.cs` (shell, floating nav pill, chrome)
- `src/EmbyLauncher.App/Themes/DarkTheme.xaml` (`NavPill*` tokens & `NavPillButton`)
- `src/EmbyLauncher.App/Themes/GlassTheme.xaml`
- `src/EmbyLauncher.App/ViewModels/AppViewModels.cs` (`MainViewModel`, navigation commands)
- `src/EmbyLauncher.App/ViewModels/CatalogViewModels.cs` (`DashboardViewModel`, `LibraryViewModel`, `SearchViewModel`, `DetailsViewModel`)
- `src/EmbyLauncher.App/ViewModels/HomeSectionNavigation.cs`
- `src/EmbyLauncher.App/ViewModels/PlayerViewModels.cs` (player open/close navigation)
- `src/EmbyLauncher.App/Views/DashboardView.xaml(.cs)`, `LibraryView.xaml(.cs)`, `SearchView.xaml`, `Shared.xaml`
- `src/EmbyLauncher.App/Services/ShortcutService.cs`, `Services/ContextMenuBehavior.cs`
- `src/EmbyLauncher.Core/Services/ConnectionManager.cs`, `EmbyApiClient.cs`, `PlaybackManager.cs`
- `src/EmbyLauncher.Core/Models/Settings.cs` (default shortcuts, display/home preferences)
- Reference: `EMBY Theater APP REA Invastigation Docs/03-Application-Navigation.md`, `04-Design-System.md`, `glassomorphism.md`

---

## 8. Recommended improvements (mapped to requirements)

### A. Centralized navigation coordination (NAV-02, NAV-03, NAV-08, NAV-12)
- Add a navigation history stack to `MainViewModel` (`NavigationLocation` entries with page,
  title and optional Library location snapshot), with `GoBackAsync()`, `CanGoBack`, and
  `BackCommand`.
- Route every page switch through `Navigate(..., recordHistory: true)`; page-specific entry
  points (nav pill, Home headings/tiles, Search, context menu, playback) record history
  consistently.
- Add `LibraryLocationSnapshot` (path item IDs/refs, selected library, page index, scroll
  offset) captured when leaving Libraries and restored on Back/forward entry.
- Back algorithm:
  - Subfolder → parent folder (internal path pop);
  - Folder → Library root (internal path pop);
  - Library root → previous Library location if libraries were switched, else previous page
    (Home, Search, Settings…);
  - Playback → originating page with its state;
  - Home/Search/Settings → previous history entry.
- Bind global `Back` shortcut to `MainViewModel.BackCommand`; keep Library's own Back button in
  sync with the same logic.

### B. Library context and caching (NAV-01, NAV-06, NAV-09)
- Nav pill “Libraries” shows the **Libraries root** overview; individual libraries open through
  tiles, the library selector, or Home entries.
- Cache folder results (tiles, paging, filters, scroll offset) per library path during the
  session; Back and re-entry restore from cache instead of re-querying; explicit Refresh clears
  the cache.
- Preserve Library and Home scroll offsets across page switches; restore Library breadcrumb,
  selected library and paging accurately.
- Keep the library selector combo working with history recording.

### C. Home & collection navigation (NAV-07)
- Resolve section headings to the most specific destination:
  - library section → that library (or Libraries root for “My Libraries”);
  - collection section (e.g. “Action Collection”) → the matching BoxSet container;
  - list sections (Continue Watching / Recently Added / Favorites / Recommended) → their
    matching library or container.
- Seed `HomeSectionNavigation` with server `ParentItem` metadata and known collections so
  collection headings open the collection itself. Spoof-proof fallback to the existing library
  resolution.
- Keep direct playback for media tiles (no intermediate Details page).

### D. Playback navigation (NAV-04)
- Record origin when entering Video/Audio player; Back/Esc/Stop returns to the previous
  location (restoring library folder/scroll) and only falls back to Home when history is empty.
- Keep the mini video bar’s “Open player” history-aware.

### E. Navbar polish (NAV-10)
- Preserve the floating bottom-center glass pill concept and tokens.
- Add a subtle pressed state, refined hover motion (opacity + restrained scale), slightly
  brighter active capsule/glow, and descriptive `AutomationProperties.Name`/`HelpText` for
  accessible navigation.
- Add a compact “Back” affordance only where it fits the content-first design (Library
  toolbar already has one; ensure it reflects global history).
- Keep bottom clearance so the pill never hides content.

### F. Demo Mode isolation (Phase 3 prerequisite)
- Add a Debug-only (`DEV_BUILD`) entry gated by environment variable `EMBY_DEMO_MODE=1`;
  redirect storage to a temporary demo data directory, start an in-process loopback demo Emby
  server (127.0.0.1) and connect the real `EmbyApiClient`/ViewModels to it.
- Production authentication, saved profiles and real server connections remain untouched when
  the variable is absent. Provide a simple way to exit demo mode (launch normally).

---

## 9. Prioritized implementation plan

| Priority | Step | Files (expected) |
|---|---|---|
| P0 | Audit report (this document) | `NAVIGATION_AUDIT_REPORT.md` |
| P0 | Central history + global Back + origin-aware player exit | `AppViewModels.cs`, `PlayerViewModels.cs`, `ShortcutService.cs` |
| P0 | Library root navigation, path history, folder-state cache, scroll restoration | `CatalogViewModels.cs`, `LibraryView.xaml(.cs)`, `MainWindow.xaml` |
| P0 | Collection/section heading destination resolution | `HomeSectionNavigation.cs`, `CatalogViewModels.cs` |
| P1 | Demo Mode: isolated storage, loopback demo server, generated content/artwork, direct Home launch, identifiable Demo state, exit path | new `Services/Demo/*`, `App.xaml.cs`, `ConnectionManager.cs`, `EmbyApiClient.cs` |
| P1 | Navbar polish + accessibility | `MainWindow.xaml`, `DarkTheme.xaml` |
| P1 | Home scroll preservation and hero/Demo badge | `DashboardView.xaml(.cs)`, `CatalogViewModels.cs` |
| P2 | Build Debug, launch demo, run UIA interaction + visual QA + regressions | `artifacts/debug/EmbyLauncher.App.exe` |
| P2 | Update this report with implementation + test evidence, update `Development Timeline.md` | docs |

**Exit criteria:** demo launches straight to populated Home; Home → Library root → Folder →
Subfolder → Back chain returns correctly through Library → previous destination; collection
headings open their collection; repeated forward/back navigation reuses cached content and
restores scroll; navbar active/hover/focus/pressed states verified; player Back returns to
origin; production auth untouched.
