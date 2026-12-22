using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Core.Battle;

/// <summary>A warship in a fleet: its battle specification plus how much fight is left in it.</summary>
public sealed record FleetShip(string Name, string ShipClass, BattleShipSpec Spec)
{
    /// <summary>The original design retained for rebuilding the ship's tactical outfit.</summary>
    public ShipBlueprint? Blueprint { get; init; }
    /// <summary>The <c>parts.csv</c> hull name, retained so AI-built and imported vanilla ships render with real hull prefabs.</summary>
    public string? HullPartName { get; init; }
    /// <summary>Saved part placements for an imported vanilla ship, enabling exact prefab reconstruction in battle.</summary>
    public IReadOnlyList<SavedShipPart>? SavedParts { get; init; }
    /// <summary>
    /// Crew training, 0 to 100, for a ship OpenUAD built, once the campaign has trained it. Kept here rather than in
    /// <see cref="Spec"/>, whose identity the client uses to find the ship's outfit.
    /// </summary>
    public float? CrewTraining { get; init; }
    public bool IsStartingShip { get; init; }
    /// <summary>A transport built for one convoy battle; it belongs to no fleet and is not written back.</summary>
    public bool IsBattleTransport { get; init; }
    /// <summary>Cargo tonnage carried by a convoy transport (0 for combatants).</summary>
    public float CargoTons { get; init; }
    /// <summary>The ship's role (0 in being, 1 sea control, 2 limited, 3 invade, 4 protect, 5 defend).</summary>
    public int Role { get; init; }
    /// <summary>Refit priority: 0 low, 1 medium, 2 high, 3 very high.</summary>
    public int RepairPriority { get; init; } = 1;
    /// <summary>A ship OpenUAD built itself that the player laid up; imported ships use the saved status instead.</summary>
    public bool Mothballed { get; init; }
    /// <summary>A ship OpenUAD built itself that is being refitted to another design.</summary>
    public bool Refitting { get; init; }
    public float RefitProgress { get; init; }
    public bool RefitPaused { get; init; }
    public int RefitMonths { get; init; }
    public BattleShipSpec? RefitSpec { get; init; }
    public ShipBlueprint? RefitBlueprint { get; init; }
    public string? RefitHullPartName { get; init; }
    public float? RefitDesignCost { get; init; }
    /// <summary>A random construction flaw given when the ship was commissioned (overweight, underweight, hull_defects, weapon_defects).</summary>
    public string? ConstructionFlaw { get; init; }
    public SavedVesselState? ImportedState { get; init; }
    public SavedShipDesignInputs? ImportedDesignInputs { get; init; }
    /// <summary>
    /// Fuel aboard, 0 to 100, for a ship OpenUAD built itself; imported ships keep theirs in <see cref="ImportedState"/>.
    /// </summary>
    public float Fuel { get; init; } = 100f;
    /// <summary>The ship's range in km. Without it the ship burns no fuel.</summary>
    public int? RangeKm { get; init; }
    /// <summary>The design's price, for a ship OpenUAD built itself. Its monthly upkeep follows from it; without one the ship is kept for free.</summary>
    public float? DesignCost { get; init; }
    internal bool IsAvailable => !IsSunk && Condition > 0f && !Mothballed && !Refitting &&
        ImportedState is null or { Status: SavedVesselStatus.InPort or SavedVesselStatus.AtSea };

    /// <summary>0 to 1: hull, machinery and crew readiness. Repairs raise it; battle damage lowers it.</summary>
    public float Condition { get; init; } = 1f;
    public bool IsSunk { get; init; }
}

/// <summary>What one ship came through with.</summary>
public sealed record ShipBattleResult(string Name, int Side, bool Sunk, string? SinkReason, float SunkAt,
    float StructureRatio, float FloodingRatio, float DamageTaken, float FuelBurned = 0f)
{
    /// <summary>The damage the ship did to enemy ships.</summary>
    public float DamageDealt { get; init; }
    /// <summary>The crew the ship lost.</summary>
    public float CrewLost { get; init; }
    /// <summary>The share of the complement aboard at the end, 0 to 1; null when the ship has no complement.</summary>
    public float? CrewShareAfter { get; init; }

    /// <summary>The fuel left, 0 to 100, after burning <see cref="FuelBurned"/> from <paramref name="fuel"/> with a range of <paramref name="rangeKm"/> km.</summary>
    public static float FuelAfter(float fuel, float burned, int rangeKm) =>
        rangeKm > 0 ? Math.Clamp(fuel - 100f * burned / (rangeKm + 1f), 0f, 100f) : fuel;

    /// <summary>0 to 1: the sum of section damage over the ship's sections, spread over its hit points.</summary>
    public float DamageShare => Math.Clamp(StructureRatio, 0f, 1f);
}

/// <summary>The outcome of a fleet battle fought by <see cref="BattleResolver"/>.</summary>
public sealed record FleetBattleResult(int Winner, float Duration, IReadOnlyList<ShipBattleResult> Ships)
{
    public IEnumerable<ShipBattleResult> Sunk => Ships.Where(s => s.Sunk);
    /// <summary>Total cargo tonnage carried by convoy transports in this battle.</summary>
    public float ConvoyCargoTotal { get; init; }
    /// <summary>Cargo tonnage lost with sunk convoy transports in this battle.</summary>
    public float ConvoyCargoLost { get; init; }
    /// <summary>Convoy losses written back to each nation's transport economy by a campaign battle.</summary>
    public IReadOnlyList<TransportLossReport> TransportLosses { get; init; } = Array.Empty<TransportLossReport>();
}

/// <summary>One nation's convoy losses from a campaign battle.</summary>
public sealed record TransportLossReport(string NationId, string NationName, int TransportsLost, float Displacement,
    float CapacityLost, float IncomePenalty, float GdpPenalty, float EnemyWarScore);

/// <summary>A fleet encounter that can be stepped by a tactical view or driven to completion headlessly.</summary>
public sealed partial class FleetEngagement
{
    private readonly float _maxSeconds;
    public IReadOnlyList<FleetShip> Fleet { get; }
    public BattleSimulation Simulation { get; }
    public FleetBattleResult? Result { get; private set; }
    private int? _forcedWinner;

    /// <summary>The conditions rolled for this battle, if any were.</summary>
    public BattleWeather? Weather { get; internal set; }

    /// <summary>The campaign battle type drawn for this battle, if any was.</summary>
    public CampaignBattleType? BattleType { get; internal set; }

    /// <summary>The battle type's objectives and time limit, when it has them; they can decide the battle.</summary>
    public BattleObjectiveSet? Objectives { get; internal set; }
    /// <summary>When true, met objectives wait for the player to claim them or fight on instead of ending at once.</summary>
    public bool OfferFightOn { get; set; }
    private const float _closeThresholdMeters = 1500f;

    private static float CloseThreshold(BattleObjectiveSet? objectives)
    {
        if (objectives is null) return _closeThresholdMeters;
        var own = objectives.MainSide == objectives.AttackerSide ? objectives.Attacker : objectives.Defender;
        foreach (var objective in own)
            if (objective.Kind == BattleObjectiveKind.Close && objective.ThresholdMeters is float meters && meters > 0f)
                return meters;
        return _closeThresholdMeters;
    }

    internal FleetEngagement(BattleSimulation simulation, FleetShip[] fleet, float maxSeconds, BattleObjectiveSet? objectives = null)
    {
        Simulation = simulation;
        Fleet = Array.AsReadOnly(fleet);
        _maxSeconds = maxSeconds;
        Objectives = objectives;
        FinishIfReady();
    }

    private ObjectiveShip[] ObjectiveShips() => Simulation.Ships.Select((ship, index) =>
        new ObjectiveShip(ship.Spec.Side, Fleet[index].ShipClass, ship.Spec.Tonnage, ship.IsSunk)).ToArray();

    public IReadOnlyList<BattleEvent> Step()
    {
        if (Result is not null) return Array.Empty<BattleEvent>();
        var events = Simulation.NextTick();
        FinishIfReady();
        return events;
    }

    public FleetBattleResult Resolve()
    {
        float capSeconds = float.IsFinite(_maxSeconds) && _maxSeconds > 0f ? _maxSeconds : BattleResolver.DefaultMaxSeconds;
        int maxSteps = Math.Max(1, (int)MathF.Ceiling(capSeconds / BattleSimulation.TickSeconds)) + 16;
        for (int i = 0; Result is null && i < maxSteps; i++) Step();
        if (Result is null) FinishIfReady(force: true);
        return Result!;
    }

    /// <summary>
    /// Leaves the battle for <paramref name="side"/> when it may (<see cref="BattleSimulation.CanLeave"/>): the battle ends
    /// where it stands and is decided by the harm each side has taken. False, changing nothing, when it may not.
    /// </summary>
    public bool Leave(int side)
    {
        if (Result is not null || !Simulation.CanLeave(side)) return false;
        FinishIfReady(force: true);
        return true;
    }

    /// <summary>True when the main side's objectives are met now and may be claimed, ending the battle in its favour.</summary>
    public bool CanMeetObjectivesNow()
    {
        if (Result is not null || Objectives is not { } objectives || Simulation.Winner is not null) return false;
        var own = objectives.MainSide == objectives.AttackerSide ? objectives.Attacker : objectives.Defender;
        if (own.Any(o => o.Kind == BattleObjectiveKind.Close) &&
            Simulation.CloseObjectiveMet(objectives.MainSide, CloseThreshold(objectives))) return true;
        return BattleObjectives.Winner(objectives, ObjectiveShips(), timeUp: false) is not null;
    }

    /// <summary>Claims the objectives as met now, ending the battle and awarding it to the side the objectives favour.</summary>
    public bool MeetObjectivesNow()
    {
        if (!CanMeetObjectivesNow() || Objectives is not { } objectives) return false;
        var own = objectives.MainSide == objectives.AttackerSide ? objectives.Attacker : objectives.Defender;
        _forcedWinner = own.Any(o => o.Kind == BattleObjectiveKind.Close) &&
            Simulation.CloseObjectiveMet(objectives.MainSide, CloseThreshold(objectives))
            ? objectives.MainSide
            : BattleObjectives.Winner(objectives, ObjectiveShips(), timeUp: false);
        FinishIfReady(force: true);
        return Result is not null;
    }

    private void FinishIfReady(bool force = false)
    {
        int? winner = _forcedWinner ?? Simulation.Winner;
        // A side with nothing left settles the battle; otherwise the objectives come first. A battle the simulation
        // ends with both fleets afloat (nobody fires any more) is over as if its time were up.
        bool eliminated = winner is not null && Simulation.Ships.GroupBy(s => s.Spec.Side).Count(g => g.Any(s => !s.IsSunk)) < 2;
        if (!force && !eliminated)
        {
            float limit = Objectives is { TimeLimitSeconds: > 0f and var own } ? MathF.Min(_maxSeconds, own) : _maxSeconds;
            bool timeUp = winner is not null || Simulation.Time >= limit;
            int? decided = null;
            if (Objectives is { } objectives)
            {
                var mainObjectives = objectives.MainSide == objectives.AttackerSide ? objectives.Attacker : objectives.Defender;
                if (mainObjectives.Any(o => o.Kind == BattleObjectiveKind.Close) &&
                    Simulation.CloseObjectiveMet(objectives.MainSide, CloseThreshold(objectives)))
                    decided = objectives.MainSide;
                else
                    decided = BattleObjectives.Winner(objectives, ObjectiveShips(), timeUp);
            }
            if (decided is int decidedWinner)
            {
                if (OfferFightOn && !timeUp)
                {
                    // The player may claim the objectives now or fight on; the result stays open until then.
                    if (winner is null) return;
                }
                else winner = decidedWinner;
            }
            else if (winner is null && !timeUp) return;
        }

        var outcomes = Simulation.Ships.Select((ship, index) => new ShipBattleResult(
            Fleet[index].Name, ship.Spec.Side, ship.IsSunk, ship.SinkReason, ship.SunkAt,
            ship.StructureRatio, ship.FloodingRatio, ship.Sections.Sum(s => s.Damage), ship.FuelBurned)
            { DamageDealt = ship.DamageDealt, CrewLost = ship.CrewLost, CrewShareAfter = ship.Spec.TotalCrew > 0f ? ship.CrewPercents : null }).ToArray();
        float cargoTotal = 0f, cargoLost = 0f;
        for (int i = 0; i < Fleet.Count; i++)
        {
            if (!Fleet[i].IsBattleTransport || !(Fleet[i].CargoTons > 0f)) continue;
            cargoTotal += Fleet[i].CargoTons;
            if (outcomes[i].Sunk) cargoLost += Fleet[i].CargoTons;
        }
        Result = new FleetBattleResult(winner ?? BattleResolver.Decide(Simulation),
            Simulation.Time, Array.AsReadOnly(outcomes))
        {
            ConvoyCargoTotal = cargoTotal,
            ConvoyCargoLost = cargoLost,
        };
    }
}

/// <summary>
/// Fights two fleets with <see cref="BattleSimulation"/> and reports what each ship took, so a campaign can
/// apply the losses. The simulation itself is deterministic for a given seed and ship order.
/// </summary>
public static class BattleResolver
{
    public const float DefaultMaxSeconds = 4f * 3600f;

    /// <param name="first">The ships of side 0.</param>
    /// <param name="second">The ships of side 1.</param>
    /// <param name="rangeMeters">How far apart the fleets start.</param>
    /// <param name="maxSeconds">When nobody has won by then, the side with less damage wins.</param>
    public static FleetBattleResult Resolve(BattleRules rules, IReadOnlyList<FleetShip> first, IReadOnlyList<FleetShip> second,
        float rangeMeters, ulong seed, float maxSeconds = DefaultMaxSeconds, BattleConditions? conditions = null) =>
        Start(rules, first, second, rangeMeters, seed, maxSeconds, conditions).Resolve();

    public static FleetEngagement Start(BattleRules rules, IReadOnlyList<FleetShip> first, IReadOnlyList<FleetShip> second,
        float rangeMeters, ulong seed, float maxSeconds = DefaultMaxSeconds, BattleConditions? conditions = null,
        BattleObjectiveSet? objectives = null, float firstSpacing = 400f, float secondSpacing = 400f)
    {
        if (first.Count == 0 || second.Count == 0) throw new ArgumentException("Both fleets need at least one ship.");
        if (!float.IsFinite(maxSeconds) || maxSeconds < 0f) throw new ArgumentOutOfRangeException(nameof(maxSeconds));
        if (!float.IsFinite(firstSpacing) || firstSpacing <= 0f) firstSpacing = 400f;
        if (!float.IsFinite(secondSpacing) || secondSpacing <= 0f) secondSpacing = 400f;
        var sim = new BattleSimulation(rules, seed, conditions);
        // The fleets' centres lie on a diagonal, so each offset is the range over the square root of two.
        float offset = rangeMeters / MathF.Sqrt(2f);
        Add(sim, first, 0, 0f, offset);
        Add(sim, second, 1, offset, 0f);
        // Set each side's starting spacing from the chosen division spread.
        RearrangeSpacing(sim, 0, firstSpacing);
        RearrangeSpacing(sim, 1, secondSpacing);
        return new FleetEngagement(sim, first.Concat(second).ToArray(), maxSeconds, objectives);
    }

    private static void RearrangeSpacing(BattleSimulation sim, int side, float spacing)
    {
        var ships = sim.Ships.Where(s => s.Spec.Side == side).ToArray();
        if (ships.Length < 2) return;
        var first = ships[0];
        for (int i = 1; i < ships.Length; i++)
        {
            // Keep each line's order and centre but replace the 400 m gap with the requested one.
            float delta = ships[i].Z - first.Z;
            float proportion = delta / 400f;
            ships[i].Z = first.Z + proportion * spacing;
            ships[i].OrderedHeading = ships[i].Heading;
        }
    }

    private static float? Known(float? price) => price is > 0f and var p && float.IsFinite(p) ? p : null;

    /// <summary>Both ships are laid out side by side, broadside to the enemy line.</summary>
    private static void Add(BattleSimulation sim, IReadOnlyList<FleetShip> fleet, int side, float x, float z)
    {
        const float spacing = 400f;
        float start = -(fleet.Count - 1) * spacing * 0.5f;
        float heading = side == 0 ? 90f : 270f;
        bool hasFlagship = fleet.Any(s => s.Spec.IsFlagship);
        for (int i = 0; i < fleet.Count; i++)
        {
            var ship = fleet[i];
            // The fleet's side decides, not whatever side the spec was built with.
            var spec = ship.Spec with
            {
                Side = side,
                IsFlagship = ship.Spec.IsFlagship || (!hasFlagship && i == 0),
                // The design's price and the crew's training weigh the ship's estimated power: a ship OpenUAD built
                // knows its price, and an imported ship carries both from the save.
                Price = Known(ship.DesignCost) ?? Known(ship.ImportedState?.DesignCost) ?? ship.Spec.Price,
                CrewTrainingAmount = Math.Clamp(CampaignSimulation.CrewTrainingOf(ship), 0f, 100f),
                // An imported ship goes into battle with the share of its crew the save has aboard.
                StartCrewShare = ship.ImportedState?.CrewPercent is float aboard && float.IsFinite(aboard)
                    ? Math.Clamp(aboard, 0f, 1f) : ship.Spec.StartCrewShare,
            };
            var battle = sim.AddShip(spec, x, z + start + i * spacing, heading, MathF.Min(15f, MathF.Max(0f, ship.Spec.MaxSpeedKnots)));
            battle.OrderedHeading = heading;
            battle.OrderedSpeedKnots = MathF.Min(12f, ship.Spec.MaxSpeedKnots);
        }
    }

    /// <summary>The stalemate rule's outcome when the loop hit its time limit before the simulation chose one.</summary>
    internal static int Decide(BattleSimulation sim)
    {
        var sides = sim.Ships.GroupBy(s => s.Spec.Side).Select(g =>
            (Side: g.Key, Harm: g.Average(s => s.IsSunk ? 1f : MathF.Max(s.StructureRatio, s.FloodingRatio)))).ToList();
        if (sides.Count < 2) return -1;
        var order = sides.OrderBy(s => s.Harm).ToList();
        return order[0].Harm == order[1].Harm ? -1 : order[0].Side;
    }
}
