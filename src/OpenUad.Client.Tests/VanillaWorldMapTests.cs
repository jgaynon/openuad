using System;
using System.IO;
using System.Linq;
using Chickensoft.GoDotTest;
using Godot;
using OpenUad.Assets;
using OpenUad.Client.Godot;

namespace OpenUad.Client.Tests;

public class VanillaWorldMapTests : TestClass
{
    public VanillaWorldMapTests(Node testScene) : base(testScene) { }

    [Test]
    public void TracesLandPolygonsNorthUpFromAlpha()
    {
        const int size = 64;
        byte[] pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            if (x >= 32 || y >= 32) continue;
            int i = (y * size + x) * 4;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = 255;
        }
        var image = Image.CreateFromData(size, size, false, Image.Format.Rgba8, pixels);
        var polygons = VanillaWorldMap.TraceLandPolygons(image, size, 0.5f);
        Check.That(polygons.Count > 0, "mask produced land polygons");
        var points = polygons.SelectMany(p => p).ToArray();
        Check.That(points.Length >= 4, "land ring has vertices");
        Check.That(points.All(p => p.Y > 20f && p.Y < 84f), "top-left mask maps to northern latitudes");
        Check.That(points.All(p => p.X > 165f && p.X < 346f), "top-left mask maps east of the vanilla seam");
        float meanLon = points.Average(p => p.X), meanLat = points.Average(p => p.Y);
        Check.That(meanLon > 220f && meanLon < 290f, $"land centroid longitude is in the first half of the seam ({meanLon})");
        Check.That(meanLat > 40f && meanLat < 75f, $"land centroid latitude is in the north ({meanLat})");
    }

    [Test]
    public void LoadsVanillaWorldMapFromResourcesAssetsIfPresent()
    {
        string? resPath = System.Environment.GetEnvironmentVariable("OPENUAD_UAD_RESOURCES");
        if (string.IsNullOrEmpty(resPath))
            resPath = Path.Combine("C:\\Games\\Steam\\steamapps\\common\\Ultimate Admiral Dreadnoughts",
                "Ultimate Admiral Dreadnoughts_Data", "resources.assets");
        if (!File.Exists(resPath)) return;
        using var reader = UnityAssetsReader.Open(resPath);
        var map = VanillaWorldMap.TryLoad(reader);
        Check.That(map is not null, "world map loaded");
        Check.That(map!.Texture.GetWidth() == 4096 && map.Texture.GetHeight() == 4096, "texture is the 4K mip");
        Check.That(map.LandPolygons.Count > 50, $"land outlines traced ({map.LandPolygons.Count})");
        Check.That(map.LandPolygons.Sum(p => (long)p.Length) > 5000, "land outlines preserve coast detail");
    }
}
