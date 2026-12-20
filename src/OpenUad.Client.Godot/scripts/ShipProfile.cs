using System;
using System.Linq;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>
/// A ship's outline measured from its own meshes: for each slice along its length (stern first), the highest and lowest
/// points and the widest half beam. The damage panel draws its sections on this outline.
/// </summary>
public sealed class ShipProfile
{
    public const int Slices = 60;

    private ShipProfile(float[] top, float[] bottom, float[] halfBeam)
    {
        (Top, Bottom, HalfBeam) = (top, bottom, halfBeam);
        MaxTop = top.Max();
        MaxDepth = MathF.Max(0.01f, -bottom.Min());
        MaxHalfBeam = MathF.Max(0.01f, halfBeam.Max());
    }

    /// <summary>Height above the waterline (y = 0) of the highest point in each slice, at least 0.</summary>
    public float[] Top { get; }
    /// <summary>Height of the lowest point in each slice, at most 0.</summary>
    public float[] Bottom { get; }
    public float[] HalfBeam { get; }
    public float MaxTop { get; }
    public float MaxDepth { get; }
    public float MaxHalfBeam { get; }

    /// <summary>The value of <paramref name="values"/> at <paramref name="x"/> along the ship, 0 at the stern and 1 at the bow.</summary>
    public static float At(float[] values, float x)
    {
        float f = Math.Clamp(x, 0f, 1f) * (values.Length - 1);
        int i = Math.Min((int)f, values.Length - 2);
        return Mathf.Lerp(values[i], values[i + 1], f - i);
    }

    /// <summary>Measures every mesh under <paramref name="ship"/>, in the ship's own frame (bow toward +Z). Null when it has none.</summary>
    public static ShipProfile? Measure(Node3D ship)
    {
        var points = new System.Collections.Generic.List<Vector3>();
        var edges = new System.Collections.Generic.List<(Vector3[] Vertices, int[] Triangles)>();
        foreach (var mesh in ship.FindChildren("*", nameof(MeshInstance3D), true, false).OfType<MeshInstance3D>())
        {
            if (mesh.Mesh is not { } m) continue;
            var toShip = Transform3D.Identity;
            for (Node? n = mesh; n is not null && n != ship; n = n.GetParent())
                if (n is Node3D n3) toShip = n3.Transform * toShip;
            for (int s = 0; s < m.GetSurfaceCount(); s++)
            {
                var arrays = m.SurfaceGetArrays(s);
                var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                if (vertices is null || vertices.Length == 0) continue;
                var indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                var shipFrame = vertices.Select(v => toShip * v).ToArray();
                edges.Add((shipFrame, indices is { Length: > 0 } ? indices : Enumerable.Range(0, vertices.Length).ToArray()));
                points.AddRange(shipFrame);
            }
        }
        if (points.Count == 0) return null;
        float minZ = points.Min(p => p.Z), maxZ = points.Max(p => p.Z);
        if (!(maxZ - minZ > 0.01f)) return null;
        var top = new float[Slices];
        var bottom = new float[Slices];
        var beam = new float[Slices];
        float slice = (maxZ - minZ) / Slices;
        void Add(Vector3 p)
        {
            int i = Math.Clamp((int)((p.Z - minZ) / slice), 0, Slices - 1);
            top[i] = MathF.Max(top[i], p.Y);
            bottom[i] = MathF.Min(bottom[i], p.Y);
            beam[i] = MathF.Max(beam[i], MathF.Abs(p.X));
        }
        // Long hull triangles span many slices, so points are taken along every edge at least once a slice.
        foreach (var (vertices, triangles) in edges)
            for (int t = 0; t + 2 < triangles.Length; t += 3)
                for (int e = 0; e < 3; e++)
                {
                    var (a, b) = (vertices[triangles[t + e]], vertices[triangles[t + (e + 1) % 3]]);
                    int steps = Math.Min(Slices, (int)(MathF.Abs(b.Z - a.Z) / slice) + 1);
                    for (int k = 0; k <= steps; k++) Add(a.Lerp(b, (float)k / steps));
                }
        return new ShipProfile(top, bottom, beam);
    }
}
