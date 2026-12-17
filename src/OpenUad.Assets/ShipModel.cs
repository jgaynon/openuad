using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Assets;

/// <summary>One mesh to draw. <c>World</c> is a row-vector matrix in Unity's left-handed space.</summary>
/// <c>Structural</c> is false for decorations, which the game leaves out when it measures a part.
public sealed record ModelPiece(long MeshPathId, IReadOnlyList<long> Materials, Matrix4x4 World, string NodeName, bool Structural);

/// <summary>An axis-aligned rectangle on the deck plane at height <c>Y</c>.</summary>
public readonly record struct DeckRect(float MinX, float MaxX, float MinZ, float MaxZ, float Y)
{
    public bool Overlaps(DeckRect o, float margin) =>
        MinX < o.MaxX - margin && o.MinX < MaxX - margin && MinZ < o.MaxZ - margin && o.MinZ < MaxZ - margin;
}

public sealed record ModelMount(string Key, PrefabMount Mount, Matrix4x4 World)
{
    public Vector3 Position => World.Translation;

    /// <summary>Heading in degrees, clockwise from the bow (+Z).</summary>
    public float YawDegrees
    {
        get
        {
            var f = Vector3.TransformNormal(Vector3.UnitZ, World);
            return MathF.Atan2(f.X, f.Z) * 180f / MathF.PI;
        }
    }
}

/// <summary>A flattened prefab: what to draw, where parts may go, and the space it takes up.</summary>
public sealed class ShipModel
{
    public List<ModelPiece> Pieces { get; } = new();
    public List<ModelMount> Mounts { get; } = new();
    /// <summary>Deck the part stands on (<c>DeckSize</c>), in model space.</summary>
    public List<DeckRect> Footprints { get; } = new();
    /// <summary>Space taken up above the deck, such as barrels (<c>HangSize</c>).</summary>
    public List<DeckRect> Overhangs { get; } = new();
    /// <summary>Usable hull deck (<c>DeckPlace</c>).</summary>
    public List<DeckRect> Decks { get; } = new();
    public Vector3 Min { get; internal set; }
    public Vector3 Max { get; internal set; }
    public Vector3 Size => Max - Min;
}

/// <summary>Builds hull and part models from the game's prefabs, following the game's own layout rules.</summary>
public sealed class ShipModelBuilder
{
    private readonly UnityAssetsReader _reader;
    private readonly Dictionary<long, UnityMeshData?> _meshes = new();
    private readonly Dictionary<long, (Vector3 Min, Vector3 Max)?> _bounds = new();
    private readonly Dictionary<(string, float), ShipModel> _parts = new();

    public ShipModelBuilder(UnityAssetsReader reader) => _reader = reader;

    /// <summary>
    /// The game's midsection count: <c>RoundToInt(Lerp(min - 0.499, max + 0.499, InverseLerp(tonnage)))</c>.
    /// </summary>
    public static int MiddleSectionCount(PartSpec hull, float tonnage)
    {
        float span = hull.TonnageMax - hull.TonnageMin;
        float t = span > 0f ? Math.Clamp((tonnage - hull.TonnageMin) / span, 0f, 1f) : 0f;
        float lo = hull.SectionsMin - 0.499f, hi = hull.SectionsMax + 0.499f;
        return Math.Max(0, (int)MathF.Round(lo + (hi - lo) * t, MidpointRounding.ToEven));
    }

    public UnityMeshData? GetMesh(long pathId)
    {
        if (_meshes.TryGetValue(pathId, out var mesh)) return mesh;
        mesh = null;
        if (_reader.TryGetMeshByPathId(pathId, out var entry))
        {
            try
            {
                mesh = _reader.ReadMesh(entry);
                if (mesh.Vertices.Length == 0 || mesh.Indices.Length < 3) mesh = null;
            }
            catch (NotSupportedException)
            {
                mesh = null; // compressed mesh
            }
        }
        _meshes[pathId] = mesh;
        return mesh;
    }

    public ShipModel? BuildPart(string prefabName, float scale)
    {
        if (_parts.TryGetValue((prefabName, scale), out var cached)) return cached;
        if (_reader.Prefabs.TryRead(prefabName) is not { } root) return null;
        var model = new ShipModel();
        // The game overwrites the root's scale with the part's scale.
        var world = Matrix4x4.CreateScale(scale);
        foreach (var child in root.Children) Collect(child, world, model, NoVariations, "");
        Measure(model);
        _parts[(prefabName, scale)] = model;
        return model;
    }

    /// <param name="beamPercent">Beam change in percent of the hull's normal beam.</param>
    /// <param name="draughtPercent">Draught change in percent of the hull's normal draught.</param>
    public ShipModel? BuildHull(PartSpec hull, float tonnage, float beamPercent = 0f, float draughtPercent = 0f) =>
        BuildHull(hull.Model, MiddleSectionCount(hull, tonnage), hull.Scale, hull.Params.Variations, beamPercent, draughtPercent);

    public ShipModel? BuildHull(string prefabName, int middleCount, float scale, IReadOnlyCollection<string> variations,
        float beamPercent = 0f, float draughtPercent = 0f)
    {
        if (_reader.Prefabs.TryRead(prefabName)?.Find("Sections") is not { } sections) return null;
        var bow = sections.Children.FirstOrDefault(c => c.Name.StartsWith("Bow", StringComparison.OrdinalIgnoreCase));
        var stern = sections.Children.FirstOrDefault(c => c.Name.StartsWith("Stern", StringComparison.OrdinalIgnoreCase));
        var middles = sections.Children.Where(c => c != bow && c != stern).ToList();

        var order = new List<PrefabNode>(); // stern to bow, along +Z
        if (stern is not null) order.Add(stern);
        if (middles.Count > 0)
        {
            for (int i = middleCount - 1; i >= 0; i--) order.Add(middles[i % middles.Count]);
        }
        if (bow is not null) order.Add(bow);
        if (order.Count == 0) return null;

        var lengths = new float[order.Count];
        var centers = new float[order.Count];
        for (int i = 0; i < order.Count; i++)
        {
            var probe = new ShipModel();
            Collect(order[i], Matrix4x4.Identity, probe, variations, "", forceActive: true);
            Measure(probe);
            float length = probe.Size.Z, center = (probe.Min.Z + probe.Max.Z) * 0.5f;
            var info = order[i].SectionInfo ?? order[i].Descendants().FirstOrDefault(d => d.Active && d.SectionInfo is not null)?.SectionInfo;
            if (info is not null)
            {
                length += info.SizeFrontMod + info.SizeBackMod;
                center += (info.SizeFrontMod - info.SizeBackMod) * 0.5f;
            }
            lengths[i] = length;
            centers[i] = center;
        }

        var model = new ShipModel();
        var root = Matrix4x4.CreateScale(scale);
        float cursor = -0.5f * lengths.Sum();
        for (int i = 0; i < order.Count; i++)
        {
            var s = order[i];
            var position = s.Position with { Z = lengths[i] * 0.5f + cursor + (s.Position.Z - centers[i]) };
            var local = Matrix4x4.CreateScale(1f + beamPercent / 100f, 1f + draughtPercent / 100f, s.Scale.Z)
                * Matrix4x4.CreateFromQuaternion(s.Rotation) * Matrix4x4.CreateTranslation(position);
            CollectInto(s, local * root, model, variations, $"{s.Name}#{i}/");
            cursor += lengths[i];
        }
        Measure(model);
        return model;
    }

    private static readonly string[] NoVariations = Array.Empty<string>();

    // Part.GetVisualRenderers skips a renderer when its name or its parent's name starts with one of these.
    private static readonly string[] UnmeasuredPrefixes = { "BorderVisual", "MountVisual", "Decor", "LOD", "ShipFlag", "DeckProp" };

    private static bool IsUnmeasured(string name) =>
        UnmeasuredPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));

    private static void Collect(PrefabNode node, Matrix4x4 parent, ShipModel model, IReadOnlyCollection<string> variations,
        string keyPrefix, bool forceActive = false, string parentName = "")
    {
        if (!node.Active && !forceActive) return;
        CollectInto(node, node.Local * parent, model, variations, keyPrefix, parentName);
    }

    private static void CollectInto(PrefabNode node, Matrix4x4 world, ShipModel model, IReadOnlyCollection<string> variations,
        string keyPrefix, string parentName = "")
    {
        if (node.MeshPathId != 0 && node.RendererEnabled && !node.Name.StartsWith("LOD", StringComparison.Ordinal))
            model.Pieces.Add(new ModelPiece(node.MeshPathId, node.MaterialPathIds, world, node.Name, !IsUnmeasured(node.Name) && !IsUnmeasured(parentName)));
        if (node.Mount is { } mount)
            model.Mounts.Add(new ModelMount($"{keyPrefix}{model.Mounts.Count}", mount, world));

        if (node.Name.StartsWith("DeckSize", StringComparison.Ordinal)) model.Footprints.Add(UnitBoxRect(world));
        else if (node.Name.StartsWith("HangSize", StringComparison.Ordinal)) model.Overhangs.Add(UnitBoxRect(world));
        else if (node.Name == "DeckPlace") model.Decks.Add(UnitBoxRect(world));

        PrefabNode? chosen = node.Variation is { } v ? ChooseVariant(node, v, variations) : null;
        foreach (var child in node.Children)
        {
            if (node.Variation is not null)
            {
                if (child == chosen) Collect(child, world, model, variations, keyPrefix, forceActive: true, parentName: node.Name);
            }
            else
            {
                Collect(child, world, model, variations, keyPrefix, parentName: node.Name);
            }
        }
    }

    internal static PrefabNode? ChooseVariant(PrefabNode node, PrefabVariation variation, IReadOnlyCollection<string> tokens)
    {
        if (node.Children.Count == 0) return null;
        for (int i = 0; i < variation.Options.Count && i < node.Children.Count; i++)
        {
            if (tokens.Contains(variation.Options[i])) return node.Children[i];
        }
        // "random" hulls hash the design's id in the game; a preview has no id, so use the default.
        int index = variation.Default.Length == 0 ? 0 : Math.Max(0, variation.Options.ToList().IndexOf(variation.Default));
        return node.Children[Math.Min(index, node.Children.Count - 1)];
    }

    private static DeckRect UnitBoxRect(Matrix4x4 world)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < 4; i++)
        {
            var p = Vector3.Transform(new Vector3((i & 1) - 0.5f, 0f, (i >> 1) - 0.5f), world);
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        return new DeckRect(min.X, max.X, min.Z, max.Z, world.M42);
    }

    /// <summary>Drops undrawable pieces and sets the model's bounds from the rest.</summary>
    private void Measure(ShipModel model)
    {
        model.Pieces.RemoveAll(p => MeshBounds(p.MeshPathId) is null);
        if (model.Pieces.Count == 0) return;
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        var measured = model.Pieces.Any(p => p.Structural) ? model.Pieces.Where(p => p.Structural) : model.Pieces;
        foreach (var piece in measured)
        {
            var (lo, hi) = MeshBounds(piece.MeshPathId)!.Value;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y, (i & 4) == 0 ? lo.Z : hi.Z);
                var p = Vector3.Transform(corner, piece.World);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
        }
        model.Min = min;
        model.Max = max;
    }

    private (Vector3 Min, Vector3 Max)? MeshBounds(long pathId)
    {
        if (_bounds.TryGetValue(pathId, out var known)) return known;
        (Vector3, Vector3)? result = null;
        // Lower levels of detail are separate "simplified" meshes drawn only at a distance.
        bool detail = _reader.TryGetMeshByPathId(pathId, out var entry) &&
            !entry.Name.Contains("simplified mesh", StringComparison.OrdinalIgnoreCase) &&
            !entry.Name.Equals("empty_mesh", StringComparison.OrdinalIgnoreCase);
        if (detail && GetMesh(pathId) is { } mesh)
        {
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (var v in mesh.Vertices)
            {
                var p = new Vector3(v.X, v.Y, v.Z);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
            result = (min, max);
        }
        _bounds[pathId] = result;
        return result;
    }
}
