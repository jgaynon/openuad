using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenUad.Core.Battle;

/// <summary>How far apart the ships of a division keep.</summary>
public enum DivisionSpread { Normal, Close, Far }

/// <summary>How a division's ships stand to each other: one behind another, or abreast.</summary>
public enum DivisionFormation { Column, Line }

/// <summary>
/// A group of ships of one type that sails in column behind its leader, the first ship still afloat, or in line abreast
/// of it. Each division lays its own smoke screen.
/// </summary>
public sealed class BattleDivision
{
    private readonly List<BattleShip> _ships = new();

    internal BattleDivision(int id, int side, string type, int size)
    {
        Id = id;
        Side = side;
        Type = type;
        Size = size;
    }

    public int Id { get; }
    public int Side { get; }
    /// <summary>The ship type every ship of the division shares.</summary>
    public string Type { get; }
    /// <summary>How many ships the division takes before a new one is formed.</summary>
    public int Size { get; }
    public DivisionSpread Spread { get; set; }
    public DivisionFormation Formation { get; set; }
    /// <summary>The division this one screens or scouts for, keeping station around it; null when it sails on its own.</summary>
    public BattleDivision? Guards { get; internal set; }
    /// <summary>Whether this division scouts (farther out) rather than screens.</summary>
    public bool Scouting { get; internal set; }
    /// <summary>This division's place among those guarding the same division: 0 takes the first bearing.</summary>
    public int GuardSlot { get; internal set; } = -1;
    /// <summary>A small random offset from the guard station, so guards do not sit exactly on their marks.</summary>
    public (float X, float Z) GuardOffset { get; internal set; }
    internal List<int> TakenGuardSlots { get; } = new();
    /// <summary>The enemy this guard closes on, rechecked every 15 seconds; null when none is near.</summary>
    public BattleShip? GuardTarget { get; internal set; }
    internal float GuardTargetCheckAt;
    /// <summary>The ship this division's leader falls in behind, at one of a few bearings astern; null when it follows none.</summary>
    public BattleShip? FollowTarget { get; internal set; }
    /// <summary>The bearing from dead astern of <see cref="FollowTarget"/> the leader last took; null before it takes one.</summary>
    public float? FollowAngle { get; internal set; }
    /// <summary>Whether the player's ships of this division, other than its leader, turn away from torpedoes.</summary>
    public bool AvoidTorpedoes { get; internal set; }
    /// <summary>Whether the division is retreating: its leader sails directly away from the enemy it would fight.</summary>
    public bool Retreating { get; internal set; }
    public IReadOnlyList<BattleShip> Ships => _ships;
    public BattleShip? Leader => _ships.FirstOrDefault(s => !s.IsSunk);
    internal bool IsFull => _ships.Count >= Size;
    internal void Add(BattleShip ship) => _ships.Add(ship);
    internal void Remove(BattleShip ship)
    {
        _ships.Remove(ship);
        SmokeLayers.Remove(ship);
    }

    /// <summary>
    /// The ship <paramref name="ship"/> keeps station on, or null for the leader. In column it is the ship afloat before
    /// it; in line, the ship afloat two places before it (the leader for the second and third ships), so the line
    /// spreads out on both sides of the leader.
    /// </summary>
    public BattleShip? Ahead(BattleShip ship)
    {
        if (ship.IsSunk) return null;
        var afloat = _ships.Where(s => !s.IsSunk).ToList();
        int index = afloat.IndexOf(ship);
        if (index <= 0) return null;
        return afloat[Formation == DivisionFormation.Line ? Math.Max(0, index - 2) : index - 1];
    }

    /// <summary>
    /// Where <paramref name="ship"/> keeps station, given the ship it keeps station on and the gap: astern of it in
    /// column; in line, abeam of it, to port for the ships at odd places among those afloat and to starboard for the
    /// rest.
    /// </summary>
    public (float X, float Z) Station(BattleShip ship, BattleShip ahead, float gap)
    {
        var (fx, fz) = Angles.Forward(ahead.Heading);
        if (Formation == DivisionFormation.Column) return (ahead.X - fx * gap, ahead.Z - fz * gap);
        int index = _ships.Where(s => !s.IsSunk).ToList().IndexOf(ship);
        float side = index % 2 == 1 ? -1f : 1f;
        // Starboard of a heading is the forward direction turned a quarter clockwise.
        return (ahead.X + fz * side * gap, ahead.Z - fx * side * gap);
    }

    // Smoke: one screen at a time, then a cooldown.
    internal float SmokeEndsAt = float.NaN, SmokeCooldownEndsAt = float.NaN, SmokeCooldownMod = 1f;
    internal readonly List<BattleShip> SmokeLayers = new();
    internal bool SmokeActive => !float.IsNaN(SmokeEndsAt);
    internal bool SmokeCoolingDown => !float.IsNaN(SmokeCooldownEndsAt);

    /// <summary>
    /// The gap <paramref name="ship"/> keeps behind <paramref name="ahead"/>: a size factor from the following ship's
    /// tonnage times half again the two lengths plus the following gap, scaled by the spread.
    /// </summary>
    public static float FollowingDistance(BattleShip ship, BattleShip ahead, BattleRules rules, DivisionSpread spread = DivisionSpread.Normal)
    {
        float sizeRatio = (ship.Spec.Tonnage + 5000f) / 25000f;
        float factor = 0.6f + (2.5f - 0.6f) * Math.Clamp(sizeRatio * 0.1f, 0f, 1f);
        float spreadMod = spread switch
        {
            DivisionSpread.Close => rules.Param("spread_close", 0.8f),
            DivisionSpread.Far => rules.Param("spread_far", 2f),
            _ => 1f,
        };
        return factor * ((ship.Spec.Length + ahead.Spec.Length) * 0.55f + rules.Param("division_following_gap", 100f)) * spreadMod;
    }
}
