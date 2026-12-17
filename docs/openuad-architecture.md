# OpenUAD Architecture & Milestone Plan

**OpenUAD** is a clean-room, open-source reimplementation of the naval strategy game
**Ultimate Admiral: Dreadnoughts**, designed on the **OpenMW / OpenRCT2** model:

- **Zero redistributed assets**: Players supply their own legal game installation. OpenUAD reads the
  game's data tables, localization packs, meshes, textures, and audio directly from the local install
  (plus user-installed `Mods/` and custom asset packs).
- **Engine-agnostic `.NET 8` simulation core**: all game rules live in pure `.NET 8` C# class libraries
  (`src/OpenUad.*`) with zero renderer dependencies.
- **Godot 4 (.NET / C#) client**: MIT-licensed, cross-platform 3D & UI frontend directly referencing
  `OpenUad.Core.dll` and `OpenUad.Assets.dll`.
- **First-class community modding**: deterministic mod load order, native CSV/override/JSON patching,
  offline pre-flight validation, 3-way CSV rebase, and a clean C# mod API.

> **Clean-room note.** This repository contains only the clean-room reimplementation — original code,
> original documentation and synthetic test fixtures. The native-evidence side of the mechanics (the
> decompilation, parity oracle, probes and captures it was derived from) lives in the private companion
> repository; see [RESEARCH-EVIDENCE.md](RESEARCH-EVIDENCE.md).

---

## Layer Architecture

```mermaid
flowchart TD
    Install["Local UAD Steam Install\n(data tables, meshes, textures, Mods/)"]
    Assets["OpenUad.Assets (.NET 8)\nUnity asset reader + X-flip mesh/texture bridge"]
    Data["OpenUad.Data (.NET 8)\nCSV dialect, ParamStore, ModOverlayLoader, Saves"]
    Core["OpenUad.Core (.NET 8)\nCampaign, Research, Economy, Diplomacy, ShipDesign, Battle"]
    Client["OpenUad.Client.Godot (Godot 4 C#)\nWorld Map, Strategy UI, 3D Constructor, 3D Ocean Battles"]

    Install --> Assets
    Install --> Data
    Assets --> Data
    Data --> Core
    Assets --> Client
    Core --> Client
```

---

## Milestones

| Milestone | Projects | Scope | Exit Criteria |
| --- | --- | --- | --- |
| **M0 · Data & Asset Foundation** | `OpenUad.Data`, `OpenUad.Assets` | Exact CSV parsers, `ParamStore`, deterministic multi-mod `ModOverlayLoader`, install/version discovery, Unity asset extraction, and the save reader/writer. | Synthetic unit tests; clean load of mod `Mods/` folders and saves supplied by the player. |
| **M1 · Headless Campaign Core** | `OpenUad.Core` | `GameDate` (reusing `UadCalendar`), economy, research, provinces, diplomacy, and the turn loop. | Headless campaign runs against player-supplied tables/saves. |
| **M2 · Ship Designer Core** | `OpenUad.Core.ShipDesign` | Hull/part/component/gun/mount data models, displacement/weight/armour/speed/power/stability math, and mount/collision/fire-arc validation. | Offline ship-stat tests against synthetic fixtures. |
| **M3 · Godot 4 Strategy & Constructor Client** | `OpenUad.Client.Godot` | Campaign world map, Finances/Research/Politics/Fleet UI, and 3D Ship Constructor loading real meshes/textures. | Playable campaign + ship design + auto-resolve loop on Godot 4. |
| **M4 · Tactical 3D Battles** | `OpenUad.Core.Battle` + Godot 3D | Ballistics, penetration, section HP/fire/flooding, torpedoes, AI divisions, and 3D tactical combat. | End-to-end tactical battle and a playable campaign-to-battle loop. |

### Current status (2026-12-17)

- **M0–M3** are in place and build green.
- **M4 first version.** `OpenUad.Core.Battle` runs a deterministic battle and the client draws it in 3D.
  Still open: shell flight, AP/HE choice and torpedo faults are approximated; barrel length and barbette
  armour are not modelled yet; ship handling, aiming progress, shell placement and gun hit points are
  OpenUAD's own simple rules; flash fires, crew, smoke, spotting, formations, damage-control orders and
  most technology effects are missing. `BattleResolver` connects battles to the campaign (one battle per
  war each turn, losses applied, victory points awarded).

---

## Key Design Rules

1. **Exact data compatibility first**: preserve the CSV dialect's quirks while surfacing warnings instead
   of silent failures.
2. **Coordinate conversion in one place**: Unity is left-handed Y-up; Godot is right-handed Y-up.
   `OpenUad.Assets` owns the single Unity→Godot transform boundary so `OpenUad.Core` stays in the game's
   native coordinate space.
3. **Opt-in bug fixes**: structural issues found during parity work are fixed cleanly behind explicit,
   documented rules rather than silently diverging from the original behaviour.
