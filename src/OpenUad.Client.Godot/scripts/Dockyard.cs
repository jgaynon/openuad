using System;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>
/// A plain fitting-out basin for the ship designer: quays on both sides of the ship, a lock wall at each end, and sheds,
/// cranes and stores along the far quay. Everything is built from simple shapes sized to the ship.
/// </summary>
public static class Dockyard
{
    private static readonly Color Stone = new(0.36f, 0.35f, 0.33f);
    private static readonly Color Paving = new(0.24f, 0.23f, 0.22f);
    private static readonly Color Brick = new(0.5f, 0.3f, 0.24f);
    private static readonly Color Roof = new(0.25f, 0.27f, 0.29f);
    private static readonly Color Steel = new(0.22f, 0.23f, 0.24f);
    private static readonly Color Timber = new(0.45f, 0.36f, 0.25f);
    private static readonly Color Coping = new(0.46f, 0.44f, 0.4f);
    private static readonly Color Joint = new(0.16f, 0.16f, 0.15f);
    private static readonly Color Tank = new(0.3f, 0.32f, 0.31f);

    /// <summary>Adds a basin around a ship of <paramref name="length"/> by <paramref name="beam"/> metres, centred on the origin.</summary>
    public static Node3D Build(float length, float beam)
    {
        var root = new Node3D { Name = "Dockyard" };
        float halfWater = MathF.Max(beam * 1.6f, 14f), quayDepth = MathF.Max(length * 0.35f, 40f), span = length * 1.6f + 80f;
        const float quayTop = 3f;
        // Quays either side of the basin, their tops a few metres above the water.
        foreach (float side in new[] { -1f, 1f })
        {
            Box(root, new Vector3(quayDepth, quayTop + 6f, span), new Vector3(side * (halfWater + quayDepth / 2f), quayTop / 2f - 3f, 0f), Stone);
            Box(root, new Vector3(quayDepth - 1f, 0.2f, span - 1f), new Vector3(side * (halfWater + quayDepth / 2f), quayTop + 0.1f, 0f), Paving);
            // A coping of lighter stone along the edge, and expansion joints across the paving.
            Box(root, new Vector3(2f, 0.3f, span - 1f), new Vector3(side * (halfWater + 1f), quayTop + 0.15f, 0f), Coping);
            for (float z = -span / 2f + 12f; z < span / 2f; z += 12f)
                Box(root, new Vector3(quayDepth - 3f, 0.22f, 0.25f), new Vector3(side * (halfWater + 2f + (quayDepth - 3f) / 2f), quayTop + 0.12f, z), Joint);
            // A pair of rail tracks runs the length of the quay.
            foreach (float track in new[] { 9f, 14f })
                foreach (float rail in new[] { -0.75f, 0.75f })
                    Box(root, new Vector3(0.15f, 0.3f, span - 2f), new Vector3(side * (halfWater + track + rail), quayTop + 0.25f, 0f), Steel);
            // Bollards along the edge.
            for (float z = -span / 2f + 8f; z < span / 2f - 4f; z += 18f)
                Box(root, new Vector3(0.8f, 0.9f, 0.8f), new Vector3(side * (halfWater + 1.5f), quayTop + 0.6f, z), Steel);
        }
        // Lock walls close the basin at both ends.
        foreach (float end in new[] { -1f, 1f })
            Box(root, new Vector3(halfWater * 2f, quayTop + 6f, 8f), new Vector3(0f, quayTop / 2f - 3f, end * (span / 2f + 4f)), Stone);

        // The far quay, across the ship from the designer's starboard view, carries the yard's buildings.
        float far = halfWater + 10f;
        int sheds = Math.Max(2, (int)(span / 70f));
        for (int i = 0; i < sheds; i++)
        {
            float z = -span / 2f + (i + 0.5f) * span / sheds;
            float depth = MathF.Min(quayDepth - 14f, 30f), width = span / sheds - 8f, height = 12f + 4f * (i % 2);
            var shed = Box(root, new Vector3(depth, height, width), new Vector3(far + depth / 2f + 6f, quayTop + height / 2f, z), i % 2 == 0 ? Brick : Stone);
            var roof = new MeshInstance3D
            {
                Mesh = new PrismMesh { Size = new Vector3(depth + 1f, 5f, width + 1f) },
                Position = new Vector3(0f, height / 2f + 2.5f, 0f),
                MaterialOverride = Material(Roof),
            };
            shed.AddChild(roof);
        }
        // Travelling cranes on the far quay, one per hundred metres of ship.
        int cranes = Math.Max(1, (int)(length / 100f));
        for (int i = 0; i < cranes; i++)
        {
            float z = -length / 2f + (i + 0.5f) * length / cranes;
            foreach (float leg in new[] { -4f, 4f })
                Box(root, new Vector3(1f, 26f, 1f), new Vector3(far - 2f, quayTop + 13f, z + leg), Steel);
            Box(root, new Vector3(halfWater * 1.3f + 8f, 1.5f, 2f), new Vector3(far - halfWater * 0.65f, quayTop + 26f, z), Steel);
        }
        // Stores of timber stacked on the near quay.
        float near = -(halfWater + 8f);
        for (int i = 0; i < 4; i++)
            Box(root, new Vector3(4f, 1.2f + (i % 2), 6f), new Vector3(near - 4f - 6f * (i / 2), quayTop + 0.6f, length * 0.25f + 8f * (i % 2)), Timber);
        // Two storage tanks on the near quay, towards the stern.
        for (int i = 0; i < 2; i++)
            root.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 5f, BottomRadius = 5f, Height = 9f },
                Position = new Vector3(near - 18f, quayTop + 4.5f, -length * 0.2f - 12f * i),
                MaterialOverride = Material(Tank),
            });
        return root;
    }

    private static MeshInstance3D Box(Node3D parent, Vector3 size, Vector3 position, Color color)
    {
        var box = new MeshInstance3D { Mesh = new BoxMesh { Size = size }, Position = position, MaterialOverride = Material(color) };
        parent.AddChild(box);
        return box;
    }

    private static StandardMaterial3D Material(Color color) => new() { AlbedoColor = color, Roughness = 0.9f };
}
