# Project Agent Instructions — Emby External Launcher

Master development rules: `.opencode/agents/EMBY Launcher Dev Agent.md` (authoritative; keep intact).
Dedicated UI/UX agent: `.opencode/agents/ui-ux-designer.md` (use for UI/UX design, WPF/XAML implementation, visual inspection, and interaction testing).
Solution: `EmbyExternalLauncher.slnx` — WPF / .NET 8 (`src/EmbyLauncher.App`, `src/EmbyLauncher.Core`, `src/Emby.ApiClient`, `tests/EmbyLauncher.Tests`).
Project MCP servers (`figma`, `context7`, `github`, `windows-mcp`): `opencode.json`.

## Project-level skills

Installed skills are kept inside this repository and discovered automatically by OpenCode. Read the original `SKILL.md` in full before starting any relevant task; do not modify the original skill files unless explicitly asked.

| Skill | Location | Use when |
|---|---|---|
| `landing-page-design` | `.agents/skills/landing-page-design/SKILL.md` | Visual hierarchy, spacing, typography, motion, and complete interaction states for desktop screens and components |
| `ui-ux-pro-max` | `.agents/skills/ui-ux-pro-max/SKILL.md` | Visual direction, design intelligence, palettes, UX guidelines, WPF stack data (`data/stacks/wpf.csv`) |
| `frontend-design` | `.agents/skills/frontend-design/SKILL.md` | Layout composition, aesthetic direction, typography, avoiding generic defaults |
| `design-system` | `.agents/skills/design-system/SKILL.md` | Design token architecture and reusable component/style specifications |
| `accessibility` | `.agents/skills/accessibility/SKILL.md` | WCAG 2.2 AA contrast, focus visibility, keyboard navigation, accessible labels |
| `motion-design` | `.agents/skills/motion-design/SKILL.md` | Timing, easing, choreography, and restrained transitions |
| `wpf` | `.agents/skills/wpf/SKILL.md` | Native WPF/XAML templates, resource dictionaries, binding, MVVM, threading, rendering |

### Architecture guidance (native WPF / .NET 8)

For WPF architecture, MVVM, ViewModels and commands, services and dependency injection, Emby API integration, playback management, authentication/persistence, database and settings management, and refactoring, follow the existing C#/.NET 8 structure (`src/EmbyLauncher.App`, `src/EmbyLauncher.Core`, `src/Emby.ApiClient`) and `.opencode/agents/EMBY Launcher Dev Agent.md`. Keep UI and presentation logic separated from domain/business logic and repository/data access boundaries; prioritize dependency inversion, maintainability, and testability. Do not introduce Android or non-.NET frameworks or unnecessary architectural rewrites.

### Desktop adaptation of `landing-page-design`

The source skill is web/landing-page oriented. Translate applicable design principles into native WPF controls, resources, styles, templates, and animations: premium visual quality, AMOLED/near-black backgrounds with Emby-green accents, glassmorphism and translucent surfaces, typography and visual hierarchy, consistent spacing and alignment, large cinematic media artwork, responsive layouts, and polished hover, focus, active, loading, empty, and error states. Ignore web-only requirements (Tailwind classes, HTML/SEO/meta tags, `IntersectionObserver`, 390px viewport checks, marketing funnels, FAQ/CTA sections, 404 pages, favicons). Do not reproduce web landing pages or redesign screens without an explicit request; follow `04-Design-System.md` and `glassomorphism.md` where already defined.

## Safety

Treat `EMBY Theater APP REA Invastigation Docs/` as read-only. Do not commit, push, or change build configuration unless explicitly requested.
