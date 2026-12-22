using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenUad.Data;

namespace OpenUad.Core.ShipDesign;

/// <summary>Price classes of the game's <c>Ship.MatInfo.Mat</c>.</summary>
public enum ShipMaterial { Raw, Steel, Hull, Surv, Armor, Turret, Barrel, Engine, AntiTorp, Fuel, Ammo, Torpedo }

/// <summary>One line of the weight sheet. Raw rows carry their price directly; every other row is priced by weight.</summary>
public sealed record WeightRow(string Name, string Part, ShipMaterial Material, float Weight, float Cost);

/// <summary>
/// Technology multipliers for a design. Everything is neutral except the engine, because the game's rules for
/// combining technologies are only partly traced.
/// </summary>
public sealed record DesignTech
{
    public float HpPerTon { get; init; } = 24f;
    public float EngineWeight { get; init; } = 1f;
    public float BoilerWeight { get; init; } = 1f;
    public float EngineCost { get; init; } = 1f;
    public float HullWeight { get; init; } = 1f;
    public float ArmorWeight { get; init; } = 1f;
    public float ArmorCost { get; init; } = 1f;
    public float FuelWeight { get; init; } = 1f;
    /// <summary>
    /// The firing gun part's <c>WeaponDamageBonus</c>: one plus the summed <c>shell_damage</c> and
    /// <c>gun_damage</c> technology effect percentages.
    /// </summary>
    public float WeaponDamageBonus { get; init; } = 1f;
    /// <summary>The target ship's defensive <c>"gun_damage"</c> stat effect (Gun Damage Received); 1 is neutral.</summary>
    public float GunDamageReceived { get; init; } = 1f;
    /// <summary>Percentages technology adds to ship stats, by stat name, from effects such as <c>stat(vis;10)</c>.</summary>
    public IReadOnlyDictionary<string, float> StatPercents { get; init; } = new Dictionary<string, float>();
    /// <summary>
    /// Summed technology effects, keyed <c>name</c> for one-value effects such as <c>shell_cost(-25)</c> and
    /// <c>name;target</c> for targeted ones such as <c>cost(gun;-10)</c>.
    /// </summary>
    public IReadOnlyDictionary<string, float> Effects { get; init; } = new Dictionary<string, float>();
    /// <summary>
    /// The part of <see cref="Effects"/> that comes from barbette thickness technologies. Their part weight effects only
    /// reach parts of at least <see cref="BarbetteMinCaliber"/> inches.
    /// </summary>
    public IReadOnlyDictionary<string, float> BarbetteEffects { get; init; } = new Dictionary<string, float>();
    /// <summary>The smallest calibre any component type needs (<c>needs_caliber</c>), or 0 (no limit) when none does.</summary>
    public float BarbetteMinCaliber { get; init; }

    /// <summary>An "add" multiplier: one plus a hundredth of the summed effect, never below zero.</summary>
    public float Add(string effect) => Math.Max(0f, 1f + 0.01f * Effects.GetValueOrDefault(effect));
    /// <summary>A "reduce" multiplier: one minus a hundredth of the summed effect, never below zero.</summary>
    public float Reduce(string effect) => Math.Max(0f, 1f - 0.01f * Effects.GetValueOrDefault(effect));
    /// <summary>The largest single value of an effect (the game's <c>TechMax</c>).</summary>
    public IReadOnlyDictionary<string, float> Maxima { get; init; } = new Dictionary<string, float>();
    /// <summary>
    /// The mark of guns of a calibre: the highest <c>gun(calibre;mark)</c> among the technologies, or 1 when none names
    /// that calibre.
    /// </summary>
    public int GunGrade(float caliberInch)
    {
        float best = -1f;
        foreach (var (key, value) in Maxima)
        {
            if (!key.StartsWith("gun;", StringComparison.Ordinal) ||
                !float.TryParse(key.AsSpan(4), NumberStyles.Float, CultureInfo.InvariantCulture, out float caliber) || caliber != caliberInch) continue;
            best = Math.Max(best, value);
        }
        return best < 0f ? 1 : Math.Clamp((int)best, 1, 5);
    }

    /// <summary>The torpedo mark: the highest <c>torp_mark(mark)</c> among the technologies, 1 to 5, or 1 when none.</summary>
    public int TorpedoGrade => Maxima.TryGetValue("torp_mark", out float mark) ? Math.Clamp((int)mark, 1, 5) : 1;

    /// <summary>
    /// The weight multiplier for parts of a type, from <c>weight(type;percent)</c>. Barbette thickness technologies count
    /// only for parts of at least <see cref="BarbetteMinCaliber"/> inches.
    /// </summary>
    public float PartWeight(string partType, float caliberInches = float.PositiveInfinity)
    {
        string key = "weight;" + partType;
        float sum = Effects.GetValueOrDefault(key);
        if (caliberInches < BarbetteMinCaliber) sum -= BarbetteEffects.GetValueOrDefault(key);
        return 1f - 0.01f * sum;
    }
    /// <summary>The price multiplier for parts of a type, from <c>cost(type;percent)</c>.</summary>
    public float PartCost(string partType) => 1f - 0.01f * Effects.GetValueOrDefault("cost;" + partType);

    // Value equality, including the stat percentages by content rather than by dictionary reference.
    public bool Equals(DesignTech? other) =>
        other is not null && HpPerTon.Equals(other.HpPerTon) && EngineWeight.Equals(other.EngineWeight) &&
        BoilerWeight.Equals(other.BoilerWeight) && EngineCost.Equals(other.EngineCost) && HullWeight.Equals(other.HullWeight) &&
        ArmorWeight.Equals(other.ArmorWeight) && ArmorCost.Equals(other.ArmorCost) && FuelWeight.Equals(other.FuelWeight) &&
        WeaponDamageBonus.Equals(other.WeaponDamageBonus) && GunDamageReceived.Equals(other.GunDamageReceived) &&
        SameContent(StatPercents, other.StatPercents) && SameContent(Effects, other.Effects) && SameContent(Maxima, other.Maxima) &&
        SameContent(BarbetteEffects, other.BarbetteEffects) && BarbetteMinCaliber.Equals(other.BarbetteMinCaliber);

    private static bool SameContent(IReadOnlyDictionary<string, float> a, IReadOnlyDictionary<string, float> b) =>
        a.Count == b.Count && a.OrderBy(p => p.Key, StringComparer.Ordinal).SequenceEqual(b.OrderBy(p => p.Key, StringComparer.Ordinal),
            EqualityComparer<KeyValuePair<string, float>>.Create((x, y) => string.Equals(x.Key, y.Key, StringComparison.Ordinal) && x.Value.Equals(y.Value),
                p => p.GetHashCode()));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (float v in new[] { HpPerTon, EngineWeight, BoilerWeight, EngineCost, HullWeight, ArmorWeight, ArmorCost,
            FuelWeight, WeaponDamageBonus, GunDamageReceived, BarbetteMinCaliber }) hash.Add(v);
        foreach (var map in new[] { StatPercents, Effects, Maxima, BarbetteEffects })
        {
            hash.Add(map.Count);
            foreach (var p in map.OrderBy(p => p.Key, StringComparer.Ordinal)) { hash.Add(p.Key); hash.Add(p.Value); }
        }
        return hash.ToHashCode();
    }

    /// <summary>Takes the newest <c>engine_engine</c> technology and weapon-damage component technologies available in <paramref name="year"/>.</summary>
    public static DesignTech ForYear(LoadedGameData data, int year)
    {
        CsvRowView? best = null;
        if (data.GetTable("technologies") is { } table)
        {
            foreach (string id in table.Order)
            {
                var r = table.Rows[id];
                if (r.GetValueOrDefault("type", "").Trim() != "engine_engine") continue;
                if (!int.TryParse(r.GetValueOrDefault("year", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) || y > year) continue;
                var effects = PartParams.ParseStats(r.GetValueOrDefault("effect", ""));
                // The open-ended "end" technology only adds small repeatable bonuses.
                if (effects.GetValueOrDefault("hp") < 10f) continue;
                if (best is null || y >= best.Year) best = new CsvRowView(y, effects);
            }
        }
        float weaponBonus = WeaponDamageBonusForYear(data, year);
        var statPercents = StatPercentsForYear(data, year);
        var (sums, maxima, barbette) = Sum(data, TechnologiesForYear(data, year));
        var tech = new DesignTech
        {
            WeaponDamageBonus = weaponBonus, StatPercents = statPercents, Effects = sums, Maxima = maxima,
            BarbetteEffects = barbette, BarbetteMinCaliber = MinNeededCaliber(data),
        };
        tech = tech with { EngineCost = tech.Reduce("engine_c"), ArmorCost = tech.Reduce("armor_c") };
        if (best is null) return tech;
        // These effects merge as "reduce": a positive value lowers the multiplier, which never goes below zero.
        float Reduce(string name) => Math.Max(0f, 1f - 0.01f * best.Effects.GetValueOrDefault(name));
        return tech with
        {
            HpPerTon = best.Effects["hp"],
            EngineWeight = Reduce("engine"),
            BoilerWeight = Reduce("boiler"),
            FuelWeight = Reduce("fuel"),
        };
    }

    /// <summary>
    /// Like <see cref="ForYear"/>, plus the effects of selected technologies (used by the scripted missions' tech
    /// choice branches). Unknown technology ids are ignored.
    /// </summary>
    public static DesignTech ForYearWithTechnologies(LoadedGameData data, int year, IEnumerable<string>? extraIds)
    {
        var table = data.GetTable("technologies");
        var extra = extraIds is null || table is null
            ? Array.Empty<string>()
            : extraIds.Where(id => table.Rows.ContainsKey(id)).Distinct(StringComparer.Ordinal).ToArray();
        if (extra.Length == 0) return ForYear(data, year);
        CsvRowView? best = null;
        foreach (string id in table!.Order)
        {
            var r = table.Rows[id];
            if (r.GetValueOrDefault("type", "").Trim() != "engine_engine") continue;
            if (!int.TryParse(r.GetValueOrDefault("year", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) || y > year) continue;
            var effects = PartParams.ParseStats(r.GetValueOrDefault("effect", ""));
            if (effects.GetValueOrDefault("hp") < 10f) continue;
            if (best is null || y >= best.Year) best = new CsvRowView(y, effects);
        }
        var ids = TechnologiesForYear(data, year).Concat(extra).Distinct(StringComparer.Ordinal).ToArray();
        var (sums, maxima, barbette) = Sum(data, ids);
        var (extraSums, _, _) = Sum(data, extra);
        float weaponBonus = WeaponDamageBonusForYear(data, year) +
            0.01f * (extraSums.GetValueOrDefault("shell_damage") + extraSums.GetValueOrDefault("gun_damage"));
        var statPercents = sums.Where(p => p.Key.StartsWith("stat;", StringComparison.Ordinal))
            .ToDictionary(p => p.Key[5..], p => p.Value, StringComparer.Ordinal);
        var tech = new DesignTech
        {
            WeaponDamageBonus = MathF.Max(0f, weaponBonus), StatPercents = statPercents, Effects = sums,
            Maxima = maxima, BarbetteEffects = barbette, BarbetteMinCaliber = MinNeededCaliber(data),
        };
        tech = tech with { EngineCost = tech.Reduce("engine_c"), ArmorCost = tech.Reduce("armor_c") };
        if (best is null) return tech;
        float Reduce(string name) => Math.Max(0f, 1f - 0.01f * best.Effects.GetValueOrDefault(name));
        return tech with
        {
            HpPerTon = best.Effects["hp"], EngineWeight = Reduce("engine"), BoilerWeight = Reduce("boiler"),
            FuelWeight = Reduce("fuel"),
        };
    }

    /// <summary>
    /// The technology of a ship whose own list of technologies is known, as a campaign save stores it. The game sums
    /// each effect over the researched technologies, keeping a component technology only when the ship carries that component.
    /// </summary>
    public static DesignTech FromTechnologies(LoadedGameData data, IEnumerable<string> technologies, IEnumerable<string> components)
    {
        var chosen = new HashSet<string>(components, StringComparer.Ordinal);
        var table = data.GetTable("technologies");
        var names = technologies.Where(id => table is null || !table.Rows.TryGetValue(id, out var r) ||
            r.GetValueOrDefault("component", "").Trim() is not { Length: > 0 } component || chosen.Contains(component)).ToArray();
        var (effects, maxima, barbette) = Sum(data, names);
        var tech = new DesignTech { Effects = effects, Maxima = maxima, BarbetteEffects = barbette, BarbetteMinCaliber = MinNeededCaliber(data) };
        return tech with
        {
            HpPerTon = maxima.TryGetValue("hp", out float hp) && hp > 0f ? hp : tech.HpPerTon,
            EngineWeight = tech.Reduce("engine"),
            BoilerWeight = tech.Reduce("boiler"),
            EngineCost = tech.Reduce("engine_c"),
            HullWeight = tech.Reduce("hull"),
            ArmorWeight = tech.Reduce("armor"),
            ArmorCost = tech.Reduce("armor_c"),
            FuelWeight = tech.Reduce("fuel"),
            StatPercents = effects.Where(p => p.Key.StartsWith("stat;", StringComparison.Ordinal))
                .ToDictionary(p => p.Key[5..], p => p.Value, StringComparer.Ordinal),
            WeaponDamageBonus = 1f + 0.01f * (effects.GetValueOrDefault("shell_damage") + effects.GetValueOrDefault("gun_damage")),
        };
    }

    /// <summary>
    /// The technologies a design of <paramref name="year"/> would carry: every non-component technology of that year
    /// or earlier plus the newest component of each kind.
    /// </summary>
    private static IEnumerable<string> TechnologiesForYear(LoadedGameData data, int year)
    {
        if (data.GetTable("technologies") is not { } table) yield break;
        var components = data.GetTable("components");
        var newest = new Dictionary<string, (int Year, string Id)>(StringComparer.Ordinal);
        foreach (string id in table.Order)
        {
            var r = table.Rows[id];
            if (!int.TryParse(r.GetValueOrDefault("year", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) || y > year) continue;
            string component = r.GetValueOrDefault("component", "").Trim();
            if (component.Length == 0) { yield return id; continue; }
            // OpenUAD's default designs carry no optional mines, minesweeping gear or depth charges.
            if (AddsEquipmentTons(r.GetValueOrDefault("effect", ""))) continue;
            string kind = components is not null && components.Rows.TryGetValue(component, out var cr) &&
                cr.GetValueOrDefault("type", "").Trim() is { Length: > 0 } t ? t : component;
            if (!newest.TryGetValue(kind, out var cur) || y >= cur.Year) newest[kind] = (y, id);
        }
        foreach (var (_, id) in newest.Values) yield return id;
    }

    private static bool AddsEquipmentTons(string effect) =>
        PartParams.Parse(effect).AllCalls.Any(c => c.Name is "minesweight" or "minesweep_weight" or "depth_charge");

    private static (Dictionary<string, float> Sums, Dictionary<string, float> Maxima, Dictionary<string, float> Barbette) Sum(
        LoadedGameData data, IEnumerable<string> ids)
    {
        var sums = new Dictionary<string, float>(StringComparer.Ordinal);
        var maxima = new Dictionary<string, float>(StringComparer.Ordinal);
        var barbette = new Dictionary<string, float>(StringComparer.Ordinal);
        if (data.GetTable("technologies") is not { } table) return (sums, maxima, barbette);
        // A fixed order keeps the float sums, and so equality, independent of how the list was given.
        foreach (string id in ids.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal))
        {
            if (!table.Rows.TryGetValue(id, out var r)) continue;
            bool isBarbette = r.GetValueOrDefault("component", "").Contains("barbette_thickness", StringComparison.Ordinal);
            foreach (var (name, args) in PartParams.Parse(r.GetValueOrDefault("effect", "")).AllCalls)
            {
                if (args.Length is 0 or > 2 ||
                    !float.TryParse(args[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || !float.IsFinite(value)) continue;
                string key = args.Length == 1 ? name : name + ";" + args[0];
                sums[key] = sums.GetValueOrDefault(key) + value;
                maxima[key] = maxima.TryGetValue(key, out float max) ? Math.Max(max, value) : value;
                if (isBarbette) barbette[key] = barbette.GetValueOrDefault(key) + value;
            }
        }
        return (sums, maxima, barbette);
    }

    /// <summary>The smallest <c>needs_caliber(inches)</c> any component type asks for, or no limit when none does.</summary>
    private static float MinNeededCaliber(LoadedGameData data)
    {
        float min = float.PositiveInfinity;
        if (data.GetTable("compTypes") is { } table)
            foreach (string id in table.Order)
                foreach (string cell in table.Rows[id].Values)
                    foreach (System.Text.RegularExpressions.Match m in NeedsCaliber.Matches(cell))
                        if (float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float c) && float.IsFinite(c))
                            min = Math.Min(min, c);
        return float.IsPositiveInfinity(min) ? 0f : min;
    }

    private static readonly System.Text.RegularExpressions.Regex NeedsCaliber =
        new(@"\bneeds_caliber\s*\(\s*([^()]*?)\s*\)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The summed <c>stat(name;percent)</c> effects of every technology available in <paramref name="year"/>.</summary>
    private static IReadOnlyDictionary<string, float> StatPercentsForYear(LoadedGameData data, int year)
    {
        var sums = new Dictionary<string, float>(StringComparer.Ordinal);
        if (data.GetTable("technologies") is not { } table) return sums;
        foreach (string id in table.Order)
        {
            var r = table.Rows[id];
            if (!int.TryParse(r.GetValueOrDefault("year", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) || y > year) continue;
            foreach (System.Text.RegularExpressions.Match m in StatEffect.Matches(r.GetValueOrDefault("effect", "")))
            {
                if (!float.TryParse(m.Groups[2].Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float percent) ||
                    !float.IsFinite(percent)) continue;
                sums[m.Groups[1].Value] = sums.GetValueOrDefault(m.Groups[1].Value) + percent;
            }
        }
        return sums;
    }

    private static readonly System.Text.RegularExpressions.Regex StatEffect =
        new(@"\bstat\s*\(\s*([A-Za-z_][A-Za-z0-9_]*)\s*;([^;()]*)\)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Sums the direct weapon-damage technology effects attached to a ship's selected component ids
    /// (<c>components.csv</c> names, mapped to the technology whose <c>component</c> column equals that id).
    /// </summary>
    public static float WeaponDamageBonusFor(LoadedGameData data, IEnumerable<string> componentNames)
    {
        if (data.GetTable("technologies") is not { } table) return 1f;
        var ids = new HashSet<string>(componentNames, StringComparer.OrdinalIgnoreCase);
        if (ids.Count == 0) return 1f;
        float sum = 0f;
        foreach (string id in table.Order)
        {
            var r = table.Rows[id];
            string component = r.GetValueOrDefault("component", "").Trim();
            if (component.Length == 0 || !ids.Contains(component)) continue;
            var effects = PartParams.ParseStats(r.GetValueOrDefault("effect", ""));
            sum += effects.GetValueOrDefault("shell_damage") + effects.GetValueOrDefault("gun_damage");
        }
        return 1f + 0.01f * sum;
    }

    /// <summary>Returns a copy with the weapon-damage bonus resolved from the selected component technologies.</summary>
    public DesignTech WithComponents(LoadedGameData data, IEnumerable<string> componentNames) =>
        this with { WeaponDamageBonus = WeaponDamageBonusFor(data, componentNames) };

    private static float WeaponDamageBonusForYear(LoadedGameData data, int year)
    {
        if (data.GetTable("components") is not { } components || data.GetTable("technologies") is not { } table)
            return 1f;
        // Each component type has one current technology at a given year. Pick the latest technology per
        // component type, since alternate shell branches are exclusive choices rather than additive.
        var newest = new Dictionary<string, (int Year, float Sum)>(StringComparer.Ordinal);
        var newestPositive = new Dictionary<string, (int Year, float Sum)>(StringComparer.Ordinal);
        foreach (string id in table.Order)
        {
            var r = table.Rows[id];
            if (!int.TryParse(r.GetValueOrDefault("year", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) || y > year) continue;
            string component = r.GetValueOrDefault("component", "").Trim();
            if (component.Length == 0 || !components.Rows.TryGetValue(component, out var cr)) continue;
            var effects = PartParams.ParseStats(r.GetValueOrDefault("effect", ""));
            float value = effects.GetValueOrDefault("shell_damage") + effects.GetValueOrDefault("gun_damage");
            if (value == 0f) continue;
            string componentType = cr.GetValueOrDefault("type", "").Trim();
            if (componentType.Length == 0) componentType = component;
            // A normal shell component is used by default; the light/heavy shell branches are exclusive alternatives.
            if (componentType == "shell") continue;
            if (!newest.TryGetValue(componentType, out var cur) || y >= cur.Year) newest[componentType] = (y, value);
            if (value > 0f && (!newestPositive.TryGetValue(componentType, out var pos) || y >= pos.Year))
                newestPositive[componentType] = (y, value);
        }
        float sum = 0f;
        foreach (var (type, entry) in newest)
        {
            // If the newest branch is a trade-off, pick the newest branch that still adds direct damage.
            sum += newestPositive.TryGetValue(type, out var positive) ? positive.Sum : entry.Sum;
        }
        return 1f + 0.01f * sum;
    }

    private sealed record CsvRowView(int Year, IReadOnlyDictionary<string, float> Effects);
}

/// <summary>
/// The game's designer weight and price sheet (<c>Ship.PartMats</c> and <c>Ship.CWeight</c>), from
/// <c>docs/research/openuad-ship-weight-formulas.md</c>. Units: tons, inches for armour, metres per second for speed.
/// </summary>
public static class ShipWeightModel
{
    private const float KnotsToMetersPerSecond = 0.514444f;
    private static readonly float[] BarrelFactorDefaults = { 1f, 1.8f, 2.48f, 3.1f, 3.6f };

    public static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);

    public static float Horsepower(ShipTypeSpec type, float tonnage, float speedKnots) =>
        MathF.Pow(speedKnots, type.ShapeExpSpeed) * MathF.Pow(tonnage, type.ShapeExpTonnage) * type.ShapeMult;

    /// <summary>The steep penalty for driving a hull beyond the speed it was shaped for.</summary>
    internal static float SpeedPenalty(float speedKnots, float limiterKnots)
    {
        float v = speedKnots * KnotsToMetersPerSecond, s = limiterKnots * KnotsToMetersPerSecond;
        if (v <= 0.8f * s) return 0.022f * MathF.Pow(v, 2.2f);
        if (v <= s) return 0.024f * MathF.Pow(v, 2.55f);
        if (v <= 1.25f * s) return 0.0246f * MathF.Pow(v, 2.79f);
        return 0.025f * MathF.Pow(v, 2.95f);
    }

    /// <param name="statEffect">The ship's <c>engine_weight</c> stat effect (hull form, beam and draught); 1 is neutral.</param>
    public static float EngineWeight(ShipTypeSpec type, float tonnage, float speedKnots, float limiterKnots, DesignTech tech,
        float statEffect = 1f) =>
        tech.HpPerTon <= 0f ? 0f
            : Horsepower(type, tonnage, speedKnots) / tech.HpPerTon * (0.55f * tech.EngineWeight + 0.45f * tech.BoilerWeight)
                * statEffect * (1f + SpeedPenalty(speedKnots, limiterKnots)) * type.EngineWeightMod * Lerp(0.061f, 0.04f, tonnage / 120000f);

    public static float HullWeight(float hullWeightRatio, float tonnage, float citadelLength, DesignTech tech, ParamStore p) =>
        hullWeightRatio * p.GetFloat("w_hull_weight_modifier", 0.7f) * tonnage * tech.HullWeight
            * (1f + citadelLength * p.GetFloat("w_citadel_length", 0.001f)) * Lerp(1.275f, 0.612f, tonnage / 130000f);

    public static float BeltWeight(float inches, float tonnage, float citadelShare, string shipType, DesignTech tech, ParamStore p) =>
        CitadelPlate(inches, 18f, p.GetFloat("w_armor_belt", 0.007490637f), tonnage, citadelShare,
            shipType is "dd" or "cl" ? 2f : shipType == "ca" ? 1.8f : 1f, tech) * tech.Reduce("belt");

    public static float DeckWeight(float inches, float tonnage, float citadelShare, string shipType, DesignTech tech, ParamStore p) =>
        CitadelPlate(inches, 21f, p.GetFloat("w_armor_deck", 0.011235955f), tonnage, citadelShare,
            shipType is "dd" or "cl" ? 2f : shipType == "ca" ? 1.4f : 1f, tech) * tech.Reduce("deck");

    private static float CitadelPlate(float d, float limit, float coefficient, float t, float share, float classFactor, DesignTech tech) =>
        d * Lerp(1.3f, 6f, d / limit) * coefficient * MathF.Pow(t, 0.9f) * share * tech.ArmorWeight * classFactor
            * Lerp(1.75f, 0.8f, t / 17500f) * Lerp(0.8f, 0.65f, (t + 17500f) / 125000f);

    private static float EndPlate(float d, float coefficient, float t, float share, string shipType, DesignTech tech) =>
        d * Lerp(1.3f, 6f, d / 4f) * coefficient * MathF.Pow(t, 0.9f) * share * tech.ArmorWeight
            * (shipType is "dd" or "cl" ? 2f : 1f) * Lerp(1.25f, 0.75f, t / 75000f);

    public static float TurretWeight(GunSpec gun, int barrels, bool casemate, float weightModifier, ParamStore p)
    {
        int n = Math.Clamp(barrels, 1, 5);
        float barrelFactor = n == 1 ? 1f : p.GetFloat($"w_turret_barrels_{n}", BarrelFactorDefaults[n - 1]);
        return gun.BaseWeight * (weightModifier == 0f ? 1f : weightModifier) * barrelFactor
            * (casemate ? p.GetFloat("w_turret_casemate_mod", 0.75f) : 1f);
    }

    /// <summary>
    /// AP and HE rounds carried per gun. The AP share, raised by the main or secondary AP ratio technology percentage,
    /// is rounded up. Like the game, this works in single precision, so a product that lands just above a whole number
    /// rounds up.
    /// </summary>
    public static (int Ap, int He) AmmoSplit(int ammo, ParamStore p, float apRatioPercent = 0f)
    {
        int ap = Math.Clamp((int)MathF.Ceiling(Math.Clamp(ammo * p.GetFloat("ap_base_ratio", 0.6f) * (1f + apRatioPercent / 100f), 0f, ammo)), 0, ammo);
        return (ap, ammo - ap);
    }

    /// <summary>The AP ratio technology percentage for a gun: main calibres use the main gun ratio, smaller ones the secondary.</summary>
    public static float ApRatioPercent(float caliberInch, DesignTech? tech, ParamStore p) =>
        tech is null ? 0f
            : tech.Effects.GetValueOrDefault(caliberInch >= p.GetFloat("w_small_gun_armor_threshold", 8f) ? "ap_ratio_main" : "ap_ratio_sec");

    /// <summary>
    /// Weight of one gun group's ammunition. The game does not multiply this by the number of barrels. Technology adds
    /// rounds (<c>ammo_amount</c>) and changes shell weights (<c>shell_weight</c>, <c>ap_weight</c>, <c>he_weight</c>).
    /// </summary>
    public static float AmmoWeight(GunSpec gun, int grade, ParamStore p, DesignTech? tech = null)
    {
        if (gun.Ammo <= 0) return 0f;
        var (ap, he) = AmmoSplit(gun.Ammo, p, ApRatioPercent(gun.CaliberInch, tech, p));
        float R(string effect) => tech?.Reduce(effect) ?? 1f;
        float average = gun.Mark(grade).ShellWeightKg * R("shell_weight")
            * (ap * p.GetFloat("ap_base_weight_modifier", 1.25f) * R("ap_weight") + he * p.GetFloat("he_base_weight_modifier", 0.9f) * R("he_weight")) / gun.Ammo;
        float amount = 1f + 0.01f * (tech?.Effects.GetValueOrDefault("ammo_amount") ?? 0f);
        return gun.Ammo * 2.5f * amount * average / 1000f;
    }

    public static float MaterialPrice(ShipMaterial material, ParamStore p)
    {
        float Price(string name, float fallback) => p.GetFloat("price_" + name, fallback);
        float steel = Price("steel", 53f), nickel = Price("nickel", 1401f), chrome = Price("chrome", 765f);
        return material switch
        {
            ShipMaterial.Steel => steel,
            ShipMaterial.Hull => Price("hull", steel),
            ShipMaterial.Surv => Price("surv", steel),
            ShipMaterial.Armor => Price("armor", 0.94f * steel + 0.04f * nickel + 0.02f * chrome),
            ShipMaterial.Turret => Price("turret", steel),
            ShipMaterial.Barrel => Price("barrel", 0.935f * steel + 0.04f * nickel + 0.015f * chrome + 0.01f * Price("molybdenum", 9800f)),
            ShipMaterial.Engine => Price("engine", 0.9f * steel + 0.1f * Price("copper", 583f)),
            ShipMaterial.AntiTorp => Price("anti_torp", steel),
            ShipMaterial.Fuel => Price("fuel", 0f),
            ShipMaterial.Ammo => Price("ammo", 0f),
            ShipMaterial.Torpedo => Price("torpedoes", 0f),
            _ => 0f,
        };
    }

    /// <summary>Every weight row of a design, before crew and quarters.</summary>
    public static IReadOnlyList<WeightRow> Rows(ShipBlueprint design, PartSpec hull, ShipCatalog catalog, ParamStore p)
    {
        var rows = new List<WeightRow>();
        var tech = design.Tech;
        var armor = design.Armor;
        float t = design.TargetDisplacementTons;
        string cls = hull.Params.ShipType;

        void Add(string name, PartSpec part, ShipMaterial material, float weight, float costMod)
        {
            if (weight > 0f) rows.Add(new WeightRow(name, part.Name, material, weight, weight * MaterialPrice(material, p) * costMod * part.CostMod));
        }

        float hullCost = tech.PartCost(hull.Type) + 1f;
        Add("hull", hull, ShipMaterial.Hull, HullWeight(hull.HullWeightRatio, t, design.CitadelLength, tech, p),
            Lerp(1.62f, 26f, t / 150000f) * 0.0675f * hullCost * hullCost);

        if (catalog.ShipTypes.TryGetValue(cls, out var type))
        {
            float limiter = hull.SpeedLimiter > 0f ? hull.SpeedLimiter : 32.5f;
            float engineCost = 1f + tech.EngineCost;
            float statEffect = catalog.Stats?.EngineWeight(
                design.PlacedParts.Select(p => catalog.Parts.TryGetValue(p.PartName, out var part) ? part.Stats : null)
                    .Where(s => s is not null).Prepend(hull.Stats).Cast<IReadOnlyDictionary<string, float>>(),
                new HullShape(design.BeamPercent, hull.BeamMin, hull.BeamMax, design.DraughtPercent, hull.DraughtMin, hull.DraughtMax)) ?? 1f;
            Add("engines", hull, ShipMaterial.Engine, EngineWeight(type, t, design.DesignSpeedKnots, limiter, tech, statEffect),
                engineCost * engineCost * Lerp(0.5f, 0.75f, t / 150000f)
                    * Lerp(1f, 0.22f, 0.5f * design.DesignSpeedKnots * KnotsToMetersPerSecond / limiter));
        }

        // Belt and deck plates each carry their own technology on top of armour in general.
        float beltCost = tech.ArmorCost * tech.Reduce("belt_c"), deckCost = tech.ArmorCost * tech.Reduce("deck_c");
        float outerPrice = Lerp(5f, 11f, t / 200000f), innerPrice = Lerp(5f, 12f, t / 200000f);
        float beltWeight = tech.Reduce("belt"), deckWeight = tech.Reduce("deck");
        // The game counts a share that is not positive as the whole length.
        static float Share(float ratio) => ratio <= 0f ? 1f : ratio;
        float rest = (1f - design.CitadelShare) * 0.5f, central = Share(design.CitadelShare);
        float beltEnd = p.GetFloat("w_armor_belt_extended", 0.0032467532f), deckEnd = p.GetFloat("w_armor_deck_extended", 0.0048076925f);
        Add("armor_belt", hull, ShipMaterial.Armor, BeltWeight(armor.BeltInches, t, central, cls, tech, p), beltCost * outerPrice);
        Add("armor_deck", hull, ShipMaterial.Armor, DeckWeight(armor.DeckInches, t, central, cls, tech, p), deckCost * outerPrice);
        foreach (var (side, end, belt, deck) in new[]
                 {
                     ("bow", Share(design.BowShare ?? rest), armor.BeltBowInches, armor.DeckBowInches),
                     ("stern", Share(design.SternShare ?? rest), armor.BeltSternInches, armor.DeckSternInches),
                 })
        {
            Add("armor_belt_" + side, hull, ShipMaterial.Armor,
                EndPlate(belt ?? armor.BeltExtendedInches, beltEnd, t, end, cls, tech) * beltWeight, beltCost * outerPrice);
            Add("armor_deck_" + side, hull, ShipMaterial.Armor,
                EndPlate(deck ?? armor.DeckExtendedInches, deckEnd, t, end, cls, tech) * deckWeight, deckCost * outerPrice);
        }
        // Inner layers behind the belt and under the deck, within the citadel.
        void Inner(string zone, string coefficientKey, float fallback, float high, float d, float weightTech, float costTech) =>
            Add("armor_inner_" + zone, hull, ShipMaterial.Armor,
                d * Lerp(1f, high, d / 7f) * p.GetFloat(coefficientKey, fallback) * t * central * tech.ArmorWeight * weightTech
                    * Lerp(20f, 1f, t / 5000f),
                costTech * innerPrice);
        Inner("deck_1st", "w_1st_deck", 0.0004f, 4f, armor.InnerDeck.FirstInches, deckWeight, deckCost);
        Inner("deck_2nd", "w_2nd_deck", 0.0003f, 4.5f, armor.InnerDeck.SecondInches, deckWeight, deckCost);
        Inner("deck_3rd", "w_3rd_deck", 0.0002f, 5f, armor.InnerDeck.ThirdInches, deckWeight, deckCost);
        Inner("belt_1st", "w_1st_belt", 0.0003f, 4f, armor.InnerBelt.FirstInches, beltWeight, beltCost);
        Inner("belt_2nd", "w_2nd_belt", 0.0002f, 4.5f, armor.InnerBelt.SecondInches, beltWeight, beltCost);
        Inner("belt_3rd", "w_3rd_belt", 0.0001f, 5f, armor.InnerBelt.ThirdInches, beltWeight, beltCost);

        float rangePercent = Lerp(p.GetFloat("w_op_range_min", 3f), p.GetFloat("w_op_range_max", 15f), design.OperatingRange / 5f);
        Add("op_range", hull, ShipMaterial.Fuel, t * tech.FuelWeight * rangePercent / 100f, tech.Reduce("fuel_c") * Lerp(11f, 20f, t / 150000f));
        float survPercent = Lerp(p.GetFloat("w_survivability_min", 0f), p.GetFloat("w_survivability_max", 10f), design.Survivability / 4f);
        Add("survivability", hull, ShipMaterial.Surv, t * tech.HullWeight * Lerp(1f, 1.33f, t / 90000f) * survPercent / 100f, Lerp(15f, 20f, t / 150000f));
        Add("antitorpedo", hull, ShipMaterial.AntiTorp,
            p.GetFloat("w_antitorpedo", 0.05882353f) * t * tech.HullWeight * (tech.Reduce("anti_torp_weight") - 1f), Lerp(8f, 16f, t / 100000f));

        float? mainTower = null, otherTower = null;
        foreach (var placed in design.PlacedParts)
        {
            if (!catalog.Parts.TryGetValue(placed.PartName, out var part)) continue;
            switch (part.Type)
            {
                case "gun":
                    AddGun(part, placed, catalog, p, armor, tech, Add);
                    break;
                case "torpedo":
                    if (catalog.TorpedoTubes.TryGetValue(part.Name, out var tube))
                        Add("torpedo", part, ShipMaterial.Torpedo, tube.BaseWeight * TorpedoTubeRow.At(tube.Weight, placed.Grade) * tech.PartWeight(part.Type, part.CaliberInches),
                            tube.BaseCost * TorpedoTubeRow.At(tube.Cost, placed.Grade) * tech.PartCost(part.Type));
                    break;
                default:
                    float partWeight = part.Weight * tech.PartWeight(part.Type, part.CaliberInches);
                    if (part.Type == "tower_main") mainTower = partWeight;
                    else if (part.Type == "tower_sec") otherTower = partWeight;
                    float raw = 1.25f * Math.Max(0f, partWeight);
                    if (part.Type == "barbette" && placed.CarriesGun)
                        raw += armor.BarbetteInches * 25.4f * p.GetFloat("w_super_barbette", 0.01f) * Math.Max(0f, part.Weight);
                    rows.Add(new WeightRow("part", part.Name, ShipMaterial.Raw, raw, Math.Max(0f, part.Cost) * tech.PartCost(part.Type) * 1.9f));
                    break;
            }
        }

        // Without a tower the game falls back to 0.45 in place of its weight (for the conning tower: weight times coefficient).
        float conning = armor.ConningTowerInches * Lerp(0.5f, 3f, armor.ConningTowerInches / 35f) * tech.ArmorWeight
            * (mainTower is { } m ? m * p.GetFloat("w_conning_tower", 0.05f) : 0.45f);
        Add("armor_conning_tower", hull, ShipMaterial.Armor, conning, tech.ArmorCost * Lerp(2f, 12f, t / 100000f));
        float super = ((mainTower ?? 0.45f) + (otherTower ?? 0.45f)) * Lerp(1.45f, 1f, t / 100000f)
            * Lerp(0.66f, 2f, armor.SuperstructureInches / 7f) * armor.SuperstructureInches * p.GetFloat("w_superstructure", 0.5f) * tech.ArmorWeight;
        Add("armor_superstructure", hull, ShipMaterial.Armor, super, tech.ArmorCost);
        return rows;
    }

    private static void AddGun(PartSpec part, PlacedPart placed, ShipCatalog catalog, ParamStore p, ArmorScheme armor, DesignTech tech,
        Action<string, PartSpec, ShipMaterial, float, float> add)
    {
        int caliber = (int)MathF.Round(placed.CaliberOverride ?? part.CaliberInches);
        if (!catalog.Guns.TryGetValue(caliber.ToString(CultureInfo.InvariantCulture), out var gun)) return;
        // The bore counts toward the calibre: a gun narrowed below two inches is weighed from the one-inch gun upward.
        // Only the weights change; calibre, rounds and everything else stay the gun's own.
        float bore = placed.BoreInches;
        var from = gun;
        if (placed.Length is not null && (int)(caliber + bore) == 1 && catalog.Guns.TryGetValue("1", out var oneInch))
        {
            from = oneInch; caliber = 1; bore += 1f;
        }
        var next = catalog.Guns.GetValueOrDefault((caliber + 1).ToString(CultureInfo.InvariantCulture));
        var bored = Bored(from, next, bore, placed.Grade);
        if (!ReferenceEquals(bored, gun)) gun = gun with { BaseWeight = bored.BaseWeight, Marks = bored.Marks };
        int barrels = placed.BarrelsOverride ?? part.Barrels;
        bool casemate = part.MountPoints.Contains("casemate");
        float turret = TurretWeight(gun, barrels, casemate, placed.WeightModifier, p) * tech.PartWeight(part.Type, part.CaliberInches)
            * (placed.Length is { } length ? GunLength(gun.CaliberInch, casemate, tech, p, length,
                p.GetFloat("gun_length_turret_weight_min", 0.9f), p.GetFloat("gun_length_turret_weight_max", 1.15f)) : 1f);
        // Without a next calibre the game skips the barrel length adjustment along with the bore.
        float barrelLength = 1f + (placed.Length is { } barrel && next is not null ? GunLength(gun.CaliberInch, casemate, tech, p, barrel,
            p.GetFloat("gun_length_weight_min", -0.2f), p.GetFloat("gun_length_weight_max", 0.2f)) : 0f);
        float gunCost = GunCost(gun.CaliberInch, casemate, tech, p, placed.Length);
        add("turret", part, ShipMaterial.Turret, turret, gunCost);
        add("turret_barrels", part, ShipMaterial.Barrel, barrels * gun.Mark(placed.Grade).BarrelWeight * placed.WeightModifier * barrelLength, gunCost);
        add("ammo", part, ShipMaterial.Ammo, AmmoWeight(gun, placed.Grade, p, tech), ShellCost(gun.Ammo, tech, p, ApRatioPercent(gun.CaliberInch, tech, p)));

        void Plate(string name, float d, float low, float high, float limit, string param, float fallback, float cost = 1f) =>
            add(name, part, ShipMaterial.Armor, d * Lerp(low, high, d / limit) * p.GetFloat(param, fallback) * turret * tech.ArmorWeight,
                gunCost * tech.ArmorCost * cost);

        // A gun's own saved armour replaces the ship-wide turret armour when the design has it.
        if (casemate)
        {
            Plate("casemate_side", placed.SideArmorInches ?? armor.SecondaryTurretInches, 1.1f, 1.65f, 7f, "w_casemate_gun_side_armor_weight_threshold", 0.4f);
            Plate("casemate_top", placed.TopArmorInches ?? armor.SecondaryTurretInches * 0.5f, 1.1f, 1.65f, 7f, "w_casemate_gun_top_armor_weight_threshold", 0.3f);
            return;
        }
        // The game arms a gun as a main gun by its calibre alone.
        if ((placed.CaliberOverride ?? part.CaliberInches) >= p.GetFloat("w_small_gun_armor_threshold", 8f))
        {
            Plate("armor_turret", placed.SideArmorInches ?? armor.TurretInches, 1.6f, 3.15f, 25f, "w_armor_turret", 0.06f);
            Plate("armor_turret_top", placed.TopArmorInches ?? armor.TurretTopInches, 1.7f, 2.5f, 25f, "w_armor_turret_top", 0.03f, 2f);
        }
        else
        {
            Plate("small_gun_side", placed.SideArmorInches ?? armor.SecondaryTurretInches, 1.7f, 2.5f, 10f, "w_small_gun_side_armor_weight_threshold", 0.2f);
            Plate("small_gun_top", placed.TopArmorInches ?? armor.SecondaryTurretInches * 0.5f, 1.7f, 2.5f, 10f, "w_small_gun_top_armor_weight_threshold", 0.1f);
        }
        if (gun.CaliberInch >= p.GetFloat("w_armor_barbette_gun_caliber_threshold", 5f))
            Plate("armor_turret_barbette", placed.BarbetteArmorInches ?? armor.BarbetteInches, 1f, 3f, 15f, "w_armor_barbette_turret", 0.03f);
    }

    /// <summary>
    /// A gun with a widened bore. Its turret weight moves toward the larger of its own and 97.5% of the next calibre's,
    /// and its barrel and shell weights for the mark toward 97.5% of the next calibre's, by the widening in inches
    /// (clamped to 0..1). Without a next calibre nothing changes.
    /// </summary>
    public static GunSpec Bored(GunSpec gun, GunSpec? next, float boreInches, int grade)
    {
        if (next is null) return gun;
        float t = Math.Clamp(boreInches, 0f, 1f);
        if (t == 0f) return gun;
        const float Scale = 0.975f;
        var own = gun.Mark(grade);
        var larger = next.Mark(grade);
        var mark = own with
        {
            BarrelWeight = Lerp(own.BarrelWeight, larger.BarrelWeight * Scale, t),
            ShellWeightKg = Lerp(own.ShellWeightKg, larger.ShellWeightKg * Scale, t),
        };
        var marks = gun.Marks.Count == 0 ? new[] { mark }
            : gun.Marks.Select((m, i) => i == Math.Clamp(grade, 1, gun.Marks.Count) - 1 ? mark : m).ToArray();
        return gun with { BaseWeight = Lerp(gun.BaseWeight, MathF.Max(next.BaseWeight * Scale, gun.BaseWeight), t), Marks = marks };
    }

    /// <summary>
    /// The price multiplier shared by a gun's turret, barrels and armour: the gun part cost technology plus the extra
    /// cost of the gun's length step, when the design has one.
    /// </summary>
    public static float GunCost(float caliberInch, bool casemate, DesignTech tech, ParamStore p, float? length = null) =>
        tech.PartCost("gun") + (length is { } l ? GunLength(caliberInch, casemate, tech, p, l,
            p.GetFloat("gun_length_extra_cost_min", -0.2f), p.GetFloat("gun_length_extra_cost_max", 0.3f)) : 0f);

    /// <summary>
    /// Remaps a gun's length step, without clamping, from the shortest allowed length to the longest researched one onto
    /// <paramref name="low"/>..<paramref name="high"/>. Guns above two inches use the main gun limits, smaller ones the
    /// casemate or small gun limits.
    /// </summary>
    public static float GunLength(float caliberInch, bool casemate, DesignTech tech, ParamStore p, float length, float low, float high)
    {
        bool large = caliberInch > 2f;
        float min = large ? p.GetFloat("min_gun_length_mod", -20f) : p.GetFloat("min_casemate_length_mod", -10f);
        float max = tech.Maxima.GetValueOrDefault(large ? "tech_gun_length_limit" : casemate ? "tech_gun_length_limit_casemates" : "tech_gun_length_limit_small");
        return max == min ? low : low + (length - min) / (max - min) * (high - low);
    }

    /// <summary>Ammunition price multiplier: the shell cost technology plus the AP and HE costs weighted by the rounds carried.</summary>
    public static float ShellCost(int ammo, DesignTech tech, ParamStore p, float apRatioPercent = 0f)
    {
        float cost = tech.Reduce("shell_cost");
        if (ammo <= 0) return cost;
        var (ap, he) = AmmoSplit(ammo, p, apRatioPercent);
        return cost + (ap * tech.Reduce("ap_cost") + he * tech.Reduce("he_cost")) / ammo;
    }

    /// <summary>The crew quarters factor: 0 cramped, 1 standard, 2 spacious.</summary>
    public static float QuartersFactor(int quarters, ParamStore p) =>
        Lerp(p.GetFloat("crew_quarters_min", 0.7f), p.GetFloat("crew_quarters_max", 1f), quarters / 2f);

    public static int TotalCrew(ShipBlueprint design, PartSpec hull, ShipCatalog catalog, ParamStore p)
    {
        float crew = hull.Crew + design.PlacedParts.Sum(x => catalog.Parts.TryGetValue(x.PartName, out var part) ? part.Crew : 0f);
        float load = hull.TonnageMax > 0f ? design.TargetDisplacementTons / hull.TonnageMax : 1f;
        return (int)MathF.Round(crew * load * p.GetFloat("hull_crew_base_factor", 1f) * QuartersFactor(design.Quarters, p), MidpointRounding.ToEven);
    }

    public static (float Crew, float Quarters) CrewWeight(int crew, float tonnage, float hullWeightRatio, int operatingRange, int quarters, DesignTech tech, ParamStore p)
    {
        float people = crew * Lerp(p.GetFloat("crew_weight_min", 0.2f), p.GetFloat("crew_weight_max", 0.5f), operatingRange / 4f);
        float rooms = MathF.Pow(tech.HullWeight * tonnage * hullWeightRatio, p.GetFloat("quarters_weight_expfactor", 0.5f))
            * people * p.GetFloat("quarters_weight_linearfactor", 0.015f) * QuartersFactor(quarters, p);
        return (people, rooms);
    }

    /// <summary>Training and quarters, which the game adds on top of the priced rows.</summary>
    /// <summary>Tons of mines, minesweeping gear and depth charges: the summed <c>minesweight</c>, <c>minesweep_weight</c> and <c>depth_charge</c> effects.</summary>
    public static float MineWeight(DesignTech tech) =>
        tech.Effects.GetValueOrDefault("minesweight") + tech.Effects.GetValueOrDefault("minesweep_weight") + tech.Effects.GetValueOrDefault("depth_charge");

    /// <summary>The price of those tons. Depth charges are priced with the mine rate.</summary>
    public static float MineCost(DesignTech tech, ParamStore p) =>
        tech.Effects.GetValueOrDefault("minesweight") * p.GetFloat("mines_cost_mod", 2.75f)
        + tech.Effects.GetValueOrDefault("minesweep_weight") * p.GetFloat("minesweep_cost_mod", 3.75f)
        + tech.Effects.GetValueOrDefault("depth_charge") * p.GetFloat("mines_cost_mod", 3.5f);

    public static float ExtraCost(float rowCost, float quartersWeight, int crewTraining, int quarters, ParamStore p, bool chargeTraining = true) =>
        (chargeTraining
            ? rowCost * Lerp(p.GetFloat("training_cost_min", 0.00001f), p.GetFloat("training_cost_max", 0.00008f), crewTraining / 100f) * QuartersFactor(quarters, p)
            : 0f)
        + quartersWeight * p.GetFloat("quarters_weight_to_cost_mod", 3000f);
}
