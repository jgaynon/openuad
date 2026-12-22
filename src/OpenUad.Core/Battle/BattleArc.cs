using System;

namespace OpenUad.Core.Battle;

/// <summary>
/// A shell's flight, as in the game's ballistics library. Drag fades with time instead of growing with speed, which gives
/// the path <c>x = vx*t / (1 + k*t)</c> and <c>y = (vy - k*v*t) * t / (1 + k*t)</c>, where <c>k</c> is the drag and <c>v</c>
/// the terminal velocity.
/// </summary>
public sealed class BattleArc
{
    private double _k, _terminal, _vx, _vy;

    private BattleArc() { }

    public float DistanceMeters { get; private init; }
    public float LaunchDegrees { get; private init; }
    /// <summary>Angle below the horizontal at impact.</summary>
    public float DescentDegrees { get; private init; }
    public float FlightTime { get; private init; }
    public float ImpactVelocity { get; private init; }
    public float ApexMeters { get; private init; }

    /// <summary>Everything needed to continue a shell's flight after a save.</summary>
    internal (double K, double Terminal, double Vx, double Vy) SaveCoefficients => (_k, _terminal, _vx, _vy);

    /// <summary>Rebuilds a shell's flight from saved values.</summary>
    internal static BattleArc Restore(bool isInstant, float distanceMeters, float launchDegrees, float descentDegrees,
        float flightTime, float impactVelocity, float apexMeters, double k, double terminal, double vx, double vy) =>
        new()
        {
            IsInstant = isInstant, DistanceMeters = distanceMeters, LaunchDegrees = launchDegrees,
            DescentDegrees = descentDegrees, FlightTime = flightTime, ImpactVelocity = impactVelocity,
            ApexMeters = apexMeters, _k = k, _terminal = terminal, _vx = vx, _vy = vy,
        };

    /// <summary>The flatter of the two paths to a target at the same height, or null when the gun cannot reach it.</summary>
    public static BattleArc? Solve(double muzzleVelocity, double drag, double terminalVelocity, double distanceMeters)
    {
        if (!Positive(muzzleVelocity) || !Positive(drag) || !Positive(terminalVelocity) || !double.IsFinite(distanceMeters))
            throw new ArgumentOutOfRangeException(nameof(distanceMeters), "Velocities and drag must be positive, and everything finite.");
        double x = Math.Max(1, distanceMeters), high = EasiestTime(drag, terminalVelocity, x), low = 0;
        if (!(LaunchSpeed(drag, terminalVelocity, x, high) <= muzzleVelocity)) return null;
        // The speed a path needs falls steadily up to the easiest flight time.
        for (int i = 0; i < 60; i++)
        {
            double mid = (low + high) / 2;
            if (LaunchSpeed(drag, terminalVelocity, x, mid) > muzzleVelocity) low = mid;
            else high = mid;
        }
        return Build(drag, terminalVelocity, x, high);
    }

    /// <summary>For a target out of reach: the game skips the flight, and a hit lands at once, straight from above.</summary>
    public static BattleArc Instant(float distanceMeters) => new() { IsInstant = true, DistanceMeters = MathF.Max(1f, distanceMeters), DescentDegrees = 90f };

    public bool IsInstant { get; private init; }

    /// <summary>How far along the path the shell is, 0 to 1, and its height above the gun.</summary>
    public (float Along, float Height) At(float time)
    {
        double t = Math.Clamp(time, 0f, FlightTime), slowed = 1 + _k * t;
        return ((float)Math.Clamp(_vx * t / slowed / DistanceMeters, 0, 1), (float)Math.Max(0, (_vy - _k * _terminal * t) * t / slowed));
    }

    private static bool Positive(double v) => v > 0 && double.IsFinite(v);

    private static double LaunchSpeed(double k, double terminal, double x, double time)
    {
        double vx = x * (1 / time + k), vy = k * terminal * time;
        return Math.Sqrt(vx * vx + vy * vy);
    }

    private static double EasiestTime(double k, double terminal, double x)
    {
        double pull = k * terminal, low = 0, high = 1;
        bool Past(double t) => t * t * t * t * pull * pull >= x * x * (1 + k * t);
        for (int i = 0; i < 1000 && !Past(high); i++) high *= 2;
        for (int i = 0; i < 60; i++)
        {
            double mid = (low + high) / 2;
            if (Past(mid)) high = mid;
            else low = mid;
        }
        return high;
    }

    private static BattleArc Build(double k, double terminal, double x, double time)
    {
        double vx = x * (1 / time + k), vy = k * terminal * time, slowed = 1 + k * time;
        double ix = vx / (slowed * slowed), iy = k * terminal * time / slowed;
        double top = (Math.Sqrt(1 + vy / terminal) - 1) / k;
        return new BattleArc
        {
            _k = k, _terminal = terminal, _vx = vx, _vy = vy,
            DistanceMeters = (float)x,
            LaunchDegrees = (float)(Math.Atan2(vy, vx) * 180 / Math.PI),
            DescentDegrees = (float)(Math.Atan2(iy, ix) * 180 / Math.PI),
            FlightTime = (float)time,
            ImpactVelocity = (float)Math.Sqrt(ix * ix + iy * iy),
            ApexMeters = (float)((vy - k * terminal * top) * top / (1 + k * top)),
        };
    }
}
