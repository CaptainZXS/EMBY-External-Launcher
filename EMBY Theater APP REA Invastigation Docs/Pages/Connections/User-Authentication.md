# Connections — User Authentication

Evidence: `[SRC-WEB]` startup routes (`/startup/welcome.html`, `/startup/selectserver.html`,
`/startup/manuallogin.html`, `/startup/login.html`, `/startup/connectlogin.html`,
`/startup/connectsignup.html`, `/startup/forgotpassword.html`, `/startup/forgotpasswordpin.html`),
`apiclient.js` (`authenticateUserByName`, `getPublicUsers`, `getUsersQuery`, `getUser`,
`getCurrentUser`, `logout`, `Users/authenticatebyname`), `connectionmanager.js` (onAuthenticated/
Connect), `[RUNTIME]` sign-in screen text observed; `[SRC-API]` `UserServiceApi`
(`GetUsersPublic`, `GetUsersQuery`, `PostUsersAuthenticatebyname`), `UserDto`, `UserPolicy`,
`AuthenticationAuthenticationResult`; current launcher `EmbyApiClient` auth.

## 1. Reference sign-in flow

1. **Select server** (`/startup/selectserver.html` or manual URL).
2. **Public users list:** `GET users/public` (`getPublicUsers`); user objects include `Id`,
   `Name`, `HasPassword`, `PrimaryImageTag`, `Policy` subset? (`setUsersProperties` sets
   properties). The sign-in screen showed the username prefilled (local user name, redacted in
   these docs) on the observed local
   server. `[RUNTIME]` `[SRC-WEB]`
3. **Username/password form** (`/startup/manuallogin.html` or `/startup/login.html`):
   `POST Users/authenticatebyname` with JSON `{Username, Pw}`; on success response includes
   `User` (`UserDto`) and `AccessToken` plus server/session info
   (`AuthenticationAuthenticationResult` model exists in `[SRC-API]`). The web API client caches
   the user (`saveUserInCache(instance, result.User, true)`), invokes `onAuthenticated` which
   stores credentials/server record in `servercredentials3`, and calls `getSystemInfo` (post-auth
   server info).
4. **Forgot password:** `/startup/forgotpassword.html` (`ForgotPassword` model: enter username →
   server returns PIN/reset options); `/startup/forgotpasswordpin.html` (`ForgotPasswordPin`) —
   C# `UserServiceApi.PostUsersForgotpassword`, `PostUsersForgotpasswordPin`; `ForgotPassword`
   and `ForgotPasswordPinResult` models exist. `[SRC-API]` `[SRC-WEB]` routes.
5. **Passwordless users:** if `User.HasPassword === false`, the server may allow signing in
   with an empty password (server behavior; `manuallogin` prefilled user with empty password
   field; `[INFERRED]`).
6. **Emby Connect:** `/startup/connectlogin.html` and `/startup/connectsignup.html`; uses
   `connect.emby.media/service` endpoints (see `../../06-Authentication-and-Connections.md` §2.3)
   and link-code (`connect.emby.media/pin`) flows. Not used in this research.
7. **Remember me / startup behavior:** post-sign-in note text on the observed manual login
   screen: "After signing in, you can use the app settings to configure the startup behavior to
   remember login, sign in as a specific user, or always show the login screen." Startup
   options are handled on the web settings page (`appgeneral.html` `StartupBehavior`).
8. **Logout / switch user / change server:** drawer/header user menu ("Change User", "Sign Out",
   "Change Server"; observed in runtime DOM before stopping); `apiClient.logout()` →
   `POST Sessions/Logout`, clears auth info, closes WebSocket; `apiClient.clearAuthenticationInfo`.
   `[SRC-WEB]` `apiclient.js` `logout`; `[RUNTIME]` menu text.

## 2. C# official client equivalents

| Operation | Generated C# method | Notes |
| --- | --- | --- |
| Password sign-in | `UserServiceApi.PostUsersAuthenticatebyname(AuthenticateUserByName body, string xEmbyAuthorization)` | `EmbyPasswordAuthenticator` in launcher wraps this via `ApiClient`; launcher already uses it |
| Public users | `UserServiceApi.GetUsersPublic()` | launcher also uses `/Users/Query` with fallback to `/Users/Public` in `EmbyApiClient.TryGetUsersAsync` |
| Users query | `UserServiceApi.GetUsersQuery(...)` | filters hidden/disabled, paging, name prefix, sort |
| User details | `UserServiceApi.GetUsersById(id)` | |
| Logout | `SessionsServiceApi.PostSessionsLogout()` | official client method; launcher `LogoutAsync` |
| Forgot password | `UserServiceApi.PostUsersForgotpassword`, `PostUsersForgotpasswordPin` | not used by launcher |
| Change password | `UserServiceApi.PostUsersByIdPassword(id, UpdateUserPassword)` | future Profile section |
| PIN auth | `PostUsersByIdAuthenticate(id, AuthenticateUser body)`? authenticated by id with `AuthenticateUser` model | PIN-related |

`[SRC-API]` verified method names and parameter types from `UserServiceApi.cs` signatures.

## 3. Current launcher behavior (baseline, `EmbyApiClient.cs`)

- `AuthenticatePasswordAsync(username, password, ...)`: creates official `ApiClient` with
  `EmbyPasswordAuthenticator`; the authenticated user is taken directly from
  `/Users/AuthenticateByName` response; returns `AuthResult`; never stores password in settings
  (DPAPI secrets store only via `SettingsManager`).
- `ResolveUserAsync(username, userIdHint, ct)`: identity rule — explicit stored `userId` →
  exact username match among users → single user on server → otherwise `RequiresUserSelection`.
  User lookup failure must not invalidate a working server-level credential (listed as a fix
  needed in `Planned Implementation.md` §3 / `Progess.md` B).
- `GetUserAsync`, `TryGetUsersAsync`, `SelectUser(UserDto)`, `LogoutAsync`.
- Tests: auth classification against labeled protocol stub; live password auth not covered by
  automated tests on this machine (saved profile uses API key/token).

## 4. States/errors

| Condition | Expected UI |
| --- | --- |
| Wrong password | `InvalidCredentials` with friendly message; keep server URL/username prefilled; do not wipe saved profile |
| Server unreachable | `ServerUnreachable`; offer retry / edit URL |
| User disabled/hidden | Not listed in public users; password auth rejected by server → message |
| No password set | Allow empty password sign-in (server decides); UI must not treat empty as client-side failure |
| Multi-user + API key/token | `RequiresUserSelection` list (launcher) |
| Session expired | `AuthenticationRequired` → prompt sign-in again while keeping profile/secret until user decides |
| Logout | Revoke token if requested (`Sessions/Logout`), clear token/password as chosen, keep profile metadata if desired |

## Implementation Blueprint for Emby External Launcher

- **Keep** `EmbyPasswordAuthenticator` + `AuthenticatePasswordAsync`; ensure the user from the
  auth response is used, and `ServerId`/`ServerName`/`ServerVersion` are persisted on success.
- **User selection:** in `SetupViewModel` expose `AvailableUsers` when `RequiresUserSelection`,
  with avatar/name; selecting calls `EmbyApiClient.SelectUser`/`ConnectionManager.SelectUserAsync`
  and persists `UserId`/`UserDisplayName` in `ServerProfile` (non-secret).
- **Fix failed user lookup:** wrap user resolution so a failure after server-level auth leaves
  credential valid and enters user-selection/`AuthenticationRequired` state instead of
  invalidating the credential store.
- **Forgot password / password change:** optional; add only if API calls verified on a
  disposable account; not required for parity of client core.
- **Sign-in UI:** `SetupView` fields for URL, auth method, username/password (PasswordBox),
  remember credentials toggle, Verify/Connect buttons, status/verification log. On connect
  failure map `AuthIssue` to human messages (no raw exception text in UI; log redacted).
- **Emby Connect:** keep deferred (listed future in `Planned Implementation.md` §14); if later
  approved use `ConnectServiceApi` and separate secret storage.
- **Tests:** protocol stub cases for success/wrong password/disabled/404/500/timeout; user
  resolution matrix unit tests (stored id, username match, single user, multi-user prompt);
  live read-only password test only if a disposable test account is provided; ensure secrets are
  not logged and DPAPI store round-trips.
