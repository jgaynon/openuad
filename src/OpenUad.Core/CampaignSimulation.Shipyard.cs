using OpenUad.Core.Battle;
using System.Linq;

namespace OpenUad.Core;

public sealed record ShipyardOrder(FleetShip Ship, double PaidCost, int MonthsRemaining);

public sealed partial class CampaignSimulation
{
    /// <summary>OpenUAD's monthly construction estimate for one yard building one ship at a time.</summary>
    public static int ConstructionMonths(float tonnage) =>
        float.IsFinite(tonnage) && tonnage > 0f ? (int)Math.Clamp(Math.Ceiling(tonnage / 4_000d), 1d, 120d) : 0;

    public bool CanPlaceShipOrder(NationState nation, double cost) =>
        IsAtTurnBoundary && nation.IsHuman && Nations.Contains(nation) && double.IsFinite(nation.Cash) &&
        double.IsFinite(cost) && cost > 0d && cost <= nation.Cash && FleetCanReceiveShips(nation);

    /// <summary>
    /// Replaces one of <paramref name="nation"/>'s ships, afloat or under construction, with a copy carrying
    /// <paramref name="spec"/>. Only between turns, so no battle holds the old ship. Returns the replacement, or null.
    /// </summary>
    public FleetShip? ReplaceShipSpec(NationState nation, FleetShip ship, BattleShipSpec spec)
    {
        if (!IsAtTurnBoundary || HasPendingFleetBattle || !Nations.Contains(nation)) return null;
        var replaced = nation.ReplaceShipSpec(ship, spec);
        // A new tonnage can change how crowded the fleet's port is.
        UpdateOwnFleetsAtSea();
        return replaced;
    }

    public bool TryOrderShip(NationState nation, FleetShip ship, double cost)
    {
        int months = ConstructionMonths(ship.Spec.Tonnage);
        if (!CanPlaceShipOrder(nation, cost) || months <= 0 || string.IsNullOrWhiteSpace(ship.Name) ||
            ship.Spec.Name != ship.Name || ship.IsSunk || ship.Condition != 1f || ship.IsStartingShip ||
            (ship.Blueprint is { Name: { Length: > 0 } designName } && IsDesignObsolete(nation, designName)) ||
            nation.Fleet.Any(existing => existing.Name == ship.Name) ||
            nation.Shipyard.Any(order => order.Ship.Name == ship.Name))
            return false;

        nation.ShipyardQueue.Add(new ShipyardOrder(ship, cost, months));
        nation.Cash -= cost;
        return true;
    }

    private bool FleetCanReceiveShips(NationState nation) =>
        FleetTheatre?.StationFor(nation.Id) is null or { Position: FleetPosition.HomePort };

    private void AdvanceShipyard(NationState nation)
    {
        var queue = nation.ShipyardQueue;
        int building = queue.FindIndex(order => order.MonthsRemaining > 0);
        if (building >= 0)
        {
            bool stalled = false;
            if (nation.IsBlockaded)
            {
                float stallChance = Math.Clamp(Params.GetFloat("blockade_shipyard_stall_chance", 0.25f), 0f, 1f);
                if (stallChance > 0f)
                {
                    var random = new BattleRandom(AiPersonality.Mix(
                        $"blockade-shipyard/{nation.Id}/{queue[building].Ship.Name}/{CurrentTurn}", RandomSeed));
                    if (random.NextFloat() < stallChance)
                    {
                        stalled = true;
                        Report("Blockade", $"{nation.DisplayName}'s shipyard work on {queue[building].Ship.Name} stalled by the blockade.");
                    }
                }
            }
            if (!stalled) queue[building] = queue[building] with { MonthsRemaining = queue[building].MonthsRemaining - 1 };
        }
        if (!FleetCanReceiveShips(nation)) return;
        while (queue.Count > 0 && queue[0].MonthsRemaining == 0)
        {
            var finished = queue[0].Ship;
            finished = ApplyConstructionFlaw(finished, nation);
            nation.Fleet.Add(finished);
            nation.ShipsBuilt++;
            queue.RemoveAt(0);
        }
        UpdateOwnFleetsAtSea();
    }

    private static readonly string[] ConstructionFlaws = { "overweight", "underweight", "hull_defects", "weapon_defects" };

    /// <summary>A small deterministic chance when a ship is commissioned that it carries a construction flaw.</summary>
    private FleetShip ApplyConstructionFlaw(FleetShip ship, NationState nation)
    {
        if (ship.ConstructionFlaw is not null) return ship;
        float baseChance = Params.GetFloat("base_flaws_chance", 25f) / 100f;
        float techFactor = 1f;
        if (TechnologyEffects is { Count: > 0 } table)
        {
            float sum = 0f;
            foreach (var tech in nation.Technologies)
                if (tech.IsResearched && table.TryGetValue(tech.Id, out var effects) && effects.TryGetValue("flaws", out float value)) sum += value;
            techFactor = Math.Max(0.01f, 1f + 0.01f * sum);
        }
        float chance = Math.Clamp(baseChance * techFactor, 0f, 1f);
        if (chance <= 0f) return ship;
        var random = new BattleRandom(AiPersonality.Mix($"{nation.Id}/{ship.Name}/flaws/{CurrentTurn}", RandomSeed));
        if (random.NextFloat() >= chance) return ship;
        string flaw = ConstructionFlaws[random.Index(ConstructionFlaws.Length)];
        var flawed = ship with { ConstructionFlaw = flaw };
        var spec = flawed.Spec;
        float cost = flawed.DesignCost ?? (spec.Price > 0f ? spec.Price : 0f);
        return flaw switch
        {
            // The original's four flaw families change weight/cost, hull strength or gunnery.
            "overweight" => flawed with
            {
                DesignCost = cost > 0f ? cost * 1.1f : null,
                Spec = spec with { MaxSpeedKnots = spec.MaxSpeedKnots * 0.95f },
            },
            "underweight" => flawed with { DesignCost = cost > 0f ? cost * 0.95f : null },
            "hull_defects" => flawed with
            {
                Condition = MathF.Min(flawed.Condition, 0.9f),
                Spec = spec with { Survivability = spec.Survivability * 0.9f },
            },
            "weapon_defects" => flawed with { Spec = spec with { Accuracy = spec.Accuracy * 0.9f } },
            _ => flawed,
        };
    }

    private void AdvanceImportedShipyard(NationState nation)
    {
        if (!nation.IsMajorPower || nation.ImportedEconomy is null) return;
        float construction = Params.GetFloat("ship_construction_time_modifier", 1f);
        float commissioning = Params.GetFloat("commissioning_time_mult", 0.2f);
        float blockadeFactor = nation.IsBlockaded
            ? Math.Clamp(1f - Params.GetFloat("blockade_repair_penalty", 0.25f), 0.1f, 1f) : 1f;
        float? load = nation.ImportedSurfaceShipyardLoad;
        float? penalty = null;
        if (load is float tonnage &&
            nation.ImportedConstructionCapacity is > 0f and var capacity)
            penalty = ConstructionPenalty(tonnage, capacity);

        for (int i = nation.Fleet.Count - 1; i >= 0; i--)
        {
            var ship = nation.Fleet[i];
            if (ship.IsSunk || ship.ImportedState is not
                { ConstructionDisplacement: > 0f and var displacement,
                  ConstructionTechnologyFactor: float technology } state) continue;
            // Displacement is the available proxy for the design's measured weight.
            float duration = (5f + MathF.Sqrt(displacement) * construction / 7f) * technology;
            if (!float.IsFinite(duration)) continue;
            switch (state.Status)
            {
                case SavedVesselStatus.Building when state.BuildPaused == false &&
                    state.BuildProgress is >= 0f and <= 100f and var work && penalty is float factor:
                    state = state with { BuildProgress = MathF.Min(100f, work + 100f / RoundedMonths(duration * factor) * blockadeFactor) };
                    if (state.BuildProgress >= 100f - 0.0001f)
                    {
                        state = FinishImportedConstruction(nation, state, displacement);
                        if (state.Status != SavedVesselStatus.Building && nation.ImportedConstructionCapacity is > 0f and var limit)
                        {
                            load -= displacement;
                            penalty = ConstructionPenalty(load.GetValueOrDefault(), limit);
                        }
                    }
                    break;
                case SavedVesselStatus.Commissioning when float.IsFinite(commissioning) && !string.IsNullOrEmpty(state.Port) &&
                    state.RepairProgress is >= 0f and var progress:
                    int months = RoundedMonths(RoundedMonths(duration) * commissioning);
                    float next = MathF.Min(100f, progress + 100f / months);
                    state = state with
                    {
                        RepairProgress = next,
                        Status = next >= 100f - 0.0001f ? SavedVesselStatus.InPort : state.Status,
                    };
                    break;
                default:
                    continue;
            }
            nation.Fleet[i] = ship with { ImportedState = state };
        }
    }

    private SavedVesselState FinishImportedConstruction(NationState nation, SavedVesselState state, float displacement)
    {
        if (nation.ImportedEconomy is not { CrewPool: int pool } economy ||
            state.CommissioningCrewRequired is not int required) return state;
        var controlled = Provinces.Where(p => p.ControllerId == nation.Id).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var ports = ImportedPorts.Where(p => p.ProvinceId is { } province && controlled.Contains(province)).ToArray();
        if (ports.Length == 0) return state;

        SavedPort? port = ports.FirstOrDefault(p => p.Id == state.BuildPort);
        if (port is null)
        {
            var occupied = Nations.SelectMany(n => n.Fleet)
                .Where(s => !s.IsSunk && s.ImportedState is { Port: not null, Status: not SavedVesselStatus.AtSea })
                .ToLookup(s => s.ImportedState!.Port!, StringComparer.Ordinal);
            var available = ports.Where(p => p.EffectiveCapacity is int capacity && occupied[p.Id]
                .Sum(s => s.ImportedState!.ConstructionDisplacement ?? s.Spec.Tonnage) + displacement <= capacity).ToArray();
            if (available.Length > 0)
                port = available[NextCampaignInt(available.Length)];
            else
            {
                var portProvinces = ports.ToLookup(p => p.ProvinceId);
                var local = portProvinces.ElementAt(NextCampaignInt(portProvinces.Count)).ToArray();
                port = local[NextCampaignInt(local.Length)];
            }
        }
        bool hasCrew = required < pool;
        if (hasCrew) nation.ImportedEconomy = economy with { CrewPool = pool - required };
        return state with
        {
            Status = hasCrew ? SavedVesselStatus.Commissioning : SavedVesselStatus.Mothballed,
            BuildProgress = 0f,
            BuildPaused = false,
            BuildPort = null,
            Port = port.Id,
            Location = port.SeaAreaId,
            RepairProgress = hasCrew ? 0f : 100f,
            CrewPercent = hasCrew ? 1f : 0f,
            CrewTraining = hasCrew ? economy.AverageCrewPoolTraining : state.CrewTraining,
            Fuel = 100f,
        };
    }

    internal static float ConstructionPenalty(float load, float capacity) =>
        load <= capacity ? 1f : 1f + 2f * Math.Clamp(load / (2f * capacity), 0f, 1f);

    internal static int RoundedMonths(float months) => (int)Math.Clamp(MathF.Round(months), 1f, 120f);
}
