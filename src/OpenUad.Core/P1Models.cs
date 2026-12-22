using System;
using System.Collections.Generic;

namespace OpenUad.Core;

/// <summary>The three submarine roles in the original's campaign window.</summary>
public enum SubmarineRole { Defend = 0, Restricted = 1, Unrestricted = 2 }

/// <summary>A row of the game's <c>submarines</c> table.</summary>
public sealed record SubmarineClassSpec(
    string Id,
    string Name,
    string Tooltip,
    string Type,
    float Displacement,
    float Cost,
    float Crew,
    float Attack,
    float Stealth,
    float RaidingPower,
    float HullStrength,
    float Speed,
    float RangeKm,
    float Mines,
    IReadOnlySet<string> SpecialTypes,
    IReadOnlySet<string> Countries);

/// <summary>One submarine afloat. Boats are a separate arm from surface ships, as in the original.</summary>
public sealed record SubmarineState(
    string Id,
    string Name,
    string ClassId,
    int Role = 0,
    bool Mothballed = false,
    float Condition = 1f,
    float Fuel = 100f,
    float Training = 0f,
    double Upkeep = 0)
{
    public SubmarineRole SubRole => (SubmarineRole)Math.Clamp(Role, 0, 2);
    /// <summary>Map place (port or sea area) the boat is currently at.</summary>
    public string? LocationId { get; init; }
    public string? HomePortId { get; init; }
    /// <summary>The sea area this boat is ordered to patrol.</summary>
    public string? PatrolAreaId { get; init; }
    /// <summary>Remaining map place ids on the boat's route; empty when it holds its location.</summary>
    public IReadOnlyList<string>? Route { get; init; }
    public int LegMonthsRemaining { get; init; }
    public bool InTransit { get; init; }
    public IReadOnlyList<string>? BattleHistory { get; init; }
}

/// <summary>An unfinished submarine in a nation's submarine construction queue.</summary>
public sealed record SubmarineOrder(string ClassId, string Name, double PaidCost, int MonthsRemaining);

/// <summary>One round-based tactical submarine action: the player chooses attack, evade or withdraw.</summary>
public sealed class SubmarineBattleState
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string AttackerNationId { get; set; } = "";
    public string DefenderNationId { get; set; } = "";
    public string SubmarineName { get; set; } = "";
    public string SubmarineClassId { get; set; } = "";
    public List<string> EscortNames { get; set; } = new();
    public string LocationId { get; set; } = "";
    public int Round { get; set; }
    public int StartedTurn { get; set; }
    public float SubmarineHull { get; set; }
    public float EscortHull { get; set; }
    public int Transports { get; set; }
    public int TransportsSunk { get; set; }
    public float VictoryPointsGained { get; set; }
    public float TransportDamage { get; set; }
    public bool Active { get; set; } = true;
    /// <summary>None, Active, Victory, Defeat or Withdrawn.</summary>
    public string Result { get; set; } = "Active";
    public List<string> Log { get; set; } = new();
    public string? BattleTypeId { get; set; }
    public string MissionTitle { get; set; } = "";
    public string MissionText { get; set; } = "";
    /// <summary>Most recent action chosen by the boat (Attack/Evade/Withdraw).</summary>
    public string LastAction { get; set; } = "";
    /// <summary>Successful torpedo attack rounds against transports or escorts.</summary>
    public int TorpedoHits { get; set; }
    /// <summary>Successful torpedo hits on escorts.</summary>
    public int EscortHits { get; set; }
    /// <summary>Depth-charge attacks that damaged the boat.</summary>
    public int DepthChargeHits { get; set; }
    /// <summary>Depth-charge attacks that missed the boat.</summary>
    public int DepthChargesMissed { get; set; }
}

/// <summary>A resolved abstract minor-nation surface action with forces, losses, log and outcome.</summary>
public sealed class MinorBattleState
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string AttackerId { get; set; } = "";
    public string DefenderId { get; set; } = "";
    public string LocationId { get; set; } = "";
    public int StartedTurn { get; set; }
    public bool MinorVsMinor { get; set; }
    public float AttackerPower { get; set; }
    public float DefenderPower { get; set; }
    public int AttackerShipsBefore { get; set; }
    public int DefenderShipsBefore { get; set; }
    public int AttackerLosses { get; set; }
    public int DefenderLosses { get; set; }
    public float DefenderShipDamage { get; set; }
    public string? DamagedShipName { get; set; }
    public string Result { get; set; } = "";
    public List<string> Log { get; set; } = new();
}

public enum SubmarineBattleAction { Attack = 0, Evade = 1, Withdraw = 2 }

/// <summary>A minefield laid either by ships or submarines at a map location.</summary>
public sealed class MinefieldState
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string OwnerId { get; set; } = "";
    /// <summary>Map place id (sea area or port) the field lies in.</summary>
    public string LocationId { get; set; } = "";
    public float RadiusKm { get; set; }
    /// <summary>Field strength in mine-laying value units; 0 when swept.</summary>
    public float Strength { get; set; }
    public int CreatedTurn { get; set; }
    public bool Active { get; set; } = true;
    /// <summary>Submarines lay deep-water fields that also count as raiding zones.</summary>
    public bool SubmarineLaid { get; set; }
    /// <summary>Optional longitude/latitude polygon boundary; when it has at least 3 points it defines the field area.</summary>
    public List<ChartCoordinate> Polygon { get; set; } = new();
}

/// <summary>A blockade of one nation (and its allies) by another and its allies, with a countdown when it ends.</summary>
public sealed class BlockadeState
{
    public string BlockaderId { get; set; } = "";
    public string BlockedId { get; set; } = "";
    public List<string> BlockaderAllies { get; set; } = new();
    public List<string> BlockedAllies { get; set; } = new();
    public float BlockaderPower { get; set; }
    public float BlockedPower { get; set; }
    public int StartTurn { get; set; }
    public bool Active { get; set; } = true;
    public bool Ending { get; set; }
    public int EndingTurnsLeft { get; set; }
    /// <summary>0 to 1: share of the blocked nation's trade the blockader controls.</summary>
    public float Influence { get; set; }
    public string Key => $"{BlockaderId}|{BlockedId}";
}

/// <summary>A row of the game's <c>canals</c> table.</summary>
public sealed record CanalSpec(
    string Id,
    string Name,
    string ProvinceId,
    int AvailabilityYear,
    double Longitude,
    double Latitude);

/// <summary>A canal's campaign state: it opens once the year reaches its availability and its province exists.</summary>
public sealed class CanalState
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ProvinceId { get; set; } = "";
    public int AvailabilityYear { get; set; }
    public double Longitude { get; set; }
    public double Latitude { get; set; }
    public bool Open { get; set; }
    public int OpenedTurn { get; set; } = -1;
}

/// <summary>
/// A task force on the campaign map. New campaigns start with one national fleet; players can split ships
/// into more task forces, merge them, set role and repair priority, and give patrol, move or dock orders.
/// </summary>
public sealed class TaskForceState
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string NationId { get; set; } = "";
    /// <summary>Names of the ships assigned to this task force (a ship belongs to at most one).</summary>
    public List<string> ShipNames { get; set; } = new();
    public string HomePortId { get; set; } = "";
    public string LocationId { get; set; } = "";
    public string? PatrolAreaId { get; set; }
    /// <summary>Remaining place ids on the route (destination last); empty when in port or on station.</summary>
    public List<string> Route { get; set; } = new();
    public int LegMonthsRemaining { get; set; }
    /// <summary>True when the force's current location is a sea area and it is under way.</summary>
    public bool InTransit { get; set; }
    /// <summary>0 in being, 1 sea control, 2 limited, 3 invade, 4 protect, 5 defend.</summary>
    public int RoleIndex { get; set; }
    public int RepairPriority { get; set; } = 1;
    public bool HasSupply { get; set; } = true;
    public int CreatedTurn { get; set; }
    /// <summary>True for the original single national fleet, whose movement also drives the old theatre station.</summary>
    public bool IsMain { get; set; }
    /// <summary>The campaign turn this force's current location was last checked for mines.</summary>
    public int LastMineCheckedTurn { get; set; } = -1;

    public bool IsAtSea => !string.IsNullOrEmpty(LocationId) && Route.Count == 0 && LocationId != HomePortId;
}

/// <summary>A scripted mission row parsed from the game's <c>missions</c> table.</summary>
public sealed record MissionSpec(
    string Id,
    string Name,
    bool Enabled,
    bool Playable,
    string Briefing,
    string DetailedBriefing,
    float TimeLimitMinutes,
    float MoneyLimit,
    string VictoryCondition,
    string AllowedHulls,
    int ShipLimit,
    string AllyHulls,
    int PlayerYear,
    string EnemyHulls,
    int EnemyYear,
    float Distance,
    float Spread,
    string CustomParams,
    IReadOnlyList<string> Choices)
{
    public string Picture { get; init; } = "";
    /// <summary>Easy/Normal difficulty enemy caliber limit in inches; <= 0 means no limit.</summary>
    public float EasyCaliberInches { get; init; } = -1f;
    /// <summary>Easy/Normal difficulty enemy belt armor limit in millimetres; <= 0 means no limit.</summary>
    public float EasyArmorMm { get; init; } = -1f;
    /// <summary>Easy/Normal difficulty enemy speed limit in knots; <= 0 means no limit.</summary>
    public float EasySpeedKnots { get; init; } = -1f;
    /// <summary>Extra shipbuilding money granted on Easy/Normal difficulty.</summary>
    public float EasyMoney { get; init; }
    /// <summary>Optional Hard difficulty enemy caliber limit in inches; <= 0 means no extra limit.</summary>
    public float HardCaliberInches { get; init; } = -1f;
    /// <summary>Optional Hard difficulty enemy belt armor limit in millimetres; <= 0 means no extra limit.</summary>
    public float HardArmorMm { get; init; } = -1f;
    /// <summary>Optional Hard difficulty enemy speed limit in knots; <= 0 means no extra limit.</summary>
    public float HardSpeedKnots { get; init; } = -1f;
    /// <summary>Optional Hard difficulty shipbuilding money bonus.</summary>
    public float HardMoney { get; init; }
    /// <summary>Optional Legendary difficulty enemy caliber limit in inches; falls back to Hard when absent.</summary>
    public float LegendaryCaliberInches { get; init; } = -1f;
    /// <summary>Optional Legendary difficulty enemy belt armor limit in millimetres; falls back to Hard when absent.</summary>
    public float LegendaryArmorMm { get; init; } = -1f;
    /// <summary>Optional Legendary difficulty enemy speed limit in knots; falls back to Hard when absent.</summary>
    public float LegendarySpeedKnots { get; init; } = -1f;
    /// <summary>Optional Legendary difficulty shipbuilding money bonus; falls back to Hard when absent.</summary>
    public float LegendaryMoney { get; init; }
    /// <summary>Enemy ships as (hull token or name, amount, size ratio).</summary>
    public IReadOnlyList<MissionHullEntry> EnemyHullEntries { get; init; } = Array.Empty<MissionHullEntry>();
    public IReadOnlyList<MissionHullEntry> PlayerHullEntries { get; init; } = Array.Empty<MissionHullEntry>();
}

public sealed record MissionHullEntry(string Hull, int Amount, float SizeRatio);

/// <summary>Skirmish setup choices shared by the tactical setup panel and the mission builder.</summary>
public sealed class SkirmishSetup
{
    public string PlayerNation { get; set; } = "britain";
    public string EnemyNation { get; set; } = "germany";
    public int PlayerYear { get; set; } = 1900;
    public int EnemyYear { get; set; } = 1900;
    public Dictionary<string, int> PlayerShips { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> EnemyShips { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public float DistanceMeters { get; set; } = 8000f;
    public float PlayerSpread { get; set; } = 1f;
    public float EnemySpread { get; set; } = 1f;
    /// <summary>One of the weather table's names, or empty for a rolled condition.</summary>
    public string Weather { get; set; } = "";
    public int DaytimeIndex { get; set; } = -1;
    public ulong Seed { get; set; } = 42UL;
    /// <summary>Build fleets from the shared constructible design pool where matching designs exist.</summary>
    public bool UseSharedDesigns { get; set; }
}

/// <summary>The ship shell preference in a tactical battle.</summary>
public enum BattleShellOrder { Auto = 0, Ap = 1, He = 2 }

/// <summary>The fire discipline of a ship's guns.</summary>
public enum BattleShootMode { Off = 0, Save = 1, Normal = 2, Aggressive = 3 }

/// <summary>Guard orders a division can be given in battle.</summary>
public enum DivisionGuardOrder { None = 0, Screen = 1, Follow = 2, Scout = 3 }
