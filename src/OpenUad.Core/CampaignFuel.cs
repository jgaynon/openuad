using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>Campaign fuel rules for imported ships.</summary>
public static class CampaignFuel
{
    /// <summary>
    /// One month of refuelling in a home port. The fuel a ship lacks is its weight times its fuel technology factor
    /// times the missing share. The port's free room (capacity less the weight of the ships using it) times
    /// <c>fuel_replenish_modifier</c> (fallback 1) and a factor from 0.75 at no transport capacity to 1.5 at full,
    /// 1.66 times as much for a computer nation, fills the ship if it covers that; otherwise 25 points go in.
    /// Oil is not modelled. <paramref name="replenished"/> is the share of a full load the ship lacked. At sea,
    /// <paramref name="modifier"/> (see <see cref="SeaModifier"/>) scales both the supply and the 25-point step.
    /// </summary>
    public static float PortRefuel(float fuel, float weight, float fuelTechFactor, float freeCapacity,
        float transportRatio, bool isAi, ParamStore parameters, out float replenished, float modifier = 1f)
    {
        double load = Math.Max(0.0, (double)weight * fuelTechFactor);
        double fullLoad = load + 0.1;
        double missing = (1 - Math.Clamp(fuel, 0f, 100f) / 100.0) * load;
        replenished = (float)(missing / fullLoad);
        if (fuel >= 100f) return fuel;
        double room = Math.Max(0.0, parameters.GetFloat("fuel_replenish_modifier", 1f) * (double)freeCapacity *
            (0.75 + 0.75 * Math.Clamp(transportRatio, 0f, 1f)));
        double supply = Math.Min(fullLoad, room * (isAi ? 1.66 : 1));
        // The original compares the full load with what is aboard plus the supply; the same test on what is missing,
        // with a hair of tolerance so an exact fill is not lost to rounding.
        return missing <= supply * modifier + 1e-9 * fullLoad ? 100f : Math.Min(100f, fuel + 25f * modifier);
    }

    /// <summary>
    /// A ship's range in km: its type's <c>max_range</c> times its fuel efficiency, scaled linearly from 0.8 at the
    /// hull's smallest tonnage to 1.2 at its largest (not clamped). A hull of one size takes the midpoint.
    /// </summary>
    public static int MaxRangeKm(float typeMaxRange, float fuelEfficiency, float tonnage, float tonnageMin, float tonnageMax)
    {
        double size = tonnageMax > tonnageMin ? 0.8 + 0.4 * (tonnage - tonnageMin) / (tonnageMax - tonnageMin) : 1.0;
        return (int)Math.Round(Math.Max(0f, fuelEfficiency) * (double)typeMaxRange * size, MidpointRounding.ToEven);
    }

    /// <summary>
    /// The km sailed between two route points: map distance times 200.375. Points on either side of the map's seam
    /// (more than half the 200-unit width apart in x) are joined across it.
    /// </summary>
    public static double StepDistanceKm(CampaignWorldPoint from, CampaignWorldPoint to)
    {
        double ax = from.X, bx = to.X;
        if (Math.Abs(ax - bx) > 100)
        {
            if (ax < bx) ax += 200; else bx += 200;
        }
        double dx = ax - bx, dy = from.Y - to.Y, dz = from.Z - to.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz) * 200.375;
    }

    /// <summary>
    /// One month's fuel use at sea: 100 times (the distance sailed plus a random 0.2 to 1 of
    /// <c>distance_travelled_zone_mod</c> (fallback 0.3) plus the zone radius) over the ship's range, stopping at empty.
    /// <paramref name="roll"/> runs from 0 to 1.
    /// </summary>
    public static float MovementFuel(float fuel, double distanceKm, double zoneRadiusKm, double roll, int rangeKm, ParamStore parameters)
    {
        if (rangeKm <= 0) return fuel;
        double zone = (0.2 + 0.8 * Math.Clamp(roll, 0, 1)) * (parameters.GetFloat("distance_travelled_zone_mod", 0.3f) + zoneRadiusKm);
        return (float)Math.Max(0, fuel - 100 * (distanceKm + zone) / rangeKm);
    }

    /// <summary>
    /// The share of a port's supply a task force at sea receives: <c>fuel_replenishment_sea_mod</c> (fallback 0.25),
    /// 1.66 times for a computer nation, falling linearly from 1 beside the port to 0.1 at 100 map units away, times
    /// a factor from 0.35 at no transport capacity to 1.5 at full.
    /// </summary>
    public static float SeaModifier(double distanceMapUnits, float transportRatio, bool isAi, ParamStore parameters) =>
        (float)(parameters.GetFloat("fuel_replenishment_sea_mod", 0.25f) * (isAi ? 1.66 : 1) *
            (1 - 0.9 * Math.Clamp(distanceMapUnits / 100, 0, 1)) * (0.35 + 1.15 * Math.Clamp(transportRatio, 0f, 1f)));

    /// <summary>
    /// How over-full a port is, 0 to 1: the share of the way from (weight + 1) / (capacity + 1) = 1 to
    /// <c>port_capacity_penalty_threshold</c> (fallback 2).
    /// </summary>
    public static float PortFullness(float weight, int capacity, ParamStore parameters)
    {
        double ratio = (weight + 1.0) / (capacity + 1.0);
        double threshold = parameters.GetFloat("port_capacity_penalty_threshold", 2f);
        if (ratio <= 1) return 0f;
        return threshold <= 1 ? 1f : (float)Math.Clamp((ratio - 1) / (threshold - 1), 0, 1);
    }
}
