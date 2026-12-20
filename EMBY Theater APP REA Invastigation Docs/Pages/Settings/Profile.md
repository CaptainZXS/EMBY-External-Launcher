# Settings — Profile (User Preference)

Route: `/settings/profile.html` → `settings/profile.js` (6,001 bytes) +
`settings/profile.html` (5,218 bytes); title Profile, icon `person`,
`settingsType:"user"`, `roles:"EnableUserPreferenceAccess"`, order default (sorted alphabetically
among user settings). Evidence: `[SRC-WEB]` `settings/profile.html` labels/controls extracted;
`settings/profile.js` partial read (`reloadUser`, avatar URL via `getUserImageUrl(user.Id,
{height:200, tag: user.PrimaryImageTag, type:"Primary"})`, upload/delete image visibility rules:
admin or `user.Policy.EnableUserPreferenceAccess`; `getCurrentUser`; file-input feature support;
`userpasswordcontroller.js` dependency).

## 1. What the page does

- Loads target user (`userId` param or current user) with `apiClient.getUser(userId)`.
- Shows avatar (Primary image at height 200 if `PrimaryImageTag`, else `person` icon), user name,
  and forms for avatar upload/delete, password change, profile PIN, and local network access.
- Edit permission: image upload/delete controls shown when
  `appHost.supports("fileinput")` and (`loggedInUser.Policy.IsAdministrator` or
  `user.Policy.EnableUserPreferenceAccess`). `reloadUser` sets the header title to the user name.
- Error handling: file reader errors mapped to `FileNotFound`, `FileReadError`, etc. via alert.

## 2. Controls verified in `profile.html`

| Group | Label / control class | Notes |
| --- | --- | --- |
| Avatar | `fldImage`, `btnDeleteImage` (`HeaderDeleteImage`), `btnBrowse` (`Browse`), `fldNewImage`, `fldUpload` (`Upload`), `LabelDropImageHere` | Current image preview or icon; upload new image; delete image; drag/drop hint |
| Password | `Password`, `LabelCurrentPassword` (`txtCurrentPassword`), `LabelNewPassword` (`txtNewPassword`), `LabelNewPasswordConfirm` (`txtNewPasswordConfirm`), `SavePassword` (`btnResetPassword`), `HeaderRemovePassword` | Change password (requires current password; new + confirm); remove password button (shown when a password exists `[INFERRED]`) |
| Profile PIN | `TitleProfilePin`, `ProfilePinDescription`, `txtProfilePin`, `SaveProfilePin` | Optional PIN for profile selection |
| Local network access | `HeaderLocalNetworkAccess`, `LabelLocalNetworkPasswordMode`, `selectInNetworkPasswordMode` (`fldInNetworkPasswordMode`), `LabelLocalNetworkPinCode` (`txtProfilePin`?), `Save` | Options: `RequirePasswordInLocalNetwork`, `NoPasswordInLocalNetwork`, `PinCodeInLocalNetwork`; help `LocalNetworkPasswordModeHelp` |

(`settings/profile.js` dependencies also include `userpasswordcontroller.js`, which handles
password/PIN validation and save.)

## 3. API / data

| Operation | API (JS / C#) |
| --- | --- |
| Read user | `getUser(id)` → `GET Users/{id}`; `getCurrentUser()` → `GET Users/{currentUserId}` |
| Avatar URL | `getUserImageUrl(id, {type:"Primary", height:200, tag})` → `GET Users/{id}/Images/Primary?...` |
| Upload avatar | JS `uploadUserImage(userId, imageType, file)` (apiclient.js method verified in method grep); C# `UserServiceApi` image endpoints via `ImageServiceApi` (`PostUsersByIdImagesByType` style — inspect generated API for exact method) |
| Delete avatar | JS `deleteUserImage` / equivalent; C# generated image delete method |
| Change password | `POST Users/{id}/Password` (`UpdateUserPassword` model; C# `UserServiceApi.PostUsersByIdPassword(id, UpdateUserPassword body)`) — body includes current password/new password |
| Remove password | same endpoint with empty/current? (`HeaderRemovePassword` button in UI) |
| Profile PIN / local network access | User configuration/policy fields; C# `UserServiceApi.PostUsersByIdConfiguration(Partial)` / `PostUsersByIdPolicy`; JS uses user configuration update endpoints. Exact body mapping `[UNVERIFIED]` (JS not fully read). |

## 4. Current launcher (baseline)

- `SettingsViewModel` Profile section: shows current profile name / account state; `SaveProfileNameAsync`
  calls `ServerAdministrationService.SaveUserNameAsync(userId, name)` (rename user via
  `Users/{id}` endpoint, per service comment `ServerAdministrationService.cs:239`). Avatar,
  password, PIN, local network access are **not** implemented in the launcher.
- `SetupViewModel`/`SetupView` manages server profiles and credentials (not Emby user profile).
- `ServerAdministrationService` has admin user operations (list/create/delete/toggle admin/
  rename) available in server settings group.

## Implementation Blueprint for Emby External Launcher

- **Profile section (`SettingsView` user-profile):**
  - Keep display-name edit for own user (already via `SaveProfileNameAsync`); verify it updates
    `Settings`/dashboard display name and the server response before reporting success.
  - Add avatar preview (using `ImageCache`/new `GetUserImageAsync(userId, size)` → `GET
    Users/{id}/Images/Primary` with `height`/`tag`) and placeholder icon when no image.
  - Add "Change avatar" (file picker via `OpenFileDialog`, validate image type/size) and
    "Remove avatar" with confirmation. Implement `EmbyApiClient.UploadUserImageAsync(userId,
    type, bytes, fileName, ct)` and `DeleteUserImageAsync` using generated API if present
    (`UserServiceApi`/`ImageServiceApi` methods — inspect exact generated method names, do not
    guess endpoints) or a documented multipart RestRequest; test against a disposable account.
  - Add "Change password" dialog (current password, new password, confirm; min length validation;
    `UpdateUserPassword` body via `UserServiceApi.PostUsersByIdPassword`); show success/error.
    Hide when API key auth cannot verify the current password / show explanatory message.
  - Profile PIN and local-network access: lower priority; only if generated API supports and
    verified live; otherwise do not add controls. Document as deferred in `Progress.md`.
- **Permissions:** admin editing another user (via future user-management UI) vs self; hide
  avatar edit when not allowed; errors 401/403 mapped to friendly messages.
- **Security:** never log passwords/PINs or image bytes; clear password boxes after save; do not
  store Emby account password in settings (only server auth secret in DPAPI as today).
- **Acceptance tests:** avatar URL displayed when tag present; upload/delete update preview and
  server (disposable user); password change succeeds with valid current password and fails with
  wrong one; rename updates UI and survives reload; validation errors shown; no secrets logged;
  live read-only profile fetch works with existing saved profile.
