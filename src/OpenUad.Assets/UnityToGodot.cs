using System;

namespace OpenUad.Assets;

public readonly record struct Vec3(float X, float Y, float Z);

/// <summary>
/// Single coordinate-conversion boundary between Unity (left-handed, Y-up, +Z forward)
/// and Godot 4 (right-handed, Y-up, -Z forward).
/// <para>
/// <c>OpenUad.Core</c> stays in UAD's native coordinate space for exact parity with
/// <c>mounts.csv</c> and <c>hullData.csv</c>; only visual transforms and imported meshes
/// cross this boundary when handed to Godot 4.
/// </para>
/// </summary>
public static class UnityToGodot
{
    /// <summary>Convert a Unity position or normal vector to Godot's right-handed space.</summary>
    public static Vec3 ConvertPosition(Vec3 unity) => new(-unity.X, unity.Y, unity.Z);

    /// <summary>Convert a Unity normal vector to Godot's right-handed space.</summary>
    public static Vec3 ConvertNormal(Vec3 unity) => new(-unity.X, unity.Y, unity.Z);

    /// <summary>Convert Unity clockwise Y-axis mount rotation (degrees) to Godot CCW Y-rotation.</summary>
    public static float ConvertMountYawDegrees(float unityYawDegrees)
    {
        float mod = -unityYawDegrees % 360f;
        return mod < 0f ? mod + 360f : mod;
    }
}
