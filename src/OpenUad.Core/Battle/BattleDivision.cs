using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenUad.Core.Battle;

/// <summary>How far apart the ships of a division keep.</summary>
public enum DivisionSpread { Normal, Close, Far }

/// <summary>
/// A group of ships of one type that sails in column behind its leader, the first ship still afloat. Each division
/// lays its own smoke screen.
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
    public IReadOnlyList<BattleShip> Ships => _ships;
    public BattleShip? Leader => _ships.FirstOrDefault(s => !s.IsSunk);
    internal bool IsFull => _ships.Count >= Size;
    internal void Add(BattleShip ship) => _ships.Add(ship);

    /// <summary>The ship <paramref name="ship"/> follows: the one afloat before it, or null for the leader.</summary>
    public BattleShip? Ahead(BattleShip ship)
    {
        BattleShip? ahead = null;
        foreach (var s in _ships)
        {
            if (s == ship) return ahead;
            if (!s.IsSunk) ahead = s;
        }
        return null;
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
