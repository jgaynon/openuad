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
/// Vanilla-battle parity checks driven by locally supplied runtime captures under
/// <c>testdata/battle-probe/captures</c> (game runtime data, supplied out-of-tree).
/// The checks skip cleanly when the captures are absent.
/// </summary>
internal static class BattleCaptureParityTests
{
    private const string NewCapture = "2026-12-17-britain-bc-repulse-vs-germany-bb-schlesien-8km-result";

    public static IEnumerable<(string Name, Action Body)> All()
    {
        yield return ("BattleCaptureParity: captured battles match documented baselines", CapturedBattleBaselines);
        yield return ("BattleCaptureParity: damaging hits match GunDamage stats and skew bounds", RepulseVsSchlesienGunDamage);
        yield return ("BattleCaptureParity: fractional-caliber DamageMod matches captured gun values", FractionalCaliberDamageMod);
        yield return ("BattleCaptureParity: component technologies match captured weapon bonuses", ComponentWeaponBonuses);
    }

    private static void CapturedBattleBaselines()
    {
        CheckBaseline("2026-12-17-britain-bc-vs-germany-bb-8km", "Pallas", 95, 18347.11, true,
            "Kaiserin", 41, 44157.02, true, logHits: 74, partial: 46, penetration: 10, over: 18);
        CheckBaseline("2026-12-17-britain-bc-vs-germany-bb-8km-result", "Audacious", 222, 5303.17, false,
            "Friedrich der Grosse", 23, 28400.76, true, logHits: 139, partial: 131, penetration: 5, over: 3);
        CheckBaseline(NewCapture, "Repulse", 101, 4992.53, false,
            "Schlesien", 878, 75873.23, true, logHits: 641, partial: 612, penetration: 12, over: 17);
        CheckBaseline("2026-12-17-britain-bb-vs-germany-bb-8km-420s", "Renown", 433, 38115.18, true,
            "Deutschland", 726, 12675.41, true, logHits: 519, partial: 499, penetration: 5, over: 15);
        // Two destroyers against a light cruiser: thin armour makes over-penetrations dominate.
        CheckBaseline("2026-12-17-britain-dd2-vs-germany-cl1-6km", "Mastiff", 51, 4295.42, false,
            "Berlin", 271, 74614.24, true, logHits: 211, partial: 63, penetration: 21, over: 127);
    }

    private static void CheckBaseline(string captureName, string first, int firstHits, double firstDamage, bool alive,
        string second, int secondHits, double secondDamage, bool secondAlive, int logHits, int partial, int penetration, int over)
    {
        string? capture = FindCapture(captureName);
        if (capture is null) return; // Local captures are optional, like the real-DIP tests.

        using var finalDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(capture, "final.json")));
        var firstFinal = FinalShip(finalDoc, first);
        var secondFinal = FinalShip(finalDoc, second);
        Assert(firstFinal.GetProperty("isAlive").GetBoolean() == alive, $"{captureName}: {first} alive");
        Assert(secondFinal.GetProperty("isAlive").GetBoolean() == secondAlive, $"{captureName}: {second} alive");
        var firstDealt = firstFinal.GetProperty("dealt").GetProperty("all");
        var secondDealt = secondFinal.GetProperty("dealt").GetProperty("all");
        Assert(firstDealt.GetProperty("hits").GetInt32() == firstHits, $"{captureName}: {first} hits");
        Assert(secondDealt.GetProperty("hits").GetInt32() == secondHits, $"{captureName}: {second} hits");
        Close(firstDealt.GetProperty("damage").GetDouble(), firstDamage, 1e-4, $"{captureName}: {first} damage");
        Close(secondDealt.GetProperty("damage").GetDouble(), secondDamage, 1e-4, $"{captureName}: {second} damage");

        var (hits, uniqueLines) = ParseLogHits(Path.Combine(capture, "probe.jsonl"));
        Assert(uniqueLines == logHits, $"{captureName}: expected {logHits} unique damaging log lines, got {uniqueLines}");
        Assert(hits.Count(h => h.Result == "Partial Pen") == partial, $"{captureName}: partial count");
        Assert(hits.Count(h => h.Result == "Penetration") == penetration, $"{captureName}: penetration count");
        Assert(hits.Count(h => h.Result == "Over-Pen") == over, $"{captureName}: over-penetration count");
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    private static void Close(double actual, double expected, double relTol, string msg)
    {
        double tol = relTol * Math.Max(1.0, Math.Abs(expected));
        if (Math.Abs(actual - expected) > tol)
            throw new Exception($"{msg}: expected {expected}, got {actual}");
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

    private static void RepulseVsSchlesienGunDamage()
    {
        string? capture = FindCapture(NewCapture);
        if (capture is null) return; // Local captures are optional, like the real-DIP tests.

        using var shipsDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(capture, "ships.json")));
        using var finalDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(capture, "final.json")));
        var ships = new Dictionary<string, JsonElement>();
        var byType = new Dictionary<string, JsonElement>();
        foreach (var ship in shipsDoc.RootElement.GetProperty("ships").EnumerateArray())
        {
            if (ship.GetProperty("isDesign").GetBoolean()) continue;
            string name = ship.GetProperty("name").GetString()!;
            ships[name] = ship;
            byType[ship.GetProperty("shipTypeUi").GetString()!] = ship;
        }
        var repulse = ships["Repulse"];
        var schlesien = ships["Schlesien"];
        var bc = byType["BC"];
        var bb = byType["BB"];

        // Exact runtime multipliers: attacker's shell/tech bonus on the gun part, attacker's
        // grade/barrel DamageMod, and the target's defensive "gun_damage" (Gun Damage Received).
        Close(repulse.GetProperty("statEffects").GetProperty("gun_damage").GetSingle(), 0.745297, 1e-5, "Repulse gun_damage received");
        Close(schlesien.GetProperty("statEffects").GetProperty("gun_damage").GetSingle(), 0.290374, 1e-5, "Schlesien gun_damage received");
        Close(GunPart(repulse, 15f).GetProperty("weaponDamageCrude").GetSingle(), 11.07806, 1e-5, "Repulse 15in DamageMod");
        Close(GunPart(repulse, 15f).GetProperty("weaponDamageBonus").GetSingle(), 1.225, 1e-5, "Repulse weapon bonus");
        Close(GunPart(schlesien, 14f).GetProperty("weaponDamageCrude").GetSingle(), 8.14978, 1e-5, "Schlesien 14in DamageMod");
        Close(GunPart(schlesien, 14f).GetProperty("weaponDamageBonus").GetSingle(), 1.125, 1e-5, "Schlesien weapon bonus");

        var parameters = new ParamStore(new Dictionary<string, string>
        {
            ["section_damage_gun"] = "1035",
            ["ap_damage_mod"] = "1",
            ["he_damage_mod"] = "1.66",
        });
        var rules = new BattleRules(parameters, new PenetrationTable(new[]
        {
            new PenetrationRow(1f, Enumerable.Repeat(1f, 11).ToArray(), Enumerable.Repeat(1f, 9).ToArray()),
        }));
        var targetType = new ShipTypeSpec("bc", "BC", 4f, 3f, 0.00002f, 1e-16f, 0f, 0f, 0f)
        {
            GunDamageTaken = 0.075f, // shipTypes.param gun_damage(-92.5)
        };

        var (hits, damageLogLines) = ParseLogHits(Path.Combine(capture, "probe.jsonl"));
        Assert(damageLogLines == 641, $"Expected 641 unique damaging log lines, got {damageLogLines}");

        // Schlesien's 14.2" full penetrations into Repulse's belt.
        var gun14 = new GunSpec("14", 14f, GunPart(schlesien, 14f).GetProperty("weaponDamageCrude").GetSingle(), 1f, 1f);
        float wb14 = GunPart(schlesien, 14f).GetProperty("weaponDamageBonus").GetSingle();
        float repulseGunDamage = repulse.GetProperty("statEffects").GetProperty("gun_damage").GetSingle();
        float center14 = rules.GunDamage(gun14, ShellType.AP, targetType, wb14, repulseGunDamage);
        Close(center14, 530.4316, 1e-4, "captured 14in normal-hit center");

        float scaleRepulse = BattleRules.HitScale(repulse.GetProperty("tonnage").GetSingle());
        var ratios = new List<float>();
        foreach (var hit in hits)
        {
            if (hit.AttackerType != "BB" || hit.TargetType != "BC" || hit.Result != "Penetration") continue;
            Assert(Math.Abs(hit.CaliberInch - 14.2f) < 0.05f, $"Unexpected penetrating caliber {hit.CaliberInch}");
            // Damage = center * Skewed(...) * hitScale, with the game's skew support roughly [-0.2, 9.5].
            float ratio = hit.Damage / scaleRepulse / center14;
            Assert(ratio > 0.1f && ratio < 9.8f, $"Observed skew ratio {ratio:F2} outside game support");
            ratios.Add(ratio);
        }
        Assert(ratios.Count == 10, $"Expected 10 logged 14.2in full penetrations, got {ratios.Count}");
        double mean = ratios.Sum() / ratios.Count;
        Assert(mean > 2.6 && mean < 4.7, $"Captured normal-hit skew mean {mean:F2} is outside the expected range");

        // Repulse's 15.2" and 6.1" full penetrations into Schlesien.
        var gun15 = new GunSpec("15", 15f, GunPart(repulse, 15f).GetProperty("weaponDamageCrude").GetSingle(), 1f, 1f);
        float wb15 = GunPart(repulse, 15f).GetProperty("weaponDamageBonus").GetSingle();
        float schlesienGunDamage = schlesien.GetProperty("statEffects").GetProperty("gun_damage").GetSingle();
        var bbType = new ShipTypeSpec("bb", "BB", 4f, 3f, 0.00002f, 1e-16f, 0f, 0f, 0f) { GunDamageTaken = 0.075f };
        float center15 = rules.GunDamage(gun15, ShellType.AP, bbType, wb15, schlesienGunDamage);
        Close(center15, 305.8857, 1e-4, "captured 15in normal-hit center");
        float scaleSchlesien = BattleRules.HitScale(schlesien.GetProperty("tonnage").GetSingle());
        int repulseNormal = 0;
        foreach (var hit in hits)
        {
            if (hit.AttackerType != "BC" || hit.TargetType != "BB" || hit.Result != "Penetration") continue;
            repulseNormal++;
            float ratio = hit.Damage / scaleSchlesien / center15;
            Assert(ratio > 0.1f && ratio < 9.8f, $"Observed BC skew ratio {ratio:F2} outside game support");
        }
        Assert(repulseNormal == 2, $"Expected 2 logged BC full penetrations, got {repulseNormal}");

        // Capture aggregate integrity: final weapon statistics vs log categories.
        var finalSchlesien = FinalShip(finalDoc, "Schlesien");
        var finalRepulse = FinalShip(finalDoc, "Repulse");
        Assert(finalSchlesien.GetProperty("dealt").GetProperty("all").GetProperty("hits").GetInt32() == 878, "Schlesien dealt hits");
        Assert(finalRepulse.GetProperty("dealt").GetProperty("all").GetProperty("hits").GetInt32() == 101, "Repulse dealt hits");
        Close(finalSchlesien.GetProperty("dealt").GetProperty("all").GetProperty("damage").GetDouble(), 75873.23, 1e-5, "Schlesien dealt damage");
        Close(finalRepulse.GetProperty("dealt").GetProperty("all").GetProperty("damage").GetDouble(), 4992.53, 1e-5, "Repulse dealt damage");
    }

    private static void FractionalCaliberDamageMod()
    {
        var data = LoadVanillaTables();
        if (data is null) return;
        var catalog = ShipCatalog.FromGameData(data);
        (string Id, float Caliber, float Expected)[] cases =
        {
            // From the Repulse vs Schlesien capture: the turret caliber rounded to 0.1 inch.
            ("15", 15.2f, 11.07806f),
            ("14", 14.2f, 8.14978f),
            ("6", 6.1f, 1.029675f),
            ("7", 7.6f, 1.5265f),
            ("3", 3.5f, 0.41125f),
            ("4", 4.4f, 0.612f),
            // From the BB vs BB capture: exact calibre values in mm / 25.4.
            ("14", 358.54f / 25.4f, 7.92489f),
            ("3", 96.32f / 25.4f, 0.457f),
            ("2", 38.3f / 25.4f, 0.162188f),
            ("4", 104.54f / 25.4f, 0.528f),
            ("5", 132.08f / 25.4f, 0.835f),
            ("8", 203f / 25.4f, 1.7f),
            ("16", 406f / 25.4f, 14.948f),
        };
        foreach (var (id, caliber, expected) in cases)
        {
            Assert(catalog.Guns.TryGetValue(id, out var gun), $"Missing gun row {id}");
            float actual = catalog.ResolveDamageMod(gun!, caliber);
            Close(actual, expected, 1e-5, $"DamageMod {id}in at {caliber}in");
            Close(catalog.ResolveDamageMod(gun!, gun!.CaliberInch), gun.DamageMod, 1e-6, $"integer caliber {id}in");
        }
    }

    private static void ComponentWeaponBonuses()
    {
        var data = LoadVanillaTables();
        if (data is null) return;
        string? capture = FindCapture(NewCapture);
        if (capture is null) return;
        var catalog = ShipCatalog.FromGameData(data);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(capture, "ships.json")));
        foreach (var ship in doc.RootElement.GetProperty("ships").EnumerateArray())
        {
            if (ship.GetProperty("isDesign").GetBoolean()) continue;
            string name = ship.GetProperty("name").GetString()!;
            var components = ship.GetProperty("components").EnumerateObject()
                .Select(p => p.Value.GetProperty("name").GetString()!)
                .ToArray();
            float bonus = DesignTech.WeaponDamageBonusFor(data, components);
            float expected = name == "Repulse" ? 1.225f : 1.125f;
            Close(bonus, expected, 1e-5, $"{name} component weapon bonus");
        }
        // Year-only approximation picks a plausible component technology per component type.
        Close(DesignTech.ForYear(data, 1920).WeaponDamageBonus, 1.225f, 1e-5, "1920 year weapon bonus");
        Close(DesignTech.ForYear(data, 1913).WeaponDamageBonus, 1.20f, 1e-5, "1913 year weapon bonus");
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
                if (File.Exists(Path.Combine(cand, "guns.csv")) && File.Exists(Path.Combine(cand, "technologies.csv")))
                    return ModOverlayLoader.Load(cand, Array.Empty<ModLayerSpec>());
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        return null;
    }

    private static JsonElement GunPart(JsonElement ship, float caliber)
    {
        foreach (var part in ship.GetProperty("parts").EnumerateArray())
        {
            if (!part.GetProperty("isGun").GetBoolean()) continue;
            if (Math.Abs(part.GetProperty("caliberInch").GetSingle() - caliber) < 0.05f) return part;
        }
        throw new Exception($"No gun part of caliber {caliber}");
    }

    private static JsonElement FinalShip(JsonDocument doc, string name)
    {
        foreach (var ship in doc.RootElement.GetProperty("finalShips").EnumerateArray())
        {
            if (ship.GetProperty("isDesign").GetBoolean()) continue;
            if (ship.GetProperty("name").GetString() == name) return ship;
        }
        throw new Exception($"Final ship {name} not found");
    }

    private static (List<LogHit> Hits, int UniqueDamageLines) ParseLogHits(string probePath)
    {
        var hits = new List<LogHit>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in File.ReadLines(probePath))
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.GetProperty("kind").GetString() != "log") continue;
            var data = root.GetProperty("data");
            string line = data.GetProperty("line").GetString()!;
            if (!seen.Add(line)) continue;
            var m = System.Text.RegularExpressions.Regex.Match(StripTags(line),
                @" (BC|BB|CA|CL|DD|TB) ([0-9.]+)"" hits (BC|BB|CA|CL|DD|TB), (.+?) (Partial Pen|Penetration|Over-Pen), ([0-9.]+) dmg");
            if (!m.Success) continue;
            hits.Add(new LogHit(
                data.GetProperty("t").GetSingle(), m.Groups[1].Value, float.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture),
                m.Groups[3].Value, m.Groups[4].Value.Trim(), m.Groups[5].Value,
                float.Parse(m.Groups[6].Value, System.Globalization.CultureInfo.InvariantCulture)));
        }
        return (hits, hits.Count);
    }

    private static string StripTags(string value) => System.Text.RegularExpressions.Regex.Replace(value, "<[^>]+>", "");

    private sealed record LogHit(float Time, string AttackerType, float CaliberInch, string TargetType, string Zone,
        string Result, float Damage);
}
