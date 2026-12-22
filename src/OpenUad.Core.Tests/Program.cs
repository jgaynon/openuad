using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenUad.Assets;
using OpenUad.Core;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;
    private static int _skipped;

    private static int Main()
    {
        Run("ResearchEngine computes 5-factor speed and fixes level >= 10 lexicographical prereq bug", TestResearchEngine);
        Run("EconomyEngine keeps single-source-of-truth expenses and applies AI difficulty multipliers", TestEconomyEngine);
        Run("Imported crew training charges the active fleet complement and the crew pool", TestImportedCrewTraining);
        Run("Imported ships pay maintenance by role and status, and building and commissioning by month", TestImportedShipExpenses);
        Run("DiplomacyEngine reads literal-space peace_enemy_vp_ratio and clamps 0-turn cooldown when enabled", TestDiplomacyEngine);
        Run("CampaignSimulation runs 24 deterministic turns with fixed turn-12 duration and peace triggers", Test24TurnSimulation);
        Run("CampaignFactory bootstraps full synthetic campaign from CSV tables and runs 12 turns", TestCampaignFactorySynthetic);
        Run("CampaignFactory bootstraps real local DIP 1.3.6 HF1 campaign and runs 24 turns if present", TestCampaignFactoryRealDipIfPresent);
        Run("CampaignSimulation runs 24 turns using real Steam resources.assets vanilla params if present", TestWithRealVanillaParamsIfPresent);
        Run("ShipDesignEvaluator computes displacement, armor, propulsion, and validates mount constraints", TestShipDesignEvaluator);
        Run("ShipCatalog loads real local DIP 1.3.6 HF1 parts, guns, components, hullData, and 36k+ mounts if present", TestShipCatalogRealDipIfPresent);

        foreach (var (name, body) in ShipDesignTests.All().Concat(BattleTests.All()).Concat(BattleCaptureParityTests.All()).Concat(BattleReplayTests.All()).Concat(FleetBattleTests.All()).Concat(CampaignSaveTests.All())) Run(name, body);
        foreach (var (name, body) in AiFleetTests.All()) Run(name, body);
        foreach (var (name, body) in OpenUadCampaignSaveTests.All()) Run(name, body);
        foreach (var (name, body) in WartimeEncounterTests.All()) Run(name, body);
        foreach (var (name, body) in P0Tests.All()) Run(name, body);
        foreach (var (name, body) in P1Tests.All()) Run(name, body);
        foreach (var (name, body) in FleetMovementTests.All()) Run(name, body);
        foreach (var (name, body) in CampaignTerritoryTests.All()) Run(name, body);
        foreach (var (name, body) in WorldMapProjectionTests.All()) Run(name, body);

        Console.WriteLine($"OpenUad.Core.Tests: {_passed} passed, {_failed} failed, {_skipped} skipped");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
        }
        catch (BattleFixtures.Unavailable ex)
        {
            _skipped++;
            Console.WriteLine($"SKIP {name}: {ex.Message}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    private static void TestResearchEngine()
    {
        var ps = new ParamStore(new Dictionary<string, string>
        {
            ["research_progress_base"] = "1.0",
            ["research_budget_mod_min"] = "0.5",
            ["research_budget_mod_max"] = "1.5",
            ["tech_budget_max"] = "20.0",
        });

        var nation = new NationState("britain", "Britain", isHuman: true, 1000, 1_000_000) { TechBudgetPercent = 10f };
        // Completed levels 1..10 in "hulls"
        for (int lv = 1; lv <= 10; lv++)
        {
            nation.Technologies.Add(new TechState($"hull_{lv}", "hulls", 1900, lv, progress: 100f));
        }
        var dependent = new TechState("armor_11", "armor", 1900, 1, prerequisiteType: "hulls", prerequisiteLevel: 10);
        nation.Technologies.Add(dependent);

        // Vanilla bug mode: "9" sorts > "10" lexicographically, blocking level 10 prereq
        Assert(!ResearchEngine.IsPrerequisiteMet(nation, dependent, fixNumericMax: false),
            "Vanilla lex-max mode should reproduce level-10 prereq stall");
        // OpenUAD fixed mode: numeric max 10 >= 10 succeeds
        Assert(ResearchEngine.IsPrerequisiteMet(nation, dependent, fixNumericMax: true),
            "Fixed numeric-max mode must allow level-10 prereq");

        float speedBase = ResearchEngine.ComputeMonthlySpeed(nation, dependent, 1900, 0, 1_000_000, ps);
        Assert(speedBase > 0f, $"Expected positive research speed, got {speedBase}");

        nation.TechBudgetPercent = 20f;
        float speedHighBudget = ResearchEngine.ComputeMonthlySpeed(nation, dependent, 1900, 0, 1_000_000, ps);
        Assert(speedHighBudget > speedBase, "Higher tech budget must increase research speed");
    }

    private static void TestEconomyEngine()
    {
        var ps = new ParamStore(new Dictionary<string, string>
        {
            ["ai_difficulty_hard_income_multiplier"] = "1.5",
            ["ai_difficulty_hard_tech_multiplier"] = "1.25",
            ["tr_capacity_cost"] = "0.02",
        });
        var diff = EconomyEngine.ReadDifficultyMultipliers(CampaignDifficulty.Hard, ps);
        Assert(Math.Abs(diff.AiIncome - 1.5f) < 1e-5f && Math.Abs(diff.AiResearch - 1.25f) < 1e-5f, "Hard multipliers mismatch");

        var ai = new NationState("germany", "Germany", isHuman: false, 5000, 120_000)
        {
            ShipMaintenanceExpense = 1000,
        };
        var bd = EconomyEngine.ComputeMonthlyBreakdown(ai, ps, diff.AiIncome);
        // 120,000 a year is 10,000 a month; the navy gets the 5% fallback share, and Hard AI income is 1.5x.
        Assert(Math.Abs(bd.MonthlyBudget - 750.0) < 1e-3, $"Expected 750 AI monthly budget, got {bd.MonthlyBudget}");
        var shared = new ParamStore(new Dictionary<string, string> { ["naval_budget_percent"] = "20" });
        double human = EconomyEngine.ComputeMonthlyBreakdown(new NationState("britain", "Britain", isHuman: true, 0, 120_000), shared).MonthlyBudget;
        Assert(Math.Abs(human - 2_000.0) < 1e-3, $"naval_budget_percent sets the navy's share of the state budget, got {human}");
        var imported = new NationState("japan", "Japan", isHuman: true, 0, 120_000) { ImportedNavalShareEstimate = 0.1 };
        Assert(Math.Abs(EconomyEngine.ComputeMonthlyBreakdown(imported, shared).MonthlyBudget - 1_000.0) < 1e-3, "an imported share wins over the parameter");
        double manualSum = bd.TechExpense + bd.IntelExpense + bd.TrainingExpense + bd.ShipyardExpense +
                           bd.TransportExpense + bd.ShipMaintenanceExpense + bd.ShipBuildingExpense +
                           bd.ShipRepairExpense + bd.ShipCommissioningExpense + bd.ShipRefitExpense +
                           bd.AmmunitionExpense + bd.FuelExpense;
        Assert(Math.Abs(bd.TotalExpenses - manualSum) < 1e-6, "TotalExpenses must match sum of breakdown items exactly");
        Assert(Math.Abs(bd.NetMonthlyIncome - (bd.MonthlyBudget - bd.TotalExpenses)) < 1e-6, "NetMonthlyIncome mismatch");
        Assert(Math.Abs(CampaignFactory.StartingCash(1e9, new ParamStore(new Dictionary<string, string>())) - 5e7) < 1, "starting cash falls back to 5% of the state budget");
        var none = new ParamStore(new Dictionary<string, string>());
        Assert(Math.Abs(CampaignFactory.StartingCash(1e9, none, 1) - 5e7 * 1.3) < 10 && Math.Abs(CampaignFactory.StartingCash(1e9, none, -1) - 5e7 * 0.7) < 10,
            "the roll moves starting cash by up to the 30% fallback either way");
        Assert(CampaignFactory.StartingCash(1e9, none, 2) == CampaignFactory.StartingCash(1e9, none, 1) &&
            CampaignFactory.StartingCash(1e9, none, -2) == CampaignFactory.StartingCash(1e9, none, -1), "rolls beyond -1 to 1 are clamped");
        Assert(CampaignFactory.StartingCash(1e9, new ParamStore(new Dictionary<string, string> { ["cash_start_randomness"] = "1.5" }), -1) == 0,
            "starting cash never goes below zero");
        Assert(Math.Abs(CampaignFactory.StartingCash(1e9, new ParamStore(new Dictionary<string, string> { ["cash_start_randomness"] = "0.5" }), 0.5) - 5e7 * 1.25) < 10,
            "cash_start_randomness replaces the fallback");
        Assert(Math.Abs(CampaignFactory.StartingCash(1e9, new ParamStore(new Dictionary<string, string> { ["cash_start_part"] = "0.02" })) - 2e7) < 1, "a share below the fallback is honoured");
    }

    private static void TestImportedCrewTraining()
    {
        var ps = new ParamStore(new Dictionary<string, string>
        {
            ["crew_budget_cost_modifier"] = "10",
            ["crew_pool_max_ratio"] = "5",
        });
        var nation = new NationState("a", "A", isHuman: false, 0, 1e11)
        {
            ImportedEconomy = new SavedEconomyInputs(0, 0, 0f, 0f, 0f, 1f, 0f, 0f, false)
            {
                TrainingBudgetFraction = 0.5f,
                CrewPool = 1000,
            },
        };
        OpenUad.Core.Battle.FleetShip Crewed(string name, SavedVesselStatus status, int crew) =>
            FleetBattleTests.Ship(name, 0, 12f, 1f, 10f) with
            {
                ImportedState = new SavedVesselState(status, null, null, null, null, null, null) { CommissioningCrewRequired = crew },
            };
        nation.Fleet.Add(Crewed("port", SavedVesselStatus.InPort, 400));
        nation.Fleet.Add(Crewed("sea", SavedVesselStatus.AtSea, 199));
        // Ships still building, inactive, mothballed or short of crew are not part of the trained fleet.
        nation.Fleet.Add(Crewed("building", SavedVesselStatus.Building, 600));
        nation.Fleet.Add(Crewed("inactive", SavedVesselStatus.Inactive, 300));
        nation.Fleet.Add(Crewed("mothballed", SavedVesselStatus.Mothballed, 300));
        nation.Fleet.Add(Crewed("lowcrew", SavedVesselStatus.LowCrew, 300));
        nation.Fleet.Add(Crewed("sunk", SavedVesselStatus.Sunk, 300) with { IsSunk = true });
        // Fleet complement 600 with the one extra; pool 1000 is a third of five times that, so the pool counts
        // at 1 - 0.95 / 3 of its size. The ceiling is ten per man and the state budget scales it by 0.835.
        double fleet = 1 + 400 + 199, pool = 1000;
        double ceiling = (pool * (1 - 0.95 * pool / (5 * fleet)) + fleet) * 10;
        double expected = (0.75 + 4.25 * 1e11 / 5e12) * 0.5 * ceiling;
        double actual = EconomyEngine.ComputeMonthlyBreakdown(nation, ps).TrainingExpense;
        Assert(Math.Abs(actual - expected) < 1e-3, $"Expected crew training {expected:F3}, got {actual:F3}");

        var zeroRatio = new ParamStore(new Dictionary<string, string> { ["crew_pool_max_ratio"] = "0" });
        var empty = new NationState("b", "B", isHuman: false, 0, 1e11)
        {
            ImportedEconomy = nation.ImportedEconomy with { CrewPool = 0 },
        };
        Assert(double.IsFinite(EconomyEngine.ComputeMonthlyBreakdown(empty, zeroRatio).TrainingExpense), "no pool limit stays finite");

        // A ship whose complement cannot be estimated leaves the fleet uncostable, so the budget share applies.
        nation.Fleet.Add(Crewed("unknown", SavedVesselStatus.InPort, 0) with
        {
            ImportedState = new SavedVesselState(SavedVesselStatus.InPort, null, null, null, null, null, null),
        });
        var fallback = EconomyEngine.ComputeMonthlyBreakdown(nation, ps);
        Assert(Math.Abs(fallback.TrainingExpense - fallback.MonthlyBudget * nation.TrainingBudgetPercent / 100) < 1e-6,
            "unknown complement falls back to the budget share");
        nation.Fleet.RemoveAt(nation.Fleet.Count - 1);

        nation.ImportedEconomy = nation.ImportedEconomy with { TrainingBudgetFraction = 0f };
        Assert(EconomyEngine.ComputeMonthlyBreakdown(nation, ps).TrainingExpense == 0, "no training budget, no charge");
    }

    private static void TestImportedShipExpenses()
    {
        var values = new Dictionary<string, string>
        {
            ["ship_maintenance"] = "0.01",
            ["ship_movement_cost_turn"] = "0.005",
            ["sea_control_maintenance_multiplier"] = "1.2",
            ["limited_maintenance_multiplier"] = "0.5",
            ["mothball_maintenance_cost_multiplier"] = "0.2",
            ["suspend_cost_multiplier"] = "0.15",
            ["commissioning_cost_mult"] = "0.7",
            ["ship_construction_time_modifier"] = "1",
        };
        var ps = new ParamStore(values);
        var nation = new NationState("a", "A", isHuman: false, 0, 1e11)
        {
            ImportedEconomy = new SavedEconomyInputs(0, 0, 0f, 0f, 0f, 1f, 0f, 0f, false),
            // The one active build of 4,900 t is twice capacity: work and upkeep cost the full penalty of 3 times.
            ImportedConstructionCapacity = 2450f,
        };
        OpenUad.Core.Battle.FleetShip Costed(string name, SavedVesselStatus status, int role, float? cost = 1e6f, bool paused = false) =>
            FleetBattleTests.Ship(name, 0, 12f, 1f, 10f) with
            {
                ImportedState = new SavedVesselState(status, null, null, null, null, 50f, 0f)
                {
                    Role = role,
                    DesignCost = cost,
                    MaintenanceTechFactor = 0.9f,
                    BuildPaused = paused,
                    // 5 + sqrt(4900) / 7 = 15 months to build.
                    ConstructionDisplacement = 4900f,
                    ConstructionTechnologyFactor = 1f,
                },
            };
        nation.Fleet.Add(Costed("sea control at sea", SavedVesselStatus.AtSea, 1));
        nation.Fleet.Add(Costed("limited in port", SavedVesselStatus.InPort, 2));
        nation.Fleet.Add(Costed("mothballed", SavedVesselStatus.Mothballed, 1));
        nation.Fleet.Add(Costed("building", SavedVesselStatus.Building, 1));
        nation.Fleet.Add(Costed("paused", SavedVesselStatus.Building, 1, paused: true));
        nation.Fleet.Add(Costed("commissioning", SavedVesselStatus.Commissioning, 1));
        nation.Fleet.Add(Costed("uncosted", SavedVesselStatus.AtSea, 1, cost: null));
        nation.Fleet.Add(Costed("sunk", SavedVesselStatus.AtSea, 1) with { IsSunk = true });

        var bd = EconomyEngine.ComputeMonthlyBreakdown(nation, ps);
        double upkeep = 0.9 * 0.01 * 1e6 * 3;
        double maintenance = upkeep * 1.2 + 1e6 * 0.005 + upkeep * 0.5 + upkeep * 0.2 + upkeep * 0.15;
        Assert(Math.Abs(bd.ShipMaintenanceExpense - maintenance) < 0.01, $"maintenance {bd.ShipMaintenanceExpense:F3} vs {maintenance:F3}");
        Assert(Math.Abs(bd.ShipBuildingExpense - 1e6 / 15 * 3) < 0.01, $"building {bd.ShipBuildingExpense:F3}");
        Assert(Math.Abs(bd.ShipCommissioningExpense - 0.7 * 1e6 / 15) < 0.01, $"commissioning {bd.ShipCommissioningExpense:F3}");

        // A yard with no capacity at all still works, at the full penalty.
        nation.ImportedConstructionCapacity = 0f;
        Assert(Math.Abs(EconomyEngine.ComputeMonthlyBreakdown(nation, ps).ShipBuildingExpense - 1e6 / 15 * 3) < 0.01, "zero capacity");

        // A build that may or may not be paused is not charged, and leaves the yard's load, so its penalty, unknown.
        nation.Fleet.Add(Costed("pause unknown", SavedVesselStatus.Building, 1) with
        {
            ImportedState = Costed("x", SavedVesselStatus.Building, 1).ImportedState! with { BuildPaused = null },
        });
        Assert(Math.Abs(EconomyEngine.ComputeMonthlyBreakdown(nation, ps).ShipBuildingExpense - 1e6 / 15) < 0.01, "unknown pause");
        nation.Fleet.RemoveAt(nation.Fleet.Count - 1);

        // A ship at sea with fuel at or below the threshold (fallback 10%) pays more upkeep (fallback 1.25x), but not its
        // running cost at sea; low fuel in port costs nothing extra, and a ship without a saved fuel level pays as before.
        double before = EconomyEngine.ComputeMonthlyBreakdown(nation, ps).ShipMaintenanceExpense;
        OpenUad.Core.Battle.FleetShip Fuelled(SavedVesselStatus status, float? fuel, int role = 1) =>
            Costed("fuel", status, role) with { ImportedState = Costed("x", status, role).ImportedState! with { Fuel = fuel } };
        foreach (var (ship, extra, why) in new[]
        {
            (Fuelled(SavedVesselStatus.AtSea, 10f), upkeep * 1.2 * 1.25 + 1e6 * 0.005, "low fuel at sea"),
            (Fuelled(SavedVesselStatus.AtSea, 10.5f), upkeep * 1.2 + 1e6 * 0.005, "fuel above the threshold"),
            (Fuelled(SavedVesselStatus.InPort, 0f, role: 2), upkeep * 0.5, "low fuel in port"),
            (Fuelled(SavedVesselStatus.AtSea, null), upkeep * 1.2 + 1e6 * 0.005, "no saved fuel"),
        })
        {
            nation.Fleet.Add(ship);
            double added = EconomyEngine.ComputeMonthlyBreakdown(nation, ps).ShipMaintenanceExpense - before;
            Assert(Math.Abs(added - extra) < 0.01, $"{why}: {added:F3} vs {extra:F3}");
            nation.Fleet.RemoveAt(nation.Fleet.Count - 1);
        }
        var lowFuel = new ParamStore(new Dictionary<string, string>(values) { ["low_fuel_threshold"] = "20", ["lowfuel_maintenance_multiplier"] = "2" });
        nation.Fleet.Add(Fuelled(SavedVesselStatus.AtSea, 15f));
        double withParams = EconomyEngine.ComputeMonthlyBreakdown(nation, lowFuel).ShipMaintenanceExpense - before;
        Assert(Math.Abs(withParams - (upkeep * 1.2 * 2 + 1e6 * 0.005)) < 0.01, $"the parameters replace the fallbacks: {withParams:F3}");
        nation.Fleet.RemoveAt(nation.Fleet.Count - 1);

        // Nations that were not imported keep the expenses the campaign sets for them.
        var own = new NationState("b", "B", isHuman: false, 0, 1e11) { ShipMaintenanceExpense = 123 };
        own.Fleet.AddRange(nation.Fleet);
        Assert(EconomyEngine.ComputeMonthlyBreakdown(own, ps).ShipMaintenanceExpense == 123, "own campaigns unchanged");
    }

    private static void TestDiplomacyEngine()
    {
        var ps = new ParamStore(new Dictionary<string, string>
        {
            ["peace_min_vp_difference"] = "10000",
            ["peace_enemy_vp_ratio "] = "3.0",
            ["peace_vp_sum_prolonged_war"] = "150000",
            ["peace_event_cooldown_turns_rnd_max"] = "12",
        });

        var rel = new DiplomaticRelation("britain", "germany")
        {
            AtWar = true,
            VictoryPointsA = 25_000,
            VictoryPointsB = 10_000, // ratio = 2.5 < 3.0 -> not decisive yet
        };
        Assert(DiplomacyEngine.EvaluatePeaceEligibility(rel, ps) == PeaceTriggerReason.None,
            "Ratio 2.5 must not trigger decisive peace when peace_enemy_vp_ratio  = 3.0");

        rel.VictoryPointsA = 31_000; // ratio = 3.1 >= 3.0, diff = 21,000 >= 10,000
        Assert(DiplomacyEngine.EvaluatePeaceEligibility(rel, ps) == PeaceTriggerReason.DecisiveVictory,
            "Ratio 3.1 + diff 21k must trigger decisive peace");

        // Verify FixPeaceCooldownMinOne clamps 0 to 1 across many rolls
        var rng = new Random(42);
        var fixedRules = new OpenUadRuleset(FixPeaceCooldownMinOne: true);
        for (int i = 0; i < 200; i++)
        {
            int cd = DiplomacyEngine.RollDeclinedPeaceCooldown(rng, ps, fixedRules);
            Assert(cd >= 1 && cd < 12, $"Fixed cooldown out of range: {cd}");
        }
    }

    private static void Test24TurnSimulation()
    {
        var ps = new ParamStore(new Dictionary<string, string>
        {
            ["research_progress_base"] = "15.0",
            ["blockader_vp_per_turn"] = "2000",
            ["peace_min_vp_difference"] = "10000",
            ["peace_enemy_vp_ratio "] = "2.0",
        });

        var sim = new CampaignSimulation(1900, CampaignDifficulty.Normal, ps, new OpenUadRuleset());
        var uk = new NationState("britain", "Britain", isHuman: true, 100_000, 1_200_000);
        uk.Technologies.Add(new TechState("boiler_1", "engines", 1900, 1, cost: 1f));
        var de = new NationState("germany", "Germany", isHuman: false, 80_000, 1_000_000);
        sim.Nations.Add(uk);
        sim.Nations.Add(de);
        sim.Provinces.Add(new ProvinceState("home_uk", "britain", 10_000_000));
        sim.Relations.Add(new DiplomaticRelation("britain", "germany") { AtWar = true, ABlockadesB = true });

        TurnSummary? turn12 = null;
        bool sawPeace = false;
        bool sawTech = false;
        for (int t = 1; t <= 24; t++)
        {
            var snap = sim.NextTurn();
            if (t == 12) turn12 = snap;
            if (snap.PeaceTriggers.Count > 0) sawPeace = true;
            if (snap.Nations.Any(n => n.CompletedTechs.Contains("boiler_1"))) sawTech = true;
        }

        Assert(turn12 is not null && turn12.FormattedDuration == "1 years, 0 months",
            $"Expected fixed turn-12 duration '1 years, 0 months', got '{turn12?.FormattedDuration}'");
        Assert(sawPeace, "Blockade VP should trigger peace eligibility within 24 turns");
        Assert(sawTech, "boiler_1 should complete within 24 turns");
        Assert(sim.CurrentTurn == 24 && sim.CurrentDate == new DateTime(1902, 1, 1), "Expected Jan 1902 at turn 24");
    }

    private static void TestCampaignFactorySynthetic()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "openuad-factory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            File.WriteAllText(Path.Combine(tmp, "params.csv"), "name,value\nresearch_progress_base,2.0\ncash_start_part,0.5\nprovince_income,1000\nprovince_income_max_modifier,4\n");
            File.WriteAllText(Path.Combine(tmp, "players.csv"),
                "name,enabled,nameUi,type,nation_base_income,startingyear_income_mod\n" +
                "britain,,Britain,major,1000000,\"1,2,3\"\n" +
                "germany,,Germany,major,900000\n" +
                "landless,,Landless,major,0\n" +
                "minor_x,,MinorX,minor,100000\n");
            File.WriteAllText(Path.Combine(tmp, "provinces.csv"),
                "@name,controller,controller_1900,population,development\n" +
                "default,,,,\n" +
                "london,britain,britain,8000000,5\n" +
                "berlin,germany,germany,6000000,5\n");
            File.WriteAllText(Path.Combine(tmp, "technologies.csv"),
                "name,type,year,difficulty\n" +
                "hull_1890,hulls,1890,1\n" +
                "hull_1905,hulls,1905,1\n");
            File.WriteAllText(Path.Combine(tmp, "relationMatrix.csv"),
                "name,britain,germany\n" +
                "britain,,-40;-60;-80;-10;-20;-95\n" +
                "germany,-40;-60;-80;-10;-20;-95,\n");

            var data = ModOverlayLoader.Load(tmp, Array.Empty<ModLayerSpec>());
            var sim = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal);
            Assert(sim.Nations.Count == 3, $"Expected 3 major nations, got {sim.Nations.Count}");
            var landless = sim.Nations.Single(n => n.Id == "landless");
            Assert(landless.StateBudget == 0 && landless.Cash == 0, "a nation with no base income and no provinces has no income or cash");
            Assert(sim.Provinces.Count == 2, $"Expected 2 provinces, got {sim.Provinces.Count}");
            // Yearly income: base income times the start decade's factor plus development times province income, all
            // times the start-year scale; starting cash is the cash share of it.
            double scale = 1 + 3 * Math.Clamp((1900 - UadCalendar.CampaignLifecycle.MinStartYear) / (double)(UadCalendar.CampaignLifecycle.FormulasMaxYear - UadCalendar.CampaignLifecycle.MinStartYear), 0, 1);
            double decadeFactor = new[] { 1.0, 2.0, 3.0 }[Math.Clamp((1900 - UadCalendar.CampaignLifecycle.MinStartYear) / 10, 0, 2)];
            double britain = (1_000_000 * decadeFactor + 5 * 1000 * scale) * scale;
            Assert(Math.Abs(sim.Nations[0].StateBudget - britain) < 1e-3 * britain, $"britain state budget {sim.Nations[0].StateBudget} vs {britain}");
            Assert(Math.Abs(sim.Nations[0].Cash - 0.5 * britain) <= 0.3 * 0.5 * britain + 1e-6, "starting cash is the cash share of the state budget, within the randomness");
            foreach (int seed in new[] { 1900, 77 })
            {
                var seeded = seed == 1900 ? sim : CampaignFactory.CreateFromData(data, 1900, "britain", seed: seed);
                var cashRoll = new Random(unchecked(seed * 31 + 7));
                foreach (var nation in seeded.Nations)
                {
                    double roll = cashRoll.NextDouble() * 2 - 1;
                    Assert(Math.Abs(nation.Cash - nation.StateBudget * 0.5 * (1 + 0.3 * roll)) < 1e-6 * Math.Max(1, nation.Cash), $"seed {seed}, {nation.Id}: cash follows the seeded roll");
                }
            }
            double germany = (900_000 + 5 * 1000 * scale) * scale;
            Assert(Math.Abs(sim.Nations[1].StateBudget - germany) < 1e-3 * germany, $"without a decade series the base income counts once: {sim.Nations[1].StateBudget} vs {germany}");
            Assert(sim.Relations.Count == 1 && Math.Abs(sim.Relations[0].Tension - (-60f)) < 1e-4f, "the 1900 relation score is -60, as the save stores it");
            Assert(sim.Nations[0].Technologies.First(t => t.Id == "hull_1890").IsResearched, "1890 tech must start researched in 1900");
            Assert(!sim.Nations[0].Technologies.First(t => t.Id == "hull_1905").IsResearched, "1905 tech must not start researched in 1900");

            for (int t = 0; t < 12; t++) sim.NextTurn();
            Assert(sim.Nations[0].Technologies.First(t => t.Id == "hull_1905").Progress > 0f, "1905 tech must advance");

            // Without a provinces table the base income is still scaled.
            File.Delete(Path.Combine(tmp, "provinces.csv"));
            var noProvinces = CampaignFactory.CreateFromData(ModOverlayLoader.Load(tmp, Array.Empty<ModLayerSpec>()), 1900, "britain");
            double baseOnly = 1_000_000 * decadeFactor * scale;
            Assert(Math.Abs(noProvinces.Nations[0].StateBudget - baseOnly) < 1e-3 * baseOnly, $"no provinces table: {noProvinces.Nations[0].StateBudget} vs {baseOnly}");
        }
        finally
        {
            Directory.Delete(tmp, recursive: true);
        }
    }

    private static void TestCampaignFactoryRealDipIfPresent()
    {
        string? dir = AppContext.BaseDirectory;
        string? dipMods = null;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            string cand = Path.Combine(dir, "testdata", "iso-dip", "game", "Mods");
            if (Directory.Exists(cand)) { dipMods = cand; break; }
            dir = Directory.GetParent(dir)?.FullName;
        }
        if (dipMods is null) return;

        var data = ModOverlayLoader.Load(null, new[] { new ModLayerSpec("dip", dipMods) });
        var sim = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal);
        Assert(sim.Nations.Count >= 8, $"Expected >= 8 DIP major nations, got {sim.Nations.Count}");
        Assert(sim.Provinces.Count >= 50, $"Expected >= 50 DIP provinces, got {sim.Provinces.Count}");
        Assert(sim.Nations[0].Technologies.Count >= 200, $"Expected >= 200 DIP technologies, got {sim.Nations[0].Technologies.Count}");
        for (int t = 0; t < 24; t++)
        {
            var snap = sim.NextTurn();
            Assert(snap.Nations.All(n => double.IsFinite(n.Cash)), "All DIP nation cash values must stay finite");
        }
    }

    private static void TestWithRealVanillaParamsIfPresent()
    {
        string resPath = Path.Combine(
            UadInstallLocator.DefaultSteamPath,
            "Ultimate Admiral Dreadnoughts_Data",
            "resources.assets");
        if (!File.Exists(resPath))
        {
            return; // Skip cleanly in CI
        }

        using var assets = UnityAssetsReader.Open(resPath);
        byte[]? paramsBytes = assets.TryReadTextAssetBytes("params");
        Assert(paramsBytes is not null, "params missing from resources.assets");
        var ps = ParamStore.FromTable(UadCsvParser.ParseVanilla("params", paramsBytes!, "params.csv"));

        var sim = new CampaignSimulation(1900, CampaignDifficulty.Normal, ps);
        var uk = new NationState("britain", "Britain", isHuman: true, 500_000, 10_000_000);
        uk.Technologies.Add(new TechState("hull_1", "hulls", 1900, 1, cost: 1f));
        sim.Nations.Add(uk);
        for (int t = 0; t < 24; t++)
        {
            var snap = sim.NextTurn();
            Assert(double.IsFinite(snap.Nations[0].Cash), "Cash must stay finite");
        }
        Assert(uk.Technologies[0].Progress > 0f, "Research must advance using real vanilla params.csv");
    }

    private static void TestShipDesignEvaluator()
    {
        var ps = new ParamStore(new Dictionary<string, string>
        {
            ["crew_weight_max"] = "0.1",
        });

        var catalog = new ShipCatalog(
            parts: new Dictionary<string, PartSpec>
            {
                ["bb_hull_1"] = new("bb_hull_1", "hull", "bb_hull_1", 5000f, 1_000_000f, 600f, 0f, 0, 10000f, 20000f, 14f) { HullWeightRatio = 0.25f, Params = PartParams.Parse("type(bb)") },
                ["turret_12"] = new("turret_12", "barbette", "turret_12", 450f, 120_000f, 40f, 12f, 2, 0f, 0f, 0f),
                ["funnel_1"] = new("funnel_1", "funnel", "funnel_1", 120f, 25_000f, 10f, 0f, 0, 0f, 0f, 0f),
            },
            guns: new Dictionary<string, GunSpec>(),
            components: new Dictionary<string, ComponentSpec>
            {
                ["main_engine_1"] = new("main_engine_1", "engine", 150f),
            },
            hullData: new Dictionary<string, HullDataSpec>(),
            mounts: new Dictionary<string, MountSpec>
            {
                ["bb_hull_1/1"] = new("bb_hull_1/1", "bb_hull_1", 1, true, 0f, 4f, 20f, 0f, "center",
                    new HashSet<string> { "barbette" }, 8f, 14f, 1, 3, new HashSet<string> { "check_all" }, 0f, 0f),
                ["bb_hull_1/2"] = new("bb_hull_1/2", "bb_hull_1", 2, true, 0f, 5f, 0f, 0f, "center",
                    new HashSet<string> { "funnel" }, 0f, 0f, 0, 0, new HashSet<string> { "check_all" }, 0f, 0f),
            })
        {
            ShipTypes = new Dictionary<string, ShipTypeSpec> { ["bb"] = new("bb", "Battleship", 1.1f, 2.6f, 0.00016f, 3.5f, 15f, 39f, 0f) },
        };

        var validBp = new ShipBlueprint(
            Name: "HMS Dreadnought",
            HullPartName: "bb_hull_1",
            TargetDisplacementTons: 18000f,
            DesignSpeedKnots: 21f,
            Armor: new ArmorScheme(BeltInches: 11f, BeltExtendedInches: 4f, DeckInches: 3f, DeckExtendedInches: 1.5f),
            ComponentNames: new[] { "main_engine_1" },
            PlacedParts: new[]
            {
                new PlacedPart("bb_hull_1/1", "turret_12"),
                new PlacedPart("bb_hull_1/2", "funnel_1"),
            });

        var okRes = ShipDesignEvaluator.Evaluate(validBp, catalog, ps);
        Assert(okRes.IsValid, $"Expected valid blueprint, got issues: {string.Join(", ", okRes.Issues.Select(i => i.Code))}");
        Assert(okRes.RemainingTonnage > 0f && okRes.ArmorWeightTons > 0f && okRes.PropulsionWeightTons > 0f,
            "Expected positive remaining tonnage, armor weight, and propulsion weight");

        // Invalid blueprint: wrong mount type + caliber above mount max + duplicate mount
        var badBp = validBp with
        {
            PlacedParts = new[]
            {
                new PlacedPart("bb_hull_1/1", "turret_12", CaliberOverride: 16f, BarrelsOverride: 4),
                new PlacedPart("bb_hull_1/1", "funnel_1"),
            },
        };
        var badRes = ShipDesignEvaluator.Evaluate(badBp, catalog, ps);
        var codes = badRes.Issues.Select(i => i.Code).ToHashSet();
        Assert(!badRes.IsValid, "Invalid blueprint must fail validation");
        Assert(codes.Contains("duplicate-mount"), "Must catch duplicate-mount");
        Assert(codes.Contains("mount-type-mismatch"), "Must catch mount-type-mismatch");
        Assert(codes.Contains("caliber-above-mount-max"), "Must catch caliber-above-mount-max");
        Assert(codes.Contains("barrels-above-mount-max"), "Must catch barrels-above-mount-max");
        Assert(codes.Contains("caliber-exceeds-hull"), "Must catch caliber-exceeds-hull");
    }

    private static void TestShipCatalogRealDipIfPresent()
    {
        string? dir = AppContext.BaseDirectory;
        string? dipMods = null;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            string cand = Path.Combine(dir, "testdata", "iso-dip", "game", "Mods");
            if (Directory.Exists(cand)) { dipMods = cand; break; }
            dir = Directory.GetParent(dir)?.FullName;
        }
        if (dipMods is null) return;

        var data = ModOverlayLoader.Load(null, new[] { new ModLayerSpec("dip", dipMods) });
        var catalog = ShipCatalog.FromGameData(data);
        Assert(catalog.Parts.Count >= 500, $"Expected >= 500 DIP parts, got {catalog.Parts.Count}");
        Assert(catalog.Guns.Count >= 30, $"Expected >= 30 DIP guns, got {catalog.Guns.Count}");
        Assert(catalog.Components.Count >= 100, $"Expected >= 100 DIP components, got {catalog.Components.Count}");
        Assert(catalog.HullData.Count >= 200, $"Expected >= 200 DIP hullData, got {catalog.HullData.Count}");
        Assert(catalog.Mounts.Count >= 35000, $"Expected >= 35,000 DIP mounts, got {catalog.Mounts.Count}");
    }
}
