using System;

namespace OpenUad.Core.Battle;

public enum BattleEventKind
{
    GunFired, Splash, Hit, TorpedoLaunched, TorpedoHit, TorpedoDud, TorpedoPremature, Detonation, GunDestroyed, FireStarted, FloodingStarted, Sunk,
}

/// <summary>Something to show or log. Positions are world metres; <c>Y</c> is height above the water.</summary>
public sealed record BattleEvent(BattleEventKind Kind, float Time, BattleShip? Ship, float X, float Y, float Z)
{
    public BattleShip? Source { get; init; }
    public HitResult? Result { get; init; }
    public float Damage { get; init; }
    /// <summary>Number of shells fired by this gun salvo.</summary>
    public int Shots { get; init; }
    public float CaliberInch { get; init; }
    /// <summary>The gun's index for <c>GunFired</c> and <c>GunDestroyed</c>, otherwise the section's.</summary>
    public int Index { get; init; } = -1;
}

public sealed class ShellInFlight
{
    public required BattleShip From { get; init; }
    public required BattleShip Target { get; init; }
    public required BattleGunSpec Gun { get; init; }
    public required ShellType Type { get; init; }
    public required BattleArc Arc { get; init; }
    public required bool WillHit { get; init; }
    public required float FiredAt { get; init; }
    public required float StartX { get; init; }
    public required float StartZ { get; init; }
    public required float EndX { get; init; }
    public required float EndZ { get; init; }
    public float LandsAt => FiredAt + Arc.FlightTime;

    /// <summary>Where the shell is, on its way down from a gun 8 metres above the water.</summary>
    public (float X, float Y, float Z) PositionAt(float time)
    {
        var (t, height) = Arc.At(time - FiredAt);
        return (StartX + (EndX - StartX) * t, height + 8f * (1f - t), StartZ + (EndZ - StartZ) * t);
    }
}

public sealed class TorpedoInWater
{
    public required BattleShip From { get; init; }
    public required TorpedoTubeSpec Tube { get; init; }
    public required float SpeedMps { get; init; }
    public required float LaunchedAt { get; init; }
    public float Heading { get; internal set; }
    /// <summary>Differs from <see cref="Heading"/> while a faulty torpedo is turning off course.</summary>
    public float TargetHeading { get; internal set; }
    public float X { get; internal set; }
    public float Z { get; internal set; }
    /// <summary>Seconds until it stops.</summary>
    public float TimeLeft { get; internal set; }
}
