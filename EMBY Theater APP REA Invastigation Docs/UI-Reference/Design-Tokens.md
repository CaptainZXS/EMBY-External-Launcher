# UI Reference — Design Tokens (Quick Reference)

This is the condensed token sheet. Full rationale and evidence are in
`../04-Design-System.md`.

## Reference theme values (verified, dark theme CSS `themes/dark/theme.css` 4.10.3.0)

| Token | Value |
| --- | --- |
| Background hue / sat / lightness | `0 / 0% / 7.96%` |
| Primary colour | `hsl(116, 41.7%, 50.2%)` |
| Text colour | `hsl(0, 0%, 100%)`, alpha `1` |
| Secondary text | same hue/sat/lightness at alpha `0.6` |
| Accent text (dark bg) | `#6ccf65` |
| Accent alt | `hsl(209, 100%, 50.2%)` |
| Button surface | bg hue/sat, lightness `bg + 12%`, alpha `0.7` |
| Card surface | same formula (`card-background`), alpha `0.7` |
| Input surface | bg hue/sat, lightness `bg + 12%` |
| Header background | bg hue/sat, lightness `bg + 5%` |
| Header blur background | `rgba(40,40,40,.7)` |
| Divider | text colour at alpha `.14` |
| Line width | `0.08em` (`0.04em` @2×, `0.02em` @3×) |
| Drawer (docked) | bg lightness +16%, alpha `.2` |
| Focus background / text | `white` / `black` (`0%` lightness) |
| Dialog surface | `hsl(240, 3.4%, 16.4%)`; border width `0` |
| Dialog shadow | `inset 0 0 0 .07em rgba(0,0,0,.2), 0 .56em 2.8em rgba(0,0,0,.55)` |
| Dialog blur backdrop | `rgba(0,0,0,.7)` + `backdrop-filter: blur(4em) saturate(2.1)` |
| Error banner | bg `#cc3232`, text `rgba(255,255,255,.9)` |
| Warning banner | bg `rgba(255,69,0,.1)`, text `#ff4500` |
| Error text | `#ea3841` |
| Warning text | `orange` |
| Rating star/timer | `#cb272a` |
| Filter active | bg `#03a9f4`, text `white` |
| Download/active sync | `#4285f4` |
| Played/count/progress | primary colour |
| Toggle off | bg lightness +11.7% |
| Slider lower opacity | `0.7` |
| TV focus shadow | `0 .25em .4375em rgba(0,0,0,.25)` |
| Mouse hover/active on icon button | text colour at alpha `.1` |
| Input focus ring | `box-shadow: 0 0 0 .2rem hsla(primary, .6)` |

## Measured from genuine runtime screenshot (`startup-welcome.png`, 1280×720, tv.emby.media 26.0.58)

| Sample | Hex |
| --- | --- |
| Page background | `#1E1E1E` |
| Primary pill button ("Next") | `#353535` |
| Main text | `#F2F2F2` |
| Button/text geometry | content column ≈ 732 px wide starting x≈268; Next button height ≈ 50 px, radius pill ≈ 24 px |

## Launcher token sheet (new names; implement in `Themes/*.xaml`)

| Token | Dark | Light (proposal; verify contrast) | Usage |
| --- | --- | --- | --- |
| `Color.Background` | `#1E1E1E` | `#F5F5F5` | page background |
| `Color.SurfaceRaised` | `#353535` (or `#FFFFFF12` overlay) | `#FFFFFF` | pill buttons, raised controls |
| `Color.SurfaceCard` | `#2E2E2E` | `#FFFFFF` | cards, rows |
| `Color.HeaderBackground` | `#212121` | `#FFFFFF` | header bars |
| `Color.Divider` | `#FFFFFF24` | `#00000024` | separators |
| `Color.TextPrimary` | `#F2F2F2` | `#1A1A1A` | primary text |
| `Color.TextSecondary` | `#F2F2F299` | `#1A1A1A99` | secondary text |
| `Color.Accent` | `#6CCF65` | `#2E7D32` (AA on light) | selection/progress/accent |
| `Color.AccentAlt` | `#0A84FF` | `#0057B8` | links/info |
| `Color.Error` | `#EA3841` | `#B3261E` | errors text |
| `Color.ErrorBanner` | `#CC3232` | `#B3261E` | banner background |
| `Color.Warning` | `#FF8C00` | `#8A4B00` | warnings |
| `Color.FocusBackground` | `#FFFFFF` | `#1A1A1A` | focus inversion bg |
| `Color.FocusForeground` | `#000000` | `#FFFFFF` | focus inversion text |
| `Radius.Card` | `8` | `8` | tiles/dialogs selection |
| `Radius.Control` | `22` (pill) / `8` (fields) | same | buttons/inputs |
| `Spacing.XS/S/M/L/XL` | `4 / 8 / 12 / 16 / 24` | same | layout |
| `FontSize.Title` | `28–32` (welcome h1 measured visual) | same | page headings |
| `FontSize.Body` | `14–15` | same | body |
| `FontSize.Secondary` | `12–13` | same | metadata lines |
| `Motion.PageTransitionMs` | `180` (existing launcher default) | same | navigation |
| `Elevation.Dialog` | `0 8 40 rgba(0,0,0,.55)` | `0 8 32 rgba(0,0,0,.25)` | dialogs |
| `Elevation.Focus` | `0 4 7 rgba(0,0,0,.25)` | same | list focus |

Typography defaults are `[UNVERIFIED]` from CSS; choose a Windows system font stack (e.g.,
"Segoe UI Variable", "Segoe UI") and confirm rendering, since the launcher is a Windows app.
Do not copy Emby fonts/icons/assets.

## Token usage rules for implementation

- Put tokens in `Themes/DarkTheme.xaml` and `Themes/LightTheme.xaml` (same keys) and map
  `ThemeMode.System` to the OS theme; views use `DynamicResource` for live theme switching.
- Cards, buttons, inputs, dialogs, focus visuals must reference tokens, not literals.
- Verify contrast (normal text ≥ 4.5:1, large text ≥ 3:1) in both themes in the acceptance phase.
