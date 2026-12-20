# 04 — Design System (Reconstructed)

**Basis of this document.** The design system belongs to the **hosted Emby web frontend**, not
to the Electron shell or the WinForms host. Evidence is:
- CSS custom properties and rules in `live-evidence/local-emby-web-4.10.3.0/modules/modules/themes/dark/theme.css` (30,560 bytes) and `.../themes/light/theme.css` (28,980 bytes), fetched from `http://localhost:8096/web/modules/themes/...` `[SRC-WEB]`
- Markup/classes in the captured startup modules (`startup/welcome.html`, `welcome_settings.html`) and the web app's `index.html` `[SRC-WEB]`
- Colours sampled from the genuine runtime screenshot `UI-Reference/Screenshots/startup-welcome.png` (1280×720, Electron shell, tv.emby.media 26.0.58) `[RUNTIME]`
- Class usage found in `app.js`, `navdrawercontent.js`, `playbackmanager.js`, `videoosd.html`, etc. `[SRC-WEB]`

Where a value could not be verified from these files it is marked `[UNVERIFIED]`.

## 1. Theme model — CSS custom properties

The web client defines its theme with CSS custom properties on `:root` and derives every
surface from HSL components. The dark theme base (`themes/dark/theme.css:1`):

| Token (dark) | Value | Effective result |
| --- | --- | --- |
| `--background-hue` | `0` | neutral grey |
| `--background-saturation` | `0%` | |
| `--background-lightness` | `7.96%` | body background ≈ `hsl(0,0%,7.96%)` |
| `--theme-primary-color-hue` | `116` | green primary (Emby green family) |
| `--theme-primary-color-saturation` | `41.7%` | |
| `--theme-primary-color-lightness` | `50.2%` | primary ≈ `hsl(116,41.7%,50.2%)` |
| `--theme-text-color-hue/saturation/lightness` | `0 / 0% / 100%` | white text |
| `--theme-text-color-alpha` | `1` | |
| `--theme-secondary-text-color-alpha` | `0.6` | muted/secondary text |
| `--theme-accent-text-color` | `var(--theme-accent-text-color-darkbg)` → `#6ccf65` | green accent text |
| `--theme-accent-text-color-alt` | `hsl(209, 100%, 50.2%)` | blue link/accent |
| `--button-background-*` | background hue/sat, lightness = bg + 12%, alpha `.7` | translucent raised buttons |
| `--card-background-*` | background hue/sat, lightness = bg + 12%, alpha `.7` | cards (`defaultCardBackground`, `.cardContent-background`, `.visualCardBox`, `.paperList`) |
| `--input-background-*` | bg hue/sat, lightness = bg + 12% | input and select fields |
| `--header-background` | `hsl(bg hue, bg sat, bg lightness + 5%)` | sticky header background |
| `--header-blur-background` | `rgba(40, 40, 40, .7)` | blur fallback header |
| `--line-background` | `hsla(text hue, text sat, text lightness, .14)` | 1px-like divider lines |
| `--line-size` | `0.08em` (`.04em` at 2× DPR, `.02em` at 3× DPR) | hairline thickness |
| `--docked-drawer-background` | `hsla(bg hue, bg sat, bg lightness + 16%, .2)` | docked drawer |
| `--dialog-border-width` | `0` | borderless dialogs |
| `--focus-background-*` | `0 / 0% / 100%` | focus highlight = solid white |
| `--focus-text-color-lightness` | `0%` | focus text = black |
| `--slider-lower-opacity` | `.7` | |
| `scrollbar-color` | `hsla(..., .45) transparent` | |

Light theme (`themes/light/theme.css`) defines the same variable set with light values (the
full file is saved in `live-evidence/`). Switching theme is a runtime change of skin/theme via
`skinmanager.js`; the `display.html` settings page builds a theme selector from
`skinManager.getThemes()` and marks `isDefault` / `isSettingsDefault` entries
(`settings/display.js`). `[SRC-WEB]`

### Colours measured from the genuine runtime screenshot (`startup-welcome.png`)

| Sample location | Hex | Note |
| --- | --- | --- |
| Page background | `#1E1E1E` | matches ~13% lightness (screenshot from 26.0.58, whose theme may differ slightly from the 4.10.3.0 CSS above) |
| Primary button fill (`Next`) | `#353535` | rounded pill button (`raised block btnWelcomeNext`) |
| Primary text on background | `#F2F2F2` | near-white |
| Accent green in logo / link | Emby green (logo asset) | asset colour not tokenised |

### Semantic colours in dark theme CSS

| Use | Value |
| --- | --- |
| `.errorBanner` background | `#cc3232`, text `rgba(255,255,255,.9)` |
| `.warningBanner` | `rgba(255,69,0,.1)` bg, `#ff4500` text |
| `.errorColor` | `#ea3841` |
| `.warningColor` | `orange` |
| `.starIcon`, `.mediaInfoTimerIcon` | `#cb272a` |
| `.filter-active` | `#03a9f4`, white text |
| `.button-submit` | primary hue/sat/lightness at alpha 1, white text |
| `.playedIndicator`, `.countIndicator`, `.itemProgressBarForeground` | primary colour |
| `.toggleSwitch` off | bg lightness + 11.7% |
| `.emby-toggle:checked ~ .toggleSwitch` | primary colour |
| `.downloadbutton-icon-on/complete` | `#4285f4` |
| `.recordingIcon-active` | `#c33` |

Source: `themes/dark/theme.css` `[SRC-WEB]`.

## 2. Shape, spacing and depth

| Aspect | Observed value / behavior | Evidence |
| --- | --- | --- |
| Corner radius | Playful rounded UI: welcome **Next** button and inputs are pill/rounded (visually ≈ 22–26 px on a 720 px-high screenshot); sign-in fields/buttons rounded ≈ 8–10 px | screenshot; `[UNVERIFIED]` exact CSS values not captured |
| Primary button height | ≈ 50 px at 1280×720 in welcome screenshot | screenshot |
| Dialog style | borderless (`--dialog-border-width:0`), dark neutral surface (`--background-hue:240; sat 3.4%; lightness 16.4%`), shadow `inset 0 0 0 .07em rgba(0,0,0,.2), 0 .56em 2.8em rgba(0,0,0,.55)`; backdrop blur `blur(4em) saturate(2.1)` when supported | theme.css `.dialog`, `.dialog-blur` |
| Drawer style | main drawer bg = background lightness +10%; docked drawer var; undocked = `hsla(bg, .7)` with backdrop blur | theme.css |
| Focus ring | focus background = white (`--focus-background-lightness:100%`), focus text = black; list items/cards invert to white bg + black text on focus-visible; TV focus adds shadow `0 .25em .4375em rgba(0,0,0,.25)` | theme.css `.listItem:focus-visible`, `.card:focus` |
| Lines | `--line-size` var-based hairline; list containers `.listItems-border`, `.collapseContent` use `var(--line-size) solid var(--line-background)` | theme.css |
| Typography | Material icon font used for icons via `md-icon` classes/codepoints (e.g., `&#xe5C8;` forward arrow on Next; `person`, `tv`, `audiotrack`, `photo_camera` icon names from routes). Body font family/sizes: `[UNVERIFIED]` (not extracted from CSS) | `startup/welcome.html`, route objects |
| Motion | `apploader.js` splash timing; `mainAnimatedPages` body class; `headroom` header class; CSS transitions implied (`transition:opacity .3s ease-out` on header gradient). App-level transition/order settings in `settings/appgeneral.html`. Exact animation durations `[UNVERIFIED]` | `index.html`, theme.css |
| Iconography | Material Design icon set (ligature/codepoint names in route `icon` fields: `&#xe88a;` Home, `&#xe87d;` Favorites, `&#xe8b6;` Search, `&#xe8B8;` Settings, `&#xe038;` Playback, `&#xe01c;` Subtitles, `&#xe333;` Display, `&#xe312;` keyboard, `&#xe7f4;` Notifications, `&#xe5db;` Downloads). Icons are rendered as font glyphs; do not copy the font, use vector/icon-font of our choosing | `app.js` route objects, `welcome.html` |
| Logo / branding | Emby wordmark with green play-diamond glyph. Reference asset `icon.png`/`logowhite.png` exist in the Electron repo; **do not copy Emby trademarks/artwork** into the launcher. Use the launcher's own name/branding | `emby-theater-electron/icon.png`, `logowhite.png`, screenshot |

## 3. Component conventions (BEM-like CSS classes in the web client)

| Component family | Classes observed | Notes |
| --- | --- | --- |
| Page root | `.view`, `.flex`, `.flex-direction-column`, `.flex-grow`, `.withTabs`, `.skinBody`, `.mainAnimatedPages`, `.noHeader`, `.hide` | flex column full-height layout |
| Header | `.skinHeader`, `.headroom`, `.flex`, `.align-items-center`, `.headerTop`, `.headerLeft`, `.headerMiddle`, `.sectionTabs`, `.headerRight`, `.headerSection`, `.focuscontainer`, `.focuscontainer-x`, `.navout-x` | fixed top, header sections hold dynamic buttons |
| Scroller | `emby-scroller` custom element (`is="emby-scroller"`), `.viewScroller`, `data-horizontal`, `data-focusscroll`, `data-centerfocus`, `data-forcescrollbar`, `.scrollSlider` | kinetic/scroll container with scroll buttons (`emby-scrollbuttons`) |
| Tabs | `emby-tabs` / `tabbedView`, `.tabContent`, `.tabContent-positioned`, `.emby-tab-button`, `.emby-tab-button-active` | Home (Home, Favorites), libraries, settings groups |
| Buttons | `emby-button`, `.raised`, `.block`, `.button-submit`, `.button-link`, `.paper-icon-button-light`, `.btnWelcomeNext`, `.btnPlay`, `.btnShuffle`, `.btnClearTrackSelections` | `raised` = translucent filled; `paper-icon-button-light` = round icon button (inactive hover/active bg `hsla(text, .1)`) |
| Inputs | `emby-input`, `emby-textarea`, `emby-select`, `emby-multilineselect`, `emby-checkbox`, `emby-toggle`, `emby-radio`, `emby-slider`, `.inputContainer`, `.selectContainer`, `.checkboxContainer`, `.checkboxListContainer`, `.fieldDescription`, `.selectLabel`, `.inputLabelFocused` | labels float/animate; focus box-shadow `0 0 0 .2rem hsla(primary,.6)` for inputs |
| Lists | `emby-itemscontainer`, `.itemsContainer`, `.listItem`, `.listItem-content`, `.listItem-body`, `.listItemImage`, `.listItem-overflowButton`, `.listItem-border`, `.listItem-hoverable`, `.navMenuOption`, `.navMenuOption-selected`, `.settingsMenuListItemBody` | two-line (title + secondary text) rows; selection shows primary bar |
| Cards / media tiles | `.card`, `.card:focus`, `.card-focustransform`, `.cardContent-background`, `.cardBox-sideFooter`, `.cardContent-bxsborder`, `.defaultCardBackground`, `.visualCardBox`, `.paperList` (all verified in theme.css); tile creation lives in `modules/cardbuilder/cardbuilder.js` | Cards use `card-background` surface at alpha .7; focused cards get inline white background, black text and shadow; other tile classes from `cardbuilder.js` were not individually verified here |
| Dialogs | `dialog`, `.dialogContainer`, `.dialog-blur`, `.dialog-fullscreen`, `.formDialog`, `.formDialogFooter`, `.dialogHeader`, `.dialogContentInner`, `.actionSheet`, `.actionsheetDivider` | `dialogHelper` creates/opens dialogs; action sheets are mobile bottom-sheet variant |
| Toasts/snackbars | `toast-large` (dark theme rule); module `modules/toast/toast.js` is in the import map | `modules/toast/toast.js` source was not fetched, so exact general toast class names are `[UNVERIFIED]`; `toast-large` is verified in theme.css |
| Loading | `.mdl-spinner__layer-1` (accent colour), `.progressring-spinner` (primary colour), `.app-splash`, `.app-splash-progress` | `themes/dark/theme.css`, `apploader.js` / `index.html` splash container; loading overlay module `modules/loading/loading.js` exists |
| Media/playback | `videoOsdBottom`, `videoOsdBottom-maincontrols`, `videoOsdBottom-buttons`, `videoOsdBottom-buttons-topright`, `videoOsdBottom-tabs`, `videoOsdBottom-center-controls`, `videoOsdBottom-center-controls-btnPause`, `btnPreviousTrack`, `btnNextTrack`, `btnRewind`, `btnOsdFastForward`, `btnAudio`, `btnSubtitles`, `btnChapters`, `btnPlayQueue`, `btnMute`, `btnVideoOsd-stop`, `btnPlaybackSpeed`, `btnOsdRepeatMode`, `btnOsdShuffle`, `upNextContainer`, `osdPosterContainer`, `sliderContainer`, `mediaInfoItems` | Verified class names in `videoosd.html` (17.8 KB static OSD template). Some are state-toggle buttons (`-active`, `-hidden`). See `Pages/Playback/Video-Player.md`. |

## 4. Layout grid and responsive behavior

- Layout is flexbox/rem-based (`em` sizing tied to root font size). `emby-scroller` provides
  horizontal and vertical scrollers with optional scroll buttons and focus scrolling.
- Breakpoints observed in theme CSS: `max-width: 50em` (≈ 800 px at 16 px base) separates mobile
  from wide layouts, e.g. `.detailButton-primary` changes surface below 50em. `@media (pointer:fine)`
  gates hover effects (hover states are not shown on touch/TV); `(hover:hover)`-style logic is
  implemented via pointer media queries.
- TV mode (`layoutmanager.tv`): larger focus outlines/shadows, focus-driven scrolling,
  horizontal home tabs (`home_horiz`), drawer shows user/server/settings rows, hover play button
  hidden. `[SRC-WEB]`
- `headroom` header collapses/hides on scroll; `headroom-scrolling` adds backdrop.
- `--line-size` scales down with device pixel ratio (`0.08em → 0.04em → 0.02em`).

## 5. Design tokens for the WPF rebuild (not a copy)

These are **new token names** for Emby External Launcher; values are chosen to match the
reference's visual *language* (dark neutral surfaces, green accent, rounded translucent controls,
white focus inversion) while retaining the launcher's own brand.

| Launcher token | Dark suggestion | Reference anchor |
| --- | --- | --- |
| `Color.Background` | `#1E1E1E` | measured screenshot / dark bg |
| `Color.SurfaceRaised` | `#353535` (≈ 70% opacity possible) | measured button; theme `bg + 12%` |
| `Color.SurfaceCard` | `#2F2F2F` (bg + 12% at alpha .7 over bg → ≈ #2E2E2E) | theme card formula |
| `Color.HeaderBackground` | `#212121` (bg + 5%) | theme header formula |
| `Color.Divider` | `#FFFFFF24` (`rgba(255,255,255,.14)`) | theme line formula |
| `Color.TextPrimary` | `#F2F2F2` | measured |
| `Color.TextSecondary` | `#F2F2F299` (60% alpha) | theme secondary alpha .6 |
| `Color.Accent` | `#6CCF65` (dark-bg accent), `#4DB457` primary variant | theme accent |
| `Color.AccentAlt` | `#0A84FF` (hsl 209 100% 50.2%) | theme accent alt |
| `Color.Error` | `#EA3841` (error text), banner `#CC3232` | theme |
| `Color.Warning` | `#FF8C00` / `#FF4500` | theme |
| `Color.FocusBackground` | `#FFFFFF` | theme focus |
| `Color.FocusForeground` | `#000000` | theme focus |
| `Radius.Control` | Pill for primary CTA (≈ 24 px), 8–10 px for inputs | screenshot |
| `Radius.Card` | 6–8 px (not verified) | `[UNVERIFIED]` |
| `Spacing.Unit` | 4 px base; common steps 8 / 12 / 16 / 24 / 32 | `[INFERRED]` from rem/em layout |
| `Elevation.Dialog` | `0 8px 40px rgba(0,0,0,.55)` (`.56em`×2.8em at ~16px → 9px/45px) | theme dialog shadow |
| `Elevation.TvFocus` | `0 4px 7px rgba(0,0,0,.25)` (`0 .25em .4375em`) | theme TV focus |
| `Focus.Ring` | Inverse surface (white bg, black text); for WPF also add a 2 px accent outline for keyboard accessibility (new, not a copy) | theme focus model |
| `Motion.Fast` | 120 ms; `Motion.Normal` 180 ms (launcher already uses 180 ms page transitions in `MainViewModel` per `Progess.md`) | launcher existing / `[INFERRED]` |

Card geometry from the current launcher (for continuity): poster width default 164 px
(`DisplaySettings.PosterWidth`), image request widths 300 px posters / 1280 px backdrops
(`PerformanceSettings`), grid density 1/2, list vs grid default. Keep those and align visuals
to the tokens above rather than hard-coding new values.

## 6. Accessibility and focus

- The web client is designed for directional-remote navigation: `focusmanager.js`,
  `focuscontainer`, `focuscontainer-x`, `emby-focuscontainer`, `data-focusabletype="autofocus"`
  attributes, and visible focus inversion. WPF already has keyboard focus/`FocusVisualStyle`; the
  launcher should verify visible focus rings in both themes (`Progess.md` lists this as unverified)
  and adopt the reference's self-evident focus inversion for tile lists.
- Hover-only affordances are gated by `pointer:fine`; the WPF equivalent should keep all actions
  reachable by keyboard and context menu.
- Buttons carry `aria-label`/`title` in web markup; WPF controls should set `AutomationProperties.Name`.
  This is a new requirement, not copied code.

## 7. Implementation Blueprint for Emby External Launcher

- **Where tokens live today:** `src/EmbyLauncher.App/Themes/DarkTheme.xaml`,
  `LightTheme.xaml`, and `Views/Shared.xaml` resource dictionaries. Extend these dictionaries
  with semantic keys (`BackgroundBrush`, `SurfaceRaisedBrush`, `SurfaceCardBrush`,
  `AccentBrush`, `TextPrimaryBrush`, `TextSecondaryBrush`, `DividerBrush`, `FocusBrush`,
  `CardRadius`, `PillRadius`) instead of adding literal hex values in views.
- **Required components:** a reusable `MediaCard` style/template for poster/backdrop tiles with
  focus inversion; pill `PrimaryButton` style; `EmbyTextBox` style with focus glow; `Toast`
  presenter already exists (`MainViewModel.ShowToast`, `Progess.md` A.9); dialog style for modal
  messages; skeleton/placeholder rectangles while images load (launcher already shows poster
  placeholders per `Progess.md` G.4).
- **ViewModels/services:** no service change is needed for tokens; bind `DisplaySettings.Theme`,
  `PosterWidth`, `GridDensity`, `ShowMetadata`, `AnimationsEnabled` from
  `SettingsManager.Current.Display` and apply resources at runtime (currently mostly at next start —
  see `Migration/Existing-App-Audit.md`).
- **Acceptance tests:** (1) dark and light resources resolve for all semantic keys; (2) focus
  state on a card and a button is visibly distinct in both themes (smoke/appearance test);
  (3) card size follows `PosterWidth`; (4) no image/brand text from Emby assets is present in the
  output folder; (5) contrast ratio of text vs background ≥ 4.5:1 for normal text (new check).
