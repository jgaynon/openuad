using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenUad.Core;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

internal static class P1Tests
{
    public static IEnumerable<(string Name, Action Body)> All()
    {
        yield return ("Submarines build, change role, mothball, scrap, unlock by research and raid shipping", Submarines);
        yield return ("Design rules gate locked parts and evaluate custom armour, beam, draught and flaws", DesignAndFlaws);
        yield return ("Task forces split, merge, receive orders, change role and advance along passable routes", TaskForces);
        yield return ("Canals open by year and are blocked by hostile owners", Canals);
        yield return ("Blockades track power, allies, countdown, income modifier, VP and prestige", Blockades);
        yield return ("Blockades stall shipyard construction and slow repair/refit throughput", BlockadeSlowsShipyardAndRepair);
        yield return ("Minefields are laid, swept and damage ships in their location", Minefields);
        yield return ("Battle shell, fire discipline, guard, spread and meet-objectives orders work", BattleOrders);
        yield return ("Mission catalog, objectives and progress store parse and persist", MissionCatalogAndProgress);
        yield return ("Skirmish and mission fleets are built from the game catalog", MissionAndSkirmishBuilders);
        yield return ("Mission pre-battle shipbuilding enforces hull availability, money and ship limits; skirmishes use shared designs", MissionPreBattleAndSharedSkirmish);
        yield return ("Battle saves round-trip ships, divisions, orders, timer, shells and continue identically", BattleSaveRoundTrip);
        yield return ("Campaign save version 11 keeps submarines, task forces, minefields, blockades and canals", CampaignSaveRoundTrip);
        yield return ("Campaign mid-battle saves restore the pending encounter, battle and in-progress turn", CampaignMidBattleSave);
        yield return ("Tactical submarine actions resolve rounds and AI navies build unlocked submarines", SubmarineTacticalAndAi);
        yield return ("Detached task forces meet enemies at sea and can blockade on their own", DetachedTaskForces);
        yield return ("Minefields checked along route legs and within radius sweep and hit task forces", MinefieldRouteAndRadius);
        yield return ("Imported task forces split, merge, transfer ships, respect port tonnage, set roles/favourites and show region VP flags", ImportedFleetOps);
        yield return ("Convoy transport losses cut transport capacity and income, award war score, dissipate monthly and save", ConvoyTransportEconomics);
        yield return ("Medium/minor nations grow, research, build fleets, aid allies and dissolve when landless", MinorNationProgression);
        yield return ("Local saved designs persist, obsolete designs block orders and save round-trips", DesignPersistenceAndObsolete);
        yield return ("AI admiral names, personality fleet strategy and legacy save conversion work and persist", AiAdmiralsStrategyAndSaveMigration);
        yield return ("AI task forces deploy on the map and AI design libraries record/save plans", AiTaskForceDeploymentAndDesignLibrary);
        yield return ("Medium/minor squadrons deploy with allies and AI uses multi-front task forces and withdrawals", MinorTaskForcesAndMultiFrontAi);
        yield return ("Mission tech choices map real types, close thresholds are data-driven and dont_shoot flags parse", MissionTechMappingThresholdsAndCustomFlags);
        yield return ("Refit flaw repair and random convoy loss events update economy and bookkeeping", RefitFlawRepairAndRandomConvoyEvents);
        yield return ("Campaign preparation years control AI starting-fleet generation", PreparationYearsControlStartingFleets);
        yield return ("Polygon minefield areas and tactical pre-battle mine damage work", PolygonAndTacticalMinefields);
        yield return ("Minefield route checks follow sea-passage bends in both directions", BendAwareMinefieldRouteChecks);
        yield return ("Alliance blocs stack blockade power, ally lists and coalition blockade detection", BlockadeAllianceBlocs);
        yield return ("Mission range, damage, move_aside, random_pos and difficulty limits apply", MissionRangeDamageMoveAsideRandomPosAndDifficultyLimits);
        yield return ("Medium/minor nations own real provinces, run independent diplomacy and fight task-force battles", MinorProvincesDiplomacyAndTaskForceCombat);
        yield return ("AI needed-tonnage planning sizes detachments per front and adapts to enemy strength", AiNeededTonnageFrontPlanning);
        yield return ("Mission acc weather, flags and Hard/Legendary limits parse and apply", MissionAccFlagsAndHigherDifficultyLimits);
        yield return ("Full preparation months simulate economy, research, AI fleets, minor progression and events before turn 0", FullPreparationMonthsSimulation);
        yield return ("Medium/minor nations can be invaded and invade or defend in naval and land province operations", MinorNationProvinceInvasionsAndLandBattles);
        yield return ("Major nations can propose/cancel minor alliances, declare war and make peace with minors", MajorMinorBilateralDiplomacy);
        yield return ("Minor nations form defensive pacts that block war, call allies to arms and persist in saves", MinorDefensivePacts);
        yield return ("Land battles model entrenchment, supply, deterministic monthly rolls, casualties and stalled offensives", RicherLandBattleResolution);
        yield return ("Minor non-aggression and trade treaty tiers block war, add trade income and persist in saves", MinorNonAggressionAndTradeTreaties);
        yield return ("AI design library refreshes plans by year and retires oldest plans as obsolete", AiDesignLibraryRefreshAndObsoleteManagement);
        yield return ("Minor surface battles record tactical state, losses, logs and persist through saves", MinorTacticalBattleRecordsAndPersistence);
        yield return ("AI needed tonnage includes allied coalition forces and secondary sea-zone fronts", AiCoalitionAndSecondaryFrontPlanning);
        yield return ("AI front allocation prioritizes invasion/high-need fronts over raw plan order", AiFrontPriorityOptimizer);
        yield return ("AI rebalancer moves ships from over-covered detachments to higher unmet fronts", AiGlobalRebalanceOptimizer);
        yield return ("AI sea-zone route distances weight front selection and secondary front reach", AiSeaZoneRouteDistanceWeighting);
        yield return ("Design pool checksums migrate legacy files and reject tampered designs", DesignPoolChecksumMigrationAndTamperDetection);
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    private static ParamStore Params(params (string Key, string Value)[] values)
    {
        var d = new Dictionary<string, string>();
        foreach (var (k, v) in values) d[k] = v;
        return new ParamStore(d);
    }

    private static CampaignSimulation Sim(ParamStore? p = null, OpenUadRuleset? rules = null, int year = 1900)
    {
        var sim = new CampaignSimulation(year, CampaignDifficulty.Normal, p ?? new ParamStore(new Dictionary<string, string>()), rules)
        {
            BattleRules = FleetBattleTests.Rules(),
            BattleRangeMeters = 3000f,
        };
        var player = new NationState("a", "Nation A", true, 100_000_000, 1_200_000);
        var rival = new NationState("b", "Nation B", false, 100_000_000, 1_200_000);
        sim.Nations.AddRange(new[] { player, rival });
        sim.Provinces.Add(new ProvinceState("pa", "a", 1_000_000, 2f) { AnnualIncome = 250_000, HasPort = true });
        sim.Provinces.Add(new ProvinceState("pb", "b", 1_000_000, 2f) { AnnualIncome = 250_000, HasPort = true });
        sim.Relations.Add(new DiplomaticRelation("a", "b") { Tension = 10f });
        return sim;
    }

    private static FleetShip Ship(string name, float tonnage = 30_000f, string? flaw = null, ShipBlueprint? blueprint = null) =>
        FleetBattleTests.Ship(name, 0, 14f, 2f, 8f) with
        {
            Spec = FleetBattleTests.Ship(name, 0, 14f, 2f, 8f).Spec with { Tonnage = tonnage },
            DesignCost = 1_000_000f,
            ConstructionFlaw = flaw,
            Blueprint = blueprint ?? new ShipBlueprint(name, "hull_a", tonnage, 20f, new ArmorScheme(BeltInches: 8f),
                Array.Empty<string>(), new[] { new PlacedPart("m1", "gun_a") }),
        };

    private static LoadedGameData Data(params (string Name, string Csv)[] tables) =>
        new(tables.ToDictionary(t => t.Name, t => UadCsvParser.ParseVanilla(t.Name, Encoding.UTF8.GetBytes(t.Csv), t.Name + ".csv"),
            StringComparer.Ordinal), Params(), Array.Empty<string>(), Array.Empty<DataDiagnostic>());

    private static void Submarines()
    {
        var data = Data(
            ("submarines", "@name,nameUi,enabled,type,displacement,cost,crew,attack,stealth,raiding_power,hull_strength,speed,range,mines,countries,param\n" +
                "sub_a,Test submarine,,sub_hull,500,100000,20,3,20,50000000,100,12,10000,20,,type(ss)\n"),
            ("technologies", "@name,type,year,effect\nsub_tech,subs,1890,unlock(sub_a)\n"));
        var sim = Sim();
        sim.ConfigureDesignUnlocks(data);
        sim.ConfigureGameData(data);
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        Assert(!sim.TryOrderSubmarine(player, "sub_a", out _), "locked submarine class cannot be ordered");
        player.Technologies.Add(new TechState("sub_tech", "subs", 1890, 1, progress: 100f));
        Assert(sim.IsSubmarineUnlocked(player, "sub_a") && sim.AvailableSubmarineClasses(player).Any(c => c.Id == "sub_a"),
            "research unlocks the submarine class");
        double cash = player.Cash;
        Assert(sim.TryOrderSubmarine(player, "sub_a", out string? problem), $"order submarine: {problem}");
        Assert(player.Cash < cash && player.SubmarineOrders.Count == 1, "order is paid and queued");
        int months = CampaignSimulation.SubmarineBuildMonths(sim.SubmarineClass("sub_a")!);
        for (int i = 0; i < months; i++) sim.NextTurn();
        Assert(player.Submarines.Count == 1 && player.SubmarineOrders.Count == 0, "submarine commissions after its build time");
        string name = player.Submarines[0].Name;
        Assert(sim.SetSubmarineRole(player, name, (int)SubmarineRole.Unrestricted, out _) && player.Submarines[0].Role == 2, "role set");
        Assert(sim.SetSubmarineMothballed(player, name, true, out _) && player.Submarines[0].Mothballed, "mothballed");
        Assert(sim.SetSubmarineMothballed(player, name, false, out _), "reactivated");
        Assert(sim.TryOrderSubmarine(player, "sub_a", out _) && sim.CancelSubmarineOrderByName(player, player.SubmarineOrders[0].Name, out double refund) && refund > 0,
            "submarine order can be cancelled with a refund");
        // Raiding.
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        float transportBefore = rival.TransportCapacity;
        for (int i = 0; i < 4 && player.Submarines.Count > 0; i++) sim.NextTurn();
        Assert(rival.TransportCapacity < transportBefore || sim.Relations[0].VictoryPointsA > 0,
            "unrestricted submarine raids enemy shipping or scores war score");
        Assert(sim.ScrapSubmarine(player, name, out float scrap, out _) && scrap > 0, "submarine scrapped for scrap income");
    }

    private static void DesignAndFlaws()
    {
        var data = Data(("technologies", "@name,type,year,effect,component\nhull_t,hulls,1890,\"unlock(hull_a)\",\npart_t,parts,1890,\"unlockpart(gun_locked)\",\nengine_t,engines,1890,\"hp(30), unlock(hull_b)\",main_engine_1\n"));
        var unlocks = DesignUnlocks.FromGameData(data);
        var nation = new NationState("a", "A", true, 0, 0);
        nation.Technologies.Add(new TechState("hull_t", "hulls", 1890, 1, progress: 100f));
        nation.Technologies.Add(new TechState("part_t", "parts", 1890, 1, progress: 0f));
        nation.Technologies.Add(new TechState("engine_t", "engines", 1890, 1, progress: 100f));
        var catalog = new ShipCatalog(
            parts: new Dictionary<string, PartSpec>
            {
                ["hull_a"] = new("hull_a", "hull", "hull_a", 5000f, 1_000_000f, 500f, 0f, 0, 10_000f, 30_000f, 15f) { HullWeightRatio = 0.2f },
                ["gun_locked"] = new("gun_locked", "gun", "gun_locked", 100f, 100_000f, 10f, 12f, 2, 0f, 0f, 0f),
                ["gun_free"] = new("gun_free", "gun", "gun_free", 100f, 100_000f, 10f, 10f, 2, 0f, 0f, 0f),
            },
            guns: new Dictionary<string, GunSpec>(),
            components: new Dictionary<string, ComponentSpec> { ["main_engine_1"] = new("main_engine_1", "engine", 1f) },
            hullData: new Dictionary<string, HullDataSpec>(),
            mounts: new Dictionary<string, MountSpec>
            {
                ["m1"] = new("m1", "hull_a", 1, true, 0f, 0f, 0f, 0f, "center", new HashSet<string> { "gun" }, 0f, 15f, 1, 3, new HashSet<string>(), 0f, 0f),
            });
        var lockedBp = new ShipBlueprint("Locked", "hull_a", 20_000f, 20f, new ArmorScheme(BeltInches: 8f), new[] { "main_engine_1" },
            new[] { new PlacedPart("m1", "gun_locked") });
        var issues = DesignRules.UnlockedIssues(nation, lockedBp, unlocks);
        Assert(issues.Any(i => i.Code == "part-locked"), "locked part is reported");
        nation.Technologies[1].Progress = 100f;
        Assert(!DesignRules.UnlockedIssues(nation, lockedBp, unlocks).Any(i => i.Code == "part-locked"), "research clears the part lock");
        Assert(DesignRules.PartsForMount(catalog, catalog.Mounts["m1"], catalog.Parts["hull_a"], nation, unlocks).Any(p => p.Name == "gun_free"),
            "mount part picker lists compatible unlocked parts");

        // Armour, beam and components feed the evaluator's weight and price.
        var paramsStore = new ParamStore(new Dictionary<string, string>());
        var baseBp = new ShipBlueprint("Base", "hull_a", 20_000f, 20f, OutfittedDesignTestExtensions.ArmorForTest(8f), Array.Empty<string>(),
            new[] { new PlacedPart("m1", "gun_free") });
        var heavy = baseBp with { Armor = OutfittedDesignTestExtensions.ArmorForTest(16f) };
        var light = ShipDesignEvaluator.Evaluate(baseBp, catalog, paramsStore);
        var heavyEval = ShipDesignEvaluator.Evaluate(heavy, catalog, paramsStore);
        Assert(heavyEval.ArmorWeightTons > light.ArmorWeightTons && heavyEval.TotalCost > light.TotalCost, "heavier armour adds weight and cost");
        var wide = baseBp with { BeamPercent = 20f };
        Assert(float.IsFinite(ShipDesignEvaluator.Evaluate(wide, catalog, paramsStore).TotalWeightTons) && wide.BeamPercent == 20f,
            "beam slider evaluates");
        var withComp = baseBp with { ComponentNames = new[] { "main_engine_1" } };
        Assert(!ShipDesignEvaluator.Evaluate(withComp, catalog, paramsStore).Issues.Any(i => i.Code == "unknown-component"), "component list validates");

        // Construction flaw on commissioning changes the ship and is visible.
        var sim = Sim(Params(("base_flaws_chance", "100")));
        var shipyard = sim.Nations[0];
        Assert(sim.TryOrderShip(shipyard, new FleetShip("Flawed", "bb", FleetBattleTests.Ship("Flawed", 0, 14f, 2f, 8f).Spec)
        {
            Blueprint = baseBp, DesignCost = 1_000_000f,
        }, 100_000), "ship ordered");
        for (int i = 0; i < CampaignSimulation.ConstructionMonths(30_000f) + 1; i++) sim.NextTurn();
        Assert(shipyard.Fleet.Any(s => s.Name == "Flawed" && s.ConstructionFlaw is not null), "commissioned ship carries a construction flaw");

        // Shared design pool stores complete blueprints, including free placement offsets and rotation.
        string folder = Directory.CreateTempSubdirectory("openuad-pool-").FullName;
        try
        {
            string poolPath = Path.Combine(folder, "shared-designs.json");
            var placed = baseBp with
            {
                Name = "Offset Test", PlacedParts = new[] { new PlacedPart("m1", "gun_free") { OffsetX = 1.5f, OffsetY = -0.25f, YawOffset = 30f } },
            };
            Assert(DesignPoolStore.Share(poolPath, placed, out string? poolError), $"share design: {poolError}");
            var loaded = DesignPoolStore.Load(poolPath);
            Assert(loaded.Count == 1 && loaded[0].PlacedParts[0].OffsetX == 1.5f && loaded[0].PlacedParts[0].YawOffset == 30f,
                "shared design persists part offsets and rotation");
            Assert(DesignPoolStore.Take(poolPath, "Offset Test") is not null, "shared design can be taken by name");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void TaskForces()
    {
        var sim = Sim();
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        player.Fleet.Add(Ship("P1"));
        player.Fleet.Add(Ship("P2"));
        rival.Fleet.Add(Ship("R1"));
        sim.ConfigureFleetTheatre("North Sea", new[]
        {
            new FleetStation(player.Id, "Western port"),
            new FleetStation(rival.Id, "Eastern port"),
        });
        sim.EnsureTaskForces();
        var main = sim.TaskForcesOf(player.Id).Single();
        Assert(main.ShipNames.Count == 2 && main.IsMain, "main task force holds the fleet");
        Assert(sim.TrySplitTaskForce(player, main, new[] { "P2" }, "Detached", out var created, out string? problem), $"split: {problem}");
        Assert(created!.ShipNames.SequenceEqual(new[] { "P2" }) && main.ShipNames.SequenceEqual(new[] { "P1" }), "ships divided between task forces");
        Assert(sim.SetTaskForceRole(player, created, 3, out _) && created.RoleIndex == 3, "task force role set");
        Assert(sim.SetTaskForceRepairPriority(player, created, 2, out _) && created.RepairPriority == 2, "task force repair priority set");
        Assert(sim.TryOrderTaskForce(player, created, NorthSeaCampaignMap.NorthSea, out string? orderProblem), $"order task force: {orderProblem}");
        Assert(created.Route.Count > 0, "route planned");
        sim.NextTurn();
        Assert(created.LocationId == NorthSeaCampaignMap.NorthSea || created.Route.Count == 0 || created.LegMonthsRemaining >= 1,
            "task force advances along its route");
        var summaries = sim.AreaSummaries();
        Assert(summaries.Any(a => a.TaskForces.Contains(created) || a.TaskForces.Contains(main)), "area summaries include task forces");
        var fleetSummary = sim.FleetSummary(player);
        Assert(fleetSummary.TaskForces == 2 && fleetSummary.Wars == 0, "fleet summary counts task forces");
        Assert(sim.TryOrderTaskForceReturn(player, created, out _) || created.LocationId == created.HomePortId, "task force can be ordered home");
        // Merge two forces at the same place.
        var same = Sim();
        var p = same.Nations[0];
        p.Fleet.Add(Ship("A")); p.Fleet.Add(Ship("B"));
        same.ConfigureFleetTheatre("North Sea", new[]
        {
            new FleetStation(p.Id, "Western port"), new FleetStation(same.Nations[1].Id, "Eastern port"),
        });
        same.EnsureTaskForces();
        var first = same.TaskForcesOf(p.Id).Single();
        same.TrySplitTaskForce(p, first, new[] { "B" }, "Second", out var second, out _);
        Assert(same.TryMergeTaskForces(p, second!, first, out string? mergeProblem), $"merge: {mergeProblem}");
        Assert(same.TaskForcesOf(p.Id).Single().ShipNames.Count == 2, "merge combines task forces");
    }

    private static void Canals()
    {
        var data = Data(("canals", "@name,nameUi,provinceId,availability_year\nsuez_canal,Suez Canal,north_egypt,1910\n"));
        var sim = Sim(year: 1909);
        sim.ConfigureGameData(data);
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        sim.Provinces.Add(new ProvinceState("north_egypt", rival.Id, 1_000_000) { HasPort = true });
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        var canal = sim.Canals.Single();
        Assert(!canal.Open && !sim.IsCanalPassable(canal, player.Id), "canal is closed before its year");
        for (int i = 0; i < 12; i++) sim.NextTurn();
        Assert(canal.Open && canal.OpenedTurn >= 0, "canal opens at its availability year");
        Assert(!sim.IsCanalPassable(canal, player.Id), "canal is closed to a nation at war with its province's owner");
        sim.Relations[0].AtWar = false;
        Assert(sim.IsCanalPassable(canal, player.Id), "canal is passable in peace");
    }

    private static void Blockades()
    {
        var p = Params(("blockade_income_modifier", "0.5"), ("blockader_prestige_per_turn", "-3"));
        var sim = Sim(p, new OpenUadRuleset(FleetPositionBlockades: true));
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        player.Fleet.Add(Ship("Blockader"));
        sim.ConfigureFleetTheatre("Test sea", new[]
        {
            new FleetStation(player.Id, "West harbour"), new FleetStation(rival.Id, "East harbour"),
        });
        sim.EnsureTaskForces();
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        double unblockedBudget = EconomyEngine.ComputeMonthlyBreakdown(rival, sim.Params).MonthlyBudget;
        float rivalRep = rival.Reputation;
        Assert(sim.TrySetFleetOrder(player.Id, FleetOrder.Patrol), "patrol order accepted");
        sim.NextTurn();
        var relation = sim.Relations.Single();
        var state = sim.Blockades.FirstOrDefault(b => b.BlockaderId == player.Id && b.BlockedId == rival.Id);
        Assert(state is not null && state.Active && relation.ABlockadesB, "blockade state active when fleet controls the approach");
        Assert(rival.IsBlockaded && EconomyEngine.ComputeMonthlyBreakdown(rival, sim.Params).MonthlyBudget < unblockedBudget,
            "blockade applies the income modifier");
        Assert(relation.VictoryPointsA > 0 && rival.Reputation < rivalRep, "blockade awards VP and reduces blocked prestige");
        Assert(sim.IsNationBlockaded(rival.Id) && sim.FleetSummary(rival).Blockades >= 1, "blockade visible in fleet summary");
        Assert(sim.TrySetFleetOrder(player.Id, FleetOrder.ReturnToPort), "return order accepted");
        sim.NextTurn();
        Assert(!relation.ABlockadesB && !rival.IsBlockaded, "returning to port lifts the blockade");
        Assert(sim.Blockades.Any(b => b.BlockaderId == player.Id && b.BlockedId == rival.Id && b.Ending && !b.Active),
            "lifted blockade enters an ending countdown");
        for (int i = 0; i < 3; i++) sim.NextTurn();
        Assert(!sim.Blockades.Any(b => b.BlockaderId == player.Id && b.BlockedId == rival.Id), "ending blockade expires");
    }

    private static void BlockadeSlowsShipyardAndRepair()
    {
        var p = Params(("blockade_income_modifier", "0.5"), ("blockader_prestige_per_turn", "-3"),
            ("blockade_shipyard_stall_chance", "1"), ("blockade_submarine_stall_chance", "1"),
            ("blockade_repair_penalty", "0.5"));
        var rules = new OpenUadRuleset(FleetPositionBlockades: true);
        var sim = Sim(p, rules);
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        player.Fleet.Add(Ship("Blockader"));
        sim.ConfigureFleetTheatre("Test sea", new[]
        {
            new FleetStation(player.Id, "West harbour"), new FleetStation(rival.Id, "East harbour"),
        });
        sim.EnsureTaskForces();
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        Assert(sim.TrySetFleetOrder(player.Id, FleetOrder.Patrol), "patrol order accepted for blockade");
        sim.NextTurn();
        Assert(rival.IsBlockaded && sim.Blockades.Any(b => b.BlockaderId == player.Id && b.BlockedId == rival.Id && b.Active),
            "blockade is active before throughput test");
        rival.ShipyardQueue.Add(new ShipyardOrder(Ship("Blocked order"), 0, 5));
        rival.SubmarineQueue.Add(new SubmarineOrder("sub_test", "Blocked sub", 0, 5));
        rival.ShipyardExpansionMonthsLeft = 5;
        rival.ShipyardExpansionTotalMonths = 5;
        rival.ShipyardExpansionAmount = 1000f;
        var damaged = Ship("Damaged imported") with
        {
            Condition = 0.5f,
            ImportedState = new SavedVesselState(SavedVesselStatus.Repairing, null, null, null, "East harbour", null, 0f),
        };
        rival.Fleet.Add(damaged);
        sim.NextTurn();
        Assert(rival.ShipyardQueue.Single().MonthsRemaining == 5 &&
            rival.SubmarineOrders.Single().MonthsRemaining == 5 &&
            rival.ShipyardExpansionMonthsLeft == 5,
            "blockaded shipyard stalls ships, submarines and shipyard development for the month");
        int repairMonths = Math.Max(1, CampaignSimulation.ConstructionMonths(damaged.Spec.Tonnage) / 2);
        float expectedBlocked = 100f / repairMonths * 0.5f;
        var repaired = rival.Fleet.Single(ship => ship.Name == "Damaged imported").ImportedState!;
        Assert(repaired.Status == SavedVesselStatus.Repairing &&
            MathF.Abs((repaired.RepairProgress ?? 0f) - expectedBlocked) < 0.05f,
            $"blockade halves repair progress ({repaired.RepairProgress} vs {expectedBlocked})");
        var personality = AiPersonality.FromGameData(BattleFixtures.LoadVanillaTables())["german_ai"];
        rival.Personality = personality;
        rival.ImportedEconomy = new SavedEconomyInputs(0, 0, 0, 0, 0, 1, 0, 0, false,
            ShipyardCapacity: 100_000f, ShipyardExpansionTotalMonths: 5,
            ShipyardExpansionAmount: 1000f, ShipyardExpansionMonthsLeft: 5);
        sim.NextTurn();
        Assert(rival.ImportedEconomy.ShipyardExpansionMonthsLeft == 5,
            "blockade stalls imported AI shipyard-expansion schemes");

        var baseline = Sim(p, rules);
        var baseRival = baseline.Nations[1];
        baseRival.ShipyardQueue.Add(new ShipyardOrder(Ship("Normal order"), 0, 5));
        baseRival.SubmarineQueue.Add(new SubmarineOrder("sub_test", "Normal sub", 0, 5));
        baseRival.ShipyardExpansionMonthsLeft = 5;
        baseRival.ShipyardExpansionTotalMonths = 5;
        baseRival.ShipyardExpansionAmount = 1000f;
        baseRival.Personality = personality;
        baseRival.ImportedEconomy = new SavedEconomyInputs(0, 0, 0, 0, 0, 1, 0, 0, false,
            ShipyardCapacity: 100_000f, ShipyardExpansionTotalMonths: 5,
            ShipyardExpansionAmount: 1000f, ShipyardExpansionMonthsLeft: 5);
        var baseDamaged = Ship("Damaged imported") with
        {
            Condition = 0.5f,
            ImportedState = new SavedVesselState(SavedVesselStatus.Repairing, null, null, null, "East harbour", null, 0f),
        };
        baseRival.Fleet.Add(baseDamaged);
        baseline.NextTurn();
        Assert(baseRival.ShipyardQueue.Single().MonthsRemaining == 4 &&
            baseRival.SubmarineOrders.Single().MonthsRemaining == 4 &&
            baseRival.ImportedEconomy.ShipyardExpansionMonthsLeft == 4,
            "unblockaded shipyard advances ships, submarines and imported development normally");
        float expectedNormal = 100f / repairMonths;
        var normalRepair = baseRival.Fleet.Single(ship => ship.Name == "Damaged imported").ImportedState!;
        Assert(normalRepair.Status == SavedVesselStatus.Repairing &&
            MathF.Abs((normalRepair.RepairProgress ?? 0f) - expectedNormal) < 0.05f,
            $"unblockaded repair advances at full speed ({normalRepair.RepairProgress} vs {expectedNormal})");
    }

    private static void Minefields()
    {
        var sim = Sim();
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        var minelayerBp = new ShipBlueprint("Minelayer", "hull_a", 5000f, 20f, new ArmorScheme(), new[] { "mines_1" },
            Array.Empty<PlacedPart>());
        var sweeperBp = new ShipBlueprint("Sweeper", "hull_a", 5000f, 20f, new ArmorScheme(), new[] { "minesweep_5" },
            Array.Empty<PlacedPart>());
        var minelayer = Ship("Minelayer", 5000f, blueprint: minelayerBp);
        var victim = Ship("Victim", 20_000f, blueprint: sweeperBp);
        player.Fleet.Add(minelayer);
        rival.Fleet.Add(victim);
        for (int i = 2; i <= 6; i++) rival.Fleet.Add(Ship($"Victim {i}", 20_000f));
        sim.ConfigureFleetTheatre("Test sea", new[]
        {
            new FleetStation(player.Id, "West harbour"), new FleetStation(rival.Id, "East harbour"),
        });
        sim.EnsureTaskForces();
        Assert(MathF.Abs(sim.MinelayingValue(minelayer) - 1f) < 1e-4f && sim.MinesweepingValue(victim) > 0f, "mine warfare values from components");
        sim.NextTurn();
        var field = sim.Minefields.FirstOrDefault(m => m.OwnerId == player.Id && m.Strength > 0f);
        Assert(field is not null, "minelayer lays a minefield");
        // Put a hostile field at the rival's location: the sweeper clears part of it, and ships may be hit.
        string location = sim.TaskForcesOf(rival.Id).First().LocationId;
        var hostile = new MinefieldState { OwnerId = player.Id, LocationId = location, Strength = 8000f, Active = true };
        sim.Minefields.Add(hostile);
        float before = hostile.Strength;
        var conditionsBefore = rival.Fleet.Where(s => !s.IsSunk).ToDictionary(s => s.Name, s => s.Condition);
        sim.NextTurn();
        Assert(hostile.Strength < before || !hostile.Active, "minesweeper reduces the field");
        Assert(rival.Fleet.Any(s => conditionsBefore.TryGetValue(s.Name, out float c) && (s.Condition < c || s.IsSunk)),
            "unswept hostile mines can damage a ship");
    }

    private static void BattleOrders()
    {
        var rules = FleetBattleTests.Rules();
        var a = FleetBattleTests.Ship("A", 0, 14f, 2f, 8f);
        var a2 = FleetBattleTests.Ship("A2", 0, 14f, 2f, 8f);
        var b = FleetBattleTests.Ship("B", 1, 14f, 2f, 8f);
        var engagement = BattleResolver.Start(rules, new[] { a, a2 }, new[] { b }, 3000f, 7UL);
        var sim = engagement.Simulation;
        var own = sim.Ships[0];
        var enemy = sim.Ships[2];
        Assert(sim.SetShellOrder(own, BattleShellOrder.Ap) && own.ShellOrder == BattleShellOrder.Ap, "shell order set");
        Assert(sim.SetShellOrder(own, BattleShellOrder.He) && own.ShellOrder == BattleShellOrder.He, "shell order changes");
        Assert(sim.SetShootMode(own, BattleShootMode.Off) && own.ShootMode == BattleShootMode.Off, "fire discipline set");
        Assert(sim.SetShootMode(enemy, BattleShootMode.Off), "enemy hold fire for the test");
        foreach (var other in sim.Ships) other.ShootMode = BattleShootMode.Off;
        for (int i = 0; i < 1200; i++) sim.NextTick();
        Assert(sim.Shells.Count == 0 && own.StructureRatio == 0f && enemy.StructureRatio == 0f, "hold fire discipline prevents firing");
        Assert(sim.SetShootMode(own, BattleShootMode.Save) && own.ShootMode == BattleShootMode.Save, "save fire mode set");
        var split = sim.SplitOff(own);
        Assert(split is not null && sim.SetDivisionGuard(split, DivisionGuardOrder.Follow), "guard order assigned to a split division");
        Assert(sim.SetDivisionGuard(split, DivisionGuardOrder.None), "guard order cleared");
        Assert(sim.SetDivisionSpread(own.Division, DivisionSpread.Close) && own.Division.Spread == DivisionSpread.Close, "division spread set");
        Assert(sim.SetDivisionFormation(own.Division, DivisionFormation.Line) && own.Division.Formation == DivisionFormation.Line, "division formation set");

        // Objectives: sinking enough of the enemy lets the player claim the objective now rather than fighting on.
        var objectives = new BattleObjectiveSet(0, 0, new[] { new BattleObjective(BattleObjectiveKind.Kill, 50f, "bb") },
            Array.Empty<BattleObjective>());
        var objectiveEngagement = BattleResolver.Start(rules, new[] { a }, new[] { b, FleetBattleTests.Ship("B2", 1, 14f, 2f, 8f) },
            3000f, 11UL, objectives: objectives);
        objectiveEngagement.OfferFightOn = true;
        Assert(!objectiveEngagement.CanMeetObjectivesNow(), "objectives not yet met");
        var enemyShip = objectiveEngagement.Simulation.Ships.First(s => s.Spec.Side == 1);
        objectiveEngagement.Simulation.DamageShip(enemyShip, 0, 1_000_000_000f);
        objectiveEngagement.Step();
        Assert(objectiveEngagement.Result is null && objectiveEngagement.CanMeetObjectivesNow(), "objectives can be claimed once met");
        Assert(objectiveEngagement.MeetObjectivesNow() && objectiveEngagement.Result?.Winner == 0, "meeting objectives now wins the battle");
        // Close objective and chosen spacing.
        var closeSet = new BattleObjectiveSet(0, 0, BattleObjectives.Parse("close"), Array.Empty<BattleObjective>());
        var closing = BattleResolver.Start(rules, new[] { a }, new[] { b }, 1000f, 13UL, objectives: closeSet);
        Assert(closing.Result is { Winner: 0 }, "closing on the enemy flagship satisfies the close objective");
        var spacedA = new[] { FleetBattleTests.Ship("S1", 0, 14f, 2f, 8f), FleetBattleTests.Ship("S2", 0, 14f, 2f, 8f) };
        var spacedB = new[] { FleetBattleTests.Ship("T1", 1, 14f, 2f, 8f), FleetBattleTests.Ship("T2", 1, 14f, 2f, 8f) };
        var spaced = BattleResolver.Start(rules, spacedA, spacedB, 5000f, 17UL, firstSpacing: 800f, secondSpacing: 200f);
        float firstGap = MathF.Abs(spaced.Simulation.Ships[1].Z - spaced.Simulation.Ships[0].Z);
        float secondGap = MathF.Abs(spaced.Simulation.Ships[3].Z - spaced.Simulation.Ships[2].Z);
        Assert(MathF.Abs(firstGap - 800f) < 1f && MathF.Abs(secondGap - 200f) < 1f, "chosen division spacing is applied to each fleet");
    }

    private static void MissionCatalogAndProgress()
    {
        var data = Data(
            ("missions", "@name,nameUi,enabled,playable,goal,desc,image,time,money,win,hulls,shipsLimit,allyHulls,year,enemyHulls,enemyYear,distance,spread,param,ch1,ch2,ch3,ch4\n" +
            "test_mission,Test Mission,,1,Goal text,Long text,,90:30,500000,\"kill(100;bb)\",\"hull_a\",2,,1890,\"hull_b(1;1)\",1900,4500,500,\"weather(weather_cloud), dont_move\",\"tech(gun_main;3)\",\"money(+2000)\",,\n"),
            ("technologies", "@name,type,year,effect,component\ngun_main_1,gun_main,1890,\"gun(12;1)\",\ngun_main_2,gun_main,1891,\"gun(13;2)\",\ngun_main_3,gun_main,1892,\"gun(14;2)\",\ngun_main_4,gun_main,1893,\"gun(15;2)\",\n"));
        var missions = P1Catalogs.Missions(data);
        Assert(missions.Count == 1, "mission parsed");
        var mission = missions[0];
        Assert(mission.Playable && mission.PlayerYear == 1890 && mission.EnemyYear == 1900 && MathF.Abs(mission.TimeLimitMinutes - 90.5f) < 0.01f,
            "mission fields parsed");
        Assert(mission.EnemyHullEntries.Count == 1 && mission.EnemyHullEntries[0].Hull == "hull_b" && mission.EnemyHullEntries[0].Amount == 1,
            "enemy hull entries parsed");
        Assert(mission.Choices.Count == 2 && mission.Distance == 4500f, "choices and distance parsed");
        var objectives = MissionBuilder.MissionObjectives(mission.VictoryCondition);
        Assert(objectives is { Count: 1 } && objectives[0].Kind == BattleObjectiveKind.Kill && objectives[0].ShipClass == "bb",
            "mission win text maps to objectives");
        Assert(MissionBuilder.MissionObjectives("survive") is { Count: 1 } survive && survive[0].Kind == BattleObjectiveKind.Protect,
            "survive maps to protect");
        Assert(MissionBuilder.MissionObjectives("close") is { Count: 1 } close && close[0].Kind == BattleObjectiveKind.Close,
            "close maps to the close-with-flagship objective");
        var choiceTech = MissionBuilder.ResolveChoiceTechnologies(data, "tech(gun_main;3)");
        Assert(choiceTech.Count == 3 && choiceTech.Contains("gun_main_1") && choiceTech.Contains("gun_main_3"),
            "mission choice tech branch resolves to its technology rows");
        var missionTech = DesignTech.ForYearWithTechnologies(data, 1890, choiceTech);
        Assert(missionTech.Maxima.GetValueOrDefault("gun;14") >= 2f, "choice technology effects merge into design tech");
        string folder = Directory.CreateTempSubdirectory("openuad-missions-").FullName;
        try
        {
            string path = Path.Combine(folder, "missions.json");
            Assert(MissionProgressStore.RecordWin(path, "m1") && !MissionProgressStore.RecordWin(path, "m1"), "win recorded once");
            Assert(MissionProgressStore.Load(path).Contains("m1"), "win persists");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void MissionPreBattleAndSharedSkirmish()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var hull = MissionBuilder.ResolveHull(catalog, "b_2", "britain");
        Assert(hull is not null, "test hull b_2 resolves");
        MissionSpec MakeMission(float moneyLimit, int shipLimit) => new("prebattle", "Pre-battle test", true, true, "Sink the enemy", "",
            60f, moneyLimit, "sink", "b_2", shipLimit, "", 1900, "b_2", 1900, 4000f, 500f, "country_player(britain), country_enemy(germany)",
            Array.Empty<string>())
        {
            PlayerHullEntries = new[] { new MissionHullEntry("b_2", 1, 1f) },
            EnemyHullEntries = new[] { new MissionHullEntry("b_2", 1, 1f) },
        };
        var mission = MakeMission(0f, 2);
        var options = MissionBuilder.PlayerShipOptions(data, catalog, mission, "britain", 1900, 0, 77UL);
        Assert(options.Count == 1 && options[0].Available && options[0].Cost > 0f && options[0].Tonnage > 0f,
            "allowed hull option lists availability, cost and tonnage");
        Assert(!MissionBuilder.IsHullAvailable(data, catalog, hull!, "britain", 1800), "hull generation availability respects the year");
        Assert(MissionBuilder.PlayerNationFor(mission) == "britain" && MissionBuilder.EnemyNationFor(mission) == "germany",
            "mission nations parse from custom params");
        var oneShip = new[] { new MissionShipChoice("b_2") };
        var twoShips = new[] { new MissionShipChoice("b_2"), new MissionShipChoice("b_2") };
        Assert(!MissionBuilder.ValidatePlayerSelection(data, catalog, MakeMission(0f, 1), twoShips, out _, out string? limitProblem, "britain", 1900, 0, 77UL) &&
            limitProblem?.Contains("at most", StringComparison.OrdinalIgnoreCase) == true, "ship count limit refuses too many ships");
        var poor = MakeMission(1f, 2);
        Assert(!MissionBuilder.ValidatePlayerSelection(data, catalog, poor, oneShip, out _, out string? moneyProblem, "britain", 1900, 0, 77UL) &&
            moneyProblem?.Contains("limit", StringComparison.OrdinalIgnoreCase) == true, "money limit refuses an unaffordable fleet");
        Assert(MissionBuilder.BuildWithPlayerChoices(data, catalog, poor, oneShip, out _, out string? buildProblem, 0, seed: 77UL) is null &&
            buildProblem is not null, "mission build refuses a fleet over the money limit");
        var affordable = MakeMission(options[0].Cost * 2f + 1000f, 2);
        var setup = MissionBuilder.BuildWithPlayerChoices(data, catalog, affordable, oneShip, out double cost, out string? problem, 0, seed: 77UL);
        Assert(setup is not null && setup.PlayerFleet.Count == 1 && setup.EnemyFleet.Count >= 1 &&
            Math.Abs(cost - options[0].Cost) < options[0].Cost * 0.01 && Math.Abs(setup.PlayerConstructionCost - cost) < 0.01,
            $"pre-battle selection builds the mission fleet within the money limit: {problem}");
        var auto = MissionBuilder.AutoPlayerChoices(data, catalog, affordable, "britain", 1900, 0, 77UL);
        Assert(auto.Count > 0 && auto.Count <= 2 && MissionBuilder.AutoPlayerChoices(data, catalog, affordable, "britain", 1900, 0, 77UL).SequenceEqual(auto),
            "default mission fleet builds deterministically within limits");

        // Shared designs: a blueprint in the pool builds a matching class ship for the skirmish.
        string cls = hull!.Params.ShipType;
        var blueprint = new ShipBlueprint("Shared Test", hull.Name, MathF.Max(1000f, hull.TonnageMin), 20f,
            new ArmorScheme(BeltInches: 8f), Array.Empty<string>(), Array.Empty<PlacedPart>());
        var setupShared = new SkirmishSetup
        {
            PlayerNation = "britain", EnemyNation = "germany", PlayerYear = 1900, EnemyYear = 1900,
            PlayerShips = new Dictionary<string, int> { [cls] = 1 }, EnemyShips = new Dictionary<string, int> { [cls] = 1 },
            UseSharedDesigns = true, Seed = 42UL,
        };
        var sharedBuilt = SkirmishBuilder.Build(data, catalog, setupShared, out string? sharedError, new[] { blueprint });
        Assert(sharedBuilt is not null && sharedBuilt.Value.Player.Any(s => s.Name.Contains("Shared Test", StringComparison.Ordinal)) &&
            sharedBuilt.Value.Enemy.Count >= 1 && sharedBuilt.Value.Player.All(s => s.Blueprint is not null),
            $"shared-design skirmish builds matching class ships: {sharedError}");
    }

    private static void MissionAndSkirmishBuilders()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var setup = new SkirmishSetup
        {
            PlayerNation = "britain", EnemyNation = "germany", PlayerYear = 1900, EnemyYear = 1900,
            PlayerShips = new Dictionary<string, int> { ["dd"] = 2, ["bb"] = 1 },
            EnemyShips = new Dictionary<string, int> { ["ca"] = 2 },
            DistanceMeters = 5000f, Seed = 42UL,
        };
        var built = SkirmishBuilder.Build(data, catalog, setup, out string? error);
        Assert(built is not null && built.Value.Player.Count >= 2 && built.Value.Enemy.Count >= 1,
            $"skirmish fleets built: {error}");
        Assert(built!.Value.Player.All(s => s.Spec.Side == 0) && built.Value.Enemy.All(s => s.Spec.Side == 1),
            "skirmish sides set");
        Assert(MissionBuilder.ResolveHull(catalog, "b_2", "britain") is not null, "mission hull token resolves");
        Assert(P1Catalogs.Submarines(data).Count > 0 && P1Catalogs.Canals(data).Count > 0 && P1Catalogs.Missions(data).Count > 0,
            "real submarine, canal and mission tables parse");
        var playable = P1Catalogs.Missions(data).Where(m => m.Playable).Take(10).ToList();
        Assert(playable.Count > 0, "playable missions exist in the vanilla table");
        int builtMissions = 0;
        foreach (var candidate in playable)
        {
            var builtMission = MissionBuilder.Build(data, catalog, candidate, 0, seed: 77UL);
            if (builtMission is not null && builtMission.PlayerFleet.Count > 0 && builtMission.EnemyFleet.Count > 0) builtMissions++;
        }
        Assert(builtMissions > 0, "mission fleets built for playable missions");
    }

    private static void BattleSaveRoundTrip()
    {
        var rules = FleetBattleTests.Rules();
        var first = new[] { FleetBattleTests.Ship("Alpha", 0, 14f, 2f, 8f), FleetBattleTests.Ship("Beta", 0, 8f, 1f, 3f) };
        var second = new[] { FleetBattleTests.Ship("Gamma", 1, 14f, 2f, 8f), FleetBattleTests.Ship("Delta", 1, 8f, 1f, 3f) };
        var engagement = BattleResolver.Start(rules, first, second, 3000f, 99UL);
        var sim = engagement.Simulation;
        sim.SetShellOrder(sim.Ships[0], BattleShellOrder.Ap);
        sim.SetShootMode(sim.Ships[0], BattleShootMode.Aggressive);
        sim.SetDivisionSpread(sim.Ships[0].Division, DivisionSpread.Close);
        for (int i = 0; i < 180; i++) engagement.Step();
        var save = engagement.ExportSave();
        var jsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        };
        string json = JsonSerializer.Serialize(save, jsonOptions);
        var loaded = JsonSerializer.Deserialize<BattleSaveState>(json, jsonOptions);
        Assert(loaded is not null && loaded.Ships.Length == save.Ships.Length && loaded.Divisions.Length == save.Divisions.Length,
            "battle save JSON round-trips");
        var restored = FleetEngagement.Restore(rules, loaded!);
        Assert(MathF.Abs(restored.Simulation.Time - sim.Time) < 0.01f && restored.Simulation.Ships.Count == sim.Ships.Count,
            "timer and ships restored");
        Assert(restored.Simulation.Shells.Count == sim.Shells.Count && restored.Simulation.TorpedoesInWater.Count == sim.TorpedoesInWater.Count,
            "shells and torpedoes restored");
        Assert(restored.Simulation.Divisions.Any(d => d.GuardTargetIdOk() || d.Spread == DivisionSpread.Close), "division orders restored");
        for (int i = 0; i < 240 && engagement.Result is null && restored.Result is null; i++)
        {
            engagement.Step();
            restored.Step();
        }
        Assert(engagement.Result is not null && restored.Result is not null &&
            engagement.Result.Winner == restored.Result.Winner &&
            MathF.Abs(engagement.Result.Duration - restored.Result.Duration) < 0.01f,
            "continued battle reaches the same result after restoring");
    }

    private static void CampaignSaveRoundTrip()
    {
        var data = Data(
            ("submarines", "@name,nameUi,enabled,type,displacement,cost,crew,attack,stealth,raiding_power,hull_strength,speed,range,mines,countries,param\n" +
                "sub_a,Test submarine,,sub_hull,500,100000,20,3,20,50000000,100,12,10000,20,,type(ss)\n"),
            ("technologies", "@name,type,year,effect\nsub_tech,subs,1890,unlock(sub_a)\n"),
            ("canals", "@name,nameUi,provinceId,availability_year\nsuez_canal,Suez Canal,north_egypt,1890\n"));
        var sim = Sim();
        sim.ConfigureDesignUnlocks(data);
        sim.ConfigureGameData(data);
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        player.Technologies.Add(new TechState("sub_tech", "subs", 1890, 1, progress: 100f));
        player.Fleet.Add(Ship("P1"));
        player.Fleet.Add(Ship("P2"));
        rival.Fleet.Add(Ship("R1"));
        sim.ConfigureFleetTheatre("Test sea", new[]
        {
            new FleetStation(player.Id, "West harbour"), new FleetStation(rival.Id, "East harbour"),
        });
        sim.EnsureTaskForces();
        Assert(sim.TryOrderSubmarine(player, "sub_a", out _), "submarine ordered");
        var main = sim.TaskForcesOf(player.Id).Single();
        Assert(sim.TrySplitTaskForce(player, main, new[] { "P2" }, "Saved Force", out var detached, out _), "task force split");
        for (int i = 0; i < 4; i++) sim.NextTurn();
        Assert(player.Submarines.Count == 1, "submarine commissioned before save");
        sim.Minefields.Add(new MinefieldState { OwnerId = player.Id, LocationId = "West harbour", Strength = 120f, Active = true });
        sim.Blockades.Add(new BlockadeState { BlockaderId = player.Id, BlockedId = rival.Id, Active = true, Influence = 0.7f });
        sim.RefreshBlockadeIncomeFlags();
        string folder = Directory.CreateTempSubdirectory("openuad-p1-save-").FullName;
        try
        {
            string path = Path.Combine(folder, "p1.openuad");
            OpenUadCampaignSave.Write(path, sim);
            var loaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
            Assert(loaded.Nations[0].Submarines.Count == 1 && loaded.Nations[0].Submarines[0].ClassId == "sub_a", "submarine survives save");
            Assert(loaded.TaskForces.Count == sim.TaskForces.Count && loaded.TaskForces.Any(t => t.Name == "Saved Force"), "task forces survive save");
            Assert(loaded.TaskForces.Single(t => t.Name == "Saved Force").ShipNames.SequenceEqual(new[] { "P2" }), "task force ships survive save");
            Assert(loaded.Minefields.Count == 1 && loaded.Minefields[0].Strength == 120f, "minefields survive save");
            Assert(loaded.Blockades.Count == 1 && loaded.Blockades[0].Influence == 0.7f, "blockades survive save");
            Assert(loaded.Canals.Count == 1 && loaded.Canals[0].Id == "suez_canal" && loaded.Canals[0].Open, "canals survive save");
            loaded.NextTurn();
            Assert(loaded.IsAtTurnBoundary, "loaded campaign continues");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void CampaignMidBattleSave()
    {
        var sim = Sim();
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        player.Fleet.Add(Ship("Player one"));
        rival.Fleet.Add(Ship("Rival one"));
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        sim.ConfigureFleetTheatre("Test sea", new[]
        {
            new FleetStation(player.Id, "West harbour"), new FleetStation(rival.Id, "East harbour"),
        });
        Assert(sim.TrySetFleetOrder(player.Id, FleetOrder.Patrol), "patrol order");
        Assert(sim.BeginInteractiveTurn() is null && sim.PendingWartimeEncounter is not null, "encounter offered");
        var engagement = sim.BeginWartimeBattle(sim.PendingWartimeEncounter!.AvailableShips);
        for (int i = 0; i < 80; i++) engagement.Step();
        string folder = Directory.CreateTempSubdirectory("openuad-midbattle-").FullName;
        try
        {
            string path = Path.Combine(folder, "midbattle.openuad");
            OpenUadCampaignSave.WriteBattle(path, sim);
            var loaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
            Assert(loaded.HasPendingFleetBattle && loaded.PendingBattleEngagement is not null, "pending battle restored");
            Assert(loaded.PendingWartimeEncounter is { } offer && offer.Player.Id == player.Id && offer.Opponent.Id == rival.Id,
                "pending encounter restored");
            Assert(!loaded.IsAtTurnBoundary && loaded.CurrentTurn == sim.CurrentTurn, "in-progress turn restored");
            var restored = loaded.PendingBattleEngagement!;
            Assert(restored.Simulation.Ships.Count == engagement.Simulation.Ships.Count &&
                MathF.Abs(restored.Simulation.Time - engagement.Simulation.Time) < 0.01f, "battle resumes at the saved time");
            var result = restored.Resolve();
            Assert(loaded.CompleteFleetBattle(restored) == result, "restored battle completes into the campaign");
            var summary = loaded.ResumeInteractiveTurn();
            Assert(summary is not null && loaded.IsAtTurnBoundary && summary.Battles.Count == 1, "campaign turn finishes after resumed battle");
        }
        finally { Directory.Delete(folder, true); }
    }
    private static LoadedGameData SubmarineData() => Data(
        ("submarines", "@name,nameUi,enabled,type,displacement,cost,crew,attack,stealth,raiding_power,hull_strength,speed,range,mines,countries,param\n" +
            "sub_tac,Tactical boat,,sub_hull,500,100000,20,4,3,50000000,50,12,10000,20,,type(ss)\n"),
        ("technologies", "@name,type,year,effect\nsub_tac_tech,subs,1890,unlock(sub_tac)\n"),
        ("battleTypeEx", "@name,BattleType,ProbabilityWeight,ShipTypesAttacker,ShipTypesDefender,MinShipsAttacker,MaxShipsAttacker,MinShipsDefender,MaxShipsDefender,EngageDistanceMin,EngageDistanceMax,NeedSwap,ObjectivesAttacker,ObjectivesDefender,Disabled,AttackerTitle,AttackerText\n" +
            "sub_raid,SubmarineRaid,10,ss,\"dd, cl\",1,3,0,2,30000,45000,1,sink,sink,,AttackTitle,AttackText\n" +
            "sub_attack,SubmarineAttack,5,ss,\"bb, ca\",1,1,0,1,30000,45000,1,sink,sink,,AttackTitle2,AttackText2\n"));

    private static void SubmarineTacticalAndAi()
    {
        var data = SubmarineData();
        var sim = Sim();
        sim.ConfigureDesignUnlocks(data);
        sim.ConfigureGameData(data);
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        var parsedTypes = CampaignBattleType.FromGameData(data);
        Assert(parsedTypes.Count == 2 && parsedTypes.Any(t => t.Kind == CampaignBattleKind.SubmarineRaid && t.IsSubmarine) &&
            parsedTypes.Any(t => t.Kind == CampaignBattleKind.SubmarineAttack && t.IsSubmarine),
            "submarine raid and attack battleTypeEx rows are staged");
        sim.BattleTypes = parsedTypes;
        player.Submarines.Add(new SubmarineState("Boat", "Boat", "sub_tac", (int)SubmarineRole.Unrestricted));
        rival.Fleet.AddRange(new[] { Ship("Escort 1"), Ship("Escort 2") });
        Assert(sim.TryStartSubmarineBattle(player, "Boat", rival, out string? problem), $"start tactical submarine battle: {problem}");
        var battle = sim.ActiveSubmarineBattle(player);
        Assert(battle is not null && battle.Active && battle.Transports > 0 && battle.EscortNames.Count is >= 1 and <= 2,
            "tactical submarine battle created with escorts and transports");
        Assert(battle!.BattleTypeId is "sub_raid" or "sub_attack" && battle.MissionTitle.Length > 0 && battle.MissionText.Length > 0,
            "submarine action uses the staged battle type title/text");
        for (int i = 0; i < 12 && battle!.Active; i++) sim.ResolveSubmarineBattleAction(battle.Id, SubmarineBattleAction.Attack);
        Assert(!battle!.Active && battle.Result != "Active" && battle.TransportsSunk > 0 && battle.VictoryPointsGained > 0f,
            "tactical submarine attack resolves with transports sunk and war score");
        Assert(battle.Log.Count >= 2, "tactical battle keeps a round log");
        Assert(battle.LastAction == "Attack" && battle.TorpedoHits > 0 &&
            battle.DepthChargeHits + battle.DepthChargesMissed > 0,
            "tactical battle tracks last action, torpedo hits and depth-charge counters");

        // Submarines have a map layer: patrol orders move them to a sea area and area summaries list them.
        var mapSim = Sim();
        mapSim.ConfigureDesignUnlocks(data);
        mapSim.ConfigureGameData(data);
        var mapPlayer = mapSim.Nations[0];
        var mapRival = mapSim.Nations[1];
        mapPlayer.Submarines.Add(new SubmarineState("Patrol boat", "Patrol boat", "sub_tac", (int)SubmarineRole.Unrestricted));
        mapSim.ConfigureFleetTheatre("Test sea", new[]
        {
            new FleetStation(mapPlayer.Id, "West harbour"), new FleetStation(mapRival.Id, "East harbour"),
        });
        mapSim.EnsureTaskForces();
        mapSim.EnsureSubmarineLocations();
        string seaId = mapSim.FleetTheatre!.Map.Places.First(p => p.Kind == CampaignPlaceKind.SeaArea).Id;
        Assert(mapSim.TryOrderSubmarinePatrol(mapPlayer, "Patrol boat", seaId, out string? patrolProblem), $"order submarine patrol: {patrolProblem}");
        Assert(mapPlayer.Submarines[0].InTransit && mapPlayer.Submarines[0].Route is { Count: > 0 }, "submarine route planned");
        mapSim.NextTurn();
        Assert(mapPlayer.Submarines[0].LocationId == seaId && !mapPlayer.Submarines[0].InTransit &&
            mapPlayer.Submarines[0].PatrolAreaId == seaId, "submarine arrives at its patrol area");
        Assert(mapSim.AreaSummaries().Any(a => a.Submarines.Any(s => s.Name == "Patrol boat")) &&
            mapSim.SubmarineAreaRaidingPower(mapPlayer.Id, seaId) > 0f, "area summary and raiding power include submarines");

        // Surface encounters ignore submarine battle types.
        var surfaceSim = Sim();
        surfaceSim.BattleTypes = parsedTypes;
        var sp = surfaceSim.Nations[0];
        var sr = surfaceSim.Nations[1];
        sp.Fleet.Add(Ship("Surface A"));
        sr.Fleet.Add(Ship("Surface B"));
        surfaceSim.Relations[0].AtWar = true;
        surfaceSim.Relations[0].Tension = -100f;
        surfaceSim.ConfigureFleetTheatre("Test sea", new[]
        {
            new FleetStation(sp.Id, "West harbour"), new FleetStation(sr.Id, "East harbour"),
        });
        Assert(surfaceSim.TrySetFleetOrder(sp.Id, FleetOrder.Patrol), "surface patrol order");
        var surfaceSummary = surfaceSim.BeginInteractiveTurn();
        Assert(surfaceSummary is not null && surfaceSim.PendingWartimeEncounter is null && surfaceSim.IsAtTurnBoundary,
            "surface meetings do not draw submarine-only battle types");

        // AI navies build unlocked submarines when at war.
        var aiSim = Sim();
        aiSim.ConfigureDesignUnlocks(data);
        aiSim.ConfigureGameData(data);
        var ai = aiSim.Nations[1];
        ai.Cash = 100_000_000;
        ai.Technologies.Add(new TechState("sub_tac_tech", "subs", 1890, 1, progress: 100f));
        aiSim.Relations[0].AtWar = true;
        aiSim.Relations[0].Tension = -100f;
        for (int i = 0; i < 80 && ai.Submarines.Count + ai.SubmarineOrders.Count == 0; i++) aiSim.NextTurn();
        Assert(ai.Submarines.Count + ai.SubmarineOrders.Count > 0, "AI nation orders researched submarines");
    }

    private static void DetachedTaskForces()
    {
        // A detached task force at sea fights its own meeting battle.
        var sim = Sim();
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        player.Fleet.AddRange(new[] { Ship("Main ship"), Ship("Detached ship") });
        rival.Fleet.Add(Ship("Rival ship"));
        sim.ConfigureFleetTheatre("Test sea", new[]
        {
            new FleetStation(player.Id, "West harbour"), new FleetStation(rival.Id, "East harbour"),
        });
        sim.EnsureTaskForces();
        var main = sim.TaskForcesOf(player.Id).Single();
        Assert(sim.TrySplitTaskForce(player, main, new[] { "Detached ship" }, "Detached", out var detached, out _), "split detached force");
        string seaId = sim.FleetTheatre!.Map.Places.First(p => p.Kind == CampaignPlaceKind.SeaArea).Id;
        Assert(sim.TryOrderTaskForce(player, detached!, seaId, out string? orderProblem), $"order detached force: {orderProblem}");
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        Assert(sim.BeginInteractiveTurn() is null, "interactive turn waits at the detached force encounter");
        var offer = sim.PendingWartimeEncounter;
        Assert(offer is not null, "detached task force creates an encounter");
        Assert(offer!.AvailableShips.Single().Name == "Detached ship", "detached force fights with its own ship only");
        sim.WithdrawPendingEncounter();
        sim.ResumeInteractiveTurn();

        // A detached force at sea also provides blockade power when the navy is split.
        var blockSim = Sim(Params(("blockade_income_modifier", "0.5")), new OpenUadRuleset(FleetPositionBlockades: true));
        var bp = blockSim.Nations[0];
        var br = blockSim.Nations[1];
        bp.Fleet.AddRange(new[] { Ship("Home guard"), Ship("Blockader") });
        blockSim.ConfigureFleetTheatre("Test sea", new[]
        {
            new FleetStation(bp.Id, "West harbour"), new FleetStation(br.Id, "East harbour"),
        });
        blockSim.EnsureTaskForces();
        var bMain = blockSim.TaskForcesOf(bp.Id).Single();
        Assert(blockSim.TrySplitTaskForce(bp, bMain, new[] { "Blockader" }, "Blockade group", out var blockadeGroup, out _), "split blockade group");
        string bSea = blockSim.FleetTheatre!.Map.Places.First(p => p.Kind == CampaignPlaceKind.SeaArea).Id;
        Assert(blockSim.TryOrderTaskForce(bp, blockadeGroup!, bSea, out _), "order blockade group to sea");
        blockSim.Relations[0].AtWar = true;
        blockSim.Relations[0].Tension = -100f;
        blockSim.NextTurn();
        Assert(blockSim.Blockades.Any(b => b.Active && b.BlockaderId == bp.Id && b.BlockedId == br.Id),
            "detached task force at sea blockades the enemy");
    }

    private static void DesignPoolChecksumMigrationAndTamperDetection()
    {
        var designA = new ShipBlueprint("Design A", "hull_a", 20_000f, 20f, new ArmorScheme(),
            new[] { "comp_a" }, new[] { new PlacedPart("m1", "gun_a") { OffsetX = 1f } });
        var designB = new ShipBlueprint("Design B", "hull_b", 30_000f, 22f, new ArmorScheme(),
            new[] { "comp_b" }, new[] { new PlacedPart("m2", "gun_b") });
        string folder = Directory.CreateTempSubdirectory("openuad-pool-hash-").FullName;
        string path = Path.Combine(folder, "legacy-designs.json");
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { designA, designB },
                new JsonSerializerOptions { WriteIndented = true }));
            var legacy = DesignPoolStore.LoadChecked(path);
            Assert(legacy.WasLegacy && legacy.Designs.Count == 2 && legacy.Migrated == 2 && legacy.Rejected == 0,
                "legacy unhashed design files load and report checksum migration");
            Assert(DesignPoolStore.Migrate(path, out string? migrateError) && migrateError is null,
                $"legacy design file migrates: {migrateError}");
            var migrated = DesignPoolStore.LoadChecked(path);
            string migratedText = File.ReadAllText(path);
            Assert(!migrated.WasLegacy && migrated.Designs.Count == 2 && migrated.Migrated == 0 &&
                migrated.Rejected == 0 && migratedText.Contains("OpenUAD.DesignPool") &&
                migratedText.Contains("ContentHash"), "migrated design file carries stable checksums");
            var updatedB = designB with { TargetDisplacementTons = 31_000f };
            Assert(DesignPoolStore.Share(path, updatedB, out string? shareError),
                $"checksummed share writes the pool: {shareError}");
            var shared = DesignPoolStore.LoadChecked(path);
            Assert(shared.Designs.Count == 2 && shared.Migrated == 0 && shared.Rejected == 0 &&
                shared.Designs.Any(d => d.Name == "Design B" && MathF.Abs(d.TargetDisplacementTons - 31_000f) < 0.01f),
                "sharing replaces the hashed design and keeps valid entries");
            string original = File.ReadAllText(path);
            string tampered = System.Text.RegularExpressions.Regex.Replace(original,
                "(\"TargetDisplacementTons\":\\s*)20000", "${1}21000");
            Assert(tampered != original, "test can tamper a design field in the checksummed file");
            File.WriteAllText(path, tampered);
            var detected = DesignPoolStore.LoadChecked(path);
            Assert(detected.Rejected == 1 && detected.Designs.Count == 1 &&
                detected.Designs[0].Name == "Design B",
                "checksum verification rejects a tampered design while keeping intact entries");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void AiSeaZoneRouteDistanceWeighting()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var personality = AiPersonality.FromGameData(data)["german_ai"];
        var p = Params(("ai_needed_tonnage_min", "5000"), ("ai_needed_tonnage_ratio", "0.5"),
            ("ai_max_detached_squadrons", "1"), ("ai_max_ships_per_detachment", "6"),
            ("ai_home_reserve_tonnage_fraction", "0.05"), ("minor_diplomacy_event_chance", "0"),
            ("minor_pact_chance", "0"), ("minor_non_aggression_chance", "0"),
            ("minor_trade_agreement_chance", "0"), ("ai_secondary_front_areas", "0"),
            ("ai_front_distance_penalty", "0.15"));
        var sim = Sim(p);
        var human = sim.Nations[0];
        var ai = sim.Nations[1];
        ai.Personality = personality;
        var other = new NationState("c", "Nation C", false, 100_000_000, 1_200_000)
        {
            IsMajorPower = true, Personality = personality,
        };
        sim.Nations.Add(other);
        sim.Relations.Add(new DiplomaticRelation("b", "c") { AtWar = true, Tension = -100f });
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        for (int i = 0; i < 6; i++) ai.Fleet.Add(Ship($"AI {i + 1}", 10_000f));
        for (int i = 0; i < 2; i++) human.Fleet.Add(Ship($"Human {i + 1}", 10_000f));
        for (int i = 0; i < 2; i++) other.Fleet.Add(Ship($"Other {i + 1}", 10_000f));
        var places = new List<CampaignPlace>();
        var stations = new List<FleetStation>();
        int index = 0;
        foreach (var nation in sim.Nations)
        {
            string home = $"home-{nation.Id}";
            string patrol = nation.Id == "a" ? "seaC" : nation.Id == "c" ? "seaA" : "seaB";
            places.Add(new CampaignPlace(home, $"{nation.DisplayName} port", CampaignPlaceKind.Port, index++ * 4, 50, nation.Id));
            stations.Add(new FleetStation(nation.Id, $"{nation.DisplayName} port")
            {
                HomePortId = home, PatrolAreaId = patrol, LocationId = home,
            });
        }
        places.Add(new CampaignPlace("seaA", "Sea A", CampaignPlaceKind.SeaArea, 20, 55));
        places.Add(new CampaignPlace("seaB", "Sea B", CampaignPlaceKind.SeaArea, 30, 58));
        places.Add(new CampaignPlace("seaC", "Sea C", CampaignPlaceKind.SeaArea, 40, 61));
        var passages = new[]
        {
            new SeaPassage("home-a", "seaC", 3), new SeaPassage("home-b", "seaB", 1),
            new SeaPassage("home-b", "seaA", 1), new SeaPassage("home-b", "seaC", 3),
            new SeaPassage("home-c", "seaA", 1),
        };
        sim.ConfigureFleetTheatre(new CampaignMap(places, passages), stations);
        sim.NextTurn();
        var plans = sim.AiFrontPlans(ai);
        var far = plans.First(plan => plan.AreaId == "seaC");
        var near = plans.First(plan => plan.AreaId == "seaA");
        Assert(far.DistanceMonths > near.DistanceMonths, "front plans expose different sea-zone route distances");
        var detachment = sim.TaskForces.FirstOrDefault(t => t.NationId == ai.Id && !t.IsMain);
        Assert(detachment is not null && detachment.PatrolAreaId == "seaA",
            $"route-distance weighting sends the limited detachment to the nearer equal-need front " +
            $"(area={detachment?.PatrolAreaId}, near={near.DistanceMonths}, far={far.DistanceMonths})");
    }

    private static void AiGlobalRebalanceOptimizer()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var personality = AiPersonality.FromGameData(data)["german_ai"];
        var p = Params(("ai_needed_tonnage_min", "5000"), ("ai_needed_tonnage_ratio", "0.5"),
            ("ai_max_detached_squadrons", "2"), ("ai_max_ships_per_detachment", "6"),
            ("ai_home_reserve_tonnage_fraction", "0.05"), ("minor_diplomacy_event_chance", "0"),
            ("minor_pact_chance", "0"), ("minor_non_aggression_chance", "0"),
            ("minor_trade_agreement_chance", "0"), ("ai_secondary_front_areas", "0"));
        var sim = Sim(p);
        var human = sim.Nations[0];
        var ai = sim.Nations[1];
        ai.Personality = personality;
        var other = new NationState("c", "Nation C", false, 100_000_000, 1_200_000)
        {
            IsMajorPower = true, Personality = personality,
        };
        sim.Nations.Add(other);
        sim.Relations.Add(new DiplomaticRelation("b", "c") { AtWar = true, Tension = -100f });
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        for (int i = 0; i < 6; i++) ai.Fleet.Add(Ship($"AI {i + 1}", 10_000f));
        for (int i = 0; i < 5; i++) human.Fleet.Add(Ship($"Human {i + 1}", 10_000f));
        for (int i = 0; i < 4; i++) other.Fleet.Add(Ship($"Other {i + 1}", 10_000f));
        var places = new List<CampaignPlace>();
        var stations = new List<FleetStation>();
        int index = 0;
        foreach (var nation in sim.Nations)
        {
            string home = $"home-{nation.Id}";
            string patrol = nation.Id == "a" ? "seaA" : nation.Id == "c" ? "seaC" : "seaB";
            places.Add(new CampaignPlace(home, $"{nation.DisplayName} port", CampaignPlaceKind.Port, index++ * 4, 50, nation.Id));
            stations.Add(new FleetStation(nation.Id, $"{nation.DisplayName} port")
            {
                HomePortId = home, PatrolAreaId = patrol, LocationId = home,
            });
        }
        places.Add(new CampaignPlace("seaA", "Sea A", CampaignPlaceKind.SeaArea, 20, 55));
        places.Add(new CampaignPlace("seaB", "Sea B", CampaignPlaceKind.SeaArea, 30, 58));
        places.Add(new CampaignPlace("seaC", "Sea C", CampaignPlaceKind.SeaArea, 40, 61));
        var passages = new[]
        {
            new SeaPassage("home-a", "seaA", 1), new SeaPassage("home-b", "seaB", 1),
            new SeaPassage("home-b", "seaA", 1), new SeaPassage("home-b", "seaC", 1),
            new SeaPassage("home-c", "seaC", 1),
        };
        sim.ConfigureFleetTheatre(new CampaignMap(places, passages), stations);
        sim.NextTurn();
        var detachments = sim.TaskForces.Where(t => t.NationId == ai.Id && !t.IsMain && t.ShipNames.Count > 0).ToList();
        var detA = detachments.FirstOrDefault(d => d.PatrolAreaId == "seaA");
        var detC = detachments.FirstOrDefault(d => d.PatrolAreaId == "seaC");
        Assert(detA is not null && detC is not null && detA.ShipNames.Count == 2 && detC.ShipNames.Count == 2,
            $"global rebalance moves a ship from over-covered seaA to unmet seaC " +
            $"(A={detA?.ShipNames.Count}, C={detC?.ShipNames.Count})");
    }

    private static void AiFrontPriorityOptimizer()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var personality = AiPersonality.FromGameData(data)["german_ai"];
        var p = Params(("ai_needed_tonnage_min", "5000"), ("ai_needed_tonnage_ratio", "0.5"),
            ("ai_max_detached_squadrons", "1"), ("ai_max_ships_per_detachment", "6"),
            ("ai_home_reserve_tonnage_fraction", "0.1"), ("minor_diplomacy_event_chance", "0"),
            ("minor_pact_chance", "0"), ("minor_non_aggression_chance", "0"),
            ("minor_trade_agreement_chance", "0"), ("ai_secondary_front_areas", "0"));
        var sim = Sim(p);
        var human = sim.Nations[0];
        var ai = sim.Nations[1];
        ai.Personality = personality;
        var other = new NationState("c", "Nation C", false, 100_000_000, 1_200_000)
        {
            IsMajorPower = true, Personality = personality,
        };
        sim.Nations.Add(other);
        sim.Relations.Add(new DiplomaticRelation("b", "c") { AtWar = true, Tension = -100f });
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        for (int i = 0; i < 6; i++) ai.Fleet.Add(Ship($"AI {i + 1}", 10_000f));
        for (int i = 0; i < 2; i++) human.Fleet.Add(Ship($"Human {i + 1}", 10_000f));
        for (int i = 0; i < 2; i++) other.Fleet.Add(Ship($"Other {i + 1}", 20_000f));
        var places = new List<CampaignPlace>();
        var stations = new List<FleetStation>();
        int index = 0;
        foreach (var nation in sim.Nations)
        {
            string home = $"home-{nation.Id}";
            string patrol = nation.Id == "a" ? "seaA" : nation.Id == "c" ? "seaC" : "seaB";
            places.Add(new CampaignPlace(home, $"{nation.DisplayName} port", CampaignPlaceKind.Port, index++ * 4, 50, nation.Id));
            stations.Add(new FleetStation(nation.Id, $"{nation.DisplayName} port")
            {
                HomePortId = home, PatrolAreaId = patrol, LocationId = home,
            });
        }
        places.Add(new CampaignPlace("seaA", "Sea A", CampaignPlaceKind.SeaArea, 20, 55));
        places.Add(new CampaignPlace("seaB", "Sea B", CampaignPlaceKind.SeaArea, 30, 58));
        places.Add(new CampaignPlace("seaC", "Sea C", CampaignPlaceKind.SeaArea, 40, 61));
        var passages = new[]
        {
            new SeaPassage("home-a", "seaA", 1), new SeaPassage("home-b", "seaB", 1),
            new SeaPassage("home-b", "seaA", 1), new SeaPassage("home-b", "seaC", 1),
            new SeaPassage("home-c", "seaC", 1),
        };
        sim.ConfigureFleetTheatre(new CampaignMap(places, passages), stations);
        sim.NextTurn();
        var plans = sim.AiFrontPlans(ai);
        Assert(plans.Any(plan => plan.AreaId == "seaC" && MathF.Abs(plan.NeededTonnage - 20_000f) < 1f) &&
            plans.Any(plan => plan.AreaId == "seaA" && MathF.Abs(plan.NeededTonnage - 10_000f) < 1f),
            "higher-need enemy front is built alongside the player front");
        var detachment = sim.TaskForces.FirstOrDefault(t => t.NationId == ai.Id && !t.IsMain);
        Assert(detachment is not null && detachment.PatrolAreaId == "seaC" && detachment.ShipNames.Count >= 2,
            $"allocator assigns the limited detachment to the highest-need front rather than raw order " +
            $"(area={detachment?.PatrolAreaId}, ships={detachment?.ShipNames.Count})");
    }

    private static void AiCoalitionAndSecondaryFrontPlanning()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var personality = AiPersonality.FromGameData(data)["german_ai"];
        var p = Params(("ai_needed_tonnage_min", "5000"), ("ai_needed_tonnage_ratio", "0.5"),
            ("ai_max_detached_squadrons", "3"), ("ai_max_ships_per_detachment", "6"),
            ("ai_home_reserve_tonnage_fraction", "0.1"), ("minor_diplomacy_event_chance", "0"),
            ("minor_pact_chance", "0"), ("minor_non_aggression_chance", "0"),
            ("minor_trade_agreement_chance", "0"), ("ai_secondary_front_areas", "1"),
            ("ai_secondary_front_tonnage_fraction", "0.4"), ("ai_minor_tonnage_per_power", "12"));
        var sim = Sim(p);
        var human = sim.Nations[0];
        var ai = sim.Nations[1];
        ai.Personality = personality;
        var other = new NationState("c", "Nation C", false, 100_000_000, 1_200_000)
        {
            IsMajorPower = true, Personality = personality,
        };
        var ally = new NationState("d", "Nation D", false, 100_000_000, 1_200_000)
        {
            IsMajorPower = true, Personality = personality,
        };
        sim.Nations.Add(other);
        sim.Nations.Add(ally);
        sim.Relations.Add(new DiplomaticRelation("b", "c") { AtWar = true, Tension = -100f });
        sim.Relations.Add(new DiplomaticRelation("c", "d") { IsAlliance = true, Tension = 60f });
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        for (int i = 0; i < 6; i++) ai.Fleet.Add(Ship($"AI {i + 1}", 10_000f));
        for (int i = 0; i < 2; i++) human.Fleet.Add(Ship($"Human {i + 1}", 10_000f));
        for (int i = 0; i < 2; i++) other.Fleet.Add(Ship($"Other {i + 1}", 4_000f));
        for (int i = 0; i < 2; i++) ally.Fleet.Add(Ship($"Ally {i + 1}", 20_000f));
        var places = new List<CampaignPlace>();
        var stations = new List<FleetStation>();
        int index = 0;
        foreach (var nation in sim.Nations)
        {
            string home = $"home-{nation.Id}";
            string patrol = nation.Id switch { "a" => "seaA", "c" => "seaC", "d" => "seaD", _ => "seaB" };
            places.Add(new CampaignPlace(home, $"{nation.DisplayName} port", CampaignPlaceKind.Port, index++ * 4, 50, nation.Id));
            stations.Add(new FleetStation(nation.Id, $"{nation.DisplayName} port")
            {
                HomePortId = home, PatrolAreaId = patrol, LocationId = home,
            });
        }
        places.Add(new CampaignPlace("seaA", "Sea A", CampaignPlaceKind.SeaArea, 20, 55));
        places.Add(new CampaignPlace("seaB", "Sea B", CampaignPlaceKind.SeaArea, 30, 58));
        places.Add(new CampaignPlace("seaC", "Sea C", CampaignPlaceKind.SeaArea, 40, 61));
        places.Add(new CampaignPlace("seaD", "Sea D", CampaignPlaceKind.SeaArea, 50, 64));
        var passages = new[]
        {
            new SeaPassage("home-a", "seaA", 1), new SeaPassage("home-b", "seaB", 1),
            new SeaPassage("home-b", "seaA", 1), new SeaPassage("home-b", "seaC", 1),
            new SeaPassage("home-b", "seaD", 2), new SeaPassage("home-c", "seaC", 1),
            new SeaPassage("home-c", "seaD", 1), new SeaPassage("home-d", "seaD", 1),
        };
        sim.ConfigureFleetTheatre(new CampaignMap(places, passages), stations);
        sim.NextTurn();
        var plans = sim.AiFrontPlans(ai);
        var planA = plans.FirstOrDefault(plan => plan.AreaId == "seaA");
        var planC = plans.FirstOrDefault(plan => plan.AreaId == "seaC");
        var planD = plans.FirstOrDefault(plan => plan.AreaId == "seaD");
        Assert(planA is not null && planC is not null && planD is not null,
            "AI plans primary fronts for each enemy plus a secondary sea-zone front");
        Assert(!planA!.IsSecondary && !planC!.IsSecondary && planD!.IsSecondary && planD.EnemyId == "c",
            "secondary front is marked and tied to the enemy whose port reaches it");
        Assert(MathF.Abs(planA.NeededTonnage - 10_000f) < 1f &&
            MathF.Abs(planC.NeededTonnage - 24_000f) < 1f,
            $"needed tonnage includes an enemy's allied major fleet (A={planA.NeededTonnage}, C={planC.NeededTonnage})");
        Assert(MathF.Abs(planD.NeededTonnage - 9_600f) < 1f,
            $"secondary front receives a scaled coalition requirement, got {planD.NeededTonnage}");
        sim.MinorNations.Add(new MinorNation("m", "Minorland", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 1000,
        });
        sim.MinorAlliances.Add(new MinorAllianceState("c", "m", sim.CurrentTurn, 0d));
        var reinforced = sim.AiFrontPlans(ai).First(plan => plan.AreaId == "seaC");
        Assert(MathF.Abs(reinforced.NeededTonnage - 30_000f) < 1f,
            $"needed tonnage adds allied minor squadron power as tonnage, got {reinforced.NeededTonnage}");
    }

    private static void MinorTacticalBattleRecordsAndPersistence()
    {
        var p = Params(("minor_diplomacy_event_chance", "0"), ("minor_pact_chance", "0"),
            ("minor_non_aggression_chance", "0"), ("minor_trade_agreement_chance", "0"),
            ("minor_peace_chance", "0"), ("minor_invasion_chance", "0"), ("minor_war_min_months", "99"),
            ("minor_nation_income_growth", "0"), ("minor_nation_research_rate", "0"),
            ("minor_nation_fleet_build_months", "999"), ("minor_nation_max_ships", "8"));
        CampaignSimulation MakeTheatreSim(bool playerAtSea = false)
        {
            var sim = Sim(p);
            var places = new List<CampaignPlace>();
            var stations = new List<FleetStation>();
            int index = 0;
            foreach (var nation in sim.Nations)
            {
                string home = $"home-{nation.Id}";
                places.Add(new CampaignPlace(home, $"{nation.DisplayName} port", CampaignPlaceKind.Port, index++ * 3, 50, nation.Id));
                bool atSea = playerAtSea && nation.Id == "a";
                stations.Add(new FleetStation(nation.Id, $"{nation.DisplayName} port",
                    atSea ? FleetPosition.PatrolArea : FleetPosition.HomePort)
                {
                    HomePortId = home, PatrolAreaId = "sea", LocationId = atSea ? "sea" : home,
                });
            }
            places.Add(new CampaignPlace("home-m1", "Minor One port", CampaignPlaceKind.Port, 10, 50, "m1"));
            places.Add(new CampaignPlace("home-m2", "Minor Two port", CampaignPlaceKind.Port, 13, 50, "m2"));
            places.Add(new CampaignPlace("sea", "Sea", CampaignPlaceKind.SeaArea, 20, 55));
            var passages = sim.Nations.Select(n => new SeaPassage($"home-{n.Id}", "sea", 1))
                .Append(new SeaPassage("home-m1", "sea", 1)).Append(new SeaPassage("home-m2", "sea", 1)).ToArray();
            sim.ConfigureFleetTheatre(new CampaignMap(places, passages), stations);
            return sim;
        }

        var sim = MakeTheatreSim();
        sim.MinorNations.Add(new MinorNation("m1", "Minor One", 5000, true)
        {
            ProvinceCount = 2, Ships = 4, FleetPower = 1600, RivalId = "m2", Tension = 100f,
            WarTargetId = "m2", WarStartTurn = 0,
        });
        sim.MinorNations.Add(new MinorNation("m2", "Minor Two", 5000, true)
        {
            ProvinceCount = 2, Ships = 4, FleetPower = 1600, RivalId = "m1", Tension = 100f,
            WarTargetId = "m1", WarStartTurn = 0,
        });
        sim.NextTurn();
        sim.EnsureTaskForces();
        foreach (string id in new[] { "m1", "m2" })
        {
            var force = sim.TaskForces.First(t => t.NationId == id);
            force.LocationId = "sea";
            force.PatrolAreaId = "sea";
            force.Route.Clear();
            force.InTransit = false;
        }
        sim.NextTurn();
        var battle = sim.MinorBattles.LastOrDefault(b => b.MinorVsMinor);
        Assert(battle is not null && battle.LocationId == "sea" &&
            battle.AttackerId is "m1" or "m2" && battle.DefenderId is "m1" or "m2" &&
            battle.AttackerId != battle.DefenderId, "minor-vs-minor battle records both sides and the sea area");
        Assert(battle!.AttackerPower > 0f && battle.DefenderPower > 0f &&
            battle.AttackerShipsBefore > 0 && battle.DefenderShipsBefore > 0 &&
            battle.AttackerLosses >= 0 && battle.DefenderLosses >= 0 &&
            battle.Result is "Attacker victory" or "Defender victory" or "Stalemate",
            "minor battle record captures forces, ships before, losses and outcome");
        Assert(battle.Log.Count >= 3 && battle.Log[0].Contains("Contact at sea") &&
            battle.Log.Any(line => line.Contains("lost")) && battle.Log.Any(line => line.Contains("Outcome:")),
            "minor battle record keeps a detailed contact/exchange/outcome log");
        string folder = Path.Combine(Path.GetTempPath(), $"openuad-minor-battles-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "minor-battles.openuad");
            OpenUadCampaignSave.Write(path, sim);
            var reloaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
            var saved = reloaded.MinorBattles.FirstOrDefault(b => b.Id == battle.Id);
            Assert(saved is not null && saved.AttackerId == battle.AttackerId && saved.DefenderId == battle.DefenderId &&
                saved.AttackerLosses == battle.AttackerLosses && saved.DefenderLosses == battle.DefenderLosses &&
                saved.Result == battle.Result && saved.Log.SequenceEqual(battle.Log),
                "minor battle tactical records persist through save/load");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        var majorSim = MakeTheatreSim(playerAtSea: true);
        majorSim.MinorNations.Add(new MinorNation("m1", "Minor One", 5000, true)
        {
            ProvinceCount = 2, Ships = 3, FleetPower = 1200, RivalId = "a", Tension = 100f,
            WarTargetId = "a", WarStartTurn = 0,
        });
        majorSim.Nations[0].Fleet.Add(Ship("Player flagship", 30_000f));
        majorSim.NextTurn();
        majorSim.EnsureTaskForces();
        var minorForce = majorSim.TaskForces.First(t => t.NationId == "m1");
        minorForce.LocationId = "sea";
        minorForce.PatrolAreaId = "sea";
        minorForce.Route.Clear();
        minorForce.InTransit = false;
        var playerForce = majorSim.TaskForces.First(t => t.NationId == "a");
        playerForce.LocationId = "sea";
        playerForce.PatrolAreaId = "sea";
        playerForce.Route.Clear();
        playerForce.InTransit = false;
        majorSim.NextTurn();
        var majorBattle = majorSim.MinorBattles.LastOrDefault(b => !b.MinorVsMinor && b.DefenderId == "a");
        Assert(majorBattle is not null && majorBattle.LocationId == "sea" &&
            majorBattle.DefenderPower > 0f && majorBattle.DefenderShipsBefore > 0 &&
            majorBattle.Log.Count >= 3 &&
            (majorBattle.DamagedShipName is not null || majorBattle.Log.Any(line => line.Contains("no defending ship"))),
            $"minor-vs-major battle record captures defender power, ship damage and log " +
            $"(battles={majorSim.MinorBattles.Count}, " +
            $"battle={(majorBattle is null ? "null" : $"{majorBattle.LocationId}/{majorBattle.DefenderPower}/{majorBattle.DefenderShipsBefore}/{majorBattle.Log.Count}")}, " +
            $"minorForce={minorForce.LocationId}/{minorForce.InTransit}/{minorForce.Route.Count}, " +
            $"playerForce={playerForce.LocationId}/{playerForce.InTransit}/{playerForce.Route.Count}, " +
            $"target={majorSim.MinorNationById("m1")?.WarTargetId})");
    }

    private static void AiDesignLibraryRefreshAndObsoleteManagement()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var sim = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 4242);
        sim.BattleRules = new BattleRules(data.Params, PenetrationTable.FromGameData(data));
        var skip = sim.Nations.Where(n => n.IsMajorPower && n.Id != "germany")
            .Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var summary = sim.SimulatePreparationMonths(data, catalog, 180, maxShipsPerNation: 2,
            maxConcurrentBuilds: 1, skipFleetNations: skip, skipNations: skip);
        var germany = sim.Nations.First(n => n.Id == "germany");
        Assert(germany.Designs.Count > 0 && germany.Designs.Count <= 16,
            $"AI design library stays populated and bounded after long preparation ({germany.Designs.Count})");
        Assert(germany.Designs.Any(d => d.Name.EndsWith("1885 Design", StringComparison.Ordinal)) &&
            germany.Designs.Any(d => d.Name.EndsWith("1890 Design", StringComparison.Ordinal)) &&
            germany.Designs.Any(d => d.Name.EndsWith("1895 Design", StringComparison.Ordinal)),
            "AI design library refreshes plans every refresh period as the campaign year advances");
        Assert(germany.ObsoleteDesigns.Count > 0 &&
            germany.ObsoleteDesigns.Any(name => name.EndsWith("1885 Design", StringComparison.Ordinal)),
            "oldest AI plans become obsolete once newer refreshed plans exist");
        Assert(germany.ObsoleteDesigns.All(name => germany.Designs.Any(d => d.Name == name) ||
            germany.Designs.Count <= 16), "obsolete AI plans are tracked against the design library");
        Assert(summary.Months == 180 && sim.CurrentTurn == 0 && sim.CurrentDate.Year == 1900,
            "long preparation restores the campaign to turn 0");
    }

    private static void MinorNonAggressionAndTradeTreaties()
    {
        var p = Params(("minor_diplomacy_event_chance", "0"), ("minor_pact_chance", "0"),
            ("minor_non_aggression_chance", "0"), ("minor_trade_agreement_chance", "0"),
            ("minor_peace_chance", "0"), ("minor_trade_income_share", "0.05"),
            ("minor_nation_income_growth", "0"), ("minor_nation_research_rate", "0"));
        var sim = Sim(p);
        var human = sim.Nations[0];
        sim.MinorNations.Add(new MinorNation("m1", "Minor One", 10_000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        sim.MinorNations.Add(new MinorNation("m2", "Minor Two", 10_000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        sim.Provinces.Add(new ProvinceState("pm1", "m1", 100_000, 2f) { AnnualIncome = 10_000, HasPort = true });
        sim.Provinces.Add(new ProvinceState("pm2", "m2", 100_000, 2f) { AnnualIncome = 10_000, HasPort = true });
        Assert(!sim.HasMinorNonAggressionPact("m1", "m2") && !sim.HasMinorTradeAgreement("m1", "m2") &&
            !sim.HasMinorPact("m1", "m2"), "minors start without treaties");
        Assert(sim.TryFormMinorNonAggressionPact("m1", "m2", out string? problem1) &&
            sim.HasMinorNonAggressionPact("m1", "m2") && sim.HasMinorNonAggressionPact("m2", "m1") &&
            sim.MinorNonAggressionPartners("m1").SequenceEqual(new[] { "m2" }) &&
            !sim.HasMinorPact("m1", "m2"),
            $"non-aggression pact forms independently: {problem1}");
        Assert(!sim.TryFormMinorNonAggressionPact("m1", "m2", out _),
            "duplicate non-aggression pact is refused");
        Assert(sim.TryFormMinorTradeAgreement("m1", "m2", out string? problem2) &&
            sim.HasMinorTradeAgreement("m1", "m2") && sim.HasMinorTradeAgreement("m2", "m1") &&
            sim.MinorTradePartners("m1").SequenceEqual(new[] { "m2" }) &&
            Math.Abs(sim.MinorTradeIncomeBonus("m1") - 500d) < 0.01,
            $"trade agreement forms and grants a 5% partner-income share: {problem2}");
        Assert(!sim.TryFormMinorTradeAgreement("m1", "m2", out _),
            "duplicate trade agreement is refused");
        Assert(sim.TryFormMinorPact("m1", "m2", out string? problem3) &&
            sim.HasMinorPact("m1", "m2") && sim.MinorPactPartners("m1").Contains("m2") &&
            sim.HasMinorNonAggressionPact("m1", "m2") && sim.HasMinorTradeAgreement("m1", "m2"),
            $"defensive pact stacks with existing treaty tiers: {problem3}");
        Assert(sim.CancelMinorTreaty("m1", "m2", MinorPactState.DefensiveKind) &&
            !sim.HasMinorPact("m1", "m2") && sim.HasMinorNonAggressionPact("m1", "m2") &&
            sim.HasMinorTradeAgreement("m1", "m2"),
            "one treaty tier can be cancelled without removing the others");
        Assert(sim.TryFormMinorPact("m1", "m2", out _), "defensive pact can be re-signed after cancellation");
        double before = sim.MinorNationById("m1")!.ProvinceIncome;
        sim.NextTurn();
        double after = sim.MinorNationById("m1")!.ProvinceIncome;
        Assert(after > before + 400 && after < before + 600,
            $"monthly minor progression adds trade-partner income ({before} -> {after})");
        Assert(!sim.IsMinorAtWarWith("m1", "m2") && !sim.IsMinorAtWarWith("m2", "m1") &&
            !sim.IsMinorHostileTo("m1", "m2") && !sim.IsMinorHostileTo("m2", "m1"),
            "treaty partners remain at peace and trade income stays available");
        string folder = Path.Combine(Path.GetTempPath(), $"openuad-minor-treaties-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "minor-treaties.openuad");
            OpenUadCampaignSave.Write(path, sim);
            var reloaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
            Assert(reloaded.MinorPacts.Count == 3 && reloaded.HasMinorNonAggressionPact("m1", "m2") &&
                reloaded.HasMinorTradeAgreement("m1", "m2") && reloaded.HasMinorPact("m1", "m2") &&
                Math.Abs(reloaded.MinorTradeIncomeBonus("m1") -
                    reloaded.MinorNationById("m2")!.ProvinceIncome * 0.05) < 0.01,
                "all minor treaty tiers and trade income survive a save round trip");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        var autoSim = Sim(Params(("minor_diplomacy_event_chance", "0"), ("minor_pact_chance", "0"),
            ("minor_non_aggression_chance", "1"), ("minor_trade_agreement_chance", "1"),
            ("minor_max_treaties", "3"), ("minor_peace_chance", "0")));
        autoSim.MinorNations.Add(new MinorNation("m1", "Minor One", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        autoSim.MinorNations.Add(new MinorNation("m2", "Minor Two", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        autoSim.Provinces.Add(new ProvinceState("pm1", "m1", 100_000, 2f) { AnnualIncome = 5_000, HasPort = true });
        autoSim.Provinces.Add(new ProvinceState("pm2", "m2", 100_000, 2f) { AnnualIncome = 5_000, HasPort = true });
        autoSim.NextTurn();
        Assert(autoSim.HasMinorNonAggressionPact("m1", "m2") && autoSim.HasMinorTradeAgreement("m1", "m2") &&
            !autoSim.HasMinorPact("m1", "m2"),
            "minors auto-form non-aggression and trade treaties through deterministic monthly diplomacy");

        var warSim = Sim(Params(("minor_diplomacy_event_chance", "1"), ("minor_pact_chance", "0"),
            ("minor_non_aggression_chance", "0"), ("minor_trade_agreement_chance", "0"),
            ("minor_tension_gain", "100"), ("minor_war_tension_threshold", "1"), ("minor_peace_chance", "0")));
        warSim.MinorNations.Add(new MinorNation("m1", "Minor One", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        warSim.MinorNations.Add(new MinorNation("m2", "Minor Two", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        warSim.Provinces.Add(new ProvinceState("pm1", "m1", 100_000, 2f) { AnnualIncome = 5_000, HasPort = true });
        warSim.Provinces.Add(new ProvinceState("pm2", "m2", 100_000, 2f) { AnnualIncome = 5_000, HasPort = true });
        Assert(warSim.TryFormMinorNonAggressionPact("m1", "m2", out _) &&
            warSim.TryFormMinorTradeAgreement("m1", "m2", out _), "NAP and trade form before tension test");
        warSim.NextTurn();
        Assert(warSim.MinorNationById("m1")!.WarTargetId != "m2" && warSim.MinorNationById("m2")!.WarTargetId != "m1",
            "non-aggression/trade partners never choose each other as rivals or go to war");
    }

    private static void RicherLandBattleResolution()
    {
        var p = Params(("minor_peace_chance", "0"), ("minor_diplomacy_event_chance", "0"),
            ("minor_pact_chance", "0"), ("minor_invasion_chance", "0"), ("minor_war_min_months", "99"));
        var sim = Sim(p);
        var human = sim.Nations[0];
        human.StateBudget = 10_000_000_000d;
        sim.MinorNations.Add(new MinorNation("m1", "Minor One", 5000, false)
        {
            ProvinceCount = 1, Ships = 0, FleetPower = 0, WarTargetId = "a", RivalId = "a", Tension = 100f, WarStartTurn = 0,
        });
        sim.Provinces.Add(new ProvinceState("pm1", "m1", 1_000_000, 6f)
        {
            AnnualIncome = 5_000, HasPort = false, PreviousOwner = "m1",
        });
        Assert(sim.TryStartProvinceBattle(human, "m1", "pm1", out string? problem1),
            $"land offensive starts: {problem1}");
        var battle = sim.ProvinceBattles.Single(b => b.Active && b.ProvinceId == "pm1");
        Assert(!battle.IsRebellion && MathF.Abs(battle.AttackerSupply - 1f) < 0.001f &&
            battle.DefenderEntrenchment > 0.1f && battle.LastReport.Contains("entrenchment"),
            "land battle starts with full attacker supply and development-based defender entrenchment");
        float startEntrenchment = battle.DefenderEntrenchment;
        sim.NextTurn();
        Assert(battle.Active && battle.AttackerSupply < 1f && battle.AttackerSupply >= 0.25f &&
            battle.DefenderEntrenchment >= startEntrenchment && battle.AttackerLosses >= 0 &&
            battle.DefenderLosses >= 0 && battle.AttackerAdvance > 0f && battle.LastReport.Contains("month 1"),
            $"first month advances with deterministic supply decay, entrenchment growth and casualty tracking " +
            $"(active={battle.Active}, supply={battle.AttackerSupply}, entrench={battle.DefenderEntrenchment}, " +
            $"losses={battle.AttackerLosses}/{battle.DefenderLosses}, advance={battle.AttackerAdvance}, report={battle.LastReport})");
        string folder = Path.Combine(Path.GetTempPath(), $"openuad-land-battle-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "land-battle.openuad");
            OpenUadCampaignSave.Write(path, sim);
            var reloaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
            var loadedBattle = reloaded.ProvinceBattles.Single(b => b.ProvinceId == "pm1");
            Assert(MathF.Abs(loadedBattle.AttackerSupply - battle.AttackerSupply) < 0.001f &&
                MathF.Abs(loadedBattle.DefenderEntrenchment - battle.DefenderEntrenchment) < 0.001f &&
                loadedBattle.AttackerLosses == battle.AttackerLosses && loadedBattle.LastReport == battle.LastReport,
                "land battle entrenchment, supply, losses and report survive a save round trip");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
        for (int i = 0; i < 12 && !sim.MinorNationById("m1")!.IsDissolved; i++) sim.NextTurn();
        var finished = sim.ProvinceBattles.Single(b => b.ProvinceId == "pm1");
        Assert(!finished.Active && sim.Provinces.Single(prov => prov.Id == "pm1").ControllerId == human.Id &&
            sim.MinorNationById("m1")!.IsDissolved && finished.LastReport.Contains("captured") &&
            finished.AttackerLosses > 0 && finished.DefenderLosses > 0,
            "a strong offensive captures the province and records the final month/casualties");

        var stallParams = Params(("minor_peace_chance", "0"), ("minor_diplomacy_event_chance", "0"),
            ("minor_pact_chance", "0"));
        var stallSim = Sim(stallParams);
        var weak = stallSim.Nations[0];
        var strong = stallSim.Nations[1];
        weak.StateBudget = 1d;
        strong.StateBudget = 10_000_000_000d;
        stallSim.Relations[0].AtWar = true;
        stallSim.Relations[0].Tension = -100f;
        var target = stallSim.Provinces.Single(prov => prov.Id == "pb");
        target.Development = 10f;
        target.Population = 10_000_000d;
        target.PreviousOwner = "b";
        Assert(stallSim.TryStartProvinceBattle(weak, strong, "pb", out string? problem2),
            $"weak offensive starts: {problem2}");
        var stalled = stallSim.ProvinceBattles.Single(b => b.Active && b.ProvinceId == "pb");
        for (int i = 0; i < 12 && stalled.Active; i++) stallSim.NextTurn();
        Assert(!stalled.Active && target.ControllerId == strong.Id && stalled.AttackerAdvance < 100f &&
            stalled.DefenderEntrenchment > 0.3f && stalled.LastReport.Contains("failed"),
            "a weak offensive stalls against a strong entrenched defender instead of capturing the province");
    }

    private static void MinorDefensivePacts()
    {
        var p = Params(("minor_diplomacy_event_chance", "0"), ("minor_pact_chance", "0"),
            ("minor_peace_chance", "0"));
        var sim = Sim(p);
        var human = sim.Nations[0];
        sim.MinorNations.Add(new MinorNation("m1", "Minor One", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        sim.MinorNations.Add(new MinorNation("m2", "Minor Two", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        sim.MinorNations.Add(new MinorNation("m3", "Minor Three", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        sim.Provinces.Add(new ProvinceState("pm1", "m1", 100_000, 2f) { AnnualIncome = 5_000, HasPort = true });
        sim.Provinces.Add(new ProvinceState("pm2", "m2", 100_000, 2f) { AnnualIncome = 5_000, HasPort = true });
        sim.Provinces.Add(new ProvinceState("pm3", "m3", 100_000, 2f) { AnnualIncome = 5_000, HasPort = true });
        Assert(sim.TryFormMinorPact("m1", "m2", out string? problem1) && sim.HasMinorPact("m2", "m1") &&
            sim.MinorPactPartners("m1").SequenceEqual(new[] { "m2" }), $"minor defensive pact forms: {problem1}");
        Assert(!sim.TryFormMinorPact("m1", "m2", out _) && !sim.TryFormMinorPact("m1", "m1", out _) &&
            !sim.TryFormMinorPact("m1", "ghost", out _), "duplicate, self or unknown minor pacts are refused");
        Assert(sim.TryDeclareWarOnMinor(human, "m1", out string? problem2) &&
            sim.IsMinorAtWarWith("m1", human.Id) && sim.IsMinorAtWarWith("m2", human.Id) &&
            !sim.IsMinorAtWarWith("m3", human.Id),
            $"defensive pact calls the allied minor into war: {problem2}");
        Assert(!sim.TryFormMinorPact("m1", "m3", out _), "a minor already at war cannot sign a defensive pact");
        string folder = Path.Combine(Path.GetTempPath(), $"openuad-minor-pacts-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "minor-pacts.openuad");
            OpenUadCampaignSave.Write(path, sim);
            var reloaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
            Assert(reloaded.MinorPacts.Count == 1 && reloaded.HasMinorPact("m1", "m2") &&
                reloaded.IsMinorAtWarWith("m2", human.Id),
                "minor defensive pacts and their wars survive a save round trip");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        var autoSim = Sim(Params(("minor_diplomacy_event_chance", "0"), ("minor_pact_chance", "1"),
            ("minor_max_pacts", "1"), ("minor_peace_chance", "0")));
        autoSim.MinorNations.Add(new MinorNation("m1", "Minor One", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        autoSim.MinorNations.Add(new MinorNation("m2", "Minor Two", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        autoSim.Provinces.Add(new ProvinceState("pm1", "m1", 100_000, 2f) { AnnualIncome = 5_000, HasPort = true });
        autoSim.Provinces.Add(new ProvinceState("pm2", "m2", 100_000, 2f) { AnnualIncome = 5_000, HasPort = true });
        autoSim.NextTurn();
        Assert(autoSim.HasMinorPact("m1", "m2"), "minors form a defensive pact through deterministic monthly diplomacy");

        var warSim = Sim(Params(("minor_diplomacy_event_chance", "1"), ("minor_pact_chance", "0"),
            ("minor_tension_gain", "100"), ("minor_war_tension_threshold", "1"), ("minor_peace_chance", "0")));
        var warHuman = warSim.Nations[0];
        warSim.MinorNations.Add(new MinorNation("m1", "Minor One", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        warSim.MinorNations.Add(new MinorNation("m2", "Minor Two", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        warSim.Provinces.Add(new ProvinceState("pm1", "m1", 100_000, 2f) { AnnualIncome = 5_000, HasPort = true });
        warSim.Provinces.Add(new ProvinceState("pm2", "m2", 100_000, 2f) { AnnualIncome = 5_000, HasPort = true });
        Assert(warSim.TryFormMinorPact("m1", "m2", out _), "pact forms before war tension test");
        warSim.NextTurn();
        Assert(warSim.MinorNationById("m1")!.WarTargetId != "m2" && warSim.MinorNationById("m2")!.WarTargetId != "m1" &&
            (warSim.IsMinorAtWarWith("m1", warHuman.Id) || warSim.IsMinorAtWarWith("m2", warHuman.Id)),
            "pacted minors never choose each other as rivals or declare war on each other");
    }

    private static void MajorMinorBilateralDiplomacy()
    {
        var sim = Sim(Params(("minor_alliance_proposal_chance", "1"), ("minor_diplomacy_event_chance", "0"),
            ("minor_peace_chance", "0")));
        var human = sim.Nations[0];
        sim.MinorNations.Add(new MinorNation("m", "Minorland", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800,
        });
        sim.Provinces.Add(new ProvinceState("pm", "m", 100_000, 2f)
        {
            AnnualIncome = 5_000, HasPort = true,
        });
        double budget = human.StateBudget;
        Assert(sim.TryProposeMinorAlliance(human, "m", out string? problem1),
            $"major proposes a minor alliance: {problem1}");
        var alliance = sim.MinorAlliances.SingleOrDefault(a => a.Major == human.Id && a.Minor == "m");
        Assert(alliance is not null && Math.Abs(human.StateBudget - (budget + alliance.BudgetShare)) < 0.01 &&
            Math.Abs(alliance.BudgetShare - 500) < 0.01, "minor alliance adds its sphere budget share");
        Assert(!sim.TryProposeMinorAlliance(human, "m", out _), "duplicate minor alliance is refused");
        Assert(!sim.TryDeclareWarOnMinor(human, "m", out _), "an allied minor cannot be attacked before cancelling the alliance");
        Assert(sim.TryCancelMinorAlliance(human, "m", out string? problem2) &&
            sim.MinorAlliances.All(a => a.Minor != "m") && Math.Abs(human.StateBudget - budget) < 0.01,
            $"cancelling the minor alliance removes the budget share: {problem2}");
        Assert(sim.TryDeclareWarOnMinor(human, "m", out string? problem3) &&
            sim.IsMinorAtWarWith("m", human.Id) && sim.IsMinorHostileTo("m", human.Id),
            $"major declares war on a minor: {problem3}");
        Assert(!sim.TryProposeMinorAlliance(human, "m", out _), "a hostile minor cannot be allied while at war");
        Assert(sim.TryOfferMinorPeace(human, "m", out string? problem4) &&
            !sim.IsMinorAtWarWith("m", human.Id) && !sim.IsMinorHostileTo("m", human.Id),
            $"major makes peace with a minor: {problem4}");
        Assert(!sim.TryOfferMinorPeace(human, "m", out _), "peace with a minor already at peace is refused");
    }

    private static void MinorNationProvinceInvasionsAndLandBattles()
    {
        var p = Params(("minor_peace_chance", "0"), ("minor_diplomacy_event_chance", "0"),
            ("minor_invasion_chance", "0"), ("minor_war_min_months", "99"));
        var sim = Sim(p);
        var human = sim.Nations[0];
        human.StateBudget = 10_000_000_000d;
        sim.MinorNations.Add(new MinorNation("m1", "Minor One", 5000, true)
        {
            ProvinceCount = 1, Ships = 2, FleetPower = 800, WarTargetId = "a", RivalId = "a", Tension = 100f, WarStartTurn = 0,
        });
        sim.Provinces.Add(new ProvinceState("pm1", "m1", 100_000, 2f)
        {
            AnnualIncome = 5_000, HasPort = true, PreviousOwner = "m1",
        });
        human.Fleet.Add(Ship("A Fleet", 30_000f));
        Assert(sim.IsMinorHostileTo("m1", human.Id), "a minor war target is hostile to the major");
        Assert(sim.TryStartNavalInvasion(human, "m1", "pm1", out string? problem1),
            $"a major can launch a naval invasion against a hostile minor: {problem1}");
        Assert(sim.ConquestEvents.Any(c => c.Active && c.AttackerId == human.Id && c.DefenderId == "m1" && c.ProvinceId == "pm1"),
            "minor-defended naval invasion is recorded");
        for (int i = 0; i < 3; i++) sim.NextTurn();
        Assert(sim.Provinces.Single(prov => prov.Id == "pm1").ControllerId == human.Id &&
            sim.MinorNationById("m1")!.IsDissolved && sim.MinorProvinces("m1").Count == 0,
            "a naval invasion captures a minor province and dissolves a landless minor");

        sim.MinorNations.Add(new MinorNation("m2", "Minor Two", 5000, false)
        {
            ProvinceCount = 1, Ships = 0, FleetPower = 0, WarTargetId = "a", RivalId = "a", Tension = 100f, WarStartTurn = 0,
        });
        sim.Provinces.Add(new ProvinceState("pm2", "m2", 100_000, 2f)
        {
            AnnualIncome = 5_000, HasPort = false, PreviousOwner = "m2",
        });
        Assert(sim.TryStartProvinceBattle(human, "m2", "pm2", out string? problem2),
            $"a major can launch a land offensive against a minor: {problem2}");
        Assert(sim.ProvinceBattles.Any(b => b.Active && b.AttackerId == human.Id && b.DefenderId == "m2" &&
            b.ProvinceId == "pm2"), "minor-defended land battle is recorded");
        for (int i = 0; i < 12 && sim.MinorNationById("m2") is { IsDissolved: false }; i++) sim.NextTurn();
        Assert(sim.Provinces.Single(prov => prov.Id == "pm2").ControllerId == human.Id &&
            sim.MinorNationById("m2")!.IsDissolved, "a land offensive captures a minor province and dissolves the minor");

        var rival = sim.Nations[1];
        rival.StateBudget = 5_000_000;
        rival.Fleet.Clear();
        sim.MinorNations.Add(new MinorNation("m3", "Minor Three", 5000, true)
        {
            ProvinceCount = 2, Ships = 8, FleetPower = 3200, WarTargetId = "b", RivalId = "b", Tension = 100f, WarStartTurn = 0,
        });
        sim.Provinces.Add(new ProvinceState("pm3", "m3", 100_000, 2f)
        {
            AnnualIncome = 5_000, HasPort = true, PreviousOwner = "m3",
        });
        double rivalBudget = rival.StateBudget;
        double minorIncome = sim.MinorNationById("m3")!.ProvinceIncome;
        int minorCount = sim.MinorNationById("m3")!.ProvinceCount;
        Assert(sim.TryStartNavalInvasion("m3", "b", "pb", out string? problem3),
            $"a minor can launch its own naval invasion against a major: {problem3}");
        for (int i = 0; i < 3; i++) sim.NextTurn();
        Assert(sim.Provinces.Single(prov => prov.Id == "pb").ControllerId == "m3" &&
            sim.MinorNationById("m3")!.ProvinceCount == minorCount + 1 &&
            sim.MinorNationById("m3")!.ProvinceIncome > minorIncome &&
            rival.StateBudget < rivalBudget,
            "a minor naval invasion captures a major province and moves its income");
    }

    private static void FullPreparationMonthsSimulation()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var baseline = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 909);
        var prepared = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 909);
        var zero = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 909);
        var zeroSummary = zero.SimulatePreparationMonths(data, catalog, 0);
        Assert(zeroSummary.Months == 0 && zero.CurrentTurn == 0 && zero.Nations.All(n => n.Fleet.Count == 0),
            "zero preparation months leaves a fresh campaign unchanged");
        var summary = prepared.SimulatePreparationMonths(data, catalog, 24, maxShipsPerNation: 8, maxConcurrentBuilds: 2);
        Assert(summary.Months == 24 && summary.ShipsOrdered > 0 && prepared.CurrentTurn == 0 &&
            prepared.CurrentDate.Year == 1900 && prepared.CurrentDate.Month == 1,
            $"preparation runs 24 months and restores turn 0 (ordered={summary.ShipsOrdered})");
        Assert(prepared.Nations.Where(n => !n.IsHuman).Any(n => n.Fleet.Count > 0 || n.Shipyard.Count > 0) &&
            summary.ShipsCommissioned + summary.ShipsOrdered > 0,
            "preparation simulates AI shipbuilding and shipyard commissioning");
        double baseBudget = baseline.Nations.Where(n => n.IsMajorPower).Sum(n => n.StateBudget);
        double prepBudget = prepared.Nations.Where(n => n.IsMajorPower).Sum(n => n.StateBudget);
        Assert(Math.Abs(prepBudget - baseBudget) > 1.0,
            $"preparation economy ticks change state budgets ({baseBudget} -> {prepBudget})");
        double baseProgress = baseline.Nations.Sum(n => n.Technologies.Sum(t => (double)t.Progress));
        double prepProgress = prepared.Nations.Sum(n => n.Technologies.Sum(t => (double)t.Progress));
        Assert(Math.Abs(prepProgress - baseProgress) > 0.01 || summary.TechnologiesCompleted > 0,
            "preparation research ticks change technology progress");
        Assert(prepared.MinorNations.Any(m => baseline.MinorNationById(m.Id) is { } b && Math.Abs(m.ProvinceIncome - b.ProvinceIncome) > 0.01),
            "preparation progresses medium/minor nation income");
        Assert(summary.EventsResolved > 0 &&
            prepared.Nations.Any(n => n.UsedEvents.Count > baseline.Nation(n.Id)!.UsedEvents.Count),
            $"preparation auto-resolves random events (resolved={summary.EventsResolved})");

        var twin = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 909);
        var twinSummary = twin.SimulatePreparationMonths(data, catalog, 24, maxShipsPerNation: 8, maxConcurrentBuilds: 2);
        Assert(twinSummary.ShipsOrdered == summary.ShipsOrdered &&
            twin.Nations.Select(n => n.Fleet.Count).SequenceEqual(prepared.Nations.Select(n => n.Fleet.Count)) &&
            twin.Nations.All(n => Math.Abs(n.StateBudget - prepared.Nation(n.Id)!.StateBudget) < 1e-6),
            "preparation is deterministic for the same seed and campaign data");

        string folder = Directory.CreateTempSubdirectory("openuad-prep-").FullName;
        string path = Path.Combine(folder, "prepared.openuad");
        OpenUadCampaignSave.Write(path, prepared);
        var loaded = OpenUadCampaignSave.Read(path, prepared.Params, prepared.BattleRules);
        Assert(loaded.CurrentTurn == 0 && loaded.Nations.All(n => n.Fleet.Count == prepared.Nation(n.Id)!.Fleet.Count &&
            n.Technologies.Count(t => t.IsResearched) == prepared.Nation(n.Id)!.Technologies.Count(t => t.IsResearched)),
            "prepared campaigns save and reload cleanly at turn 0");
    }

    private static void MissionAccFlagsAndHigherDifficultyLimits()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var weather = BattleConditionOptions.FromGameData(data).In(BattleConditionOptions.Weather)
            .GroupBy(w => w.SubName, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(2).ToList();
        Assert(weather.Count >= 2, "accuracy table provides weather rows");
        string accArg = string.Join(";", weather.Select(w => w.SubName));
        float expectedAccuracy = weather.Sum(w => w.AccuracyPercent);
        float expectedDetection = weather.Sum(w => w.DetectionPercent);
        var mission = new MissionSpec("acc_flags", "Acc and flags", true, true, "Sink the enemy", "", 60f, 0f, "sink", "b_2",
            1, "", 1900, "b_2", 1900, 4000f, 500f,
            $"country_player(britain), country_enemy(germany), flag_player(confederacy), flag_enemy(union), acc({accArg})",
            Array.Empty<string>())
        {
            PlayerHullEntries = new[] { new MissionHullEntry("b_2", 1, 1f) },
            EnemyHullEntries = new[] { new MissionHullEntry("b_2", 1, 1f) },
        };
        var setup = MissionBuilder.Build(data, catalog, mission, seed: 99UL);
        Assert(setup is not null && setup.PlayerFlag == "confederacy" && setup.EnemyFlag == "union" &&
            MissionBuilder.PlayerFlagFor(mission) == "confederacy" && MissionBuilder.EnemyFlagFor(mission) == "union",
            "flag_player and flag_enemy parse into the mission setup and helpers");
        Assert(setup!.AccuracyWeather.Count == weather.Count &&
            MathF.Abs(setup.AccuracyWeatherPercent - expectedAccuracy) < 0.01f &&
            MathF.Abs(setup.AccuracyWeatherDetectionPercent - expectedDetection) < 0.01f,
            "acc(...) weather tokens resolve to summed accuracy and detection modifiers");
        var conditions = MissionBuilder.Conditions(setup, data);
        Assert(conditions is not null && MathF.Abs(conditions.WeatherPercent - expectedAccuracy) < 0.01f &&
            MathF.Abs(conditions.DetectionPercent - expectedDetection) < 0.01f,
            "mission conditions include acc(...) weather modifiers");

        var parsedTable = UadCsvParser.ParseVanilla("missions", Encoding.UTF8.GetBytes(
            "@name,nameUi,enabled,playable,goal,desc,image,time,money,win,hulls,shipsLimit,allyHulls,year,enemyHulls,enemyYear,distance,spread,param,ch1,ch2,ch3,ch4,easyCaliber,easyArmor,easySpeed,easyMoney,hardCaliber,hardArmor,hardSpeed,hardMoney,legendaryCaliber,legendaryArmor,legendarySpeed,legendaryMoney\n" +
            "hard_row,Hard Row,,1,Goal,Desc,,60,1000,sink,b_2,1,,1900,b_2,1900,4000,500,param,,,,,10,100,15,1000,8,80,12,25,6,60,10,50\n"),
            "missions");
        var parsedData = new LoadedGameData(new Dictionary<string, CsvTable> { ["missions"] = parsedTable },
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var parsed = P1Catalogs.Missions(parsedData).Single();
        Assert(MathF.Abs(parsed.HardCaliberInches - 8f) < 0.01f && MathF.Abs(parsed.HardArmorMm - 80f) < 0.01f &&
            MathF.Abs(parsed.HardSpeedKnots - 12f) < 0.01f && MathF.Abs(parsed.HardMoney - 25f) < 0.01f &&
            MathF.Abs(parsed.LegendaryCaliberInches - 6f) < 0.01f && MathF.Abs(parsed.LegendaryArmorMm - 60f) < 0.01f &&
            MathF.Abs(parsed.LegendarySpeedKnots - 10f) < 0.01f && MathF.Abs(parsed.LegendaryMoney - 50f) < 0.01f,
            "missions parser reads optional Hard and Legendary limit columns");

        var limited = new MissionSpec("higher_limits", "Higher limits", true, true, "Sink the enemy", "", 60f, 0f, "sink", "b_2",
            1, "", 1900, "b_2", 1900, 4000f, 500f, "country_player(britain), country_enemy(germany)", Array.Empty<string>())
        {
            PlayerHullEntries = new[] { new MissionHullEntry("b_2", 1, 1f) },
            EnemyHullEntries = new[] { new MissionHullEntry("b_2", 1, 1f) },
            MoneyLimit = 2_000_000f, EasyCaliberInches = 9f, EasyArmorMm = 90f, EasySpeedKnots = 14f, EasyMoney = 100f,
            HardCaliberInches = 2f, HardArmorMm = 20f, HardSpeedKnots = 6f, HardMoney = 500f,
            LegendaryCaliberInches = 1f, LegendaryArmorMm = 10f, LegendarySpeedKnots = 4f, LegendaryMoney = 0f,
        };
        Assert(MathF.Abs(MissionBuilder.EffectiveMoneyLimit(limited, CampaignDifficulty.Hard) - 2_000_500f) < 0.01f &&
            MathF.Abs(MissionBuilder.EffectiveMoneyLimit(limited, CampaignDifficulty.Legendary) - 2_000_500f) < 0.01f,
            "Hard and Legendary money bonuses fall back from Legendary to Hard when absent");
        var hard = MissionBuilder.Build(data, catalog, limited, seed: 42UL, difficulty: CampaignDifficulty.Hard);
        Assert(hard is not null && hard.EnemyFleet.All(s => s.Spec.Guns.All(g => g.Gun.CaliberInch <= 2f + 1e-4f)) &&
            hard.EnemyFleet.All(s => s.Spec.Armor.BeltInches <= 20f / 25.4f + 0.05f) &&
            hard.EnemyFleet.All(s => s.Spec.MaxSpeedKnots <= 6f + 1e-4f),
            "Hard difficulty clamps enemy calibre, belt armor and speed");
        var legendary = MissionBuilder.Build(data, catalog, limited, seed: 42UL, difficulty: CampaignDifficulty.Legendary);
        Assert(legendary is not null && legendary.EnemyFleet.All(s => s.Spec.Guns.All(g => g.Gun.CaliberInch <= 1f + 1e-4f)) &&
            legendary.EnemyFleet.All(s => s.Spec.Armor.BeltInches <= 10f / 25.4f + 0.05f) &&
            legendary.EnemyFleet.All(s => s.Spec.MaxSpeedKnots <= 4f + 1e-4f),
            "Legendary difficulty clamps enemy calibre, belt armor and speed");
        Assert(MathF.Abs(MissionBuilder.DifficultyLimits(limited, CampaignDifficulty.Hard).Caliber - 2f) < 0.01f &&
            MathF.Abs(MissionBuilder.DifficultyLimits(limited, CampaignDifficulty.Legendary).Caliber - 1f) < 0.01f,
            "difficulty limit lookup returns Hard and Legendary values");
    }

    private static void AiNeededTonnageFrontPlanning()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var personality = AiPersonality.FromGameData(data)["german_ai"];
        var p = Params(("ai_needed_tonnage_min", "5000"), ("ai_needed_tonnage_ratio", "0.5"),
            ("ai_max_detached_squadrons", "3"), ("ai_max_ships_per_detachment", "6"),
            ("ai_home_reserve_tonnage_fraction", "0.1"), ("minor_diplomacy_event_chance", "0"));
        var sim = Sim(p);
        var human = sim.Nations[0];
        var ai = sim.Nations[1];
        var other = new NationState("c", "Nation C", false, 100_000_000, 1_200_000)
        {
            IsMajorPower = true, Personality = personality,
        };
        sim.Nations.Add(other);
        ai.Personality = personality;
        sim.Relations.Add(new DiplomaticRelation("b", "c") { AtWar = true, Tension = -100f });
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        for (int i = 0; i < 6; i++) ai.Fleet.Add(Ship($"AI {i + 1}", 10_000f));
        for (int i = 0; i < 2; i++) human.Fleet.Add(Ship($"Human {i + 1}", 10_000f));
        for (int i = 0; i < 2; i++) other.Fleet.Add(Ship($"Other {i + 1}", 4_000f));
        var places = new List<CampaignPlace>();
        var stations = new List<FleetStation>();
        int index = 0;
        foreach (var nation in sim.Nations)
        {
            string home = $"home-{nation.Id}";
            string patrol = nation.Id == "a" ? "seaA" : nation.Id == "c" ? "seaC" : "seaB";
            places.Add(new CampaignPlace(home, $"{nation.DisplayName} port", CampaignPlaceKind.Port, index++ * 4, 50, nation.Id));
            stations.Add(new FleetStation(nation.Id, $"{nation.DisplayName} port")
            {
                HomePortId = home, PatrolAreaId = patrol, LocationId = home,
            });
        }
        places.Add(new CampaignPlace("seaA", "Sea A", CampaignPlaceKind.SeaArea, 20, 55));
        places.Add(new CampaignPlace("seaB", "Sea B", CampaignPlaceKind.SeaArea, 30, 58));
        places.Add(new CampaignPlace("seaC", "Sea C", CampaignPlaceKind.SeaArea, 40, 61));
        var passages = new[]
        {
            new SeaPassage("home-a", "seaA", 1), new SeaPassage("home-b", "seaB", 1),
            new SeaPassage("home-b", "seaA", 1), new SeaPassage("home-b", "seaC", 1),
            new SeaPassage("home-c", "seaC", 1),
        };
        sim.ConfigureFleetTheatre(new CampaignMap(places, passages), stations);
        sim.NextTurn();
        var plans = sim.AiFrontPlans(ai);
        var planA = plans.FirstOrDefault(plan => plan.AreaId == "seaA");
        var planC = plans.FirstOrDefault(plan => plan.AreaId == "seaC");
        var planHome = plans.FirstOrDefault(plan => plan.AreaId == "seaB");
        Assert(plans.Count == 3 && planA is not null && planC is not null && planHome is not null,
            "AI builds a separate needed-tonnage plan for each enemy front plus a home patrol");
        Assert(planHome!.IsHomePatrol && MathF.Abs(planHome.NeededTonnage - 6_000f) < 1f &&
            planHome.DistanceMonths == 0f, "home patrol front scales with own fleet and needs no travel");
        Assert(planA!.DistanceMonths > 0f && planC!.DistanceMonths > 0f,
            "enemy fronts carry sea-route travel time from the home station");
        Assert(planA.EnemyId == human.Id && planC.EnemyId == other.Id && planHome.EnemyId is null,
            "home patrol front has no enemy while war fronts name their enemy");
        Assert(MathF.Abs(planA!.NeededTonnage - 10_000f) < 1f && MathF.Abs(planC!.NeededTonnage - 5_000f) < 1f,
            $"needed tonnage scales with enemy fleet tonnage: {planA.NeededTonnage} / {planC.NeededTonnage}");
        Assert(planA.NeededTonnage > planC.NeededTonnage, "stronger enemy front requires more tonnage");
        Assert(planA.RoleIndex is 1 or 3 or 4 && planC.RoleIndex is 1 or 3 or 4, "front plan carries a war role");
        var detachments = sim.TaskForces.Where(t => t.NationId == ai.Id && !t.IsMain).ToList();
        Assert(detachments.Count == 3, "AI forms one detached squadron per planned front including home patrol");
        Assert(detachments.All(d => d.ShipNames.Count == 1),
            "detached squadron size follows needed tonnage instead of a fixed count");
        Assert(detachments.Select(d => d.PatrolAreaId).Distinct(StringComparer.Ordinal).Count() == 3,
            "detached squadrons deploy to separate fronts");
        var main = sim.TaskForces.First(t => t.NationId == ai.Id && t.IsMain);
        Assert(main.ShipNames.Count >= 2 && main.ShipNames.Count < 6, "main fleet keeps a home reserve");
        Assert(main.PatrolAreaId == "seaA", "main fleet deploys to the top war front rather than the home patrol");
        var assigned = sim.AiFrontPlans(ai);
        Assert(assigned.All(plan => plan.AssignedTonnage > 0f),
            "front plans report tonnage assigned by main and detached forces");
        human.Fleet.Add(Ship("Human 3", 10_000f));
        var reinforced = sim.AiFrontPlans(ai).First(plan => plan.AreaId == "seaA");
        Assert(MathF.Abs(reinforced.NeededTonnage - 15_000f) < 1f,
            "needed tonnage adapts when the enemy fleet grows");
        sim.NextTurn();
        var seaADetachment = sim.TaskForces.First(t => t.NationId == ai.Id && !t.IsMain && t.PatrolAreaId == "seaA");
        Assert(seaADetachment.ShipNames.Count == 2 && seaADetachment.ShipNames.Sum(
                name => ai.Fleet.First(ship => ship.Name == name).Spec.Tonnage) >= 15_000f,
            "AI rebalances ships into an under-tonnage front detachment from its main reserve");
    }

    private static void MinorProvincesDiplomacyAndTaskForceCombat()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var real = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 777);
        var landed = real.MinorNations.FirstOrDefault(m => !m.IsDissolved && m.HasProvinceObjects &&
            real.MinorProvinces(m.Id).Count >= 2);
        Assert(landed is not null, "real campaign medium nations own ProvinceState objects");
        var owned = real.MinorProvinces(landed!.Id);
        Assert(landed.ProvinceCount == owned.Count &&
            Math.Abs(landed.ProvinceIncome - owned.Sum(p => p.AnnualIncome)) < 0.01,
            "minor province count and income match its real province objects");
        var major = real.Nations.First(n => n.IsMajorPower);
        var ceded = owned[0];
        double beforeBudget = major.StateBudget, beforeIncome = landed.ProvinceIncome;
        int beforeCount = landed.ProvinceCount;
        Assert(real.TransferProvinceToOwner(ceded, major.Id, "test cession"), "a province transfers to a major owner");
        var afterCession = real.MinorNationById(landed.Id)!;
        Assert(ceded.ControllerId == major.Id && afterCession.ProvinceCount == beforeCount - 1 &&
            Math.Abs(afterCession.ProvinceIncome - (beforeIncome - ceded.AnnualIncome)) < 0.01 &&
            Math.Abs(major.StateBudget - (beforeBudget + ceded.AnnualIncome)) < 0.01,
            "minor province transfer moves income and ownership");
        foreach (var remaining in real.MinorProvinces(landed.Id).ToList())
            Assert(real.TransferProvinceToOwner(remaining, major.Id, "test cession"), "remaining minor province transfers");
        Assert(real.MinorNationById(landed.Id)!.IsDissolved && real.MinorProvinces(landed.Id).Count == 0 &&
            real.MinorAlliances.All(a => a.Minor != landed.Id), "a minor with no provinces left dissolves");

        var p = Params(("minor_diplomacy_event_chance", "1"), ("minor_tension_gain", "100"),
            ("minor_war_tension_threshold", "100"), ("minor_peace_chance", "0"), ("minor_war_min_months", "1"),
            ("minor_nation_income_growth", "0"), ("minor_nation_research_rate", "0"),
            ("minor_nation_fleet_build_months", "999"), ("minor_nation_max_ships", "8"));
        var sim = Sim(p);
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        sim.MinorNations.Add(new MinorNation("m1", "Minor One", 5000, true)
            { ProvinceCount = 2, Ships = 3, FleetPower = 1200, HasProvinceObjects = false });
        sim.MinorNations.Add(new MinorNation("m2", "Minor Two", 5000, true)
            { ProvinceCount = 2, Ships = 3, FleetPower = 1200 });
        var places = new List<CampaignPlace>();
        var stations = new List<FleetStation>();
        int index = 0;
        foreach (var nation in sim.Nations)
        {
            string home = $"home-{nation.Id}";
            places.Add(new CampaignPlace(home, $"{nation.DisplayName} port", CampaignPlaceKind.Port, index++ * 3, 50, nation.Id));
            stations.Add(new FleetStation(nation.Id, $"{nation.DisplayName} port")
            {
                HomePortId = home, PatrolAreaId = "sea", LocationId = home,
            });
        }
        places.Add(new CampaignPlace("home-m1", "Minor One port", CampaignPlaceKind.Port, 10, 50, "m1"));
        places.Add(new CampaignPlace("home-m2", "Minor Two port", CampaignPlaceKind.Port, 13, 50, "m2"));
        places.Add(new CampaignPlace("sea", "Sea", CampaignPlaceKind.SeaArea, 20, 55));
        var passages = sim.Nations.Select(n => new SeaPassage($"home-{n.Id}", "sea", 1))
            .Append(new SeaPassage("home-m1", "sea", 1)).Append(new SeaPassage("home-m2", "sea", 1)).ToArray();
        sim.ConfigureFleetTheatre(new CampaignMap(places, passages), stations);
        sim.NextTurn();
        var warMinor = sim.MinorNations.FirstOrDefault(m => m.WarTargetId is { Length: > 0 });
        Assert(warMinor is not null && sim.IsMinorAtWarWith(warMinor.Id, warMinor.WarTargetId!),
            "a minor chooses a rival, raises tension and declares its own war");
        // Put both minor squadrons at sea at war with each other; they fight an abstract surface action.
        sim.MinorNations[0] = sim.MinorNations[0] with
        {
            RivalId = "m2", Tension = 100f, WarTargetId = "m2", WarStartTurn = sim.CurrentTurn,
        };
        sim.MinorNations[1] = sim.MinorNations[1] with
        {
            RivalId = "m1", Tension = 100f, WarTargetId = "m1", WarStartTurn = sim.CurrentTurn,
        };
        sim.EnsureTaskForces();
        foreach (string id in new[] { "m1", "m2" })
        {
            var force = sim.TaskForces.First(t => t.NationId == id);
            force.LocationId = "sea";
            force.PatrolAreaId = "sea";
            force.Route.Clear();
            force.InTransit = false;
            Assert(sim.TaskForcePower(force) > 0f && sim.TaskForceTonnage(force) > 0f,
                "minor task forces expose power and tonnage");
        }
        sim.NextTurn();
        var m1 = sim.MinorNationById("m1")!;
        var m2 = sim.MinorNationById("m2")!;
        Assert(m1.BattlesFought + m2.BattlesFought >= 1 && m1.ShipsLost + m2.ShipsLost >= 1,
            "minor squadrons fight task-force battles and lose ships");
        string folder = Directory.CreateTempSubdirectory("openuad-minor-diplo-").FullName;
        string path = Path.Combine(folder, "minor-diplo.openuad");
        OpenUadCampaignSave.Write(path, sim);
        var loaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
        Assert(loaded.MinorNations.SequenceEqual(sim.MinorNations), "minor diplomacy and battle records persist through save/load");

        var peaceSim = Sim(Params(("minor_diplomacy_event_chance", "0"), ("minor_peace_chance", "1"),
            ("minor_war_min_months", "1")));
        peaceSim.MinorNations.Add(new MinorNation("m3", "Minor Three", 5000, true)
        {
            ProvinceCount = 1, Ships = 1, FleetPower = 400, WarTargetId = "a", RivalId = "a", Tension = 100f,
            WarStartTurn = 0,
        });
        peaceSim.NextTurn();
        Assert(peaceSim.MinorNationById("m3")!.WarTargetId is null,
            "a minor at war can make its own peace after the minimum war length");
    }

    private static void MissionRangeDamageMoveAsideRandomPosAndDifficultyLimits()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var mission = new MissionSpec("custom_deploy", "Custom deployment", true, true, "Sink the enemy", "", 60f, 0f, "sink", "b_2",
            2, "", 1900, "b_2(2;1)", 1900, 6000f, 500f,
            "country_player(britain), country_enemy(germany), range(20000;b_2), damage(25;b_2), random_pos, move_aside",
            Array.Empty<string>())
        {
            PlayerHullEntries = new[] { new MissionHullEntry("b_2", 1, 1f) },
            EnemyHullEntries = new[] { new MissionHullEntry("b_2", 2, 1f) },
        };
        var setup = MissionBuilder.Build(data, catalog, mission, seed: 42UL);
        Assert(setup is not null && setup.PlayerFleet.Count > 0 && setup.EnemyFleet.Count >= 2,
            "custom deployment mission builds both fleets");
        Assert(setup!.RandomEnemyPosition && setup.EnemyMovesAside &&
            setup.RandomEnemyBearingDegrees is > 0f and < 360f, "random_pos and move_aside parse into the mission setup");
        Assert(setup.EnemyPlacements.Count == setup.EnemyFleet.Count &&
            setup.EnemyPlacements.All(p => p.RangeMeters == 20000f && p.DamagePercent == 25f),
            "range and damage apply to every matching enemy hull");
        var rules = FleetBattleTests.Rules();
        var engagement = BattleResolver.Start(rules, setup.PlayerFleet, setup.EnemyFleet, setup.DistanceMeters, 42UL);
        MissionBuilder.ApplyDeployment(engagement, setup);
        var sim = engagement.Simulation;
        var players = sim.Ships.Where(s => s.Spec.Side == 0).ToArray();
        var enemies = sim.Ships.Where(s => s.Spec.Side == 1).ToArray();
        float px = players.Average(s => s.X), pz = players.Average(s => s.Z);
        Assert(enemies.Length >= 2, "enemy ships exist in the tactical simulation");
        foreach (var enemy in enemies)
        {
            float dx = enemy.X - px, dz = enemy.Z - pz;
            float distance = MathF.Sqrt(dx * dx + dz * dz);
            Assert(MathF.Abs(distance - 20000f) < 5f, $"range override places enemy at 20 km, got {distance:F0}");
            Assert(MathF.Abs(enemy.Sections.Sum(s => s.Damage) / enemy.TotalHp - 0.25f) < 0.001f,
                "damage override applies 25 percent structural damage");
            float bearing = MathF.Atan2(px - enemy.X, pz - enemy.Z) * 180f / MathF.PI;
            float delta = ((enemy.Heading - bearing) % 360f + 360f) % 360f;
            float off = MathF.Min(delta, 360f - delta);
            Assert(MathF.Abs(off - 90f) < 1f && enemy.ManualHelm, "move_aside steams the enemy 90 degrees off the player bearing");
        }

        var realLimited = P1Catalogs.Missions(data).FirstOrDefault(m => m.Id == "test_2_ships_bb");
        Assert(realLimited is not null && MathF.Abs(realLimited.EasyCaliberInches - 10f) < 0.01f &&
            MathF.Abs(realLimited.EasyArmorMm - 100f) < 0.01f && MathF.Abs(realLimited.EasySpeedKnots - 15f) < 0.01f &&
            MathF.Abs(realLimited.EasyMoney - 1_000_000f) < 0.01f,
            "real missions table easy/normal difficulty limits and money bonus parse");

        var limited = new MissionSpec("limited", "Limited enemy", true, true, "Sink the enemy", "", 60f, 0f, "sink", "b_2",
            1, "", 1900, "b_2", 1900, 4000f, 500f, "country_player(britain), country_enemy(germany)", Array.Empty<string>())
        {
            PlayerHullEntries = new[] { new MissionHullEntry("b_2", 1, 1f) },
            EnemyHullEntries = new[] { new MissionHullEntry("b_2", 1, 1f) },
            MoneyLimit = 2_000_000f, EasyCaliberInches = 1f, EasyArmorMm = 10f, EasySpeedKnots = 5f, EasyMoney = 123_456f,
        };
        Assert(MathF.Abs(MissionBuilder.EffectiveMoneyLimit(limited, CampaignDifficulty.Easy) -
                (limited.MoneyLimit + limited.EasyMoney)) < 0.01f &&
            MathF.Abs(MissionBuilder.EffectiveMoneyLimit(limited, CampaignDifficulty.Hard) - limited.MoneyLimit) < 0.01f,
            "easy/normal difficulty adds easyMoney to the shipbuilding limit while hard keeps the base limit");
        var easy = MissionBuilder.Build(data, catalog, limited, seed: 42UL, difficulty: CampaignDifficulty.Easy);
        Assert(easy is not null && easy.EnemyFleet.Count > 0, "easy difficulty mission builds its enemy fleet");
        Assert(easy!.EnemyFleet.All(s => s.Spec.Guns.All(g => g.Gun.CaliberInch <= 1f + 1e-4f)) &&
            easy.EnemyFleet.All(s => s.Spec.Armor.BeltInches <= 10f / 25.4f + 0.05f) &&
            easy.EnemyFleet.All(s => s.Spec.MaxSpeedKnots <= 5f + 1e-4f),
            "easy/normal limits clamp enemy caliber, belt armor and speed");

        float hullCost = MissionBuilder.PlayerShipOptions(data, catalog, limited, "britain", 1900, 0, 42UL).First().Cost;
        var boundary = limited with { MoneyLimit = hullCost - 100f, EasyMoney = 500f };
        var choice = new[] { new MissionShipChoice("b_2") };
        bool hardOk = MissionBuilder.ValidatePlayerSelection(data, catalog, boundary, choice, out double hardCost, out string? hardProblem,
            "britain", 1900, 0, 42UL, CampaignDifficulty.Hard);
        bool normalOk = MissionBuilder.ValidatePlayerSelection(data, catalog, boundary, choice, out double normalCost, out string? normalProblem,
            "britain", 1900, 0, 42UL, CampaignDifficulty.Normal);
        bool easyOk = MissionBuilder.ValidatePlayerSelection(data, catalog, boundary, choice, out double easyCost, out string? easyProblem,
            "britain", 1900, 0, 42UL, CampaignDifficulty.Easy);
        Assert(!hardOk && normalOk && easyOk,
            $"easy/normal money bonus is accepted by pre-battle validation (cost {hullCost:F0}/{hardCost:F0}/{normalCost:F0}/{easyCost:F0}; hard={hardProblem}; normal={normalProblem}; easy={easyProblem})");
    }

    private static void BlockadeAllianceBlocs()
    {
        var p = Params(("blockade_income_modifier", "0.5"), ("blockader_prestige_per_turn", "-3"));
        var sim = new CampaignSimulation(1900, CampaignDifficulty.Normal, p, new OpenUadRuleset(FleetPositionBlockades: true))
        {
            BattleRules = FleetBattleTests.Rules(), BattleRangeMeters = 3000f,
        };
        var a = new NationState("a", "A", true, 1000, 1000);
        var b = new NationState("b", "B", false, 1000, 1000);
        var c = new NationState("c", "C", false, 1000, 1000);
        var e = new NationState("e", "E", false, 1000, 1000);
        sim.Nations.AddRange(new[] { a, b, c, e });
        sim.Relations.Add(new DiplomaticRelation("a", "b") { IsAlliance = true, Tension = 60f });
        sim.Relations.Add(new DiplomaticRelation("b", "c") { IsAlliance = true, Tension = 60f });
        sim.Relations.Add(new DiplomaticRelation("a", "e") { AtWar = true, Tension = -100f });
        sim.Relations.Add(new DiplomaticRelation("b", "e") { AtWar = true, Tension = -100f });
        b.Fleet.Add(Ship("B fleet"));
        var places = new List<CampaignPlace>();
        var stations = new List<FleetStation>();
        foreach (var nation in sim.Nations)
        {
            string home = $"home-{nation.Id}";
            places.Add(new CampaignPlace(home, $"{nation.DisplayName} port", CampaignPlaceKind.Port, places.Count * 3, 50, nation.Id));
        }
        places.Add(new CampaignPlace("sea", "Bloc sea", CampaignPlaceKind.SeaArea, 20, 55));
        var passages = sim.Nations.Select(n => new SeaPassage($"home-{n.Id}", "sea", 1)).ToArray();
        foreach (var nation in sim.Nations)
        {
            string home = $"home-{nation.Id}";
            bool atSea = nation.Id == b.Id;
            stations.Add(new FleetStation(nation.Id, $"{nation.DisplayName} port")
            {
                HomePortId = home, PatrolAreaId = "sea", LocationId = atSea ? "sea" : home,
                Position = atSea ? FleetPosition.PatrolArea : FleetPosition.HomePort,
            });
        }
        sim.ConfigureFleetTheatre(new CampaignMap(places, passages), stations);
        Assert(sim.AllianceBloc("a").OrderBy(id => id).SequenceEqual(new[] { "a", "b", "c" }),
            "alliance bloc resolves transitive allies");
        sim.NextTurn();
        var relation = sim.Relations.Single(r => r.NationA == "a" && r.NationB == "e");
        var state = sim.Blockades.FirstOrDefault(x => x.BlockaderId == "a" && x.BlockedId == "e");
        Assert(relation.ABlockadesB && state is { Active: true }, "allied bloc fleet enables a coalition blockade");
        Assert(state!.BlockaderAllies.OrderBy(id => id).SequenceEqual(new[] { "b", "c" }) &&
            state.BlockaderPower > 0f, "blockade records the full transitively allied bloc and power");
    }

    private static void PolygonAndTacticalMinefields()
    {
        var p = Params(("minefield_hit_spenting", "100"), ("minefield_tactical_hit_modifier", "1"),
            ("minefield_dmg_factor_ships", "0.5"), ("minefield_tactical_damage_factor", "1"),
            ("minefield_tactical_flood_chance", "1"));
        var sim = Sim(p);
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        var map = new CampaignMap(new[]
        {
            new CampaignPlace("homeA", "A port", CampaignPlaceKind.Port, 0, 50, player.Id),
            new CampaignPlace("homeB", "B port", CampaignPlaceKind.Port, 10, 50, rival.Id),
            new CampaignPlace("sea", "Sea", CampaignPlaceKind.SeaArea, 5, 50),
            new CampaignPlace("near", "Near sea", CampaignPlaceKind.SeaArea, 1, 50),
            new CampaignPlace("outside", "Outside sea", CampaignPlaceKind.SeaArea, 20, 50),
        }, new[]
        {
            new SeaPassage("homeA", "sea", 1), new SeaPassage("homeB", "sea", 1),
        });
        sim.ConfigureFleetTheatre(map, new[]
        {
            new FleetStation(player.Id, "A port") { HomePortId = "homeA", PatrolAreaId = "sea", LocationId = "sea", Position = FleetPosition.PatrolArea },
            new FleetStation(rival.Id, "B port") { HomePortId = "homeB", PatrolAreaId = "sea", LocationId = "sea", Position = FleetPosition.PatrolArea },
        });
        var polygon = new[]
        {
            new ChartCoordinate(4.5, 49.5), new ChartCoordinate(5.5, 49.5),
            new ChartCoordinate(5.5, 50.5), new ChartCoordinate(4.5, 50.5),
        };
        var field = sim.AddMinefieldPolygon(rival.Id, "sea", polygon, 9000f);
        Assert(field is not null && field.Polygon.Count == 4 && field.Strength > 0f, "polygon minefield is stored with its boundary");
        Assert(sim.HostileMinefieldsAt(player, "sea").Count == 1 && sim.HostileMinefieldsAt(player, "outside").Count == 0,
            "polygon minefield affects places inside its boundary only");
        Assert(sim.HostileMinefieldsOnRoute(player, "homeA", "sea").Count == 1, "a route leg entering a polygon minefield is detected");
        var circle = new MinefieldState
        {
            OwnerId = rival.Id, LocationId = "near", RadiusKm = 60f, Strength = 1000f, Active = true,
        };
        sim.Minefields.Add(circle);
        Assert(sim.HostileMinefieldsOnRoute(player, "homeA", "homeB").Any(f => ReferenceEquals(f, circle)),
            "a circular minefield intersecting a route leg off its midpoint is detected");
        Assert(!sim.HostileMinefieldsAt(player, "homeA").Any(f => ReferenceEquals(f, circle)) &&
            !sim.HostileMinefieldsAt(player, "homeB").Any(f => ReferenceEquals(f, circle)),
            "the circular route intersection does not require a field at either endpoint");
        sim.Minefields.Remove(circle);
        for (int i = 0; i < 4; i++) player.Fleet.Add(Ship($"Player {i + 1}"));
        rival.Fleet.Add(Ship("Rival 1"));
        var engagement = sim.BeginFleetBattle(player, rival, sim.BattleRules!, 6000f, 123UL);
        Assert(engagement is not null && engagement.Simulation.Ships.Where(s => s.Spec.Side == 0).Any(s => s.StructureRatio < 1f),
            "tactical battle applies pre-battle mine damage to ships entering a mined sea area");
        Assert(engagement!.Simulation.Ships.Where(s => s.Spec.Side == 0).Any(s => s.Sections.Any(sec => sec.Flooding)),
            "tactical mine strikes can flood underwater sections before the fight starts");
    }

    private static void BendAwareMinefieldRouteChecks()
    {
        var p = Params(("sub_zone_radius_min", "10"));
        var sim = Sim(p);
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        var map = new CampaignMap(new[]
        {
            new CampaignPlace("homeA", "A port", CampaignPlaceKind.Port, 0, 0, player.Id),
            new CampaignPlace("homeB", "B port", CampaignPlaceKind.Port, 10, 0, rival.Id),
            new CampaignPlace("bend", "Bend sea", CampaignPlaceKind.SeaArea, 5, 5),
        }, new[]
        {
            new SeaPassage("homeA", "homeB", 2, new ChartCoordinate(5, 5)),
            new SeaPassage("homeA", "bend", 1),
            new SeaPassage("homeB", "bend", 1),
        });
        sim.ConfigureFleetTheatre(map, new[]
        {
            new FleetStation(player.Id, "A port") { HomePortId = "homeA", PatrolAreaId = "bend", LocationId = "homeA", Position = FleetPosition.HomePort },
            new FleetStation(rival.Id, "B port") { HomePortId = "homeB", PatrolAreaId = "bend", LocationId = "homeB", Position = FleetPosition.HomePort },
        });
        var circle = new MinefieldState
        {
            OwnerId = rival.Id, LocationId = "bend", RadiusKm = 80f, Strength = 1000f, Active = true,
        };
        sim.Minefields.Add(circle);
        string label = $"bend-aware route checks (forward={sim.HostileMinefieldsOnRoute(player, "homeA", "homeB").Count}, " +
            $"reverse={sim.HostileMinefieldsOnRoute(player, "homeB", "homeA").Count})";
        Assert(sim.HostileMinefieldsOnRoute(player, "homeA", "homeB").Any(f => ReferenceEquals(f, circle)),
            "a circular field on a passage bend is detected even when the direct chord misses it " + label);
        Assert(sim.HostileMinefieldsOnRoute(player, "homeB", "homeA").Any(f => ReferenceEquals(f, circle)),
            "the reverse leg follows the same passage bend " + label);
        var polygon = new[]
        {
            new ChartCoordinate(4.95, 4.95), new ChartCoordinate(5.05, 4.95),
            new ChartCoordinate(5.05, 5.05), new ChartCoordinate(4.95, 5.05),
        };
        sim.Minefields.Remove(circle);
        var polygonField = sim.AddMinefieldPolygon(rival.Id, "bend", polygon, 1000f);
        Assert(polygonField is not null &&
            sim.HostileMinefieldsOnRoute(player, "homeA", "homeB").Any(f => ReferenceEquals(f, polygonField)),
            "a polygon field on a passage bend is detected through bent sub-segments");
    }

    private static void PreparationYearsControlStartingFleets()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var none = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 500);
        int orderedNone = none.GenerateStartingFleets(data, catalog, skipHuman: true, preparationYears: 0, maxShipsPerNation: 6);
        Assert(orderedNone == 0 && none.Nations.Where(n => !n.IsHuman).All(n => n.Fleet.Count == 0 && n.Shipyard.Count == 0),
            "zero preparation years leaves AI nations without starting ships");
        var shortPrep = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 500);
        int orderedShort = shortPrep.GenerateStartingFleets(data, catalog, skipHuman: true, preparationYears: 2, maxShipsPerNation: 6);
        var longPrep = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 500);
        int orderedLong = longPrep.GenerateStartingFleets(data, catalog, skipHuman: true, preparationYears: 5, maxShipsPerNation: 6);
        Assert(orderedShort > 0 && orderedLong >= orderedShort, "longer preparation periods generate at least as many AI ships");
        Assert(longPrep.Nations.Where(n => !n.IsHuman && n.IsMajorPower).Any(n => n.Fleet.Count > 0),
            "preparation years populate AI starting fleets");
    }

    private static void RefitFlawRepairAndRandomConvoyEvents()
    {
        var p = Params(("refit_cost_fraction", "0.1"), ("refit_flaws_repair_base", "1"),
            ("tr_loss_event_chance", "100"), ("base_tr_loss", "1"), ("unrestricted_tr_losses_min", "2"),
            ("tr_loss_development", "100000"), ("tr_loss_factor", "1"), ("tr_loss_income_modifier", "1e-7"),
            ("tr_loss_gdp_modifier", "2e-7"), ("avoid_per_tr_vp", "25"), ("trLossesDissipateStep", "0.05"));
        var sim = Sim(p);
        var player = sim.Nations[0];
        var source = Ship("Flawed refit") with { ConstructionFlaw = "overweight", Condition = 1f };
        player.Fleet.Add(source);
        var target = Ship("New target") with
        {
            Spec = Ship("New target").Spec with { MaxSpeedKnots = 30f },
            Blueprint = Ship("New target").Blueprint! with { DesignSpeedKnots = 30f },
        };
        Assert(sim.BeginRefit(player, source, target, out float refitCost, out string? refitProblem),
            $"refit starts for flaw repair: {refitProblem}");
        for (int i = 0; i < 40 && player.Fleet[0].Refitting; i++) sim.NextTurn();
        Assert(!player.Fleet[0].Refitting && player.Fleet[0].ConstructionFlaw is null,
            "completed refit can repair a construction flaw");
        Assert(player.Fleet[0].Spec.MaxSpeedKnots == 30f, "refit still applies the target design");

        var sim2 = Sim(p);
        var p2 = sim2.Nations[0];
        var r2 = sim2.Nations[1];
        p2.StateBudget = 100_000_000;
        r2.StateBudget = 100_000_000;
        sim2.Relations[0].AtWar = true;
        sim2.Relations[0].Tension = -100f;
        r2.Submarines.Add(new SubmarineState("Raider", "Raider", "sub_tac", (int)SubmarineRole.Unrestricted));
        sim2.NextTurn();
        Assert(p2.ConvoyLossEvents == 1 && p2.ConvoyEventTransportsLost >= 2 && p2.TransportsLost >= 2 &&
            p2.LastConvoyLossTurn == 1 && p2.TransportCapacity < 100f && p2.TransportIncomeLoss > 0f,
            "random convoy loss event degrades capacity, books losses and counts transports");
        string folder = Directory.CreateTempSubdirectory("openuad-convoy-events-").FullName;
        string path = Path.Combine(folder, "events.openuad");
        OpenUadCampaignSave.Write(path, sim2);
        var loaded = OpenUadCampaignSave.Read(path, sim2.Params, sim2.BattleRules);
        var loadedPlayer = loaded.Nations[0];
        Assert(loadedPlayer.ConvoyLossEvents == p2.ConvoyLossEvents &&
            loadedPlayer.ConvoyEventTransportsLost == p2.ConvoyEventTransportsLost &&
            loadedPlayer.LastConvoyLossTurn == p2.LastConvoyLossTurn && loadedPlayer.TransportsLost == p2.TransportsLost,
            "convoy loss event counters survive save/load");
    }

    private static void MissionTechMappingThresholdsAndCustomFlags()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var tech = MissionBuilder.ResolveChoiceTechnologies(data,
            "tech(gun_small;7), tech(gun_medium;3), tech(gun_large;6), tech(projectile_explosive;2)");
        Assert(tech.Count > 0 && tech.Any(id => id.StartsWith("gun_sec_", StringComparison.Ordinal)) &&
            tech.Any(id => id.StartsWith("gun_main_", StringComparison.Ordinal)) &&
            tech.Any(id => id.StartsWith("projectile_explosive_", StringComparison.Ordinal)),
            "real mission tech types resolve directly to their technology rows");
        var techTable = data.GetTable("technologies")!;
        int RowYear(string id) => int.TryParse(techTable.Rows[id].GetValueOrDefault("year", "").Trim(),
            System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int y) ? y : 0;
        var futureTech = MissionBuilder.ResolveChoiceTechnologies(data,
            "tech(gun_small;7), tech(gun_medium;3), tech(gun_large;6), tech(projectile_explosive;2)", 1890);
        Assert(futureTech.Count == 15 && futureTech.All(id => RowYear(id) > 1890) &&
            futureTech.Any(id => id.StartsWith("gun_sec_", StringComparison.Ordinal)) &&
            futureTech.Any(id => id.StartsWith("gun_main_", StringComparison.Ordinal)) &&
            futureTech.Any(id => id.StartsWith("projectile_explosive_", StringComparison.Ordinal)),
            $"year-aware tech choices take future rows above the mission year and deduplicate shared groups (count={futureTech.Count})");
        var earlyTech = MissionBuilder.ResolveChoiceTechnologies(data, "tech(engine_engine;2)", 1900);
        Assert(earlyTech.Count == 2 && earlyTech.All(id => RowYear(id) > 1900) &&
            earlyTech.SequenceEqual(new[] { "engine_engine_4", "engine_engine_5" }),
            $"future technology rows are ordered by year/table order ({string.Join(",", earlyTech)})");
        var unfilteredTech = MissionBuilder.ResolveChoiceTechnologies(data, "tech(engine_engine;2)");
        Assert(unfilteredTech.Count == 2 && unfilteredTech.Contains("engine_engine_1") && unfilteredTech.Contains("engine_engine_2"),
            "yearless tech resolution still orders rows by year and takes the requested count");
        var choiceMission = new MissionSpec("tech_choice", "Tech choice", true, true, "Sink the enemy", "", 60f, 0f, "sink", "b_2",
            2, "", 1900, "b_2", 1900, 4000f, 500f, "",
            new[] { "tech(engine_engine;2)", "money(+1000)" })
        {
            PlayerHullEntries = new[] { new MissionHullEntry("b_2", 1, 1f) },
            EnemyHullEntries = new[] { new MissionHullEntry("b_2", 1, 1f) },
        };
        var choiceSetup = MissionBuilder.Build(data, catalog, choiceMission, 0, seed: 78UL);
        Assert(choiceSetup is not null && choiceSetup.ChoiceTechnologies.Count == 2 &&
            choiceSetup.ChoiceTechnologies.All(id => RowYear(id) > 1900),
            "mission build passes the mission year into tech-choice resolution");
        var close = MissionBuilder.MissionObjectives("close(2500)");
        Assert(close is { Count: 1 } && close[0].Kind == BattleObjectiveKind.Close && close[0].ThresholdMeters == 2500f,
            "data-driven close objective parses its distance threshold");
        var defaultClose = MissionBuilder.MissionObjectives("close");
        Assert(defaultClose is { Count: 1 } && defaultClose[0].Kind == BattleObjectiveKind.Close &&
            defaultClose[0].ThresholdMeters is null, "plain close keeps the default 1500 m threshold");
        var mission = new MissionSpec("flags", "Flags", true, true, "Sink the enemy", "", 60f, 0f, "sink", "b_2",
            2, "", 1900, "b_2", 1900, 4000f, 500f,
            "country_player(britain), country_enemy(germany), dont_shoot(enemy), dont_shoot_guns(player), dont_shoot_torpedoes(both)",
            Array.Empty<string>())
        {
            PlayerHullEntries = new[] { new MissionHullEntry("b_2", 1, 1f) },
            EnemyHullEntries = new[] { new MissionHullEntry("b_2", 1, 1f) },
        };
        var setup = MissionBuilder.Build(data, catalog, mission, 0, seed: 77UL);
        Assert(setup is not null && setup.DontShoot == "enemy" && setup.DontShootGuns == "player" &&
            setup.DontShootTorpedoes == "both", "mission dont_shoot custom params parse into setup flags");
    }

    private static void MinorTaskForcesAndMultiFrontAi()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var sim = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 654);
        sim.BattleRules = new BattleRules(data.Params, PenetrationTable.FromGameData(data));
        sim.BattleTypes = Array.Empty<CampaignBattleType>();
        sim.AssignPersonalities(data);
        sim.GenerateStartingFleets(data, catalog, skipHuman: false, maxShipsPerNation: 12);
        sim.ConfigureAiShipbuilding(data, catalog, maxShipsPerNation: 12, maxConcurrentBuilds: 2);
        var places = new List<CampaignPlace>();
        var stations = new List<FleetStation>();
        int index = 0;
        foreach (var nation in sim.Nations)
        {
            string home = $"home-{nation.Id}";
            string patrol = nation.Id == "britain" ? "sea2" : nation.Id == "france" ? "sea3" : "sea1";
            places.Add(new CampaignPlace(home, $"{nation.DisplayName} port", CampaignPlaceKind.Port, index++ * 3, 50, nation.Id));
            stations.Add(new FleetStation(nation.Id, $"{nation.DisplayName} port")
            {
                HomePortId = home, PatrolAreaId = patrol, LocationId = home,
            });
        }
        places.Add(new CampaignPlace("sea1", "Sea one", CampaignPlaceKind.SeaArea, 20, 55));
        places.Add(new CampaignPlace("sea2", "Sea two", CampaignPlaceKind.SeaArea, 35, 58));
        places.Add(new CampaignPlace("sea3", "Sea three", CampaignPlaceKind.SeaArea, 50, 61));
        var passages = sim.Nations.Select(n => new SeaPassage($"home-{n.Id}", "sea1", 1))
            .Concat(new[] { new SeaPassage("sea1", "sea2", 1), new SeaPassage("sea2", "sea3", 1) }).ToArray();
        sim.ConfigureFleetTheatre(new CampaignMap(places, passages), stations);
        foreach (var relation in sim.Relations)
        {
            if ((relation.NationA == "germany" && relation.NationB is "britain" or "france") ||
                (relation.NationB == "germany" && relation.NationA is "britain" or "france"))
            {
                relation.AtWar = true; relation.Tension = -100f;
            }
        }
        // A minor ally with ships joins the map and follows its major's war direction.
        sim.MinorNations.Add(new MinorNation("m", "Minorland", 5000, true) { ProvinceCount = 2, Ships = 3 });
        sim.MinorAlliances.Add(new MinorAllianceState("germany", "m", 0, 500));
        sim.NextTurn();
        sim.NextTurn();
        var germanDetachments = sim.TaskForces.Where(t => t.NationId == "germany" && !t.IsMain && t.ShipNames.Count > 0).ToList();
        Assert(germanDetachments.Count >= 2, $"AI forms detachments for multiple fronts: {germanDetachments.Count}");
        Assert(germanDetachments.Select(t => t.PatrolAreaId).Distinct(StringComparer.Ordinal).Count() >= 2,
            "AI detachments target separate enemy fronts");
        Assert(germanDetachments.Any(t => t.PatrolAreaId is "sea2" or "sea3") && germanDetachments.Any(t => t.RoleIndex != 0),
            "AI fronts include the player/other enemy sea area with a war role");
        Assert(sim.TaskForces.Any(t => t.NationId == "m" && t.ShipNames.Count == 3),
            "minor nation gets a map squadron sized from its ships");
        Assert(sim.MinorAlliedInvasionTonnage("germany") > 0f, "minor ally squadron adds invasion landing tonnage");
        var minorForce = sim.TaskForces.First(t => t.NationId == "m");
        Assert(minorForce.PatrolAreaId == "sea2" || minorForce.Route.Count > 0 || minorForce.LocationId == "sea2",
            "allied minor squadron deploys toward its major's enemy sea area");

        // Peace withdraws AI detachments toward home and removes the war role.
        foreach (var relation in sim.Relations)
            if (relation.NationA == "germany" || relation.NationB == "germany") relation.AtWar = false;
        sim.NextTurn();
        sim.NextTurn();
        Assert(germanDetachments.All(f => f.LocationId == f.HomePortId || f.Route.Count == 0 || f.Route[^1] == f.HomePortId),
            "AI detachment withdraws home on peace");
    }

    private static void AiTaskForceDeploymentAndDesignLibrary()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var sim = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 321);
        sim.BattleRules = new BattleRules(data.Params, PenetrationTable.FromGameData(data));
        sim.BattleTypes = Array.Empty<CampaignBattleType>();
        sim.AssignPersonalities(data);
        sim.GenerateStartingFleets(data, catalog, skipHuman: true, maxShipsPerNation: 6);
        sim.ConfigureAiShipbuilding(data, catalog, maxShipsPerNation: 8, maxConcurrentBuilds: 2);
        var places = new List<CampaignPlace>();
        var stations = new List<FleetStation>();
        int index = 0;
        foreach (var nation in sim.Nations)
        {
            string home = $"home-{nation.Id}";
            places.Add(new CampaignPlace(home, $"{nation.DisplayName} port", CampaignPlaceKind.Port, index++ * 4, 50, nation.Id));
            stations.Add(new FleetStation(nation.Id, $"{nation.DisplayName} port")
            {
                HomePortId = home, PatrolAreaId = "sea1", LocationId = home,
            });
        }
        places.Add(new CampaignPlace("sea1", "Sea one", CampaignPlaceKind.SeaArea, 20, 55));
        places.Add(new CampaignPlace("sea2", "Sea two", CampaignPlaceKind.SeaArea, 30, 60));
        var passages = sim.Nations.Select(n => new SeaPassage($"home-{n.Id}", "sea1", 1))
            .Append(new SeaPassage("sea1", "sea2", 1)).ToArray();
        sim.ConfigureFleetTheatre(new CampaignMap(places, passages), stations);
        var war = sim.Relations.FirstOrDefault(r =>
            (r.NationA == "britain" && r.NationB == "germany") || (r.NationA == "germany" && r.NationB == "britain"));
        if (war is not null) { war.AtWar = true; war.Tension = -100f; }
        var germany = sim.Nations.First(n => n.Id == "germany");
        Assert(germany.Designs.Count > 0, "AI orders record reusable design plans");
        sim.NextTurn();
        sim.NextTurn();
        Assert(sim.TaskForces.Any(t => t.NationId == "germany" && !t.IsMain && t.ShipNames.Count > 0),
            "AI forms a detached squadron on the map");
        var detached = sim.TaskForces.First(t => t.NationId == "germany" && !t.IsMain && t.ShipNames.Count > 0);
        Assert(detached.Route.Count > 0 || detached.InTransit || detached.IsAtSea || detached.LocationId == "sea1" || detached.LocationId == "sea2",
            "AI detached squadron receives a map deployment order");
        Assert(germany.Designs.All(d => d.HullPartName.Length > 0 && d.Name.Length > 0), "AI design library entries are complete");
        string folder = Directory.CreateTempSubdirectory("openuad-ai-tf-").FullName;
        string path = Path.Combine(folder, "ai-tf.openuad");
        OpenUadCampaignSave.Write(path, sim);
        var loaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
        Assert(loaded.TaskForces.Any(t => t.NationId == "germany" && !t.IsMain && t.ShipNames.Count > 0) &&
            loaded.Nations.First(n => n.Id == "germany").Designs.Count > 0,
            "AI task forces and design library persist through save/load");
    }

    private static void AiAdmiralsStrategyAndSaveMigration()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var personalities = AiPersonality.FromGameData(data);
        var britainPersonality = personalities["britain_ai"];
        Assert(britainPersonality.AdmiralNamesByDecade.Count >= 2 &&
            britainPersonality.AdmiralNameAt(1900) is { Length: > 0 } &&
            britainPersonality.AdmiralNameAt(1940) is { Length: > 0 }, "personality parses per-decade admiral names");
        Assert(AiPersonality.RandomAdmiral(data, "germany", 42) is { Length: > 0 }, "aiAdmirals table yields a random admiral name");
        var sim = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 123);
        sim.BattleRules = new BattleRules(data.Params, PenetrationTable.FromGameData(data));
        sim.AssignPersonalities(data);
        var germany = sim.Nations.First(n => n.Id == "germany");
        Assert(sim.Nations.First(n => n.IsHuman).AdmiralName == "" && germany.AdmiralName.Length > 0,
            "AI nations get admiral names while the player stays unnamed");
        Assert(germany.Personality is not null && germany.Personality.SeaControlProbability >= 0f &&
            germany.Personality.ProtectProbability >= 0f && germany.Personality.InvadeProbability >= 0f,
            "personality role probabilities parse");
        sim.GenerateStartingFleets(data, catalog, skipHuman: false, maxShipsPerNation: 6);
        sim.ConfigureAiShipbuilding(data, catalog, maxShipsPerNation: 6, maxConcurrentBuilds: 2);
        var relation = sim.Relations.FirstOrDefault(r =>
            (r.NationA == "britain" && r.NationB == "germany") || (r.NationA == "germany" && r.NationB == "britain"));
        if (relation is not null) { relation.AtWar = true; relation.Tension = -100f; }
        bool sawRefit = false;
        for (int turn = 0; turn < 24; turn++)
        {
            var summary = sim.NextTurn();
            if (summary.Reports.Any(r => r.Contains("refitting", StringComparison.OrdinalIgnoreCase))) sawRefit = true;
        }
        Assert(sim.Nations.Where(n => !n.IsHuman && n.IsMajorPower).Any(n => n.Fleet.Any(s => s.Role != 0)),
            "AI assigns personality-driven fleet roles during war");
        Assert(sawRefit, "AI personalities refit ships during monthly progression");
        Assert(germany.AdmiralName.Length > 0, "AI admiral name remains populated across turns");

        // Save round-trip preserves admiral names/roles, and an older version-1 JSON snapshot converts to current.
        string folder = Directory.CreateTempSubdirectory("openuad-ai-strategy-").FullName;
        string path = Path.Combine(folder, "strategy.openuad");
        OpenUadCampaignSave.Write(path, sim);
        var loaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
        Assert(loaded.Nations.First(n => n.Id == "germany").AdmiralName == germany.AdmiralName,
            "AI admiral names survive save/load");
        Assert(loaded.Nations.Where(n => !n.IsHuman).SelectMany(n => n.Fleet).Any(s => s.Role != 0),
            "AI ship roles survive save/load");
        string legacy = Path.Combine(folder, "legacy.openuad");
        string json = File.ReadAllText(path);
        int versionAt = json.IndexOf("\"version\":", StringComparison.Ordinal);
        Assert(versionAt >= 0, "save JSON contains a version field");
        int valueStart = json.IndexOf(':', versionAt) + 1;
        int valueEnd = valueStart;
        while (valueEnd < json.Length && (char.IsWhiteSpace(json[valueEnd]) || char.IsDigit(json[valueEnd]))) valueEnd++;
        json = json[..valueStart] + " 1" + json[valueEnd..];
        File.WriteAllText(legacy, json);
        Assert(OpenUadCampaignSave.ReadVersion(legacy) == 1, "legacy save reports version 1");
        Assert(OpenUadCampaignSave.Read(legacy, sim.Params, sim.BattleRules).CurrentTurn == sim.CurrentTurn,
            "legacy version-1 snapshot still loads");
        string migrated = Path.Combine(folder, "migrated.openuad");
        OpenUadCampaignSave.ResaveCurrent(legacy, migrated, sim.Params, sim.BattleRules);
        Assert(OpenUadCampaignSave.ReadVersion(migrated) == OpenUadCampaignSave.SaveVersion,
            "legacy save converts to the current version");
        Assert(OpenUadCampaignSave.Read(migrated, sim.Params, sim.BattleRules).Nations.Count == sim.Nations.Count,
            "converted save loads with the same nations");
    }

    private static void DesignPersistenceAndObsolete()
    {
        var designA = Ship("Design A").Blueprint! with { Name = "Design A" };
        var designB = Ship("Design B").Blueprint! with { Name = "Design B" };
        string folder = Directory.CreateTempSubdirectory("openuad-designs-").FullName;
        string library = Path.Combine(folder, "saved-designs.json");
        Assert(DesignPoolStore.Save(library, new[] { designA, designB }, out string? saveError) &&
            DesignPoolStore.Load(library).Count == 2, $"local design library saves: {saveError}");
        Assert(DesignPoolStore.Remove(library, "Design A", out _) && DesignPoolStore.Load(library).Single().Name == "Design B",
            "local design library removes a named design");
        Assert(DesignPoolStore.Share(library, designA, out string? shareError) && DesignPoolStore.Load(library).Count == 2,
            $"shared design adds to the library: {shareError}");

        var sim = Sim();
        var player = sim.Nations[0];
        Assert(sim.SavePlayerDesign(player, designA) && sim.SavePlayerDesign(player, designB), "saved designs persist in campaign");
        Assert(sim.SetDesignObsolete(player, "Design B", true) && sim.IsDesignObsolete(player, "Design B"),
            "design can be marked obsolete");
        var fleetShip = Ship("Fleet B") with { Blueprint = designB };
        player.Fleet.Add(fleetShip);
        Assert(DesignLibrary.Designs(player).Any(d => d.Design.Name == "Design B" && d.Obsolete),
            "design library reports obsolete designs");
        var order = Ship("Order A") with { Blueprint = designA, Condition = 1f };
        Assert(sim.TryOrderShip(player, order, 1_000_000f), "active design can be ordered");
        var orderB = Ship("Order B") with { Blueprint = designB, Condition = 1f };
        Assert(!sim.TryOrderShip(player, orderB, 1_000_000f), "obsolete design cannot be ordered");
        Assert(sim.SetDesignObsolete(player, "Design B", false) && sim.TryOrderShip(player, orderB, 1_000_000f),
            "restored design can be ordered again");
        Assert(sim.SetDesignObsolete(player, "Design B", true), "mark obsolete before save");
        string path = Path.Combine(folder, "designs.openuad");
        OpenUadCampaignSave.Write(path, sim);
        var loaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
        var loadedPlayer = loaded.Nations[0];
        Assert(loadedPlayer.ObsoleteDesigns.Contains("Design B") && loadedPlayer.Designs.Count == 2,
            "obsolete designs and design list survive save/load");
    }

    private static void MinorNationProgression()
    {
        var p = Params(("minor_nation_income_growth", "0.01"), ("minor_nation_research_rate", "1.0"),
            ("minor_nation_fleet_build_months", "1"), ("minor_nation_max_ships", "4"));
        var sim = Sim(p);
        var player = sim.Nations[0];
        sim.MinorNations.Add(new MinorNation("m", "Minorland", 5000, true) { ProvinceCount = 2 });
        sim.MinorAlliances.Add(new MinorAllianceState(player.Id, "m", 0, 500));
        player.StateBudget += 500;
        sim.NextTurn();
        var minor = sim.MinorNations.Single();
        Assert(minor.ProvinceIncome > 5000 && minor.ResearchLevel >= 1 && minor.Ships >= 1 &&
            minor.FleetPower > 0f && minor.LastProgressTurn == 1, "minor progresses income, research and fleet monthly");
        Assert(Math.Abs(sim.MinorAllianceFleetPower(player.Id) - minor.FleetPower) < 0.001f,
            "allied minor fleet power contributes to its major");
        string folder = Directory.CreateTempSubdirectory("openuad-minor-sim-").FullName;
        string path = Path.Combine(folder, "minor-sim.openuad");
        OpenUadCampaignSave.Write(path, sim);
        var loaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
        Assert(loaded.MinorNations.Single() == minor, "minor progression state persists through save/load");
        loaded.MinorNations[0] = loaded.MinorNations[0] with { ProvinceCount = 0 };
        loaded.NextTurn();
        Assert(loaded.MinorNations.Single().IsDissolved && loaded.MinorAlliances.Count == 0 &&
            loaded.MinorNations.Single().Ships == 0, "a landless minor dissolves and its alliance is removed");
        Assert(!loaded.TryDissolveMinorNation("m"), "an already dissolved minor cannot dissolve twice");
    }

    private static void ConvoyTransportEconomics()
    {
        var p = Params(("tr_loss_factor", "1"), ("tr_loss_income_modifier", "1e-7"), ("tr_loss_gdp_modifier", "2e-7"),
            ("avoid_per_tr_vp", "25"), ("trLossesDissipateStep", "0.05"));
        var sim = Sim(p);
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        player.StateBudget = 100_000_000;
        rival.StateBudget = 100_000_000;
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        sim.ConfigureFleetTheatre("Test sea", new[] { new FleetStation(player.Id, "A port"), new FleetStation(rival.Id, "B port") });
        var before = EconomyEngine.ComputeMonthlyBreakdown(player, sim.Params);
        var report = sim.ApplyTransportShipLoss(player, rival, 15_000f);
        Assert(player.TransportsLost == 1 && player.TransportCapacity < 100f && player.TransportCapacity > 0f &&
            Math.Abs(report.CapacityLost - (100f - player.TransportCapacity)) < 0.01f, "convoy loss lowers transport capacity");
        Assert(player.TransportIncomeLoss > 0f && player.TransportGdpLoss > player.TransportIncomeLoss &&
            Math.Abs(report.IncomePenalty - player.TransportIncomeLoss) < 1e-9f, "convoy loss accumulates income and GDP penalties");
        Assert(sim.Relations[0].VictoryPointsB >= 25f && report.EnemyWarScore >= 25f, "convoy loss awards the enemy war score");
        var after = EconomyEngine.ComputeMonthlyBreakdown(player, sim.Params);
        Assert(after.MonthlyBudget < before.MonthlyBudget && after.NetMonthlyIncome < before.NetMonthlyIncome,
            "convoy loss reduces income and monthly balance");
        Assert(after.TransportExpense > before.TransportExpense, "convoy loss adds transport-loss expense");
        // Save round-trips the new transport-loss state in version 11.
        string folder = Directory.CreateTempSubdirectory("openuad-convoy-").FullName;
        string path = Path.Combine(folder, "convoy.openuad");
        OpenUadCampaignSave.Write(path, sim);
        var loaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
        var loadedPlayer = loaded.Nations[0];
        Assert(loadedPlayer.TransportCapacity < 100f && loadedPlayer.TransportIncomeLoss > 0f &&
            loadedPlayer.TransportsLost == 1, "transport losses persist through save/load");
        // Losses dissipate each month and damaged capacity recovers toward full.
        float capacityBefore = loadedPlayer.TransportCapacity;
        loaded.NextTurn();
        Assert(loadedPlayer.TransportIncomeLoss == 0f && loadedPlayer.TransportGdpLoss == 0f &&
            loadedPlayer.TransportCapacity > capacityBefore, "convoy penalties dissipate and capacity recovers monthly");

        // Imported campaigns synchronise the saved economy fields with the loss.
        var imported = new NationState("imp", "Imported", false, 1000, 100_000_000) { IsMajorPower = false };
        imported.ImportedEconomy = new SavedEconomyInputs(0, 0, 0f, 0f, 0f, 1f, 0f, 0f, false);
        imported.TransportCapacity = 100f;
        var sim2 = Sim(p);
        sim2.Nations.Add(imported);
        var impReport = sim2.ApplyTransportShipLoss(imported, null, 15_000f);
        Assert(impReport.CapacityLost > 0f && imported.ImportedEconomy is { TransportCapacityRatio: < 1f } &&
            imported.ImportedEconomy.TransportIncomeLoss > 0f, "imported economy carries convoy losses");
    }

    private static void ImportedFleetOps()
    {
        var sim = Sim();
        var player = sim.Nations[0];
        sim.ImportedSeaAreas = new[] { new SavedSeaArea("sea", new CampaignWorldPoint(1, 2, 3), new[] { "prov" }) };
        sim.ImportedPorts = new[]
        {
            new SavedPort("port1", "prov", 0, 0, 0, 1, false, 0) { EffectiveCapacity = 5_000, SeaAreaId = "sea" },
            new SavedPort("port2", "prov", 0, 0, 0, 1, false, 0) { EffectiveCapacity = 100_000, SeaAreaId = "sea" },
        };
        FleetShip Vessel(string name, string id) => Ship(name, 10_000f) with
        {
            ImportedState = new SavedVesselState(SavedVesselStatus.AtSea, "tf1", "sea", null, null, null, null) { VesselId = id },
        };
        player.Fleet.Add(Vessel("Ship one", "v1"));
        player.Fleet.Add(Vessel("Ship two", "v2"));
        sim.ImportedTaskForces = new[]
        {
            new SavedTaskForce("tf1", player.Id, new[] { "v1", "v2" }, "sea", null, "port1", 0,
                new CampaignWorldPoint(1, 2, 3), Array.Empty<CampaignWorldPoint>(), Array.Empty<CampaignWorldPoint>()),
        };
        Assert(sim.TrySetImportedTaskForceRole("tf1", 3, out string? roleProblem), $"set imported role: {roleProblem}");
        Assert(player.Fleet.All(s => s.ImportedState?.Role == 3), "imported task-force role reaches its ships");
        Assert(sim.TrySetImportedTaskForceRepairPriority("tf1", 2, out _) &&
            sim.ImportedTaskForces.Single(f => f.Id == "tf1").RepairPriority == 2, "imported repair priority stored");
        Assert(sim.TrySplitImportedTaskForce("tf1", new[] { "v2" }, out string? newForce, out string? splitProblem) &&
            newForce is not null && sim.ImportedTaskForces.Count == 2 &&
            sim.ImportedTaskForces.Single(f => f.Id == "tf1").VesselIds.SequenceEqual(new[] { "v1" }),
            $"imported task force split: {splitProblem}");
        Assert(sim.TryMoveImportedShipsToPort("tf1", "port1", new[] { "v1" }, out string? capacityProblem) == false &&
            capacityProblem?.Contains("capacity", StringComparison.OrdinalIgnoreCase) == true,
            "port tonnage capacity refuses an over-limit move");
        Assert(sim.TryMoveImportedShipsToPort("tf1", "port2", new[] { "v1" }, out string? moveProblem), $"move ship to port: {moveProblem}");
        Assert(sim.ImportedTaskForces.All(f => f.Id != "tf1") &&
            player.Fleet.Single(s => s.ImportedState?.VesselId == "v1").ImportedState?.Port == "port2", "ship moved into port and emptied force removed");
        Assert(sim.TryCreateImportedTaskForceFromPort("port2", new[] { "v1" }, out var formed, out string? formProblem) &&
            formed is not null && formed.VesselIds.SequenceEqual(new[] { "v1" }), $"form force from port: {formProblem}");
        Assert(sim.TryMergeImportedTaskForces(newForce!, formed!.Id, out string? mergeProblem), $"merge imported forces: {mergeProblem}");
        Assert(sim.ImportedTaskForces.Single(f => f.Id == formed.Id).VesselIds.Count == 2, "merge combines imported vessels");
        Assert(sim.SetImportedPortFavorite("port1", true, out _) && sim.ImportedPorts.Single(p => p.Id == "port1").IsFavorite,
            "port favourite saved");
        var region = sim.ImportedRegion("sea");
        Assert(region.Ports >= 1 && region.Forces.Any(f => f.NationId == player.Id && f.Ships >= 2) &&
            region.Flags.Any(flag => flag.Contains(player.DisplayName, StringComparison.Ordinal)),
            "region summary shows ports, forces and VP flags");
    }

    private static void MinefieldRouteAndRadius()
    {
        var sim = Sim(Params(("minefield_hit_spenting", "10")));
        var player = sim.Nations[0];
        var rival = sim.Nations[1];
        for (int i = 0; i < 12; i++) player.Fleet.Add(Ship($"Route ship {i}"));
        sim.ConfigureFleetTheatre("Test sea", new[]
        {
            new FleetStation(player.Id, "West harbour"), new FleetStation(rival.Id, "East harbour"),
        });
        sim.EnsureTaskForces();
        string seaId = sim.FleetTheatre!.Map.Places.First(p => p.Kind == CampaignPlaceKind.SeaArea).Id;
        // The field lies at the rival's port but its radius reaches the sea area the player sails into.
        string rivalPort = sim.FleetTheatre!.StationFor(rival.Id)!.HomePortId!;
        var field = new MinefieldState { OwnerId = rival.Id, LocationId = rivalPort, Strength = 9000f, RadiusKm = 5000f, Active = true };
        sim.Minefields.Add(field);
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        Assert(sim.TrySetFleetOrder(player.Id, FleetOrder.Patrol), "patrol order");
        float before = player.Fleet.Sum(s => s.Condition);
        sim.NextTurn();
        var main = sim.TaskForcesOf(player.Id).Single();
        Assert(main.LocationId == seaId && main.LastMineCheckedTurn == sim.CurrentTurn, "route leg arrival checked for mines");
        Assert(player.Fleet.Sum(s => s.Condition) < before || player.Fleet.Any(s => s.IsSunk), "minefield hit a ship on the route leg");
    }
}

internal static class BattleDivisionTestExtensions
{
    public static bool GuardTargetIdOk(this BattleDivision division) => division.GuardTarget is not null || division.Guards is not null;
}

internal static class OutfittedDesignTestExtensions
{
    /// <summary>Mirrors OutfittedDesign.ArmorFor without Core depending on the Assets assembly.</summary>
    public static ArmorScheme ArmorForTest(float belt) => new(
        BeltInches: belt, BeltExtendedInches: belt * 0.35f, DeckInches: belt * 0.25f,
        DeckExtendedInches: belt * 0.1f, ConningTowerInches: belt, SuperstructureInches: belt * 0.05f,
        TurretInches: belt, TurretTopInches: belt * 0.35f, BarbetteInches: belt * 0.9f, SecondaryTurretInches: belt * 0.2f);
}
