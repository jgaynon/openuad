using System;
using System.Collections.Generic;
using Godot;
using OpenUad.Assets;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

/// <summary>
/// The vanilla campaign world map, decoded at runtime from the player's own <c>resources.assets</c>
/// (<c>world_map_16k</c>, BC7): an opaque north-up texture for drawing and land outlines traced from
/// the texture's alpha mask for territory shading. No map data is stored in the repository.
/// </summary>
public sealed class VanillaWorldMap
{
    public const string TextureName = "world_map_16k";
    public const int PreferredDimension = 4096;
    public const int LandMaskResolution = 1024;
    public const float LandAlphaThreshold = 0.7f;
    public const float LandPolygonEpsilon = 1.0f;

    public Texture2D Texture { get; }
    public bool HasMipmaps { get; }
    public IReadOnlyList<Vector2[]> LandPolygons { get; }

    private VanillaWorldMap(Texture2D texture, bool hasMipmaps, IReadOnlyList<Vector2[]> landPolygons)
    {
        Texture = texture;
        HasMipmaps = hasMipmaps;
        LandPolygons = landPolygons;
    }

    /// <summary>Loads the vanilla world map from the reader's resources.assets, or null when unavailable.</summary>
    public static VanillaWorldMap? TryLoad(UnityAssetsReader? reader, int maxDimension = PreferredDimension)
    {
        if (reader is null || !reader.TryGetTexture(TextureName, out var entry)) return null;
        var mip = reader.ReadTextureMip(entry, maxDimension);
        var image = DecodeNorthUpImage(mip);
        IReadOnlyList<Vector2[]> land;
        try
        {
            land = TraceLandPolygons(image, image.GetWidth(), LandAlphaThreshold);
        }
        catch
        {
            image.Dispose();
            throw;
        }
        // The alpha channel doubles as a land mask (ocean alpha ~0.6); drop it so the terrain draws opaque.
        image.Convert(Image.Format.Rgb8);
        bool hasMipmaps = image.GenerateMipmaps() == Error.Ok;
        var texture = ImageTexture.CreateFromImage(image);
        image.Dispose();
        return new VanillaWorldMap(texture, hasMipmaps, land);
    }

    /// <summary>Decodes a raw BC7 mip and flips Unity's bottom-up rows so north is up.</summary>
    public static Image DecodeNorthUpImage(UnityTextureMip mip)
    {
        if (mip.TextureFormat != (int)UnityTextureFormat.Bc7)
            throw new NotSupportedException($"World map mip format {mip.TextureFormat} is not BC7.");
        long expected = (long)((mip.MipWidth + 3) / 4) * ((mip.MipHeight + 3) / 4) * 16;
        if (mip.Data.Length != expected)
            throw new InvalidDataException($"World map mip has {mip.Data.Length} bytes, expected {expected}.");
        var image = Image.CreateFromData(mip.MipWidth, mip.MipHeight, false, Image.Format.BptcRgba, mip.Data);
        if (image is null || image.IsEmpty()) throw new InvalidDataException("Could not create world map image.");
        var error = image.Decompress();
        if (error != Error.Ok) throw new InvalidOperationException($"Could not decompress world map BC7 mip ({error}).");
        image.FlipY();
        return image;
    }

    /// <summary>Traces land outlines from the map texture's alpha mask into longitude/latitude polygons.</summary>
    public static IReadOnlyList<Vector2[]> TraceLandPolygons(Image northUpImage, int resolution = LandMaskResolution,
        float alphaThreshold = LandAlphaThreshold)
    {
        var mask = northUpImage;
        bool resized = false;
        if (mask.GetWidth() != resolution || mask.GetHeight() != resolution)
        {
            mask = (Image)northUpImage.Duplicate();
            mask.Resize(resolution, resolution, Image.Interpolation.Bilinear);
            resized = true;
        }
        try
        {
            using var bitmap = new Bitmap();
            bitmap.CreateFromImageAlpha(mask, alphaThreshold);
            var traced = bitmap.OpaqueToPolygons(new Rect2I(0, 0, resolution, resolution), LandPolygonEpsilon);
            var polygons = new List<Vector2[]>(traced.Count);
            foreach (var ring in traced)
            {
                if (ring.Length < 3) continue;
                var geographic = new Vector2[ring.Length];
                for (int i = 0; i < ring.Length; i++)
                {
                    var (longitude, latitude) = WorldMapProjection.FromTextureUv(
                        ring[i].X / resolution, ring[i].Y / resolution);
                    geographic[i] = new Vector2((float)longitude, (float)latitude);
                }
                polygons.Add(geographic);
            }
            return polygons;
        }
        finally
        {
            if (resized) mask.Dispose();
        }
    }
}
