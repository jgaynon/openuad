# OpenUAD Godot 4 (.NET / C#) Client

Visual frontend for **OpenUAD**, directly referencing `OpenUad.Core`, `OpenUad.Data`, and `OpenUad.Assets` (zero redistributed game assets).

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) for the client (Godot 4.8 targets `net10.0`); the engine-agnostic libraries stay on .NET 8
- **Godot 4.8 (.NET edition)** — install on Windows via:
  ```powershell
  winget install GodotEngine.GodotEngine.Mono
  ```

## Build & Run

Verify C# compilation from the repository root (works even without Godot installed):

```powershell
dotnet build src/OpenUad.Client.Godot/OpenUad.Client.Godot.csproj
```

Open `src/OpenUad.Client.Godot/project.godot` in **Godot 4 (.NET)** and press **F5** to launch the Campaign Overview, Research & Finances view, and live 3D Ship Constructor preview.

On Windows with the WinGet Mono package, launch through the repo script instead of `godot` on PATH: the WinGet symlinks in `%LOCALAPPDATA%\Microsoft\WinGet\Links` make Godot's .NET bridge stall after ".NET: Initializing module..." because it looks for its `GodotSharp` folder next to the unresolved executable path. `scripts/run_godot.ps1` resolves the symlink and runs the real console executable:

```powershell
.\scripts\run_godot.ps1 --path src\OpenUad.Client.Godot -- --screenshot shots\client.png --demo-hull
```

### Standalone campaign demo

Try the campaign map, fleet orders and auto-resolved encounters with fictional starter ships and
synthetic combat data. The demo runs without a Steam installation.

```powershell
powershell -File scripts/run_godot.ps1 --path src/OpenUad.Client.Godot -- --demo-campaign
```

**New demo** lets you choose a regional start. The **North Sea** start pits Britain against Germany.
**Western Pacific** starts Britain at Hong Kong and Japan at Yokosuka, with the Philippine Sea as the
patrol area. Both are fictional scenarios.

Declare war in **Fleet & Battles**, then order a patrol in **Campaign Map** and advance until the
fleets meet. Select a ship in the deployment panel and choose **Auto-resolve battle**. You can
start another demo or save once the turn ends. Saves from either scenario open in the same demo
mode and default to `user://demo-campaigns`. The tactical view and hull assembly require local game assets.

### Ship constructor

The client opens the local Steam `resources.assets` and builds each hull from the game's own prefabs: bow, stern and as many midsections as the displacement calls for, with the game's materials and textures. It then places a default outfit of guns, barbettes, towers, funnels, torpedo launchers and casemates on the prefab's mount points. Nothing is copied into the repository; everything is decoded in memory.

Mount positions, calibre limits, footprints, part weights and prices come from the game. The game has no
separate mount table, so the mounts are read from the prefabs. Which part goes where is OpenUAD's own rule,
not the game's auto-designer.

The statistics use the game's weight and cost model; see
[docs/RESEARCH-EVIDENCE.md](../../docs/RESEARCH-EVIDENCE.md) for where the full evidence lives.

Select **Order ship** while the fleet is in port to pay the displayed cost and queue the current
design. The yard builds one ship at a time, taking one month per 4,000 tonnes of displacement,
rounded up and capped at 120 months. The order keeps the original displacement, speed, armour
and loadout when you edit the constructor again. A finished ship joins at full condition once
the fleet is in port. **Fleet & Battles** shows queued ships and construction progress.
In the standalone demo, use **Order demo cruiser** to exercise the same process.

### Campaign saves

Use **Save campaign** and **Load campaign** after completing the current turn and any battle. OpenUAD stores
`.openuad` files in its own `user://campaigns` folder by default. **Load campaign** also accepts vanilla
`.bin` campaign saves (schema 53) read-only through a preview confirmation; the original `.bin` file is
never modified, and saving creates a new `.openuad` file in `user://campaigns`. Saves retain the
date, finances, research, diplomacy, commissioned designs, surviving ships,
readiness, fleet positions and routes in progress. Return to the fleet after a tactical
battle to apply the result before saving. Version 1 campaigns start with both fleets
in their home ports when opened in Godot. Stock version 2–6 maps gain the world ocean
routes and retain fleet positions and orders. Custom maps keep their routes and ports.

Load with the same local campaign and combat data used to save. The client also
needs the hulls and fittings for its tactical models. A failed load leaves the
current campaign open.

### Fleet and battles

In **Campaign Map**, select a location on the chart or in the destination list. Routes run
from the North Sea to the Indian Ocean via Suez or around the Cape of Good Hope, across the
Pacific to western North America, and across the North Atlantic to Halifax and the Caribbean.
The route around Cape Horn connects the Pacific and the Atlantic. Orders take the fastest route by
default. To take a different route, choose a sea waypoint in the route selector, such as
**Via Cape of Good Hope**, before queuing the order. The fleet continues to its destination after
passing the waypoint.
The sidebar shows travel time and port ownership. You can dock at ports your nation owns,
including Gibraltar for Britain. Port ownership is set by the scenario.
**Return to port** orders a return to your assigned home port.
**Next Turn** advances one month along the route. You can cancel a queued order before
departure. Once under way, the fleet follows its route to the destination and holds there.
Ships repair on arrival at port and at the end of subsequent months in port. Commission new
ships while your fleet is in port.

**Show world** switches to a world overview where you can select a destination and review the full
route. **Show region** zooms in around the selected location.
Land outlines are made with [Natural Earth](https://www.naturalearthdata.com/about/terms-of-use/)
1:110m data.

Use **Declare war** in **Fleet & Battles** to start a war with the rival. Each month, a ready rival
fleet can pursue an enemy already patrolling a sea area within three months' travel. Otherwise, it
heads to its assigned patrol area. The map sidebar shows where the rival fleet is sailing.
When ready hostile fleets finish their routes in the same sea area, **Next Turn** pauses on
**Fleet & Battles** so you can select which ships to deploy. Choose **Fight tactical battle**
or **Auto-resolve battle**. In the tactical view, **Resolve remaining battle** speeds through
the fight and **Return to fleet** applies the result. The same month then resumes and completes
before the next save.

In new campaigns, a ready fleet can blockade an enemy home port by holding a connected sea area.
A ready defender in the same area contests the blockade. Control is assessed after the month's
battles and earns war points while raising unrest in the blockaded nation. The map sidebar shows
active blockades.

When a peace offer becomes available, open **Review peace offer** in **Fleet & Battles**. Accepting
ends the war and lifts both blockades. Declining starts a cooldown, and **Decide later** leaves the
offer open. In new standalone demos, the destruction of a fleet can trigger a peace offer after
the battle ends.

### Battle

For a standalone skirmish, pick two hulls, a range and a seed, then start the battle. Drag to orbit and scroll to zoom. The same ships, range and seed always give the same battle. Penetration, hit chance, damage, fire and flooding follow the game's rules (see [docs/RESEARCH-EVIDENCE.md](../../docs/RESEARCH-EVIDENCE.md)); ship handling, aiming progress and where a shell lands are OpenUAD's own rules.

### Command line

Put these after `--`:

| Option | Effect |
| --- | --- |
| `--hull NAME` | Select a hull by its `parts.csv` name |
| `--tonnage N` | Set the displacement |
| `--camera DEG` | Set the camera angle |
| `--bare-hull` | Hide the fitted parts |
| `--demo-hull` | Use the stand-in that needs no game files |
| `--battle FIRST:SECOND` | Open a battle between two hulls |
| `--battle-range M`, `--battle-seed N` | Set the opening range and the seed |
| `--battle-time S` | Run this many seconds before showing the battle |
| `--battle-view 0`, `1` or `2` | Follow the first ship, the second ship or both |
| `--screenshot PATH` | Save a screenshot and quit |
| `--tab TEXT` | With `--screenshot`, show the tab whose name contains TEXT (e.g. `Fleet`) |
| `--load-vanilla-save PATH` | Load a vanilla schema-53 `.bin` save read-only at launch |
