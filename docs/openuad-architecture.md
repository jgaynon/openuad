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

- **M0–M3 foundations.** The data loader, headless campaign, designer and Godot views are in place.
- **M4 prototype.** The tactical view runs a deterministic battle between two selected hulls.
  The campaign can resolve fleet engagements and apply losses, damage and victory points.
  The designer preview, the demo fleets and the tactical view have separate entry points.
  The fleet demo starts with auto-outfitted ships.
- **Gunnery validation.** The battle core covers ballistics, layered protection, crew loss and gun
  tuning. Recorded replays expose gaps in firing eligibility, cadence and accuracy. These are open
  diagnostics for the tactical prototype.

### Next M4 checkpoint

Connect the existing screens into a short playable campaign. Start with one player nation, one rival
and an engagement small enough to exercise manually and in an automated scenario.

1. Add the current constructor design to the player's fleet. Carry its identity, loadout and
   current condition into a campaign engagement.
2. Open that engagement in the tactical view and return its result to the campaign. Reuse the
   campaign's outcome handling so losses, surviving ship condition and victory points apply once.
3. Advance the campaign and verify the updated fleet across the next turn. Cover the state changes
   with a deterministic synthetic fixture and exercise the full path in Godot using local data.

Prioritize campaign or tactical defects that prevent this sequence from working. Keep individual
capture discrepancies in the research backlog until they affect that sequence or expose a
repeatable simulation defect. The checkpoint is complete when the player can take a design into
battle and continue the campaign with its outcome reflected in the fleet.

---

## Key Design Rules

1. **Exact data compatibility first**: preserve the CSV dialect's quirks while surfacing warnings instead
   of silent failures.
2. **Coordinate conversion in one place**: Unity is left-handed Y-up; Godot is right-handed Y-up.
   `OpenUad.Assets` owns the single Unity→Godot transform boundary so `OpenUad.Core` stays in the game's
   native coordinate space.
3. **Opt-in bug fixes**: structural issues found during parity work are fixed cleanly behind explicit,
   documented rules rather than silently diverging from the original behaviour.
