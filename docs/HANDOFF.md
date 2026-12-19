# OpenUAD handoff

Latest sessions: overnight 18–19 December 2026, then a follow-up on 19 December. Evidence and formulas live in the private research repository (`docs/campaign-parity-audit.md`, `docs/research/openuad-battle-formulas.md`, `docs/research/openuad-ship-weight-formulas.md`). This file names behaviour only. It contains no game values.

## What shipped

| Commit | Change |
|---|---|
| 2ae1afb | Load the campaign map tables from the game install |
| 0060051 | Charge imported crew training by fleet complement and crew pool |
| 35c91b7 | Charge imported ships their upkeep, building and commissioning |
| 6d8787c | Share minor allies' province income with imported major powers (imported China income now within 0.2% of the original) |
| 7262343 | Apply hull beam and draught to ship stat effects |
| 765a4c0 | Fight campaign battles with mixed squadrons and detection; `--campaign-battle SECONDS [--campaign-battle-finish]` CLI path |
| d164ccf | Let a hidden ship give itself away by firing |
| 42094bc | Add technology's share of ship stats |
| ada23b1 | Shade the campaign chart by who holds each province |
| 0412a85 | Price designs by the ship's own technologies (imported design cost moved from 0.66 to 0.96 of the original) |
| 2eed707 | Weigh parts by technology and take gun marks from it |
| 555b640 | Import each calibre's saved gun length and turret armour; main/secondary turret armour and barbette protection by calibre in designer and battle |
| 3d88672 | Weigh and price ammunition by technology |
| 5f4aa03 | Add range, bulkheads and quarters to the ship constructor, with a live weight and price header |
| 27abaa4 | Give battle each gun's own saved turret armour; casemates no longer count for barbette protection |
| f055e29 | Smoke screens: light cruisers, destroyers and torpedo boats lay a screen per side (Lay smoke order, G key, computer by chance); smoke lowers hit chance and detection |
| db8a629 | Darker grey-blue sky and sea, matched against a vanilla battle screenshot |
| 1f920fc | Shoot Info: the battle view lists every hit-chance factor for the commanded ship |
| 83c7c50 | The original's time compression steps (up to 30x) and softer wakes |
| 04bc5f0 | Technology lengthens smoke screens |
| 87de7a6 | Damage section map with structure and float figures for the commanded ship |
| c15aa0b | Gun list by calibre with ammunition left and guns ready |

Each behavioural commit had a Codex review; confirmed findings were fixed before pushing.

Design parity against 400 imported China designs (ours / original, by material weight): part rows 1.00, survivability 1.00, anti-torpedo 1.00, fuel 0.99, hull 0.98, torpedo 0.98, armour 0.93, engine 0.92, turret 0.90, ammunition 0.87, barrels 0.85. Whole-ship price 0.97.

## Test results (last full run)

- `dotnet run --project src/OpenUad.Core.Tests`: 138 passed, 0 failed, 9 skipped (skips need a local install or captures).
- `dotnet run --project src/OpenUad.Assets.Tests`: 19 passed, 0 failed.
- `dotnet run --project src/OpenUad.Data.Tests`: 7 passed, 0 failed.
- `dotnet build src/OpenUad.Client.Godot`: 0 warnings, 0 errors.

## Screenshots (in the research repo's `work/shots`, not committed)

- `campaign-battle-midfight.png`, `campaign-battle-result.png`: a six-against-six campaign battle played from the campaign and written back.
- `openuad-campaign-map.png` against `vanilla-campaign-map.png`: the political map.
- `vanilla-battle.png` (new reference), `openuad-battle-smoke.png`, `openuad-battle-sea.png`, `openuad-battle-shootinfo.png`, `openuad-battle-wakes.png`.
- `openuad-battle-sections.png`, `openuad-battle-guns.png`: the new damage map and gun list.
- `campaign-battle-result-2.png`: a six-against-six campaign battle with smoke, resolved and written back to the fleet (19 December re-check).
- `openuad-constructor-characteristics.png`: range, bulkheads and quarters sliders with the weight and price header.
- `openuad-constructor.png` against `vanilla-constructor.png` and `vanilla-constructor3d.png`.

## Decisions

- Radar has no detection effect. The evidence shows it only drives the UI radar ring and campaign mission weighting.
- Starting squadrons fall back to any nation's hull when a nation has none of a type. This was kept deliberately.
- The firing-reveal chance is 0 when the parameter is missing, so no random draw happens.
- Beam and draught sliders are neutral (mid-range) for campaign ships until designs save them.
- Smoke follows the ship-type `smoke` tag, not hull params; the computer lays smoke only when both sides are in sight, with a 10% chance every 10 s.
- Battle speeds follow the original's steps.
- Ammunition AP/HE split keeps single precision like the original (a review suggested decimals; not adopted).
- Per-gun saved armour is used by the designer's weight and price and by battle. Barbette protection follows calibre, not the main/secondary role.
- Design technology: a saved ship's technology list is used when present, minus components it does not carry. Otherwise a year-based list is used: every non-component technology of that year plus the newest component of each kind.

## Blockers

- Smoke cooldown technology: the original calls an unresolved helper after reading the cooldown, so OpenUAD leaves the cooldown unscaled.
- Smoke runs one screen per side; the original works per division, which OpenUAD does not model yet.
- Design price: the remaining gun gap (turret 0.90, barrels 0.85, ammunition 0.87) is the saved bore change (diameter offset), which needs the original's calibre interpolation. Armour price is 0.84 of the original; the cause is not yet traced (the 121 ships without belt rows are unarmoured torpedo boats, as in the original).

## Recommended next three tasks

1. Divisions in battle (formations, and smoke per division), the largest remaining battle gap in the research repo's parity backlog (`ROADMAP.md`).
2. Model the saved bore change (calibre interpolation) to close the last gun weight and price gap, then trace the armour price gap.
3. Constructor dockyard backdrop and side-on camera; then trace the armour price gap (0.84 of the original).
