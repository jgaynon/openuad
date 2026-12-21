using System.Text.Json;
using System.Text.Json.Nodes;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

internal static class OpenUadCampaignSaveTests
{
    internal static IEnumerable<(string Name, Action Body)> All()
    {
        yield return ("OpenUAD save restores a commissioned fleet after battle and continues the next turn", RoundTrip);
        yield return ("OpenUAD save preserves the seeded campaign draw sequence", RandomContinuation);
        yield return ("Imported army allocation is deducted before applying the naval share and survives reload", ArmyAllocation);
        yield return ("Imported shipyard advances active work and commissions existing port assignments", ImportedShipyard);
        yield return ("Imported ships refuel in their own ports: full when the port has room, 25 points when crowded", PortRefuelling);
        yield return ("Foreign ships in a home port take room but no fuel", PortRefuellingCountsForeignShips);
        yield return ("Imported task forces burn fuel for the distance they sail and the zone they hold", MovementFuel);
        yield return ("Imported task forces at sea draw fuel from their nearest home port", SeaRefuelling);
        yield return ("Sea refuelling picks the nearest held port, breaks ties by id and counts foreign ships' room", SeaRefuellingPortChoice);
        yield return ("Fuel burn continues identically after an OpenUAD save", MovementFuelContinuation);
        yield return ("An imported task force reaching its destination port docks its ships there", TaskForceArrival);
        yield return ("Ships in an over-full port cost more to keep up", PortCrowding);
        yield return ("OpenUAD save rejects active battles and keeps the previous file after a failed write", FailedWrite);
        yield return ("OpenUAD load rejects corrupt, unsupported and incompatible campaigns", InvalidFiles);
        yield return ("Peace offers survive saves, can be declined with a cooldown, and end the war when accepted", PeaceDecisions);
        yield return ("The standalone fleet defeat rule offers peace only after an eligible wartime loss", FleetDefeatPeace);
        yield return ("OpenUAD save summary reads nation, year and turn without restoring the campaign", ReadSummaryMetadata);
        yield return ("An imported task force sails a charted monthly route to its ordered destination and docks there", ImportedTaskForceOrders);
    }

    private static CampaignSimulation Campaign(BattleRules? battle = null)
    {
        var parameters = new ParamStore(new Dictionary<string, string>
        {
            ["peace_event_cooldown_turns_rnd_max"] = "700",
            ["some_distinct_param "] = "2",
        });
        var simulation = new CampaignSimulation(1913, CampaignDifficulty.Hard, parameters,
            new OpenUadRuleset(false, true, false), seed: 892)
        {
            BattleRules = battle,
            BattleRangeMeters = 3000f,
        };
        simulation.RestoreTurn(14);
        var player = new NationState("a", "Nation A", true, 12345, 7890)
        {
            TechBudgetPercent = 16f, IntelBudgetPercent = 1f, TrainingBudgetPercent = 2f, ShipyardBudgetPercent = 3f,
            TransportCapacity = 55f, Unrest = 4.25f, ShipMaintenanceExpense = 2, ShipBuildingExpense = 3,
            ShipRepairExpense = 4, ShipCommissioningExpense = 5, ShipRefitExpense = 6, AmmunitionExpense = 7, FuelExpense = 8,
        };
        player.PriorityTechTypes.Add("engines");
        player.TechModifiers.Add("engines", 1.2f);
        player.Technologies.Add(new TechState("drive", "engines", 1914, 4, 1.75f, "hulls", 2, 60f));
        simulation.Nations.Add(player);
        simulation.Nations.Add(new NationState("b", "Nation B", false, 321, 654));
        simulation.Provinces.Add(new ProvinceState("port", "a", 123456, 1.1f, 0.2f));
        simulation.Relations.Add(new DiplomaticRelation("a", "b")
        {
            AtWar = true, WarMonths = 12, Tension = -75f, ABlockadesB = true,
            VictoryPointsA = 415f, VictoryPointsB = 13f, PeaceOfferCooldownTurns = 2,
        });
        return simulation;
    }

    private static void ImportedTaskForceOrders()
    {
        var campaign = Campaign();
        var player = campaign.Nations.First();
        player.ImportedEconomy = new SavedEconomyInputs(0, 0, 0, 0, 0, 1, 0, 0, false);
        campaign.ImportedSeaAreas = new[]
        {
            new SavedSeaArea("port_sea", new CampaignWorldPoint(36, 0, 0), new[] { "port" }),
            new SavedSeaArea("far", new CampaignWorldPoint(60, 0, 0), new[] { "far_province" }),
            new SavedSeaArea("west", new CampaignWorldPoint(-90, 0, 0), new[] { "west_province" }),
            new SavedSeaArea("uncharted", new CampaignWorldPoint(0, 0, 0), new[] { "x" }),
        };
        campaign.ImportedPorts = new[]
        {
            new SavedPort("port", "port", 0, 0, 0, 0, false, 0) { EffectiveCapacity = 100_000, SeaAreaId = "port_sea" },
            new SavedPort("leave", "port", 0, 0, 0, 0, false, 0) { EffectiveCapacity = 100_000, SeaAreaId = "uncharted" },
        };
        var start = new CampaignWorldPoint(0, 0, 0);
        var westStart = new CampaignWorldPoint(90, 0, 0);
        campaign.ImportedTaskForces = new[]
        {
            new SavedTaskForce("ordered", "a", new[] { "s" }, "home", null, "home", 0, start, new[] { start }, Array.Empty<CampaignWorldPoint>())
                { PathInvalid = true },
            new SavedTaskForce("seaborne", "a", new[] { "t" }, "home", null, "home", 0, start, new[] { start }, Array.Empty<CampaignWorldPoint>()),
            new SavedTaskForce("wrapped", "a", new[] { "w" }, "home", null, "home", 0, westStart, new[] { westStart }, Array.Empty<CampaignWorldPoint>()),
        };
        var ship = FleetBattleTests.Ship("Imported", 0, 14f, 2f, 8f);
        SavedVesselState AtSea(string id) => new(SavedVesselStatus.AtSea, id, "open_sea", null, null, null, null)
        { VesselId = id, Fuel = 90f, RangeKm = 50_000 };
        foreach (string id in new[] { "s", "t", "w" })
            player.Fleet.Add(ship with { ImportedState = AtSea(id) });

        Assert(campaign.OrderImportedTaskForce("missing", "port") is not null, "an unknown task force cannot be ordered");
        Assert(campaign.OrderImportedTaskForce("ordered", "nowhere") is not null, "an unknown destination is refused");
        Assert(campaign.OrderImportedTaskForce("ordered", "uncharted") is not null &&
            campaign.OrderImportedTaskForce("ordered", "leave") is not null,
            "destinations without a charted centre are refused");
        Assert(campaign.ImportedTaskForces.Single(f => f.Id == "ordered") is { PathIndex: 0, PathInvalid: true },
            "refused orders change nothing");
        Assert(campaign.IsChartedImportedDestination("port") && campaign.IsChartedImportedDestination("far") &&
            !campaign.IsChartedImportedDestination("uncharted"), "charted destinations are the port and sea-area centres");

        Assert(campaign.OrderImportedTaskForce("ordered", "port") is null, "the port order is accepted");
        var ordered = campaign.ImportedTaskForces.Single(f => f.Id == "ordered");
        Assert(ordered is { Destination: "port", PathIndex: 0, PathInvalid: false } && ordered.Path.Count == 4 &&
            Math.Abs(ordered.Path[^1].X - 36f) < 1e-4 && ordered.Position == ordered.Path[0],
            $"a 36-unit leg takes three monthly points to the port's sea area centre: {ordered.Path.Count} points");
        Assert(campaign.OrderImportedTaskForce("seaborne", "far") is null, "the sea-area order is accepted");
        var sea = campaign.ImportedTaskForces.Single(f => f.Id == "seaborne");
        Assert(sea is { Destination: "far", PathIndex: 0 } && sea.Path.Count == 6 && Math.Abs(sea.Path[^1].X - 60f) < 1e-4,
            "a 60-unit leg to a sea area takes five monthly points");
        Assert(campaign.OrderImportedTaskForce("wrapped", "west") is null, "the wrap order is accepted");
        var wrapped = campaign.ImportedTaskForces.Single(f => f.Id == "wrapped");
        Assert(wrapped.Path.Count == 3 && Math.Abs(wrapped.Path[^1].X + 90f) < 1e-3 && Math.Abs(wrapped.Path[1].X + 100f) < 1e-3,
            $"the route wraps across the map seam: {string.Join(",", wrapped.Path.Select(p => p.X))}");

        using var directory = new SaveDirectory();
        string path = Path.Combine(directory.FullName, "orders.openuad");
        OpenUadCampaignSave.Write(path, campaign);
        var reopened = OpenUadCampaignSave.Read(path, campaign.Params, null);
        Assert(reopened.ImportedTaskForces.Single(f => f.Id == "seaborne") is { Destination: "far", PathIndex: 0, Path.Count: 6 },
            "the ordered route survives a save");

        for (int turn = 1; turn <= 3; turn++) reopened.NextTurn();
        var reopenedPlayer = reopened.Nations.First();
        Assert(reopenedPlayer.Fleet.Single(f => f.ImportedState!.VesselId == "s").ImportedState is { Status: SavedVesselStatus.InPort, Port: "port" } &&
            reopened.ImportedTaskForces.All(f => f.Id != "ordered"),
            "the ordered force docks at its port after three turns");
        var sailing = reopened.ImportedTaskForces.Single(f => f.Id == "seaborne");
        Assert(sailing.PathIndex == 3 && sailing.Position is { } p && Math.Abs(p.X - 36f) < 1e-3,
            $"at sea the force is three steps along: idx={sailing.PathIndex} pos={sailing.Position}");
        for (int turn = 1; turn <= 2; turn++) reopened.NextTurn();
        var arrived = reopened.ImportedTaskForces.Single(f => f.Id == "seaborne");
        Assert(arrived.PathIndex == arrived.Path.Count - 1 && arrived.Position is { } q && Math.Abs(q.X - 60f) < 1e-3,
            $"the sea-bound force arrives at the sea area centre and stays at sea: idx={arrived.PathIndex}");
        Assert(reopened.ImportedTaskForces.Single(f => f.Id == "wrapped").PathIndex == 2 &&
            reopened.ImportedTaskForces.Single(f => f.Id == "wrapped").Position is { } w && Math.Abs(w.X + 90f) < 1e-3,
            "the wrapped force arrives at the western sea area");
    }

    private static void ReadSummaryMetadata()
    {
        using var directory = new SaveDirectory();
        string path = Path.Combine(directory.FullName, "summary.openuad");
        OpenUadCampaignSave.Write(path, Campaign());
        var info = OpenUadCampaignSave.ReadSummary(path);
        Assert(info.FileName == "summary.openuad", "summary keeps the file name");
        Assert(info.StartYear == 1913, "summary reads the start year");
        Assert(info.Turn == 14, "summary reads the turn");
        Assert(info.Nation == "Nation A", "summary reads the human nation's display name");
        Assert(!info.IsImportedVanilla, "summary flags a fresh campaign as not imported");
        Assert(string.Equals(info.Path, path, StringComparison.Ordinal), "summary keeps the full path");
    }

    private static void ImportedShipyard()
    {
        using var directory = new SaveDirectory();
        string path = Path.Combine(directory.FullName, "shipyard.openuad");
        var campaign = Campaign();
        var player = campaign.Nations.First();
        player.ImportedEconomy = new SavedEconomyInputs(0, 0, 0, 0, 0, 1, 0, 0, false,
            CrewPool: 40, AverageCrewPoolTraining: 0.25f);
        player.ImportedConstructionCapacity = 30_000f;
        campaign.ImportedPorts = new[]
        {
            new SavedPort("port", "port", 0, 0, 0, 0, false, 0) { EffectiveCapacity = 10_000, SeaAreaId = "sea" },
        };
        campaign.ImportedSeaAreas = new[] { new SavedSeaArea("sea", new CampaignWorldPoint(1, 2, 3), new[] { "port" }) };
        var start = new CampaignWorldPoint(0, 0, 0);
        var end = new CampaignWorldPoint(1, 2, 3);
        var route = new SavedTaskForce("fleet", "a", new[] { "ship" }, null, null, null, 0,
            start, new[] { start, end }, Array.Empty<CampaignWorldPoint>());
        campaign.ImportedTaskForces = new[] { route, route with { Id = "held", PathInvalid = true } };
        var ship = FleetBattleTests.Ship("Imported", 0, 14f, 2f, 8f);
        var building = new SavedVesselState(SavedVesselStatus.Building, null, null, null, null, 80f, 100f)
        {
            BuildPaused = false, ConstructionDisplacement = 1225f, ConstructionTechnologyFactor = 1f,
        };
        player.Fleet.Add(ship with { ImportedState = building });
        player.Fleet.Add(ship with { ImportedState = building with { BuildPaused = true } });
        player.Fleet.Add(ship with { ImportedState = building with
            { Status = SavedVesselStatus.Commissioning, Port = "port", RepairProgress = 0f } });
        var completing = building with { BuildProgress = 90f, CommissioningCrewRequired = 20, BuildPort = "port" };
        player.Fleet.Add(ship with { ImportedState = completing });
        player.Fleet.Add(ship with { ImportedState = completing });
        OpenUadCampaignSave.Write(path, campaign);
        var reopened = OpenUadCampaignSave.Read(path, campaign.Params, null);
        reopened.NextTurn();
        var fleet = reopened.Nations.First().Fleet;
        Assert(reopened.ImportedTaskForces[0] is { PathIndex: 1 } moving && moving.Position == end &&
            reopened.ImportedTaskForces[1].PathIndex == 0, "the saved route advances one point and invalid paths stay put");
        Assert(fleet[0].ImportedState?.BuildProgress == 90f && fleet[1].ImportedState?.BuildProgress == 80f,
            "a ten-month build gains ten points while paused progress is retained");
        Assert(fleet[2].ImportedState is { Status: SavedVesselStatus.Commissioning, RepairProgress: 50f },
            "commissioning uses the base build duration and saved port");
        Assert(fleet[4].ImportedState is
            { Status: SavedVesselStatus.Commissioning, Port: "port", Location: "sea", BuildProgress: 0f,
              RepairProgress: 0f, CrewTraining: float training } && training is >= 0f and < 0.25f &&
            fleet[3].ImportedState is { Status: SavedVesselStatus.Mothballed, Port: "port" } &&
            reopened.Nations.First().ImportedEconomy?.CrewPool == 20,
            // The new crew comes from the pool at its training (0.25) and then trains with the month, which here loses a little.
            "the last completed build takes crew first, and a pool equal to the requirement cannot commission the next");
        Assert(reopened.ImportedSeaAreas.Single().ProvinceIds.SequenceEqual(new[] { "port" }),
            "saved geography survives an OpenUAD reload");
        reopened.NextTurn();
        Assert(fleet[0].ImportedState is { Status: SavedVesselStatus.Building, BuildProgress: 100f } &&
            fleet[2].ImportedState is { Status: SavedVesselStatus.InPort, RepairProgress: 100f },
            "commissioning completes and new construction waits for port assignment");
    }

    private static void PortRefuelling()
    {
        var p = new ParamStore(new Dictionary<string, string>());
        // A 10,000 t ship at half fuel lacks 5,000 t. The port's free room, scaled from 0.75 at no transport capacity
        // to 1.5 at full (and 1.66 times for the computer), fills it if it covers that; otherwise 25 points go in.
        float Refuel(float fuel, float free, float transport, bool ai = false, float tech = 1f, ParamStore? ps = null) =>
            CampaignFuel.PortRefuel(fuel, 10_000f, tech, free, transport, ai, ps ?? p, out _);
        Assert(Refuel(50, 20_000, 1) == 100 && Refuel(50, 4_000, 1) == 100, "room enough: full");
        Assert(Refuel(50, 4_000, 0) == 75, "4,000 t at 0.75 is 3,000 t, short of 5,000: 25 points");
        Assert(Refuel(50, 4_000, 0, ai: true) == 75 && Refuel(50, 4_100, 0, ai: true) == 100, "the computer's 1.66");
        Assert(Refuel(50, -500, 1) == 75 && Refuel(90, -500, 1) == 100, "an over-full port gives 25 points, capped at full");
        Assert(Refuel(50, 5_300, 0, tech: 0.8f) == 75 && Refuel(50, 5_400, 0, tech: 0.8f) == 100, "fuel technology scales the need");
        Assert(Refuel(50, 4_000, 0, ps: new ParamStore(new Dictionary<string, string> { ["fuel_replenish_modifier"] = "2" })) == 100,
            "fuel_replenish_modifier scales the room");
        Assert(Refuel(100, -500, 1) == 100, "a full ship stays full");
        Assert(CampaignFuel.PortRefuel(65, 5_400f, 1f, 1_260f, 1, false, p, out _) == 100, "room exactly covering the need fills the ship");
        CampaignFuel.PortRefuel(50, 10_000f, 1f, 20_000, 1, false, p, out float replenished);
        Assert(Math.Abs(replenished - 5_000f / 10_000.1f) < 1e-5, $"the share it lacked is recorded: {replenished}");

        foreach (var (capacity, expectedA, expectedD) in new[] { (30_000, 100f, 100f), (21_000, 75f, 85f) })
        {
            var campaign = Campaign();
            var player = campaign.Nations.First();
            player.ImportedEconomy = new SavedEconomyInputs(0, 0, 0, 0, 0, 1, 0, 0, false);
            campaign.Provinces.Add(new ProvinceState("far", "b", 1000));
            campaign.ImportedPorts = new[]
            {
                new SavedPort("port", "port", 0, 0, 0, 0, false, 0) { EffectiveCapacity = capacity },
                new SavedPort("abroad", "far", 0, 0, 0, 0, false, 0) { EffectiveCapacity = 100_000 },
            };
            var ship = FleetBattleTests.Ship("Imported", 0, 14f, 2f, 8f);
            SavedVesselState State(SavedVesselStatus status, string port, float fuel) =>
                new(status, null, null, null, port, null, null) { Fuel = fuel, ConstructionDisplacement = 10_000f, FuelTechFactor = 0.8f };
            player.Fleet.Add(ship with { ImportedState = State(SavedVesselStatus.InPort, "port", 50) });
            player.Fleet.Add(ship with { ImportedState = State(SavedVesselStatus.AtSea, "port", 50) });
            player.Fleet.Add(ship with { ImportedState = State(SavedVesselStatus.InPort, "abroad", 50) });
            player.Fleet.Add(ship with { ImportedState = State(SavedVesselStatus.Repairing, "port", 60) });
            campaign.NextTurn();
            var fleet = player.Fleet;
            // Two ships of 10,000 t take room in the home port; at 21,000 t that leaves 1,000, worth 1,500 t of fuel.
            // With fuel technology at 0.8 they lack 4,000 t and 3,200 t.
            Assert(fleet[0].ImportedState!.Fuel == expectedA && fleet[3].ImportedState!.Fuel == expectedD,
                $"capacity {capacity}: in port {fleet[0].ImportedState!.Fuel}, repairing {fleet[3].ImportedState!.Fuel}");
            Assert(fleet[1].ImportedState!.Fuel == 50 && fleet[2].ImportedState!.Fuel == 50,
                "a ship at sea and one in a port its nation does not hold take no fuel");
            using var directory = new SaveDirectory();
            string path = Path.Combine(directory.FullName, "fuel.openuad");
            OpenUadCampaignSave.Write(path, campaign);
            var state = OpenUadCampaignSave.Read(path, campaign.Params, null).Nations.First().Fleet[0].ImportedState!;
            float lacked = 4_000f / 8_000.1f;
            Assert(Math.Abs(fleet[0].ImportedState!.FuelReplenished!.Value - lacked) < 1e-6 && state.Fuel == expectedA &&
                state.FuelTechFactor == 0.8f && state.FuelReplenished == fleet[0].ImportedState!.FuelReplenished,
                $"fuel state survives a save: {state.FuelReplenished} vs {lacked}");
        }
    }

    private static void PortRefuellingCountsForeignShips()
    {
        var campaign = Campaign();
        var player = campaign.Nations.First();
        player.ImportedEconomy = new SavedEconomyInputs(0, 0, 0, 0, 0, 1, 0, 0, false);
        campaign.ImportedPorts = new[] { new SavedPort("port", "port", 0, 0, 0, 0, false, 0) { EffectiveCapacity = 21_000 } };
        var ship = FleetBattleTests.Ship("Imported", 0, 14f, 2f, 8f);
        var state = new SavedVesselState(SavedVesselStatus.InPort, null, null, null, "port", null, null)
            { Fuel = 50f, ConstructionDisplacement = 10_000f, FuelTechFactor = 1f };
        player.Fleet.Add(ship with { ImportedState = state });
        campaign.Nations[1].Fleet.Add(ship with { ImportedState = state });
        campaign.NextTurn();
        // The visitor takes 10,000 t of room, leaving 1,000 t: worth 1,500 t of fuel against the 5,000 t lacking.
        Assert(player.Fleet[0].ImportedState!.Fuel == 75f && campaign.Nations[1].Fleet[0].ImportedState!.Fuel == 50f,
            $"a foreign ship takes room but no fuel: {player.Fleet[0].ImportedState!.Fuel}, {campaign.Nations[1].Fleet[0].ImportedState!.Fuel}");
    }

    private static void MovementFuel()
    {
        var p = new ParamStore(new Dictionary<string, string>());
        // Range: the type's maximum times fuel efficiency, scaled from 0.8 at the hull's smallest tonnage to 1.2 at its largest.
        Assert(CampaignFuel.MaxRangeKm(10_000f, 1f, 5_000f, 5_000f, 15_000f) == 8_000 &&
            CampaignFuel.MaxRangeKm(10_000f, 1.1f, 10_000f, 5_000f, 15_000f) == 11_000 &&
            CampaignFuel.MaxRangeKm(10_000f, 1f, 15_000f, 5_000f, 15_000f) == 12_000, "range from type, technology and size");
        Assert(CampaignFuel.MaxRangeKm(10_000f, 1f, 7_000f, 7_000f, 7_000f) == 10_000, "a hull of one size takes the midpoint");
        // A step is the distance between path points in map units times 200.375 km; across the map's seam the lower x moves 200.
        var a = new CampaignWorldPoint(1, 0, 0);
        Assert(Math.Abs(CampaignFuel.StepDistanceKm(a, new CampaignWorldPoint(4, 0, 4)) - 5 * 200.375) < 1e-3, "plain step");
        Assert(Math.Abs(CampaignFuel.StepDistanceKm(new CampaignWorldPoint(-99, 0, 0), new CampaignWorldPoint(99, 0, 0)) - 2 * 200.375) < 1e-3,
            "a step across the seam");
        // Fuel falls by 100 x (distance + a random 0.2 to 1 of (0.3 + zone radius)) / range.
        Assert(Math.Abs(CampaignFuel.MovementFuel(80f, 1_000f, 100f, 0, 10_000, p) - (80f - 100f * (1_000f + 0.2f * 100.3f) / 10_000f)) < 1e-4 &&
            Math.Abs(CampaignFuel.MovementFuel(80f, 0f, 100f, 1, 10_000, p) - (80f - 100f * 100.3f / 10_000f)) < 1e-4, "the burn");
        Assert(CampaignFuel.MovementFuel(1f, 100_000f, 100f, 1, 10_000, p) == 0f, "fuel stops at empty");

        var campaign = Campaign();
        var player = campaign.Nations.First();
        var start = new CampaignWorldPoint(0, 0, 0);
        var end = new CampaignWorldPoint(3, 0, 4);
        campaign.ImportedTaskForces = new[]
        {
            new SavedTaskForce("moving", "a", new[] { "m" }, null, null, null, 0, start, new[] { start, end }, Array.Empty<CampaignWorldPoint>()),
            new SavedTaskForce("holding", "a", new[] { "h" }, null, null, null, 1, end, new[] { start, end }, Array.Empty<CampaignWorldPoint>()),
            new SavedTaskForce("docked", "a", new[] { "d" }, null, null, null, 0, start, new[] { start }, Array.Empty<CampaignWorldPoint>()),
            new SavedTaskForce("lost", "a", new[] { "l" }, null, null, null, 0, start, new[] { start, end }, Array.Empty<CampaignWorldPoint>()) { PathInvalid = true },
        };
        var ship = FleetBattleTests.Ship("Imported", 0, 14f, 2f, 8f);
        SavedVesselState State(string id, int? range = 10_000) =>
            new(SavedVesselStatus.AtSea, null, null, null, null, null, null) { VesselId = id, Fuel = 80f, RangeKm = range };
        player.Fleet.Add(ship with { ImportedState = State("m") });
        player.Fleet.Add(ship with { ImportedState = State("h") });
        player.Fleet.Add(ship with { ImportedState = State("d") });
        player.Fleet.Add(ship with { ImportedState = State("x") });
        player.Fleet.Add(ship with { ImportedState = State("l") });
        var twin = Campaign();
        twin.ImportedTaskForces = campaign.ImportedTaskForces;
        foreach (var s in player.Fleet) twin.Nations.First().Fleet.Add(s);
        // An empty ship in the moving force takes no random draw: its twin campaign without it rolls the same.
        var empty = State("e") with { Fuel = 0f };
        campaign.ImportedTaskForces = campaign.ImportedTaskForces.Select(f => f.Id == "moving" ? f with { VesselIds = new[] { "e", "m" } } : f).ToArray();
        player.Fleet.Add(ship with { ImportedState = empty });
        twin.NextTurn();
        campaign.NextTurn();
        Assert(player.Fleet[^1].ImportedState!.Fuel == 0f && player.Fleet[0].ImportedState!.Fuel == twin.Nations.First().Fleet[0].ImportedState!.Fuel,
            "an empty ship stays empty and takes no draw");
        float Fuel(int i) => player.Fleet[i].ImportedState!.Fuel!.Value;
        // 5 map units is 1,001.875 km, 10 points of a 10,000 km range; the zone adds 0.2 to 1 points.
        Assert(Fuel(0) <= 80f - 100f * (1_001.875f + 0.2f * 100.3f) / 10_000f + 1e-4 &&
            Fuel(0) >= 80f - 100f * (1_001.875f + 100.3f) / 10_000f - 1e-4, $"the moving force: {Fuel(0)}");
        Assert(Fuel(1) < 80f && Fuel(1) >= 80f - 100f * 100.3f / 10_000f - 1e-4, $"a force at the end of its route still holds its zone: {Fuel(1)}");
        Assert(Fuel(2) == 80f && Fuel(3) == 80f && Fuel(4) == 80f, "no route of two points, no force or a failed route: no burn");
    }

    private static void SeaRefuelling()
    {
        var p = new ParamStore(new Dictionary<string, string>());
        // 0.25, falling from 1 beside the port to 0.1 at 100 map units, times 0.35 to 1.5 by transport capacity.
        Assert(Math.Abs(CampaignFuel.SeaModifier(0, 1, false, p) - 0.375f) < 1e-6 &&
            Math.Abs(CampaignFuel.SeaModifier(50, 0, false, p) - 0.25f * 0.55f * 0.35f) < 1e-6 &&
            Math.Abs(CampaignFuel.SeaModifier(500, 1, true, p) - 0.25f * 1.66f * 0.1f * 1.5f) < 1e-6, "sea modifier");
        // Scaled supply fills the ship if it covers the need; otherwise the 25-point step is scaled too.
        // The supply is capped at a full load before scaling, so at 0.375 a ship lacking more than 37.5% cannot fill.
        Assert(CampaignFuel.PortRefuel(70, 10_000f, 1f, 20_000f, 1, false, p, out _, 0.375f) == 100f &&
            CampaignFuel.PortRefuel(50, 10_000f, 1f, 20_000f, 1, false, p, out _, 0.375f) == 50f + 25f * 0.375f &&
            CampaignFuel.PortRefuel(70, 10_000f, 1f, 4_000f, 1, false, p, out _, 0.375f) == 70f + 25f * 0.375f,
            "0.375 of a full load covers 3,000 t but not 5,000; 4,000 t of room gives only 2,250");

        foreach (var (capacity, near) in new[] { (100_000, true), (100, false) })
        {
            var campaign = Campaign();
            var player = campaign.Nations.First();
            player.ImportedEconomy = new SavedEconomyInputs(0, 0, 0, 0, 0, 1, 0, 0, false);
            var here = new CampaignWorldPoint(near ? 0 : 150, 0, 0);
            campaign.ImportedSeaAreas = new[] { new SavedSeaArea("sea", new CampaignWorldPoint(0, 0, 0), new[] { "port" }) };
            campaign.ImportedPorts = new[] { new SavedPort("port", "port", 0, 0, 0, 0, false, 0) { EffectiveCapacity = capacity, SeaAreaId = "sea" } };
            campaign.ImportedTaskForces = new[]
                { new SavedTaskForce("tf", "a", new[] { "s" }, null, null, null, 0, here, new[] { here }, Array.Empty<CampaignWorldPoint>()) };
            var ship = FleetBattleTests.Ship("Imported", 0, 14f, 2f, 8f);
            player.Fleet.Add(ship with { ImportedState = new SavedVesselState(SavedVesselStatus.AtSea, null, null, null, null, null, null)
                { VesselId = "s", Fuel = 70f, ConstructionDisplacement = 10_000f } });
            campaign.NextTurn();
            float fuel = player.Fleet[0].ImportedState!.Fuel!.Value;
            // Far away with no room: 0.25 x 0.1 x 1.5 = 0.0375 of the 25-point step.
            float expected = near ? 100f : 70f + 25f * 0.0375f;
            Assert(Math.Abs(fuel - expected) < 1e-4, $"{(near ? "beside a roomy port" : "far from a full one")}: {fuel}");
        }
    }

    private static void SeaRefuellingPortChoice()
    {
        var campaign = Campaign();
        var player = campaign.Nations.First();
        player.ImportedEconomy = new SavedEconomyInputs(0, 0, 0, 0, 0, 1, 0, 0, false);
        campaign.Provinces.Add(new ProvinceState("far", "b", 1000));
        campaign.ImportedSeaAreas = new[]
        {
            new SavedSeaArea("here", new CampaignWorldPoint(0, 0, 0), new[] { "far" }),
            new SavedSeaArea("there", new CampaignWorldPoint(10, 0, 0), new[] { "port" }),
        };
        campaign.ImportedPorts = new[]
        {
            new SavedPort("abroad", "far", 0, 0, 0, 0, false, 0) { EffectiveCapacity = 1_000_000, SeaAreaId = "here" },
            new SavedPort("small", "port", 0, 0, 0, 0, false, 0) { EffectiveCapacity = 1_000_000, SeaAreaId = "there" },
            new SavedPort("big", "port", 0, 0, 0, 0, false, 0) { EffectiveCapacity = 100_000, SeaAreaId = "there" },
        };
        var here = new CampaignWorldPoint(0, 0, 0);
        campaign.ImportedTaskForces = new[]
            { new SavedTaskForce("tf", "a", new[] { "s" }, null, null, null, 0, here, new[] { here }, Array.Empty<CampaignWorldPoint>()) };
        var ship = FleetBattleTests.Ship("Imported", 0, 14f, 2f, 8f);
        player.Fleet.Add(ship with { ImportedState = new SavedVesselState(SavedVesselStatus.AtSea, null, null, null, null, null, null)
            { VesselId = "s", Fuel = 70f, ConstructionDisplacement = 10_000f } });
        campaign.Nations[1].Fleet.Add(ship with { ImportedState = new SavedVesselState(SavedVesselStatus.InPort, null, null, null, "big", null, null)
            { VesselId = "v", ConstructionDisplacement = 99_000f } });
        campaign.NextTurn();
        // The closer port is not held; of the two held ports 10 units off, "big" comes first by id. A visitor leaves it
        // 1,000 t of room, worth 1,500 t, of which 0.25 x 0.91 x 1.5 reaches the force: short of the 3,000 t lacking.
        float modifier = 0.25f * 0.91f * 1.5f;
        float fuel = player.Fleet[0].ImportedState!.Fuel!.Value;
        Assert(Math.Abs(fuel - (70f + 25f * modifier)) < 1e-4, $"nearest held port by id, with the visitor's room: {fuel}");
    }

    private static void MovementFuelContinuation()
    {
        CampaignSimulation Build()
        {
            var campaign = Campaign();
            var points = new[] { new CampaignWorldPoint(0, 0, 0), new CampaignWorldPoint(3, 0, 4), new CampaignWorldPoint(6, 0, 8) };
            campaign.ImportedTaskForces = new[]
                { new SavedTaskForce("tf", "a", new[] { "s", "t" }, null, null, null, 0, points[0], points, Array.Empty<CampaignWorldPoint>()) };
            var ship = FleetBattleTests.Ship("Imported", 0, 14f, 2f, 8f);
            foreach (string id in new[] { "s", "t" })
                campaign.Nations.First().Fleet.Add(ship with { ImportedState = new SavedVesselState(SavedVesselStatus.AtSea,
                    null, null, null, null, null, null) { VesselId = id, Fuel = 90f, RangeKm = 9_000 } });
            return campaign;
        }
        float[] Fuels(CampaignSimulation c) => c.Nations.First().Fleet.Select(f => f.ImportedState!.Fuel!.Value).ToArray();
        var straight = Build();
        straight.NextTurn();
        straight.NextTurn();
        var saved = Build();
        saved.NextTurn();
        using var directory = new SaveDirectory();
        string path = Path.Combine(directory.FullName, "burn.openuad");
        OpenUadCampaignSave.Write(path, saved);
        var resumed = OpenUadCampaignSave.Read(path, saved.Params, null);
        Assert(resumed.Nations.First().Fleet.All(f => f.ImportedState!.RangeKm == 9_000), "range survives a save");
        resumed.NextTurn();
        Assert(Fuels(straight).SequenceEqual(Fuels(resumed)) && Fuels(straight).All(f => f < 80f) &&
            Fuels(straight)[0] != Fuels(straight)[1],
            $"same burn after reload: {string.Join(",", Fuels(straight))} vs {string.Join(",", Fuels(resumed))}");
    }

    private static void TaskForceArrival()
    {
        var campaign = Campaign();
        var player = campaign.Nations.First();
        var rival = campaign.Nations[1];
        player.ImportedEconomy = new SavedEconomyInputs(0, 0, 0, 0, 0, 1, 0, 0, false);
        campaign.ImportedSeaAreas = new[] { new SavedSeaArea("sea", new CampaignWorldPoint(3, 0, 4), new[] { "port" }) };
        campaign.ImportedPorts = new[] { new SavedPort("port", "port", 0, 0, 0, 0, false, 0) { EffectiveCapacity = 100_000, SeaAreaId = "sea" } };
        var start = new CampaignWorldPoint(0, 0, 0);
        var end = new CampaignWorldPoint(3, 0, 4);
        var far = new CampaignWorldPoint(9, 0, 12);
        SavedTaskForce Force(string id, string destination, params CampaignWorldPoint[] path) =>
            new(id, "a", new[] { id }, null, destination, "home", 0, path[0], path, Array.Empty<CampaignWorldPoint>());
        campaign.ImportedTaskForces = new[]
        {
            Force("docking", "port", start, end) with { VesselIds = new[] { "docking", "second", "sunk", "theirs" } },
            Force("open", "", start, end),
            Force("unknown", "nowhere", start, end),
            Force("underway", "port", start, end, far),
            Force("waiting", "port", new CampaignWorldPoint(150, 0, 0), end) with { PendingBattleTurn = campaign.CurrentTurn + 1 },
            Force("orphan", "port", start, end) with { Nation = "gone" },
        };
        var ship = FleetBattleTests.Ship("Imported", 0, 14f, 2f, 8f);
        SavedVesselState State(string id) => new(SavedVesselStatus.AtSea, id, "open_sea", "", "", null, null)
            { VesselId = id, Fuel = 80f, RangeKm = 10_000 };
        foreach (string id in new[] { "docking", "open", "unknown", "underway", "waiting", "second", "sunk" })
            player.Fleet.Add(ship with { ImportedState = State(id), IsSunk = id == "sunk" });
        rival.Fleet.Add(ship with { ImportedState = State("theirs") });
        campaign.NextTurn();
        SavedVesselState Of(string id) => player.Fleet.Single(f => f.ImportedState!.VesselId == id).ImportedState!;
        foreach (string id in new[] { "docking", "second" })
            Assert(Of(id) is { Status: SavedVesselStatus.InPort, Port: "port", Location: "sea", TaskForceId: "00000000-0000-0000-0000-000000000000" } &&
                Of(id).Fuel < 80f, $"{id} docks at its destination after the last step's fuel and no sea refuelling: {Of(id)}");
        Assert(Of("sunk").Status == SavedVesselStatus.AtSea && rival.Fleet[0].ImportedState!.Status == SavedVesselStatus.AtSea,
            "a sunk member and another nation's ship do not dock");
        Assert(Of("open").Fuel == 100f, $"a force ending at sea beside the port refuels at sea: {Of("open").Fuel}");
        Assert(campaign.ImportedTaskForces.Select(f => f.Id).SequenceEqual(new[] { "open", "unknown", "underway", "waiting" }),
            "docked and ownerless arrivals are gone; forces at sea, bound for an unknown port, under way or held by a battle remain");
        // Far from port it still draws 0.25 x 0.1 x 1.5 of a 25-point step at sea, but burns nothing.
        Assert(Of("waiting").Status == SavedVesselStatus.AtSea && Math.Abs(Of("waiting").Fuel!.Value - (80f + 25f * 0.0375f)) < 1e-4 &&
            campaign.ImportedTaskForces.Single(f => f.Id == "waiting").PathIndex == 0, $"a force held by a battle neither moves nor burns: {Of("waiting").Fuel}");
        campaign.NextTurn();
        Assert(Of("waiting").Status == SavedVesselStatus.InPort && campaign.ImportedTaskForces.All(f => f.Id != "waiting"),
            "it docks the turn after");
    }

    private static void PortCrowding()
    {
        var p = new ParamStore(new Dictionary<string, string>());
        // Fullness: how far the port's (weight + 1) / (capacity + 1) exceeds 1, as a share of the way to the threshold (2).
        Assert(CampaignFuel.PortFullness(5_000f, 10_000, p) == 0f && CampaignFuel.PortFullness(10_000f, 10_000, p) == 0f, "within capacity");
        Assert(Math.Abs(CampaignFuel.PortFullness(15_000.5f, 10_000, p) - 0.5f) < 1e-4f, "half way to double");
        Assert(CampaignFuel.PortFullness(40_000f, 10_000, p) == 1f && CampaignFuel.PortFullness(0f, 0, p) == 0f &&
            CampaignFuel.PortFullness(3f, 0, p) == 1f, "capped at 1; an empty port of no capacity is not over-full");
        Assert(Math.Abs(CampaignFuel.PortFullness(15_000.5f, 10_000,
            new ParamStore(new Dictionary<string, string> { ["port_capacity_penalty_threshold"] = "3" })) - 0.25f) < 1e-4f, "threshold");

        CampaignSimulation Build(int capacity)
        {
            var campaign = Campaign();
            var player = campaign.Nations.First();
            player.ImportedEconomy = new SavedEconomyInputs(0, 0, 0, 0, 0, 1, 0, 0, false);
            campaign.ImportedPorts = new[] { new SavedPort("port", "port", 0, 0, 0, 0, false, 0) { EffectiveCapacity = capacity } };
            var ship = FleetBattleTests.Ship("Imported", 0, 14f, 2f, 8f);
            SavedVesselState State(string? port, SavedVesselStatus status = SavedVesselStatus.InPort) =>
                new(status, null, null, null, port, null, null) { DesignCost = 1e6f, ConstructionDisplacement = 7_500f, Fuel = 100f };
            player.Fleet.Add(ship with { ImportedState = State("port") });
            player.Fleet.Add(ship with { ImportedState = State("port") });
            campaign.Nations[1].Fleet.Add(ship with { ImportedState = State("port") });
            player.Fleet.Add(ship with { ImportedState = State("", SavedVesselStatus.AtSea) });
            player.Fleet.Add(ship with { ImportedState = State("port"), IsSunk = true });
            return campaign;
        }
        var crowdedCampaign = Build(10_000);
        var roomyCampaign = Build(100_000);
        double cash = crowdedCampaign.Nations.First().Cash;
        crowdedCampaign.NextTurn();
        roomyCampaign.NextTurn();
        var player = crowdedCampaign.Nations.First();
        // 22,500 t in a 10,000 t port (the sunk ship does not count): past double, so full.
        Assert(player.Fleet.Take(2).All(f => f.ImportedState!.PortFullness == 1f) &&
            crowdedCampaign.Nations[1].Fleet[0].ImportedState!.PortFullness == 1f &&
            player.Fleet[2].ImportedState!.PortFullness is null && player.Fleet[3].ImportedState!.PortFullness is null,
            "fullness on the port's live ships only");
        // The first turn's own tick already pays the surcharge: in-port upkeep x1.25 against the roomy twin.
        double inPort = EconomyEngine.ComputeMonthlyBreakdown(roomyCampaign.Nations.First(), roomyCampaign.Params).ShipMaintenanceExpense -
            SeaUpkeep(player, crowdedCampaign.Params);
        double paidMore = roomyCampaign.Nations.First().Cash - player.Cash;
        Assert(inPort > 0 && Math.Abs(paidMore - 0.25 * inPort) < 1e-6 * inPort, $"the first tick pays 0.25 more: {paidMore} vs {inPort}");

        using var directory = new SaveDirectory();
        string path = Path.Combine(directory.FullName, "crowd.openuad");
        crowdedCampaign.ImportedPorts = new[] { crowdedCampaign.ImportedPorts[0] with { EffectiveCapacity = 15_000 } };
        crowdedCampaign.UpdateImportedPortFullness();
        float half = player.Fleet[0].ImportedState!.PortFullness!.Value;
        OpenUadCampaignSave.Write(path, crowdedCampaign);
        var reloaded = OpenUadCampaignSave.Read(path, crowdedCampaign.Params, null);
        Assert(half > 0.4f && half < 0.6f && reloaded.Nations.First().Fleet[0].ImportedState!.PortFullness == half &&
            EconomyEngine.ComputeMonthlyBreakdown(reloaded.Nations.First(), reloaded.Params).ShipMaintenanceExpense ==
            EconomyEngine.ComputeMonthlyBreakdown(player, crowdedCampaign.Params).ShipMaintenanceExpense, $"fractional fullness survives a save: {half}");
        reloaded.ImportedPorts = Array.Empty<SavedPort>();
        reloaded.UpdateImportedPortFullness();
        Assert(reloaded.Nations.SelectMany(n => n.Fleet).All(f => f.ImportedState!.PortFullness is null), "without ports nothing stays over-full");
    }

    private static double SeaUpkeep(NationState nation, ParamStore parameters)
    {
        var only = new NationState("z", "Z", true, 0, 0) { ImportedEconomy = nation.ImportedEconomy, ImportedConstructionCapacity = nation.ImportedConstructionCapacity };
        only.Fleet.Add(nation.Fleet[2]);
        only.Fleet.Add(nation.Fleet[3]);
        return EconomyEngine.ComputeMonthlyBreakdown(only, parameters).ShipMaintenanceExpense;
    }

    private static void ArmyAllocation()
    {
        using var directory = new SaveDirectory();
        string path = Path.Combine(directory.FullName, "allocation.openuad");
        var campaign = Campaign();
        var player = campaign.Nations.First();
        player.ImportedEconomy = new SavedEconomyInputs(0, 0, 0, 0, 0, 1, 0, 0, false);
        player.ImportedNavalShareEstimate = 0.12;
        double before = EconomyEngine.ComputeMonthlyBreakdown(player, campaign.Params).MonthlyBudget;
        player.ImportedAnnualArmyBudget = 600;
        double after = EconomyEngine.ComputeMonthlyBreakdown(player, campaign.Params).MonthlyBudget;
        Assert(Math.Abs(before - after - 6) < 1e-9, "600 annual army spending removes 6 from the monthly naval budget");
        OpenUadCampaignSave.Write(path, campaign);
        var restored = OpenUadCampaignSave.Read(path, campaign.Params, null).Nations.First();
        Assert(restored.ImportedAnnualArmyBudget == 600 &&
            EconomyEngine.ComputeMonthlyBreakdown(restored, campaign.Params).MonthlyBudget == after,
            "the same budget applies after reloading");
    }

    private static void PeaceDecisions()
    {
        using var directory = new SaveDirectory();
        string path = Path.Combine(directory.FullName, "diplomacy.openuad");
        var campaign = Campaign();
        var relation = campaign.Relations.Single();
        relation.VictoryPointsA = 15_000f;
        relation.PeaceOfferCooldownTurns = 0;
        var outsider = new DiplomaticRelation("a", "b") { AtWar = true, VictoryPointsA = 15_000f };
        Assert(!campaign.TryResolvePeaceOffer(outsider, accept: true, out _), "reject an unregistered relation");
        Assert(!campaign.TryDeclareWar(relation), "reject a second declaration during the same war");
        Assert(campaign.GetPeaceOffer(relation) == PeaceTriggerReason.DecisiveVictory, "offer uses existing eligibility");
        Assert(campaign.TryResolvePeaceOffer(relation, accept: false, out int cooldown) && cooldown > 0 &&
            relation.AtWar && relation.ABlockadesB && relation.PeaceOfferCooldownTurns == cooldown, "decline keeps the war and applies the cooldown");
        Assert(!campaign.TryResolvePeaceOffer(relation, accept: true, out _), "offer unavailable during cooldown");
        OpenUadCampaignSave.Write(path, campaign);
        var resumed = OpenUadCampaignSave.Read(path, campaign.Params, null);
        var restored = resumed.Relations.Single();
        Assert(restored.PeaceOfferCooldownTurns == cooldown, "cooldown survives a restart");
        for (int turn = 0; turn < cooldown; turn++) resumed.NextTurn();
        Assert(resumed.TryResolvePeaceOffer(restored, accept: true, out _) && !restored.AtWar &&
            !restored.ABlockadesB && !restored.BBlockadesA, "acceptance ends the war and both blockades");
        Assert(!resumed.TryResolvePeaceOffer(restored, accept: true, out _) && restored.VictoryPointsA > 0,
            "the same offer cannot be accepted twice and the last war keeps its score");
        OpenUadCampaignSave.Write(path, resumed);
        var peace = OpenUadCampaignSave.Read(path, campaign.Params, null);
        restored = peace.Relations.Single();
        Assert(!restored.AtWar && peace.TryDeclareWar(restored) && restored.WarMonths == 0 &&
            restored.VictoryPointsA == 0f && restored.VictoryPointsB == 0f, "a new war starts with a fresh score");
    }

    private static void FleetDefeatPeace()
    {
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()),
            new OpenUadRuleset(PeaceAfterFleetDefeat: true))
        {
            BattleRules = FleetBattleTests.Rules(),
            BattleRangeMeters = 3000f,
        };
        var player = new NationState("a", "Nation A", true, 1000, 1000);
        var rival = new NationState("b", "Nation B", false, 1000, 1000);
        player.Fleet.Add(FleetBattleTests.Ship("Strong", 0, 14f, 2f, 8f));
        rival.Fleet.Add(FleetBattleTests.Ship("Weak", 1, 2f, 0.05f, 0.2f));
        campaign.Nations.AddRange(new[] { player, rival });
        var war = new DiplomaticRelation("a", "b") { AtWar = true };
        campaign.Relations.Add(war);
        Assert(campaign.GetPeaceOffer(war) == PeaceTriggerReason.None, "war begins without an offer");
        Assert(campaign.BeginInteractiveTurn() is null, "engagement pauses for deployment");
        war.VictoryPointsA = 20_000f;
        Assert(!campaign.TryResolvePeaceOffer(war, accept: true, out _), "cannot resolve peace during deployment");
        war.VictoryPointsA = 0f;
        campaign.AutoResolveWartimeBattle(player.Fleet);
        var turn = campaign.ResumeInteractiveTurn();
        Assert(turn is not null && turn.PeaceTriggers.Single().Reason == PeaceTriggerReason.FleetDefeated,
            "the same month reports the result");
        Assert(campaign.GetPeaceOffer(war) == PeaceTriggerReason.FleetDefeated, "a defeated demo fleet opens peace");
        using var directory = new SaveDirectory();
        string path = Path.Combine(directory.FullName, "defeat.openuad");
        OpenUadCampaignSave.Write(path, campaign);
        var reopened = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
        Assert(reopened.GetPeaceOffer(reopened.Relations.Single()) == PeaceTriggerReason.FleetDefeated,
            "eligibility is reconstructed after reload");
    }

    private static void RoundTrip()
    {
        using var directory = new SaveDirectory();
        string path = Path.Combine(directory.FullName, "campaign.openuad");
        string copy = Path.Combine(directory.FullName, "restored.openuad");
        var rules = FleetBattleTests.Rules();
        var original = Campaign(rules);
        var player = original.Nations[0];
        var rival = original.Nations[1];
        var ship = FleetBattleTests.Ship("Commissioned", 0, 14f, 2f, 8f);
        var armor = ship.Spec.Armor with { InnerBelt = new InnerArmor(2f, 1f, 0f) };
        var design = new ShipBlueprint(ship.Name, "test_hull", ship.Spec.Tonnage, 20f, armor,
            new[] { "test_drive" }, new[] { new PlacedPart("bow", "test_turret", 14f, 3) { Grade = 2 } })
            { Tech = new DesignTech { EngineWeight = 0.9f } };
        var imported = new SavedVesselState(SavedVesselStatus.InPort, null, "home", null, "home", null, null)
        {
            CrewTraining = 0.4f, CrewPercent = 80f, Fuel = 0.7f, FuelReplenished = 90f,
            AmmunitionReplenished = 190f, RepairPaused = false,
        };
        var designInputs = new SavedShipDesignInputs(new Dictionary<string, string> { ["engine"] = "test_drive" },
            new[] { "drive" }, 20f, 10f, 23f, 4, 3, 1);
        player.Fleet.Add(ship with
        {
            Blueprint = design, Condition = 0.9f, ImportedState = imported, ImportedDesignInputs = designInputs,
        });
        rival.Fleet.Add(FleetBattleTests.Ship("Lost", 1, 2f, 0.05f, 0.2f));
        var result = original.ResolveFleetBattle(player, rival, rules, original.BattleRangeMeters, 7);
        Assert(result?.Winner == 0 && rival.Fleet.Count == 0, "fixture must result in a sunk ship");

        OpenUadCampaignSave.Write(path, original);
        var restored = OpenUadCampaignSave.Read(path, original.Params, FleetBattleTests.Rules());
        Assert(restored.CurrentDate == original.CurrentDate && restored.Ruleset == original.Ruleset, "date and rules");
        var survivor = restored.Nations[0].Fleet.Single();
        {
            // A ship OpenUAD built keeps its trained crew beside its spec through a save; an older save without that
            // property falls back to the spec.
            var built = new CampaignSimulation(1900, CampaignDifficulty.Normal, original.Params);
            built.Nations.Add(new NationState("b", "B", true, 1000, 1000));
            built.Nations[0].Fleet.Add(new FleetShip("trained", "c", FleetBattleTests.Ship("trained", 0, 10f, 1f, 5f).Spec with { CrewTrainingAmount = 3f })
                { CrewTraining = 37f });
            string builtPath = Path.Combine(Path.GetDirectoryName(path)!, "built.openuad");
            OpenUadCampaignSave.Write(builtPath, built);
            var back = OpenUadCampaignSave.Read(builtPath, built.Params, null).Nations[0].Fleet.Single();
            Assert(back.CrewTraining == 37f && CampaignSimulation.CrewTrainingOf(back) == 37f, $"a built ship's training survives a save: {back.CrewTraining}");
            var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(builtPath))!;
            int removed = 0;
            void Strip(System.Text.Json.Nodes.JsonNode? node)
            {
                if (node is System.Text.Json.Nodes.JsonObject obj)
                {
                    foreach (var key in obj.Select(p => p.Key).Where(k => string.Equals(k, "crewTraining", StringComparison.OrdinalIgnoreCase) && obj[k] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<float>(out float f) && f == 37f).ToArray())
                    { obj.Remove(key); removed++; }
                    foreach (var child in obj.Select(p => p.Value).ToArray()) Strip(child);
                }
                else if (node is System.Text.Json.Nodes.JsonArray array) foreach (var child in array) Strip(child);
            }
            Strip(root);
            File.WriteAllText(builtPath, root.ToJsonString());
            var legacy = OpenUadCampaignSave.Read(builtPath, built.Params, null).Nations[0].Fleet.Single();
            Assert(removed == 1 && legacy.CrewTraining is null && CampaignSimulation.CrewTrainingOf(legacy) == 3f,
                $"an older save without it falls back to the spec: {removed} {legacy.CrewTraining}");
        }
        // The battle's lesson changes the saved crew training; everything else in the state is as imported.
        Assert(player.Fleet[0].ImportedState is { CrewTraining: float learned } && learned != 0.4f &&
            survivor.ImportedState == imported with { CrewTraining = learned }, "imported service and expense inputs survive reload");
        Assert(survivor.ImportedDesignInputs is { BeamAdjustment: 20f, DraughtAdjustment: 10f } inputs &&
            inputs.Components["engine"] == "test_drive" && inputs.Technologies.SequenceEqual(new[] { "drive" }),
            "imported design inputs survive reload");
        Assert(restored.Nations[1].Fleet.Count == 0 && survivor.Condition == player.Fleet[0].Condition &&
            survivor.Condition <= 0.9f, "battle losses and readiness");
        Assert(survivor.Blueprint is { HullPartName: "test_hull", Tech.EngineWeight: 0.9f } blueprint &&
            blueprint.Armor == armor && blueprint.PlacedParts.Single().Grade == 2 &&
            survivor.Spec.Guns[0].Gun.Marks[0] == ship.Spec.Guns[0].Gun.Marks[0], "design and battle armament");
        OpenUadCampaignSave.Write(copy, restored);
        Assert(File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(copy)), "complete campaign round trip");

        var expected = original.NextTurn();
        var actual = restored.NextTurn();
        Assert(expected.Turn == actual.Turn && expected.Month == actual.Month &&
            expected.Nations.Select(n => n.Cash).SequenceEqual(actual.Nations.Select(n => n.Cash)),
            "date and economy after the next turn");
        OpenUadCampaignSave.Write(path, original);
        OpenUadCampaignSave.Write(copy, restored);
        Assert(File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(copy)), "same continued campaign state");
    }

    private static void RandomContinuation()
    {
        using var directory = new SaveDirectory();
        string path = Path.Combine(directory.FullName, "campaign.openuad");
        var rules = FleetBattleTests.Rules();
        var original = Campaign(rules);
        var legacy = new Random(892);
        Assert(original.DeclinePeaceOffer(original.Relations[0]) == legacy.Next(0, 700), "existing peace RNG");
        original.NextTurn();
        legacy.NextInt64();
        Assert(original.DeclinePeaceOffer(original.Relations[0]) == legacy.Next(0, 700), "existing mixed RNG");
        OpenUadCampaignSave.Write(path, original);
        var restored = OpenUadCampaignSave.Read(path, original.Params, rules);
        for (int i = 0; i < 5; i++)
        {
            int cooldown = legacy.Next(0, 700);
            Assert(original.DeclinePeaceOffer(original.Relations[0]) == cooldown &&
                restored.DeclinePeaceOffer(restored.Relations[0]) == cooldown, "resumed RNG sequence");
            original.NextTurn();
            restored.NextTurn();
            legacy.NextInt64();
        }
    }

    private static void FailedWrite()
    {
        using var directory = new SaveDirectory();
        string path = Path.Combine(directory.FullName, "campaign.openuad");
        var rules = FleetBattleTests.Rules();
        var original = Campaign(rules);
        original.Nations[0].Fleet.Add(FleetBattleTests.Ship("A", 0, 14f, 2f, 8f));
        original.Nations[1].Fleet.Add(FleetBattleTests.Ship("B", 1, 2f, 0.05f, 0.2f));
        OpenUadCampaignSave.Write(path, original);
        byte[] before = File.ReadAllBytes(path);
        var engagement = original.BeginFleetBattle(original.Nations[0], original.Nations[1], rules, 3000f, 7);
        Assert(engagement is not null, "fixture must start a battle");
        Throws<InvalidOperationException>(() => OpenUadCampaignSave.Write(path, original));
        original.CancelUnstartedFleetBattle(engagement!);
        original.Nations[0].Cash = double.NaN;
        Throws<ArgumentException>(() => OpenUadCampaignSave.Write(path, original));
        Assert(File.ReadAllBytes(path).SequenceEqual(before) && directory.GetFiles().Length == 1,
            "failed saves preserve the previous file and clean up temporary files");
    }

    private static void InvalidFiles()
    {
        using var directory = new SaveDirectory();
        string path = Path.Combine(directory.FullName, "campaign.openuad");
        var rules = FleetBattleTests.Rules();
        var original = Campaign(rules);
        OpenUadCampaignSave.Write(path, original);
        Throws<ArgumentException>(() => OpenUadCampaignSave.Write(Path.ChangeExtension(path, ".bin"), original));
        Throws<InvalidDataException>(() => OpenUadCampaignSave.Read(path, original.Params, null));
        Throws<InvalidDataException>(() => OpenUadCampaignSave.Read(path, new ParamStore(new Dictionary<string, string>()), rules));
        var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        root["version"] = 99;
        File.WriteAllText(path, root.ToJsonString());
        Throws<InvalidDataException>(() => OpenUadCampaignSave.Read(path, original.Params, rules));
        root["version"] = 4;
        root["turn"] = -1;
        File.WriteAllText(path, root.ToJsonString());
        Throws<InvalidDataException>(() => OpenUadCampaignSave.Read(path, original.Params, rules));
        File.WriteAllText(path, "{\"format\":");
        Throws<JsonException>(() => OpenUadCampaignSave.Read(path, original.Params, rules));
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private static void Assert(bool condition, string detail)
    {
        if (!condition) throw new Exception(detail);
    }

    private sealed class SaveDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("openuad-campaign-");
        public string FullName => _directory.FullName;
        public FileInfo[] GetFiles() => _directory.GetFiles();

        public void Dispose()
        {
            foreach (var file in _directory.GetFiles()) file.Delete();
            _directory.Delete();
        }
    }
}
