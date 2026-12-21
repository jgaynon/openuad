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
        Check.That(map.Provinces.Count >= 350, $"vanilla province regions loaded ({map.Provinces.Count})");
        Check.That(map.Provinces.Sum(p => p.Polygons.Count) >= 2000, "vanilla province polygons loaded");
        Check.That(map.Provinces.Sum(p => p.Polygons.Sum(poly => (long)poly.Length)) >= 90_000,
            "province polygons preserve real coastline detail");
    }
}
