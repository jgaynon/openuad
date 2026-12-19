using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OpenUad.Assets;

/// <summary>One submesh as an index range; entry N is drawn with the renderer's material N.</summary>
public readonly record struct UnitySubMesh(int IndexStart, int IndexCount);

public sealed record UnityMeshData(
    string Name,
    Vec3[] Vertices,
    Vec3[] Normals,
    int[] Indices,
    Vec2[]? Uvs = null,
    IReadOnlyList<UnitySubMesh>? SubMeshes = null)
{
    /// <summary>
    /// Convert vertices, normals and UVs into Godot 4 right-handed space. Triangle order is kept: both engines treat
    /// clockwise faces as front faces, and mirroring X together with the handedness leaves the on-screen order unchanged.
    /// </summary>
    public UnityMeshData ToGodotSpace()
    {
        var verts = new Vec3[Vertices.Length];
        for (int i = 0; i < Vertices.Length; i++)
        {
            verts[i] = UnityToGodot.ConvertPosition(Vertices[i]);
        }

        var norms = new Vec3[Normals.Length];
        for (int i = 0; i < Normals.Length; i++)
        {
            norms[i] = UnityToGodot.ConvertNormal(Normals[i]);
        }

        Vec2[]? uvs = null;
        if (Uvs is not null && Uvs.Length == Vertices.Length)
        {
            uvs = new Vec2[Uvs.Length];
            for (int i = 0; i < Uvs.Length; i++)
            {
                // Unity UV origin is bottom-left; Godot samples images top-left.
                uvs[i] = new Vec2(Uvs[i].X, 1f - Uvs[i].Y);
            }
        }

        return new UnityMeshData(Name, verts, norms, Indices, uvs, SubMeshes);
    }
}

/// <summary>
/// Pure .NET 8, zero-dependency parser for Unity 2020.3.11f1 <c>Mesh</c> (classID 43) binary objects.
/// Supports embedded vertex buffers and external <c>.resS</c> stream data, extracting positions,
/// normals, and triangle indices ready for Godot <c>ArrayMesh</c> construction.
/// </summary>
public static class UnityMeshReader
{
    /// <exception cref="InvalidDataException">The mesh is damaged.</exception>
    public static UnityMeshData ParseMeshObject(byte[] buf, string? assetsDirectory = null)
    {
        try
        {
            return Parse(buf, assetsDirectory);
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("The mesh data is damaged.", ex);
        }
    }

    private static UnityMeshData Parse(byte[] buf, string? assetsDirectory)
    {
        int pos = 0;

        void Align4()
        {
            int rem = pos & 3;
            if (rem != 0) pos += 4 - rem;
        }

        int ReadI32()
        {
            int v = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(pos, 4));
            pos += 4;
            return v;
        }

        uint ReadU32()
        {
            uint v = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos, 4));
            pos += 4;
            return v;
        }

        string ReadString()
        {
            int len = ReadI32();
            if (len < 0 || pos + len > buf.Length) throw new InvalidDataException("Invalid mesh string length.");
            string s = Encoding.UTF8.GetString(buf, pos, len);
            pos += len;
            Align4();
            return s;
        }

        string name = ReadString();

        // SubMeshes: firstByte, indexCount, topology, baseVertex, firstVertex, vertexCount, localAABB (48 bytes)
        int subCount = ReadI32();
        if (subCount < 0 || pos + (long)subCount * 48 > buf.Length) throw new InvalidDataException($"Invalid submesh count in '{name}'.");
        var rawSubs = new (uint FirstByte, int IndexCount, int Topology, int BaseVertex)[subCount];
        for (int i = 0; i < subCount; i++)
        {
            int start = pos;
            rawSubs[i] = (ReadU32(), ReadI32(), ReadI32(), ReadI32());
            pos = start + 48;
        }

        // BlendShapeData: vertices(40B), shapes(12B), channels(str+hash+i+i), fullWeights(4B)
        int bsVerts = ReadI32();
        pos += bsVerts * 40;
        int bsShapes = ReadI32();
        pos += bsShapes * 12;
        int bsChannels = ReadI32();
        for (int i = 0; i < bsChannels; i++)
        {
            _ = ReadString();
            pos += 12; // nameHash + frameIndex + frameCount
        }
        int bsWeights = ReadI32();
        pos += bsWeights * 4;

        // BindPose (64B each), BoneNameHashes (4B each), RootBoneNameHash (4B)
        int bindPoseCount = ReadI32();
        pos += bindPoseCount * 64;
        int boneHashCount = ReadI32();
        pos += boneHashCount * 4;
        _ = ReadU32();

        // BonesAABB (24B each), VariableBoneCountWeights (4B each)
        int bonesAabbCount = ReadI32();
        pos += bonesAabbCount * 24;
        int varBoneWeightsCount = ReadI32();
        pos += varBoneWeightsCount * 4;

        // m_MeshCompression, m_IsReadable, m_KeepVertices, m_KeepIndices
        byte meshCompression = buf[pos++];
        pos += 3; // isReadable, keepVertices, keepIndices (4 bytes total, already aligned)
        // m_IndexFormat (0 = UInt16, 1 = UInt32) + m_IndexBuffer
        int indexFormat = ReadI32();
        int indexByteLen = ReadI32();
        var indexSlice = buf.AsSpan(pos, indexByteLen);
        pos += indexByteLen;
        Align4();

        int[] indices;
        if (indexFormat == 0)
        {
            indices = new int[indexByteLen / 2];
            for (int i = 0; i < indices.Length; i++)
            {
                indices[i] = BinaryPrimitives.ReadUInt16LittleEndian(indexSlice.Slice(i * 2, 2));
            }
        }
        else
        {
            indices = new int[indexByteLen / 4];
            for (int i = 0; i < indices.Length; i++)
            {
                indices[i] = BinaryPrimitives.ReadInt32LittleEndian(indexSlice.Slice(i * 4, 4));
            }
        }

        // Bake baseVertex so every index addresses the shared vertex array directly.
        int indexSize = indexFormat == 0 ? 2 : 4;
        var subMeshes = new UnitySubMesh[subCount];
        for (int i = 0; i < subCount; i++)
        {
            var (firstByte, count, topology, baseVertex) = rawSubs[i];
            long start = firstByte / indexSize;
            // Only triangle lists are drawable here; keep an empty entry so material slots still line up.
            if (topology != 0 || count < 0 || start + count > indices.Length) continue;
            subMeshes[i] = new UnitySubMesh((int)start, count);
            if (baseVertex != 0)
            {
                for (long k = start; k < start + count; k++) indices[k] = checked(indices[k] + baseVertex);
            }
        }

        // VertexData: m_VertexCount (u32), m_Channels (vec of 4 bytes), m_DataSize (bytes)
        int vertexCount = checked((int)ReadU32());
        int channelCount = ReadI32();
        if (channelCount is < 0 or > 64) throw new InvalidDataException($"Mesh '{name}' declares {channelCount} vertex channels.");
        var channels = new (byte Stream, byte Offset, byte Format, byte Dimension)[channelCount];
        for (int i = 0; i < channelCount; i++)
        {
            channels[i] = (buf[pos], buf[pos + 1], buf[pos + 2], buf[pos + 3]);
            pos += 4;
        }

        int vdataLen = ReadI32();
        if (meshCompression != 0)
        {
            // Compressed meshes keep their vertices and triangles in bit-packed arrays after the (empty) vertex data.
            if (vdataLen < 0 || pos + (long)vdataLen > buf.Length) throw new InvalidDataException($"Invalid vertex data length in '{name}'.");
            pos += vdataLen;
            Align4();
            return ReadCompressed(buf, pos, name, rawSubs, indexFormat == 0 ? 2 : 4);
        }
        byte[] vdata;
        if (vdataLen > 0)
        {
            vdata = buf.AsSpan(pos, vdataLen).ToArray();
            pos += vdataLen;
            Align4();
        }
        else
        {
            // External StreamingInfo at end of Mesh (skip CompressedMesh + LocalAABB + UsageFlags + BakedConvex...)
            // Fall back to empty if not embedded and no external stream resolved
            vdata = TryReadExternalStream(buf.AsSpan(pos), assetsDirectory) ?? Array.Empty<byte>();
        }

        if (vertexCount == 0 || vdata.Length == 0 || channelCount == 0)
        {
            return new UnityMeshData(name, Array.Empty<Vec3>(), Array.Empty<Vec3>(), indices, null, subMeshes);
        }

        foreach (var sub in subMeshes)
        {
            foreach (int index in indices.AsSpan(sub.IndexStart, sub.IndexCount))
            {
                if ((uint)index >= (uint)vertexCount) throw new InvalidDataException($"Mesh '{name}' uses vertex {index} of {vertexCount}.");
            }
        }
        if (vertexCount > vdata.Length) throw new InvalidDataException($"Mesh '{name}' declares {vertexCount} vertices but has {vdata.Length} bytes.");

        // Compute stride per stream
        var streamStrides = new Dictionary<byte, int>();
        foreach (var ch in channels)
        {
            if (ch.Dimension == 0) continue;
            int elemSize = ch.Format switch
            {
                0 => 4, // Float32
                1 => 2, // Float16
                2 => 1, // UNorm8
                _ => 4,
            };
            int endOff = ch.Offset + ch.Dimension * elemSize;
            if (!streamStrides.TryGetValue(ch.Stream, out int cur) || endOff > cur)
            {
                streamStrides[ch.Stream] = endOff;
            }
        }

        // Compute starting byte offset of each stream in vdata (each stream is 16-byte aligned in Unity)
        var streamBase = new Dictionary<byte, int>();
        int cursor = 0;
        for (byte s = 0; s < 4; s++)
        {
            if (!streamStrides.TryGetValue(s, out int stride)) continue;
            streamBase[s] = cursor;
            cursor = checked(cursor + stride * vertexCount);
            int rem = cursor & 15;
            if (rem != 0) cursor += 16 - rem;
        }

        var vertices = new Vec3[vertexCount];
        var posCh = channels[0];
        if (posCh.Dimension >= 3 && posCh.Format == 0 && streamBase.TryGetValue(posCh.Stream, out int pBase))
        {
            int pStride = streamStrides[posCh.Stream];
            for (int v = 0; v < vertexCount; v++)
            {
                int o = pBase + v * pStride + posCh.Offset;
                if (o + 12 > vdata.Length) break;
                vertices[v] = new Vec3(
                    BinaryPrimitives.ReadSingleLittleEndian(vdata.AsSpan(o, 4)),
                    BinaryPrimitives.ReadSingleLittleEndian(vdata.AsSpan(o + 4, 4)),
                    BinaryPrimitives.ReadSingleLittleEndian(vdata.AsSpan(o + 8, 4)));
            }
        }

        Vec3[] normals = Array.Empty<Vec3>();
        if (channelCount > 1 && channels[1].Dimension >= 3 && channels[1].Format == 0 &&
            streamBase.TryGetValue(channels[1].Stream, out int nBase))
        {
            var normCh = channels[1];
            int nStride = streamStrides[normCh.Stream];
            normals = new Vec3[vertexCount];
            for (int v = 0; v < vertexCount; v++)
            {
                int o = nBase + v * nStride + normCh.Offset;
                if (o + 12 > vdata.Length) break;
                normals[v] = new Vec3(
                    BinaryPrimitives.ReadSingleLittleEndian(vdata.AsSpan(o, 4)),
                    BinaryPrimitives.ReadSingleLittleEndian(vdata.AsSpan(o + 4, 4)),
                    BinaryPrimitives.ReadSingleLittleEndian(vdata.AsSpan(o + 8, 4)));
            }
        }

        Vec2[]? uvs = null;
        if (channelCount > 4 && channels[4].Dimension >= 2 &&
            streamBase.TryGetValue(channels[4].Stream, out int uvBase))
        {
            var uvCh = channels[4];
            int uvStride = streamStrides[uvCh.Stream];
            int elemSize = uvCh.Format switch { 0 => 4, 1 => 2, 2 => 1, _ => 0 };
            if (elemSize > 0)
            {
                uvs = new Vec2[vertexCount];
                for (int v = 0; v < vertexCount; v++)
                {
                    int o = uvBase + v * uvStride + uvCh.Offset;
                    if (o + elemSize * 2 > vdata.Length) { uvs = null; break; }
                    float u = ReadChannelComponent(vdata, o, uvCh.Format);
                    float w = ReadChannelComponent(vdata, o + elemSize, uvCh.Format);
                    uvs[v] = new Vec2(u, w);
                }
            }
        }

        return new UnityMeshData(name, vertices, normals, indices, uvs, subMeshes);
    }

    private static float ReadChannelComponent(byte[] data, int offset, byte format) => format switch
    {
        0 => BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset, 4)),
        1 => (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2))),
        2 => data[offset] / 255f,
        _ => 0f,
    };

    /// <summary>
    /// Unity's compressed mesh: each array is quantized to a few bits per value between a start and a range.
    /// Normals keep X and Y and a separate sign bit for Z.
    /// </summary>
    private static UnityMeshData ReadCompressed(byte[] buf, int pos, string name,
        (uint FirstByte, int IndexCount, int Topology, int BaseVertex)[] rawSubs, int indexSize)
    {
        var reader = new PackedReader(buf, pos);
        var positions = reader.Floats();
        var uv = reader.Floats();
        var normalXy = reader.Floats();
        reader.Floats(); // tangents
        reader.Ints(); // bone weights
        var normalSigns = reader.Ints();
        reader.Ints(); // tangent signs
        reader.Floats(); // colours
        reader.Ints(); // bone indices
        var triangles = reader.Ints();
        uint uvInfo = reader.U32();

        if (positions.Count % 3 != 0) throw new InvalidDataException($"Mesh '{name}' has {positions.Count} packed position values.");
        int vertexCount = positions.Count / 3;
        var vertices = new Vec3[vertexCount];
        var p = positions.Unpack();
        for (int v = 0; v < vertexCount; v++) vertices[v] = new Vec3(p[3 * v], p[3 * v + 1], p[3 * v + 2]);

        var normals = Array.Empty<Vec3>();
        if (normalXy.Count == vertexCount * 2 && normalSigns.Count == vertexCount)
        {
            var xy = normalXy.Unpack();
            var signs = normalSigns.Unpack();
            normals = new Vec3[vertexCount];
            for (int v = 0; v < vertexCount; v++)
            {
                float x = xy[2 * v], y = xy[2 * v + 1], z = MathF.Sqrt(MathF.Max(0f, 1f - x * x - y * y));
                normals[v] = new Vec3(x, y, signs[v] == 0 ? -z : z);
            }
        }

        // The first texture channel comes first. A zero info word means the older layout of two floats per channel.
        Vec2[]? uvs = null;
        bool firstUvPresent = uvInfo == 0 ? uv.Count >= vertexCount * 2 : (uvInfo & 4) != 0;
        int firstUvDims = uvInfo == 0 ? 2 : (int)(uvInfo & 3) + 1;
        if (vertexCount > 0 && firstUvPresent && firstUvDims >= 2 && uv.Count >= vertexCount * firstUvDims)
        {
            var values = uv.Unpack(vertexCount * firstUvDims);
            uvs = new Vec2[vertexCount];
            for (int v = 0; v < vertexCount; v++) uvs[v] = new Vec2(values[firstUvDims * v], values[firstUvDims * v + 1]);
        }

        // Each triangle submesh is copied out and rebased on its own, so overlapping ranges cannot stack base vertices and
        // packed indices no submesh draws never reach the caller.
        int[] packed = triangles.Unpack();
        var indices = new List<int>(packed.Length);
        var subMeshes = new UnitySubMesh[rawSubs.Length];
        for (int i = 0; i < rawSubs.Length; i++)
        {
            var (firstByte, count, topology, baseVertex) = rawSubs[i];
            if (topology != 0) continue;
            long start = firstByte / indexSize;
            if (count < 0 || count % 3 != 0 || start + count > packed.Length)
                throw new InvalidDataException($"Mesh '{name}' submesh {i} spans indices {start}+{count} of {packed.Length}.");
            subMeshes[i] = new UnitySubMesh(indices.Count, count);
            for (long k = start; k < start + count; k++)
            {
                long index = (long)packed[k] + baseVertex;
                if (index < 0 || index >= vertexCount) throw new InvalidDataException($"Mesh '{name}' uses vertex {index} of {vertexCount}.");
                indices.Add((int)index);
            }
        }
        return new UnityMeshData(name, vertices, normals, indices.ToArray(), uvs, subMeshes);
    }

    /// <summary>Reads Unity <c>PackedBitVector</c>s: values stored least significant bit first, each <c>BitSize</c> bits wide.</summary>
    private sealed class PackedReader(byte[] buf, int pos)
    {
        private const int MaxItems = 16 * 1024 * 1024;

        public uint U32()
        {
            uint v = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos, 4));
            pos += 4;
            return v;
        }

        private (int Count, byte[] Data, int Bits) Vector(bool floats, out float start, out float range)
        {
            uint count = U32();
            start = range = 0f;
            if (floats)
            {
                range = BitConverter.UInt32BitsToSingle(U32());
                start = BitConverter.UInt32BitsToSingle(U32());
            }
            int length = (int)U32();
            if (count > MaxItems || length < 0 || pos + (long)length > buf.Length) throw new InvalidDataException("Invalid packed mesh array.");
            byte[] data = buf.AsSpan(pos, length).ToArray();
            pos = (pos + length + 3) & ~3;
            if (pos >= buf.Length) throw new InvalidDataException("Invalid packed mesh array.");
            int bits = buf[pos++];
            pos = (pos + 3) & ~3;
            if (bits > 32 || (long)count * bits > (long)length * 8) throw new InvalidDataException("Packed mesh array is shorter than declared.");
            return ((int)count, data, bits);
        }

        public PackedFloats Floats()
        {
            var (count, data, bits) = Vector(true, out float start, out float range);
            return new PackedFloats(count, data, bits, start, range);
        }

        public PackedInts Ints()
        {
            var (count, data, bits) = Vector(false, out _, out _);
            return new PackedInts(count, data, bits);
        }
    }

    private static uint Bits(byte[] data, long bitIndex, int bits)
    {
        ulong value = 0;
        for (int b = 0; b < bits; b++)
        {
            long at = bitIndex + b;
            value |= (ulong)((data[at >> 3] >> (int)(at & 7)) & 1) << b;
        }
        return (uint)value;
    }

    private readonly record struct PackedFloats(int Count, byte[] Data, int BitSize, float Start, float Range)
    {
        public float[] Unpack(int? count = null)
        {
            int n = count ?? Count;
            var values = new float[n];
            double scale = BitSize == 0 ? 0 : Range / (Math.Pow(2, BitSize) - 1);
            for (int i = 0; i < n; i++) values[i] = (float)(Start + Bits(Data, (long)i * BitSize, BitSize) * scale);
            return values;
        }
    }

    private readonly record struct PackedInts(int Count, byte[] Data, int BitSize)
    {
        public int[] Unpack()
        {
            var values = new int[Count];
            for (int i = 0; i < Count; i++) values[i] = (int)Bits(Data, (long)i * BitSize, BitSize);
            return values;
        }
    }

    private static byte[]? TryReadExternalStream(ReadOnlySpan<byte> tail, string? assetsDirectory)
    {
        if (string.IsNullOrEmpty(assetsDirectory) || tail.Length < 16) return null;
        // Scan tail for ".resS" path suffix preceded by uint32 length + uint32 size + uint64 offset
        byte[] marker = Encoding.ASCII.GetBytes(".resS");
        int idx = tail.IndexOf(marker);
        if (idx < 12) return null;
        // Walk back to start of path string (null/control boundary)
        int strEnd = idx + marker.Length;
        int strStart = idx;
        while (strStart > 0 && tail[strStart - 1] >= 0x20 && tail[strStart - 1] < 0x7F)
        {
            strStart--;
        }
        int strLen = strEnd - strStart;
        if (strStart < 16) return null;
        int encodedLen = BinaryPrimitives.ReadInt32LittleEndian(tail.Slice(strStart - 4, 4));
        if (encodedLen != strLen) return null;

        uint size = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(strStart - 8, 4));
        long offset = BinaryPrimitives.ReadInt64LittleEndian(tail.Slice(strStart - 16, 8));
        string relPath = Encoding.ASCII.GetString(tail.Slice(strStart, strLen));
        string fileName = Path.GetFileName(relPath);
        string fullPath = Path.Combine(assetsDirectory, fileName);
        if (!File.Exists(fullPath) || offset < 0 || size == 0 || size > 64 * 1024 * 1024) return null;

        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (offset + size > fs.Length) return null;
        fs.Seek(offset, SeekOrigin.Begin);
        byte[] data = new byte[size];
        int read = 0;
        while (read < data.Length)
        {
            int n = fs.Read(data, read, data.Length - read);
            if (n <= 0) break;
            read += n;
        }
        return data;
    }
}
