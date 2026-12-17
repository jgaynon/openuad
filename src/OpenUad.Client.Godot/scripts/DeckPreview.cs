using System;
using Godot;
using OpenUad.Assets;

namespace OpenUad.Client.Godot;

// Original, cosmetic silhouettes. All dimensions use the same local scale.
internal sealed record DeckMesh(ArrayMesh Mesh, bool NaturalScale);

internal static class DeckPreview
{
    // Vertical intersection in XZ. Take the highest surface at the station.
    internal static float Surface(AssembledHull hull, float z)
    {
        float height = float.NegativeInfinity;
        foreach (var section in hull.Sections)
        {
            var v = section.Mesh.Vertices;
            var indices = section.Mesh.Indices;
            float x = -section.Offset.X, localZ = z - section.Offset.Z;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                var a = v[indices[i]];
                var b = v[indices[i+1]];
                var c = v[indices[i+2]];
                float dx = x-a.X, dz = localZ-a.Z;
                float ux = b.X-a.X, uz = b.Z-a.Z;
                float vx = c.X-a.X, vz = c.Z-a.Z;
                float det = ux*vz-uz*vx;
                if (MathF.Abs(det) < 1e-7f) continue;
                float u = (dx*vz-dz*vx)/det, w = (ux*dz-uz*dx)/det;
                if (u < -0.0001f || w < -0.0001f || u+w > 1.0001f) continue;
                height = MathF.Max(height, section.Offset.Y+a.Y+u*(b.Y-a.Y)+w*(c.Y-a.Y));
            }
        }
        return float.IsFinite(height) ? height : hull.BoundsMax.Y;
    }

    internal static void Add(Node3D root, float length, float width, Func<float,float> surface,
        System.Collections.Generic.IReadOnlyDictionary<DeckComponentKind, DeckMesh> meshes,
        bool allowNaturalScale = true)
    {
        float unit = MathF.Min(width, length * .135f);
        var steel = Paint("798797");
        var trim = Paint("b5c1c7");
        var dark = Paint("293640");
        var glass = Paint("284957");
        var band = Paint("c68550");
        static StandardMaterial3D Paint(string hex) => new() { AlbedoColor = new Color(hex), Roughness = .72f };
        Node3D Station(string name, float fraction)
        {
            float z = fraction * length;
            var node = new Node3D { Name = name, Position = new(0, surface(z)-.02f*unit, z),
                Scale = Vector3.One * unit };
            root.AddChild(node);
            return node;
        }
        static void Box(Node3D n, Material m, float w,float h,float d,float y,float z=0,float x=0)
            => n.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new(w,h,d) },
                Position = new(x,y,z), MaterialOverride = m });
        static void Round(Node3D n, Material m, float radius,float h,float y,float top=1)
            => n.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { BottomRadius=radius,
                TopRadius=radius*top, Height=h, RadialSegments=16 }, Position=new(0,y,0), MaterialOverride=m });

        bool Attach(Node3D station, DeckComponentKind kind, Vector3 limits, float lift = 0)
        {
            if (!meshes.TryGetValue(kind, out var entry)) return false;
            var mesh = entry.Mesh;
            var box = mesh.GetAabb();
            var pivot = box.GetCenter();
            pivot.Y = box.Position.Y;
            float scale = entry.NaturalScale && allowNaturalScale
                ? 1f / unit
                : MathF.Min(limits.X / box.Size.X, MathF.Min(limits.Y / box.Size.Y, limits.Z / box.Size.Z));
            station.AddChild(new MeshInstance3D
            {
                Mesh = mesh, MaterialOverride = trim, Scale = Vector3.One * scale,
                Position = Vector3.Up * lift - pivot * scale
            });
            return true;
        }

        foreach (int side in new[]{1,-1})
        {
            var bridge = Station(side>0 ? "Bridge" : "AftHouse", .133f*side);
            if (side < 0) bridge.Scale *= .78f;
            if (!Attach(bridge, DeckComponentKind.Superstructure, new(.68f,1.1f,.65f)))
            {
                Box(bridge,steel,.64f,.16f,.62f,.08f);
                Box(bridge,trim,.68f,.025f,.65f,.165f);
                Box(bridge,steel,.40f,.22f,.40f,.28f);
                Box(bridge,trim,.64f,.035f,.36f,.39f);
                Box(bridge,glass,.49f,.07f,.31f,.44f);
                Box(bridge,trim,.54f,.03f,.35f,.49f);
                Round(bridge,steel,.118f,.17f,.585f,.7f);
                Round(bridge,dark,.019f,.5f,.83f,.45f);
                Box(bridge,dark,.49f,.015f,.022f,.84f);
                Box(bridge,dark,.30f,.013f,.022f,.98f);
            }

            var funnel = Station("Funnel", .042f*side);
            if (!Attach(funnel, DeckComponentKind.Funnel, new(.4f,.68f,.49f)))
            {
                funnel.Scale = new(unit,unit,unit*1.24f);
                Round(funnel,steel,.20f,.12f,.06f,.9f);
                Round(funnel,steel,.146f,.50f,.35f,.87f);
                Round(funnel,band,.135f,.045f,.53f);
                Round(funnel,dark,.135f,.087f,.60f);
                Round(funnel,trim,.14f,.016f,.647f);
                Round(funnel,dark,.118f,.009f,.657f);
            }

            foreach (bool raised in new[]{false,true})
            {
                var turret = Station("Turret", side*(raised ? .27f : .36f));
                if (side<0) turret.RotateY(MathF.PI);
                float lift = raised ? .16f : 0;
                if (Attach(turret, DeckComponentKind.Turret, new(.45f,.26f,.65f), lift))
                {
                    if (raised) Round(turret, steel, .16f, lift, lift/2);
                    continue;
                }
                Round(turret,steel,.19f,.10f+lift,.05f+lift/2);
                Round(turret,dark,.20f,.024f,.105f+lift);
                Round(turret,trim,.224f,.14f,.185f+lift,.80f);
                foreach (int sign in new[]{-1,1})
                    Box(turret,dark,.037f,.038f,.46f,.18f+lift,.365f,.065f*sign);
            }
        }
    }
}
