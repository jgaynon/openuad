using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OpenUad.Assets;

public readonly record struct Vec2(float X, float Y);
public readonly record struct UnityColor(float R, float G, float B, float A);

public sealed record UnityTextureRef(
    long TexturePathId,
    float ScaleX,
    float ScaleY,
    float OffsetX,
    float OffsetY);

public sealed record UnityMaterialData(
    string Name,
    long ShaderPathId,
    string ShaderKeywords,
    IReadOnlyDictionary<string, UnityTextureRef> TextureSlots,
    IReadOnlyDictionary<string, float> Floats,
    IReadOnlyDictionary<string, UnityColor> Colors)
{
    public UnityColor? GetColor(string key) => Colors.TryGetValue(key, out var c) ? c : null;
    public float GetFloat(string key, float fallback) => Floats.TryGetValue(key, out var f) ? f : fallback;
    public UnityTextureRef? GetTexture(string key) => TextureSlots.TryGetValue(key, out var t) ? t : null;
    public long MainTexturePathId => TextureSlots.TryGetValue("_MainTex", out var t) ? t.TexturePathId : 0;
}

public enum UnityTextureFormat
{
    Alpha8 = 1,
    Rgb24 = 3,
    Rgba32 = 4,
    Dxt1 = 10,
    Dxt5 = 12,
    Bc7 = 25,
}

public sealed record UnityTextureData(
    string Name,
    int Width,
    int Height,
    int TextureFormat,
    int MipCount,
    bool IsExternal,
    byte[] Rgba32Pixels)
{
    public bool IsSupportedFormat =>
        TextureFormat == (int)UnityTextureFormat.Alpha8 || TextureFormat == (int)UnityTextureFormat.Rgb24 ||
        TextureFormat == (int)UnityTextureFormat.Rgba32 || TextureFormat == (int)UnityTextureFormat.Dxt1 ||
        TextureFormat == (int)UnityTextureFormat.Dxt5;
}

/// <summary>One raw mip level of a Texture2D, still in its source format (for example BC7 for Godot to decompress).</summary>
public sealed record UnityTextureMip(
    string Name,
    int Width,
    int Height,
    int TextureFormat,
    int MipCount,
    int MipLevel,
    int MipWidth,
    int MipHeight,
    byte[] Data);

/// <summary>
/// Clean-room parsers for Unity 2020.3.11f1 <c>Material</c> (classID 21) and
/// <c>Texture2D</c> (classID 28) serialized objects. Texture pixels are returned as
/// top-down RGBA32, matching Godot <c>Image</c>; mesh UVs are flipped on export so
/// Unity's bottom-left UV origin samples identically.
/// </summary>
public static class UnityMaterialReader
{
    public static UnityMaterialData ParseMaterial(byte[] buf)
    {
        int pos = 0;
        string name = ReadAlignedString(buf, ref pos);
        if (pos + 12 > buf.Length) throw new InvalidDataException("Truncated Material shader reference.");
        _ = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(pos, 4)); pos += 4;
        long shaderPathId = BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(pos, 8)); pos += 8;
        string keywords = ReadAlignedString(buf, ref pos);
        _ = ReadI32(buf, ref pos); // m_LightmapFlags
        pos += 2; // m_EnableInstancingVariants, m_DoubleSidedGI
        Align4(ref pos);
        _ = ReadI32(buf, ref pos); // m_CustomRenderQueue

        int tagCount = ReadI32(buf, ref pos);
        for (int i = 0; i < tagCount; i++)
        {
            _ = ReadAlignedString(buf, ref pos);
            _ = ReadAlignedString(buf, ref pos);
        }

        int passCount = ReadI32(buf, ref pos);
        for (int i = 0; i < passCount; i++)
        {
            _ = ReadAlignedString(buf, ref pos);
        }

        var textures = new Dictionary<string, UnityTextureRef>(StringComparer.Ordinal);
        int texCount = ReadI32(buf, ref pos);
        for (int i = 0; i < texCount; i++)
        {
            string key = ReadAlignedString(buf, ref pos);
            _ = ReadI32(buf, ref pos); // fileID
            long pathId = BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(pos, 8)); pos += 8;
            float sx = ReadF32(buf, ref pos);
            float sy = ReadF32(buf, ref pos);
            float ox = ReadF32(buf, ref pos);
            float oy = ReadF32(buf, ref pos);
            textures[key] = new UnityTextureRef(pathId, sx, sy, ox, oy);
        }

        var floats = new Dictionary<string, float>(StringComparer.Ordinal);
        int floatCount = ReadI32(buf, ref pos);
        for (int i = 0; i < floatCount; i++)
        {
            string key = ReadAlignedString(buf, ref pos);
            floats[key] = ReadF32(buf, ref pos);
        }

        var colors = new Dictionary<string, UnityColor>(StringComparer.Ordinal);
        int colorCount = ReadI32(buf, ref pos);
        for (int i = 0; i < colorCount; i++)
        {
            string key = ReadAlignedString(buf, ref pos);
            float r = ReadF32(buf, ref pos);
            float g = ReadF32(buf, ref pos);
            float b = ReadF32(buf, ref pos);
            float a = ReadF32(buf, ref pos);
            colors[key] = new UnityColor(r, g, b, a);
        }

        return new UnityMaterialData(name, shaderPathId, keywords, textures, floats, colors);
    }

    public sealed record TextureHeader(
        string Name,
        int Width,
        int Height,
        int CompleteImageSize,
        int TextureFormat,
        int MipCount,
        long StreamOffset,
        uint StreamSize,
        string StreamPath,
        int DataStart);

    public static TextureHeader ParseTextureHeader(byte[] buf)
    {
        int pos = 0;
        string name = ReadAlignedString(buf, ref pos);
        _ = ReadI32(buf, ref pos); // m_ForcedFallbackFormat
        pos += 2; // m_DownscaleFallback, m_IsAlphaChannelOptional
        Align4(ref pos);
        if (pos + 24 > buf.Length) throw new InvalidDataException("Truncated Texture2D header.");
        int width = ReadI32(buf, ref pos);
        int height = ReadI32(buf, ref pos);
        int complete = ReadI32(buf, ref pos);
        _ = ReadI32(buf, ref pos); // m_MipsStripped
        int format = ReadI32(buf, ref pos);
        int mipCount = ReadI32(buf, ref pos);
        pos += 14 * 4; // remaining platform/settings fields before StreamingInfo
        if (pos + 12 > buf.Length) throw new InvalidDataException("Truncated Texture2D stream info.");
        long streamOffset = BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(pos, 8)); pos += 8;
        uint streamSize = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos, 4)); pos += 4;
        // UnityEngine stream path string is aligned.
        long p = pos;
        int rem = (int)(p & 3);
        if (rem != 0) pos += 4 - rem;
        string streamPath = ReadAlignedString(buf, ref pos);
        Align4(ref pos);
        return new TextureHeader(name, width, height, complete, format, mipCount,
            streamOffset, streamSize, streamPath, pos);
    }

    private static int ReadI32(byte[] buf, ref int pos)
    {
        int v = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(pos, 4));
        pos += 4;
        return v;
    }

    private static float ReadF32(byte[] buf, ref int pos)
    {
        float v = BinaryPrimitives.ReadSingleLittleEndian(buf.AsSpan(pos, 4));
        pos += 4;
        return v;
    }

    private static void Align4(ref int pos)
    {
        int rem = pos & 3;
        if (rem != 0) pos += 4 - rem;
    }

    internal static string ReadAlignedString(byte[] buf, ref int pos)
    {
        int len = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(pos, 4));
        pos += 4;
        if (len < 0 || pos + len > buf.Length || len > 65536)
            throw new InvalidDataException("Invalid aligned string length in Unity object.");
        string s = Encoding.UTF8.GetString(buf, pos, len);
        pos += len;
        Align4(ref pos);
        return s;
    }
}

public static class UnityTextureDecoder
{
    private const long MaxPixels = 8192L * 8192L, MaxStreamBytes = MaxPixels * 6; // RGBA with mipmaps

    public static UnityTextureData Decode(byte[] objectBuffer, string? assetsDirectory)
    {
        var header = UnityMaterialReader.ParseTextureHeader(objectBuffer);
        if (header.Width <= 0 || header.Height <= 0 ||
            header.Width > 16384 || header.Height > 16384 || (long)header.Width * header.Height > MaxPixels ||
            header.TextureFormat <= 0 || header.TextureFormat > 200)
        {
            throw new InvalidDataException($"Invalid Texture2D '{header.Name}' dimensions or format.");
        }

        byte[] source;
        bool external = false;
        if (!string.IsNullOrEmpty(header.StreamPath))
        {
            if (string.IsNullOrEmpty(assetsDirectory))
                throw new InvalidDataException($"Texture '{header.Name}' references external stream '{header.StreamPath}'.");
            string file = Path.Combine(assetsDirectory, Path.GetFileName(header.StreamPath));
            if (!File.Exists(file)) throw new FileNotFoundException($"Texture stream '{file}' not found.");
            external = true;
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long offset = header.StreamOffset;
            long size = header.StreamSize;
            if (offset < 0 || size <= 0 || size > MaxStreamBytes || offset > fs.Length - size)
                throw new InvalidDataException($"Texture '{header.Name}' stream range is outside '{file}'.");
            fs.Seek(offset, SeekOrigin.Begin);
            source = new byte[size];
            int read = 0;
            while (read < source.Length)
            {
                int n = fs.Read(source, read, source.Length - read);
                if (n <= 0) throw new EndOfStreamException($"Unexpected EOF reading texture '{header.Name}'.");
                read += n;
            }
        }
        else
        {
            int len = header.CompleteImageSize > 0
                ? header.CompleteImageSize
                : objectBuffer.Length - header.DataStart;
            if (len < 0 || len > objectBuffer.Length - header.DataStart)
                throw new InvalidDataException($"Texture '{header.Name}' embedded pixel data is truncated.");
            source = new byte[len];
            Buffer.BlockCopy(objectBuffer, header.DataStart, source, 0, len);
        }

        byte[] rgba = DecodePixels(source, header.Width, header.Height, header.TextureFormat);
        return new UnityTextureData(header.Name, header.Width, header.Height,
            header.TextureFormat, header.MipCount, external, rgba);
    }

    /// <summary>
    /// Reads only the requested mip level (the largest with both sides at most <paramref name="maxDimension"/>,
    /// or mip 0 when zero) without decoding; large streamed BC7 textures never need to be loaded whole.
    /// </summary>
    public static UnityTextureMip ReadMip(byte[] objectBuffer, string? assetsDirectory, int maxDimension = 0)
    {
        var header = UnityMaterialReader.ParseTextureHeader(objectBuffer);
        if (header.Width <= 0 || header.Height <= 0 || header.Width > 16384 || header.Height > 16384 ||
            header.MipCount < 1 || header.TextureFormat <= 0 || header.TextureFormat > 200)
        {
            throw new InvalidDataException($"Invalid Texture2D '{header.Name}' dimensions or mip count.");
        }

        int chosen = -1;
        for (int level = 0; level < header.MipCount; level++)
        {
            int w = MipDimension(header.Width, level), h = MipDimension(header.Height, level);
            if (maxDimension <= 0 || Math.Max(w, h) <= maxDimension)
            {
                chosen = level;
                break;
            }
        }
        if (chosen < 0) chosen = header.MipCount - 1;
        int mipWidth = MipDimension(header.Width, chosen), mipHeight = MipDimension(header.Height, chosen);
        long offset = 0;
        for (int level = 0; level < chosen; level++)
            offset = checked(offset + MipSize(MipDimension(header.Width, level), MipDimension(header.Height, level), header.TextureFormat));
        long size = MipSize(mipWidth, mipHeight, header.TextureFormat);

        byte[] data = new byte[size];
        if (!string.IsNullOrEmpty(header.StreamPath))
        {
            if (string.IsNullOrEmpty(assetsDirectory))
                throw new InvalidDataException($"Texture '{header.Name}' references external stream '{header.StreamPath}'.");
            string file = Path.Combine(assetsDirectory, Path.GetFileName(header.StreamPath));
            if (!File.Exists(file)) throw new FileNotFoundException($"Texture stream '{file}' not found.");
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (header.StreamOffset < 0 || header.StreamSize <= 0 || header.StreamOffset > fs.Length - header.StreamSize ||
                offset + size > header.StreamSize)
                throw new InvalidDataException($"Texture '{header.Name}' mip stream range is outside '{file}'.");
            fs.Seek(header.StreamOffset + offset, SeekOrigin.Begin);
            int read = 0;
            while (read < data.Length)
            {
                int n = fs.Read(data, read, data.Length - read);
                if (n <= 0) throw new EndOfStreamException($"Unexpected EOF reading texture '{header.Name}'.");
                read += n;
            }
        }
        else
        {
            long start = header.DataStart + offset;
            if (start < 0 || start + size > objectBuffer.Length)
                throw new InvalidDataException($"Texture '{header.Name}' embedded mip data is truncated.");
            Buffer.BlockCopy(objectBuffer, (int)start, data, 0, (int)size);
        }
        return new UnityTextureMip(header.Name, header.Width, header.Height, header.TextureFormat,
            header.MipCount, chosen, mipWidth, mipHeight, data);
    }

    private static int MipDimension(int size, int level) => Math.Max(1, size >> Math.Min(level, 30));

    internal static long MipSize(int width, int height, int format) => (UnityTextureFormat)format switch
    {
        UnityTextureFormat.Rgba32 => (long)width * height * 4,
        UnityTextureFormat.Rgb24 => (long)width * height * 3,
        UnityTextureFormat.Alpha8 => (long)width * height,
        UnityTextureFormat.Dxt1 => (long)((width + 3) / 4) * ((height + 3) / 4) * 8,
        UnityTextureFormat.Dxt5 or UnityTextureFormat.Bc7 => (long)((width + 3) / 4) * ((height + 3) / 4) * 16,
        _ => throw new NotSupportedException($"Unity Texture2D format {format} raw mip extraction is not supported."),
    };

    public static byte[] DecodePixels(byte[] source, int width, int height, int format)
    {
        return (UnityTextureFormat)format switch
        {
            UnityTextureFormat.Rgba32 => FlipRows(DecodeRgba32(source, width, height), width, height, 4),
            UnityTextureFormat.Rgb24 => FlipRows(DecodeRgb24(source, width, height), width, height, 4),
            UnityTextureFormat.Alpha8 => FlipRows(DecodeAlpha8(source, width, height), width, height, 4),
            UnityTextureFormat.Dxt1 => FlipRows(DecodeDxt1(source, width, height), width, height, 4),
            UnityTextureFormat.Dxt5 => FlipRows(DecodeDxt5(source, width, height), width, height, 4),
            _ => throw new NotSupportedException($"Unity Texture2D format {format} is not supported."),
        };
    }

    private static byte[] DecodeRgba32(byte[] src, int w, int h)
    {
        int need = w * h * 4;
        if (src.Length < need) throw new InvalidDataException("RGBA32 texture data is truncated.");
        var dst = new byte[need];
        Buffer.BlockCopy(src, 0, dst, 0, need);
        return dst;
    }

    private static byte[] DecodeRgb24(byte[] src, int w, int h)
    {
        int pixels = w * h;
        if (src.Length < pixels * 3) throw new InvalidDataException("RGB24 texture data is truncated.");
        var dst = new byte[pixels * 4];
        for (int i = 0; i < pixels; i++)
        {
            dst[i * 4] = src[i * 3];
            dst[i * 4 + 1] = src[i * 3 + 1];
            dst[i * 4 + 2] = src[i * 3 + 2];
            dst[i * 4 + 3] = 255;
        }
        return dst;
    }

    private static byte[] DecodeAlpha8(byte[] src, int w, int h)
    {
        int pixels = w * h;
        if (src.Length < pixels) throw new InvalidDataException("Alpha8 texture data is truncated.");
        var dst = new byte[pixels * 4];
        for (int i = 0; i < pixels; i++)
        {
            dst[i * 4] = dst[i * 4 + 1] = dst[i * 4 + 2] = 255;
            dst[i * 4 + 3] = src[i];
        }
        return dst;
    }

    private static byte[] DecodeDxt1(byte[] src, int w, int h, bool forceOpaque = false)
    {
        int bw = (w + 3) / 4, bh = (h + 3) / 4;
        if (src.Length < bw * bh * 8) throw new InvalidDataException("DXT1 texture data is truncated.");
        var dst = new byte[w * h * 4];
        int p = 0;
        for (int by = 0; by < bh; by++)
        {
            for (int bx = 0; bx < bw; bx++)
            {
                ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(p, 2));
                ushort c1 = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(p + 2, 2));
                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(src.AsSpan(p + 4, 4));
                p += 8;
                DecodeColorBlock(dst, w, h, bx * 4, by * 4, c0, c1, bits, forceOpaque);
            }
        }
        return dst;
    }

    private static byte[] DecodeDxt5(byte[] src, int w, int h)
    {
        int bw = (w + 3) / 4, bh = (h + 3) / 4;
        if (src.Length < bw * bh * 16) throw new InvalidDataException("DXT5 texture data is truncated.");
        var dst = new byte[w * h * 4];
        int p = 0;
        var alphas = new byte[16];
        for (int by = 0; by < bh; by++)
        {
            for (int bx = 0; bx < bw; bx++)
            {
                int a0 = src[p];
                int a1 = src[p + 1];
                ulong abits = 0;
                for (int i = 0; i < 6; i++) abits |= (ulong)src[p + 2 + i] << (8 * i);
                p += 8;
                ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(p, 2));
                ushort c1 = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(p + 2, 2));
                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(src.AsSpan(p + 4, 4));
                p += 8;

                int alphaPos = 0;
                for (int i = 0; i < 16; i++)
                {
                    int idx = (int)((abits >> alphaPos) & 7);
                    alphaPos += 3;
                    alphas[i] = (byte)(idx switch
                    {
                        0 => a0,
                        1 => a1,
                        _ when a0 > a1 => ((8 - idx) * a0 + (idx - 1) * a1 + 3) / 7,
                        _ => idx == 6 ? 0 : (idx == 7 ? 255 : ((6 - idx) * a0 + (idx - 1) * a1 + 2) / 5),
                    });
                }
                DecodeColorBlock(dst, w, h, bx * 4, by * 4, c0, c1, bits, false, alphas);
            }
        }
        return dst;
    }

    private static void DecodeColorBlock(byte[] dst, int w, int h, int x0, int y0,
        ushort c0, ushort c1, uint bits, bool forceOpaque, byte[]? alphaOverride = null)
    {
        Span<int> colors = stackalloc int[4];
        byte r0, g0, b0, r1, g1, b1;
        Unpack565(c0, out r0, out g0, out b0);
        Unpack565(c1, out r1, out g1, out b1);
        if (c0 > c1 || forceOpaque)
        {
            colors[0] = Pack(r0, g0, b0);
            colors[1] = Pack(r1, g1, b1);
            colors[2] = Pack((2 * r0 + r1) / 3, (2 * g0 + g1) / 3, (2 * b0 + b1) / 3);
            colors[3] = Pack((r0 + 2 * r1) / 3, (g0 + 2 * g1) / 3, (b0 + 2 * b1) / 3);
        }
        else
        {
            colors[0] = Pack(r0, g0, b0);
            colors[1] = Pack(r1, g1, b1);
            colors[2] = Pack((r0 + r1) / 2, (g0 + g1) / 2, (b0 + b1) / 2);
            colors[3] = 0; // transparent black
        }

        for (int i = 0; i < 16; i++)
        {
            int px = x0 + (i & 3);
            int py = y0 + (i >> 2);
            if (px >= w || py >= h) continue;
            int code = (int)((bits >> (i * 2)) & 3);
            int c = colors[code];
            int o = (py * w + px) * 4;
            dst[o] = (byte)(c & 0xFF);
            dst[o + 1] = (byte)((c >> 8) & 0xFF);
            dst[o + 2] = (byte)((c >> 16) & 0xFF);
            dst[o + 3] = alphaOverride is not null
                ? alphaOverride[i]
                : (code == 3 && c0 <= c1 && !forceOpaque ? (byte)0 : (byte)255);
        }
    }

    private static void Unpack565(ushort c, out byte r, out byte g, out byte b)
    {
        int r5 = (c >> 11) & 0x1F;
        int g6 = (c >> 5) & 0x3F;
        int b5 = c & 0x1F;
        r = (byte)((r5 << 3) | (r5 >> 2));
        g = (byte)((g6 << 2) | (g6 >> 4));
        b = (byte)((b5 << 3) | (b5 >> 2));
    }

    private static int Pack(int r, int g, int b) => r | (g << 8) | (b << 16);

    private static byte[] FlipRows(byte[] src, int w, int h, int bpp)
    {
        int stride = w * bpp;
        var dst = new byte[w * h * bpp];
        for (int y = 0; y < h; y++)
        {
            int srcRow = (h - 1 - y) * stride;
            Buffer.BlockCopy(src, srcRow, dst, y * stride, stride);
        }
        return dst;
    }
}
