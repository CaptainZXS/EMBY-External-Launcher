# Startup — Sign-In Screen

Route: `#!/startup/manuallogin.html?serverId=<serverId>&user=<username>` (observed); related
`/startup/login.html` (`startup/login.js`, `startup/login.html` if present) and
`/startup/connectlogin.html` (Emby Connect). Evidence: `[RUNTIME]` observed DOM text and state on
2026-12-20 (no credentials entered; screenshot not retained because it contains local
server/user names); `[SRC-WEB]` `startup/manuallogin.js` (2,973 bytes), `startup/manuallogin.html`
(1,286 bytes) downloaded under `live-evidence/.../modules/startup/`; `apiclient.js`
`authenticateUserByName`.

## 1. Visual structure observed `[RUNTIME]`

- Dark full-page startup layout (same theme as welcome: `#1E1E1E` background, rounded dark form
  containers/surfaces).
- Header: back chevron, Emby logo, window controls (- □ ×).
- Heading: **"Sign in to <server name>"** (the name comes from the server's public system info).
- Form card:
  - `Username` label + text input, prefilled with the chosen public user's name.
  - `Password` label + password input (empty, focused initially).
  - Help text: "After signing in, you can use the app settings to configure the startup behavior
    to remember login, sign in as a specific user, or always show the login screen."
- Buttons below card (stacked, full-width pills):
  - **Sign In** (primary, raised)
  - **Cancel**
- Links/buttons below: **Forgot Password?**, **Change Server**.

`startup/manuallogin.html` is 1,286 bytes and `startup/manuallogin.js` 2,973 bytes; the exact
template markup/labels are represented by the observed DOM text above. (Fetch files for exact
field classes/ids when implementing form behavior.)

## 2. Behavior

1. Route parameters: `serverId` selects the API client (`connectionmanager.getApiClient(serverId)`)
   via settings list pattern; `user` optionally prefills the username from the selected public
   user (`GET users/public`); without `user`, the field is empty or prefilled from last user
   (`[INFERRED]` for login.html).
2. **Sign In** → `apiClient.authenticateUserByName(username, password)`:
   - `POST Users/authenticatebyname` with body `{Username, Pw}`;
   - on success the client caches the user/token, `onAuthenticated` hook stores server
     credentials (server record with `AccessToken`, `UserId`, `Users`, addresses, etc. in
     `servercredentials3`), then navigates to Home (or startup destination).
   - on failure (wrong password etc.) the form shows an error message and stays; password field
     typically cleared `[INFERRED]`.
3. **Cancel** → returns to server selection / startup (`selectserver` / back navigation).
4. **Forgot Password?** → `/startup/forgotpassword.html`.
5. **Change Server** → `/startup/selectserver.html` (or manual server).
6. **Emby Connect** alternative via `/startup/connectlogin.html`.
7. Auth request details and headers: see `../Connections/User-Authentication.md` and
   `../../Backend/Authentication-Flow.md`.

## 3. States and errors

| State | Expected / observed |
| --- | --- |
| Initial | Password field focused (screenshot text field cursor appeared in password); username prefilled; Sign In enabled |
| Submitting | Button busy/disabled; loading overlay (`loading.show()`) `[INFERRED]` |
| Wrong credentials | Error text above/below form; remain on screen; `InvalidCredentials` mapped |
| Unreachable server | Error message; user can Change Server; state distinct from invalid credentials |
| Empty username/password | Client/server validation message; for passwordless users empty password may be allowed if server accepts |
| Success | Navigates to Home; saved credentials per startup options (remember login / specific user / always ask) |
| Multiple users | Server selection/user list may precede this screen (`selectserver` / `login` list template) |

## 4. Current launcher equivalent and differences

- `SetupView` + `SetupViewModel` (`AppViewModels.cs:453+`) is the sign-in/connection UI:
  profile list on the left, editor with server URL, auth method (API key / username+password /
  access token), username/password boxes, remember-credentials toggle, Verify/Connect actions,
  verification history list, default/duplicate/delete profile commands.
- Differences: launcher supports API-key and token auth in addition to password; no Emby Connect;
  no forgot-password flow; no "remember login/sign in as specific user/always show login"
  startup behaviour variants (has `RememberCredentials` + `RestoreAsync`).
- Identity resolution after API-key sign-in: see `../Connections/API-Key-Authentication.md`.

## Implementation Blueprint for Emby External Launcher

- **Keep `SetupView` as the single sign-in surface.** Improvements for Phase 1:
  - When a profile uses `UserPassword`, label the primary action "Sign In" and secondary
    "Verify"; show server display name in the heading (`"Sign in to {ServerName}"`) when known
    from `System/Info/Public` probe, falling back to URL.
  - Disable primary action while a request is in flight (`IsBusy`); show inline error text from
    `AuthIssue` classification (wrong password vs server unreachable vs permission) — not a
    generic message.
  - Keep password in `PasswordBox` only; never bind to a plain string property that logs;
    clear on profile switch/disconnect.
  - Offer "Forgot password?" only as a non-functional link? **No** — don't show dead links.
    If product wants it, implement via generated `UserServiceApi.PostUsersForgotpassword`
    (requires email configured on server) on a separate dialog, verified on disposable server.
    Otherwise omit.
  - Startup behavior: `RememberCredentials` already controls restore; optionally add
    "Always show setup at start" equivalent (e.g., if `RememberCredentials=false`, `RestoreAsync`
    already skips; verify) and document in Settings General if exposed.
- **After successful sign-in:** persist non-secret identity fields on the profile
  (`ServerId`, `ServerName`, `ServerVersion`, `UserId`, `UserDisplayName`), store the secret in
  DPAPI, raise connected events, navigate to `DefaultLandingPage`/Home, and ensure Home loads
  once (no duplicate load — regression test).
- **Tests:** stub protocol tests for correct body/path and classification; ViewModel test that
  success updates profile + status and triggers navigation; wrong-password keeps dialog open
  with error; offline shows unreachable; no password/token in logs or settings.json.
