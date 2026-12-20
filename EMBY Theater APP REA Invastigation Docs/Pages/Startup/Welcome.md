# Startup — Welcome Screen

Route: `#!/startup/welcome.html` (`startup/welcome.js`, `startup/welcome.html`).
Evidence: `[RUNTIME]` genuine screenshot `../../UI-Reference/Screenshots/startup-welcome.png`
(1280×720, 2026-12-20) and DOM text; `[SRC-WEB]` `startup/welcome.html` (385 bytes) and
`startup/welcome.js` (1,740 bytes) fetched from the local Emby Server web client (4.10.3.0;
same route exists in tv.emby.media 26.0.58).

## 1. Visual structure (from screenshot + template)

```
┌──────────────────────────────────────────────────────────────────────────────┐
│ [Back chevron]  [Emby logo: green play-diamond + wordmark]     [-] [□] [×]   │  header (transparent)
│                                                                              │
│            Welcome to Emby                                    (h1, left-aligned in content column)
│                                                                              │
│            With Emby you can easily stream videos, music and photos to      │
│            smart phones, tablets and other devices from your Emby Server.   │
│                                                                              │
│            To download and install the free Emby Server visit https://emby.media │
│                                                                              │
│            ┌──────────────────────────────────────────────────────┐          │
│            │                       Next  →                        │          │  pill button, full column width
│            └──────────────────────────────────────────────────────┘          │
│                                                                              │
│  (rest of screen empty dark background #1E1E1E)                              │
└──────────────────────────────────────────────────────────────────────────────┘
```

- Content column is centered with wide left/right padding (measured from screenshot: text starts
  around x=268 of 1280; button spans ~268→999, ~50 px tall, rounded pill ≈ 24 px radius).
- Background `#1E1E1E`; heading/text `#F2F2F2`; link green/Emby accent; button surface `#353535`
  with centered white text "Next" and forward arrow icon (`material-icons` glyph `&#xe5C8;`,
  `button-icon button-icon-right`). Header: back chevron, Emby logo, top-right window controls
  (`remove`, `crop_square`, `close`) shown in the Electron shell.
- Template (`welcome.html`):
  ```html
  <form>
    <h1 style="margin-top:0;">${HeaderWelcomeToEmby}</h1>
    <p>${EmbyIntroMessage}</p>
    <p class="embyIntroDownloadMessage"></p>
    <br />
    <button is="emby-button" type="submit" class="raised btnWelcomeNext block autofocus">
      <span>${Next}</span>
      <i class="md-icon autortl button-icon button-icon-right">&#xe5C8;</i>
    </button>
  </form>
  ```
- Intro text resolved in runtime DOM: "With Emby you can easily stream videos, music and photos
  to smart phones, tablets and other devices from your Emby Server." Download message:
  "To download and install the free Emby Server visit https://emby.media".

## 2. Behavior (`welcome.js`)

- `View` extends `baseview`; binds `form` `submit` → `onSubmit(e)`.
- `onSubmit`: `e.preventDefault(); e.stopPropagation();`
  - if `!appHost.supports("displaymode")` **or** touch is supported (`"ontouchstart" in document`)
    → `approuter.beginConnectionWizard()` (skip display-mode settings);
  - else → `approuter.show("/startup/welcome_settings.html")`.
- Download message (`embyIntroDownloadMessage`) is filled on resume/construction depending on
  apphost features:
  - if `supports("externallinks") && supports("targetblank") && supports("externalappinfo")`:
    `translate("ServerDownloadMessage", <a is="emby-linkbutton" class="button-link"
    href="https://emby.media" target="_blank">https://emby.media</a>)` (link opens via external
    browser because Electron intercepts `new-window` and calls `shell.openExternal`);
  - else if `supports("externallinkdisplay")`: plain text URL;
  - else: `ServerDownloadMessageWithoutLink`.
  - Electron `apphost.js` advertises `externallinks`, `targetblank`, `externalappinfo`,
    `displaymode` → link branch and welcome_settings branch apply on desktop.
- `onResume`: calls base and `loading.hide()`.
- Back chevron in header navigates back (no prior route on first run; callers handle).
- No form fields, no network call, no state persisted by this screen itself.

## 3. States

| State | Behavior |
| --- | --- |
| Normal first run | Welcome shown; Next advances to welcome_settings or connect wizard |
| Touch device / apphost without displaymode | Next → `beginConnectionWizard()` |
| Resume after background | `onResume` hides loading overlay; screen unchanged |
| No network | Screen still renders (static); Next proceeds to next startup screen where server lookup may fail |

## Implementation Blueprint for Emby External Launcher

- **Optional first-run content:** the launcher's `SetupView` is the first screen when no
  profile/session exists. If product wants a welcoming intro, add a brief header inside
  `SetupView.xaml` ("Welcome to Emby External Launcher" + one-line explanation that it browses
  your Emby server and plays media in its built-in player or an external player) — use the
  launcher's own name/branding, not Emby's logo/trademark, and no external promo link to
  emby.media unless product approves. This is optional polish, **not required** for parity.
- **No wizard:** do not add display-mode/TV onboarding; the launcher is mouse/keyboard desktop
  only. If a future TV mode is added, a similar toggle could be placed in Settings.
- **Navigation:** if an intro panel is added, it is not a separate AppPage; a "Get started"
  button can simply focus the server URL/profile section in Setup. No tests required beyond
  existing SetupView smoke tests.
- **Acceptance (if implemented):** Setup remains reachable with zero profiles; intro text uses
  launcher branding; no tracked external link; existing setup tests still pass.
