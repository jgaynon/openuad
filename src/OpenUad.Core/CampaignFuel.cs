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
    /// Oil is not modelled. <paramref name="replenished"/> is the share of a full load the ship lacked.
    /// </summary>
    public static float PortRefuel(float fuel, float weight, float fuelTechFactor, float freeCapacity,
        float transportRatio, bool isAi, ParamStore parameters, out float replenished)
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
        return missing <= supply + 1e-9 * fullLoad ? 100f : Math.Min(100f, fuel + 25f);
    }
}
