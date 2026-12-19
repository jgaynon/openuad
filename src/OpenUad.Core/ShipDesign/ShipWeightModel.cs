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

    // Value equality, including the stat percentages by content rather than by dictionary reference.
    public bool Equals(DesignTech? other) =>
        other is not null && HpPerTon.Equals(other.HpPerTon) && EngineWeight.Equals(other.EngineWeight) &&
        BoilerWeight.Equals(other.BoilerWeight) && EngineCost.Equals(other.EngineCost) && HullWeight.Equals(other.HullWeight) &&
        ArmorWeight.Equals(other.ArmorWeight) && ArmorCost.Equals(other.ArmorCost) && FuelWeight.Equals(other.FuelWeight) &&
        WeaponDamageBonus.Equals(other.WeaponDamageBonus) && GunDamageReceived.Equals(other.GunDamageReceived) &&
        StatPercents.Count == other.StatPercents.Count &&
        StatPercents.All(p => other.StatPercents.TryGetValue(p.Key, out float v) && v.Equals(p.Value));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (float v in new[] { HpPerTon, EngineWeight, BoilerWeight, EngineCost, HullWeight, ArmorWeight, ArmorCost,
            FuelWeight, WeaponDamageBonus, GunDamageReceived }) hash.Add(v);
        foreach (var p in StatPercents.OrderBy(p => p.Key, StringComparer.Ordinal)) { hash.Add(p.Key); hash.Add(p.Value); }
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
        if (best is null) return new DesignTech { WeaponDamageBonus = weaponBonus, StatPercents = statPercents };
        // These effects merge as "reduce": a positive value lowers the multiplier, which never goes below zero.
        float Reduce(string name) => Math.Max(0f, 1f - 0.01f * best.Effects.GetValueOrDefault(name));
        return new DesignTech
        {
            HpPerTon = best.Effects["hp"],
            EngineWeight = Reduce("engine"),
            BoilerWeight = Reduce("boiler"),
            EngineCost = Reduce("engine_c"),
            FuelWeight = Reduce("fuel"),
            WeaponDamageBonus = weaponBonus,
            StatPercents = statPercents,
        };
    }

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

    public static float EngineWeight(ShipTypeSpec type, float tonnage, float speedKnots, float limiterKnots, DesignTech tech) =>
        tech.HpPerTon <= 0f ? 0f
            : Horsepower(type, tonnage, speedKnots) / tech.HpPerTon * (0.55f * tech.EngineWeight + 0.45f * tech.BoilerWeight)
                * (1f + SpeedPenalty(speedKnots, limiterKnots)) * type.EngineWeightMod * Lerp(0.061f, 0.04f, tonnage / 120000f);

    public static float HullWeight(float hullWeightRatio, float tonnage, float citadelLength, DesignTech tech, ParamStore p) =>
        hullWeightRatio * p.GetFloat("w_hull_weight_modifier", 0.7f) * tonnage * tech.HullWeight
            * (1f + citadelLength * p.GetFloat("w_citadel_length", 0.001f)) * Lerp(1.275f, 0.612f, tonnage / 130000f);

    public static float BeltWeight(float inches, float tonnage, float citadelShare, string shipType, DesignTech tech, ParamStore p) =>
        CitadelPlate(inches, 18f, p.GetFloat("w_armor_belt", 0.007490637f), tonnage, citadelShare,
            shipType is "dd" or "cl" ? 2f : shipType == "ca" ? 1.8f : 1f, tech);

    public static float DeckWeight(float inches, float tonnage, float citadelShare, string shipType, DesignTech tech, ParamStore p) =>
        CitadelPlate(inches, 21f, p.GetFloat("w_armor_deck", 0.011235955f), tonnage, citadelShare,
            shipType is "dd" or "cl" ? 2f : shipType == "ca" ? 1.4f : 1f, tech);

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

    /// <summary>AP and HE rounds carried per gun; the AP share is rounded up.</summary>
    public static (int Ap, int He) AmmoSplit(int ammo, ParamStore p)
    {
        int ap = Math.Clamp((int)MathF.Ceiling(Math.Clamp(ammo * p.GetFloat("ap_base_ratio", 0.6f), 0f, ammo)), 0, ammo);
        return (ap, ammo - ap);
    }

    /// <summary>Weight of one gun group's ammunition. The game does not multiply this by the number of barrels.</summary>
    public static float AmmoWeight(GunSpec gun, int grade, ParamStore p)
    {
        if (gun.Ammo <= 0) return 0f;
        var (ap, he) = AmmoSplit(gun.Ammo, p);
        float average = gun.Mark(grade).ShellWeightKg
            * (ap * p.GetFloat("ap_base_weight_modifier", 1.25f) + he * p.GetFloat("he_base_weight_modifier", 0.9f)) / gun.Ammo;
        return gun.Ammo * 2.5f * average / 1000f;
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

        Add("hull", hull, ShipMaterial.Hull, HullWeight(hull.HullWeightRatio, t, design.CitadelLength, tech, p),
            Lerp(1.62f, 26f, t / 150000f) * 0.0675f * 4f); // (C + 1) squared with no hull cost technology

        if (catalog.ShipTypes.TryGetValue(cls, out var type))
        {
            float limiter = hull.SpeedLimiter > 0f ? hull.SpeedLimiter : 32.5f;
            float engineCost = 1f + tech.EngineCost;
            Add("engines", hull, ShipMaterial.Engine, EngineWeight(type, t, design.DesignSpeedKnots, limiter, tech),
                engineCost * engineCost * Lerp(0.5f, 0.75f, t / 150000f)
                    * Lerp(1f, 0.22f, 0.5f * design.DesignSpeedKnots * KnotsToMetersPerSecond / limiter));
        }

        float plateCost = tech.ArmorCost * Lerp(5f, 11f, t / 200000f);
        // The game counts a share that is not positive as the whole length.
        static float Share(float ratio) => ratio <= 0f ? 1f : ratio;
        float rest = (1f - design.CitadelShare) * 0.5f, central = Share(design.CitadelShare);
        float beltEnd = p.GetFloat("w_armor_belt_extended", 0.0032467532f), deckEnd = p.GetFloat("w_armor_deck_extended", 0.0048076925f);
        Add("armor_belt", hull, ShipMaterial.Armor, BeltWeight(armor.BeltInches, t, central, cls, tech, p), plateCost);
        Add("armor_deck", hull, ShipMaterial.Armor, DeckWeight(armor.DeckInches, t, central, cls, tech, p), plateCost);
        foreach (var (side, end) in new[] { ("bow", Share(design.BowShare ?? rest)), ("stern", Share(design.SternShare ?? rest)) })
        {
            Add("armor_belt_" + side, hull, ShipMaterial.Armor, EndPlate(armor.BeltExtendedInches, beltEnd, t, end, cls, tech), plateCost);
            Add("armor_deck_" + side, hull, ShipMaterial.Armor, EndPlate(armor.DeckExtendedInches, deckEnd, t, end, cls, tech), plateCost);
        }

        float rangePercent = Lerp(p.GetFloat("w_op_range_min", 3f), p.GetFloat("w_op_range_max", 15f), design.OperatingRange / 5f);
        Add("op_range", hull, ShipMaterial.Fuel, t * tech.FuelWeight * rangePercent / 100f, Lerp(11f, 20f, t / 150000f));
        float survPercent = Lerp(p.GetFloat("w_survivability_min", 0f), p.GetFloat("w_survivability_max", 10f), design.Survivability / 4f);
        Add("survivability", hull, ShipMaterial.Surv, t * tech.HullWeight * Lerp(1f, 1.33f, t / 90000f) * survPercent / 100f, Lerp(15f, 20f, t / 150000f));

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
                        Add("torpedo", part, ShipMaterial.Torpedo, tube.BaseWeight * TorpedoTubeRow.At(tube.Weight, placed.Grade),
                            tube.BaseCost * TorpedoTubeRow.At(tube.Cost, placed.Grade));
                    break;
                default:
                    if (part.Type == "tower_main") mainTower = part.Weight;
                    else if (part.Type == "tower_sec") otherTower = part.Weight;
                    float raw = 1.25f * Math.Max(0f, part.Weight);
                    if (part.Type == "barbette" && placed.CarriesGun)
                        raw += armor.BarbetteInches * 25.4f * p.GetFloat("w_super_barbette", 0.01f) * Math.Max(0f, part.Weight);
                    rows.Add(new WeightRow("part", part.Name, ShipMaterial.Raw, raw, Math.Max(0f, part.Cost) * 1.9f));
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
        string key = ((int)MathF.Round(placed.CaliberOverride ?? part.CaliberInches)).ToString(CultureInfo.InvariantCulture);
        if (!catalog.Guns.TryGetValue(key, out var gun)) return;
        int barrels = placed.BarrelsOverride ?? part.Barrels;
        bool casemate = part.MountPoints.Contains("casemate");
        float turret = TurretWeight(gun, barrels, casemate, placed.WeightModifier, p);
        add("turret", part, ShipMaterial.Turret, turret, 1f);
        add("turret_barrels", part, ShipMaterial.Barrel, barrels * gun.Mark(placed.Grade).BarrelWeight * placed.WeightModifier, 1f);
        add("ammo", part, ShipMaterial.Ammo, AmmoWeight(gun, placed.Grade, p), 1f);

        void Plate(string name, float d, float low, float high, float limit, string param, float fallback, float cost = 1f) =>
            add(name, part, ShipMaterial.Armor, d * Lerp(low, high, d / limit) * p.GetFloat(param, fallback) * turret * tech.ArmorWeight, tech.ArmorCost * cost);

        if (casemate)
        {
            Plate("casemate_side", armor.SecondaryTurretInches, 1.1f, 1.65f, 7f, "w_casemate_gun_side_armor_weight_threshold", 0.4f);
            Plate("casemate_top", armor.SecondaryTurretInches * 0.5f, 1.1f, 1.65f, 7f, "w_casemate_gun_top_armor_weight_threshold", 0.3f);
            return;
        }
        if (placed.IsMainGun)
        {
            Plate("armor_turret", armor.TurretInches, 1.6f, 3.15f, 25f, "w_armor_turret", 0.06f);
            Plate("armor_turret_top", armor.TurretTopInches, 1.7f, 2.5f, 25f, "w_armor_turret_top", 0.03f, 2f);
        }
        else
        {
            Plate("small_gun_side", armor.SecondaryTurretInches, 1.7f, 2.5f, 10f, "w_small_gun_side_armor_weight_threshold", 0.2f);
            Plate("small_gun_top", armor.SecondaryTurretInches * 0.5f, 1.7f, 2.5f, 10f, "w_small_gun_top_armor_weight_threshold", 0.1f);
        }
        if (gun.CaliberInch >= p.GetFloat("w_armor_barbette_gun_caliber_threshold", 5f))
            Plate("armor_turret_barbette", armor.BarbetteInches, 1f, 3f, 15f, "w_armor_barbette_turret", 0.03f);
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
    public static float ExtraCost(float rowCost, float quartersWeight, int crewTraining, int quarters, ParamStore p) =>
        rowCost * Lerp(p.GetFloat("training_cost_min", 0.00001f), p.GetFloat("training_cost_max", 0.00008f), crewTraining / 100f) * QuartersFactor(quarters, p)
        + quartersWeight * p.GetFloat("quarters_weight_to_cost_mod", 3000f);
}
