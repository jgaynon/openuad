using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

/// <summary>
/// Replays a complete vanilla capture through <see cref="BattleSimulation"/> using the captured ships'
/// own tonnage, armour, guns, grades and multipliers. The capture does not record gun mount positions or
/// aiming, so the replay uses a close-range broadside and compares orders of magnitude.
/// </summary>
internal static class BattleReplayTests
{
    private const string RepulseCapture = "2026-12-17-britain-bc-repulse-vs-germany-bb-schlesien-8km-result";
    private const string BbCapture = "2026-12-17-britain-bb-vs-germany-bb-8km-420s";
    private const string PositionsCapture = "2026-12-17-britain-bc-vs-germany-bb-8km-positions";

    public static IEnumerable<(string Name, Action Body)> All()
    {
        // Captured: Repulse 101 hits / 4,993 dmg (partial 59, normal 2, over 2, ricochet 4, none 33);
        // Schlesien 878 hits / 75,873 dmg (partial 822, normal 10, over 15, ricochet 19, none 11).
        yield return ("BattleReplay: captured Repulse vs Schlesien runs through the simulation", () => Replay(RepulseCapture, "Repulse", "Schlesien", 2000f,
            partialA: 0.59f, partialB: 0.94f));
        // Captured after 1857 s: Renown 433 hits / 38,115 dmg; Deutschland 726 hits / 12,675 dmg; both afloat.
        yield return ("BattleReplay: captured Renown vs Deutschland runs through the simulation", () => Replay(BbCapture, "Renown", "Deutschland", 4000f,
            partialA: 0.65f, partialB: 0.94f));
        yield return ("BattleReplay: recorded tracks drive the captured Repulse vs Schlesien geometry",
            () => TrackedReplay(RepulseCapture, "Repulse", "Schlesien"));
    }

    private static void Replay(string captureName, string firstName, string secondName, float distance, float partialA, float partialB, ulong seed = 12345)
    {
        string? capture = FindCapture(captureName);
        var data = LoadVanillaTables();
        if (capture is null || data is null) return; // Local artifacts only.

        var catalog = ShipCatalog.FromGameData(data);
        var rules = new BattleRules(data.Params, PenetrationTable.FromGameData(data));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(capture, "ships.json")));
        var root = doc.RootElement.GetProperty("ships").EnumerateArray()
            .Where(s => !s.GetProperty("isDesign").GetBoolean()).ToList();
        var firstShip = root.First(s => s.GetProperty("name").GetString() == firstName);
        var secondShip = root.First(s => s.GetProperty("name").GetString() == secondName);

        var firstSpec = BuildSpec(firstShip, 0, catalog);
        var secondSpec = BuildSpec(secondShip, 1, catalog);

        var sim = new BattleSimulation(rules, seed) { AutoOrders = false };
        var first = sim.AddShip(firstSpec, 0f, 0f, 90f, 12f);
        var second = sim.AddShip(secondSpec, distance, 0f, 90f, 12f);
        foreach (var ship in new[] { first, second })
        {
            ship.OrderedHeading = 90f;
            ship.OrderedSpeedKnots = 12f;
        }

        var tally = new[] { new Tally(), new Tally() };
        float sunkAt = 0f;
        string? sunkShip = null;
        while (sim.Winner is null && sim.Time < 1800f)
        {
            foreach (var e in sim.NextTick())
            {
                if (e.Kind == BattleEventKind.Hit && e.Source is not null && e.Result is { } result)
                    tally[e.Source.Id == first.Id ? 0 : 1].Add(e.Damage, result);
                else if (e.Kind == BattleEventKind.FireStarted)
                    tally[e.Ship?.Id == first.Id ? 0 : 1].Fires++;
                else if (e.Kind == BattleEventKind.FloodingStarted)
                    tally[e.Ship?.Id == first.Id ? 0 : 1].Floods++;
                else if (e.Kind == BattleEventKind.Sunk)
                {
                    sunkAt = e.Time;
                    sunkShip = e.Ship?.Spec.Name;
                }
            }
        }
        Console.WriteLine($"REPLAY {captureName}: t={sim.Time:F0}s winner={sim.Winner} sunk={sunkShip}@{sunkAt:F0}s");
        Console.WriteLine($"  {firstName,-12} {tally[0]}");
        Console.WriteLine($"  {secondName,-12} {tally[1]}");

        // Absolute counts depend on the replay's simplified positioning and gunnery, so compare the
        // composition of hits instead: the game is dominated by partial penetrations.
        Assert(tally[0].Hits > 20 && tally[1].Hits > 20, "both ships must land hits");
        Assert(tally[0].Damage > 500 && tally[1].Damage > 500, "both ships must do damage");
        void Shares(Tally t, float capturedPartial, string who)
        {
            // The captured battles are overwhelmingly partial penetrations (Repulse 59%, Schlesien
            // 94%, Renown 65%, Deutschland 94% of all hits). The exact share depends on geometry
            // that the replay does not reproduce, so only the dominance is asserted.
            float share = (float)t.Partial / t.Hits;
            Console.WriteLine($"  {who}: partial share {share:P0} (captured {capturedPartial:P0})");
            Assert(share >= 0.5f, $"{who}: only {share:P0} partial penetrations, the capture is dominated by them");
            float penetrating = (float)(t.Pen + t.Over) / t.Hits;
            Assert(penetrating <= 0.3f, $"{who}: {penetrating:P0} full/over penetrations, the capture has a few percent");
        }
        Shares(tally[0], partialA, firstName);
        Shares(tally[1], partialB, secondName);
        // A captured timeout battle has no winner; a decisive one does.
        Assert(sim.Winner is not null || sim.Ships.All(s => !s.IsSunk), "a timeout replay must leave both ships afloat");
    }

    /// <summary>
    /// Replays a capture with the recorded ship tracks: each tick both ships are placed where the capture
    /// had them, so ranges, bearings and obliquity match. Only the gunnery model differs.
    /// </summary>
    private static void TrackedReplay(string captureName, string firstName, string secondName)
    {
        string? capture = FindCapture(captureName);
        var data = LoadVanillaTables();
        if (capture is null || data is null) return; // Local artifacts only.
        string samplesPath = Path.Combine(capture, "samples.jsonl");
        if (!File.Exists(samplesPath)) return;

        var catalog = ShipCatalog.FromGameData(data);
        var rules = new BattleRules(data.Params, PenetrationTable.FromGameData(data));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(capture, "ships.json")));
        var root = doc.RootElement.GetProperty("ships").EnumerateArray()
            .Where(s => !s.GetProperty("isDesign").GetBoolean()).ToList();
        var firstJson = root.First(s => s.GetProperty("name").GetString() == firstName);
        var secondJson = root.First(s => s.GetProperty("name").GetString() == secondName);
        var tracks = LoadTracks(samplesPath);
        if (!tracks.ContainsKey(firstName) || !tracks.ContainsKey(secondName)) return;

        var sim = new BattleSimulation(rules, 4242) { AutoOrders = false };
        var first = sim.AddShip(BuildSpec(firstJson, 0, catalog), 0f, 0f, 0f, 0f);
        var second = sim.AddShip(BuildSpec(secondJson, 1, catalog), 0f, 0f, 0f, 0f);
        foreach (var ship in new[] { first, second }) ship.OrderedSpeedKnots = 0f;

        float end = MathF.Min(tracks[firstName][^1].T, MathF.Min(tracks[secondName][^1].T, 2400f));
        var tally = new[] { new Tally(), new Tally() };
        while (sim.Winner is null && sim.Time < end)
        {
            var (fx, fz, fh) = tracks[firstName].At(sim.Time);
            var (sx, sz, sh) = tracks[secondName].At(sim.Time);
            first.SetPose(fx, fz, fh);
            second.SetPose(sx, sz, sh);
            foreach (var e in sim.NextTick())
            {
                if (e.Kind == BattleEventKind.Hit && e.Source is not null && e.Result is { } result)
                    tally[e.Source.Id == first.Id ? 0 : 1].Add(e.Damage, result);
            }
        }
        Console.WriteLine($"TRACKED {captureName}: t={sim.Time:F0}s of {end:F0}s winner={sim.Winner}");
        Console.WriteLine($"  {firstName,-12} {tally[0]}");
        Console.WriteLine($"  {secondName,-12} {tally[1]}");
        // Captured: Repulse 101 hits / 4,993 dmg, Schlesien 878 hits / 75,873 dmg.
        Assert(tally[1].Hits is >= 150 and <= 2500, $"Schlesien hits {tally[1].Hits} are outside the captured 878 by more than an order of magnitude");
        Assert(tally[0].Hits is >= 5 and <= 600, $"Repulse hits {tally[0].Hits} are outside the captured 101 by more than an order of magnitude");
        Assert(tally[1].Damage is >= 5000 and <= 200000, $"Schlesien damage {tally[1].Damage:F0} is far from the captured 75,873");
        Assert(tally[1].Hits > 2f * tally[0].Hits, "the battleship lands far more hits than the battlecruiser");
        Assert(MathF.Abs(tally[1].PartialShare - 0.94f) <= 0.25f, $"Schlesien partial share {tally[1].PartialShare:P0} is far from the captured 94%");
        Assert(MathF.Abs(tally[0].PartialShare - 0.59f) <= 0.35f, $"Repulse partial share {tally[0].PartialShare:P0} is far from the captured 59%");
    }

    private sealed record TrackPoint(float T, float X, float Z, float H)
    {
        public static (float X, float Z, float H) Interpolate(IReadOnlyList<TrackPoint> points, float t)
        {
            if (t <= points[0].T) return (points[0].X, points[0].Z, points[0].H);
            if (t >= points[^1].T) return (points[^1].X, points[^1].Z, points[^1].H);
            int i = 1;
            while (i < points.Count && points[i].T < t) i++;
            var a = points[i - 1];
            var b = points[i];
            float u = b.T == a.T ? 0f : (t - a.T) / (b.T - a.T);
            float turn = ((b.H - a.H + 540f) % 360f) - 180f;
            return (a.X + (b.X - a.X) * u, a.Z + (b.Z - a.Z) * u, a.H + turn * u);
        }
    }

    private sealed class Track : List<TrackPoint>
    {
        public (float X, float Z, float H) At(float t) => TrackPoint.Interpolate(this, t);
    }

    private static Dictionary<string, Track> LoadTracks(string path)
    {
        var result = new Dictionary<string, Track>(StringComparer.Ordinal);
        foreach (string raw in File.ReadLines(path))
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            float t = root.GetProperty("t").GetSingle();
            foreach (var ship in root.GetProperty("ships").EnumerateArray())
            {
                string name = ship.GetProperty("name").GetString()!;
                var pos = ship.GetProperty("pos");
                var fwd = ship.GetProperty("forward");
                float heading = MathF.Atan2(fwd[0].GetSingle(), fwd[2].GetSingle()) * 180f / MathF.PI;
                if (!result.TryGetValue(name, out var track)) result[name] = track = new Track();
                track.Add(new TrackPoint(t, pos[0].GetSingle(), pos[2].GetSingle(), heading));
            }
        }
        return result;
    }

    private sealed class Tally
    {
        public int Hits, Pen, Partial, Over, Blocked, Ricochet, Fires, Floods;
        public double Damage;

        public void Add(float damage, HitResult result)
        {
            Hits++;
            Damage += damage;
            switch (result)
            {
                case HitResult.Penetration: Pen++; break;
                case HitResult.Partial: Partial++; break;
                case HitResult.OverPenetration: Over++; break;
                case HitResult.Blocked: Blocked++; break;
                case HitResult.Ricochet: Ricochet++; break;
            }
        }

        public float PartialShare => Hits == 0 ? 0f : (float)Partial / Hits;

        public override string ToString() =>
            $"hits={Hits} dmg={Damage:F0} pen={Pen} partial={Partial} over={Over} block={Blocked} rich={Ricochet} fires={Fires} floods={Floods}";
    }

    private static BattleShipSpec BuildSpec(JsonElement ship, int side, ShipCatalog catalog)
    {
        string name = ship.GetProperty("name").GetString()!;
        string typeId = ship.GetProperty("shipType").GetString()!;
        if (!catalog.ShipTypes.TryGetValue(typeId, out var type))
            throw new Exception($"Unknown ship type {typeId}");
        float tonnage = ship.GetProperty("tonnage").GetSingle();
        // Later captures record the real hull length and beam; earlier ones fall back to an estimate.
        float length = ship.TryGetProperty("hullLength", out var hl) && hl.GetSingle() > 10f ? hl.GetSingle() : 160f + tonnage / 1000f * 1.5f;
        float beam = ship.TryGetProperty("beam", out var bm) && MathF.Abs(bm.GetSingle()) > 1f ? MathF.Abs(bm.GetSingle()) : 20f + tonnage / 1000f * 0.15f;
        var armor = Armor(ship.GetProperty("armor"));
        var stats = ship.GetProperty("statEffects");
        float gunDamageReceived = stats.GetProperty("gun_damage").GetSingle();

        var gunParts = ship.GetProperty("parts").EnumerateArray()
            .Where(p => p.GetProperty("isGun").GetBoolean()).ToList();
        float maxCaliber = gunParts.Count == 0 ? 0f : gunParts.Max(p => p.GetProperty("caliberInch").GetSingle());
        var ammoByPartName = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var prop in ship.GetProperty("ammo").EnumerateObject())
        {
            if (prop.Value.TryGetProperty("all", out var all)) ammoByPartName[prop.Name] = all.GetSingle();
        }
        var mountCount = gunParts.GroupBy(p => p.GetProperty("name").GetString()!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var guns = new List<BattleGunSpec>();
        foreach (var part in gunParts)
        {
            string partName = part.GetProperty("name").GetString()!;
            string gunId = part.GetProperty("gunDataId").GetString()!;
            if (!catalog.Guns.TryGetValue(gunId, out var baseGun))
            {
                // Some casemate parts use a name whose gun row is keyed by rounded caliber.
                string fallbackKey = ((int)MathF.Round(part.GetProperty("caliberInch").GetSingle())).ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!catalog.Guns.TryGetValue(fallbackKey, out baseGun)) continue;
            }
            int grade = Math.Clamp(part.GetProperty("gunGrade").GetInt32(), 1, 5);
            int barrels = Math.Max(1, part.GetProperty("barrels").GetInt32());
            float totalAmmo = ammoByPartName.GetValueOrDefault(partName, 0f);
            int mounts = Math.Max(1, mountCount.GetValueOrDefault(partName, 1));
            int perBarrel = totalAmmo > 0f ? Math.Max(1, (int)MathF.Floor(totalAmmo / (mounts * barrels))) : baseGun.Ammo;
            var gun = baseGun with { DamageMod = part.GetProperty("weaponDamageCrude").GetSingle(), Ammo = perBarrel };
            float caliberInch = part.GetProperty("caliberInch").GetSingle();
            float z = SectionZ(part.GetProperty("section").GetString(), length);
            float x = 0f;
            if (part.TryGetProperty("pos", out var worldPos))
            {
                // The probe records world positions; convert to the ship-local metres the spec wants.
                var origin = ship.GetProperty("position");
                var forward = ship.GetProperty("forward");
                float fx = forward[0].GetSingle(), fz = forward[2].GetSingle();
                float dx = worldPos[0].GetSingle() - origin[0].GetSingle();
                float dz = worldPos[2].GetSingle() - origin[2].GetSingle();
                z = dx * fx + dz * fz;
                x = dx * fz - dz * fx;
            }
            float bonus = part.GetProperty("weaponDamageBonus").GetSingle();
            guns.Add(new BattleGunSpec(partName, gun, grade, barrels, MathF.Abs(caliberInch - maxCaliber) < 0.05f,
                x, z, 0f, 180f)
            {
                WeaponDamageBonus = bonus,
                ReloadSeconds = part.TryGetProperty("weaponReloadTime", out var reload) ? reload.GetSingle() : 0f,
            });
        }

        return new BattleShipSpec(name, side, type, tonnage, length, beam, 12f, armor, -0.3f * length, 0.3f * length, guns)
        {
            Survivability = 0.5f,
            GunDamageReceived = gunDamageReceived,
            RicochetChance = stats.TryGetProperty("ricochet_chance", out var rich) ? rich.GetSingle() : 1f,
            AntiFire = stats.TryGetProperty("anti_fire", out var af) ? af.GetSingle() : 1f,
            FloodingChance = stats.TryGetProperty("flooding_chance", out var fl) ? fl.GetSingle() : 1f,
            Accuracy = stats.TryGetProperty("accuracy", out var acc) ? acc.GetSingle() : 1f,
            HitSize = stats.TryGetProperty("hit_size", out var hs) ? hs.GetSingle() : 0f,
            Aim = stats.TryGetProperty("aim", out var aim) ? aim.GetSingle() : 1f,
        };
    }

    private static ArmorScheme Armor(JsonElement armor)
    {
        float Mm(string name, float fallback = 0f) => armor.TryGetProperty(name, out var v) ? v.GetSingle() : fallback;
        float Inches(float mm) => mm / 25.4f;
        return new ArmorScheme(
            BeltInches: Inches(Mm("Belt")),
            BeltExtendedInches: Inches((Mm("BeltBow") + Mm("BeltStern")) * 0.5f),
            DeckInches: Inches(Mm("Deck")),
            DeckExtendedInches: Inches((Mm("DeckBow") + Mm("DeckStern")) * 0.5f),
            ConningTowerInches: Inches(Mm("ConningTower")),
            SuperstructureInches: Inches(Mm("Superstructure")),
            TurretInches: Inches(Mm("TurretSide")),
            TurretTopInches: Inches(Mm("TurretTop")),
            BarbetteInches: Inches(Mm("Barbette")),
            SecondaryTurretInches: Inches(Mm("TurretSide")))
        {
            InnerBelt = ReadLayers("InnerBelt"),
            InnerDeck = ReadLayers("InnerDeck"),
        };

        InnerArmor ReadLayers(string zone) =>
            new(Inches(Mm(zone + "_1st")), Inches(Mm(zone + "_2nd")), Inches(Mm(zone + "_3rd")));
    }

    private static float SectionZ(string? section, float length)
    {
        if (string.IsNullOrEmpty(section)) return 0f;
        string[] parts = section.Split('_');
        int z = parts.Length == 0 ? 5 : int.TryParse(parts[^1], out int parsed) ? parsed : 5;
        float center = (((z - 1) + 0.5f) / 10f - 0.5f) * length;
        return center;
    }

    private static float HorizontalDistance(JsonElement a, JsonElement b)
    {
        var pa = a.GetProperty("position");
        var pb = b.GetProperty("position");
        float dx = pa[0].GetSingle() - pb[0].GetSingle();
        float dz = pa[2].GetSingle() - pb[2].GetSingle();
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    private static string? FindCapture(string name)
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            string cand = Path.Combine(dir, "testdata", "battle-probe", "captures", name);
            if (Directory.Exists(cand)) return cand;
            dir = Directory.GetParent(dir)?.FullName;
        }
        return null;
    }

    private static LoadedGameData? LoadVanillaTables()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            foreach (string rel in new[]
            {
                Path.Combine("testdata", "iso-base", "unused", "Default_Files", "UAD_Files"),
                Path.Combine("testdata", "iso-taf", "unused", "Default_Files", "UAD_Files"),
            })
            {
                string cand = Path.Combine(dir, rel);
                if (File.Exists(Path.Combine(cand, "guns.csv")) && File.Exists(Path.Combine(cand, "penetration.csv")))
                    return ModOverlayLoader.Load(cand, Array.Empty<ModLayerSpec>());
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        return null;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
