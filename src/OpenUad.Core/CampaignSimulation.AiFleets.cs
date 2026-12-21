using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    private LoadedGameData? _aiData;
    private ShipCatalog? _aiCatalog;
    private int _aiMaxShipsPerNation = 24;
    private int _aiMaxConcurrentBuilds = 3;
    private IReadOnlySet<string>? _aiSkipNations;

    /// <summary>
    /// Enables deterministic live AI shipbuilding during <see cref="NextTurn"/> for non-human major nations
    /// (skipped for imported vanilla campaigns and any nation in <paramref name="skipNations"/>).
    /// Not serialized; re-apply after loading a save.
    /// </summary>
    public void ConfigureAiShipbuilding(
        LoadedGameData? data,
        ShipCatalog? catalog,
        int maxShipsPerNation = 24,
        int maxConcurrentBuilds = 3,
        IReadOnlySet<string>? skipNations = null)
    {
        _aiData = data;
        _aiCatalog = catalog;
        _aiMaxShipsPerNation = Math.Max(0, maxShipsPerNation);
        _aiMaxConcurrentBuilds = Math.Max(1, maxConcurrentBuilds);
        _aiSkipNations = skipNations;
        if (data is not null && Nations.Any(n => !n.IsHuman && n.Personality is null))
            AssignPersonalities(data);
    }

    /// <summary>
    /// Simulates the pre-game preparation months (battle formulas §21) to populate major nations' starting fleets
    /// using each nation's AI personality <c>buildRatio</c> weights and <see cref="AiShipDesigner"/>.
    /// Returns the total number of ships commissioned or queued across all nations.
    /// </summary>
    public int GenerateStartingFleets(
        LoadedGameData data,
        ShipCatalog catalog,
        bool skipHuman = false,
        int? preparationYears = null,
        int maxShipsPerNation = 24,
        IReadOnlySet<string>? skipNations = null)
    {
        float years = preparationYears ?? Params.GetFloat("fleet_generation_years", 5f);
        int months = Math.Max(0, (int)(years * 12f));
        if (months == 0 || maxShipsPerNation <= 0) return 0;

        int indexChance = Math.Max(1, (int)MathF.Round(Params.GetFloat("fleet_generation_index_chance", 8f)));
        float percentChance = Math.Clamp(Params.GetFloat("fleet_generation_chance", 25f), 0f, 100f);
        var random = new BattleRandom(AiPersonality.Mix("fleet_prewarm", RandomSeed));

        int totalOrdered = 0;
        var majors = Nations.Where(n => n.IsMajorPower).ToList();
        for (int turn = -months; turn <= -1; turn++)
        {
            for (int i = 0; i < majors.Count; i++)
            {
                var nation = majors[i];
                if ((skipHuman && nation.IsHuman) || skipNations?.Contains(nation.Id) == true) continue;
                bool due = Math.Abs(turn - i) % indexChance == 0 || random.Chance(percentChance);
                if (due)
                {
                    totalOrdered += AiManageFleet(nation, data, catalog, StartYear, prewarming: true,
                        maxOrders: 5, random, maxShipsPerNation);
                }
            }
            // Advance AI shipyard queues each preparation month so hulls launch before turn 0.
            foreach (var nation in majors)
            {
                if ((skipHuman && nation.IsHuman) || skipNations?.Contains(nation.Id) == true) continue;
                AdvanceShipyard(nation);
            }
        }

        return totalOrdered;
    }

    private void RunAiShipbuilding(NationState nation)
    {
        if (_aiData is null || _aiCatalog is null || _aiMaxShipsPerNation <= 0) return;
        if (nation.IsHuman || !nation.IsMajorPower || nation.ImportedEconomy is not null) return;
        if (_aiSkipNations?.Contains(nation.Id) == true) return;
        if (nation.Shipyard.Count >= _aiMaxConcurrentBuilds) return;

        int year = StartYear + CurrentTurn / 12;
        var random = new BattleRandom(AiPersonality.Mix($"{nation.Id}:ai_build:{CurrentTurn}", RandomSeed));
        int budgetSlots = _aiMaxConcurrentBuilds - nation.Shipyard.Count;
        AiManageFleet(nation, _aiData, _aiCatalog, year, prewarming: false,
            maxOrders: Math.Min(2, budgetSlots), random, _aiMaxShipsPerNation);
    }

    /// <summary>
    /// Runs one AI fleet-building pass for <paramref name="nation"/>: orders up to <paramref name="maxOrders"/>
    /// ships chosen by the nation's personality <c>buildRatio</c> deficit. Returns the number of orders placed.
    /// </summary>
    public int AiManageFleet(
        NationState nation,
        LoadedGameData data,
        ShipCatalog catalog,
        int year,
        bool prewarming,
        int maxOrders,
        BattleRandom random,
        int maxShipsPerNation = 24)
    {
        if (!Nations.Contains(nation) || maxOrders <= 0 || !double.IsFinite(nation.Cash) || nation.Cash <= 0d)
            return 0;

        int ordered = 0;
        double reserve = prewarming ? 0d : Math.Max(0d, nation.StateBudget * 0.05d);
        for (int attempt = 0; attempt < maxOrders; attempt++)
        {
            int activeCount = nation.Fleet.Count(s => !s.IsSunk) + nation.Shipyard.Count;
            if (activeCount >= maxShipsPerNation) break;

            string? shipClass = PickAiBuildClass(nation, catalog, random);
            if (shipClass is null) break;

            string name = NextAiShipName(nation, shipClass);
            var designed = AiShipDesigner.DesignShip(data, catalog, nation.Id, shipClass, year, name, random);
            if (designed is not { } result) break;

            var (ship, cost) = result;
            if (!double.IsFinite(cost) || cost <= 0d) break;
            if (nation.Cash - cost < reserve) break;

            if (!TryOrderAiShip(nation, ship, cost)) break;
            ordered++;
        }

        return ordered;
    }

    /// <summary>
    /// Orders a ship into an AI nation's shipyard queue (separate from the human-only <see cref="TryOrderShip"/>).
    /// </summary>
    public bool TryOrderAiShip(NationState nation, FleetShip ship, double cost)
    {
        int months = ConstructionMonths(ship.Spec.Tonnage);
        if (!Nations.Contains(nation) || months <= 0 || !double.IsFinite(cost) || cost <= 0d ||
            !double.IsFinite(nation.Cash) || cost > nation.Cash ||
            string.IsNullOrWhiteSpace(ship.Name) || ship.Spec.Name != ship.Name ||
            ship.IsSunk || ship.Condition != 1f || ship.IsStartingShip ||
            nation.Fleet.Any(existing => existing.Name == ship.Name) ||
            nation.Shipyard.Any(order => order.Ship.Name == ship.Name))
            return false;

        nation.ShipyardQueue.Add(new ShipyardOrder(ship, cost, months));
        nation.Cash -= cost;
        return true;
    }

    /// <summary>
    /// Picks a surface ship class with a positive build ratio whose current fleet share is below its target share,
    /// matching §21's <c>GetShipBuildRatio</c> deficit selection.
    /// </summary>
    public static string? PickAiBuildClass(NationState nation, ShipCatalog catalog, BattleRandom random)
    {
        var weighted = new List<(string ShipClass, float Ratio)>();
        foreach (string shipClass in AiShipDesigner.SurfaceClasses)
        {
            if (!catalog.ShipTypes.ContainsKey(shipClass)) continue;
            if (!catalog.Parts.Values.Any(p => p.Type == "hull" &&
                p.Params.ShipType.Equals(shipClass, StringComparison.OrdinalIgnoreCase) && p.TonnageMax > 0f))
                continue;
            float ratio = nation.Personality is { } p && p.BuildRatios.ContainsKey(shipClass)
                ? p.GetShipBuildRatio(shipClass)
                : 1f;
            if (ratio > 0f) weighted.Add((shipClass, ratio));
        }
        if (weighted.Count == 0) return null;

        float totalRatio = weighted.Sum(w => w.Ratio);
        var active = nation.Fleet.Where(s => !s.IsSunk)
            .Concat(nation.Shipyard.Select(o => o.Ship))
            .ToList();
        int totalShips = active.Count;

        var deficit = new List<(string ShipClass, float Ratio)>();
        if (totalShips > 0)
        {
            foreach (var (shipClass, ratio) in weighted)
            {
                float targetShare = ratio / totalRatio;
                float currentShare = active.Count(s => s.ShipClass.Equals(shipClass, StringComparison.OrdinalIgnoreCase)) / (float)totalShips;
                if (currentShare < targetShare) deficit.Add((shipClass, ratio));
            }
        }
        var pool = deficit.Count > 0 ? deficit : weighted;
        float poolWeight = pool.Sum(p => p.Ratio);
        float pick = random.NextFloat() * poolWeight;
        float acc = 0f;
        foreach (var (shipClass, ratio) in pool)
        {
            acc += ratio;
            if (pick <= acc) return shipClass;
        }
        return pool[^1].ShipClass;
    }

    private static string NextAiShipName(NationState nation, string shipClass)
    {
        string prefix = $"{nation.DisplayName} {shipClass.ToUpperInvariant()}";
        int index = nation.Fleet.Count(s => s.ShipClass.Equals(shipClass, StringComparison.OrdinalIgnoreCase)) +
                    nation.Shipyard.Count(o => o.Ship.ShipClass.Equals(shipClass, StringComparison.OrdinalIgnoreCase)) + 1;
        string name = $"{prefix} {index}";
        while (nation.Fleet.Any(s => s.Name == name) || nation.Shipyard.Any(o => o.Ship.Name == name))
            name = $"{prefix} {++index}";
        return name;
    }
}
