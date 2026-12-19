using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenUad.Core.ShipDesign;

/// <summary>
/// The stretch of hull the citadel covers, which sets the citadel, bow and stern armour shares and the hull's citadel length.
/// It runs from the aftmost to the foremost funnel or main-calibre turret (and torpedo tube on destroyers and torpedo boats),
/// padded at each end. A ship with fewer than two such parts gets a default stretch.
/// </summary>
public static class CitadelExtent
{
    private const float Padding = 4f, EndShare = 0.2f, MinimumShare = 0.2f;

    /// <summary>Whether a part marks an end of the citadel. <paramref name="shipClass"/> overrides the type's name when given.</summary>
    public static bool IsMarker(PartSpec part, ShipTypeSpec? type, string? shipClass = null)
    {
        if (part.Type == "funnel") return true;
        if (part.Type == "torpedo") return (shipClass ?? type?.Name) is "dd" or "tb";
        if (part.Type != "gun" || part.MountPoints.Contains("casemate")) return false;
        float inches = part.CaliberInches;
        return type is null || (inches >= type.MainFrom && inches <= type.MainTo);
    }

    /// <summary>The citadel's aft and fore Z, given the hull's bounds and the Z of each marker part.</summary>
    public static (float Min, float Max) Of(float hullMinZ, float hullMaxZ, IEnumerable<float> markerZ)
    {
        float size = hullMaxZ - hullMinZ;
        var z = markerZ.Where(float.IsFinite).ToList();
        float min, max;
        if (z.Count >= 2)
        {
            min = z.Min() - Padding;
            max = z.Max() + Padding;
        }
        else
        {
            min = hullMinZ + EndShare * size;
            max = hullMaxZ - EndShare * size;
        }
        if (max - min < MinimumShare * size) max = min + MinimumShare * size;
        return (min, max);
    }

    /// <summary>A stretch as a share of the hull; an empty or reversed stretch counts as the whole hull.</summary>
    public static float Share(float span, float hullSize) =>
        hullSize == 0f || !(span / hullSize > 0f) ? 1f : span / hullSize;
}
