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

## Campaign parity plan

The supported vanilla build defines the baseline. A playable prototype establishes
that the systems connect. Parity requires matching the original player actions,
eligibility, timing, outcomes and saved state, including behaviours that appear
unusual or inconvenient.

1. Inventory vanilla workflows and record each as unverified, partially matched
   or verified. Cover campaign setup, world map and task forces, dockyards and
   shipbuilding, economy and research, diplomacy and war, mission generation,
   battle handoff, and save/load.
2. Start with one vanilla campaign from setup through the first monthly turns.
   Record the available actions and the state before and after each transition.
   Use private static analysis to trace rules and call order, then check them
   against runtime observations from isolated saves on the same build.
3. Implement each verified contract in the clean-room core and expose the matching
   player workflow in Godot. Add original synthetic regression fixtures and run
   the comparison against local vanilla evidence. Keep native evidence and
   captures in the private companion repository.
4. Extend the comparison through fleet movement, a generated wartime mission,
   tactical or automatic resolution, campaign consequences, and save/reload.
   Track unresolved discrepancies explicitly. Defer gameplay improvements
   until the vanilla baseline is established and make them opt-in.

## Milestones

| Milestone | Projects | Scope | Exit Criteria |
| --- | --- | --- | --- |
| **M0 · Data & Asset Foundation** | `OpenUad.Data`, `OpenUad.Assets` | Exact CSV parsers, `ParamStore`, deterministic multi-mod `ModOverlayLoader`, install/version discovery, Unity asset extraction, and the save reader/writer. | Synthetic unit tests; clean load of mod `Mods/` folders and saves supplied by the player. |
| **M1 · Headless Campaign Core** | `OpenUad.Core` | `GameDate` (reusing `UadCalendar`), economy, research, provinces, diplomacy, and the turn loop. | Headless campaign runs against player-supplied tables/saves. |
| **M2 · Ship Designer Core** | `OpenUad.Core.ShipDesign` | Hull/part/component/gun/mount data models, displacement/weight/armour/speed/power/stability math, and mount/collision/fire-arc validation. | Offline ship-stat tests against synthetic fixtures. |
| **M3 · Godot 4 Strategy & Constructor Client** | `OpenUad.Client.Godot` | Campaign world map, Finances/Research/Politics/Fleet UI, and 3D Ship Constructor loading real meshes/textures. | Playable campaign + ship design + auto-resolve loop on Godot 4. |
| **M4 · Tactical 3D Battles** | `OpenUad.Core.Battle` + Godot 3D | Ballistics, penetration, section HP/fire/flooding, torpedoes, AI divisions, and 3D tactical combat. | End-to-end tactical battle and a playable campaign-to-battle loop. |

### Current status (2026-12-21)

- **M0–M3 foundations.** The data loader, headless campaign, designer and Godot views are in place.
- **M4 prototype.** The constructor can add a design to the player fleet. The fleet screen
  uses the same engagement for tactical viewing and auto-resolve. The campaign applies
  fleet losses, condition changes and wartime victory points before the next turn.
  The tactical view also supports a standalone two-hull skirmish.
- **Campaign map.** The playable theatre connects sea areas and ports across the North and South
  Atlantic, Mediterranean, Indian Ocean and Pacific. Fleets can dock at ports their nation owns.
  Fleet positions, sea passages and travel times use geographic IDs independent of the chart.
  The world overview supports route planning, and the regional view focuses on the selected
  location. The stock scenario has fixed ownership and passage access. Date-specific access
  and ownership are future scenario work.
- **Gunnery validation.** The battle core covers ballistics, layered protection, crew loss and gun
  tuning. Recorded replays expose gaps in firing eligibility, cadence and accuracy. These are open
  diagnostics for the tactical prototype.

### M4 playable checkpoint

In Godot, add a constructor design to the player fleet, engage the rival fleet, view or
resolve the battle, collect its result, and advance the campaign. Synthetic tests cover
fleet identity, the time limit, and applying the same result at most once.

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
