# UI Reference

This document defines how the files in `Design/`, `Icons/`, `Markets logo/`, and `Orbit Logo/`
are to be used when building and maintaining Orbit's UI.

1. **Visual reference only.** `Design/ux.png` and `Design/ui.png` (and every asset in `Icons/`,
   `Markets logo/`, `Orbit Logo/`) define appearance and layout only — colors, spacing,
   typography, iconography, proportions. They are not a specification of behavior.

2. **No functionality from images.** Nothing about how the application works, what data it
   shows, what it calculates, or how it connects to marketplaces may be inferred from what a
   screenshot happens to depict. Functional requirements come only from the project
   specification and the code that implements it.

3. **Appearance and layout only.** The references establish the intended look: dark theme,
   card-based layout, the icon rail, the currency/profit panel, typography scale, and so on.
   They do not define data models, business rules, or integrations.

4. **Match as closely as technically possible.** The shipped UI should track the reference
   pixel-for-pixel wherever the reference actually shows something: colors are sampled directly
   from the source PNGs (see `src/Orbit.App/Theme/Colors.xaml`), not estimated by eye.

5. **No invented visual elements.** No logos, icons, copy, components, pages, or visual details
   may be added beyond what's in the references or explicitly requested. Where a screen isn't
   covered by the references (see below), it's built from the same design tokens, not from
   invented decoration.

6. **Reuse existing SVGs.** Every icon and marketplace logo ships from `Icons/`, `Markets logo/`,
   and `Orbit Logo/` as provided, copied verbatim into `src/Orbit.App/Assets/`. None are
   redrawn or approximated with a different icon set. `Orbit Logo/Orbit Logo Blue.svg`,
   `Orbit Logo White.svg`, and `Orbit Logo Full.svg` are the project owner's official variants,
   copied verbatim into `Assets/Logo/orbit-blue.svg` / `orbit-white.svg` / `orbit-full.svg` — an
   earlier hand-recolored approximation of the blue variant was replaced once the real asset was
   supplied. `orbit-blue.svg` is used for the in-app header logo; `orbit-full.svg` (the tile
   version with its own background square) is used for the app/window/taskbar icon.
   `Assets/Icon/orbit.ico` is a multi-resolution (16–256px) icon rendered from `orbit-full.svg`,
   since no `.ico` was supplied directly.

7. **Ask, don't guess.** When an asset, screen, interaction, or design detail is unclear or
   missing from the references, the answer is to ask, not assume. This project's references
   cover exactly one screen — the dashboard. Every other screen (Settings & Filters, API
   Credentials, Safety Controls, Activity Log, Listings Table, Info) was mocked up separately
   using the same extracted design tokens and reviewed with the project owner before being
   implemented in XAML, rather than invented directly in code. Per the project owner, these
   screens are in-window pages (they swap the content area to the right of the icon rail — see
   `ViewModels/ShellViewModel.cs`), not separate popup windows. The font is Manrope
   (`Font/Manrope/Manrope-SemiBold.ttf` / `Manrope-ExtraBold.ttf`, supplied directly by the
   project owner as static files), used at exactly two weights app-wide — SemiBold (default
   body/UI text) and ExtraBold (headings, big numbers, buttons) — no other weight anywhere —
   bundled under `Assets/Fonts`. The app briefly switched to a Funnel Sans typeface in between;
   the project owner asked to go back to Manrope. Each file's internal family name is
   rewritten to be unique per weight (see the comment in `Theme/Typography.xaml`) — WPF groups
   same-typographic-family files together and silently falls back to a system font otherwise,
   which is what happened with the stock Manrope files the first time and cost real debugging
   time before the fix was found.

8. **Functional requirements come from the spec and code.** Scan intervals, fee calculations,
   safety limits, marketplace integrations, and every other behavior are defined by the project
   specification (`Orbit.Core`, `Orbit.Engine`, `Orbit.Marketplaces`) and its tests — never by
   what a mockup screenshot seems to imply.

9. **Figma as a reference source.** The API Credentials page (`Views/ApiCredentialsView.xaml`)
   was implemented directly from a Figma frame ("API Page") via the Figma MCP server, replacing
   the earlier 2-marketplace hand-built version. All icons on that page (status dots, Save,
   Remove, Test, the info-banner shield, and its close button) are the exact assets exported from
   that frame — `Assets/Icons/ApiStatus/*.svg` and `Assets/Icons/{save,remove,test-connection,
   shield-info,close}.svg` — not redrawn. The 5 marketplace badges on that page
   (`Assets/MarketLogos/Badges/*.png`) are likewise exported from Figma; they're a distinct,
   colorful "badge" style from the flat brand marks in `Markets logo/`, used only on this page
   because that's what the Figma frame specifies. Expanding the page to 5 marketplaces (adding
   Skins.com, DMarket, Skinport alongside PriceEmpire/CSFloat) followed directly from the Figma
   frame's content, not a guess. Real API clients for the non-PriceEmpire/CSFloat rows were added
   incrementally as each marketplace's public API was researched and confirmed working, per
   point 8 — see point 10 for the later Skins.com → CSMarketAPI / DMarket → Waxpeer rebrand.

10. **Figma-driven rebrand of two rows.** The project owner later edited the same Figma frame,
    renaming/reskinning two of the five API Credentials rows: "Skins.com" → "CSMarketAPI" and
    "DMarket" → "Waxpeer" (same positions, new logos exported from Figma as
    `Assets/MarketLogos/Badges/{csmarketapi,waxpeer}.png`, replacing `skinscom.png`/`dmarket.png`).
    Both are real, documented public APIs (`docs.waxpeer.com` /
    `api.csmarketapi.com/openapi.json`), backed by real clients (`WaxpeerClient`,
    `CsMarketApiClient`) per point 8 — not a visual-only reskin. `Marketplace.DMarket` and
    `Marketplace.SkinsCom` (and the old `DMarketClient`, which used Ed25519-signed requests) were
    retired along with the rename, since the Figma frame no longer references them anywhere.

## What's actually in the reference

- `Design/ux.png` — clean, high-fidelity dashboard mockup.
- `Design/ui.png` — the same dashboard, annotated to explain each element's purpose (used to
  confirm what each icon/button does, not to add anything not shown in `ux.png`).
- `Icons/*.svg` — Settings, Api, Info, Profile, Turn off, Drop down, and six chart time-range
  icons (Day, 1 Week, 1 Month, 3 Months, 1 Year, Max).
- `Markets logo/*.svg` — CSFloat, DMarket, Pricempire, Skinport, Skins.com.
- `Orbit Logo/orbit.svg` — the hexagon-star mark.

Do not simplify this into a browser-based app, and do not treat the above as license to
freehand new screens without checking the design tokens (or the project owner) first.
