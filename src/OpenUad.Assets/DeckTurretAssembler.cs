using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenUad.Assets;

public sealed record AssembledDeckTurret(string Name, UnityMeshData Mesh, int BarrelCount);

/// <summary>
/// Combines UAD's family-specific naval gun house and barrel meshes into one preview
/// turret. The Hood twin 15-inch mount is calibrated from the gun-port rings in
/// <c>Hood_gun_380_x2_001</c>; other hull families keep the generic catalogue fallback.
/// </summary>
public static class DeckTurretAssembler
{
    // Gun-port centres and barrel breech depth measured from Hood_gun_380_x2_001 in Godot space.
    private static readonly Vec3[] HoodTwin380Offsets =
    {
        new(-1.362f, 2.718f, 2.2f),
        new(1.362f, 2.718f, 2.2f),
    };

    public static AssembledDeckTurret? TryBuildFamilyTurret(UnityAssetsReader reader, string familyPrefix)
    {
        if (!familyPrefix.Equals("Hood", StringComparison.OrdinalIgnoreCase)) return null;

        var houseRx = new Regex(
            $"^{Regex.Escape(familyPrefix)}_gun_(\\d+)_x2_\\d+$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var houses = reader.Meshes
            .Where(IsUsable)
            .Select(m => (Entry: m, Match: houseRx.Match(m.Name)))
            .Where(t => t.Match.Success)
            .OrderByDescending(t => int.Parse(t.Match.Groups[1].Value))
            .ThenBy(t => t.Entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (houses.Count == 0) return null;

        var house = houses[0];
        string caliber = house.Match.Groups[1].Value;
        var barrelRx = new Regex(
            $"^{Regex.Escape(familyPrefix)}_gun_{caliber}_barrel_\\d+$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var barrel = reader.Meshes
            .Where(IsUsable)
            .Where(m => barrelRx.IsMatch(m.Name))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (barrel is null) return null;

        var houseMesh = reader.ReadMesh(house.Entry).ToGodotSpace();
        var barrelMesh = reader.ReadMesh(barrel).ToGodotSpace();
        if (houseMesh.Vertices.Length == 0 || barrelMesh.Vertices.Length == 0) return null;

        var combined = Combine(houseMesh, barrelMesh, HoodTwin380Offsets);
        return new AssembledDeckTurret(
            $"{house.Entry.Name} + {HoodTwin380Offsets.Length}x {barrel.Name}",
            combined,
            HoodTwin380Offsets.Length);
    }

    public static UnityMeshData Combine(UnityMeshData body, UnityMeshData part, IReadOnlyList<Vec3> offsets)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(offsets);
        if (offsets.Count == 0) throw new ArgumentException("At least one part offset is required.", nameof(offsets));
        if (body.Indices.Length % 3 != 0 || part.Indices.Length % 3 != 0)
            throw new InvalidDataException("Triangle indices must be a multiple of three.");

        int extraVerts = part.Vertices.Length * offsets.Count;
        int extraIndices = part.Indices.Length * offsets.Count;
        var vertices = new Vec3[body.Vertices.Length + extraVerts];
        var indices = new int[body.Indices.Length + extraIndices];
        Array.Copy(body.Vertices, vertices, body.Vertices.Length);
        Array.Copy(body.Indices, indices, body.Indices.Length);

        bool hasNormals = body.Normals.Length == body.Vertices.Length &&
                          part.Normals.Length == part.Vertices.Length;
        var normals = hasNormals ? new Vec3[vertices.Length] : Array.Empty<Vec3>();
        if (hasNormals) Array.Copy(body.Normals, normals, body.Normals.Length);

        bool hasUvs = body.Uvs is not null && part.Uvs is not null &&
                      body.Uvs.Length == body.Vertices.Length && part.Uvs.Length == part.Vertices.Length;
        Vec2[]? uvs = hasUvs ? new Vec2[vertices.Length] : null;
        if (hasUvs) Array.Copy(body.Uvs!, uvs!, body.Uvs!.Length);

        int vertexCursor = body.Vertices.Length;
        int indexCursor = body.Indices.Length;
        foreach (var offset in offsets)
        {
            for (int i = 0; i < part.Vertices.Length; i++)
            {
                var v = part.Vertices[i];
                vertices[vertexCursor + i] = new Vec3(v.X + offset.X, v.Y + offset.Y, v.Z + offset.Z);
                if (hasNormals) normals[vertexCursor + i] = part.Normals[i];
                if (hasUvs) uvs![vertexCursor + i] = part.Uvs![i];
            }
            for (int i = 0; i < part.Indices.Length; i++)
            {
                int idx = part.Indices[i];
                if ((uint)idx >= (uint)part.Vertices.Length)
                    throw new InvalidDataException("Part index is outside its vertex array.");
                indices[indexCursor + i] = idx + vertexCursor;
            }
            vertexCursor += part.Vertices.Length;
            indexCursor += part.Indices.Length;
        }

        return new UnityMeshData($"{body.Name}+{part.Name}x{offsets.Count}", vertices, normals, indices, uvs);
    }

    private static bool IsUsable(MeshEntry m) =>
        m.ObjectSize > 0 &&
        !m.Name.StartsWith("lod_", StringComparison.OrdinalIgnoreCase) &&
        !m.Name.Contains("simplified", StringComparison.OrdinalIgnoreCase) &&
        !m.Name.Contains("(Clone)", StringComparison.OrdinalIgnoreCase);
}
