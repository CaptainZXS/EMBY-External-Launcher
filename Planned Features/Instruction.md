# Development Instructions

Permanent instructions for AI coding agents and maintainers working on the
EMBY External Launcher repository. These rules apply to every development task,
whether it is a new feature, a bug fix, or documentation.

**Read this file together with the other documents in this folder:**

| File | Role |
| --- | --- |
| `Planned Implementation.md` | The roadmap: what the application should do and why. |
| `Progess.md` | The truth record: what is actually implemented, tested, partial, or blocked. |
| `Instruction.md` | These working rules for future agents (this file). |

---

## Required workflow

1. **Always read `README.md` first.** It is the authoritative overview of the
   projects, build commands, runtime layout, credential handling and test
   commands. Do not assume those facts.
2. **Always read all three files inside `Planned Features` before starting
   development.** Read `Planned Implementation.md`, `Progess.md` and this file,
   in that order, before touching source code.
3. **Inspect the existing source code before implementing anything.** Confirm
   which classes, commands, services and API calls already exist. The working
   tree may contain changes that are newer than the last commit.
4. **Check `Progess.md` to understand the current project status.** Use its
   Implemented / Partially Implemented / Remaining / Blocked / Verification
   sections as the baseline. Do not redo completed work and do not assume a
   feature is complete merely because UI exists.
5. **Follow `Planned Implementation.md` as the development roadmap.** Its
   purpose, functionality, dependency and requirement descriptions define what
   "done" means for each feature.
6. **Avoid duplicating existing implementations.** Reuse the services in
   `src/EmbyLauncher.Core` (for example `ConnectionManager`, `EmbyApiClient`,
   `PlaybackManager`, `SettingsManager`, `ServerAdministrationService`,
   `ImageCache`) and existing view models/commands. Views must not call the
   REST client directly.
7. **Preserve working functionality.** Do not remove or silently change
   behavior that is verified as working. If a change is necessary, update
   `Progess.md` and the relevant source documentation to explain it.
8. **Use the official `Emby.ApiClients` implementation wherever supported.**
   `src/Emby.ApiClient` is a vendored copy of `MediaBrowser/Emby.ApiClients`.
   Do not edit its generated code. Add local extensions in
   `src/EmbyLauncher.Core` and generate a real API call rather than inventing a
   response shape.
9. **Verify actual Emby API behavior instead of inventing responses.** Prefer
   the generated `*ServiceApi` calls. Where the official snapshot cannot
   express something, use the documented endpoint explicitly and record why.
   A live server probe or the real test suite is better than an assumption.
10. **Never use fake libraries, metadata, accounts, or connection states.**
    No mock API clients, hardcoded user details, invented library items or
    "assume connected" shortcuts in application or documentation code. Test
    stubs are permitted only inside the test harness and must be labelled as
    protocol stubs, never as verified live behavior.
11. **Update `Progess.md` after every significant task.** Record what changed,
    which files are involved, what was verified, and whether the status moved
    between Implemented, Partially Implemented, Remaining or Blocked.
12. **Record incomplete features and explain why they remain incomplete.**
    Write what works, what does not, and the concrete missing piece. A section
    that merely displays API values is not the same as an editable feature.
13. **Record failed tests and unresolved technical problems.** Include the
    exact error, the environment, and the dependency or permission that
    prevents completion. Do not hide a failure to make a status look clean.
14. **Build and test the actual Debug EXE.** Run
    `dotnet build EmbyExternalLauncher.slnx -c Debug` and the test host, then,
    when UI behavior is involved, launch
    `artifacts\debug\EmbyLauncher.App.exe` via `Start Emby Client DEV.bat`
    (which rebuilds first and never launches a stale binary). A compiling
    project is not proof that the feature works.
15. **Never claim success without verification.** Mark a feature Implemented
    only when it is backed by real source code and a passing build/test/run.
    "The UI is there" and "the method exists" are not sufficient evidence.
16. **Keep Debug and Release builds separate.** Debug output belongs in
    `artifacts\debug\` (with its own logs); Release output belongs in
    `artifacts\release\`. Producing one must never overwrite the other.
17. **Do not remove planned features without documenting the reason.** If a
    feature is abandoned, record the decision, the technical reason and its
    new status in `Progess.md` and adjust `Planned Implementation.md`.
18. **Use the internal playback architecture for normal playback.** The
    in-app LibVLC engine is the primary video/audio player; external players
    are opt-in. Keep URL/auth decisions in `MediaSourceResolver` and Emby
    lifecycle reporting in `PlaybackSessionManager` — never in a player view.
    Only one engine is active at a time via `PlaybackEngineRouter`, and the
    `AppPlaybackFacade` rebinds it when a new per-profile manager is created.
19. **Verify real playback, not just a compiled player.** Use
    `EMBY_TEST_SAVED_PROFILE=1 EMBY_TEST_INTERNAL_PLAYBACK=1` with the test
    host to open a live Emby stream in LibVLC, confirm the position advances,
    and confirm start/progress/stop are reported once each. Record the result.
20. **Keep playback resources owned and disposed.** Processes, HTTP clients,
    named pipes, WebSockets, LibVLC handles, event subscriptions and the
    progress loop must be released when a session ends or a page closes. Never
    let a page hold a stale `PlaybackManager` after reconnect.
21. **Never bypass the centralized persistence architecture.** All persistent
    files must go through `StorageLocation`/`SettingsManager`; do not write
    settings, credentials, caches, logs or playback outbox files under
    `bin`, `obj`, `artifacts`, `%TEMP%` or ad-hoc `%APPDATA%` locations.
    Development uses the project-root `data\` directory; portable/installed
    modes and protected-directory fallback are resolved and documented in
    `README.md`.
22. **Never serialize secrets into settings JSON.** Emby tokens/passwords,
    Emby Connect tokens, `VlcHttpPassword`, `Remote.Pin` and remote TLS private
    keys must remain in `CredentialProtectionService`/DPAPI storage. Use
    `[JsonIgnore]` runtime fields only for in-memory consumers; logs must pass
    through `SensitiveDataSanitizer`/`AppLogger.Redact`.
23. **Respect save results and migration boundaries.** `SettingsManager.Save()`
    returns `SettingsSaveResult`; UI callers must not show success on failure.
    Increment `AppSettings.CurrentSettingsSchemaVersion` and add a validated,
    backed-up migration when changing persisted models. SQLite schema changes
    must increment `PersistenceDatabase.CurrentSchemaVersion` with an ordered
    migration; never overwrite unsupported newer configuration/database data.
24. **Emby remains authoritative for user data.** Resume positions, Continue
    Watching, favorites, played state and home sections come from Emby. Local
    persistence may hold only a derived cache or durable pending-report outbox;
    retried reports must be checked against newer server positions before
    sending. Playback stop is acknowledged only after Emby accepts it.
25. **Scope user/server personalization and caches.** Account-specific
    preferences live in `AppSettings.UserPreferences`/`ServerPreferences`, and
    artwork caches use `ImageCacheMaintenance.ScopeFolder` with
    `ConnectionManager`/`ImageCacheFactory`-provided scopes. Do not read or
    display another account's cached data after a switch.

---

## Maintenance rules

- Keep all three files synchronized.
- `Planned Implementation.md` describes **what should be built**.
- `Progess.md` describes **what has actually been built and what remains**.
- `Instruction.md` defines **how future agents must work**.
- Do not overwrite existing project documentation unnecessarily. Append or
  refine with accurate information instead of replacing verified content.
- Do not invent implementation progress. Every status claim must be traceable
  to source code, a build, a test result, or a runtime log entry.
- Use clear headings, checklists, and concise technical descriptions.

---

## Documentation change log

| Date | Change |
| --- | --- |
| 2026-12-20 | Initial planning/tracking documentation created from the current source tree, build output, runtime logs and test runs. |
| 2026-12-21 | Added persistence/security rules 21–25 for centralized storage, DPAPI secret boundaries, result-based saves, versioned migrations, Emby authority and scoped preferences/caches. |
