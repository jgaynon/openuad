using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>The kinds of campaign battle in the game's <c>battleTypeEx</c> table, in the table's order.</summary>
public enum CampaignBattleKind { Meeting, Battle, Convoy, Ambush, Strike, Straggle, TaskForce, SubmarineRaid, SubmarineAttack, Custom }

/// <summary>
/// One row of the game's campaign battle types: which ship types each side brings, how many, and how far apart the
/// fleets start.
/// </summary>
public sealed record CampaignBattleType(string Id, CampaignBattleKind Kind, int Weight,
    IReadOnlyList<string> AttackerTypes, IReadOnlyList<string> DefenderTypes,
    int MinAttackers, int MaxAttackers, int MinDefenders, int MaxDefenders,
    float EngageMin, float EngageMax, bool NeedSwap = true)
{
    /// <summary>What the attacker must do (<c>ObjectivesAttacker</c>).</summary>
    public IReadOnlyList<BattleObjective> AttackerObjectives { get; init; } = Array.Empty<BattleObjective>();
    /// <summary>What the defender must do (<c>ObjectivesDefender</c>).</summary>
    public IReadOnlyList<BattleObjective> DefenderObjectives { get; init; } = Array.Empty<BattleObjective>();
    /// <summary>How long the battle lasts, in seconds (<c>BattleDuration</c>); zero or less for no limit of its own.</summary>
    public float DurationSeconds { get; init; }
    /// <summary>How many transports the attacker brings (<c>MinTRAttacker</c> to <c>MaxTRAttacker</c>).</summary>
    public (int Min, int Max) AttackerTransports { get; init; }
    /// <summary>How many transports the defender brings (<c>MinTRDefender</c> to <c>MaxTRDefender</c>).</summary>
    public (int Min, int Max) DefenderTransports { get; init; }

    /// <summary>True when the battle cannot be staged without transports: it brings some, or its objectives name them.</summary>
    public bool NeedsTransports => AttackerTransports.Max > 0 || DefenderTransports.Max > 0 ||
        AttackerObjectives.Concat(DefenderObjectives).Any(o => string.Equals(o.ShipClass, TransportClass, StringComparison.OrdinalIgnoreCase));

    /// <summary>The ship class of transports.</summary>
    public const string TransportClass = "tr";

    /// <summary>
    /// The types a campaign battle may be drawn from: weight at least 1, not disabled, and not a meeting, straggler or
    /// custom battle (as in the original). OpenUAD also leaves out the kinds it cannot stage yet: port strikes,
    /// task-force and submarine battles. Convoys and other fights over transports need a transport factory
    /// (<see cref="CampaignSimulation.TransportFactory"/>).
    /// </summary>
    public static IReadOnlyList<CampaignBattleType> FromGameData(LoadedGameData data)
    {
        var result = new List<CampaignBattleType>();
        if (data.GetTable("battleTypeEx") is not { } table) return result;
        foreach (string id in table.Order)
        {
            if (!table.Rows.TryGetValue(id, out var row)) continue;
            string Cell(string column) => row.GetValueOrDefault(column, "").Trim();
            int Int(string column, int fallback) =>
                int.TryParse(Cell(column), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;
            float Float(string column, float fallback) =>
                float.TryParse(Cell(column), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) ? v : fallback;
            if (!Enum.TryParse<CampaignBattleKind>(Cell("BattleType"), ignoreCase: true, out var kind)) continue;
            if (kind is CampaignBattleKind.Meeting or CampaignBattleKind.Straggle or CampaignBattleKind.Custom) continue;
            if (kind is not (CampaignBattleKind.Battle or CampaignBattleKind.Ambush or CampaignBattleKind.Convoy)) continue;
            if (IsTrue(Cell("Disabled"))) continue;
            int weight = Int("ProbabilityWeight", 0);
            if (weight < 1) continue;
            float min = Float("EngageDistanceMin", 0f), max = Float("EngageDistanceMax", min);
            if (!(min > 0f)) continue;
            result.Add(new CampaignBattleType(id, kind, weight, ShipTypes(Cell("ShipTypesAttacker")), ShipTypes(Cell("ShipTypesDefender")),
                Math.Max(0, Int("MinShipsAttacker", 0)), Int("MaxShipsAttacker", -1), Math.Max(0, Int("MinShipsDefender", 0)), Int("MaxShipsDefender", -1),
                min, Math.Max(min, max), Cell("NeedSwap") is "" or "1" || IsTrue(Cell("NeedSwap")))
            {
                AttackerObjectives = BattleObjectives.Parse(Cell("ObjectivesAttacker")),
                DefenderObjectives = BattleObjectives.Parse(Cell("ObjectivesDefender")),
                DurationSeconds = Math.Max(0f, Float("BattleDuration", 0f)),
                AttackerTransports = Range(Int("MinTRAttacker", 0), Int("MaxTRAttacker", 0)),
                DefenderTransports = Range(Int("MinTRDefender", 0), Int("MaxTRDefender", 0)),
            });
        }
        return result;
    }

    private static bool IsTrue(string value) => value is "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);

    private static (int Min, int Max) Range(int min, int max) => (Math.Max(0, min), Math.Max(Math.Max(0, min), max));

    /// <summary>"dd(0;1), cl" lists ship types, each with an optional count range that OpenUAD does not use.</summary>
    private static IReadOnlyList<string> ShipTypes(string list) =>
        list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.Split('(')[0].Trim().ToLowerInvariant()).Where(t => t.Length > 0).Distinct().ToArray();

    /// <summary>Whether ships of <paramref name="shipType"/> may fight on the attacking (or defending) side; an empty list takes any.</summary>
    public bool Allows(bool attacker, string shipType)
    {
        var types = attacker ? AttackerTypes : DefenderTypes;
        return types.Count == 0 || types.Contains(shipType.ToLowerInvariant());
    }

    /// <summary>
    /// Draws the battle two fleets fight: up to 60 draws by weight, each tried in turn, as in the original; the first
    /// whose ship types and counts both fleets can meet is fought. Null when none fits.
    /// </summary>
    public static CampaignBattlePlan? Plan(IReadOnlyList<CampaignBattleType> types, IReadOnlyList<FleetShip> first,
        IReadOnlyList<FleetShip> second, ulong seed)
    {
        double total = types.Sum(t => (double)Math.Max(0, t.Weight));
        if (!(total > 0d)) return null;
        var random = new BattleRandom(seed * 2862933555777941757UL + 3037000493UL);
        for (int draw = 0; draw < 60; draw++)
        {
            var type = Weighted(types, total, random);
            // The original swaps the sides by comparing the two players' strength; OpenUAD tosses a coin.
            bool swapped = type.NeedSwap && random.NextFloat() < 0.5f;
            var (attackers, defenders) = swapped ? (second, first) : (first, second);
            if (type.Pick(true, attackers, random) is not { } a || type.Pick(false, defenders, random) is not { } d) continue;
            float range = type.EngageMin + (type.EngageMax - type.EngageMin) * random.NextFloat();
            return swapped ? new CampaignBattlePlan(type, true, d, a, range) : new CampaignBattlePlan(type, false, a, d, range);
        }
        return null;
    }

    private static CampaignBattleType Weighted(IReadOnlyList<CampaignBattleType> types, double total, BattleRandom random)
    {
        double roll = random.NextFloat() * total;
        CampaignBattleType? last = null;
        foreach (var type in types)
        {
            if (type.Weight <= 0) continue;
            last = type;
            if (roll < type.Weight) return type;
            roll -= type.Weight;
        }
        return last!;
    }

    // The side's ships of the allowed types, in fleet order; too few fails, too many are cut to a random selection.
    private IReadOnlyList<FleetShip>? Pick(bool attacker, IReadOnlyList<FleetShip> fleet, BattleRandom random)
    {
        var allowed = fleet.Where(s => Allows(attacker, s.ShipClass)).ToList();
        int min = attacker ? MinAttackers : MinDefenders, max = attacker ? MaxAttackers : MaxDefenders;
        if (allowed.Count == 0 || allowed.Count < min || (max >= 0 && max < min)) return null;
        if (max < 0 || allowed.Count <= max) return allowed;
        if (max == 0) return null;
        var kept = new HashSet<int>();
        while (kept.Count < max) kept.Add(random.Index(allowed.Count));
        return allowed.Where((_, i) => kept.Contains(i)).ToList();
    }
}

/// <summary>
/// The battle two fleets fight: its type, which ships of each fleet take part (<see cref="First"/> for the fleet
/// passed first) and the range the fleets start at. <see cref="Swapped"/> is true when the second fleet attacks.
/// </summary>
public sealed record CampaignBattlePlan(CampaignBattleType Type, bool Swapped, IReadOnlyList<FleetShip> First,
    IReadOnlyList<FleetShip> Second, float RangeMeters);
