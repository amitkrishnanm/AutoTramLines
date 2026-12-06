# Auto Tram Lines

[![Paradox Mods](https://img.shields.io/badge/Paradox%20Mods-170546-blue.svg)](https://mods.paradoxplaza.com/mods/170546/Windows)
[![Cities: Skylines II](https://img.shields.io/badge/Cities:%20Skylines%20II-Mod-orange.svg)](https://www.paradoxinteractive.com/games/cities-skylines-ii)
[![Version](https://img.shields.io/badge/Version-1.0.2-green.svg)](https://mods.paradoxplaza.com/mods/170546/Windows)
[![License: All Rights Reserved](https://img.shields.io/badge/License-All%20Rights%20Reserved-red.svg)](LICENSE.md)
[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-kl09joker-yellow.svg)](https://buymeacoffee.com/kl09joker)

**[Available on Paradox Mods](https://mods.paradoxplaza.com/mods/170546/Windows)** · **[Paradox Forum Discussion](https://forum.paradoxplaza.com/forum/threads/auto-tram-lines.1952995/)** · **[Buy Me a Coffee](https://buymeacoffee.com/kl09joker)**

**Auto Tram Lines** automatically plans and builds complete, functional tram networks across your existing city tram infrastructure (dedicated tram tracks and tram-enabled streets) — with interactive 3D route preview and track diagnostics before anything is built.

---

## How to Use

1. Build your city's tram tracks or tram-enabled roads along with at least one **Tram Depot**.
2. Open **Auto Tram Lines** from the top toolbar tram menu button (or **Options → Mod Settings → Auto Tram Lines**).
3. On the **Lines Planner** tab, select **All City** or a specific **District**, inspect any network diagnostics (disconnected islands or double-track dead-end stubs), and click **Calculate Tram Plan**.
4. Hover proposed routes in the **3D preview**, toggle individual lines or stops, adjust stop placement/fleet/fare options under **Settings**, and click **Build Selected**.

---

## Features

- **Existing Tram Track Routing**: Automatically builds loop, shuttle/corridor, and depot-connected tram routes across both dedicated tram tracks and streets with tram rails, respecting lane-level turn connectivity, one-way loops, and single-track reversing termini.
- **Track & Dead-End Diagnostics**: Flags disconnected track networks missing a Tram Depot and highlights double-track dead-end stubs needing turnaround loops while cleanly trimming unreachable stubs from generated routes.
- **3-Tab Transit Hub**:
  - **Lines Planner**: Interactive 3D route preview, multi-variant generator, per-line and per-stop toggles.
  - **Stops Generator**: Standalone median or curbside tram stop placement across tram corridors in a selected district or citywide.
  - **Settings & Tools**: Stop spacing/density tuning, median vs. curbside preference, stop shelter & tram vehicle selectors, ticket fare control, **Repair Broken Tram Lines**, and **Clear Unused Stops**.
- **District Scoping & Vibrant Palette**: Plan routes or clean up stops per city **District** or citywide, using per-depot color families or 16 vivid transit colors.
- **Traffic Mod & Auto Bus Lines Coexistence**: Coordinates safely via `TrafficCompatSyncSystem` when **Traffic** mod and/or **Auto Bus Lines** are active so custom lane connections and tram track PathNodes stay synchronized.

---

## Development

### UI Development
```bash
cd ui
npm install
npm run build   # compile once
npm run dev     # watch mode
```

### C# Build
```bash
dotnet build -c Release   # compiles, builds UI, and deploys to local CS2 Mods folder
```

---

## Localization

UI, Mod Settings, and status text are loaded from embedded JSON files under `locales/<locale>.json` (`locales/en-US.json` is the English source).

- Supported Cities: Skylines II locales: `en-US`, `de-DE`, `es-ES`, `fr-FR`, `it-IT`, `ja-JP`, `ko-KR`, `pl-PL`, `pt-BR`, `ru-RU`, `zh-HANS`, `zh-HANT`.
- Keep `{0}`, `{1}`… formatting placeholders intact when editing or adding translations.

---

## License

This project is **All Rights Reserved** (free for players & monetized gameplay videos/livestreams and GitHub contributions; no reselling, paywalling, redistribution, or patent grant). See [LICENSE.md](LICENSE.md) for details.
