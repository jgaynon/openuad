using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenUad.Assets;

public sealed record ModularHullFamily(
    string Name,
    MeshEntry Bow,
    IReadOnlyList<MeshEntry> Midsections,
    MeshEntry Stern);

public sealed record AssembledHullSection(
    string Role,
    UnityMeshData Mesh,
    Vec3 Offset);

public sealed record AssembledHull(
    string FamilyName,
    IReadOnlyList<AssembledHullSection> Sections,
    Vec3 BoundsMin,
    Vec3 BoundsMax)
{
    public Vec3 Size => new(
        BoundsMax.X - BoundsMin.X,
        BoundsMax.Y - BoundsMin.Y,
        BoundsMax.Z - BoundsMin.Z);
}

/// <summary>
/// Discovers complete modular UAD warship hull families (<c>Rostrum/Bow + Midsection + Stern</c>)
/// inside a <see cref="UnityAssetsReader"/> and stitches them end-to-end along the Z-axis
/// in Godot space with configurable midsection count (hull length).
/// </summary>
public static class ModularHullAssembler
{
    private static readonly Regex HullPartRegex = new(
        @"^([A-Za-z0-9]+)_Hull_(Rostrum|Bow|Midsection|Stern)_(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IReadOnlyList<ModularHullFamily> DiscoverFamilies(IReadOnlyList<MeshEntry> meshes)
    {
        var grouped = new Dictionary<string, (List<MeshEntry> Bows, List<MeshEntry> Mids, List<MeshEntry> Sterns)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var m in meshes)
        {
            if (m.ObjectSize < 10_000) continue;
            if (m.Name.Contains("simplified", StringComparison.OrdinalIgnoreCase) ||
                m.Name.Contains("(Clone)", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var match = HullPartRegex.Match(m.Name);
            if (!match.Success) continue;

            string prefix = match.Groups[1].Value;
            string part = match.Groups[2].Value.ToLowerInvariant();
            if (!grouped.TryGetValue(prefix, out var bucket))
            {
                bucket = (new List<MeshEntry>(), new List<MeshEntry>(), new List<MeshEntry>());
                grouped[prefix] = bucket;
            }

            if (part is "rostrum" or "bow") bucket.Bows.Add(m);
            else if (part == "midsection") bucket.Mids.Add(m);
            else if (part == "stern") bucket.Sterns.Add(m);
        }

        var result = new List<ModularHullFamily>();
        foreach (var (prefix, bucket) in grouped.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (bucket.Bows.Count == 0 || bucket.Mids.Count == 0 || bucket.Sterns.Count == 0)
            {
                continue;
            }

            // Pick matching variant letter (e.g. _A_) when available, otherwise largest mesh
            var bow = PickPreferredVariant(bucket.Bows);
            string variantHint = ExtractVariantToken(bow.Name);
            var stern = PickPreferredVariant(bucket.Sterns, variantHint);
            var mids = bucket.Mids
                .OrderByDescending(m => MatchesVariant(m.Name, variantHint) ? 1 : 0)
                .ThenByDescending(m => m.ObjectSize)
                .ToList();

            result.Add(new ModularHullFamily(prefix, bow, mids, stern));
        }

        return result;
    }

    public static AssembledHull Assemble(
        UnityAssetsReader reader,
        ModularHullFamily family,
        int midsectionCount = 2)
    {
        midsectionCount = Math.Clamp(midsectionCount, 1, 6);

        var sternMesh = reader.ReadMesh(family.Stern).ToGodotSpace();
        var bowMesh = reader.ReadMesh(family.Bow).ToGodotSpace();
        var midMeshes = new List<UnityMeshData>();
        foreach (var midEntry in family.Midsections.Take(3))
        {
            try
            {
                var md = reader.ReadMesh(midEntry).ToGodotSpace();
                if (md.Vertices.Length > 0 && md.Indices.Length >= 3)
                {
                    midMeshes.Add(md);
                }
            }
            catch (NotSupportedException)
            {
                // Skip compressed midsections
            }
        }
        if (midMeshes.Count == 0)
        {
            throw new InvalidOperationException($"No uncompressed midsection mesh found for hull family '{family.Name}'.");
        }

        return StitchSections(family.Name, sternMesh, midMeshes, bowMesh, midsectionCount);
    }

    /// <summary>
    /// Pure Z-axis end-to-end stitching of Stern + N midsections + Bow (centered at X=0, Z=0).
    /// </summary>
    public static AssembledHull StitchSections(
        string familyName,
        UnityMeshData stern,
        IReadOnlyList<UnityMeshData> midPool,
        UnityMeshData bow,
        int midsectionCount)
    {
        var rawPlacements = new List<(string Role, UnityMeshData Mesh, float ZOffset)>();

        var (sMin, sMax) = ComputeBounds(stern.Vertices);
        float cursorZ = 0f;

        // 1. Stern: forward bulkhead (sMax.Z) sits at cursorZ = 0
        rawPlacements.Add(("stern", stern, cursorZ - sMax.Z));

        // 2. Midsections (cyclical order from midPool): aft bulkhead (mMin.Z) aligns to cursorZ
        for (int i = 0; i < midsectionCount; i++)
        {
            var mid = midPool[i % midPool.Count];
            var (mMin, mMax) = ComputeBounds(mid.Vertices);
            float zOff = cursorZ - mMin.Z;
            rawPlacements.Add(($"mid_{i + 1}", mid, zOff));
            cursorZ += mMax.Z - mMin.Z;
        }

        // 3. Bow (Rostrum): aft bulkhead (bMin.Z) aligns to cursorZ
        var (bMin, bMax) = ComputeBounds(bow.Vertices);
        rawPlacements.Add(("bow", bow, cursorZ - bMin.Z));

        // Compute combined bounds so we can center horizontally at X=0, Z=0
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        foreach (var (_, mesh, zOff) in rawPlacements)
        {
            foreach (var v in mesh.Vertices)
            {
                float z = v.Z + zOff;
                if (v.X < minX) minX = v.X;
                if (v.Y < minY) minY = v.Y;
                if (z < minZ) minZ = z;
                if (v.X > maxX) maxX = v.X;
                if (v.Y > maxY) maxY = v.Y;
                if (z > maxZ) maxZ = z;
            }
        }

        float centerX = (minX + maxX) * 0.5f;
        float centerZ = (minZ + maxZ) * 0.5f;
        float yShift = -minY - MathF.Min(2.0f, (maxY - minY) * 0.12f);

        var sections = new List<AssembledHullSection>(rawPlacements.Count);
        foreach (var (role, mesh, zOff) in rawPlacements)
        {
            sections.Add(new AssembledHullSection(role, mesh, new Vec3(-centerX, yShift, zOff - centerZ)));
        }

        return new AssembledHull(
            familyName,
            sections,
            new Vec3(minX - centerX, minY + yShift, minZ - centerZ),
            new Vec3(maxX - centerX, maxY + yShift, maxZ - centerZ));
    }

    public static (Vec3 Min, Vec3 Max) ComputeBounds(Vec3[] vertices)
    {
        if (vertices.Length == 0)
        {
            return (new Vec3(0, 0, 0), new Vec3(0, 0, 0));
        }
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        foreach (var v in vertices)
        {
            if (v.X < minX) minX = v.X;
            if (v.Y < minY) minY = v.Y;
            if (v.Z < minZ) minZ = v.Z;
            if (v.X > maxX) maxX = v.X;
            if (v.Y > maxY) maxY = v.Y;
            if (v.Z > maxZ) maxZ = v.Z;
        }
        return (new Vec3(minX, minY, minZ), new Vec3(maxX, maxY, maxZ));
    }

    private static MeshEntry PickPreferredVariant(List<MeshEntry> list, string? variantHint = null) =>
        list.OrderByDescending(m => !string.IsNullOrEmpty(variantHint) && MatchesVariant(m.Name, variantHint) ? 2 : 0)
            .ThenByDescending(m => m.Name.Contains("_A_", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenByDescending(m => m.ObjectSize)
            .First();

    private static string ExtractVariantToken(string meshName)
    {
        var m = HullPartRegex.Match(meshName);
        if (!m.Success) return "";
        string rest = m.Groups[3].Value;
        int sep = rest.IndexOf('_');
        return sep > 0 ? rest[..sep] : rest;
    }

    private static bool MatchesVariant(string meshName, string variantHint)
    {
        if (string.IsNullOrEmpty(variantHint)) return false;
        string tok = ExtractVariantToken(meshName);
        return tok.StartsWith(variantHint, StringComparison.OrdinalIgnoreCase);
    }
}
