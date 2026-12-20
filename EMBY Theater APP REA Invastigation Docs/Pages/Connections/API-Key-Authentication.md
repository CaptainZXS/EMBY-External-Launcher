# Connections — API Key Authentication

Evidence: `[SRC-WEB]` `apiclient.js` (`createApiKey` → `POST Auth/Keys`, endpoint strings
`/Auth/Keys`, `Auth/Keys` delete), admin route `/apikeys` (`apikeys/apikeys.js`);
`[SRC-API]` `SessionsServiceApi` auth key methods (`GetAuthKeys`, `PostAuthKeys`,
`PostAuthKeysByKeyDelete`, `DeleteAuthKeysByKey`), launcher `src/Emby.ApiClient/Client/Authentication/EmbyApiKeyAuthenticator.cs`,
`EmbyKnownTokenAuthenticator.cs`, `src/EmbyLauncher.Core/Services/EmbyApiClient.cs`
(`AuthenticateApiKeyAsync`, `VerifyApiKeyAsync`, `ResolveUserAsync`), `ConnectionManager.cs`,
`README.md`, `Progess.md` A.3.

## 1. API keys in Emby and the reference UI

- **What an API key is:** an Emby Server–issued key (server admin → API Keys page) that
  authenticates a client at server level. It identifies the server/credential, **not a person**:
  Emby API keys in the official C# client are sent as `X-Emby-Token` (no user id attached) via
  `EmbyApiKeyAuthenticator`. `[SRC-API]`
- **Reference Emby Theater does not offer API-key sign-in on its startup screens.** API keys
  are managed by an administrator in the hosted web admin under `/apikeys`
  (`apikeys/apikeys.js`); `apiclient.js` `createApiKey(options)` posts `Auth/Keys`. Keys can be
  listed (`GetAuthKeys`) and deleted (`PostAuthKeysByKeyDelete`/`DeleteAuthKeysByKey`).
  `[SRC-WEB]` `[SRC-API]`
- API-key admin route `/apikeys` appears in settings drawer under Advanced for administrators
  (`getAdminMenuItems`: `getNavOption({href:"/apikeys"})`). `[SRC-WEB]`
- For day-to-day Theater use, the web client authenticates with a user access token (password/
  Connect login) rather than an API key; tokens are sent as `X-Emby-Token` query parameter
  (`setAuthorizationInfoIntoRequest`). `[SRC-WEB]`

## 2. Why the launcher supports API keys (launcher-specific extension)

The launcher is an external-player companion, so API-key auth lets users connect without storing
an account password. Current implementation (`README.md`, `Progess.md` A.3, source):

- `EmbyApiKeyAuthenticator` sends the key in `X-Emby-Token` header via the official `ApiClient`.
- `AuthenticateApiKeyAsync(apiKey, userIdHint)` builds the client with the API-key authenticator;
  tests the connection; then resolves the user context so the launcher has a `UserId` for
  user-scoped endpoints (views, items, user data, PlaybackInfo):
  - explicit `UserDto` select → stored `userIdHint` → exact `username` match (if provided via
    profile) → the only user on the server → otherwise `RequiresUserSelection` and the dashboard/
    setup shows user selection (`AvailableUsers`/`SelectUser`).
  - **Never assumes the first of several users** — important because API keys are server-level
    credentials and user-scoped calls need the right user.
- `GetUsers` lookup: tries `Users/Query` then falls back to `Users/Public` (`EmbyApiClient.cs:433-441`)
  if the query endpoint is unavailable.
- Profile persists chosen `UserId`/`UserDisplayName` (non-secret) separately from the key
  (DPAPI secret store).
- `VerifyApiKeyAsync(apiKey)` performs non-destructive verification (used by Setup Verify).

## 3. Threat model / security requirements

- API keys grant broad server access (often admin-level depending on how issued in Emby). Treat
  as high-value secret: DPAPI-encrypted at rest (`secrets.dat`), never in `settings.json`, never
  logged, never copied by `CopyPayload`, never placed in clipboard payloads.
- URL logs: media/image URLs carry `api_key`/`X-Emby-Token`; `AppLogger` must redact tokens in
  query strings (existing regex requires 20+ alphanumeric characters — `Progess.md` B says widen
  it; track as Phase 0 fix).
- API key connection still needs a user choice; do not silently fall back to the first user or
  display "connected as Admin" without a user.

## 4. States and errors

| Case | Expected behavior |
| --- | --- |
| Valid key, single user | Auto-select that user; `Connected` |
| Valid key, explicit `userIdHint`/username matching a user | Use that user |
| Valid key, multiple users, no hint | `AuthenticationRequired`/`RequiresUserSelection`; show user list; key remains valid in memory/store until user chooses |
| Valid key, stored `userIdHint` no longer exists | Re-run resolution: exact username → single user → prompt; never reuse stale id |
| Invalid/revoked key (401) | `InvalidCredentials`; do not wipe the saved profile metadata; prompt replace key |
| Server unreachable | `ServerUnreachable` (not invalid credentials) |
| User list lookup fails after key valid | Keep server connection/credential valid, enter `AuthenticationRequired` with retry (fix B) |

## Implementation Blueprint for Emby External Launcher

- **Keep** `EmbyApiKeyAuthenticator`, `AuthenticateApiKeyAsync`, `VerifyApiKeyAsync`, identity
  resolution rule, and the `ApiKey` credential store field.
- **Fix identity edge cases (Phase 1):**
  - When `ResolveUserAsync` fails to list users (server error/offline mid-flight) do not throw
    away the authenticated client/secret; return a result indicating `RequiresUserSelection`
    or a transient `ConnectionError`, with retry command.
  - Make `TryGetUsersAsync` pass cancellation and use generated `UserServiceApi.GetUsersQuery` /
    `GetUsersPublic` directly with proper logging.
  - When stored user id is not present, retry exact username match; if still none and server
    has exactly one user use it; else prompt.
- **User selection UI:** `DashboardViewModel`/`SetupViewModel` list users with avatar
  (`GetUserImageUrl`) and name; selecting persists `UserId` and `UserDisplayName`, updates
  `ConnectionManager`, refreshes home. Test with a stub returning 2 users and asserting prompt.
- **Optional admin API key page (server settings):** only if product wants parity with reference
  `/apikeys`: list keys (`GetAuthKeys` — check returned model for key values; do not display full
  key unless server returns it), create key (`PostAuthKeys`), delete (`PostAuthKeysByKeyDelete`).
  Requires mutation tests on disposable server; do not log keys.
- **Tests:** stub auth with valid key + 0/1/2 users; stored id removed; username mismatch; lookup
  failure; invalid key 401; key never written to `settings.json`/`launcher.log`/clipboard payload
  (secret leak scan); live read-only API key test with saved profile.
