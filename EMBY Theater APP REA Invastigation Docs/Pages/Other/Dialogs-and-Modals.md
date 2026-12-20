# Other — Dialogs and Modals

Evidence: `[SRC-WEB]` import map (`dialog` → `modules/dialog/dialog.js`, `dialogHelper`,
`alert`, `confirm`, `prompt`, `actionsheet`, `loadingDialog`, `loading`, `syncDialog`,
`refreshDialog`, `subtitleOffsetDialog`, `serverRestartDialog`, `userpasswordcontroller`,
`imageEditor`, `metadataEditor`, etc.), `modules/settingslist/settingslist.js` (modal rendering
classes `.dialog`, `.dialogContainer`, `settingsDescriptionContainer`), `themes/dark/theme.css`
(`.dialog`, `.dialog-blur`, `.formDialog`, `.actionsheetDivider`), `settings/subtitles.js` and
`settings/playback.js` (`confirm({title, text, confirmText, primary:"cancel"})`),
`settings/profile.js` (`alert` on file errors), `startup/welcome.html` (forms); current launcher
`Views/SetupView.xaml`, `SettingsViewModel` inline status (no formal dialog service identified).

## 1. Reference dialog system

| Dialog/module | Purpose | Evidence |
| --- | --- | --- |
| `modules/dialog/dialog.js` + `dialogHelper` | Base dialog container/modal creation, open/close, focus trap, backdrop blur | import map; theme.css `.dialog` rules |
| `alert` (`modules/common/dialogs/alert.js`) | Promise-based informational alert (title/text/button) | import map; called from `profile.js` for file errors |
| `confirm` (`modules/common/dialogs/confirm.js`) | Promise-based confirmation with options `{title, text, confirmText, cancelText, primary}`; e.g., `confirm({title: HeaderClearTrackSelections, text: QuestionClearSavedTracks, confirmText: HeaderClearTrackSelections, primary:"cancel"})`; examples in `settings/playback.js`/`subtitles.js` | verified calls |
| `prompt` | Text input dialog | import map |
| `actionsheet` | Bottom-sheet style action list (mobile/TV), used for "Add Notification" service picker and item action options | `notifications.js` `ActionSheet.show({items, title, positionTo, positionY, bottomText, hasItemIcon})` |
| `loading` / `loadingDialog` | Global spinner overlay (`loading.show()/hide()`); blocks interaction during fetch | used in search, settings clear tracks, playlists etc. |
| `dialogHelper` gating | Dialog open/close helpers, `dialogHelper` exports; focus/back handling | import map |
| `refreshDialog` | Library refresh progress dialog | import map |
| `syncDialog` / `syncJobEditor` | Sync/download job dialogs | import map |
| `serverRestartDialog` | Server restart prompt | import map |
| `subtitleOffsetDialog` | Adjust subtitle offset during playback | import map |
| `metadataEditor`, `imageEditor`, `imageUploader`, `itemIdentifier` | Admin/metadata edit dialogs (item details overflow actions) | import map |
| `userpasswordcontroller.js` | Password/PIN edit logic in profile settings (inline form not modal) | `settings/profile.js` dependency |
| `recordingEditor`, `seriesRecordingEditor`, `channelRecordingCreator`, `recordingFields` | Live TV recording dialogs | import map |

### Visual style (theme.css `.dialog`, verified)

- `.dialog`: sets hue/saturation/lightness to `240 / 3.4% / 16.4%` (dark neutral panel),
  background `hsl(var(--background-hue), var(--background-saturation), var(--background-lightness))`;
  `--header-background` lightness +5%; card/input/button backgrounds derived (+10%); border
  `var(--dialog-border-width)` = 0; shadow `inset 0 0 0 .07em rgba(0,0,0,.2), 0 .56em 2.8em rgba(0,0,0,.55)`.
- `.dialog-blur` / blur-supported: `rgba(0,0,0,.7)` + `backdrop-filter: blur(4em) saturate(2.1)`.
- `.actionsheetDivider`: `var(--line-background)`; action sheet/dialog items use list item
  components.
- Inputs in forms follow `.emby-input`/`.emby-select` focus styles (`box-shadow: 0 0 0 .2rem
  hsla(primary,.6)`), headings `h1` at top of settings forms (welcome/sign-in screens).

## 2. Current launcher (baseline)

- No dedicated modal/dialog service identified in the launcher source. Confirmations are absent
  for destructive actions: delete profile/duplicate?/delete user/library execute directly from
  commands; exit confirmation is a setting not wired; "Clear track selections" feature doesn't
  exist. `SettingsViewModel` shows outcome via `_localSaveStatus`/`_serverStatus`/`_serverError`
  text and `MainViewModel.ShowToast`; `SetupView` shows verification history inline.
- `MessageBox` usage is not part of the established pattern; avoid ad-hoc `MessageBox.Show`
  scattered across views.

## 3. Gaps / required dialogs

- Confirmations for destructive operations: delete saved profile, delete server user/library
  (admin), remove avatar, clear image cache, confirm exit.
- Progress dialogs for long operations: image cache cleanup, server library scan (can stay
  inline progress), playback session reporting diagnostics? (inline).
- Dialog for editing gestures? existing inline editor works.
- Alert for blocking errors where inline text is insufficient (e.g., playback error in player
  overlay exists).
- Optional: "Add to playlist" dialog, password change dialog, Up Next overlay (player, not
  modal), subtitle offset dialog in player (inline controls in player acceptable).

## Implementation Blueprint for Emby External Launcher

- **Create `Services/DialogService` + `Views/Dialogs/ConfirmDialog.xaml` and
  `AlertDialog.xaml`** (themed per design tokens: dark neutral surface, 8–12 px radius, title,
  message, primary/secondary buttons, focus trap, Esc cancels, Enter confirms default, owner
  window centered). API:
  - `Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", string
    cancelText = "Cancel", bool destructive = false)`
  - `Task AlertAsync(string title, string message, string okText = "OK")`
  - `Task<string?> PromptAsync(string title, string label, string initial = "")` (if needed)
- **Apply:** `MainViewModel.DeleteProfile`/`DeleteUser`/`RemoveLibrary`/`ClearCache`/exit confirm
  call `DialogService`; commands become async and abort if canceled. Delete flows must first
  validate permissions and show permission errors from API, not generic.
- **Progress:** reuse existing inline busy flags; for long operations (scan) show a busy
  indicator + disable button; avoid modal blocking where user can continue browsing.
- **Styling consistency:** define dialog button/input styles in `Shared.xaml`/theme dictionaries
  once; reuse in SetupView too if refactoring.
- **Acceptance tests:** destructive commands do nothing when Cancel chosen (unit test with fake
  dialog); confirm executes once; Esc/Enter behavior; dialogs don't steal player keyboard when
  not shown; no MessageBox in views (grep check in review); visual check in dark/light themes.
