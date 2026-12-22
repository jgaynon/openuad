using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenUad.Core;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

/// <summary>
/// Decodes a real campaign save (a local copy supplied out-of-tree, in the working tree's <c>testdata/</c>
/// parity directory) and checks it against the campaign built from the shipped tables. Skips when no save
/// copy or tables are present.
/// </summary>
internal static class CampaignSaveTests
{
    public static IEnumerable<(string Name, Action Body)> All()
    {
        yield return ("Saved integers keep their value whatever width they were packed with", SavedIntegers);
        yield return ("Vanilla relation decoding distinguishes alliances and war", RelationFlags);
        yield return ("Vanilla ship decoding retains construction state and assignment", VesselState);
        yield return ("Saved technology year offsets change the research date modifier", TechnologyYears);
        yield return ("Technology type gates use the completed effect and campaign availability", TechnologyTypeGate);
        yield return ("Imported research starts the earliest eligible project after the monthly update", ImportedResearchQueue);
        yield return ("Vanilla province import uses the table base and saved growth and losses", ProvincePopulation);
        yield return ("A minor ally adds a tenth of its province income to the major's budget", MinorAllyIncome);
        yield return ("Medium nations with ports join a random major's minor alliances and leave in unrest", MinorAlliances);
        yield return ("New campaigns take each nation's starting government into income, army and naval share", NewCampaignGovernment);
        yield return ("New campaigns forecast each nation's wealth growth from its government, budget and starting year", NewCampaignWealthGrowth);
        yield return ("A real campaign save decodes into campaign state and ranks like ours", RealSave);
        yield return ("A fresh campaign soaks sixty turns, saves and reloads cleanly", SoakTurns);
    }

    private static void SavedIntegers()
    {
        // A crew pool above 65,535 arrives wider than a small one; both are the same field.
        Assert(CampaignSave.Integer(81_100L) == 81_100 && CampaignSave.Integer(7_997) == 7_997, "widths");
        Assert(CampaignSave.Integer(5UL) == 5 && CampaignSave.Integer(-1) == -1, "unsigned and negative");
        Assert(CampaignSave.Integer(null) is null && CampaignSave.Integer(1.5f) is null && CampaignSave.Integer("7") is null,
            "only integers");
        Assert(CampaignSave.Integer(long.MaxValue) is null, "out of range");
    }

    private static void ImportedResearchQueue()
    {
        var nation = new NationState("a", "A", true, 0, 100) { UsesSavedResearchQueue = true };
        var active = new TechState("active", "engine", 1900, 1, progress: 99.9f);
        var firstInTable = new TechState("first", "engine", 1905, 2) { IsInResearchRecord = false };
        var earlierEffectiveYear = new TechState("earlier", "engine", 1906, 3)
        {
            IsInResearchRecord = false,
            YearOffset = -3
        };
        nation.Technologies.AddRange(new[] { active, firstInTable, earlierEffectiveYear });
        var parameters = new ParamStore(new Dictionary<string, string>());
        ResearchEngine.AdvanceOneMonth(nation, 1900, 1, 100, parameters, new OpenUadRuleset());
        Assert(active.IsResearched && earlierEffectiveYear.IsInResearchRecord &&
            !firstInTable.IsInResearchRecord && earlierEffectiveYear.Progress == 0,
            "select the earliest effective year and start advancing it next month");
        ResearchEngine.AdvanceOneMonth(nation, 1900, 2, 100, parameters, new OpenUadRuleset());
        Assert(earlierEffectiveYear.Progress > 0 && firstInTable.Progress == 0, "only the queued project advances");
    }

    private static void TechnologyTypeGate()
    {
        var players = UadCsvParser.ParseVanilla("players", "@name,nameUi\na,North\n"u8.ToArray(), "players");
        var types = UadCsvParser.ParseVanilla("techTypes",
            "@name,param,campaignEnabled\nexperiments,,1\nhulls,need(experiments;7),1\ndisabled,,0\n"u8.ToArray(), "types");
        var technologies = UadCsvParser.ParseVanilla("technologies",
            "@name,type,year,effect\nfirst,experiments,1890,experiments(6)\nsecond,experiments,1891,experiments(7)\nhull,hulls,1905,\nunused,disabled,1905,\n"u8.ToArray(), "technologies");
        var data = new LoadedGameData(new Dictionary<string, CsvTable>
        {
            ["players"] = players, ["techTypes"] = types, ["technologies"] = technologies
        }, new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var sim = CampaignFactory.CreateFromData(data, 1890, "a");
        var nation = sim.Nations.Single();
        var hull = nation.Technologies.Single(t => t.Id == "hull");
        Assert(!ResearchEngine.IsPrerequisiteMet(nation, hull), "effect credit six cannot unlock seven");
        nation.Technologies.Single(t => t.Id == "second").Progress = 100;
        Assert(ResearchEngine.IsPrerequisiteMet(nation, hull), "effect credit seven unlocks the hull");
        sim.NextTurn();
        Assert(hull.Progress > 0 && nation.Technologies.Single(t => t.Id == "unused").Progress == 0,
            "only campaign-enabled technologies advance");
    }

    private static void TechnologyYears()
    {
        var fields = new object?[35];
        fields[6] = new List<object?>();
        fields[7] = new List<object?> { new List<object?> { "engine", 3 } };
        var summary = new CampaignSaveSummary("none", fields.Length, 53, null, 1900,
            null, 0, false, false, 0, null, fields);
        var save = CampaignSave.Read(summary);
        var technology = new TechState("engine", "propulsion", 1900, 1);
        var nation = new NationState("a", "A", true, 0, 100);
        var parameters = new ParamStore(new Dictionary<string, string>());
        float baseline = ResearchEngine.ComputeMonthlySpeed(nation, technology, 1900, 0, 199, parameters);
        Assert(MathF.Abs(baseline - 100f) < 0.0001f, "research speed is expressed in percentage points");
        technology.YearOffset = save.TechnologyYearOffsets["engine"];
        float offset = ResearchEngine.ComputeMonthlySpeed(nation, technology, 1900, 0, 199, parameters);
        Assert(baseline > 0f && MathF.Abs(offset / baseline - 0.7f) < 0.0001f,
            "an offset of three years applies the expected penalty at a ten-year scale");
        nation.ResearchTypeCount = 30;
        nation.PriorityTechTypes.Add("propulsion");
        nation.TechModifiers["propulsion"] = 0.5f;
        float prioritized = ResearchEngine.ComputeMonthlySpeed(nation, technology, 1900, 0, 199, parameters);
        Assert(MathF.Abs(prioritized / offset - 30f / 31f) < 0.0001f,
            "priority weighting and the saved type modifier both affect research");
    }

    private static void VesselState()
    {
        var fields = new object?[35];
        fields[6] = new List<object?>();
        var row = Enumerable.Repeat<object?>(null, 89).ToList();
        row[3] = "ca";
        row[4] = new List<object?> { new List<object?> { "engine", "trial-engine" } };
        row[5] = new List<object?> { "trial-tech", "other" };
        row[6] = 15f;
        row[7] = false;
        row[12] = 7f;
        row[16] = 20f;
        row[17] = 10f;
        row[27] = new List<object?> { new List<object?> { "build", -5f } };
        row[28] = 3;
        row[30] = 1;
        row[32] = new List<object?>
        {
            new List<object?> { null, 10f, 200f, 150f, "gun_9_x2", false },
            new List<object?> { null, 5f, 6f, 0f, "casemate_4", true },
            new List<object?> { null, 5f, "not a number", 0f, "casemate_5", true },
            new List<object?> { null, 1f, 2f, 3f, "casemate_6", null },
            new List<object?> { null, float.NaN, 2f, 3f, "casemate_7", true },
            new List<object?> { null, 1f, 1e300, 3f, "casemate_8", true },
            new List<object?> { null, 1f, 2f, 3f, null, false },
        };
        row[33] = new List<object?>
        {
            new List<object?> { 2.54f, -3, "gun_9_x2", false },
            new List<object?> { -5.08f, 2, "casemate_4", true },
            new List<object?> { 1f, 1, null, false },
            new List<object?> { 1f, null, "gun_7_x1", false },
            new List<object?> { 1f, 2, "gun_8_x1", "yes" },
        };
        row[37] = 100f;
        row[60] = "Trial cruiser";
        row[61] = "task-force";
        row[62] = "a";
        row[66] = 2;
        row[67] = 37.5f;
        row[68] = true;
        row[69] = 80f;
        row[70] = false;
        row[71] = "home-waters";
        row[72] = "patrol";
        row[74] = "home";
        row[75] = 23f;
        row[76] = 4;
        row[77] = 0.2f;
        row[78] = 0.81f;
        row[79] = 42f;
        row[81] = "shipyard";
        row[85] = 65f;
        fields[13] = new List<object?> { row };
        var summary = new CampaignSaveSummary("none", fields.Length, 53, null, 1900,
            null, 0, false, false, 0, null, fields);
        var ship = CampaignSave.Read(summary).Ships.Single();
        Assert(ship.VesselState == new SavedVesselState(SavedVesselStatus.Building, "task-force",
            "home-waters", "patrol", "home", 37.5f, 80f)
        {
            BuildPaused = true, RepairPaused = false, RefitProgress = 15f, RefitPaused = false,
            BuildPort = "shipyard", CrewTraining = 0.2f, CrewPercent = 65f, Fuel = 0.81f,
            FuelReplenished = 42f, AmmunitionReplenished = 100f,
            ConstructionFlawPercent = -5f,
        }, "vessel state must preserve all stored values");
        Assert(ship.DesignInputs is
            { BeamAdjustment: 20f, DraughtAdjustment: 10f, SpeedMetersPerSecond: 23f, OperatingRange: 4,
              Survivability: 3, CrewQuarters: 1 } inputs &&
            inputs.Components["engine"] == "trial-engine" && inputs.Technologies.SequenceEqual(new[] { "trial-tech", "other" }),
            "saved design inputs are independent of hull size and current owner research");
        Assert(ship.DesignInputs!.TurretArmors.SequenceEqual(new[]
            {
                new SavedTurretArmor("gun_9_x2", 10f, 200f, 150f, false), new SavedTurretArmor("casemate_4", 5f, 6f, 0f, true),
            }) &&
            ship.DesignInputs.TurretCalibers.SequenceEqual(new[]
            {
                new SavedTurretCaliber("gun_9_x2", 2.54f, -3, false), new SavedTurretCaliber("casemate_4", -5.08f, 2, true),
            }),
            $"per-calibre turret armour and length, malformed entries dropped: {string.Join(", ", ship.DesignInputs.TurretArmors)} / {string.Join(", ", ship.DesignInputs.TurretCalibers)}");

        var parts = UadCsvParser.ParseVanilla("parts",
            "@name,type,beamCoef,draughtCoef,crew\nhull,hull,1,2,300\n"u8.ToArray(), "synthetic parts");
        var types = UadCsvParser.ParseVanilla("shipTypes", "@name\nca\n"u8.ToArray(), "synthetic types");
        var technologies = UadCsvParser.ParseVanilla("technologies",
            "@name,effect,component\ntrial-tech,\"build(10), smoke_duration(30), smoke_cooldown(20), ap_penetration(20), he_penetration(10)\",trial-engine\nother,\"build(50), smoke_duration(500)\",unused-engine\n"u8.ToArray(), "synthetic technologies");
        var data = new LoadedGameData(new Dictionary<string, CsvTable>
            { ["parts"] = parts, ["shipTypes"] = types, ["technologies"] = technologies },
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var fleetShip = CampaignFleet.ToFleetShip(ship with
        {
            HullDesign = "hull", Tonnage = 1_000f,
        }, ShipCatalog.FromGameData(data))!;
        var state = fleetShip.ImportedState!;
        var owner = new NationState("a", "A", true, 0, 0)
        {
            ImportedEconomy = new SavedEconomyInputs(0, 0, 0, 0, 0, 1, 0, 0, false),
        };
        owner.Fleet.Add(fleetShip);
        Assert(owner.ImportedSurfaceShipyardLoad == 0f, "paused builds consume no construction capacity");
        owner.Fleet.Add(fleetShip with { ImportedState = state with { BuildPaused = false } });
        Assert(MathF.Abs(owner.ImportedSurfaceShipyardLoad.GetValueOrDefault() - 1452f) < 0.001f,
            "active work uses hull-adjusted displacement");
        owner.Fleet.Add(fleetShip with { ImportedState = state with
            { Status = SavedVesselStatus.Refitting, RefitPaused = false, ConstructionDisplacement = null } });
        Assert(owner.ImportedSurfaceShipyardLoad is null, "missing displacement leaves active demand unknown");
        Assert(MathF.Abs(CampaignFleet.ConstructionTechnologyMultiplier(fleetShip, data).GetValueOrDefault() - 0.95f) < 0.00001f,
            "only fitted component technology contributes, alongside the signed ship flaw");
        var withData = CampaignFleet.ToFleetShip(ship with { HullDesign = "hull", Tonnage = 1_000f }, ShipCatalog.FromGameData(data), data: data)!;
        Assert(MathF.Abs(withData.Spec.SmokeDurationMod - 1.3f) < 1e-5f,
            $"smoke lasts longer by the fitted technology's percentage ({withData.Spec.SmokeDurationMod})");
        Assert(fleetShip.Spec.SmokeDurationMod == 1f, "without game data smoke keeps its base duration");
        // The evaluated design's complement gives an imported ship its crew in battle.
        // The hull's 300 men at full load, times the saved quarters' factor (0.85).
        Assert(withData.ImportedState?.DesignCost is > 0f && withData.Spec.TotalCrew == 255f && fleetShip.Spec.TotalCrew == 0f,
            $"an imported ship evaluated with game data has its design's crew: {withData.ImportedState?.DesignCost} {withData.Spec.TotalCrew}");
        var unknown = CampaignFleet.ToFleetShip(ship with { HullDesign = "hull", Tonnage = 1_000f, DesignInputs = null }, ShipCatalog.FromGameData(data), data: data)!;
        Assert(unknown.Spec.TotalCrew == 0f && unknown.ImportedState?.DesignCost is null,
            "without the saved design inputs there is no crew or price to work out");
        Assert(MathF.Abs(withData.Spec.SmokeCooldownMod - 0.8f) < 1e-5f,
            $"smoke cools down faster by the fitted technology's percentage ({withData.Spec.SmokeCooldownMod})");
        Assert(fleetShip.Spec.SmokeCooldownMod == 1f, "without game data the cooldown is unscaled");
        Assert(MathF.Abs(withData.Spec.PenetrationTech - 1.15f) < 1e-5f && fleetShip.Spec.PenetrationTech == 1f,
            $"an imported ship's penetration technology is the mean of its AP and HE bonuses ({withData.Spec.PenetrationTech})");

        // Without a saved technology list, the build year's technologies count, and later ones do not.
        var dated = UadCsvParser.ParseVanilla("technologies",
            ("@name,type,year,effect\nearly,a,1900,smoke_duration(20)\nlater,b,1910,smoke_duration(40)\n" +
             "future,c,1930,smoke_duration(400)\n").Select(c => (byte)c).ToArray(), "dated technologies");
        LoadedGameData With(params (string Name, CsvTable Table)[] tables) => new(
            tables.Concat(new (string Name, CsvTable Table)[] { ("parts", parts), ("shipTypes", types) }).ToDictionary(t => t.Name, t => t.Table),
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        float Smoke(SavedShip s, LoadedGameData d) => CampaignFleet.ToFleetShip(s, ShipCatalog.FromGameData(d), data: d)!.Spec.SmokeDurationMod;
        var yearData = With(("technologies", dated));
        var noInputs = ship with { HullDesign = "hull", Tonnage = 1_000f, YearBuilt = 1915, DesignInputs = null };
        Assert(MathF.Abs(Smoke(noInputs, yearData) - 1.6f) < 1e-5f, $"no saved inputs: the build year's technologies ({Smoke(noInputs, yearData)})");
        var noTechs = noInputs with { DesignInputs = ship.DesignInputs! with { Technologies = Array.Empty<string>() } };
        Assert(MathF.Abs(Smoke(noTechs, yearData) - 1.6f) < 1e-5f, "an empty technology list also falls back to the build year");
        Assert(Smoke(noInputs, With()) == 1f, "a missing technology table leaves smoke at its base duration");
        var harmful = UadCsvParser.ParseVanilla("technologies",
            "@name,type,year,effect\nbad,a,1900,smoke_duration(-250)\n"u8.ToArray(), "harmful technology");
        Assert(Smoke(noInputs, With(("technologies", harmful))) == 0f, "the multiplier never goes below zero");
    }

    private static void ProvincePopulation()
    {
        var players = UadCsvParser.ParseVanilla("players", "@name,nameUi\na,North\n"u8.ToArray(), "synthetic players");
        var provinces = UadCsvParser.ParseVanilla("provinces",
            "@name,controller,population,type\np,a,\"7,000\",home\n"u8.ToArray(), "synthetic provinces");
        var ports = UadCsvParser.ParseVanilla("ports",
            "@name,portСapacity\nport,101\n"u8.ToArray(), "synthetic ports");
        var data = new LoadedGameData(new Dictionary<string, CsvTable>
            { ["players"] = players, ["provinces"] = provinces, ["ports"] = ports },
            new ParamStore(new Dictionary<string, string> { ["population_max_lerp_factor"] = "2" }),
            Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var fields = new object?[35];
        fields[8] = new List<object?>
        {
            new List<object?> { "sea", new List<object?> { 1f, 2f, 3f }, new List<object?> { "p" } },
        };
        fields[9] = new List<object?> { new List<object?> { null, "p", "a", null, null, 0f, 130f, 30f, 0f } };
        fields[12] = new List<object?> { new List<object?> { null, "port", 0, 0, "p", 10f, 0, false, 4 } };
        var nation = Enumerable.Repeat<object?>(null, 60).ToList();
        nation[1] = "a";
        nation[20] = 1250f;
        nation[24] = 50f;
        nation[56] = 0.5f;
        fields[6] = new List<object?> { nation };
        var summary = new CampaignSaveSummary("none", fields.Length, 53, null, 1925,
            null, 0, false, false, 0, null, fields);
        var simulation = CampaignFactory.FromSave(CampaignSave.Read(summary), data, humanPlayerId: "a");
        Assert(simulation.Provinces.Single().Population == 10600, "population is 7000 × 1.5 + 130 − 30");
        Assert(simulation.Nations.Single().TechBudgetPercent == 50f, "the saved research budget is already a percentage");
        Assert(simulation.ImportedPorts.Single().EffectiveCapacity == 208, "port capacity includes year scaling, growth and damage");
        Assert(simulation.ImportedPorts.Single().SeaAreaId == "sea" &&
            simulation.ImportedSeaAreas.Single().VirtualCenter == new CampaignWorldPoint(1f, 2f, 3f),
            "the saved province membership binds the port to its sea area and retains the area center");
        Assert(MathF.Abs(simulation.Nations.Single().ImportedConstructionCapacity.GetValueOrDefault() - 1231.2f) < 0.001f,
            "construction capacity combines the rounded shipyard and home port contribution");
    }

    private static void NewCampaignGovernment()
    {
        var row = new Dictionary<string, string>
        {
            ["governmentTypeOnYear"] = "AbsoluteMonarchy, Democracy", ["yearForGovernmentType"] = "1890, 1911",
            ["percentParty"] = "5,10,20,25,40",
        };
        Assert(CampaignFactory.StartingGovernment(row, 1900) == 0 && CampaignFactory.StartingGovernment(row, 1911) == 2,
            "the last government whose year has come applies");
        Assert(CampaignFactory.StartingGovernment(row, 1880) is null, "no government before the first listed year");
        Assert(CampaignFactory.StartingGovernment(new Dictionary<string, string> { ["governmentTypeOnYear"] = "Fascism", ["yearForGovernmentType"] = "1890" }, 1900) is null,
            "an unknown government kind is not guessed");
        Assert(CampaignFactory.StartingMainParty(row) == 0, "the largest share, listed last, is the first party");
        Assert(CampaignFactory.StartingMainParty(new Dictionary<string, string> { ["percentParty"] = "60,10,10,10,10" }) == 4, "listed first, the last party");
        Assert(CampaignFactory.StartingMainParty(new Dictionary<string, string> { ["percentParty"] = "1,2" }) is null, "a short list is not read");

        var players = UadCsvParser.ParseVanilla("players", System.Text.Encoding.UTF8.GetBytes(
            "@name,nameUi,type,nation_base_income,governmentTypeOnYear,yearForGovernmentType,percentParty\n" +
            "a,Monarchy,major,0,AbsoluteMonarchy,1890,\"1,1,1,1,1\"\n" +
            "b,Republic,major,0,Democracy,1890,\"1,1,1,1,90\"\n" +
            "c,Unknown,major,0,,,\n"), "synthetic players");
        var provinces = UadCsvParser.ParseVanilla("provinces",
            "@name,controller,population,development\np,a,1000,2\nq,b,10,2\nr,c,1000,2\n"u8.ToArray(), "synthetic provinces");
        var governments = UadCsvParser.ParseVanilla("governmentMod",
            "@name,RegionDevelopmentMod,NavalBudgetMod,MilitaryPowerMod\nAbsoluteMonarchy,1.5,2,1\nNationalistsParty,3,0.5,1\n"u8.ToArray(),
            "synthetic governments");
        var data = new LoadedGameData(new Dictionary<string, CsvTable>
            { ["players"] = players, ["provinces"] = provinces, ["governmentMod"] = governments },
            new ParamStore(new Dictionary<string, string> { ["province_income"] = "1000", ["naval_budget_percent"] = "4" }),
            Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var sim = CampaignFactory.CreateFromData(data, 1890, "a");
        NationState N(string id) => sim.Nations.Single(n => n.Id == id);
        Assert(Math.Abs(N("a").StateBudget - 2 * 1000 * 1.5) < 1e-6, $"a monarchy's development modifier: {N("a").StateBudget}");
        Assert(Math.Abs(N("b").StateBudget - 2 * 1000 * 3) < 1e-6, $"a democracy takes its main party's modifier: {N("b").StateBudget}");
        Assert(Math.Abs(N("c").StateBudget - 2 * 1000) < 1e-6, "no government listed: neutral");
        // The share is the percentage times the government's naval modifier times 1 + a random budget base of -3 to 3 tenths.
        foreach (var (id, government) in new[] { ("a", 2.0), ("b", 0.5), ("c", 1.0) })
        {
            double steps = (N(id).ImportedNavalShareEstimate!.Value / (0.04 * government) - 1) / 0.1;
            Assert(Math.Abs(steps - Math.Round(steps)) < 1e-6 && Math.Abs(steps) <= 3 + 1e-9, $"{id}: naval share {N(id).ImportedNavalShareEstimate} is not a budget step");
        }
        // The army's allocation comes out of the state budget before the navy's share. A has 1,000 people on a 3,000
        // budget: per-capita factor 0.35 + 0.65 * 3000 / 1001000, conscription 1.5% of that, army 1000 * 0.35 * that,
        // costing 2000 a man at the small-population end (0.75); that exceeds the 55% cap. B has 10 people on 6,000.
        double perCapita = 0.35 + 0.65 * 6000 / 11000.0;
        double bArmy = 10 * 0.35 * 0.015 * perCapita * 2000 * (0.75 + 0.6 * (10 / 750_000_000.0));
        Assert(Math.Abs(N("a").ImportedAnnualArmyBudget - 0.55 * 3000) < 1e-6, $"a capped army: {N("a").ImportedAnnualArmyBudget}");
        Assert(Math.Abs(N("b").ImportedAnnualArmyBudget - bArmy) < 1e-6 * bArmy, $"b's army: {N("b").ImportedAnnualArmyBudget} vs {bArmy}");
        double share = N("a").ImportedNavalShareEstimate!.Value;
        double monthly = EconomyEngine.ComputeMonthlyBreakdown(N("a"), data.Params).MonthlyBudget;
        double growth = Math.Pow(1 + N("a").WealthGrowthForecast!.Value, 12);
        Assert(Math.Abs(monthly - (3000 * growth - 1650) / 12.0 * share) < 1e-6, $"the human's monthly budget nets out the army: {monthly}");

        // An imported save whose nation records carry no economy inputs keeps the plain share and no army estimate.
        var fields = new object?[35];
        fields[9] = new List<object?> { new List<object?> { null, "p", "a", null, null, 0f, 0f, 0f, 0f } };
        var shortRow = Enumerable.Repeat<object?>(null, 8).ToList();
        shortRow[1] = "a";
        shortRow[7] = 12345f;
        fields[6] = new List<object?> { shortRow };
        var importedSim = CampaignFactory.FromSave(CampaignSave.Read(new CampaignSaveSummary("none", fields.Length, 53, null, 1890,
            null, 0, false, false, 0, null, fields)), data, humanPlayerId: "a");
        var imported = importedSim.Nations.Single(n => n.Id == "a");
        Assert(Math.Abs(imported.Cash - 12345) < 1e-3, $"a saved nation keeps its saved cash: {imported.Cash}");
        var absent = importedSim.Nations.Single(n => n.Id == "b");
        Assert(absent.Cash > 0 && Math.Abs(absent.Cash - absent.StateBudget * 0.05) <= 0.3 * absent.StateBudget * 0.05 + 1e-6,
            $"a nation missing from the save keeps a generated starting cash: {absent.Cash}");
        Assert(absent.WealthGrowthForecast is null, "nor does a nation missing from the save take a wealth-growth forecast");
        Assert(imported.ImportedNavalShareEstimate is null && imported.ImportedAnnualArmyBudget == 0 && imported.WealthGrowthForecast is null,
            "an import without economy inputs does not take the new-game estimates");
        Assert(Math.Abs(imported.StateBudget - 2 * 1000) < 1e-6, $"nor the new-game government's income: {imported.StateBudget}");
        Assert(Math.Abs(EconomyEngine.ComputeMonthlyBreakdown(imported, data.Params).MonthlyBudget - 2000 / 12.0 * 0.04) < 1e-6,
            "its monthly budget is the plain share of the neutral budget");

        // The budget settings are drawn from the campaign seed in table order.
        var draw = new Random(42);
        var expected = new[] { "a", "b", "c" }.ToDictionary(id => id, _ => draw.Next(-3, 4));
        var seeded = CampaignFactory.CreateFromData(data, 1890, "a", seed: 42);
        foreach (var (id, government) in new[] { ("a", 2.0), ("b", 0.5), ("c", 1.0) })
        {
            double seededShare = seeded.Nations.Single(n => n.Id == id).ImportedNavalShareEstimate!.Value;
            Assert(Math.Abs(seededShare - (1 + expected[id] * 0.1) * 0.04 * government) < 1e-7, $"{id}: share {seededShare} for budget setting {expected[id]}");
        }

        var bases = new HashSet<long>();
        for (int seed = 0; seed < 60; seed++)
        {
            var n = CampaignFactory.CreateFromData(data, 1890, "a", seed: seed).Nations.Single(x => x.Id == "c");
            bases.Add((long)Math.Round((n.ImportedNavalShareEstimate!.Value / 0.04 - 1) / 0.1));
        }
        Assert(bases.SetEquals(new long[] { -3, -2, -1, 0, 1, 2, 3 }), $"budget bases span -3 to 3: {string.Join(",", bases.OrderBy(b => b))}");
    }

    private static void NewCampaignWealthGrowth()
    {
        var p = new ParamStore(new Dictionary<string, string>());
        string[] byDecade = { "0.001", " 0.002", "0.003" };
        // Desired growth: wealth_growth 1% times a random 0.7 to 1.3, the GDP modifier and a factor falling from 1 at
        // no budget to 0.4 at 5e12, plus the starting-year term chosen by decade from 1890.
        Assert(Math.Abs(CampaignFactory.StartingWealthGrowth(0, 1, byDecade, 1890, 0, p) - (0.01 + 0.001)) < 1e-9, "1890: the first decade");
        Assert(Math.Abs(CampaignFactory.StartingWealthGrowth(0, 1, byDecade, 1880, 0, p) - 0.011) < 1e-9, "before 1890: still the first");
        Assert(Math.Abs(CampaignFactory.StartingWealthGrowth(0, 1, byDecade, 1899, 0, p) - 0.011) < 1e-9, "1899: still the first");
        Assert(Math.Abs(CampaignFactory.StartingWealthGrowth(0, 1, byDecade, 1900, 0, p) - 0.012) < 1e-9, "1900: the second");
        Assert(Math.Abs(CampaignFactory.StartingWealthGrowth(0, 1, byDecade, 1909, 0, p) - 0.012) < 1e-9, "1909: the second");
        Assert(Math.Abs(CampaignFactory.StartingWealthGrowth(0, 1, byDecade, 1930, 0, p) - 0.013) < 1e-9, "past the list: the last");
        Assert(Math.Abs(CampaignFactory.StartingWealthGrowth(2.5e12, 2, byDecade, 1890, 0, p) - (0.01 * 2 * 0.7 + 0.001)) < 1e-9, "budget and government");
        Assert(Math.Abs(CampaignFactory.StartingWealthGrowth(1e13, 1, byDecade, 1890, 0, p) - (0.004 + 0.001)) < 1e-9, "the budget factor stops at 0.4");
        Assert(Math.Abs(CampaignFactory.StartingWealthGrowth(0, 1, byDecade, 1890, 1, p) - (0.013 + 0.001)) < 1e-9 &&
            Math.Abs(CampaignFactory.StartingWealthGrowth(0, 1, byDecade, 1890, -5, p) - (0.007 + 0.001)) < 1e-9, "the roll moves 30% either way, clamped");
        Assert(Math.Abs(CampaignFactory.StartingWealthGrowth(0, 1, Array.Empty<string>(), 1890, 0,
            new ParamStore(new Dictionary<string, string> { ["wealth_growth"] = "0.02" })) - 0.02) < 1e-9, "no starting-year list, and the parameter");

        var players = UadCsvParser.ParseVanilla("players", System.Text.Encoding.UTF8.GetBytes(
            "@name,nameUi,type,nation_base_income,governmentTypeOnYear,yearForGovernmentType,percentParty,startingyear_growth_mod\n" +
            "a,Monarchy,major,1000,AbsoluteMonarchy,1890,\"1,1,1,1,1\",\"0.001, 0.002\"\n" +
            "b,Plain,major,1000,,,,\n"), "synthetic players");
        var governments = UadCsvParser.ParseVanilla("governmentMod",
            "@name,GDPGrowthMod\nAbsoluteMonarchy,0.5\n"u8.ToArray(), "synthetic governments");
        var data = new LoadedGameData(new Dictionary<string, CsvTable> { ["players"] = players, ["governmentMod"] = governments },
            p, Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var sim = CampaignFactory.CreateFromData(data, 1900, "a", seed: 9);
        var roll = new Random(unchecked(9 * 17 + 3));
        foreach (var (id, gdp, decade) in new[] { ("a", 0.5, 0.002), ("b", 1.0, 0.0) })
        {
            var nation = sim.Nations.Single(n => n.Id == id);
            double expected = CampaignFactory.StartingWealthGrowth(nation.StateBudget, gdp,
                id == "a" ? new[] { "0.001", "0.002" } : Array.Empty<string>(), 1900, roll.NextDouble() * 2 - 1, p);
            Assert(nation.WealthGrowthForecast is double g && Math.Abs(g - expected) < 1e-12 && Math.Abs(g - decade) > 0.003,
                $"{id}: forecast {nation.WealthGrowthForecast} vs {expected}");
            double monthly = EconomyEngine.ComputeMonthlyBreakdown(nation, p).MonthlyBudget;
            double share = nation.ImportedNavalShareEstimate!.Value;
            double grown = (nation.StateBudget * Math.Pow(1 + expected, 12) - nation.ImportedAnnualArmyBudget) / 12 * share;
            Assert(nation.ImportedAnnualArmyBudget < nation.StateBudget && Math.Abs(monthly - grown) < 1e-9 * Math.Abs(grown), $"{id}: a year of growth on the budget");
        }

        var folder = Directory.CreateTempSubdirectory("openuad-wealth-");
        try
        {
            string path = Path.Combine(folder.FullName, "wealth.openuad");
            OpenUadCampaignSave.Write(path, sim);
            var loaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
            Assert(loaded.Nations.Single(n => n.Id == "a").WealthGrowthForecast == sim.Nations.Single(n => n.Id == "a").WealthGrowthForecast,
                "the forecast survives a save");
        }
        finally { folder.Delete(true); }
    }

    private static void MinorAlliances()
    {
        var players = UadCsvParser.ParseVanilla("players", System.Text.Encoding.UTF8.GetBytes(
            "@name,enabled,nameUi,type,liked,nation_base_income\n" +
            "a,,North,major,\"m\",0\n" +
            "b,,South,major,,0\n" +
            "m,,Harbour,medium,\"a, b\",0\n" +
            "n,,Inland,medium,,0\n" +
            "o,0,Gone,medium,,0\n" +
            "x,,Tiny,minor,,0\n"), "synthetic players");
        var provinces = UadCsvParser.ParseVanilla("provinces",
            "@name,controller,population,development\np,a,1000,2\nq,b,1000,2\nr,m,1000,3\ns,m,1000,2\nt,n,1000,4\nu,o,1000,1\n"u8.ToArray(),
            "synthetic provinces");
        var ports = UadCsvParser.ParseVanilla("ports",
            "@name,enabled,province\nharbour,,s\nclosed,0,t\n"u8.ToArray(), "synthetic ports");
        CampaignSimulation Create(params (string Key, string Value)[] extra)
        {
            var values = new Dictionary<string, string> { ["province_income"] = "1000", ["medium_nation_province_income_percent"] = "0.1" };
            foreach (var (key, value) in extra) values[key] = value;
            var data = new LoadedGameData(new Dictionary<string, CsvTable>
                { ["players"] = players, ["provinces"] = provinces, ["ports"] = ports },
                new ParamStore(values), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
            return CampaignFactory.CreateFromData(data, 1890, "a");
        }

        var sim = Create(("minor_ally_event_chance_base", "1"));
        Assert(sim.MinorNations.Select(m => m.Id).SequenceEqual(new[] { "m", "n" }), "enabled medium nations that are not simulated are kept");
        var harbour = sim.MinorNations[0];
        Assert(Math.Abs(harbour.ProvinceIncome - 5000) < 1e-6 && harbour.HasPorts && !sim.MinorNations[1].HasPorts,
            $"income from development and ports from enabled port rows: {harbour.ProvinceIncome}");
        Assert(sim.Nations.Single(n => n.Id == "a").LikedNations.SequenceEqual(new[] { "m" }), "a nation's own liked list");

        var control = Create(("minor_ally_event_chance_base", "1"), ("medium_nation_province_income_percent", "0"));
        sim.NextTurn();
        control.NextTurn();
        Assert(sim.MinorAlliances.Count == 1 && sim.MinorAlliances[0] is { Minor: "m", FormedTurn: 1 } alliance,
            "a certain chance allies the minor with a port, and only it");
        var ally = sim.Nations.Single(n => n.Id == sim.MinorAlliances[0].Major);
        double gained = ally.StateBudget - control.Nations.Single(n => n.Id == ally.Id).StateBudget;
        Assert(Math.Abs(gained - 500) < 1e-3 && Math.Abs(sim.MinorAlliances[0].BudgetShare - gained) < 1e-6,
            $"the major gains a tenth of the minor's province income: {gained}");
        var other = sim.Nations.Single(n => n.Id != ally.Id);
        Assert(other.StateBudget == control.Nations.Single(n => n.Id == other.Id).StateBudget, "the other major gains nothing");

        var folder = Directory.CreateTempSubdirectory("openuad-minor-");
        try
        {
            string path = Path.Combine(folder.FullName, "minor.openuad");
            OpenUadCampaignSave.Write(path, sim);
            var loaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
            Assert(loaded.MinorNations.SequenceEqual(sim.MinorNations) && loaded.MinorAlliances.SequenceEqual(sim.MinorAlliances) &&
                loaded.Nations.Single(n => n.Id == "a").LikedNations.SequenceEqual(new[] { "m" }), "minor alliances survive a save");
            // A loaded campaign rolls exactly as the original would have: both lapse and re-form alike.
            var original = Create(("minor_ally_event_chance_base", "0.5"), ("minor_ally_depart_chance", "0.5"));
            original.NextTurn();
            OpenUadCampaignSave.Write(path, original);
            var twin = original;
            loaded = OpenUadCampaignSave.Read(path, original.Params, original.BattleRules);
            foreach (var campaign in new[] { loaded, twin }) foreach (var n in campaign.Nations) n.Unrest = 60f;
            for (int turn = 0; turn < 20; turn++)
            {
                loaded.NextTurn();
                twin.NextTurn();
            }
            Assert(loaded.MinorAlliances.SequenceEqual(twin.MinorAlliances) &&
                loaded.Nations.Select(n => n.StateBudget).SequenceEqual(twin.Nations.Select(n => n.StateBudget)),
                "a loaded campaign keeps rolling deterministically");
        }
        finally { folder.Delete(true); }

        // Unrest at its limit ends the alliance at once and takes the income away.
        double before = ally.StateBudget;
        ally.Unrest = 100f;
        sim.NextTurn();
        Assert(sim.MinorAlliances.Count == 0, "the alliance lapses in full unrest");
        Assert(ally.StateBudget < before - 400, $"the income goes with it: {before} -> {ally.StateBudget}");

        // A liked minor joins only the major that likes it when the base chance is nil.
        var liked = Create(("minor_ally_event_chance_base", "0"));
        for (int turn = 0; turn < 24 && liked.MinorAlliances.Count == 0; turn++) liked.NextTurn();
        Assert(liked.MinorAlliances.Count == 1 && liked.MinorAlliances[0].Major == "a", "only the liking major wins the minor");

        // After a year, unrest above half lets it leave at the departure chance.
        var depart = Create(("minor_ally_event_chance_base", "1"), ("minor_ally_depart_chance", "1"));
        depart.NextTurn();
        foreach (var nation in depart.Nations) nation.Unrest = 60f;
        for (int turn = 0; turn < 11; turn++) depart.NextTurn();
        Assert(depart.MinorAlliances.Count == 1 && depart.MinorAlliances[0].FormedTurn == 1, "it stays for eleven months");
        depart.NextTurn();
        Assert(depart.MinorAlliances.Count == 0, "twelve months on it leaves at a certain departure chance");
        foreach (var nation in depart.Nations) nation.Unrest = 50f;
        depart.NextTurn();
        Assert(depart.MinorAlliances.Count == 1 && depart.MinorAlliances[0].FormedTurn == 14, "it may join again the next month");
        for (int turn = 0; turn < 14; turn++) depart.NextTurn();
        Assert(depart.MinorAlliances.Count == 1 && depart.MinorAlliances[0].FormedTurn == 14, "unrest of half or less keeps it");
    }

    private static void MinorAllyIncome()
    {
        var players = UadCsvParser.ParseVanilla("players",
            "@name,nameUi,nation_base_income\na,North,0\nm,Minor,5000000\nb,Other,0\n"u8.ToArray(), "synthetic players");
        var provinces = UadCsvParser.ParseVanilla("provinces",
            "@name,controller,population,type,development\np,a,1000,home,2\nq,m,1000,home,3\nr,b,1000,home,4\n"u8.ToArray(),
            "synthetic provinces");
        var governments = UadCsvParser.ParseVanilla("governmentMod",
            "@name,RegionDevelopmentMod,NavalBudgetMod,MilitaryPowerMod\nAbsoluteMonarchy,1,1,1\nNationalistsParty,2,1,1\n"u8.ToArray(),
            "synthetic governments");
        var data = new LoadedGameData(new Dictionary<string, CsvTable>
            { ["players"] = players, ["provinces"] = provinces, ["governmentMod"] = governments },
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        double Income(bool allied, string id)
        {
            var fields = new object?[35];
            fields[9] = new List<object?>
            {
                new List<object?> { null, "p", "a", null, null, 0f, 0f, 0f, 0f },
                new List<object?> { null, "q", "m", null, null, 0f, 0f, 0f, 0f },
                new List<object?> { null, "r", "b", null, null, 0f, 0f, 0f, 0f }
            };
            List<object?> Nation(string name, bool major, int government)
            {
                var row = Enumerable.Repeat<object?>(null, 60).ToList();
                row[1] = name;
                row[4] = major;
                row[10] = government;
                row[11] = 0;
                return row;
            }
            fields[6] = new List<object?> { Nation("a", true, 0), Nation("m", false, 2), Nation("b", true, 0) };
            if (allied)
            {
                // A repeated row, a self-alliance and an alliance with another major add nothing more.
                fields[16] = new List<object?>
                {
                    new List<object?> { null, "a", "m", null, 0 }, new List<object?> { null, "a", "m", null, 0 },
                    new List<object?> { null, "a", "a", null, 0 }, new List<object?> { null, "a", "b", null, 0 },
                    new List<object?> { null, "m", "a", null, 0 }
                };
            }
            var summary = new CampaignSaveSummary("none", fields.Length, 53, null, 1925,
                null, 0, false, false, 0, null, fields);
            var simulation = CampaignFactory.FromSave(CampaignSave.Read(summary), data, humanPlayerId: "a");
            return simulation.Nations.Single(n => n.Id == id).ImportedAnnualIncomeEstimate ?? 0;
        }
        // 1925 is halfway to the formula ceiling, so the default year scale is 1 + 3 × 0.5.
        const double yearScale = 2.5;
        double minorProvinces = 3 * 1_000_000.0 * 2 * yearScale;
        Assert(Math.Abs(Income(true, "m") - Income(false, "m")) < 1e-6, "the minor's own income is unchanged");
        Assert(Math.Abs(Income(true, "b") - Income(false, "b")) < 1e-6, "an unrelated major is unchanged");
        double gain = Income(true, "a") - Income(false, "a");
        Assert(Math.Abs(gain - 0.1 * minorProvinces * yearScale) < minorProvinces * 1e-6,
            "the major gains a tenth of the minor's province income, inside the year scale");
    }

    private static void RelationFlags()
    {
        var fields = new object?[35];
        fields[6] = new List<object?>();
        fields[15] = new List<object?>
        {
            new List<object?> { null, "a", "b", 100f, true },
            new List<object?> { null, "a", "c", -100f, false, null, 75f, 20f },
            new List<object?> { null, "b", "c", -99.99f, false }
        };
        var summary = new CampaignSaveSummary("none", fields.Length, 53, null, 1900,
            null, 0, false, false, 0, null, fields);
        var relations = CampaignSave.Read(summary).Relations;
        Assert(relations[0].IsAlliance && !relations[0].AtWar, "an alliance is peaceful");
        Assert(!relations[1].IsAlliance && relations[1].AtWar, "the war score is exact");
        Assert(relations[1].VictoryPointsA == 75f && relations[1].VictoryPointsB == 20f,
            "scores belong to their respective sides");
        Assert(!relations[2].AtWar, "near-war tension is peaceful");
    }

    private static void RealSave()
    {
        string? savePath = FindSave();
        if (savePath is null) return; // Local copies only.
        byte[] saveHashBefore = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(savePath));
        var summary = UadSaveReader.ReadFile(savePath);
        var saved = CampaignSave.Read(summary);
        Assert(saved.StartYear == 1900, $"start year {saved.StartYear}");
        Assert(saved.Nations.Count >= 8, $"expected the major nations, got {saved.Nations.Count}");
        Assert(saved.Nations.Any(n => n.Name == "china"), "the Chinese Empire save has china");
        Assert(saved.Nations.All(n => double.IsFinite(n.Cash)), "cash must be finite");
        Assert(saved.Nations.First(n => n.Name == "britain").Cash > 1_000_000_000, "Britain is the richest in the save");

        var tables = LoadVanillaTables();
        if (tables is null) return;

        // The save's province owners must match the shipped table's controller column for the same decade.
        if (tables.GetTable("provinces") is { } provincesTable && DecadeColumn(saved.StartYear) is { } column)
        {
            int matched = 0, mismatched = 0;
            foreach (var province in saved.Provinces)
            {
                if (!provincesTable.Rows.TryGetValue(province.Name, out var row)) continue;
                string expected = row.GetValueOrDefault(column, "").Trim();
                if (expected.Length == 0) continue;
                if (province.Owner == expected) matched++;
                else mismatched++;
            }
            Console.WriteLine($"  province owners: {matched} match the save, {mismatched} differ");
            Assert(mismatched == 0, $"{mismatched} provinces disagree with controller column {column}");
            // Most provinces are unowned in the table; every province that names a controller must agree.
            Assert(matched >= 100, $"expected the owned provinces, matched only {matched}");
        }
        var sim = CampaignFactory.CreateFromData(tables, saved.StartYear, "china", CampaignDifficulty.Normal);
        var paired = saved.Nations
            .Where(n => n.Cash > 0)
            .Select(n => (Saved: n.Cash, Ours: sim.Nations.FirstOrDefault(m => m.Id == n.Name)?.Cash))
            .Where(p => p.Ours is not null)
            .Select(p => (p.Saved, Ours: p.Ours!.Value))
            .OrderByDescending(p => p.Saved)
            .ToList();
        foreach (var (savedCash, ourCash) in paired.Take(10))
            Console.WriteLine($"  save={savedCash,15:N0}  ours={ourCash,15:N0}");

        // Ships: every nation owns warships, and the records carry class, tonnage and armour.
        Assert(saved.Ships.Count >= 1000, $"expected the whole fleet, got {saved.Ships.Count}");
        var byNation = saved.Ships.GroupBy(s => s.Nation).ToDictionary(g => g.Key, g => g.Count());
        Console.WriteLine($"  ships: {saved.Ships.Count} total, britain {byNation.GetValueOrDefault("britain")}, china {byNation.GetValueOrDefault("china")}");
        Assert(byNation.GetValueOrDefault("britain") > 100 && byNation.GetValueOrDefault("china") > 50, "major nations own fleets");
        Assert(saved.Ships.All(s => s.Tonnage >= 0f), "tonnage must be readable");
        var battleship = saved.Ships.First(s => s.ShipClass == "bb" && s.Armor.Count > 0);
        Assert(battleship.Armor.Values.Any(mm => mm > 100f), $"{battleship.Name} should have thick armour");

        // Fleets: saved ships become battle-ready ships through the catalog.
        var catalog = ShipCatalog.FromGameData(tables);
        var torpedo = TorpedoTech.ForYear(tables, saved.StartYear);
        var chinese = CampaignFleet.FleetOf(saved, "china", catalog, torpedo);
        var british = CampaignFleet.FleetOf(saved, "britain", catalog, torpedo);
        Console.WriteLine($"  battle-ready fleets: china {chinese.Count} of {byNation.GetValueOrDefault("china")}, britain {british.Count} of {byNation.GetValueOrDefault("britain")}");
        Assert(chinese.Count >= 20 && british.Count >= 20, "most saved ships should become fleet ships");
        var savedBattleship = chinese.First(s => s.ShipClass == "bb");
        Console.WriteLine($"  {savedBattleship.Name}: {savedBattleship.Spec.Tonnage:N0} t, {savedBattleship.Spec.Length:F0} m, " +
            $"{savedBattleship.Spec.Guns.Count} guns, belt {savedBattleship.Spec.Armor.BeltInches:F1} in");
        Assert(savedBattleship.Spec.Guns.Count >= 4, $"{savedBattleship.Name} should carry several guns");
        Assert(savedBattleship.Spec.Armor.BeltInches > 1f, $"{savedBattleship.Name} should have belt armour");

        var rules = new BattleRules(tables.Params, PenetrationTable.FromGameData(tables));
        var result = BattleResolver.Resolve(rules, chinese.Where(s => s.ShipClass == "bb").Take(1).ToList(),
            british.Where(s => s.ShipClass == "bb").Take(1).ToList(), 6000f, 11, maxSeconds: 1800f);
        Console.WriteLine($"  save fleet battle: winner={result.Winner} after {result.Duration:F0}s, sunk {result.Sunk.Count()}, " +
            $"damage {string.Join("/", result.Ships.Select(s => s.DamageTaken.ToString("F0")))}");
        Assert(result.Ships.Count == 2, "both saved ships must fight");
        Assert(result.Ships.All(s => s.DamageTaken > 0f), "both saved ships must take damage");

        // Continuing the real campaign: the save's state overrides the table baseline.
        var continued = CampaignFactory.FromSave(saved, tables, catalog, humanPlayerId: "china");
        continued.BattleRules = rules;
        Assert(continued.StartYear == saved.StartYear && continued.CurrentTurn == saved.Turn, "the saved date must be restored");
        foreach (var nation in continued.Nations)
        {
            var progress = saved.Nations.FirstOrDefault(row => row.Name == nation.Id)?.ResearchProgress;
            if (progress is null) continue;
            foreach (var tech in nation.Technologies)
                if (progress.TryGetValue(tech.Id, out float expected))
                    Assert(tech.Progress == expected, $"saved research progress must be restored for {nation.Id}/{tech.Id}");
        }
        var china = continued.Nations.First(n => n.Id == "china");
        Assert(Math.Abs(china.Cash - saved.Nations.First(n => n.Name == "china").Cash) < 1.0, "the saved cash must be restored");
        foreach (var savedNation in saved.Nations)
        {
            var importedNation = continued.Nations.FirstOrDefault(n => n.Id == savedNation.Name);
            if (importedNation is null) continue;
            Assert(Math.Abs(importedNation.Reputation - savedNation.Reputation) < 1e-3f &&
                Math.Abs(importedNation.Respect - savedNation.Respect) < 1e-3f,
                $"imported reputation/respect preserved for {savedNation.Name}");
        }
        Assert(china.Fleet.Count == chinese.Count, $"the saved fleet must load, {china.Fleet.Count} of {chinese.Count}");
        Assert(china.Fleet.All(s => !string.IsNullOrEmpty(s.HullPartName)), "imported ships must retain HullPartName for prefab rendering");
        Assert(china.Fleet.Any(s => s.SavedParts is { Count: > 0 }), "imported ships must retain SavedParts for exact prefab placement");
        var savedRelation = saved.Relations.First(r => (r.NationA == "japan" && r.NationB == "russia") || (r.NationA == "russia" && r.NationB == "japan"));
        var ourRelation = continued.Relations.First(r => (r.NationA == "japan" && r.NationB == "russia") || (r.NationA == "russia" && r.NationB == "japan"));
        Assert(Math.Abs(ourRelation.Tension - savedRelation.Score) < 1e-3f && ourRelation.AtWar == savedRelation.AtWar, "the saved relation must be restored");
        var continuedSummary = continued.NextTurn();
        Console.WriteLine($"  continued campaign: turn {continued.CurrentTurn}, {continuedSummary.Nations.Count} nations, cash {continued.Nations.First(n => n.Id == "china").Cash:N0}");
        Assert(double.IsFinite(continued.Nations.First(n => n.Id == "china").Cash), "cash must stay finite after a turn");

        // Saving a continued vanilla import as a new .openuad file must round-trip cleanly without touching the original.
        string roundtripDir = Directory.CreateTempSubdirectory("openuad-vanilla-save").FullName;
        try
        {
            string outPath = Path.Combine(roundtripDir, "imported.openuad");
            OpenUadCampaignSave.Write(outPath, continued);
            var reopened = OpenUadCampaignSave.Read(outPath, continued.Params, continued.BattleRules);
            AssertCampaignParity(continued, reopened, "vanilla import reload");
        }
        finally
        {
            Directory.Delete(roundtripDir, recursive: true);
        }
        byte[] saveHashAfter = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(savePath));
        Assert(saveHashBefore.SequenceEqual(saveHashAfter), "loading and continuing a vanilla save must never modify the original file");

        // Relations: the save stores the relationMatrix score for the start decade with its sign.
        int compared = 0;
        foreach (var relation in saved.Relations)
        {
            string a = string.CompareOrdinal(relation.NationA, relation.NationB) < 0 ? relation.NationA : relation.NationB;
            string b = a == relation.NationA ? relation.NationB : relation.NationA;
            var mine = sim.Relations.FirstOrDefault(r => r.NationA == a && r.NationB == b);
            if (mine is null) continue;
            compared++;
            Assert(Math.Abs(mine.Tension - relation.Score) < 1e-3f,
                $"{a}-{b}: our relation {mine.Tension} differs from the save's {relation.Score}");
            Assert(mine.AtWar == relation.AtWar, $"{a}-{b}: war flag differs");
        }
        Console.WriteLine($"  relations compared: {compared}");
        Assert(compared >= 40, $"expected the save's major-nation relations, compared {compared}");

        // Research: the save's completed technologies must be exactly the ones our year rule completes,
        // apart from the special "start" row that has no year.
        var savedChina = saved.Nations.First(n => n.Name == "china");
        var ourChina = sim.Nations.First(n => n.Id == "china");
        var ourResearched = ourChina.Technologies.Where(t => t.IsResearched).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var savedResearched = savedChina.ResearchedTechs.Where(t => t != "start").ToHashSet(StringComparer.Ordinal);
        Console.WriteLine($"  researched: save={savedResearched.Count} ours={ourResearched.Count} " +
            $"onlySave={savedResearched.Except(ourResearched).Count()} onlyOurs={ourResearched.Except(savedResearched).Count()}");
        Assert(savedResearched.SetEquals(ourResearched), "the initial researched technologies must match the save exactly");

        Assert(paired.Count >= 6, $"expected several major nations in both, got {paired.Count}");
        double rho = Spearman(paired.Select(p => p.Saved).ToList(), paired.Select(p => p.Ours).ToList());
        Console.WriteLine($"  Spearman rank correlation of starting cash: {rho:F3}");
        // The economy's exact scale is open, but the relative order of the major nations should hold.
        Assert(rho >= 0.7, $"our starting-cash ranking correlates {rho:F2} with the save, expected at least 0.7");
        // Nation cash is in the same broad range (within an order of magnitude).
        foreach (var (savedCash, ourCash) in paired)
            Assert(ourCash > savedCash / 10 && ourCash < savedCash * 10,
                $"our cash {ourCash:N0} is not within an order of magnitude of the saved {savedCash:N0}");
    }

    /// <summary>Soak: a fresh campaign runs sixty turns with battles auto-resolved, then saves, reloads and continues.</summary>
    private static void SoakTurns()
    {
        // Missing fixtures throw BattleFixtures.Unavailable, which the runner reports as a skip.
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var sim = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal);
        // Battles only resolve when the campaign carries battle rules; CreateFromData does not set them.
        sim.BattleRules = new BattleRules(data.Params, PenetrationTable.FromGameData(data));

        // Pre-game preparation years (§21) populate major nations' starting fleets; live AI shipbuilding continues in play.
        int prewarmed = sim.GenerateStartingFleets(data, catalog, maxShipsPerNation: 10);
        sim.ConfigureAiShipbuilding(data, catalog, maxShipsPerNation: 14, maxConcurrentBuilds: 2);
        int startShips = sim.Nations.Sum(n => n.Fleet.Count);
        Assert(prewarmed > 0 && startShips > 0, $"expected starting fleets from pre-warm, got ordered={prewarmed} afloat={startShips}");
        Console.WriteLine($"  pre-warm fleets: {startShips} ships afloat ({prewarmed} ordered)");

        int battles = 0;
        for (int turn = 1; turn <= 60; turn++)
        {
            var summary = sim.NextTurn();
            Assert(summary.Turn == sim.CurrentTurn, $"the turn summary says {summary.Turn} but the campaign is on {sim.CurrentTurn}");
            battles += summary.Battles.Count;
            if (turn % 15 == 0)
            {
                int wars = sim.Relations.Count(r => r.AtWar);
                int deployable = sim.Nations.Sum(n => n.Fleet.Count(s => sim.IsDeployable(s)));
                Console.WriteLine($"  turn {turn} ({summary.Year}-{summary.Month:00}): wars {wars}, deployable ships {deployable}, battles so far {battles}");
            }
        }
        Console.WriteLine($"  sixty turns complete: {battles} fleet battles auto-resolved");

        string folder = Directory.CreateTempSubdirectory("openuad-soak").FullName;
        try
        {
            string path = Path.Combine(folder, "soak.openuad");
            OpenUadCampaignSave.Write(path, sim);
            var reloaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
            reloaded.ConfigureAiShipbuilding(data, catalog, maxShipsPerNation: 14, maxConcurrentBuilds: 2);

            var (cashDrift, budgetDrift, techDrift, popDrift, tensionDrift) = AssertCampaignParity(sim, reloaded, "reload");

            // The reloaded campaign must re-serialise to the same bytes: nothing hidden was lost.
            string again = Path.Combine(folder, "soak-again.openuad");
            OpenUadCampaignSave.Write(again, reloaded);
            Assert(File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(again)),
                "the reloaded campaign re-serialises to different bytes");

            // Both sides continue one turn: the seeded draw sequence must stay in lockstep.
            var before = sim.NextTurn();
            var after = reloaded.NextTurn();
            Assert(after.Turn == before.Turn, $"the continued turns diverge: {after.Turn} vs {before.Turn}");
            var (cCash, cBudget, cTech, cPop, cTension) = AssertCampaignParity(sim, reloaded, "continued reload");
            Console.WriteLine(
                $"  save/reload parity: turn {sim.CurrentTurn}, " +
                $"cash {cashDrift:E1}/{cCash:E1}, budget {budgetDrift:E1}/{cBudget:E1}, " +
                $"tech {techDrift:E1}/{cTech:E1}, pop {popDrift:E1}/{cPop:E1}, tension {tensionDrift:E1}/{cTension:E1}, " +
                "re-serialization byte-identical");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static (double Cash, double Budget, double Tech, double Pop, double Tension) AssertCampaignParity(
        CampaignSimulation expected, CampaignSimulation actual, string stage)
    {
        Assert(actual.CurrentTurn == expected.CurrentTurn,
            $"the {stage} landed on turn {actual.CurrentTurn}, expected {expected.CurrentTurn}");
        Assert(actual.Nations.Count == expected.Nations.Count,
            $"the {stage} has {actual.Nations.Count} nations, expected {expected.Nations.Count}");

        var actualNations = actual.Nations.ToDictionary(n => n.Id, StringComparer.Ordinal);
        double cashDrift = 0, budgetDrift = 0, techDrift = 0;
        foreach (var nation in expected.Nations)
        {
            Assert(actualNations.TryGetValue(nation.Id, out var twin),
                $"the {stage} lost nation {nation.Id}");
            cashDrift = Math.Max(cashDrift, Math.Abs(nation.Cash - twin!.Cash));
            budgetDrift = Math.Max(budgetDrift, Math.Abs(nation.StateBudget - twin.StateBudget));
            Assert(twin.Fleet.Count == nation.Fleet.Count,
                $"the {stage} nation {nation.Id} has {twin.Fleet.Count} ships, expected {nation.Fleet.Count}");
            Assert(twin.Technologies.Count == nation.Technologies.Count,
                $"the {stage} nation {nation.Id} has {twin.Technologies.Count} technologies, expected {nation.Technologies.Count}");
            var twinTechs = twin.Technologies.ToDictionary(t => t.Id, StringComparer.Ordinal);
            foreach (var tech in nation.Technologies)
            {
                Assert(twinTechs.TryGetValue(tech.Id, out var twinTech),
                    $"the {stage} nation {nation.Id} lost technology {tech.Id}");
                techDrift = Math.Max(techDrift, Math.Abs(tech.Progress - twinTech!.Progress));
            }
        }
        Assert(cashDrift <= 1e-6, $"cash drifted by {cashDrift:N3} at {stage}");
        Assert(budgetDrift <= 1e-6, $"state budget drifted by {budgetDrift:N3} at {stage}");
        Assert(techDrift <= 1e-5, $"technology progress drifted by {techDrift:N5} at {stage}");

        Assert(actual.Provinces.Count == expected.Provinces.Count,
            $"the {stage} has {actual.Provinces.Count} provinces, expected {expected.Provinces.Count}");
        var actualProvinces = actual.Provinces.ToDictionary(p => p.Id, StringComparer.Ordinal);
        double popDrift = 0;
        foreach (var province in expected.Provinces)
        {
            Assert(actualProvinces.TryGetValue(province.Id, out var twinProv),
                $"the {stage} lost province {province.Id}");
            Assert(twinProv!.ControllerId == province.ControllerId,
                $"the {stage} province {province.Id} controller is {twinProv.ControllerId}, expected {province.ControllerId}");
            popDrift = Math.Max(popDrift, Math.Abs(province.Population - twinProv.Population));
        }
        Assert(popDrift <= 1e-6, $"province population drifted by {popDrift:N3} at {stage}");

        static (string, string) PairKey(DiplomaticRelation r) =>
            string.CompareOrdinal(r.NationA, r.NationB) <= 0 ? (r.NationA, r.NationB) : (r.NationB, r.NationA);

        Assert(actual.Relations.Count == expected.Relations.Count,
            $"the {stage} has {actual.Relations.Count} relations, expected {expected.Relations.Count}");
        var actualRelations = actual.Relations.ToDictionary(PairKey);
        double tensionDrift = 0;
        foreach (var rel in expected.Relations)
        {
            var key = PairKey(rel);
            Assert(actualRelations.TryGetValue(key, out var twinRel),
                $"the {stage} lost relation {key.Item1}/{key.Item2}");
            Assert(twinRel!.AtWar == rel.AtWar,
                $"the {stage} relation {key.Item1}/{key.Item2} AtWar is {twinRel.AtWar}, expected {rel.AtWar}");
            tensionDrift = Math.Max(tensionDrift, Math.Abs(rel.Tension - twinRel.Tension));
        }
        Assert(tensionDrift <= 1e-5, $"relation tension drifted by {tensionDrift:N5} at {stage}");

        return (cashDrift, budgetDrift, techDrift, popDrift, tensionDrift);
    }

    private static string? DecadeColumn(int year) => year switch
    {
        < 1895 => "controller_1890",
        < 1905 => "controller_1900",
        < 1915 => "controller_1910",
        < 1925 => "controller_1920",
        < 1935 => "controller_1930",
        _ => "controller_1940",
    };

    /// <summary>Rank correlation with average ranks for ties.</summary>
    private static double Spearman(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        static double[] Ranks(IReadOnlyList<double> values)
        {
            var order = Enumerable.Range(0, values.Count).OrderByDescending(i => values[i]).ToArray();
            var ranks = new double[values.Count];
            for (int i = 0; i < order.Length;)
            {
                int j = i;
                while (j + 1 < order.Length && values[order[j + 1]] == values[order[i]]) j++;
                double rank = (i + j) / 2.0;
                for (int k = i; k <= j; k++) ranks[order[k]] = rank;
                i = j + 1;
            }
            return ranks;
        }
        var ra = Ranks(a);
        var rb = Ranks(b);
        int n = a.Count;
        double d2 = Enumerable.Range(0, n).Sum(i => (ra[i] - rb[i]) * (ra[i] - rb[i]));
        return 1.0 - 6.0 * d2 / (n * (n * n - 1));
    }

    private static string? FindSave()
    {
        if (Environment.GetEnvironmentVariable("OPENUAD_BATTLE_FIXTURES") is { Length: > 0 } fixtures)
        {
            string fixtureBackups = Path.Combine(fixtures, "iso-base", "save-backups");
            if (Directory.Exists(fixtureBackups))
            {
                var save = Directory.EnumerateFiles(fixtureBackups, "save_*.bin", SearchOption.AllDirectories)
                    .OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault(f => new FileInfo(f).Length > 100_000);
                if (save is not null) return save;
            }
            string t0 = Path.Combine(fixtures, "iso-base", "t0.bin");
            if (File.Exists(t0) && new FileInfo(t0).Length > 100_000) return t0;
        }
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 10 && dir is not null; i++)
        {
            string backups = Path.Combine(dir, "testdata", "iso-base", "save-backups");
            if (Directory.Exists(backups))
            {
                var save = Directory.EnumerateFiles(backups, "save_*.bin", SearchOption.AllDirectories)
                    .OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault(f => new FileInfo(f).Length > 100_000);
                if (save is not null) return save;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        return null;
    }

    private static LoadedGameData? LoadVanillaTables()
    {
        if (Environment.GetEnvironmentVariable("OPENUAD_BATTLE_FIXTURES") is { Length: > 0 } fixtures)
        {
            foreach (string rel in new[]
            {
                Path.Combine("iso-base", "unused", "Default_Files", "UAD_Files"),
                Path.Combine("iso-taf", "unused", "Default_Files", "UAD_Files"),
            })
            {
                string cand = Path.Combine(fixtures, rel);
                if (File.Exists(Path.Combine(cand, "players.csv")))
                    return ModOverlayLoader.Load(cand, Array.Empty<ModLayerSpec>());
            }
        }
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            foreach (string rel in new[]
            {
                Path.Combine("testdata", "iso-base", "unused", "Default_Files", "UAD_Files"),
                Path.Combine("testdata", "iso-taf", "unused", "Default_Files", "UAD_Files"),
            })
            {
                string cand = Path.Combine(dir, rel);
                if (File.Exists(Path.Combine(cand, "players.csv")))
                    return ModOverlayLoader.Load(cand, Array.Empty<ModLayerSpec>());
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        return null;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
