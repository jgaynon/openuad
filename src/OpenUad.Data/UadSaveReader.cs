using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OpenUad.Data;

public sealed record MsgPackExt(sbyte TypeCode, byte[] Data);

public sealed record MsgPackMap(IReadOnlyList<KeyValuePair<object?, object?>> Entries);

public sealed record CampaignSaveSummary(
    string Compression,
    int ArrayLength,
    int? CampaignVersion,
    int? DesiredState,
    int? StartYear,
    string? FriendlyName,
    int? CurrentTurn,
    bool? CreateOwnFleet,
    bool? CampaignCompleted,
    int? Difficulty,
    long? LastSaveTicks,
    IReadOnlyList<object?> RawArray);

/// <summary>
/// Pure .NET 8 read-only decoder for UAD campaign saves (<c>save_*.bin</c>):
/// supports MessagePack-CSharp <c>Lz4Block</c> (ext 99), <c>Lz4BlockArray</c> (ext 98),
/// and uncompressed MessagePack arrays with zero external dependencies.
/// </summary>
public static class UadSaveReader
{
    public const sbyte ExtLz4BlockArray = 98;
    public const sbyte ExtLz4Block = 99;
    private const int MaxLz4OutputBytes = 256 * 1024 * 1024;
    private const int MaxMsgPackValues = 25_000_000;

    public static CampaignSaveSummary ReadFile(string path) => ReadBytes(File.ReadAllBytes(path));

    public static CampaignSaveSummary ReadBytes(byte[] rawBytes)
    {
        if (rawBytes.Length == 0)
        {
            throw new InvalidDataException("Save file is empty.");
        }

        var (compression, root) = DecodeEnvelope(rawBytes);
        if (root is not List<object?> arr)
        {
            throw new InvalidDataException($"Expected top-level MessagePack array, got {root?.GetType().Name ?? "null"}.");
        }

        int? GetInt(int idx)
        {
            if (idx >= arr.Count || arr[idx] is null) return null;
            return arr[idx] switch
            {
                int i => i,
                long l => checked((int)l),
                ulong u => checked((int)u),
                _ => null,
            };
        }

        long? GetLong(int idx)
        {
            if (idx >= arr.Count || arr[idx] is null) return null;
            return arr[idx] switch
            {
                int i => i,
                long l => l,
                ulong u => checked((long)u),
                _ => null,
            };
        }

        bool? GetBool(int idx) => idx < arr.Count && arr[idx] is bool b ? b : null;
        string? GetStr(int idx) => idx < arr.Count && arr[idx] is string s ? s : null;

        int? currentTurn = null;
        if (arr.Count > 5 && arr[5] is List<object?> gd && gd.Count == 1)
        {
            currentTurn = gd[0] switch
            {
                int i => i,
                long l => checked((int)l),
                ulong u => checked((int)u),
                _ => null,
            };
        }

        return new CampaignSaveSummary(
            Compression: compression,
            ArrayLength: arr.Count,
            CampaignVersion: GetInt(1),
            DesiredState: GetInt(2),
            StartYear: GetInt(3),
            FriendlyName: GetStr(4),
            CurrentTurn: currentTurn,
            CreateOwnFleet: GetBool(25),
            CampaignCompleted: GetBool(26),
            Difficulty: GetInt(27),
            LastSaveTicks: GetLong(29),
            RawArray: arr);
    }

    public static (string Compression, object? Value) DecodeEnvelope(byte[] rawBytes)
    {
        var reader = new MsgPackReader(rawBytes);
        object? first = reader.Read();
        if (first is MsgPackExt ext)
        {
            if (ext.TypeCode == ExtLz4Block)
            {
                var innerReader = new MsgPackReader(ext.Data);
                int rawLen = Convert.ToInt32(innerReader.Read());
                if (rawLen < 0 || rawLen > MaxLz4OutputBytes)
                {
                    throw new InvalidDataException($"Invalid LZ4 output length {rawLen}.");
                }
                byte[] compressed = ext.Data[innerReader.Position..];
                byte[] uncompressed = DecompressLz4Block(compressed, rawLen);
                return ("lz4-block", new MsgPackReader(uncompressed).Read());
            }

            if (ext.TypeCode == ExtLz4BlockArray)
            {
                var innerReader = new MsgPackReader(ext.Data);
                if (innerReader.Read() is not List<object?> lengths)
                {
                    throw new InvalidDataException("Lz4BlockArray ext missing length array.");
                }
                using var ms = new MemoryStream();
                foreach (object? lenObj in lengths)
                {
                    int rawLen = Convert.ToInt32(lenObj);
                    if (rawLen < 0 || ms.Length + rawLen > MaxLz4OutputBytes)
                    {
                        throw new InvalidDataException("Lz4BlockArray exceeds safety cap.");
                    }
                    if (innerReader.Read() is not byte[] chunk)
                    {
                        throw new InvalidDataException("Lz4BlockArray missing binary chunk.");
                    }
                    byte[] block = DecompressLz4Block(chunk, rawLen);
                    ms.Write(block, 0, block.Length);
                }
                return ("lz4-block-array", new MsgPackReader(ms.ToArray()).Read());
            }
        }

        return ("none", first);
    }

    public static byte[] DecompressLz4Block(ReadOnlySpan<byte> src, int expectedOutputLength)
    {
        byte[] dst = new byte[expectedOutputLength];
        int s = 0;
        int d = 0;

        while (s < src.Length)
        {
            byte token = src[s++];
            int literalLen = token >> 4;
            if (literalLen == 15)
            {
                byte add;
                do
                {
                    if (s >= src.Length) throw new InvalidDataException("Truncated LZ4 literal length.");
                    add = src[s++];
                    literalLen += add;
                } while (add == 255);
            }

            if (s + literalLen > src.Length || d + literalLen > expectedOutputLength)
            {
                throw new InvalidDataException("LZ4 literal copy out of bounds.");
            }
            src.Slice(s, literalLen).CopyTo(dst.AsSpan(d, literalLen));
            s += literalLen;
            d += literalLen;

            if (s >= src.Length)
            {
                break;
            }

            if (s + 2 > src.Length) throw new InvalidDataException("Truncated LZ4 match offset.");
            int offset = src[s] | (src[s + 1] << 8);
            s += 2;
            if (offset <= 0 || offset > d)
            {
                throw new InvalidDataException($"Invalid LZ4 match offset {offset} at output {d}.");
            }

            int matchLen = (token & 0x0F) + 4;
            if ((token & 0x0F) == 15)
            {
                byte add;
                do
                {
                    if (s >= src.Length) throw new InvalidDataException("Truncated LZ4 match length.");
                    add = src[s++];
                    matchLen += add;
                } while (add == 255);
            }

            if (d + matchLen > expectedOutputLength)
            {
                throw new InvalidDataException("LZ4 match copy exceeds expected output length.");
            }
            int matchPos = d - offset;
            for (int i = 0; i < matchLen; i++)
            {
                dst[d++] = dst[matchPos + i];
            }
        }

        if (d != expectedOutputLength)
        {
            throw new InvalidDataException($"LZ4 output length mismatch: got {d}, expected {expectedOutputLength}.");
        }
        return dst;
    }

    private sealed class MsgPackReader
    {
        private readonly byte[] _data;
        private int _pos;
        private int _values;

        public int Position => _pos;

        public MsgPackReader(byte[] data) => _data = data;

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || _pos + count > _data.Length)
            {
                throw new InvalidDataException($"Unexpected end of MessagePack at offset {_pos}.");
            }
            var slice = _data.AsSpan(_pos, count);
            _pos += count;
            return slice;
        }

        public object? Read(int depth = 0)
        {
            if (depth > 128) throw new InvalidDataException("MessagePack nesting depth exceeded.");
            if (++_values > MaxMsgPackValues) throw new InvalidDataException("MessagePack value cap exceeded.");
            if (_pos >= _data.Length) throw new InvalidDataException("Unexpected end of MessagePack.");

            byte b = _data[_pos++];
            if (b <= 0x7F) return (int)b;
            if (b >= 0xE0) return (int)(sbyte)b;
            if (b >= 0xA0 && b <= 0xBF) return Encoding.UTF8.GetString(Take(b & 0x1F));
            if (b >= 0x90 && b <= 0x9F) return ReadArray(b & 0x0F, depth);
            if (b >= 0x80 && b <= 0x8F) return ReadMap(b & 0x0F, depth);

            return b switch
            {
                0xC0 => null,
                0xC2 => false,
                0xC3 => true,
                0xC4 => Take(Take(1)[0]).ToArray(),
                0xC5 => Take(BinaryPrimitives.ReadUInt16BigEndian(Take(2))).ToArray(),
                0xC6 => Take(checked((int)BinaryPrimitives.ReadUInt32BigEndian(Take(4)))).ToArray(),
                0xC7 => ReadExt(Take(1)[0]),
                0xC8 => ReadExt(BinaryPrimitives.ReadUInt16BigEndian(Take(2))),
                0xC9 => ReadExt(checked((int)BinaryPrimitives.ReadUInt32BigEndian(Take(4)))),
                0xCA => BinaryPrimitives.ReadSingleBigEndian(Take(4)),
                0xCB => BinaryPrimitives.ReadDoubleBigEndian(Take(8)),
                0xCC => (int)Take(1)[0],
                0xCD => (int)BinaryPrimitives.ReadUInt16BigEndian(Take(2)),
                0xCE => (long)BinaryPrimitives.ReadUInt32BigEndian(Take(4)),
                0xCF => BinaryPrimitives.ReadUInt64BigEndian(Take(8)),
                0xD0 => (int)(sbyte)Take(1)[0],
                0xD1 => (int)BinaryPrimitives.ReadInt16BigEndian(Take(2)),
                0xD2 => BinaryPrimitives.ReadInt32BigEndian(Take(4)),
                0xD3 => BinaryPrimitives.ReadInt64BigEndian(Take(8)),
                0xD4 => ReadExt(1),
                0xD5 => ReadExt(2),
                0xD6 => ReadExt(4),
                0xD7 => ReadExt(8),
                0xD8 => ReadExt(16),
                0xD9 => Encoding.UTF8.GetString(Take(Take(1)[0])),
                0xDA => Encoding.UTF8.GetString(Take(BinaryPrimitives.ReadUInt16BigEndian(Take(2)))),
                0xDB => Encoding.UTF8.GetString(Take(checked((int)BinaryPrimitives.ReadUInt32BigEndian(Take(4))))),
                0xDC => ReadArray(BinaryPrimitives.ReadUInt16BigEndian(Take(2)), depth),
                0xDD => ReadArray(checked((int)BinaryPrimitives.ReadUInt32BigEndian(Take(4))), depth),
                0xDE => ReadMap(BinaryPrimitives.ReadUInt16BigEndian(Take(2)), depth),
                0xDF => ReadMap(checked((int)BinaryPrimitives.ReadUInt32BigEndian(Take(4))), depth),
                _ => throw new InvalidDataException($"Unsupported MessagePack byte 0x{b:X2} at offset {_pos - 1}."),
            };
        }

        private MsgPackExt ReadExt(int len)
        {
            sbyte typeCode = (sbyte)Take(1)[0];
            byte[] payload = Take(len).ToArray();
            return new MsgPackExt(typeCode, payload);
        }

        private List<object?> ReadArray(int count, int depth)
        {
            var list = new List<object?>(Math.Min(count, 4096));
            for (int i = 0; i < count; i++)
            {
                list.Add(Read(depth + 1));
            }
            return list;
        }

        private MsgPackMap ReadMap(int count, int depth)
        {
            var entries = new List<KeyValuePair<object?, object?>>(Math.Min(count, 4096));
            for (int i = 0; i < count; i++)
            {
                object? k = Read(depth + 1);
                object? v = Read(depth + 1);
                entries.Add(new KeyValuePair<object?, object?>(k, v));
            }
            return new MsgPackMap(entries);
        }
    }
}
