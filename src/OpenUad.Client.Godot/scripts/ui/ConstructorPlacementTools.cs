using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Client.Godot;

/// <summary>Pure helpers for the constructor's selected-part placement and gun-fitting tools.</summary>
public static class ConstructorPlacementTools
{
    public static PlacedPart ResetPlacement(PlacedPart placed) => placed with
    {
        OffsetX = 0f, OffsetY = 0f, OffsetZ = 0f, YawOffset = 0f,
    };

    public static PlacedPart ResetGunFitting(PlacedPart placed) => placed with
    {
        CaliberOverride = null, BarrelsOverride = null, BoreInches = 0f, Length = null,
    };

    /// <summary>Copies gun fitting overrides from the source mount to all other mounts using the same part.</summary>
    public static int ApplyGunFittingToSameType(IDictionary<string, PlacedPart> parts, string sourceMount)
    {
        if (!parts.TryGetValue(sourceMount, out var source)) return 0;
        int changed = 0;
        foreach (string mount in parts.Keys.ToArray())
        {
            if (string.Equals(mount, sourceMount, StringComparison.Ordinal)) continue;
            var target = parts[mount];
            if (!string.Equals(target.PartName, source.PartName, StringComparison.Ordinal)) continue;
            parts[mount] = target with
            {
                CaliberOverride = source.CaliberOverride,
                BarrelsOverride = source.BarrelsOverride,
                BoreInches = source.BoreInches,
                Length = source.Length,
            };
            changed++;
        }
        return changed;
    }
}
