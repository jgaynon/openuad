using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace OpenUad.Assets;

[Flags]
public enum MountKinds
{
    None = 0,
    Center = 1 << 0,
    Side = 1 << 1,
    Barbette = 1 << 2,
    Casemate = 1 << 3,
    TowerMain = 1 << 4,
    TowerSec = 1 << 5,
    Funnel = 1 << 6,
    SiBarbette = 1 << 7,
    SubTorpedo = 1 << 8,
    DeckTorpedo = 1 << 9,
    Special = 1 << 10,
}

/// <summary>The serialized fields of the game's <c>Mount</c> component. A zero limit means "no limit".</summary>
public sealed record PrefabMount(
    MountKinds Kinds,
    float CaliberMin,
    float CaliberMax,
    bool RotateSame,
    bool RotateForwardBack,
    bool RotateLeftRight,
    int BarrelsMin,
    int BarrelsMax,
    float AngleLeft,
    float AngleRight)
{
    public bool AcceptsGun(float caliberInches, int barrels) =>
        (CaliberMin <= 0f || caliberInches >= CaliberMin) &&
        (CaliberMax <= 0f || caliberInches <= CaliberMax) &&
        (BarrelsMin <= 0 || barrels >= BarrelsMin) &&
        (BarrelsMax <= 0 || barrels <= BarrelsMax);
}

/// <summary>The game's <c>Variation</c> component: option N names child N, and exactly one child is shown.</summary>
public sealed record PrefabVariation(bool Random, string Default, IReadOnlyList<string> Options);

/// <summary>The game's <c>SectionInfo</c> component: adjusts a hull section's length when sections are stacked.</summary>
public sealed record PrefabSectionInfo(float SizeFrontMod, float SizeBackMod);

public sealed class PrefabNode
{
    public required string Name { get; init; }
    public required bool Active { get; init; }
    public required Vector3 Position { get; init; }
    public required Quaternion Rotation { get; init; }
    public required Vector3 Scale { get; init; }
    public long MeshPathId { get; init; }
    public IReadOnlyList<long> MaterialPathIds { get; init; } = Array.Empty<long>();
    public bool RendererEnabled { get; init; }
    public PrefabMount? Mount { get; init; }
    public PrefabVariation? Variation { get; init; }
    public PrefabSectionInfo? SectionInfo { get; init; }
    public IReadOnlyList<PrefabNode> Children { get; init; } = Array.Empty<PrefabNode>();

    /// <summary>Local transform for row vectors, so world = Local * parentWorld.</summary>
    public Matrix4x4 Local =>
        Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Position);

    public PrefabNode? Find(string name)
    {
        if (Name == name) return this;
        foreach (var c in Children)
        {
            if (c.Find(name) is { } hit) return hit;
        }
        return null;
    }

    public IEnumerable<PrefabNode> Descendants()
    {
        foreach (var c in Children)
        {
            yield return c;
            foreach (var d in c.Descendants()) yield return d;
        }
    }
}

/// <summary>
/// Reads prefab hierarchies from a <c>resources.assets</c> file. The <c>model</c> columns of <c>parts.csv</c> and
/// <c>partModels.csv</c> name root GameObjects, so this yields the game's own section layout, mounts and fittings.
/// Component layouts are for Unity 2020.3.11f1 without type trees.
/// </summary>
public sealed class UnityPrefabReader
{
    internal const int GameObjectClassId = 1;
    internal const int TransformClassId = 4;
    internal const int MeshRendererClassId = 23;
    internal const int MeshFilterClassId = 33;
    private const int MonoBehaviourClassId = 114;
    private const int MonoBehaviourHeader = 28; // GameObject PPtr, enabled, script PPtr
    private const int MountObjectSize = 156;
    private const int MaxDepth = 64, MaxNodes = 200_000;

    private readonly UnityAssetsReader _reader;
    private readonly Dictionary<string, long> _roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PrefabNode> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly (int, long) _mountScript, _variationScript, _sectionScript;

    internal UnityPrefabReader(UnityAssetsReader reader)
    {
        _reader = reader;
        var scriptVotes = new Dictionary<(int, long), string>();
        foreach (var (id, entry) in reader.SceneObjects)
        {
            if (entry.ClassId != TransformClassId) continue;
            var tr = ReadTransform(entry);
            if (tr.Father == 0 && TryRead(tr.GameObject, GameObjectClassId, out var go))
            {
                _roots.TryAdd(ReadGameObject(go).Name, id);
            }
        }

        // MonoScript names live in another file. Identify the three scripts needed by their
        // unique layout plus the GameObject they sit on, which also survives path id changes.
        foreach (var (_, entry) in reader.SceneObjects)
        {
            if (entry.ClassId != MonoBehaviourClassId || entry.Script == 0) continue;
            var key = (entry.ScriptFileId, entry.Script);
            if (scriptVotes.ContainsKey(key)) continue;
            if (entry.Size is not (40 or MountObjectSize) && entry.Size > 256) continue;
            byte[] b = reader.ReadSceneObject(entry);
            if (b.Length < MonoBehaviourHeader || !TryRead(I64(b, 4), GameObjectClassId, out var go)) continue;
            string owner = ReadGameObject(go).Name;
            if (entry.Size == MountObjectSize && owner.StartsWith("Mount:", StringComparison.Ordinal))
                (scriptVotes[key], _mountScript) = ("Mount", key);
            else if (owner == "Variation" && TryParseVariation(b) is not null)
                (scriptVotes[key], _variationScript) = ("Variation", key);
            else if (entry.Size == 40 && owner is "Bow" or "Stern" && b.Length == 40)
                (scriptVotes[key], _sectionScript) = ("SectionInfo", key);
        }
    }

    public IReadOnlyCollection<string> PrefabNames => _roots.Keys;
    public bool Contains(string name) => _roots.ContainsKey(name);

    public PrefabNode? TryRead(string prefabName)
    {
        if (_cache.TryGetValue(prefabName, out var cached)) return cached;
        if (!_roots.TryGetValue(prefabName, out long id)) return null;
        _nodesLeft = MaxNodes;
        _path.Clear();
        var node = ReadNode(id, 0);
        _cache[prefabName] = node;
        return node;
    }

    private int _nodesLeft;
    private readonly HashSet<long> _path = new();

    private PrefabNode ReadNode(long transformId, int depth)
    {
        if (--_nodesLeft < 0) throw new InvalidDataException("Prefab hierarchy has too many nodes.");
        if (depth > MaxDepth) throw new InvalidDataException("Prefab hierarchy is too deep.");
        if (!_path.Add(transformId)) throw new InvalidDataException("Prefab hierarchy contains itself.");
        if (!TryRead(transformId, TransformClassId, out var entry)) throw new InvalidDataException($"Missing Transform {transformId}.");
        var tr = ReadTransform(entry, _nodesLeft);
        if (!TryRead(tr.GameObject, GameObjectClassId, out var goEntry)) throw new InvalidDataException($"Missing GameObject {tr.GameObject}.");
        var go = ReadGameObject(goEntry);

        long mesh = 0;
        bool rendererEnabled = false;
        IReadOnlyList<long> materials = Array.Empty<long>();
        PrefabMount? mount = null;
        PrefabVariation? variation = null;
        PrefabSectionInfo? section = null;
        foreach (long componentId in go.Components)
        {
            if (!_reader.SceneObjects.TryGetValue(componentId, out var c)) continue;
            switch (c.ClassId)
            {
                case MeshFilterClassId:
                {
                    byte[] b = _reader.ReadSceneObject(c);
                    if (b.Length >= 24 && I32(b, 12) == 0) mesh = I64(b, 16);
                    break;
                }
                case MeshRendererClassId:
                {
                    byte[] b = _reader.ReadSceneObject(c);
                    if (b.Length < 72) break;
                    rendererEnabled = b[12] != 0;
                    int count = I32(b, 68);
                    if (count < 0 || 72 + (long)count * 12 > b.Length) break;
                    var list = new long[count];
                    for (int i = 0; i < count; i++) list[i] = I32(b, 72 + i * 12) == 0 ? I64(b, 76 + i * 12) : 0;
                    materials = list;
                    break;
                }
                case MonoBehaviourClassId when c.Script != 0:
                {
                    var key = (c.ScriptFileId, c.Script);
                    if (key == _mountScript && c.Size == MountObjectSize) mount = ParseMount(_reader.ReadSceneObject(c));
                    else if (key == _variationScript) variation = TryParseVariation(_reader.ReadSceneObject(c));
                    else if (key == _sectionScript && c.Size == 40)
                    {
                        byte[] b = _reader.ReadSceneObject(c);
                        section = new PrefabSectionInfo(F32(b, 32), F32(b, 36));
                    }
                    break;
                }
            }
        }

        var children = new PrefabNode[tr.Children.Length];
        for (int i = 0; i < children.Length; i++) children[i] = ReadNode(tr.Children[i], depth + 1);
        _path.Remove(transformId);

        return new PrefabNode
        {
            Name = go.Name,
            Active = go.Active,
            Position = tr.Position,
            Rotation = tr.Rotation,
            Scale = tr.Scale,
            MeshPathId = mesh,
            MaterialPathIds = materials,
            RendererEnabled = rendererEnabled,
            Mount = mount,
            Variation = variation,
            SectionInfo = section,
            Children = children,
        };
    }

    internal static PrefabMount ParseMount(byte[] b)
    {
        // Each serialized bool is padded to four bytes.
        int at = MonoBehaviourHeader + 4; // empty m_Name
        bool Flag() { bool v = b[at] != 0; at += 4; return v; }
        float Single() { float v = F32(b, at); at += 4; return v; }
        int Int() { int v = I32(b, at); at += 4; return v; }

        var kinds = MountKinds.None;
        for (int i = 0; i < 11; i++)
        {
            if (Flag()) kinds |= (MountKinds)(1 << i);
        }
        float calMin = Single(), calMax = Single();
        bool same = Flag(), foreAft = Flag(), leftRight = Flag();
        int barMin = Int(), barMax = Int();
        _ = Flag(); _ = Flag(); _ = Flag(); // ignoreExpand, ignoreParent, ignoreHeight
        float left = Single(), right = Single();
        return new PrefabMount(kinds, calMin, calMax, same, foreAft, leftRight, barMin, barMax, left, right);
    }

    private static PrefabVariation? TryParseVariation(byte[] b)
    {
        int at = MonoBehaviourHeader;
        if (!TryString(b, ref at, out _) || at + 4 > b.Length) return null;
        int random = I32(b, at);
        at += 4;
        if (random is not (0 or 1) || !TryString(b, ref at, out string fallback) || at + 4 > b.Length) return null;
        int count = I32(b, at);
        at += 4;
        if (count is < 1 or > 64) return null;
        var options = new string[count];
        for (int i = 0; i < count; i++)
        {
            if (!TryString(b, ref at, out options[i])) return null;
        }
        return new PrefabVariation(random != 0, fallback, options);
    }

    private static bool TryString(byte[] b, ref int at, out string value)
    {
        value = "";
        if (at + 4 > b.Length) return false;
        int len = I32(b, at);
        if (len < 0 || at + 4 + (long)len > b.Length) return false;
        value = Encoding.UTF8.GetString(b, at + 4, len);
        at = (at + 4 + len + 3) & ~3;
        return true;
    }

    private bool TryRead(long pathId, int classId, out SceneObjectEntry entry) =>
        _reader.SceneObjects.TryGetValue(pathId, out entry) && entry.ClassId == classId;

    private (string Name, bool Active, long[] Components) ReadGameObject(SceneObjectEntry entry)
    {
        byte[] b = _reader.ReadSceneObject(entry);
        int count = I32(b, 0);
        if (count < 0 || 4 + (long)count * 12 + 8 > b.Length) throw new InvalidDataException("Invalid GameObject.");
        var components = new long[count];
        for (int i = 0; i < count; i++) components[i] = I64(b, 8 + i * 12);
        int at = 4 + count * 12 + 4; // layer
        if (!TryString(b, ref at, out string name) || at + 3 > b.Length) throw new InvalidDataException("Invalid GameObject name.");
        return (name, b[at + 2] != 0, components);
    }

    private (long GameObject, Quaternion Rotation, Vector3 Position, Vector3 Scale, long[] Children, long Father) ReadTransform(SceneObjectEntry entry, int maxChildren = MaxNodes)
    {
        byte[] b = _reader.ReadSceneObject(entry);
        if (b.Length < 68) throw new InvalidDataException("Invalid Transform.");
        int count = I32(b, 52);
        if (count < 0 || 56 + (long)count * 12 + 12 > b.Length) throw new InvalidDataException("Invalid Transform children.");
        if (count > maxChildren) throw new InvalidDataException("Prefab hierarchy has too many nodes.");
        var children = new long[count];
        for (int i = 0; i < count; i++) children[i] = I64(b, 60 + i * 12);
        return (I64(b, 4),
            new Quaternion(F32(b, 12), F32(b, 16), F32(b, 20), F32(b, 24)),
            new Vector3(F32(b, 28), F32(b, 32), F32(b, 36)),
            new Vector3(F32(b, 40), F32(b, 44), F32(b, 48)),
            children,
            I64(b, 60 + count * 12));
    }

    private static int I32(byte[] b, int at) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at, 4));
    private static long I64(byte[] b, int at) => BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(at, 8));
    private static float F32(byte[] b, int at) => BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(at, 4));
}
