using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OpenUad.Assets;

public sealed record TextAssetEntry(
    long PathId,
    string Name,
    long AbsoluteDataOffset,
    int PayloadLength);

public sealed record MeshEntry(
    long PathId,
    string Name,
    long AbsoluteObjectOffset,
    uint ObjectSize);

public sealed record MaterialEntry(
    long PathId,
    string Name,
    long AbsoluteObjectOffset,
    uint ObjectSize);

/// <summary>Location of one hierarchy object; <c>Script</c> is the MonoScript path id for a MonoBehaviour.</summary>
internal readonly record struct SceneObjectEntry(int ClassId, long Offset, uint Size, int ScriptFileId, long Script);

public sealed record TextureEntry(
    long PathId,
    string Name,
    long AbsoluteObjectOffset,
    uint ObjectSize);

/// <summary>
/// Pure .NET 8, zero-dependency, read-only Unity <c>SerializedFile</c> v22 reader
/// (Unity 2020.3.11f1) for extracting <c>TextAsset</c> (classID 49) payloads such as
/// vanilla CSV tables and <c>.lng</c> localization files directly from a player's local
/// <c>resources.assets</c> without loading the full archive into memory.
/// </summary>
public sealed class UnityAssetsReader : IDisposable
{
    public const int MaterialClassId = 21;
    public const int Texture2DClassId = 28;
    public const int MeshClassId = 43;
    public const int TextAssetClassId = 49;
    private const int MonoBehaviourClassId = 114;

    private readonly FileStream _stream;
    private readonly string? _assetsDirectory;
    private readonly long _dataOffset;
    private readonly List<TextAssetEntry> _textAssets;
    private readonly Dictionary<string, TextAssetEntry> _textAssetsByName;
    private readonly List<MeshEntry> _meshes;
    private readonly Dictionary<string, MeshEntry> _meshesByName;
    private readonly List<MaterialEntry> _materials;
    private readonly Dictionary<string, MaterialEntry> _materialsByName;
    private readonly Dictionary<long, MaterialEntry> _materialsByPathId;
    private readonly List<TextureEntry> _textures;
    private readonly Dictionary<string, TextureEntry> _texturesByName;
    private readonly Dictionary<long, TextureEntry> _texturesByPathId;

    private readonly Dictionary<long, SceneObjectEntry> _sceneObjects;
    private Dictionary<long, MeshEntry>? _meshesByPathId;
    private UnityPrefabReader? _prefabs;

    /// <summary>Prefab hierarchies (GameObject, Transform, MeshFilter, MeshRenderer, MonoBehaviour) in this file.</summary>
    public UnityPrefabReader Prefabs => _prefabs ??= new UnityPrefabReader(this);
    internal IReadOnlyDictionary<long, SceneObjectEntry> SceneObjects => _sceneObjects;

    public string UnityVersion { get; }
    public int FormatVersion { get; }
    public int TypeCount { get; }
    public int ObjectCount { get; }
    public IReadOnlyList<TextAssetEntry> TextAssets => _textAssets;
    public IReadOnlyList<MeshEntry> Meshes => _meshes;
    public IReadOnlyList<MaterialEntry> Materials => _materials;
    public IReadOnlyList<TextureEntry> Textures => _textures;

    private UnityAssetsReader(
        FileStream stream,
        string? assetsDirectory,
        int formatVersion,
        string unityVersion,
        int typeCount,
        int objectCount,
        long dataOffset,
        List<TextAssetEntry> textAssets,
        List<MeshEntry> meshes,
        List<MaterialEntry> materials,
        List<TextureEntry> textures,
        Dictionary<long, SceneObjectEntry> sceneObjects)
    {
        _sceneObjects = sceneObjects;
        _stream = stream;
        _assetsDirectory = assetsDirectory;
        FormatVersion = formatVersion;
        UnityVersion = unityVersion;
        TypeCount = typeCount;
        ObjectCount = objectCount;
        _dataOffset = dataOffset;
        _textAssets = textAssets;
        _textAssetsByName = new Dictionary<string, TextAssetEntry>(textAssets.Count, StringComparer.Ordinal);
        foreach (var entry in textAssets)
        {
            _textAssetsByName.TryAdd(entry.Name, entry);
        }
        _meshes = meshes;
        _meshesByName = new Dictionary<string, MeshEntry>(meshes.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var m in meshes)
        {
            _meshesByName.TryAdd(m.Name, m);
        }
        _materials = materials;
        _materialsByName = new Dictionary<string, MaterialEntry>(StringComparer.OrdinalIgnoreCase);
        _materialsByPathId = new Dictionary<long, MaterialEntry>();
        foreach (var m in materials)
        {
            _materialsByName.TryAdd(m.Name, m);
            _materialsByPathId.TryAdd(m.PathId, m);
        }
        _textures = textures;
        _texturesByName = new Dictionary<string, TextureEntry>(StringComparer.OrdinalIgnoreCase);
        _texturesByPathId = new Dictionary<long, TextureEntry>();
        foreach (var t in textures)
        {
            _texturesByName.TryAdd(t.Name, t);
            _texturesByPathId.TryAdd(t.PathId, t);
        }
    }

    public bool TryGetMaterial(string name, out MaterialEntry entry) =>
        _materialsByName.TryGetValue(name, out entry!);

    public bool TryGetMaterialByPathId(long pathId, out MaterialEntry entry) =>
        _materialsByPathId.TryGetValue(pathId, out entry!);

    public bool TryGetTexture(string name, out TextureEntry entry) =>
        _texturesByName.TryGetValue(name, out entry!);

    public bool TryGetTextureByPathId(long pathId, out TextureEntry entry) =>
        _texturesByPathId.TryGetValue(pathId, out entry!);

    public UnityMaterialData ReadMaterial(MaterialEntry entry) =>
        UnityMaterialReader.ParseMaterial(ReadObjectBytes(entry.Name, entry.AbsoluteObjectOffset, entry.ObjectSize));

    public UnityTextureData ReadTexture(TextureEntry entry) =>
        UnityTextureDecoder.Decode(ReadObjectBytes(entry.Name, entry.AbsoluteObjectOffset, entry.ObjectSize), _assetsDirectory);

    public UnityTextureMip ReadTextureMip(TextureEntry entry, int maxDimension = 0) =>
        UnityTextureDecoder.ReadMip(ReadObjectBytes(entry.Name, entry.AbsoluteObjectOffset, entry.ObjectSize), _assetsDirectory, maxDimension);

    public UnityTextureMip? TryReadTextureMip(string name, int maxDimension = 0) =>
        _texturesByName.TryGetValue(name, out var entry) ? ReadTextureMip(entry, maxDimension) : null;

    /// <summary>Vanilla province boundary polygons and map settings from the CampaignBordersManager/CampaignMap objects.</summary>
    public CampaignMapGeometry? TryReadCampaignMapGeometry() => UnityCampaignMapReader.TryRead(this);

    public UnityMaterialData? TryReadMaterial(string name) =>
        _materialsByName.TryGetValue(name, out var entry) ? ReadMaterial(entry) : null;

    public UnityTextureData? TryReadTexture(string name) =>
        _texturesByName.TryGetValue(name, out var entry) ? ReadTexture(entry) : null;

    public bool TryGetMeshByPathId(long pathId, out MeshEntry entry)
    {
        if (_meshesByPathId is null)
        {
            _meshesByPathId = new Dictionary<long, MeshEntry>(_meshes.Count);
            foreach (var m in _meshes) _meshesByPathId.TryAdd(m.PathId, m);
        }
        return _meshesByPathId.TryGetValue(pathId, out entry!);
    }

    internal byte[] ReadSceneObject(SceneObjectEntry entry) =>
        ReadObjectBytes($"class {entry.ClassId}", entry.Offset, entry.Size);

    private byte[] ReadObjectBytes(string label, long offset, uint size)
    {
        if (size > 64 * 1024 * 1024) throw new InvalidDataException($"Object '{label}' is too large ({size} bytes).");
        _stream.Seek(offset, SeekOrigin.Begin);
        byte[] buf = new byte[size];
        int read = 0;
        while (read < buf.Length)
        {
            int n = _stream.Read(buf, read, buf.Length - read);
            if (n <= 0) throw new EndOfStreamException($"Unexpected EOF reading '{label}'.");
            read += n;
        }
        return buf;
    }

    public static UnityAssetsReader Open(string assetsFilePath)
    {
        var fs = new FileStream(assetsFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try
        {
            return Parse(fs, Path.GetDirectoryName(assetsFilePath));
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    public bool TryGetTextAsset(string name, out TextAssetEntry entry) =>
        _textAssetsByName.TryGetValue(name, out entry!);

    public DeckComponentCatalog IndexDeckComponents() => new(Meshes, ReadMesh);

    public bool TryGetMesh(string name, out MeshEntry entry) =>
        _meshesByName.TryGetValue(name, out entry!);

    public IReadOnlyList<MeshEntry> FindMeshes(string substring, int maxResults = 25)
    {
        var list = new List<MeshEntry>();
        foreach (var m in _meshes)
        {
            if (m.Name.Contains(substring, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(m);
                if (list.Count >= maxResults) break;
            }
        }
        return list;
    }

    public UnityMeshData ReadMesh(MeshEntry entry) =>
        UnityMeshReader.ParseMeshObject(ReadObjectBytes(entry.Name, entry.AbsoluteObjectOffset, entry.ObjectSize), _assetsDirectory);

    public byte[] ReadTextAssetBytes(TextAssetEntry entry)
    {
        _stream.Seek(entry.AbsoluteDataOffset, SeekOrigin.Begin);
        byte[] buf = new byte[entry.PayloadLength];
        int read = 0;
        while (read < buf.Length)
        {
            int n = _stream.Read(buf, read, buf.Length - read);
            if (n <= 0)
            {
                throw new EndOfStreamException($"Unexpected EOF reading TextAsset '{entry.Name}'.");
            }
            read += n;
        }
        return buf;
    }

    public byte[]? TryReadTextAssetBytes(string name) =>
        _textAssetsByName.TryGetValue(name, out var entry) ? ReadTextAssetBytes(entry) : null;

    public void Dispose() => _stream.Dispose();

    private static UnityAssetsReader Parse(FileStream fs, string? assetsDirectory)
    {
        Span<byte> hdr = stackalloc byte[48];
        if (fs.Read(hdr) < 48)
        {
            throw new InvalidDataException("File is too small to be a Unity SerializedFile.");
        }

        int version = checked((int)BinaryPrimitives.ReadUInt32BigEndian(hdr.Slice(8, 4)));
        if (version < 22)
        {
            throw new NotSupportedException($"Only Unity SerializedFile format >= 22 is supported (got {version}).");
        }

        bool isBigEndian = hdr[16] != 0;
        if (isBigEndian)
        {
            throw new NotSupportedException("Big-endian Unity SerializedFiles are not supported.");
        }

        long dataOffset = BinaryPrimitives.ReadInt64BigEndian(hdr.Slice(32, 8));

        using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);
        string unityVersion = ReadNullTerminatedAscii(br);
        _ = br.ReadInt32(); // targetPlatform
        byte enableTypeTree = br.ReadByte();
        if (enableTypeTree != 0)
        {
            throw new NotSupportedException("SerializedFile with embedded type tree is not supported by this lightweight reader.");
        }

        int typeCount = br.ReadInt32();
        // Each type takes at least 23 bytes.
        if (typeCount < 0 || typeCount > (fs.Length - fs.Position) / 23) throw new InvalidDataException($"Invalid type count {typeCount}.");
        int[] typeClassIds = new int[typeCount];
        var typeScriptIndexes = new short[typeCount];
        for (int i = 0; i < typeCount; i++)
        {
            int classId = br.ReadInt32();
            typeClassIds[i] = classId;
            _ = br.ReadByte();  // isStrippedType
            typeScriptIndexes[i] = br.ReadInt16();
            if (classId == MonoBehaviourClassId)
            {
                fs.Seek(16, SeekOrigin.Current); // scriptId
            }
            fs.Seek(16, SeekOrigin.Current); // oldTypeHash
        }

        int objectCount = br.ReadInt32();
        if (objectCount < 0 || objectCount > (fs.Length - fs.Position) / 24) throw new InvalidDataException($"Invalid object count {objectCount}.");
        var textAssetOffsets = new List<(long PathId, long ByteStart, uint ByteSize)>();
        var meshOffsets = new List<(long PathId, long ByteStart, uint ByteSize)>();
        var materialOffsets = new List<(long PathId, long ByteStart, uint ByteSize)>();
        var textureOffsets = new List<(long PathId, long ByteStart, uint ByteSize)>();
        var sceneObjects = new Dictionary<long, SceneObjectEntry>();
        for (int i = 0; i < objectCount; i++)
        {
            Align4(fs);
            long pathId = br.ReadInt64();
            long byteStart = br.ReadInt64();
            uint byteSize = br.ReadUInt32();
            int typeIndex = br.ReadInt32();
            if ((uint)typeIndex < (uint)typeClassIds.Length)
            {
                int cid = typeClassIds[typeIndex];
                if (cid is UnityPrefabReader.GameObjectClassId or UnityPrefabReader.TransformClassId
                    or UnityPrefabReader.MeshRendererClassId or UnityPrefabReader.MeshFilterClassId or MonoBehaviourClassId)
                {
                    long at = dataOffset + byteStart;
                    if (at >= 0 && at + byteSize <= fs.Length)
                        sceneObjects[pathId] = new SceneObjectEntry(cid, at, byteSize, 0, typeScriptIndexes[typeIndex]);
                }
                else if (cid == TextAssetClassId)
                {
                    textAssetOffsets.Add((pathId, byteStart, byteSize));
                }
                else if (cid == MeshClassId)
                {
                    meshOffsets.Add((pathId, byteStart, byteSize));
                }
                else if (cid == MaterialClassId)
                {
                    materialOffsets.Add((pathId, byteStart, byteSize));
                }
                else if (cid == Texture2DClassId)
                {
                    textureOffsets.Add((pathId, byteStart, byteSize));
                }
            }
        }

        // m_ScriptTypes: one (fileID, pathID) MonoScript reference per MonoBehaviour type.
        var scripts = new List<(int File, long Path)>();
        if (sceneObjects.Count > 0)
        {
            int scriptCount = br.ReadInt32();
            for (int i = 0; i < scriptCount; i++)
            {
                int file = br.ReadInt32();
                Align4(fs);
                scripts.Add((file, br.ReadInt64()));
            }
            foreach (long id in new List<long>(sceneObjects.Keys))
            {
                var e = sceneObjects[id];
                if (e.ClassId != MonoBehaviourClassId) continue;
                int index = (int)e.Script;
                sceneObjects[id] = index >= 0 && index < scripts.Count
                    ? e with { ScriptFileId = scripts[index].File, Script = scripts[index].Path }
                    : e with { Script = 0 };
            }
        }

        var textAssets = new List<TextAssetEntry>(textAssetOffsets.Count);
        foreach (var (pathId, byteStart, byteSize) in textAssetOffsets)
        {
            long objStart = dataOffset + byteStart;
            if (objStart < 0 || objStart + byteSize > fs.Length) continue;
            fs.Seek(objStart, SeekOrigin.Begin);
            int nameLen = br.ReadInt32();
            if (nameLen < 0 || nameLen > 4096) continue;
            byte[] nameBytes = br.ReadBytes(nameLen);
            string name = Encoding.UTF8.GetString(nameBytes);
            Align4(fs);
            int scriptLen = br.ReadInt32();
            if (scriptLen < 0 || fs.Position + scriptLen > objStart + byteSize) continue;
            textAssets.Add(new TextAssetEntry(pathId, name, fs.Position, scriptLen));
        }

        var meshes = new List<MeshEntry>(meshOffsets.Count);
        foreach (var (pathId, byteStart, byteSize) in meshOffsets)
        {
            long objStart = dataOffset + byteStart;
            if (objStart < 0 || objStart + byteSize > fs.Length) continue;
            fs.Seek(objStart, SeekOrigin.Begin);
            int nameLen = br.ReadInt32();
            if (nameLen < 0 || nameLen > 512) continue;
            string name = Encoding.UTF8.GetString(br.ReadBytes(nameLen));
            meshes.Add(new MeshEntry(pathId, name, objStart, byteSize));
        }

        var materials = new List<MaterialEntry>(materialOffsets.Count);
        foreach (var (pathId, byteStart, byteSize) in materialOffsets)
        {
            long objStart = dataOffset + byteStart;
            if (objStart < 0 || objStart + byteSize > fs.Length) continue;
            fs.Seek(objStart, SeekOrigin.Begin);
            int nameLen = br.ReadInt32();
            if (nameLen < 0 || nameLen > 512 || objStart + 4 + nameLen > objStart + byteSize) continue;
            string name = Encoding.UTF8.GetString(br.ReadBytes(nameLen));
            materials.Add(new MaterialEntry(pathId, name, objStart, byteSize));
        }

        var textures = new List<TextureEntry>(textureOffsets.Count);
        foreach (var (pathId, byteStart, byteSize) in textureOffsets)
        {
            long objStart = dataOffset + byteStart;
            if (objStart < 0 || objStart + byteSize > fs.Length) continue;
            fs.Seek(objStart, SeekOrigin.Begin);
            int nameLen = br.ReadInt32();
            if (nameLen < 0 || nameLen > 512 || objStart + 4 + nameLen > objStart + byteSize) continue;
            string name = Encoding.UTF8.GetString(br.ReadBytes(nameLen));
            textures.Add(new TextureEntry(pathId, name, objStart, byteSize));
        }

        return new UnityAssetsReader(fs, assetsDirectory, version, unityVersion, typeCount, objectCount, dataOffset, textAssets, meshes, materials, textures, sceneObjects);
    }

    private static string ReadNullTerminatedAscii(BinaryReader br)
    {
        var sb = new StringBuilder();
        while (true)
        {
            byte b = br.ReadByte();
            if (b == 0) break;
            sb.Append((char)b);
            if (sb.Length > 256) throw new InvalidDataException("Unterminated unityVersion string.");
        }
        return sb.ToString();
    }

    private static void Align4(Stream s)
    {
        long rem = s.Position & 3;
        if (rem != 0)
        {
            s.Seek(4 - rem, SeekOrigin.Current);
        }
    }
}
