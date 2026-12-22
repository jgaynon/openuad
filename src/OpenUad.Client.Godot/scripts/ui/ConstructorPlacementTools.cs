using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Client.Godot;

/// <summary>Pure helpers for the constructor's selected-part placement and gun-fitting tools.</summary>
public static class ConstructorPlacementTools
{
    public const float MaxOffsetX = 60f;
    public const float MaxOffsetZ = 180f;

    /// <summary>Projects a screen-space drag delta onto the ship's X/Z plane for the current orbit camera.</summary>
    public static Vector2 ScreenDragToPlacementDelta(float deltaX, float deltaY, float cameraAngle, float cameraRadius,
        float sensitivity = 0.0025f)
    {
        float scale = MathF.Max(0.02f, cameraRadius * MathF.Max(0f, sensitivity));
        float forwardX = -MathF.Cos(cameraAngle), forwardZ = -MathF.Sin(cameraAngle);
        float rightX = -forwardZ, rightZ = forwardX;
        return new Vector2((rightX * deltaX - forwardX * deltaY) * scale,
            (rightZ * deltaX - forwardZ * deltaY) * scale);
    }

    /// <summary>Adds a world X/Z drag delta to mount-relative placement and clamps to the constructor range.</summary>
    public static PlacedPart OffsetPart(PlacedPart placed, Vector2 deltaXZ) => placed with
    {
        OffsetX = Math.Clamp(placed.OffsetX + deltaXZ.X, -MaxOffsetX, MaxOffsetX),
        OffsetZ = Math.Clamp(placed.OffsetZ + deltaXZ.Y, -MaxOffsetZ, MaxOffsetZ),
    };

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
