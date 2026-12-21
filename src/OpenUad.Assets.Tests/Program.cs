using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using OpenUad.Assets;
using OpenUad.Data;

namespace OpenUad.Assets.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static int Main()
    {
        Run("Unity Material and Texture2D parsers decode synthetic and real painted hull assets", TestMaterialTextureImport);
        Run("UnityTextureDecoder extracts the requested BC7 mip without decoding the full texture", TestRawMipExtraction);
        Run("UnityAssetsReader extracts vanilla world_map_16k BC7 mip from local resources.assets if present", TestVanillaWorldMapMipIfPresent);
        Run("UnityCampaignMapReader reads vanilla province polygons and CampaignMap settings if present", TestVanillaCampaignMapGeometryIfPresent);
        Run("Deck component discovery and lazy decoding", TestDeckComponents);
        Run("DeckComponentCatalog decodes real UAD superstructures, funnels and turrets from local resources.assets if present", TestRealDeckComponentsIfPresent);
        Run("DeckTurretAssembler combines Hood gun house and twin barrels from local resources.assets if present", TestDeckTurretAssembler);
        Run("UnityToGodot mirrors X and mount yaw and keeps triangle order", TestUnityToGodot);
        Run("UnityAssetsReader parses synthetic SerializedFile v22 TextAssets", TestSyntheticSerializedFileV22);
        Run("UnityAssetsReader reads vanilla params & players CSV directly from local resources.assets if present", TestRealResourcesAssetsIfPresent);
        Run("UnityAssetsReader + UnityMeshReader decode real UAD hull Mesh into Godot space if present", TestRealMeshImportIfPresent);
        Run("UnityMeshReader rejects vertex indices outside the mesh", TestMeshIndexBounds);
        Run("UnityMeshReader decodes bit-packed compressed meshes", TestCompressedMesh);
        Run("VanillaAssetsDataLoader loads vanilla tables directly from local Steam install if present", TestVanillaDataLoaderIfPresent);
        Run("ModularHullAssembler stitches Bow + Midsections + Stern cleanly and discovers real UAD families if present", TestModularHullAssembler);

        foreach (var (name, body) in ShipAssemblyTests.All()) Run(name, body);

        Console.WriteLine($"OpenUad.Assets.Tests: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void TestMaterialTextureImport()
    {
        // Synthetic Material object
        using var ms = new MemoryStream();
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            void Str(string s)
            {
                byte[] b = Encoding.UTF8.GetBytes(s);
                bw.Write(b.Length); bw.Write(b);
                while ((ms.Position & 3) != 0) bw.Write((byte)0);
            }
            Str("TestMat");
            bw.Write(0); bw.Write(123L); // shader PPtr
            Str("_NORMALMAP");
            bw.Write(0); bw.Write((byte)0); bw.Write((byte)0);
            while ((ms.Position & 3) != 0) bw.Write((byte)0);
            bw.Write(-1); bw.Write(0); bw.Write(0); // queue, tags, passes
            bw.Write(1); Str("_MainTex"); bw.Write(0); bw.Write(305L);
            bw.Write(2f); bw.Write(3f); bw.Write(0.5f); bw.Write(0.25f);
            bw.Write(1); Str("_Glossiness"); bw.Write(0.4f);
            bw.Write(1); Str("_Color"); bw.Write(0.25f); bw.Write(0.5f); bw.Write(0.75f); bw.Write(1f);
        }
        var mat = UnityMaterialReader.ParseMaterial(ms.ToArray());
        Assert(mat.Name == "TestMat" && mat.MainTexturePathId == 305, "material main texture");
        Assert(mat.GetColor("_Color") is { } col && MathF.Abs(col.R - 0.25f) < 1e-6f, "material color");
        Assert(MathF.Abs(mat.GetFloat("_Glossiness", 0f) - 0.4f) < 1e-6f, "material float");
        var texRef = mat.GetTexture("_MainTex")!;
        Assert(texRef.ScaleX == 2f && texRef.ScaleY == 3f && texRef.OffsetX == 0.5f && texRef.OffsetY == 0.25f, "texture transform");

        // Synthetic DXT1: one 4x4 solid opaque red block
        byte[] dxt = [0x00, 0xF8, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        byte[] rgba = UnityTextureDecoder.DecodePixels(dxt, 4, 4, 10);
        Assert(rgba.Length == 64 && rgba[0] == 255 && rgba[1] == 0 && rgba[2] == 0 && rgba[3] == 255, "DXT1 red block");
        // Bottom-row-first RGBA32 must flip to top-down rows
        byte[] raw =
        [
            1, 2, 3, 255, 4, 5, 6, 255,
            7, 8, 9, 255, 10, 11, 12, 255,
        ];
        byte[] flipped = UnityTextureDecoder.DecodePixels(raw, 2, 2, 4);
        Assert(flipped[0] == 7 && flipped[1] == 8 && flipped[2] == 9 && flipped[8] == 1, "RGBA32 row flip");

        string resPath = Path.Combine(
            UadInstallLocator.DefaultSteamPath,
            "Ultimate Admiral Dreadnoughts_Data",
            "resources.assets");
        if (!File.Exists(resPath)) return;

        using var reader = UnityAssetsReader.Open(resPath);
        Assert(reader.Materials.Count >= 200, $"Expected >= 200 materials, got {reader.Materials.Count}");
        Assert(reader.Textures.Count >= 1000, $"Expected >= 1000 textures, got {reader.Textures.Count}");
        Assert(reader.TryGetMaterial("steel_3", out var steelEntry), "steel_3 material missing");
        var steel = reader.ReadMaterial(steelEntry);
        Assert(steel.MainTexturePathId != 0, "steel_3 has no _MainTex");
        Assert(reader.TryGetTextureByPathId(steel.MainTexturePathId, out var texEntry), "steel_3 texture missing");
        var tex = reader.ReadTexture(texEntry);
        Assert(tex.Width >= 256 && tex.Height >= 256 && tex.Rgba32Pixels.Length == tex.Width * tex.Height * 4,
            $"unexpected texture {tex.Name} {tex.Width}x{tex.Height}");
        int distinct = 0;
        byte first = tex.Rgba32Pixels[0];
        for (int i = 4; i < Math.Min(tex.Rgba32Pixels.Length, 4 * 60000); i += 4)
            if (tex.Rgba32Pixels[i] != first) { distinct++; break; }
        Assert(distinct > 0, "decoded texture is uniform (decoder probably failed)");
        Console.WriteLine($"Real materials={reader.Materials.Count}, textures={reader.Textures.Count}; steel_3 -> {texEntry.Name} {tex.Width}x{tex.Height} fmt={tex.TextureFormat}");

        Assert(reader.TryGetMaterial("wood_deck_1", out var deckEntry), "wood_deck_1 missing");
        var deck = reader.ReadMaterial(deckEntry);
        Assert(reader.TryGetTextureByPathId(deck.MainTexturePathId, out var deckTex), "wood_deck_1 texture missing");
        var decodedDeck = reader.ReadTexture(deckTex);
        Assert(decodedDeck.Rgba32Pixels.Length == decodedDeck.Width * decodedDeck.Height * 4, "DXT5 deck texture decode");

        var stern = reader.FindMeshes("Hood_Hull_Stern_A_001", 5).FirstOrDefault(m => m.Name == "Hood_Hull_Stern_A_001");
        Assert(stern is not null, "Hood stern mesh missing");
        var mesh = reader.ReadMesh(stern!).ToGodotSpace();
        Assert(mesh.Uvs is not null && mesh.Uvs.Length == mesh.Vertices.Length, "Hood stern mesh UV0 missing");
        Assert(mesh.Uvs!.Any(u => u.X != 0f || u.Y != 0f), "Hood stern UVs all zero");
    }

    private static void TestRawMipExtraction()
    {
        // 64x32 BC7 with four mips: 2048, 512, 128 and 32 bytes.
        int[] sizes = [2048, 512, 128, 32];
        byte[] data = new byte[sizes.Sum()];
        int at = 0;
        for (int level = 0; level < sizes.Length; level++)
        {
            Array.Fill(data, (byte)(0x20 + level), at, sizes[level]);
            at += sizes[level];
        }
        byte[] obj = SyntheticEmbeddedTexture("WorldMapTest", 64, 32, 25, 4, data);

        var mip0 = UnityTextureDecoder.ReadMip(obj, null);
        Assert(mip0 is { MipLevel: 0, MipWidth: 64, MipHeight: 32 } && mip0.Data.Length == 2048 && mip0.Data[0] == 0x20,
            "mip 0 extraction");
        var mip2 = UnityTextureDecoder.ReadMip(obj, null, 16);
        Assert(mip2 is { MipLevel: 2, MipWidth: 16, MipHeight: 8 } && mip2.Width == 64 && mip2.Height == 32 &&
            mip2.MipCount == 4 && mip2.TextureFormat == 25, "mip for max 16");
        Assert(mip2.Data.Length == 128 && mip2.Data[0] == 0x22 && mip2.Data[^1] == 0x22, "mip 2 byte range");
        var mip3 = UnityTextureDecoder.ReadMip(obj, null, 8);
        Assert(mip3 is { MipLevel: 3, MipWidth: 8, MipHeight: 4 } && mip3.Data.Length == 32 && mip3.Data[0] == 0x23,
            "smallest mip for max 8");
        Console.WriteLine("Raw BC7 mip extraction matched mip offsets and dimensions");
    }

    private static byte[] SyntheticEmbeddedTexture(string name, int width, int height, int format, int mipCount, byte[] data)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        void Str(string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s);
            bw.Write(b.Length); bw.Write(b);
            while ((ms.Position & 3) != 0) bw.Write((byte)0);
        }
        Str(name);
        bw.Write(0); bw.Write((byte)0); bw.Write((byte)0);
        while ((ms.Position & 3) != 0) bw.Write((byte)0);
        bw.Write(width); bw.Write(height); bw.Write(data.Length); bw.Write(0); bw.Write(format); bw.Write(mipCount);
        for (int i = 0; i < 14; i++) bw.Write(0);
        bw.Write(0L); bw.Write((uint)data.Length);
        Str("");
        bw.Write(data);
        return ms.ToArray();
    }

    private static void TestVanillaWorldMapMipIfPresent()
    {
        string? resPath = Environment.GetEnvironmentVariable("OPENUAD_UAD_RESOURCES");
        if (string.IsNullOrEmpty(resPath))
            resPath = Path.Combine(UadInstallLocator.DefaultSteamPath, "Ultimate Admiral Dreadnoughts_Data", "resources.assets");
        if (!File.Exists(resPath)) return;
        using var reader = UnityAssetsReader.Open(resPath);
        Assert(reader.TryGetTexture("world_map_16k", out var entry), "world_map_16k texture missing from resources.assets");
        var mip = reader.ReadTextureMip(entry, 4096);
        Assert(mip.Width == 16384 && mip.Height == 16384 && mip.TextureFormat == 25 && mip.MipCount == 15,
            $"unexpected world_map_16k header: {mip.Width}x{mip.Height} fmt={mip.TextureFormat} mips={mip.MipCount}");
        Assert(mip.MipLevel == 2 && mip.MipWidth == 4096 && mip.MipHeight == 4096 && mip.Data.Length == 4096 * 4096,
            $"unexpected world_map_16k 4k mip: level={mip.MipLevel} {mip.MipWidth}x{mip.MipHeight} bytes={mip.Data.Length}");
        Assert(mip.Data.Distinct().Take(64).Count() > 8, "world_map_16k mip data looks uniform");
        Console.WriteLine($"world_map_16k mip {mip.MipLevel}: {mip.MipWidth}x{mip.MipHeight} fmt={mip.TextureFormat}, {mip.Data.Length} bytes");
    }

    private static void TestVanillaCampaignMapGeometryIfPresent()
    {
        string? resPath = Environment.GetEnvironmentVariable("OPENUAD_UAD_RESOURCES");
        if (string.IsNullOrEmpty(resPath))
            resPath = Path.Combine(UadInstallLocator.DefaultSteamPath, "Ultimate Admiral Dreadnoughts_Data", "resources.assets");
        if (!File.Exists(resPath)) return;
        using var reader = UnityAssetsReader.Open(resPath);
        var geometry = reader.TryReadCampaignMapGeometry();
        Assert(geometry is not null, "CampaignBordersManager geometry not found in resources.assets");
        var s = geometry!.Settings;
        Assert(Math.Abs(s.MapWidth - 200) < 1e-3 && Math.Abs(s.MapHeight - 152.24) < 1e-3 &&
            Math.Abs(s.LongitudeLeft) < 1e-3 && Math.Abs(s.LongitudeRight - 360) < 1e-3 &&
            Math.Abs(s.BottomLatitude + 81.075) < 1e-3 && Math.Abs(s.OffsetX - 7.9) < 1e-3 &&
            Math.Abs(s.OffsetZ - 54.5) < 1e-3,
            $"unexpected CampaignMap settings: {s}");
        Assert(geometry.Regions.Count >= 350, $"expected ~353 map regions, got {geometry.Regions.Count}");
        int polygons = geometry.Regions.Sum(r => r.Polygons.Count);
        int points = geometry.Regions.Sum(r => r.Polygons.Sum(p => p.Length));
        Assert(polygons >= 2000 && points >= 90_000, $"province polygons too small: {polygons} polygons, {points} points");
        int uniqueProvinces = geometry.Regions.Select(r => r.ProvinceId).Distinct(StringComparer.Ordinal).Count();
        Assert(uniqueProvinces >= 310, $"expected ~320 distinct province ids, got {uniqueProvinces}");
        // A real mainland polygon: Southern England spans roughly 6 degrees west to 2 east and 49.5 to 52.5 north.
        var southernEngland = geometry.Regions
            .Where(r => r.ProvinceId == "southern_england")
            .SelectMany(r => r.Polygons)
            .OrderByDescending(p => p.Length)
            .First();
        Assert(southernEngland.Length >= 60, $"expected detailed Southern England polygon, got {southernEngland.Length} points");
        float minLon = southernEngland.Min(p => p.X), maxLon = southernEngland.Max(p => p.X);
        float minLat = southernEngland.Min(p => p.Y), maxLat = southernEngland.Max(p => p.Y);
        Assert(minLon > -7f && maxLon < 3f && minLat > 49f && maxLat < 53f,
            $"Southern England polygon bounds look wrong: lon {minLon}..{maxLon}, lat {minLat}..{maxLat}");
        // The world/map conversion must round-trip and agree with the known seam longitude.
        var (lon, lat) = s.ToLongitudeLatitude(-100, -76.12);
        Assert(Math.Abs(lon - 165.78) < 1e-3 && Math.Abs(lat - 83.7729) < 1e-2, $"map corner 1 -> ({lon}, {lat})");
        var (lon2, lat2) = s.ToLongitudeLatitude(100, 76.12);
        Assert(Math.Abs(lon2 + 194.22) < 1e-3 && Math.Abs(lat2 + 72.4987) < 1e-2, $"map corner 2 -> ({lon2}, {lat2})");
        var (x, z) = s.ToWorld(lon, lat);
        Assert(Math.Abs(x + 100) < 2e-3 && Math.Abs(z + 76.12) < 2e-3, "map round-trip");
        Console.WriteLine($"Campaign map geometry: {geometry.Regions.Count} regions, {uniqueProvinces} provinces, {polygons} polygons, {points} points");
    }

    private static void TestDeckComponents()
    {
        int calls = 0;
        var catalog = new DeckComponentCatalog(new MeshEntry[]
        {
            new(9, "MainTower01", 0, 80), new(4, "MainTower01", 0, 80),
            new(10, "MainDeckhouse", 0, 60), new(11, "lod_MainTower01", 0, 80),
            new(12, "Deckhouse_simplified mesh", 0, 60),
            new(5, "DEMO_FUNNEL", 0, 90), new(7, "Turret_A", 0, 50),
            new(8, "Bridge_collision", 0, 90), new(6, "Funnel(Clone)", 0, 90),
            new(1, "TurretTower", 0, 50), new(2, "Bridgeport", 0, 80),
            new(3, "Superstructure", 0, 0)
        }, entry =>
        {
            calls++;
            return new UnityMeshData(entry.Name,
                [new(entry.PathId, 0, 0), new(0, 1, 0), new(0, 0, 1)], [],
                entry.PathId == 7 ? [0, 1, 3] : [0, 1, 2]);
        });
        Assert(calls == 0, "index decoded geometry eagerly");
        Assert(catalog.Components.Select(c => c.PathId).SequenceEqual(new long[] {10, 4, 9, 5, 7}), "filter or ordering");
        Assert(catalog.Components.Select(c => c.Kind).Distinct().Count() == 3, "missing category");
        var mesh = catalog.ReadGodotMesh(9);
        Assert(calls == 1 && mesh.Vertices[0].X == -9 && mesh.Indices.SequenceEqual(new[] {0,1,2}), "conversion");
        try { catalog.ReadGodotMesh(7); throw new Exception("invalid triangle accepted"); }
        catch (InvalidDataException) { }
        try { catalog.ReadGodotMesh(8); throw new Exception("filtered ID accepted"); }
        catch (System.Collections.Generic.KeyNotFoundException) { }
        Assert(calls == 2, "filtered ID reached decoder");
    }

    private static void TestRealDeckComponentsIfPresent()
    {
        string resPath = Path.Combine(
            UadInstallLocator.DefaultSteamPath,
            "Ultimate Admiral Dreadnoughts_Data",
            "resources.assets");
        if (!File.Exists(resPath)) return;

        using var reader = UnityAssetsReader.Open(resPath);
        var catalog = reader.IndexDeckComponents();
        foreach (var kind in Enum.GetValues<DeckComponentKind>())
        {
            int count = catalog.Components.Count(c => c.Kind == kind);
            Assert(count > 0, $"No {kind} candidate meshes discovered in resources.assets");
            DeckComponent? decoded = null;
            foreach (var item in catalog.Components.Where(c => c.Kind == kind))
            {
                try
                {
                    var mesh = catalog.ReadGodotMesh(item.PathId);
                    var (min, max) = ModularHullAssembler.ComputeBounds(mesh.Vertices);
                    if (mesh.Vertices.Length >= 10 && max.X > min.X && max.Y > min.Y && max.Z > min.Z)
                    {
                        decoded = item;
                        break;
                    }
                }
                catch (Exception)
                {
                    // Try the next candidate.
                }
            }
            Assert(decoded is not null, $"No decodable real {kind} mesh found in resources.assets");
            Console.WriteLine($"Real {kind}: {count} candidates, first decodable = {decoded!.Name} ({decoded.PathId})");
        }
    }

    private static void TestDeckTurretAssembler()
    {
        var body = new UnityMeshData("Body",
            [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)],
            [new(0, 0, 1), new(0, 0, 1), new(0, 0, 1)],
            [0, 1, 2]);
        var part = new UnityMeshData("Barrel",
            [new(0, 0, 0), new(0.2f, 0, 0), new(0, 0.2f, 0)],
            [new(0, 0, 1), new(0, 0, 1), new(0, 0, 1)],
            [0, 1, 2]);
        var combined = DeckTurretAssembler.Combine(body, part,
            [new Vec3(1, 2, 3), new Vec3(-1, -2, -3)]);
        Assert(combined.Vertices.Length == 9 && combined.Normals.Length == 9 && combined.Indices.Length == 9,
            "combine array sizes");
        Assert(combined.Vertices[3] == new Vec3(1, 2, 3), "first part offset");
        Assert(combined.Vertices[6] == new Vec3(-1, -2, -3), "second part offset");
        Assert(combined.Indices.SequenceEqual(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }), "combined indices");

        string resPath = Path.Combine(
            UadInstallLocator.DefaultSteamPath,
            "Ultimate Admiral Dreadnoughts_Data",
            "resources.assets");
        if (!File.Exists(resPath)) return;

        using var reader = UnityAssetsReader.Open(resPath);
        var turret = DeckTurretAssembler.TryBuildFamilyTurret(reader, "Hood");
        Assert(turret is not null, "Hood composite turret not built from resources.assets");
        Assert(turret!.BarrelCount == 2, $"Expected twin barrels, got {turret.BarrelCount}");
        Assert(turret.Name.Contains("Hood_gun_380_x2_001"), $"Unexpected turret name: {turret.Name}");
        var (min, max) = ModularHullAssembler.ComputeBounds(turret.Mesh.Vertices);
        Assert(max.Z > 13f, $"Expected barrels to extend past the gun house, maxZ={max.Z:F2}");
        Assert(MathF.Abs(max.X - 5.08f) < 0.2f, $"Unexpected turret width: {min.X:F2}..{max.X:F2}");
        Assert(turret.Mesh.Indices.All(i => (uint)i < (uint)turret.Mesh.Vertices.Length), "invalid combined index");
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
        }
        catch (Exception ex)
        {
            _failed++;
            Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    private static void TestUnityToGodot()
    {
        var p = UnityToGodot.ConvertPosition(new Vec3(1.5f, 2.0f, -3.0f));
        Assert(p == new Vec3(-1.5f, 2.0f, -3.0f), $"Unexpected position: {p}");

        var tri = new UnityMeshData("t", new[] { new Vec3(0, 0, 0), new Vec3(0, 1, 0), new Vec3(1, 0, 0) },
            Array.Empty<Vec3>(), new[] { 0, 1, 2 }).ToGodotSpace();
        Assert(tri.Vertices[2].X == -1f && tri.Indices.SequenceEqual(new[] { 0, 1, 2 }), "Mirroring X must keep triangle order");

        Assert(Math.Abs(UnityToGodot.ConvertMountYawDegrees(90f) - 270f) < 1e-4f, "90 deg yaw should map to 270 deg");
        Assert(Math.Abs(UnityToGodot.ConvertMountYawDegrees(0f)) < 1e-4f, "0 deg yaw should stay 0");
    }

    private static void TestSyntheticSerializedFileV22()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "openuad-assets-" + Guid.NewGuid().ToString("N") + ".assets");
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes("name,value\nk_test,42\n");
            byte[] nameBytes = Encoding.UTF8.GetBytes("params");

            using var objMs = new MemoryStream();
            using (var objBw = new BinaryWriter(objMs, Encoding.UTF8, leaveOpen: true))
            {
                objBw.Write(nameBytes.Length);
                objBw.Write(nameBytes);
                while ((objMs.Position & 3) != 0) objBw.Write((byte)0);
                objBw.Write(payload.Length);
                objBw.Write(payload);
                while ((objMs.Position & 3) != 0) objBw.Write((byte)0);
            }
            byte[] objData = objMs.ToArray();

            using var metaMs = new MemoryStream();
            using (var metaBw = new BinaryWriter(metaMs, Encoding.UTF8, leaveOpen: true))
            {
                metaBw.Write(Encoding.ASCII.GetBytes("2020.3.11f1\0"));
                metaBw.Write(19);      // targetPlatform
                metaBw.Write((byte)0); // enableTypeTree = false
                metaBw.Write(1);       // typeCount = 1
                metaBw.Write(49);      // classId = TextAsset
                metaBw.Write((byte)0); // isStrippedType
                metaBw.Write((short)-1);
                metaBw.Write(new byte[16]); // oldTypeHash
                metaBw.Write(1);       // objectCount = 1
                while (((48 + metaMs.Position) & 3) != 0) metaBw.Write((byte)0);
                metaBw.Write(1001L);             // pathId
                metaBw.Write(0L);                // byteStart
                metaBw.Write((uint)objData.Length);
                metaBw.Write(0);                 // typeIndex
            }
            byte[] metaBytes = metaMs.ToArray();
            long dataOffset = 48 + metaBytes.Length;
            while ((dataOffset & 7) != 0) dataOffset++;
            long fileSize = dataOffset + objData.Length;

            byte[] file = new byte[fileSize];
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(8, 4), 22);
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(20, 4), (uint)metaBytes.Length);
            BinaryPrimitives.WriteInt64BigEndian(file.AsSpan(24, 8), fileSize);
            BinaryPrimitives.WriteInt64BigEndian(file.AsSpan(32, 8), dataOffset);
            metaBytes.CopyTo(file, 48);
            objData.CopyTo(file, (int)dataOffset);
            File.WriteAllBytes(tmp, file);

            using var reader = UnityAssetsReader.Open(tmp);
            Assert(reader.UnityVersion == "2020.3.11f1", $"Unexpected unity version: {reader.UnityVersion}");
            Assert(reader.TextAssets.Count == 1, $"Expected 1 TextAsset, got {reader.TextAssets.Count}");
            byte[]? raw = reader.TryReadTextAssetBytes("params");
            Assert(raw is not null, "params TextAsset not found");
            var tbl = UadCsvParser.ParseVanilla("params", raw!, "params.csv");
            Assert(ParamStore.FromTable(tbl).GetInt("k_test", 0) == 42, "Extracted params value mismatch");
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    private static void TestRealResourcesAssetsIfPresent()
    {
        string resPath = Path.Combine(
            UadInstallLocator.DefaultSteamPath,
            "Ultimate Admiral Dreadnoughts_Data",
            "resources.assets");
        if (!File.Exists(resPath))
        {
            return; // Skip cleanly in CI
        }

        using var reader = UnityAssetsReader.Open(resPath);
        Assert(reader.UnityVersion == "2020.3.11f1", $"Expected 2020.3.11f1, got {reader.UnityVersion}");
        Assert(reader.TextAssets.Count > 35, $"Expected > 35 TextAssets in resources.assets, got {reader.TextAssets.Count}");

        byte[]? paramsBytes = reader.TryReadTextAssetBytes("params");
        Assert(paramsBytes is not null && paramsBytes.Length > 1000, "Vanilla 'params' TextAsset missing from resources.assets");
        var paramsTable = UadCsvParser.ParseVanilla("params", paramsBytes!, "params.csv");
        var ps = ParamStore.FromTable(paramsTable);
        Assert(ps.Count > 500, $"Expected > 500 vanilla params, got {ps.Count}");
        Assert(ps.ContainsKey("peace_enemy_vp_ratio "), "Vanilla params must contain literal-space peace_enemy_vp_ratio ");

        byte[]? playersBytes = reader.TryReadTextAssetBytes("players");
        Assert(playersBytes is not null, "Vanilla 'players' TextAsset missing");
        var playersTable = UadCsvParser.ParseVanilla("players", playersBytes!, "players.csv");
        Assert(playersTable.Order.Count >= 10, $"Expected >= 10 vanilla players, got {playersTable.Order.Count}");
    }

    private static void TestMeshIndexBounds()
    {
        static byte[] Mesh(ushort last, int baseVertex)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            void Ints(params int[] values) { foreach (int v in values) w.Write(v); }
            Ints(0, 1, 0, 3, 0, baseVertex); // no name, one submesh of one triangle
            w.Write(new byte[32]);
            Ints(0, 0, 0, 0, 0, 0, 0, 0, 0); // no blend shapes, bones or bind poses
            Ints(0, 0, 6); // uncompressed, 16-bit indices
            foreach (ushort i in new ushort[] { 0, 1, last, 0 }) w.Write(i);
            Ints(3, 1, 3 << 24, 36); // three vertices with one float3 channel
            w.Write(new byte[36]);
            return ms.ToArray();
        }
        static bool Rejected(byte[] mesh)
        {
            try { UnityMeshReader.ParseMeshObject(mesh); return false; }
            catch (InvalidDataException) { return true; }
        }

        if (UnityMeshReader.ParseMeshObject(Mesh(2, 0)).Vertices.Length != 3) throw new Exception("The valid mesh must load.");
        if (!Rejected(Mesh(3, 0))) throw new Exception("Index 3 of 3 vertices must be rejected.");
        if (!Rejected(Mesh(2, 1)) || !Rejected(Mesh(2, int.MaxValue))) throw new Exception("The base vertex must be checked too.");
        if (!Rejected(Mesh(2, 0)[..60])) throw new Exception("A truncated mesh must be rejected.");
    }

    private static void TestCompressedMesh()
    {
        // A unit square in the XY plane, facing +Z or -Z, quantized to 7 bits so the packed arrays need padding.
        float[] positions = { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0 };
        float[] uvs = { 0, 0, 1, 0, 1, 1, 0, 1 };
        float[] normalXy = { 0, 0, 0, 0, 0, 0, 0, 0 };
        int[] normalSigns = { 1, 0, 1, 0 };
        int[] triangles = { 0, 1, 2, 0, 2, 3 };

        static byte[] Pack(uint[] values, int bits)
        {
            var data = new byte[(values.Length * bits + 7) / 8];
            for (int i = 0; i < values.Length; i++)
                for (int b = 0; b < bits; b++)
                    if ((values[i] >> b & 1) != 0) data[(i * bits + b) / 8] |= (byte)(1 << ((i * bits + b) % 8));
            return data;
        }
        byte[] Mesh(int lastIndex, int submeshIndices = 6)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            void Ints(params int[] values) { foreach (int v in values) w.Write(v); }
            void Align() { while (ms.Position % 4 != 0) w.Write((byte)0); }
            void Vector(uint[] values, int bits)
            {
                byte[] data = Pack(values, bits);
                w.Write(data.Length);
                w.Write(data);
                Align();
                w.Write((byte)bits);
                Align();
            }
            void Floats(float[] values, float start, float range, int bits)
            {
                w.Write(values.Length);
                w.Write(range);
                w.Write(start);
                uint max = (1u << bits) - 1;
                Vector(values.Select(v => range == 0 ? 0u : (uint)MathF.Round((v - start) / range * max)).ToArray(), bits);
            }
            void Integers(int[] values, int bits)
            {
                w.Write(values.Length);
                Vector(values.Select(v => (uint)v).ToArray(), bits);
            }
            Ints(0, 1, 0, submeshIndices, 0, 0); // no name, one submesh (normally two triangles)
            w.Write(new byte[32]);
            Ints(0, 0, 0, 0, 0, 0, 0, 0, 0); // no blend shapes, bones or bind poses
            Ints(2, 0, 0); // compressed, 16-bit indices, empty index buffer
            Ints(0, 0, 0); // no vertex data
            Floats(positions, -1f, 2f, 7);
            Floats(uvs, 0f, 1f, 7);
            Floats(normalXy, 0f, 0f, 0);
            Floats(Array.Empty<float>(), 0f, 0f, 0); // tangents
            Integers(Array.Empty<int>(), 0); // weights
            Integers(normalSigns, 1);
            Integers(Array.Empty<int>(), 0); // tangent signs
            Floats(Array.Empty<float>(), 0f, 0f, 0); // colours
            Integers(Array.Empty<int>(), 0); // bone indices
            Integers(triangles.Take(5).Append(lastIndex).ToArray(), 3);
            w.Write(4 | 1); // first texture channel present, two components
            return ms.ToArray();
        }

        var mesh = UnityMeshReader.ParseMeshObject(Mesh(3));
        Assert(mesh.Vertices.Length == 4 && mesh.Indices.SequenceEqual(triangles), "compressed geometry");
        for (int i = 0; i < 12; i++)
        {
            float got = new[] { mesh.Vertices[i / 3].X, mesh.Vertices[i / 3].Y, mesh.Vertices[i / 3].Z }[i % 3];
            Assert(MathF.Abs(got - positions[i]) < 0.01f, $"position component {i}: {got}");
        }
        Assert(mesh.Normals.Select(n => n.Z).SequenceEqual(new[] { 1f, -1f, 1f, -1f }), "normal signs");
        Assert(mesh.Uvs is { } uv && uv.Select((t, i) => MathF.Abs(t.X - uvs[2 * i]) + MathF.Abs(t.Y - uvs[2 * i + 1])).Max() < 0.01f, "texture coordinates");
        Assert(mesh.SubMeshes is { Count: 1 } subs && subs[0] == new UnitySubMesh(0, 6), "submesh");
        try
        {
            UnityMeshReader.ParseMeshObject(Mesh(4));
            throw new Exception("Index 4 of 4 vertices must be rejected.");
        }
        catch (InvalidDataException) { }
        // Packed indices no submesh draws are dropped rather than handed to the renderer unchecked.
        var partial = UnityMeshReader.ParseMeshObject(Mesh(7, submeshIndices: 3));
        Assert(partial.Indices.SequenceEqual(triangles.Take(3)) && partial.SubMeshes[0] == new UnitySubMesh(0, 3), "unreferenced indices dropped");
        try
        {
            UnityMeshReader.ParseMeshObject(Mesh(3, submeshIndices: 9));
            throw new Exception("A submesh reaching past the packed indices must be rejected.");
        }
        catch (InvalidDataException) { }
        try
        {
            UnityMeshReader.ParseMeshObject(Mesh(3)[..140]);
            throw new Exception("A truncated compressed mesh must be rejected.");
        }
        catch (InvalidDataException) { }
    }

    private static void TestRealMeshImportIfPresent()
    {
        string resPath = Path.Combine(
            UadInstallLocator.DefaultSteamPath,
            "Ultimate Admiral Dreadnoughts_Data",
            "resources.assets");
        if (!File.Exists(resPath)) return;

        using var reader = UnityAssetsReader.Open(resPath);
        Assert(reader.Meshes.Count >= 1000, $"Expected >= 1,000 meshes in resources.assets, got {reader.Meshes.Count}");

        var unreadable = reader.Meshes.Where(m =>
        {
            try { reader.ReadMesh(m); return false; }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) { return true; }
        }).Select(m => m.Name).ToList();
        Assert(unreadable.Count == 0, $"{unreadable.Count} meshes could not be read, such as {string.Join(", ", unreadable.Take(5))}");

        var hullEntries = reader.FindMeshes("Hull", maxResults: 10);
        Assert(hullEntries.Count > 0, "Expected at least one Hull mesh in resources.assets");

        UnityMeshData? decoded = null;
        foreach (var entry in hullEntries)
        {
            try
            {
                var cand = reader.ReadMesh(entry).ToGodotSpace();
                if (cand.Vertices.Length > 0 && cand.Indices.Length >= 3)
                {
                    decoded = cand;
                    break;
                }
            }
            catch (NotSupportedException)
            {
                // Skip compressed meshes in this smoke loop
            }
        }
        Assert(decoded is not null, "Failed to decode any uncompressed UAD Hull mesh from resources.assets");
        Assert(decoded!.Vertices.Length > 10 && decoded.Indices.Length >= 30,
            $"Unexpectedly small hull mesh: {decoded.Vertices.Length} verts, {decoded.Indices.Length} indices");
    }

    private static void TestVanillaDataLoaderIfPresent()
    {
        if (!File.Exists(Path.Combine(UadInstallLocator.DefaultSteamPath, "Ultimate Admiral Dreadnoughts_Data", "resources.assets")))
        {
            return;
        }
        var data = VanillaAssetsDataLoader.LoadFromInstall(UadInstallLocator.DefaultSteamPath);
        Assert(data.Tables.Count >= 25, $"Expected >= 25 vanilla tables, got {data.Tables.Count}");
        Assert(data.Params.Count >= 500, $"Expected >= 500 vanilla params, got {data.Params.Count}");
        // The campaign map tables ship in the same resources file; a campaign needs both.
        foreach (string map in new[] { "provinces", "ports" })
        {
            var table = data.GetTable(map);
            Assert(table is not null && table.Rows.Count >= 300, $"Expected the {map} table, got {table?.Rows.Count ?? 0} rows");
            Assert(table!.Rows.Keys.All(key => key.Length > 0 && !key.StartsWith('#') && !key.StartsWith('@')), $"{map} has a header or comment row");
            Assert(!table.Rows.ContainsKey("default"), $"{map} kept its defaults row as a table row");
        }
    }

    private static void TestModularHullAssembler()
    {
        // Synthetic 3-section Z-stitching test
        var stern = new UnityMeshData("S", new[] { new Vec3(-2, 0, -10), new Vec3(2, 4, 0) }, Array.Empty<Vec3>(), new[] { 0, 1, 0 });
        var mid = new UnityMeshData("M", new[] { new Vec3(-2, 0, -5), new Vec3(2, 4, 5) }, Array.Empty<Vec3>(), new[] { 0, 1, 0 });
        var bow = new UnityMeshData("B", new[] { new Vec3(-2, 0, 0), new Vec3(2, 4, 12) }, Array.Empty<Vec3>(), new[] { 0, 1, 0 });

        var assembled = ModularHullAssembler.StitchSections("Demo", stern, new[] { mid }, bow, midsectionCount: 2);
        Assert(assembled.Sections.Count == 4, $"Expected 4 sections (stern+2mid+bow), got {assembled.Sections.Count}");
        // Total length: 10 (stern) + 10 (mid1) + 10 (mid2) + 12 (bow) = 42
        Assert(Math.Abs(assembled.Size.Z - 42f) < 1e-3f, $"Expected stitched length 42, got {assembled.Size.Z}");

        // Real Steam resources.assets check (auto-skipped in CI)
        string resPath = Path.Combine(
            UadInstallLocator.DefaultSteamPath,
            "Ultimate Admiral Dreadnoughts_Data",
            "resources.assets");
        if (!File.Exists(resPath)) return;

        using var reader = UnityAssetsReader.Open(resPath);
        var catalog = reader.IndexDeckComponents();
        foreach (var kind in Enum.GetValues<DeckComponentKind>())
        {
            int count = catalog.Components.Count(c => c.Kind == kind);
            Console.WriteLine($"{kind}: {count} candidate meshes");
        }
        var families = ModularHullAssembler.DiscoverFamilies(reader.Meshes);
        Assert(families.Count >= 20, $"Expected >= 20 modular hull families, got {families.Count}");
        var hood = families.FirstOrDefault(f => f.Name.Equals("Hood", StringComparison.OrdinalIgnoreCase)) ?? families[0];
        var realShip = ModularHullAssembler.Assemble(reader, hood, midsectionCount: 2);
        Assert(realShip.Sections.Count == 4, "Real assembled ship must have 4 sections");
        Assert(realShip.Size.Z > 40f, $"Expected realistic warship length > 40m, got {realShip.Size.Z:F1}m");
    }
}
