using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenUad.Core.Battle;

/// <summary>Everything needed to continue an unfinished tactical battle after saving it.</summary>
public sealed class BattleSaveState
{
    public int Version { get; set; } = 1;
    public string Kind { get; set; } = "battle";
    public string Title { get; set; } = "";
    public long Tick { get; set; }
    public long LastShot { get; set; }
    public ulong RandomState { get; set; }
    public ulong DivisionRandomState { get; set; }
    public ulong GuardRandomState { get; set; }
    public BattleConditions? Conditions { get; set; }
    public int? PlayerSide { get; set; }
    public bool AutoOrders { get; set; }
    public bool GeneralRetreatAllowed { get; set; }
    public bool OfferFightOn { get; set; }
    public bool[] GeneralRetreat { get; set; } = new bool[2];
    public float[] PersonalityOffense { get; set; } = { 1f, 1f };
    public float[] PersonalityDefense { get; set; } = { 1f, 1f };
    public int? Winner { get; set; }
    public float MaxSeconds { get; set; }
    public BattleObjectiveSet? Objectives { get; set; }
    public BattleWeather? Weather { get; set; }
    public string? BattleTypeId { get; set; }
    public BattleShipSave[] Ships { get; set; } = Array.Empty<BattleShipSave>();
    public BattleDivisionSave[] Divisions { get; set; } = Array.Empty<BattleDivisionSave>();
    public BattleShellSave[] Shells { get; set; } = Array.Empty<BattleShellSave>();
    public BattleTorpedoSave[] Torpedoes { get; set; } = Array.Empty<BattleTorpedoSave>();
    // Skirmish/mission metadata used by the client to keep its setup screens consistent after a resume.
    public float InitialRange { get; set; }
    public float Spread { get; set; } = 1f;
    public string? MissionId { get; set; }
}

public sealed class BattleShipSave
{
    public int Id { get; set; }
    public FleetShip Ship { get; set; } = null!;
    public ShipRuntimeState State { get; set; } = new();
}

public sealed class ShipRuntimeState
{
    public float X { get; set; }
    public float Z { get; set; }
    public float Heading { get; set; }
    public float SpeedKnots { get; set; }
    public float TurnRate { get; set; }
    public float AngularVelocity { get; set; }
    public float OrderedHeading { get; set; }
    public float OrderedSpeedKnots { get; set; }
    public int TargetId { get; set; } = -1;
    public int OrderedTargetId { get; set; } = -1;
    public bool ManualHelm { get; set; }
    public bool HoldFire { get; set; }
    public bool HoldTorpedoes { get; set; }
    public int ShellOrder { get; set; }
    public int ShootMode { get; set; }
    public bool Spotted { get; set; }
    public float RevealedUntil { get; set; }
    public float AimProgress { get; set; }
    public float Recoil { get; set; }
    public float? LastSpreadShotAt { get; set; }
    public bool ConningTowerDamaged { get; set; }
    public bool FireControlDamaged { get; set; }
    public bool RudderDamaged { get; set; }
    public bool[] EngineRooms { get; set; } = new bool[3];
    public float Crew { get; set; }
    public float[]? StationCrew { get; set; }
    public bool Surrendered { get; set; }
    public bool IsSunk { get; set; }
    public string? SinkReason { get; set; }
    public float SunkAt { get; set; }
    public float FuelBurned { get; set; }
    public float DamageDealt { get; set; }
    public float? EvadeX { get; set; }
    public float? EvadeZ { get; set; }
    public SectionRuntimeState[] Sections { get; set; } = Array.Empty<SectionRuntimeState>();
    public GunRuntimeState[] Guns { get; set; } = Array.Empty<GunRuntimeState>();
    public TorpedoRuntimeState[] Torpedoes { get; set; } = Array.Empty<TorpedoRuntimeState>();
}

public sealed class SectionRuntimeState
{
    public float Damage { get; set; }
    public float Water { get; set; }
    public bool OnFire { get; set; }
    public bool Flooding { get; set; }
    public float FireStart { get; set; }
    public float FloodStart { get; set; }
}

public sealed class GunRuntimeState
{
    public float Bearing { get; set; }
    public float ReloadLeft { get; set; }
    public int Ammo { get; set; }
    public float Damage { get; set; }
    public bool IsDestroyed { get; set; }
    public float AimProgress { get; set; }
    public float LastAimDelta { get; set; }
    public bool LastSalvoHit { get; set; }
    public float? LastAimBearing { get; set; }
    public float? LastAimRange { get; set; }
    public float NextRangingSalvoAt { get; set; }
}

public sealed class TorpedoRuntimeState
{
    public float ReloadLeft { get; set; }
    public int Ammo { get; set; }
}

public sealed class BattleDivisionSave
{
    public int Id { get; set; }
    public int Side { get; set; }
    public string Type { get; set; } = "";
    public int Size { get; set; }
    public int Spread { get; set; }
    public int Formation { get; set; }
    public int GuardsId { get; set; } = -1;
    public bool Scouting { get; set; }
    public int GuardSlot { get; set; } = -1;
    public float GuardOffsetX { get; set; }
    public float GuardOffsetZ { get; set; }
    public int GuardTargetId { get; set; } = -1;
    public float GuardTargetCheckAt { get; set; }
    public int FollowTargetId { get; set; } = -1;
    public float? FollowAngle { get; set; }
    public bool AvoidTorpedoes { get; set; }
    public bool Retreating { get; set; }
    public float? SmokeEndsAt { get; set; }
    public float? SmokeCooldownEndsAt { get; set; }
    public float SmokeCooldownMod { get; set; } = 1f;
    public int[] SmokeLayerShipIds { get; set; } = Array.Empty<int>();
    public int[] TakenGuardSlots { get; set; } = Array.Empty<int>();
    public int[] ShipIds { get; set; } = Array.Empty<int>();
}

public sealed class BattleArcSave
{
    public bool IsInstant { get; set; }
    public float DistanceMeters { get; set; }
    public float LaunchDegrees { get; set; }
    public float DescentDegrees { get; set; }
    public float FlightTime { get; set; }
    public float ImpactVelocity { get; set; }
    public float ApexMeters { get; set; }
    public double K { get; set; }
    public double Terminal { get; set; }
    public double Vx { get; set; }
    public double Vy { get; set; }
}

public sealed class BattleShellSave
{
    public int FromShipId { get; set; }
    public int TargetShipId { get; set; }
    public int GunIndex { get; set; }
    public int Type { get; set; }
    public bool WillHit { get; set; }
    public float FiredAt { get; set; }
    public float StartX { get; set; }
    public float StartZ { get; set; }
    public float EndX { get; set; }
    public float EndZ { get; set; }
    public BattleArcSave Arc { get; set; } = new();
}

public sealed class BattleTorpedoSave
{
    public int FromShipId { get; set; }
    public int TubeIndex { get; set; }
    public float SpeedMps { get; set; }
    public float LaunchedAt { get; set; }
    public float Heading { get; set; }
    public float TargetHeading { get; set; }
    public float X { get; set; }
    public float Z { get; set; }
    public float TimeLeft { get; set; }
}

public static class BattleArcSaveExtensions
{
    public static BattleArcSave Save(this BattleArc arc)
    {
        var (k, terminal, vx, vy) = arc.SaveCoefficients;
        return new BattleArcSave
        {
            IsInstant = arc.IsInstant, DistanceMeters = arc.DistanceMeters, LaunchDegrees = arc.LaunchDegrees,
            DescentDegrees = arc.DescentDegrees, FlightTime = arc.FlightTime, ImpactVelocity = arc.ImpactVelocity,
            ApexMeters = arc.ApexMeters, K = k, Terminal = terminal, Vx = vx, Vy = vy,
        };
    }

    public static BattleArc Load(this BattleArcSave arc) =>
        BattleArc.Restore(arc.IsInstant, arc.DistanceMeters, arc.LaunchDegrees, arc.DescentDegrees, arc.FlightTime,
            arc.ImpactVelocity, arc.ApexMeters, arc.K, arc.Terminal, arc.Vx, arc.Vy);
}
