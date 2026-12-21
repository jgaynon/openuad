# OpenUAD handoff

Latest sessions: overnight 18–19 December 2026, a follow-up on 19 December, and overnight 19–20 December (the parity backlog: divisions' follow, retreat and torpedo evasion, battle fuel, gun cards, the damage map on each ship's outline, the computer's retreat and the battle speed curve). Evidence and formulas live in the private research repository (`docs/campaign-parity-audit.md`, `docs/research/openuad-battle-formulas.md`, `docs/research/openuad-ship-weight-formulas.md`). This file names behaviour only. It contains no game values.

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
| 4b93af1 | Side-on dockyard view in the ship designer |
| 61d70ba | Belt and deck technologies, inner armour layers and saved bow and stern thicknesses |
| 00e1e2a | Imported designs get per-hull citadel, bow and stern shares from their funnel and main turret positions |
| ac7fe29 | Widened bores move gun weights toward the next calibre; barbette technologies lighten only large guns |
| c56bf48 | Mines, minesweeping gear and depth charges add tons and price; component choice weights no longer count as tons; campaign ships pay no crew training cost |
| a7b8cfa | Imported torpedo tubes use the technology's torpedo mark |
| c1be767 | Technology shortens the smoke cooldown |
| 65c4346 | Battle divisions: ships of one type sail in columns of three or four behind a leader, each division lays its own smoke; new campaigns pay only the naval share of the state budget into naval cash |
| 7cdd3dc | Imported ships at sea low on fuel pay more upkeep |
| 2c05fac | New campaigns take the original's yearly income formula (base income by start decade plus province development); 1900 Britain starts with 1.21 billion against the original's 1.29 |
| 4027558 | New campaigns take each nation's starting government and main party into income and naval share, net out the army's allocation, and draw the original's random budget setting; yearly income matches the original's 1900 start exactly, cash within 6% |
| 19abc66 | New campaigns' starting cash varies by up to the original's randomness, seeded from the campaign |
| 4b9eb52 | New campaigns forecast a year of wealth growth on the state budget from government, budget size and start decade; the monthly naval budget against the original's 1900 start moved from 0.84–0.97 to 0.92–0.99 |
| 37538d3 | Imported ships refuel in their own ports each month: full when the port has room, 25 points when it is crowded |
| 5ecee45 | Imported task forces burn fuel for the distance they sail and the zone they hold, against each ship's range from its type, fuel technology and size, and draw fuel at sea from their nearest home port |
| da64528 | Imported task forces that reach a destination port dock there; forces with failed routes no longer burn fuel |
| 33ec9aa | Ships in an over-full port cost up to a quarter more to keep up |
| 75c9083 | Engine weight follows the hull's form and its beam and draught sliders; empty slider ranges take the parts table's default row |
| 7167855 | Fleets OpenUAD builds itself carry fuel and a range: they burn fuel for each month of a voyage by the great-circle length of the passage and fill up in any port they can dock at |
| 16b6e0a | Ships OpenUAD builds itself pay monthly upkeep from their price, more at sea and when low on fuel there; the fleet list shows fuel (screenshot `own-fleet-fuel.png`) |
| 199db29 | Maintenance technology lowers that upkeep, and fleets OpenUAD builds draw fuel at sea from their nearest dockable port |
| d61db99 | Theatre ports that match a game port by name take its capacity; a crowded port limits refuelling in port and at sea and raises upkeep for the fleet lying in it |
| 3d9b1df | Theatre ports named for a province with one game port (Malta, Bermuda) take that port's capacity |
| 21ebd4a | Battle divisions can sail in line abreast (Line abreast order, key L): each ship keeps station on the beam of the ship two places up, alternating port and starboard (screenshot `line-formation.png`) |
| 7cbd910 | Table-built campaigns keep the medium nations as minors: each month an unallied minor with a port may join a random major (base chance plus a liked bonus), adding a tenth of its province income to that major's budget, and an alliance lapses in heavy unrest after a year. The formation rate matches the vanilla China 1900 save series (6 to 7 a year) |
| bd95067 | Light divisions screen or scout for the flagship's division: at the start each may follow, screen or scout at vanilla's chances, taking the next free bearing (bow and stern first, beams last) at the screen or scout range (screenshot `division-screens.png`) |
| 8879334 | The player can split a ship off into its own division (X) or join it to the nearest other division (J); the new division keeps the old one's formation and spread (screenshot `division-split.png`) |
| 3c45edd | Screens and scouts close on the nearest enemy in sight: their station moves toward it by a share of their weapon reach set by the ship type (a tenth for the player's, seven tenths for the computer's) (screenshot `division-guards-close.png`) |
| 34dd5c1 | Screens and scouts start the battle on their stations, facing the flagship's heading, with their divisions in column behind them (screenshot `division-guards-placed.png`) |
| 1482804 | A ship split off takes what the original passes on: its old division's smoke screen and screen or scout order, starting in column at normal spread |
| bc961df | A light division that rolls "follow the flagship" falls in astern of the flagship division's last ship on a free bearing, and keeps re-taking the nearest one; a split ship keeps its division's follow order |
| 6283856 | Ships burn fuel in battle by throttle and size every three seconds, and the campaign takes it off their fuel (saved fuel and range for imported ships) |
| a29b25b | Graphical gun cards in the battle panel: a card per gun group and for the torpedo tubes, with a mount icon, calibre, rounds left and a loaded mark per mount |
| 8c91f6b | The damage map draws its sections on the ship's outline: a side view split at the waterline and a top view of the deck |
| 9b0e26a | Ships turn 85 degrees away from a torpedo whose track passes within the evade range: always for the computer, and for the player's followers in a division set to avoid torpedoes (button and V key) |
| c568195 | A Retreat order (button and R key) sends a division directly away from the enemy it fights; follow and guard orders end it and a split ship keeps it |
| b7dca61 | The computer's divisions retreat on their own when the median of their afloat ships' health (structure damage times flooding) falls below `division_retreat_threshold`, checked at the start and every 30 s |
| e758b6d | Ships and torpedoes move along the battle speed curve (`speed_threshold_n`, `speed_mult_n`), as the original's do: about twice their rated speed with the game's values. Guns and torpedoes aim at the moving speed, fuel throttle is rated over moving top speed, and capture replays convert recorded speeds back. With local captures the Repulse replay comparison, which failed before, now passes |
| 7e5b9cb | The damage map draws each ship's sections on its own outline, measured from its meshes: the side profile with superstructure above the waterline and the hull below, and its plan from above |
| 455fff6 | Ships get a cruising speed from their best cruising technology and cruise-speed stat effect (0.3 to 0.9 of top speed); at or below it battle fuel burns at the original's square-root rate, and the hit-chance cruise factor uses it instead of a fixed share. Loaded campaigns rework it |
| a04716d | Ships turn by the original's model: a turn rate falling with size and raised by turning technology and stats, a rudder that asks for less as the heading closes, a turn that builds at the ship's turn change, and a turn scaled by speed for size. Checked against a capture's opening turn |

| 89216c4 | A **Leave battle** button lets the player leave a campaign battle after 30 minutes when no enemy afloat that they can see is within gun range of one of their ships (ships with no usable gun reach nothing); the battle ends where it stands and is decided by harm taken |
| 5c1ffa3 | Ships gather and lose speed at the original's acceleration and deceleration: fast from a standstill and slow near 19 m/s, larger for small ships, scaled by acceleration technology and stats in low, middle and top speed bands, and changed by flooding. Loaded campaigns rework every derived ship value (turning was missed before) |
| d73bdb6 | Hits knock out the rudder (turns build five times slower) and the three engine rooms (each slows the ship) at the original's gun and torpedo module chances, and crews repair them every ten seconds unless the section is wrecked or flooded. The speed limit now follows the original's damage rule: engines, structure damage and flooding (eased by bulkheads) each slow the ship, capped alone and together. The battle panel lists knocked-out modules |
| f239367 | The engine rooms sit around each hull's engine room, midway between the end funnels inside the citadel, as in the original, and a magazine detonation can knock out the module low in its part of the hull |
| ad70eed | The chosen sea state sets how fast ships' acceleration swings, through the original's wave power (calm 0, then 4 to 12 by wave class), so ships gather speed more slowly in rough seas. Campaign battles have no weather yet and stay calm |
| 7cdd092 | Campaign battles roll their weather as the original does when a battle chooses none: time of day and weather by the accuracy table's weights, then the wind from the weather's range (clear 0–1 up to storm 4–5). The sea follows the wind. The battle view shows the rolled conditions in the scene and the status text |
| efadbfc | The computer's side-wide retreat in campaign battles: every 30 s each computer side weighs its fleet's estimated power (price, armour, crew, speed, firepower, ammunition and damage, as the original's power estimate) against the enemy's and calls a general retreat, or calls it off, by `general_retreat_threshold`. A retreating side's divisions turn away from the enemy. Skirmishes never retreat this way |
| d0fca73 | Graphics parity: the campaign map is redrawn as the original's pale paper chart (grey-green sea, nation colours toned toward the paper, thin dark borders, dark labels), and the battle sea is darker and hazier with less sun glare, closer to the original's |
| 676313e | Graphics parity: each ship's name plate shows its structure (green) and float (blue) bars, and names are green for the player's ships and red for the enemy's, as in the original |
| a14558a | AI personalities: computer nations take the personality the players table names (the original's historical AI), and campaign battles scale both retreat rules by its defence over offence (division 0.1–3, side-wide 0.01–1.5) |
| 59a814f | Name plate status icons: a red rudder wheel, a flame and waves over the bars while the rudder is jammed, a section burns or a section floods, left-aligned as in the original (drawn in code, no assets) |
| f63f18b | Whitecaps on the battle sea: wind-aligned foam streaks where the longer waves' crests meet, none on a calm sea, scattered in a moderate one and widespread in heavy weather; foam finer than a pixel fades to a faint sheen |
| 6544540 | Campaign battle types: each wartime meeting draws a battle or ambush type from `battleTypeEx` by weight (up to 60 draws, as in the original), which decides each side's ship types and counts and the starting range; a meeting no type fits is not fought. Fleets now start exactly the given range apart (they started range × √2 apart on a diagonal) |
| 61094a4 | Constructor basin: the shipyard water is sheltered (low ripples, no whitecaps), and the quays gain a stone coping, paving joints, rail tracks and storage tanks |
| f168461 | Random AI personalities: a saved ruleset option (`HistoricalAi`, default on) and a `--random-ai` launch flag; without the historical AI each computer nation takes one of the personalities marked random, all equally likely, drawn from the campaign seed and the nation so reloads keep it |
| 15d1224 | New-campaign screen: a New campaign button asks for the start year (one per decade), the nation (enabled major powers), the difficulty and the historical AI, and starts it with starting squadrons; `--new-campaign 1910:japan[:hard][:random-ai]` does the same at launch |
| 89d09bb | Constructor Overview panel: the design's figures (displacement, cost, build time, speed, engine, armour, crew, weights, design issues) move from the left column into a panel over the right of the view, names in white and values in light blue as in the original |
| 43b9ea9 | Constructor Sections panel: under the Overview, the design's thirty sections on its measured side and deck outlines, as the battle damage map draws them; both maps now outline each section |
| 81686d8 | Constructor Designs panel: the player's designs (one entry per plan among ships afloat and on order, with a count) over the top left of the view; choosing one loads its hull, tonnage, speed, armour and characteristics. `--load-design N` loads one at launch |
| 58ad429 | Constructor Crew Info: the Overview panel shows the design's complement, its training level (a new design starts at the least trained level in `crewTrainingLevels`) and that level's accuracy, aiming, reload and damage-control changes |
| 879ae11 | Crew training in campaign battles: a ship's training (0 to 100) picks a level, blended towards the next across each sixth, and the level's accuracy and reload replace the ship's crew multipliers on hit chance and gun reload. Campaign saves now include the crew levels in their battle fingerprint |
| 9e94490 | Monthly crew training: each month every crew in service gains or loses training between `min_training_points` and `max_training_points`, by the nation's training budget (×1.15 at sea, scaled by a random roll), and can only rise to `base_max_crew_training`. Ships still building, laid up or sunk do not train |
| 7062293 | Battle experience: after a campaign battle each surviving crew gains training for the damage it did to enemies and loses it for damage taken and crew lost, within the battle limits (half in the limited role). Ships are credited with every hit's damage, turrets and magazine detonations included. OpenUAD-built ships now keep their training beside their spec (`FleetShip.CrewTraining`), which fixes a crash in the next tactical battle after monthly training replaced a spec |
| 9e1dc50 | Imported crews in battle: an imported ship whose design the evaluator can price now carries its design's complement, so it takes casualties, can surrender and learns less for crew lost, as built ships do |
| 55b1407 | Crew aboard: imported ships fight with their saved share of crew and keep what is left; ships in port below `min_crew_threshold` are laid up short of crew, ships at sea keep sailing but are not sent to battle, and each month ships in port, under repair or laid up are refilled from the crew pool with its training |
| 1d208fe | Replenishment keeps the game's rounded crew share, so a fractional shortfall costs one more man the next month |
| 81cde2f | Damage control: pumps and fire fighting take technology and the `pump` and `fire_stop` stat effects, and campaign crews scale the damage-control stat (`fire_ex`) by their skill, which rescales pumps, fire fighting and module repair |
| bb99f7e | Crew training technology: researched `training_efficiency` raises the most a month can teach and `max_crew_training` raises the training ceiling, as add multipliers over the nation's researched technologies |
| 24ef6d9 | Crew aiming: campaign crews range faster by their whole training level times the blended aiming skill, plus one (Cadets at the base rate) |
| 54fa37d | Battle objectives: typed campaign battles carry their sides' `sink`, `kill`, `protect` and `sink_tonnage` objectives and their `BattleDuration`; the main side's objectives end the battle as soon as they are met (sink for the main side, kill and sink tonnage for the attacker), and when time runs out a failed protect gives the attacker the win |
| ad005b7 | Crew stations: a ship short of the crew its quarters call for (cramped quarters need the most) reloads guns and torpedoes more slowly, aims more slowly, shoots worse at long range and fights damage less well, by the `crew_*_penalty_*` parameters |
| fd1e8ac | Per-station crew: the crew is split into control (hull, towers, funnels), main guns, secondary guns and torpedoes; a shell hit takes crew from the stations in the struck section, by their share there and their damage multipliers, and each penalty reads its own station |
| 891c283 | Convoy transports: each side's transport count comes from the battle type's `MinTR`/`MaxTR`, and each is a random `tr` hull design (5,000-20,000 t, unarmed, tower and funnel, 11-14 kn) joining the battle in its own retreating division. Transports are battle-only (`isTempForBattle`), so fleet writeback already skips them, and the client clears its transport outfits only after handing them to the battle view |
| 8866f2e | Transport tonnage lottery: the factory now receives a per-transport seeded `BattleRandom` and each transport draws its tonnage inside the hull's 5,000-20,000 t range instead of taking the midpoint, so the same battle seed replays the same transports everywhere (review finding on 891c283; the `random_tonnage_low` draw semantics are undocumented in uadrecomp, so a uniform draw in range is a reversible choice) |
| cdcf70f | Scoreboard diff runner and soak test: `src/OpenUad.Scoreboard` loads each recorded vanilla save headlessly, rebuilds the same state with `CampaignFactory.FromSave` and diffs by area (cash, budget, research, construction, upkeep, fuel, crews, fleet movement, diplomacy) — read-only, saves are only ever opened. A soak test runs 60 turns on a data-made campaign (battles auto-resolve internally, `BattleRules` assigned after `CreateFromData`), checks save/reload parity through `RandomSeed` + `RandomDraws`, and pins that every nation starts fleetless until AI fleet generation lands. Runs with `OPENUAD_BATTLE_FIXTURES` set, SKIPs otherwise |
| a8e7c0e | Scoreboard review fixes and expanded soak parity: `OpenUad.Scoreboard` now requires `--install`, `--save-dir`, and `--out` (no hardcoded paths), validates argument bounds and bare output paths, uses nullable `Delta` instead of `NaN`, checks bilateral diplomacy in both directions, labels areas `compared` / `copy-roundtrip` / `not-in-save`, removes bogus budget-adjustment and hardcoded-default comparisons, and skips nations without saved research records (comment added in `CampaignFactory.FromSave`). `CampaignSaveTests.SoakTurns` now also checks state budget, fleet count, technology count and progress, province count/controller/population, and relation count/war state/tension across reload and one continued turn |
| fdc0710 | Vanilla saves in the Load dialog (read-only): **Load campaign** now opens the filesystem and accepts both `.openuad` and schema-53 vanilla `.bin` saves (routing `.bin` through the read-only preview confirmation, never modifying the original file). Imported vanilla campaigns now receive `BattleRules`, keep saving enabled (writing a new `.openuad` file in `user://campaigns`), skip tactical outfit reconstruction for blueprint-less imported ships, and skip attaching the synthetic North Sea theatre on `.openuad` reload. Added `--load-vanilla-save PATH` for launch verification; updated `CampaignSaveTests.FindSave`/`LoadVanillaTables` to check `OPENUAD_BATTLE_FIXTURES` and added a `.openuad` round-trip plus SHA-256 read-only check in `RealSave` |
| f7ac2b8 | AI ship designer and pre-game fleet generation (§21): `AiPersonality` now parses `buildRatio(class;weight)` overrides from `aiPersonalities.csv` (with `default_ai` fallback and preserved `(Id, Offense, Defense)` value equality). Added headless `AiShipDesigner` (pure `OpenUad.Core`, zero prefab dependency) to generate battle-ready surface warships (`bb`, `bc`, `ca`, `cl`, `dd`, `tb`) evaluated through `ShipDesignEvaluator`. Added `CampaignSimulation.AiFleets` (`GenerateStartingFleets`, `AiManageFleet`, `PickAiBuildClass`, `TryOrderAiShip`) simulating the `fleet_generation_*` preparation months deterministically. Added `AiFleetTests` (4 tests) and updated `CampaignSaveTests.SoakTurns` to start with real pre-warmed fleets (100 ships afloat across 10 major nations) |
| 50e3bd7 | Live AI shipbuilding and client integration (completes Item 3): added `ConfigureAiShipbuilding` (automatically restoring null personalities on reload) and `RunAiShipbuilding` inside `NextTurn()` (deterministic per-turn seed, cash reserve, `maxShipsPerNation`, `maxConcurrentBuilds`, `skipNations`, skips human and imported vanilla campaigns). Wired `GenerateStartingFleets` and `ConfigureAiShipbuilding` into `MainShell.PrepareFleets()` / `ConfigureBattleWeather()` (skipping the primary tactical rival whose 3D outfits are required by `BattleView`). Updated `RestoreFleetOutfits` to skip blueprint-less AI-built ships on `.openuad` reload. Added `LiveAiShipbuilding` test and enabled live AI shipbuilding in `SoakTurns` (100 → 136 deployable ships over 60 turns, 0 reload drift) |
| 00e592d | Turn-stepped scoreboard mode (Item 4): added `--step-turns` to `OpenUad.Scoreboard` to pair consecutive `(t(N), t(N+1))` saves per campaign, step OpenUAD one real turn via `NextTurn()`, and diff `cash` / `cash_delta`, `research`, `crews`, `fleet`, and `diplomacy` with median/mean/max absolute deltas and field histograms. Explicitly excluded the special `start` sentinel (`type=special`) in `AddResearch` with a `Note` instead of reporting it as a diff (snapshot run is now 26/26 saves, 0 diffs) |
| 495a90f | Economy and research parity fixes from `--step-turns` forensics: skipped minor nations in `CampaignSimulation.StartTurn` (vanilla keeps minor treasuries frozen; removes 1,226/1,226 minor cash-delta diffs); fixed `EconomyEngine.ReadDifficultyMultipliers` to match `ApplyDifficulty` (`AiResearch` fixed values for Easy and Normal, and `ai_difficulty_*_tension_multiplier` on all four branches); added the `1.1f` AI research multiplier in `ResearchEngine.ComputeMonthlySpeed` (`GetResearchSpeed` native branch). Cash diffs dropped 84.2% (2,912 → 460), research median delta dropped 71.5% (0.28 → 0.08 pts), and 6 of 10 major powers hit exact 0.00 on every tech on `replay-0 → 1` |
| 8e2cb7b | Outfit-free `BattleView` rendering and full AI building: `BattleView.StartFleetBattle` / `AddVisual` now accept nullable `OutfittedShip?` with a procedural stand-in hull safety net, and removed the primary tactical rival from `ConfigureAiShipbuilding`'s skip list |
| 77ad773 | Add `--fallback-hulls` flag and verify procedural `BattleView` fallback (`work/shots/fallback-hulls-battle.png`) |
| 9307eb5 | Real prefab rendering for imported vanilla and headless AI-built ships: added optional `HullPartName` and `SavedParts` to `FleetShip`, populated `HullPartName` in `AiShipDesigner` and both `HullPartName` + `SavedParts` in `CampaignFleet.ToFleetShip`. Added `ShipOutfitter.BuildFromSavedParts` to reconstruct imported vanilla ships from their real hull prefab and saved `(Name, X, Y, Z, Yaw)` placements. `BattleView.ResolveOutfit` / `AddVisual` now build real `OutfittedShip` prefabs on demand (matching each `ship.Guns[i]` to the nearest gun fitting node), reserving `BuildFallbackShip` as a last-resort / `--fallback-hulls` path. Added `--vanilla-battle` (capped 3v3 preview) and verified 6 real vanilla ships from `t0.bin` (`Sichuan` `ca_2` 35 parts, `Shouguang` `cl_1_rambow_3mast_early` 18 parts, `Y-2` `tb_highbow_large` 9 parts, `Thames` `cl_1_straightbow` 19 parts, `Zealandia` `b_2` 31 parts, `St George` `ca_3` 26 parts) |
| 5a43fe0 | Phase 0 UI: code-built dark `Theme` (`UiTheme`), reusable helpers (`Ui` — label/heading/button/panel/key-value row + `SimpleTable`), and a full-screen `MainMenu` (New / Load / Quit) shown on interactive launch (no CLI args) and hidden once a campaign starts or loads; `--menu` forces the menu for screenshots. CLI/screenshot paths unchanged. |
| e967461 | Phase 1 UI: replaced the campaign text dumps with structured panels — "Campaign Overview" (a "Your Nation" card, a nations table, and a diplomacy table with wars highlighted), "Research & Finances" (a finances breakdown table + research progress bars), and the fleet list (fleets + shipyards tables). Added `Ui.Scroll`/`SectionHeader`/`ProgressBar`/`Money`/`Signed`/`ClearChildren` helpers and a colored-row `SimpleTable`. |
| 58b3385 | Phase 2 UI: the Campaign Map is now the campaign hub — it is the tab a campaign lands on (new/load/launch), its sidebar leads with a one-line player status strip, and land provinces are clickable (`Territory` now carries id/name, `CampaignChart` hit-tests the nearest province and highlights it, and the sidebar shows the province's controller/population/development). |
| 9733a7d | Save-slot + Continue menu: `OpenUadCampaignSave.ReadSummary` reads a save's nation/year/turn/provenance without restoring it, and the main menu now offers New Campaign / Continue / Load Game / Quit, with a full-screen `LoadGameScreen` listing `.openuad` saves (nation, year, date, turn, last played, vanilla tag) and a browse fallback for vanilla saves. |
| a7964d2 | UI integration tests: new `OpenUad.Client.Tests` Godot project on Chickensoft `GoDotTest` + `GodotTestDriver` (both target net10.0 / Godot 4.8). 8 tests cover `Ui` helpers, `SimpleTable`, and `MainMenu` (button labels + event wiring) plus a `Fixture` smoke test. Run with `.\scripts\run_godot.ps1 --headless --path src\OpenUad.Client.Tests --run-tests --quit-on-finish`. |
| abd854b | Phase 3 UI (battle HUD & game feel): new `BattleResultPanel` after-action card (verdict title colour-coded, context/cargo lines, per-fleet tables of ship / fate / hits / accuracy / damage) shown over the 3D battle view when decided and reused as a campaign Fleet-tab card for fleet-battle results; removed the text report dump from the status label. `BattleView` HUD: Pause/Resume label synced to state, Space toggles pause, tempo readout (`paused` / `N× speed`) in the status line, tooltips on battle controls, and titled "Skirmish setup" / "Orders" panels. New `UiSfx` (procedural sine PCM `AudioStreamWav` click + victory/defeat chimes, no assets committed) and `ScreenFade` fade-in transitions (disabled for `--screenshot` runs), wired to menu/load-screen buttons and result cards. |
Each behavioural commit had a Codex review; confirmed findings were fixed before pushing.

Design parity against 400 imported China designs (ours / original, by material weight): part rows, survivability, anti-torpedo, hull, armour (bow and stern rows exact, rechecked), turret, barrels and torpedo 1.000; ammunition 1.004; fuel 0.985; engine 0.989 (was 0.916). Whole-ship price 0.999 (was 0.97).

## Test results (last full run)

- `dotnet run --project src/OpenUad.Core.Tests`: 203 passed, 0 failed, 9 skipped (skips need a local install or captures).
- `dotnet run --project src/OpenUad.Assets.Tests`: 20 passed, 0 failed.
- `dotnet run --project src/OpenUad.Data.Tests`: 7 passed, 0 failed.
- With `OPENUAD_BATTLE_FIXTURES` pointing at the local captures and tables (Release, rebuilt after Item 3 completion): Core 218 passed, 0 failed, 0 skipped (includes 5 `AiFleetTests`, `RealSave` with `.openuad` round-trip and SHA-256 read-only check, and the 60-turn soak test with pre-warmed fleets + live AI shipbuilding growing 100 → 136 deployable ships, `0.0E+000` reload drift, byte-identical re-serialization).
- `OpenUad.Core.Tests` (Release, rebuilt with `HullPartName`/`SavedParts` assertions, `OPENUAD_BATTLE_FIXTURES=E:\dev\uadrecomp\work`): 218 passed, 0 failed, 0 skipped.
- `dotnet build src/OpenUad.Client.Godot`: 0 warnings, 0 errors. `--load-vanilla-save <t0 copy> --vanilla-battle` screenshot (`work/shots/real-prefab-vanilla.png`) exited 0 and rendered all 6 real vanilla ships with their authentic prefabs and saved part placements (zero fallback hulls used).
- `OpenUad.Scoreboard` (Release, rebuilt after drift fixes): 0 warnings, 0 errors; `--step-turns` 23/23 transitions, 0 errors (`cash` 2,912 → 460, `research` 4,860 → 4,046 and median `|Δ|` 0.2757 → 0.0787).
- `OpenUad.Core.Tests` (Release, rebuilt after drift fixes, `OPENUAD_BATTLE_FIXTURES=E:\dev\uadrecomp\work`): 218 passed, 0 failed, 0 skipped.

## Screenshots (in the research repo's `work/shots`, not committed)

- `campaign-battle-midfight.png`, `campaign-battle-result.png`: a six-against-six campaign battle played from the campaign and written back.
- `openuad-campaign-map.png` against `vanilla-campaign-map.png`: the political map.
- `vanilla-battle.png` (new reference), `openuad-battle-smoke.png`, `openuad-battle-sea.png`, `openuad-battle-shootinfo.png`, `openuad-battle-wakes.png`.
- `openuad-battle-sections.png`, `openuad-battle-guns.png`: the new damage map and gun list.
- `campaign-battle-result-2.png`: a six-against-six campaign battle with smoke, resolved and written back to the fleet (19 December re-check).
- `openuad-constructor-characteristics.png`: range, bulkheads and quarters sliders with the weight and price header.
- `openuad-campaign-cash.png`: a new 1900 campaign's nations, cash and budgets.
- `openuad-battle-divisions.png`: a campaign battle with ships following in column.
- `battle-name-plates.png` against `vanilla-battle.png`: name plates with structure and float bars.
- `openuad-campaign-map-paper.png` against `vanilla-campaign-map-small.png`: the campaign map in the paper palette.
- `battle-sea-tuned.png` against `vanilla-battle.png`: the darker, hazier battle sea.
- `battle-general-retreat.png`: a campaign battle 20 minutes in; neither side is outmatched enough to retreat at the shipped threshold.
- `battle-campaign-weather.png`: a campaign battle with its rolled conditions in the status text.
- `battle-module-damage.png`: a campaign battle 15 minutes in, with the damage map showing hit sections.
- `battle-acceleration.png`: a campaign battle 20 s in, ships at 15 kn after gathering speed.
- `battle-leave.png`: the Leave battle button in a campaign battle.
- `openuad-status-icons.png` against `vanilla-battle.png`: fire and flooding icons over a damaged ship's bars.
- `openuad-constructor-basin.png` against `vanilla-constructor3d-small.png`: the calm basin and the detailed quay.
- `openuad-new-campaign-dialog.png`, `openuad-new-campaign-japan.png`: the new-campaign dialog, and a 1910 Japan campaign started from it.
- `openuad-constructor-overview.png` against `vanilla-constructor3d-small.png`: the Overview and Sections panels.
- `openuad-constructor-designs.png`: the Designs panel with the armoured cruiser design loaded.
- `battle-sections-borders.png`: the battle damage map with outlined sections.
- `battle-campaign-type.png`: a campaign battle with its drawn type (battle medium) in the status lines.
- `battle-whitecaps-light.png`, `battle-whitecaps-average.png`, `battle-whitecaps-very_heavy.png` against `vanilla-battle.png`: whitecaps by sea state.
- `battle-turning.png`: divisions forming line abreast under the new turning model.
- `battle-damage-profile.png`: the damage map on the ship's own side profile and plan.
- `battle-speed-curve.png`: a campaign battle with ships moving along the speed curve.
- `division-retreat.png`: a division retreating from the start of a campaign battle.
- `battle-avoid-torpedoes.png`: the Avoid torpedoes button.
- `battle-damage-silhouette.png`: the damage map on side and top hull outlines.
- `battle-gun-cards.png` against `vanilla-battle.png`: the new gun cards under the damage map.
- `division-follow.png`: a campaign battle after the follow order (light divisions start astern of the flagship's division when they roll it).
- `openuad-constructor-crew.png`: the Crew Info section under the constructor's weights.
- `openuad-constructor.png` against `vanilla-constructor.png` and `vanilla-constructor3d.png`.

## Decisions

- AI personalities follow the players table by default (the original's historical AI option); `--random-ai` starts a campaign with the original's other option. The new-campaign screen offers the choice.
- Battle types: OpenUAD stages only the battle and ambush kinds without transports (no convoys, port strikes, task-force or submarine battles); it ignores the area, port, tonnage-ratio, fleet-share, HP and ammunition conditions; it tosses a coin for which fleet attacks (the original compares the two players); and it reads the type's ship types as the only ships that take part. Battle types do not yet decide which sides may retreat, because the only no-retreat type (`escape_taskforce`, `inside_zone`) is a meeting, which the original never draws for these battles.
- General retreat: the power estimate's armour average runs over OpenUAD's 17 armour zones (which zones a saved ship's table holds was not checked); a ship with no known price takes the battle's mean price per ton times its tonnage; crew training comes from an imported ship's saved value, else 0; OpenUAD's torpedo damage modifier stands in for the torpedo damage technology; battle types are not modelled, so no no-retreat lists apply. Retreating ships run until the battle ends, as in the original, which has no escape rule: a battle ends by a win, the leave rule or (in OpenUAD) the stalemate timeout.
- Campaign battle weather: the sea's wave class equals the rolled wind class, because how the original's ocean follows the wind is not traced. The roll draws from its own stream of the battle seed, so it leaves the battle's other rolls unchanged. The synthetic demo campaign stays calm and clear.
- The three engine rooms are centred on the midpoint of the end funnels, clamped into the citadel and kept clear of the rudder and the bow; the original's span of two or three sections from its own funnel measure is not copied. A hull with no funnels keeps the original's default fourth to sixth sections. Module rolls happen on the hit section only; a detonation rolls for the module in the lowest row of its magazine's section.
- Acceleration and deceleration replace the original's wave, a sine of wall-clock time, with its average at the battle's wave power, so battles stay deterministic. A wave class takes the lower edge of its wave power band (calm takes 0, which the capture needs). With the game's tables, every acceleration in the positions capture falls inside the calm wave's range (0.013 to 4), and one reaches its top, which rules out rougher weather there. The rate is worked out every tick rather than every 3.5 s.
- Test hulls carry a turning value of 2.5 (real hulls measure 1.2 to 7.7); a separate test keeps neutral turning and gives it longer to close on station. The manual-helm test allows the slow final approach the original's rudder gives.
- Ships keep their rated speed for turning and hit chance; motion, aiming and acceleration use the moving speed, as the original does. A curve pair with a non-positive multiplier is ignored so the curve can always be undone.
- Radar has no detection effect. The evidence shows it only drives the UI radar ring and campaign mission weighting.
- Starting squadrons fall back to any nation's hull when a nation has none of a type. This was kept deliberately.
- The firing-reveal chance is 0 when the parameter is missing, so no random draw happens.
- Beam and draught sliders are neutral (mid-range) for campaign ships until designs save them.
- Smoke follows the ship-type `smoke` tag, not hull params; the computer lays smoke only when both sides are in sight, with a 10% chance every 10 s.
- Battle speeds follow the original's steps.
- Ammunition AP/HE split keeps single precision like the original (a review suggested decimals; not adopted).
- Per-gun saved armour is used by the designer's weight and price and by battle. Barbette protection follows calibre, not the main/secondary role.
- Imported designs have no hull mesh in Core, so the citadel uses hull bounds of minus to plus half the saved length.
- Default designs for a year carry no optional mines, minesweeping gear or depth charges.
- Commissioning port choice already follows the original's rule (uniform draw among fitting ports); remaining differences are its random draw.
- Design technology: a saved ship's technology list is used when present, minus components it does not carry. Otherwise a year-based list is used: every non-component technology of that year plus the newest component of each kind.

- Division leaders sail at 90% of the slowest ship's speed so stragglers can close up (the original caps at the slowest speed). Followers of a stopped ship stop within a turning circle of their station.
- Screen and scout bearings of equal rank keep a fixed order (the original shuffles them once per run); guards close on enemies only through their stations, as the original's do.
- OpenUAD has no torpedo spotting, so ships evade enemy torpedoes in range as if they had seen them, and take the first threat in launch order.
- Battle fuel burns at the original's above-cruising rate at every speed; its below-cruising speed curve is not traced.
- A follower's distance astern varies per leader by the ship id, standing in for the original's object hash. A follower whose target sinks stops following (the original's handling is not traced).
- Minor alliances exist only in table-built campaigns, which start with none (the original's 48 preparation months are not run). Province battles, special events and ship sales to minors are not modelled.

- Movement fuel holds each force's zone radius at its minimum; the original's power-projection widening is estimated to add only a few km with the shipped scaling. Ports are placed at their sea area's centre for refuelling at sea.
- New-campaign wealth growth uses the original's desired growth at the start (cycle at its midpoint, no oil, war or revolution). The original's saved starting rate is lower and set elsewhere; that seed is not traced.
- Crew training applies to campaign battles only; custom battles keep neutral crews. Ships OpenUAD builds itself start untrained (Cadets). Campaigns saved before this change will not load in the new client: the crew levels change battle outcomes, so they are now part of the battle fingerprint.
- Ships at sea that fall below the crew threshold keep their at-sea status until they dock (vanilla's own check would lay them up wherever they are); they are only kept out of battle. Mothballed ships are never recrewed, since OpenUAD cannot tell a ship mothballed by choice.
- Nation-wide technology effects (crew training) sum only the researchable technologies a nation holds. The `start` and special technologies are not tracked, which is harmless for the shipped tables (none grant these effects) but would drop such effects from a mod.
- Crew aiming scales each gun group's salvo-based aim progress by `level × Aiming + 1`, matching the original's per-salvo progression so veteran crews range faster in campaign battles.
- A battle whose objectives are met ends at once with that winner; the original offers the player the choice to end or fight on. The objectives checked are the main side's: the player's, or the attacker's when two AI nations fight.
- Objective ship classes match in any case, as battle eligibility does, and percentages are compared with a small tolerance so an exact share (1 of 5 at 20%) meets its threshold.
- Starting fleets and custom-battle ships now carry their design's complement, as ordered ships already did, so they lose crew by station and can surrender (review finding).
- Crew stations: each part goes to its lengthwise section (the three rows share it) rather than the nearest section centre, and imported barbettes are left out because the save does not say which gun each carries. Torpedo launch scatter is not modelled, so its station penalty is not applied.
- The main party at a new game is the largest `percentParty` share, read in reverse order. This was observed in a 1900 start, not traced.

## Blockers

- Engine weight is 0.989 of the original. The rest is per ship (copies of one design differ by up to 7%, never lighter than OpenUAD), which fits an engine flaw that is not imported.
- Ships OpenUAD builds itself from saves made before upkeep carry no price, so they stay free. These fleets have no roles, so role upkeep does not apply; theatre ports with no game port of the same name or one-port province (the two North Sea starter ports and Sydney) have no capacity, so crowding never limits them. Imported fuel still holds the zone radius at its minimum (an estimate; see the audit), places ports at their sea area's centre, and does not model ammunition replenishment. The movement, refuelling and battle fuel rules are recorded in the research repo's campaign parity audit.
- Minefields on paths: no available save contains a minefield and OpenUAD has no mine laying, so there is nothing to apply or test.
- Ammunition replenishment: not needed for save parity. Vanilla saves store no per-ship ammunition (0 of 4,114 ship rows in three saves), so a loaded vanilla campaign starts every battle with full magazines, as OpenUAD does. The runtime refill rule is recorded in the audit.
- The sea in rolled weather: the original's wave scale is weather-preset asset data per weather type and time of day (battle formulas §19), not code, so OpenUAD keeps its own rule (the sea follows the wind class).
- Starting fleets: table-built campaigns now simulate pre-game AI shipbuilding with the AI ship designer and per-personality build ratios (`GenerateStartingFleets`) and continue ordering/commissioning ships during `NextTurn`.
- Gun aim model: implemented per-caliber/casemate ranging and the locked phase together (battle formulas §22). Each gun group tracks its own aim progress from the guns table, shares progress across same-caliber non-casemate guns, transitions from ranging into the locked phase on a bounded scale with vanilla's double-add update and bearing/range maneuver penalties, and feeds the hit-chance ranging and locked multipliers (replacing the earlier flat locked bonus). All three tracked capture replays moved closer on hit/damage counts and outcome timing; `BattleTests` and `BattleReplayTests` pass.
- Per-tick crew loss and turret crew damage: upkeep ticks now apply continuous crew loss from fire and flooding above the flooding threshold, and direct turret hits scale leftover crew damage by the gun/torpedo crew multiplier (battle formulas §11.4).
- Firing cadence while aiming: ranging gun groups pace salvos by the guns table's minimum ranging salvo delay and fire one turret slot per window until target-locked, then revert to normal reload cadence.
- Impact angle for partial/over-penetration damage: `BattleSimulation.Strike` now passes the 3D angle between the falling shell vector and the target's side normal (`ImpactAngle`), matching the original's damage factor input.
- Broadside replay smoke tests: fixed the starting heading so both ships sail parallel broadside instead of bow/stern-chase, and aligned the Repulse/Schlesien smoke range to the same distance as Renown/Deutschland.
- Convoy cargo and transport traits: `ShipTypeSpec` now parses `random_speed` and `random_range`, `BuildTransport` draws transport speed and operational range deterministically from those traits, and `FleetShip`/`FleetBattleResult` track total and lost convoy cargo tonnage (shown in the battle summary).
- Campaign map polish: `CampaignChart` filters out degenerate coastline/territory polygons that fail triangulation before drawing, eliminating the polygon console errors on the world chart.
- Imported-map battle launch: added `--vanilla-map-battle` to verify launching a battle directly from the imported Campaign Map tab end-to-end.
- Imported vanilla campaign map: the Campaign Map tab now plots imported ports, sea areas (loading the areas table with province-centroid fallback), and task forces on a decluttered world/regional chart, and adds an opponent picker, ship-cap selector, and **Launch tactical battle** button for imported saves.
- Convoy battles: transports now spawn and fight (891c283, tonnage lottery 8866f2e), but the vanilla `tr` hull also tags `random_speed` and `random_range`, which OpenUAD still draws deterministically inside the hull band; a convoy fleet's cargo itself is abstracted into the objective.
- Battle loop bounds: `FleetEngagement.Resolve`, `BattleView.AdvanceFleetBattle`, and `BattleView.FinishFleetBattle` now cap simulation iterations from the battle time limit / skip limit instead of running unbounded loops.
- Imported ships whose design inputs were not saved have no complement, so their crew share is not applied. Ships OpenUAD builds itself always sail fully manned (they have no saved crew share).
- Route recalculation needs the original's navigation mesh, which is not imported; saved routes are followed as they are.

## Recommended next three tasks

The project has pivoted from parity to **UI polish for playtesting** (parity is close enough; the remaining gaps are UI-shaped). Phases 0–3 are shipped (theme + components, main menu, structured campaign panels, map as the campaign hub, save-slot/Continue + `GoDotTest`/`GodotTestDriver` tests, battle result card + HUD/sound/fade polish).

1. **Phase 4 — playtest readiness:** save/load round-trip + Continue polish (a "back to menu" path, autosave), empty/loading/error states, an in-game feedback/event feed, and interactive movement orders on the imported Campaign Map (deferred from Phase 2).
2. **Event/notification feed (Phase 1 follow-up):** a structured event feed (battles, alliances, surrenders, commissions, sinkings) driven by `TurnSummary` and battle outcomes; `_battleLog` is still a RichTextLabel.
3. **Designer polish + imported-save orders:** ship-constructor UI pass (tooltips, keyboard/mouse nav, undo) and imported task force movement orders on the Campaign Map.
