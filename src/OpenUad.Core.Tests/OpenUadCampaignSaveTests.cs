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
        yield return ("OpenUAD save rejects active battles and keeps the previous file after a failed write", FailedWrite);
        yield return ("OpenUAD load rejects corrupt, unsupported and incompatible campaigns", InvalidFiles);
        yield return ("Peace offers survive saves, can be declined with a cooldown, and end the war when accepted", PeaceDecisions);
        yield return ("The standalone fleet defeat rule offers peace only after an eligible wartime loss", FleetDefeatPeace);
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
              RepairProgress: 0f, CrewTraining: 0.25f } &&
            fleet[3].ImportedState is { Status: SavedVesselStatus.Mothballed, Port: "port" } &&
            reopened.Nations.First().ImportedEconomy?.CrewPool == 20,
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
        Assert(survivor.ImportedState == imported, "imported service and expense inputs survive reload");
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
