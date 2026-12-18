# OpenUAD

A clean-room, open-source reimplementation of the naval strategy game
**Ultimate Admiral: Dreadnoughts**, in the spirit of **OpenMW** and **OpenRCT2**:
a new, GPL-licensed engine that plays the game's data files, with the
original game as a black-box behavioural reference only.

- **Engine-agnostic `.NET 8` simulation core** — pure C# class libraries with no
  renderer dependency, in `src/OpenUad.*`.
- **Godot 4 (`.NET` / C#) client** — a cross-platform 3D & UI frontend in
  `src/OpenUad.Client.Godot`.
- **First-class modding** — deterministic mod load order, CSV/override/JSON
  patching, and a clean mod API.

This repository contains **only the clean-room reimplementation**: original code,
original documentation and synthetic fixtures. It carries **no game-derived
material** — no decompiled code, addresses, identifiers, shipped parameter values,
captures or extracted assets. The native-evidence side of the work (decompilation,
parity oracle, probes and captures) lives in a private companion repository; see
[docs/RESEARCH-EVIDENCE.md](docs/RESEARCH-EVIDENCE.md).

## Campaign parity first

The goal is exact feature and behavioural parity with the supported vanilla
game build. The current campaign demo exercises the gameplay loop with simplified
rules and scenarios. Its routes, shipyards, encounters, blockades and peace offers
are prototypes with unverified vanilla behaviour.

Campaign development now prioritizes reproducing the original workflows and
rules. Gameplay improvements follow the vanilla baseline as opt-in changes.
See the [campaign parity plan](docs/openuad-architecture.md#campaign-parity-plan).

## Licence

GPL-3.0-or-later. See [LICENSE](LICENSE).

## Building

The simulation libraries target **.NET 8**; the Godot client targets **.NET 10**
and **Godot 4.8**.

```powershell
# Build the clean-room libraries and their test harnesses
dotnet build src/OpenUad.Core/OpenUad.Core.csproj -c Release
dotnet build src/OpenUad.Data/OpenUad.Data.csproj -c Release
dotnet build src/OpenUad.Assets/OpenUad.Assets.csproj -c Release

# Run the tests (they are console harnesses, not VSTest projects)
dotnet run --project src/OpenUad.Core.Tests -c Release
dotnet run --project src/OpenUad.Data.Tests -c Release
dotnet run --project src/OpenUad.Assets.Tests -c Release
dotnet run --project src/UadCalendar.Tests -c Release

# Build the Godot client
dotnet build src/OpenUad.Client.Godot
```

Run the Godot client with `scripts/run_godot.ps1` (it works around the WinGet
symlink shim that breaks the .NET bridge):

```powershell
.\scripts\run_godot.ps1 --path src\OpenUad.Client.Godot
```

## Layout

| Path | What |
| --- | --- |
| `src/OpenUad.Data/` | CSV dialect, `ParamStore`, mod overlay loader, save reader (net8.0) |
| `src/OpenUad.Core/` | Campaign, research, economy, diplomacy, ship design, battle (net8.0) |
| `src/OpenUad.Assets/` | Unity asset/mesh/texture readers and the Unity→Godot bridge (net8.0) |
| `src/OpenUad.Client.Godot/` | Godot 4 client (net10.0) |
| `src/UadCalendar/` | Game calendar leaf, **vendored** from the private repo's Phase 7a (see below) |
| `docs/` | Architecture and the research-evidence pointer |

## Vendored code

`src/UadCalendar/` is a clean-room leaf library copied from the private companion
repository's Phase 7a work. `OpenUad.Core` depends on it, and the private repo keeps
its own copy for its (dormant) toolkit projects, which is the source of record while
that toolkit is closed. It has no game-derived content and no external NuGet
dependencies.

## Parity captures and tables

The behavioural reference for `OpenUad.Core.Battle` and the campaign core is a set of
**recorded battles and decoded saves** produced by the private companion repository's
`UadBattleProbe` running in an isolated sandbox against a legal game installation, plus
the vanilla data tables the game ships. Those files are **not** in this repository.

Battle capture tests report a skip when the local fixtures are absent. To require them,
set `OPENUAD_BATTLE_FIXTURES` to the local directory containing `battle-probe/` and
the baseline tables. Run `dotnet run --project src/OpenUad.Core.Tests -c Release`.
An explicit path makes missing battle fixtures fail the run. The tests also look for
the same directory layout under an ignored `testdata/` directory.

Tracked replays print observed and simulated shell counts, hits, damage, and outcomes.
The broadside cases exercise the captured ship configurations at fixed close range.
Full capture instructions are in `docs/openuad-battle-capture.md` in the private
companion repository.

## Battle gunnery settings

The outfitter passes the selected model's barrel-length ratio to the battle
simulation. A ratio of 1 uses the gun's standard data. The battle reads fractional
short and long adjustments for fire rate, velocity, range and penetration from
the parameter table. OpenUAD scenarios can also set
`openuad_barrel_accuracy_min` / `_max` and `openuad_barrel_damage_min` / `_max`.
An explicit reload interval takes precedence over the tuned fire rate.

Pass `BattleConditions` to `BattleSimulation` or `BattleResolver.Resolve` to
supply independent percentage changes for daylight, weather, wind, sea state and
glare. Zero is neutral. Mark a fleet ship as the flagship to choose which ship
provides the proximity effect. The fleet resolver uses the first ship when no
flagship is designated.

## Design notes

See [docs/openuad-architecture.md](docs/openuad-architecture.md) for the layer
architecture, milestones and design rules, and
[docs/RESEARCH-EVIDENCE.md](docs/RESEARCH-EVIDENCE.md) for how this repository relates
to the private native-evidence work.
