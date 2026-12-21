using System;
using System.Collections.Generic;
using Godot;
using OpenUad.Assets;

namespace OpenUad.Client.Godot;

/// <summary>
/// The vanilla campaign world map, decoded at runtime from the player's own <c>resources.assets</c>:
/// the opaque north-up <c>world_map_16k</c> terrain texture and the real province boundary polygons
/// from the game's <c>CampaignBordersManager</c>. No map data is stored in the repository.
/// </summary>
public sealed class VanillaWorldMap
{
    public const string TextureName = "world_map_16k";
    public const int PreferredDimension = 4096;

    public Texture2D Texture { get; }
    public bool HasMipmaps { get; }
    public IReadOnlyList<CampaignProvinceRegion> Provinces { get; }

    private VanillaWorldMap(Texture2D texture, bool hasMipmaps, IReadOnlyList<CampaignProvinceRegion> provinces)
    {
        Texture = texture;
        HasMipmaps = hasMipmaps;
        Provinces = provinces;
    }

    /// <summary>Loads the vanilla world map from the reader's resources.assets, or null when unavailable.</summary>
    public static VanillaWorldMap? TryLoad(UnityAssetsReader? reader, int maxDimension = PreferredDimension)
    {
        if (reader is null || !reader.TryGetTexture(TextureName, out var entry)) return null;
        var mip = reader.ReadTextureMip(entry, maxDimension);
        var image = DecodeNorthUpImage(mip);
        // The alpha channel doubles as a land mask (ocean alpha ~0.6); drop it so the terrain draws opaque.
        image.Convert(Image.Format.Rgb8);
        bool hasMipmaps = image.GenerateMipmaps() == Error.Ok;
        var texture = ImageTexture.CreateFromImage(image);
        image.Dispose();
        CampaignMapGeometry? geometry = null;
        try
        {
            geometry = reader.TryReadCampaignMapGeometry();
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[OpenUAD] Vanilla province boundaries unavailable: {ex.Message}");
        }
        return new VanillaWorldMap(texture, hasMipmaps, geometry?.Regions ?? Array.Empty<CampaignProvinceRegion>());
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
}
