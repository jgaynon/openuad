using System.Text.RegularExpressions;

namespace OpenUad.Assets;

public enum DeckComponentKind { Superstructure, Funnel, Turret }

public sealed record DeckComponent(DeckComponentKind Kind, long PathId, string Name);

/// <summary>A lightweight index over one open archive. Geometry is decoded only on request.</summary>
public sealed class DeckComponentCatalog
{
    private static readonly Regex Words = new(
        @"[A-Z]+(?=[A-Z][a-z]|[^A-Za-z]|$)|[A-Z]?[a-z]+|[A-Z]+",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly Dictionary<long, MeshEntry> _entries = new();
    private readonly Func<MeshEntry, UnityMeshData> _decode;
    public IReadOnlyList<DeckComponent> Components { get; }

    public DeckComponentCatalog(IEnumerable<MeshEntry> meshes, Func<MeshEntry, UnityMeshData> decode)
    {
        ArgumentNullException.ThrowIfNull(decode);
        _decode = decode;
        var items = new List<DeckComponent>();
        foreach (var mesh in meshes)
        {
            if (mesh.ObjectSize == 0 || IsLowDetailStub(mesh.Name) || Classify(mesh.Name) is not { } kind) continue;
            if (!_entries.TryAdd(mesh.PathId, mesh))
                throw new InvalidDataException($"Duplicate component path ID {mesh.PathId}.");
            items.Add(new(kind, mesh.PathId, mesh.Name));
        }
        Components = Array.AsReadOnly(items.OrderBy(c => c.Kind)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.PathId).ToArray());
    }

    private static bool IsLowDetailStub(string name) =>
        name.StartsWith("lod_", StringComparison.OrdinalIgnoreCase);

    private static DeckComponentKind? Classify(string name)
    {
        DeckComponentKind? result = null;
        foreach (Match word in Words.Matches(name))
        {
            DeckComponentKind? kind;
            switch (word.Value.ToLowerInvariant())
            {
                case "collision": case "collider": case "proxy": case "simplified": case "clone":
                    return null;
                case "tower": case "bridge": case "superstructure": case "deckhouse":
                    kind = DeckComponentKind.Superstructure; break;
                case "funnel": case "smokestack":
                    kind = DeckComponentKind.Funnel; break;
                case "turret":
                    kind = DeckComponentKind.Turret; break;
                default: continue;
            }
            if (result.HasValue && result != kind) return null;
            result = kind;
        }
        return result;
    }

    /// <summary>Returns one mesh in Godot coordinates. Unknown IDs and invalid triangles fail explicitly.</summary>
    public UnityMeshData ReadGodotMesh(long pathId)
    {
        if (!_entries.TryGetValue(pathId, out var entry))
            throw new KeyNotFoundException($"Unknown deck component {pathId}.");
        var mesh = _decode(entry);
        if (mesh.Indices.Length < 3 || mesh.Indices.Length % 3 != 0 ||
            mesh.Indices.Any(i => (uint)i >= (uint)mesh.Vertices.Length) ||
            (mesh.Normals.Length != 0 && mesh.Normals.Length != mesh.Vertices.Length) ||
            !mesh.Vertices.All(Finite) || !mesh.Normals.All(Finite))
            throw new InvalidDataException($"Invalid geometry for {entry.Name} ({pathId}).");
        return mesh.ToGodotSpace();
    }

    private static bool Finite(Vec3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
