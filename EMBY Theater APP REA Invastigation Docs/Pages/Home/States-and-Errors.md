# Home — States and Errors

Evidence: `[SRC-WEB]` (`hometab.js`, `apiclient.js`, `app.js` route flags); `[RUNTIME]` not
obtained for authenticated Home; current launcher behavior from `Progess.md` and source review.

## State matrix

| State | Reference (web) behavior | Current launcher behavior | Gap / required action |
| --- | --- | --- | --- |
| Initial load | Splash/app shell already shown; Home route loads tab controller, fetches `getCurrentUser`, then sections | `DashboardViewModel.LoadIfStaleAsync` runs on navigation; TTL cache (`HomeCacheSeconds` default 30) and in-flight dedupe; parallel section queries | Verify placeholder/skeleton shown while first load runs; current `Progess.md` B says visible refresh/loading state is missing |
| Loading sections | Cards render as data arrives per section; section controller can load items lazily/independently (`sectionscontroller`); images load asynchronously | `IsBusy` set during `LoadCoreAsync`; sections populated at end; poster placeholders while artwork loads (G.4) | Add per-section loading indicators and keep placeholders; avoid blank page |
| Empty library (no user views) | Server returns no sections or empty `userviews`; no cards displayed (section hidden, `[INFERRED]`) | Empty section text explains why no content (to be verified in `DashboardView`) | Show an onboarding-empty state ("No libraries found on this server"); keep sections explicit |
| Empty individual section | Section with zero items is omitted/empty (web `sectionscontroller` behavior `[INFERRED]`) | Section may show "Nothing here yet" text | Define consistent empty copy per section type |
| Error loading sections | `getCurrentUser` failure triggers app-level error/auth handling; section fetch rejection handled by base tab (not fully read) | `ErrorText` set; sections may clear on reload (Progess F.6); no retry button | Add error state with Retry command; preserve last good sections; distinguish offline vs server error |
| Network offline / unreachable | API client fetch rejects; connection manager may try alternate addresses and emit status; UI shows message | `ConnectionStatus.ServerUnreachable` / `ConnectionError`; `MainViewModel` status | Show connection banner + Retry/Reconnect on Home; don't wipe cached dashboard |
| 401 / auth expired | `Unauthorized` handling in API client; app returns to login | `ConnectionManager` sets `AuthenticationRequired` on `Unauthorized`; WebSocket 401 not yet wired (`Progess.md` B) | Wire WS AccessDenied; route to Setup/re-auth on Home |
| Refresh | Route `canRefresh`/pull-to-refresh; `Refresh` command re-fetches server sections and items | `DashboardViewModel.RefreshAsync(force: true)`; Refresh command in UI (per A.5) | Ensure refresh shows progress, dedupes in-flight, resets TTL; no double fetch on connect |
| Selected item / focus | Focus manager remembers focused card; TV push-down preview shows item info; selected item opens details/plays | WPF focus/selection per ListBox; selected item command | Ensure focus restored after returning from Details/Playback; context menu works on focused item |
| User switch | Drawer "Change User"/`User` button → startup user selection; Home reloads for new user | `DashboardViewModel.AvailableUsers`/`SelectUser` command; `MainViewModel` calls `OnConnectedAsync` → re-navigate | Verify cached sections cleared on user change (`Progess.md` A.6 says cache per user/server invalidated) |
| Server switch | Drawer "Change Server" → server select; new API client and Home data | MainWindow sidebar Disconnect/reconnect; profiles | Clear dashboard cache/views on server switch |
| Persistence | Home layout comes from server user home sections; local app settings for TV mode/focus preview | `HomeScreenSettings` local toggles/order/limit/hidden libraries in `settings.json` | Persist Favorites tab state if added; keep local prefs applied without restart (`Progess.md` B gap) |
| Promo info cache | `lastappinfopresent5` app setting; 48 h TTL (`1728e5` ms) | Launcher has no promo (by design) | Skip |
| App close/exit | Electron prompts "Are you ready to exit Emby?" (observed in authenticated runtime DOM text before we stopped; includes Exit / Change Server / Change User / Sign Out / Sleep / Shutdown) | `GeneralSettings.ConfirmBeforeExit` exists (not wired per unused fields?) | Wire confirm-before-exit if desired; no sleep/shutdown |

## Error text and classification

- Use existing `AuthIssue` classification (`EmbyApiClient.Classify`) so 401 → re-auth,
  403 → permission, timeout/DNS → offline, unknown → generic with details logged (redacted).
- Toast notifications: `DashboardViewModel` errors should not be only inline red text; follow
  `NotificationPreferences` (connection/playback/server status toggles exist).
- No fabricated data: never keep stale sample items as if live. The current launcher already
  follows this rule; cached data may be shown only with a stale/refresh indicator if offline.

## Implementation Blueprint for Emby External Launcher

- **View state properties on `DashboardViewModel`:** `IsLoading` (first load), `IsRefreshing`
  (manual refresh with existing data), `ErrorText`, `HasError`, `IsEmpty`, `LastLoadedAt`
  (optional), `ActiveServerName`, `ActiveUserName`. Expose `RefreshCommand` with
  `CanExecute = !IsLoading`.
- **View (DashboardView.xaml):** overlay a subtle progress ring at top while loading; keep
  placeholders per poster; an `ErrorBanner` with Retry; an empty-state panel when no sections have
  items; no error clearing of existing items on refresh failure.
- **Services:** `ConnectionManager.StatusChanged` and `StateChanged` update banner; route UI
  property changes through `RunOnUi` (existing pattern in `MainViewModel`).
- **Acceptance tests:**
  1. stub: `GetHomeSectionsAsync` throws → fallback path still populates sections;
  2. stub: refresh throws → existing sections remain + error text + Retry re-invokes load;
  3. stub: 401 → `ConnectionStatus.AuthenticationRequired` and navigation offers re-auth;
  4. offline status shown when `ConnectAsync`/REST sees timeout;
  5. empty user views → onboarding message shown (no blank page);
  6. no double `LoadAsync` on connect (regression for `Progess.md` F.1).
