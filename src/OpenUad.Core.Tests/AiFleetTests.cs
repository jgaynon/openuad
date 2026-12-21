using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenUad.Core;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

internal static class AiFleetTests
{
    public static IEnumerable<(string Name, Action Body)> All()
    {
        yield return ("AiPersonality parses buildRatio weights and falls back to default_ai", BuildRatiosParsing);
        yield return ("AiShipDesigner builds battle-ready warships across surface classes", DesignsAllSurfaceClasses);
        yield return ("GenerateStartingFleets populates deterministic major-nation fleets and round-trips through OpenUadCampaignSave", PreGameFleetGenerationAndRoundTrip);
        yield return ("AI-generated fleets resolve a tactical battle cleanly", AiGeneratedFleetsFight);
        yield return ("Live AI shipbuilding orders and commissions ships deterministically during NextTurn", LiveAiShipbuilding);
        yield return ("AI ship orders keep the treasury reserve and commission on the construction clock", AiBudgetAndOrderTiming);
        yield return ("Imported AI tech-budget timing matches the next vanilla save snapshot", ImportedAiBudgetTiming);
    }

    private static void BuildRatiosParsing()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var personalities = AiPersonality.FromGameData(data);
        Assert(personalities.TryGetValue("britain_ai", out var britain), "britain_ai must exist");
        Assert(britain!.GetShipBuildRatio("bb") > 0f && britain.GetShipBuildRatio("bc") > 0f &&
               britain.GetShipBuildRatio("dd") > 0f, "britain_ai must have BB, BC, and DD ratios");

        Assert(personalities.TryGetValue("torpedostriker_ai", out var torpedo), "torpedostriker_ai must exist");
        Assert(torpedo!.GetShipBuildRatio("dd") > torpedo.GetShipBuildRatio("bb"),
            "torpedostriker_ai should favor destroyers over battleships");
        Assert(torpedo.GetShipBuildRatio("missing_class") == 0f, "unknown class returns 0");
        Assert(personalities.TryGetValue("german_ai", out var german) && MathF.Abs(german.TechMod - 0.495f) < 0.001f &&
               MathF.Abs(german.TrainingMod - 0.132f) < 0.001f && MathF.Abs(german.ShipyardMod - 0.132f) < 0.001f &&
               MathF.Abs(german.TransportMod - 0.1716f) < 0.001f && MathF.Abs(german.Shipbuilding - 0.5866667f) < 0.001f,
            "AI personality budget multipliers parse from the table");
    }

    private static void DesignsAllSurfaceClasses()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var random = new BattleRandom(42UL);

        foreach (string shipClass in AiShipDesigner.SurfaceClasses)
        {
            var designed = AiShipDesigner.DesignShip(data, catalog, "britain", shipClass, 1900, $"HMS Test {shipClass}", random);
            Assert(designed is not null, $"expected a valid design for class '{shipClass}'");
            var (ship, cost) = designed!.Value;
            Assert(ship.Name == ship.Spec.Name && ship.ShipClass == shipClass, $"ship identity mismatch for {shipClass}");
            Assert(!string.IsNullOrEmpty(ship.HullPartName), $"expected HullPartName for AI-built {shipClass}");
            Assert(ship.Spec.Tonnage > 0f && float.IsFinite(ship.Spec.Tonnage), $"invalid tonnage for {shipClass}");
            Assert(ship.Spec.Length > 0f && ship.Spec.Beam > 0f, $"invalid dimensions for {shipClass}");
            Assert(ship.Spec.Guns.Count > 0, $"expected guns on {shipClass}");
            Assert(ship.Spec.Armor.BeltInches > 0f, $"expected belt armor on {shipClass}");
            Assert(ship.Spec.TotalCrew > 0f, $"expected crew on {shipClass}");
            Assert(cost > 0f && float.IsFinite(cost), $"invalid cost for {shipClass}");
        }
    }

    private static void PreGameFleetGenerationAndRoundTrip()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);

        var simA = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 1900);
        simA.BattleRules = new BattleRules(data.Params, PenetrationTable.FromGameData(data));
        int orderedA = simA.GenerateStartingFleets(data, catalog, skipHuman: false, maxShipsPerNation: 12);

        var simB = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 1900);
        simB.BattleRules = new BattleRules(data.Params, PenetrationTable.FromGameData(data));
        int orderedB = simB.GenerateStartingFleets(data, catalog, skipHuman: false, maxShipsPerNation: 12);

        Assert(orderedA > 0 && orderedA == orderedB, $"fleet generation must be positive and deterministic ({orderedA} vs {orderedB})");
        foreach (var nationA in simA.Nations.Where(n => n.IsMajorPower))
        {
            var nationB = simB.Nations.First(n => n.Id == nationA.Id);
            Assert(nationA.Fleet.Count > 0, $"major nation {nationA.Id} should commission ships during pre-warm");
            Assert(nationA.Fleet.Count == nationB.Fleet.Count && nationA.Shipyard.Count == nationB.Shipyard.Count,
                $"determinism mismatch for {nationA.Id}");
            Assert(Math.Abs(nationA.Cash - nationB.Cash) < 1e-6, $"cash mismatch for {nationA.Id}");
            Assert(nationA.Fleet.Select(s => s.Name).SequenceEqual(nationB.Fleet.Select(s => s.Name)),
                $"ship name order mismatch for {nationA.Id}");
        }

        // skipHuman leaves the player fleetless while AI majors still build.
        var skipSim = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 1900);
        skipSim.GenerateStartingFleets(data, catalog, skipHuman: true, maxShipsPerNation: 8);
        var human = skipSim.Nations.First(n => n.IsHuman);
        Assert(human.Fleet.Count == 0 && human.Shipyard.Count == 0, "skipHuman must leave the player without generated ships");
        Assert(skipSim.Nations.Any(n => !n.IsHuman && n.Fleet.Count > 0), "AI nations must still generate fleets with skipHuman");

        // Save/reload round-trip must preserve all AI fleets and shipyard queues.
        string folder = Directory.CreateTempSubdirectory("openuad-ai-fleet").FullName;
        try
        {
            string path = Path.Combine(folder, "ai-fleets.openuad");
            OpenUadCampaignSave.Write(path, simA);
            var reloaded = OpenUadCampaignSave.Read(path, simA.Params, simA.BattleRules);
            foreach (var nation in simA.Nations)
            {
                var twin = reloaded.Nations.First(n => n.Id == nation.Id);
                Assert(twin.Fleet.Count == nation.Fleet.Count, $"reload fleet count mismatch for {nation.Id}");
                Assert(twin.Shipyard.Count == nation.Shipyard.Count, $"reload shipyard count mismatch for {nation.Id}");
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void AiGeneratedFleetsFight()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var sim = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 77);
        var rules = new BattleRules(data.Params, PenetrationTable.FromGameData(data));
        sim.BattleRules = rules;
        sim.GenerateStartingFleets(data, catalog, skipHuman: false, maxShipsPerNation: 8);

        var britain = sim.Nations.First(n => n.Id == "britain");
        var germany = sim.Nations.First(n => n.Id == "germany");
        Assert(britain.Fleet.Count > 0 && germany.Fleet.Count > 0, "both nations need generated fleets");

        var result = BattleResolver.Resolve(
            rules,
            britain.Fleet.Take(3).ToList(),
            germany.Fleet.Take(3).ToList(),
            rangeMeters: 6000f,
            seed: 123UL,
            maxSeconds: 1800f);
        Assert(result.Ships.Count > 0 && result.Duration > 0f, "battle between AI fleets must run");
        Assert(result.Ships.Any(s => s.DamageTaken > 0f), "battle between AI fleets must deal damage");
    }

    private static void LiveAiShipbuilding()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var sim = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 2026);
        var skip = new HashSet<string>(StringComparer.Ordinal) { "germany" };
        sim.ConfigureAiShipbuilding(data, catalog, maxShipsPerNation: 6, maxConcurrentBuilds: 2, skipNations: skip);

        for (int turn = 0; turn < 12; turn++) sim.NextTurn();

        var human = sim.Nations.First(n => n.IsHuman);
        var skipped = sim.Nations.First(n => n.Id == "germany");
        Assert(human.Fleet.Count == 0 && human.Shipyard.Count == 0, "live AI shipbuilding must not order ships for the player");
        Assert(skipped.Fleet.Count == 0 && skipped.Shipyard.Count == 0, "live AI shipbuilding must respect skipNations");

        var aiMajors = sim.Nations.Where(n => n.IsMajorPower && !n.IsHuman && !skip.Contains(n.Id)).ToList();
        Assert(aiMajors.Any(n => n.Fleet.Count > 0 || n.Shipyard.Count > 0), "AI majors must order/commission ships during play");
        Assert(aiMajors.All(n => n.Fleet.Count + n.Shipyard.Count <= 6), "AI majors must respect maxShipsPerNation");
        Assert(aiMajors.All(n => n.Shipyard.Count <= 2), "AI majors must respect maxConcurrentBuilds");

        // Save/reload lockstep with live AI shipbuilding re-applied.
        string folder = Directory.CreateTempSubdirectory("openuad-ai-live").FullName;
        try
        {
            string path = Path.Combine(folder, "live.openuad");
            OpenUadCampaignSave.Write(path, sim);
            var reloaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
            reloaded.ConfigureAiShipbuilding(data, catalog, maxShipsPerNation: 6, maxConcurrentBuilds: 2, skipNations: skip);

            sim.NextTurn();
            reloaded.NextTurn();
            foreach (var n in sim.Nations)
            {
                var twin = reloaded.Nations.First(m => m.Id == n.Id);
                Assert(twin.Fleet.Count == n.Fleet.Count && twin.Shipyard.Count == n.Shipyard.Count,
                    $"live AI shipbuilding diverged on {n.Id}");
                Assert(Math.Abs(twin.Cash - n.Cash) <= 1e-6, $"live AI shipbuilding cash diverged on {n.Id}");
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void AiBudgetAndOrderTiming()
    {
        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var sim = CampaignFactory.CreateFromData(data, 1900, "britain", CampaignDifficulty.Normal, seed: 2026);
        var nation = sim.Nations.First(n => n.IsMajorPower && !n.IsHuman && n.ImportedEconomy is null);
        // The AI keeps 5% of state budget in reserve: at 501 cash with a 10,000 budget (reserve 500) no ship fits.
        nation.StateBudget = 10_000;
        nation.Cash = 501;
        int blocked = sim.AiManageFleet(nation, data, catalog, 1900, prewarming: false, maxOrders: 2,
            new BattleRandom(3), maxShipsPerNation: 24);
        Assert(blocked == 0 && nation.Shipyard.Count == 0 && Math.Abs(nation.Cash - 501) < 1e-6,
            "AI orders must stop before spending into the 5% treasury reserve");

        // An affordable order pays its cost immediately and enters the yard for the full construction period.
        nation.StateBudget = 1_000_000_000;
        nation.Cash = 5_000_000_000;
        int ordered = sim.AiManageFleet(nation, data, catalog, 1900, prewarming: false, maxOrders: 1,
            new BattleRandom(3), maxShipsPerNation: 24);
        Assert(ordered == 1 && nation.Shipyard.Count == 1, $"expected one AI order, got {ordered}");
        var order = nation.Shipyard[0];
        int expectedMonths = CampaignSimulation.ConstructionMonths(order.Ship.Spec.Tonnage);
        Assert(order.MonthsRemaining == expectedMonths && expectedMonths > 0,
            $"AI order should start at {expectedMonths} months, got {order.MonthsRemaining}");
        Assert(Math.Abs(nation.Cash - (5_000_000_000 - order.PaidCost)) < 1e-3, "AI order cost is paid up front");
        Assert(order.Ship.HullPartName.Length > 0 && order.Ship.Condition == 1f && order.Ship.DesignCost > 0,
            "AI order carries its hull and design cost");

        // One turn of the shipyard clock ticks construction (or commissions it when the clock reaches zero).
        string name = order.Ship.Name;
        sim.NextTurn();
        bool commissioned = nation.Fleet.Any(s => s.Name == name);
        Assert(commissioned || nation.Shipyard.Any(o => o.Ship.Name == name && o.MonthsRemaining == expectedMonths - 1),
            "AI ship order should advance one construction month per turn");
    }

    private static void ImportedAiBudgetTiming()
    {
        // Local copied saves only; synthetic CI runs without fixtures keep the rest of the suite green.
        string? root = Environment.GetEnvironmentVariable("OPENUAD_BATTLE_FIXTURES");
        if (string.IsNullOrWhiteSpace(root)) return;
        string previousPath = Path.Combine(root, "iso-base", "t2.bin");
        string nextPath = Path.Combine(root, "iso-base", "t3.bin");
        if (!File.Exists(previousPath) || !File.Exists(nextPath)) return;

        var data = BattleFixtures.LoadVanillaTables();
        var catalog = ShipCatalog.FromGameData(data);
        var previous = CampaignSave.Read(UadSaveReader.ReadFile(previousPath));
        var next = CampaignSave.Read(UadSaveReader.ReadFile(nextPath));
        var sim = CampaignFactory.FromSave(previous, data, catalog,
            humanPlayerId: previous.HumanPlayerId ?? "china", difficulty: null, ruleset: null);
        sim.NextTurn();

        foreach (string id in new[] { "britain", "germany", "russia" })
        {
            var nation = sim.Nations.First(n => n.Id == id);
            var savedNation = next.Nations.First(n => string.Equals(n.Name, id, StringComparison.OrdinalIgnoreCase));
            float saved = savedNation.ResearchBudgetPercent ?? throw new Exception($"missing saved research budget for {id}");
            Assert(MathF.Abs(nation.TechBudgetPercent - saved) <= 1.5f,
                $"{id} tech budget after one step {nation.TechBudgetPercent:F1} should track saved {saved:F1}");
            var savedEconomy = savedNation.EconomyInputs ?? throw new Exception($"missing saved economy for {id}");
            Assert(MathF.Abs(nation.ImportedEconomy!.TransportInvestment - savedEconomy.TransportInvestment) <= 0.02f,
                $"{id} transport budget {nation.ImportedEconomy.TransportInvestment:F2} should track saved {savedEconomy.TransportInvestment:F2}");
            Assert(MathF.Abs((nation.ImportedEconomy.TrainingBudgetFraction ?? 0f) - (savedEconomy.TrainingBudgetFraction ?? 0f)) <= 0.05f,
                $"{id} training budget {nation.ImportedEconomy.TrainingBudgetFraction:F2} should track saved {savedEconomy.TrainingBudgetFraction:F2}");
            Assert(nation.ImportedEconomy.ShipyardExpansionMonthsLeft == savedEconomy.ShipyardExpansionMonthsLeft &&
                   nation.ImportedEconomy.ShipyardExpansionTotalMonths == savedEconomy.ShipyardExpansionTotalMonths &&
                   MathF.Abs(nation.ImportedEconomy.ShipyardExpansionAmount - savedEconomy.ShipyardExpansionAmount) <= 1f,
                $"{id} shipyard development clock should track saved {savedEconomy.ShipyardExpansionMonthsLeft}/{savedEconomy.ShipyardExpansionTotalMonths}/{savedEconomy.ShipyardExpansionAmount:F0}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
