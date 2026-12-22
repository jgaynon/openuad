using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using OpenUad.Data;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Core;

/// <summary>Parses the game's <c>submarines</c>, <c>canals</c> and <c>missions</c> tables.</summary>
public static class P1Catalogs
{
    private static float Float(string text, float fallback = 0f) =>
        float.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) ? v : fallback;

    private static int Int(string text, int fallback = 0) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    private static bool Disabled(string enabled) => enabled.Trim() is "0" or "-1" or "false" or "False" or "f";

    private static IReadOnlySet<string> Tokens(string raw) =>
        (raw ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<SubmarineClassSpec> Submarines(LoadedGameData? data)
    {
        var result = new List<SubmarineClassSpec>();
        if (data?.GetTable("submarines") is not { } table) return result;
        foreach (string id in table.Order)
        {
            if (id == "default" || !table.Rows.TryGetValue(id, out var r)) continue;
            if (Disabled(r.GetValueOrDefault("enabled", ""))) continue;
            string name = r.GetValueOrDefault("nameUi", "").Trim();
            if (name.Length == 0 || name == "1") name = id;
            var param = PartParams.Parse(r.GetValueOrDefault("param", ""));
            result.Add(new SubmarineClassSpec(
                Id: id,
                Name: name.StartsWith('$') ? Prettify(id) : name,
                Tooltip: r.GetValueOrDefault("tooltipUi", "").Trim(),
                Type: r.GetValueOrDefault("type", "").Trim(),
                Displacement: Float(r.GetValueOrDefault("displacement", "")),
                Cost: Float(r.GetValueOrDefault("cost", "")),
                Crew: Float(r.GetValueOrDefault("crew", "")),
                Attack: Float(r.GetValueOrDefault("attack", "")),
                Stealth: Float(r.GetValueOrDefault("stealth", "")),
                RaidingPower: Float(r.GetValueOrDefault("raiding_power", r.GetValueOrDefault("raidingPower", ""))),
                HullStrength: Float(r.GetValueOrDefault("hull_strength", r.GetValueOrDefault("hullStrength", ""))),
                Speed: Float(r.GetValueOrDefault("speed", "")),
                RangeKm: Float(r.GetValueOrDefault("range", "")),
                Mines: Float(r.GetValueOrDefault("mines", "")),
                SpecialTypes: Tokens(string.Join(",", param.Calls("special_type").SelectMany(a => a))),
                Countries: Tokens(r.GetValueOrDefault("countries", ""))));
        }
        return result;
    }

    public static IReadOnlyList<CanalSpec> Canals(LoadedGameData? data)
    {
        var result = new List<CanalSpec>();
        if (data?.GetTable("canals") is not { } table) return result;
        foreach (string id in table.Order)
        {
            if (id == "default" || !table.Rows.TryGetValue(id, out var r)) continue;
            string name = r.GetValueOrDefault("nameUi", "").Trim();
            if (name.Length == 0 || name == "1") name = Prettify(id);
            result.Add(new CanalSpec(
                id,
                name.StartsWith('$') ? Prettify(id) : name,
                r.GetValueOrDefault("provinceId", "").Trim(),
                Int(r.GetValueOrDefault("availability_year", ""), 1890),
                Float(r.GetValueOrDefault("#longitude", "")),
                Float(r.GetValueOrDefault("#latitude", ""))));
        }
        return result;
    }

    public static IReadOnlyList<MissionSpec> Missions(LoadedGameData? data)
    {
        var result = new List<MissionSpec>();
        if (data?.GetTable("missions") is not { } table) return result;
        foreach (string id in table.Order)
        {
            if (id == "default" || !table.Rows.TryGetValue(id, out var r)) continue;
            if (Disabled(r.GetValueOrDefault("enabled", ""))) continue;
            string name = r.GetValueOrDefault("nameUi", "").Trim();
            if (name.Length == 0 || name == "1") name = Prettify(id);
            string enemyHulls = r.GetValueOrDefault("enemyHulls", "");
            string playerHulls = r.GetValueOrDefault("hulls", "");
            var choices = new[] { "ch1", "ch2", "ch3", "ch4" }
                .Select(c => r.GetValueOrDefault(c, "").Trim())
                .Where(c => c.Length > 0).ToArray();
            float time = ParseTimeMinutes(r.GetValueOrDefault("time", ""));
            result.Add(new MissionSpec(
                Id: id,
                Name: name.StartsWith('$') ? Prettify(name.Replace("$MissionData_Name_", "")) : name,
                Enabled: true,
                Playable: r.GetValueOrDefault("playable", "").Trim() is "1" or "true" or "True",
                Briefing: PrettifyMessage(r.GetValueOrDefault("goal", "")),
                DetailedBriefing: PrettifyMessage(r.GetValueOrDefault("desc", "")),
                TimeLimitMinutes: time,
                MoneyLimit: Float(r.GetValueOrDefault("money", "")),
                VictoryCondition: r.GetValueOrDefault("win", "").Trim(),
                AllowedHulls: playerHulls.Trim(),
                ShipLimit: Int(r.GetValueOrDefault("shipsLimit", ""), 0),
                AllyHulls: r.GetValueOrDefault("allyHulls", "").Trim(),
                PlayerYear: Int(r.GetValueOrDefault("year", ""), -1),
                EnemyHulls: enemyHulls.Trim(),
                EnemyYear: Int(r.GetValueOrDefault("enemyYear", ""), -1),
                Distance: Float(r.GetValueOrDefault("distance", ""), 4000f),
                Spread: Float(r.GetValueOrDefault("spread", ""), 500f),
                CustomParams: r.GetValueOrDefault("param", "").Trim(),
                Choices: choices)
            {
                Picture = r.GetValueOrDefault("image", "").Trim(),
                EnemyHullEntries = ParseHullEntries(enemyHulls),
                PlayerHullEntries = ParseHullEntries(playerHulls),
                EasyCaliberInches = Float(r.GetValueOrDefault("easyCaliber", ""), -1f),
                EasyArmorMm = Float(r.GetValueOrDefault("easyArmor", ""), -1f),
                EasySpeedKnots = Float(r.GetValueOrDefault("easySpeed", ""), -1f),
                EasyMoney = Float(r.GetValueOrDefault("easyMoney", ""), 0f),
                HardCaliberInches = Float(r.GetValueOrDefault("hardCaliber", ""), -1f),
                HardArmorMm = Float(r.GetValueOrDefault("hardArmor", ""), -1f),
                HardSpeedKnots = Float(r.GetValueOrDefault("hardSpeed", ""), -1f),
                HardMoney = Float(r.GetValueOrDefault("hardMoney", ""), 0f),
                LegendaryCaliberInches = Float(r.GetValueOrDefault("legendaryCaliber", ""), -1f),
                LegendaryArmorMm = Float(r.GetValueOrDefault("legendaryArmor", ""), -1f),
                LegendarySpeedKnots = Float(r.GetValueOrDefault("legendarySpeed", ""), -1f),
                LegendaryMoney = Float(r.GetValueOrDefault("legendaryMoney", ""), 0f),
            });
        }
        return result;
    }

    public static IReadOnlyList<MissionHullEntry> ParseHullEntries(string raw)
    {
        var result = new List<MissionHullEntry>();
        if (string.IsNullOrWhiteSpace(raw)) return result;
        foreach (string item in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int open = item.IndexOf('('), close = item.LastIndexOf(')');
            string hull = (open > 0 ? item[..open] : item).Trim();
            if (hull.Length == 0) continue;
            int amount = 1;
            float ratio = 1f;
            if (open > 0 && close > open)
            {
                string[] parts = item[(open + 1)..close].Split(';', StringSplitOptions.TrimEntries);
                if (parts.Length >= 2)
                {
                    amount = Math.Max(1, Int(parts[0], 1));
                    ratio = Float(parts[1], 1f);
                }
                else if (parts.Length == 1)
                {
                    float v = Float(parts[0], 1f);
                    if (v > 0f && v <= 1f) ratio = v;
                    else amount = Math.Max(1, Int(parts[0], 1));
                }
            }
            result.Add(new MissionHullEntry(hull, amount, ratio));
        }
        return result;
    }

    private static float ParseTimeMinutes(string raw)
    {
        raw = raw.Trim();
        if (raw.Length == 0) return 0f;
        // "120:00" -> 120 minutes; "90" -> 90 minutes.
        if (raw.Contains(':'))
        {
            string[] p = raw.Split(':');
            if (p.Length == 2 && int.TryParse(p[0], out int m) && int.TryParse(p[1], out int s))
                return Math.Max(0f, m + s / 60f);
        }
        return Float(raw, 0f);
    }

    public static string Prettify(string id)
    {
        string s = (id ?? "").Trim().TrimStart('$');
        if (s.StartsWith("MissionData_Name_", StringComparison.OrdinalIgnoreCase)) s = s["MissionData_Name_".Length..];
        s = s.Replace('_', ' ').Trim();
        return s.Length == 0 ? "" : char.ToUpperInvariant(s[0]) + s[1..];
    }

    public static string PrettifyMessage(string raw)
    {
        string text = (raw ?? "").Trim().TrimStart('$');
        if (text.Length == 0) return "";
        foreach (string prefix in new[] { "MissionData_Goal_", "MissionData_Desc_", "Ui_World_", "Ui_" })
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) text = text[prefix.Length..];
        if (text.StartsWith("MissionData_", StringComparison.OrdinalIgnoreCase)) text = text["MissionData_".Length..];
        return Prettify(text);
    }
}
