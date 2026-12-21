using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using OpenUad.Data;

namespace OpenUad.Core.ShipDesign;

public sealed record PartSpec(
    string Name,
    string Type,
    string Model,
    float Weight,
    float Cost,
    float Crew,
    float Caliber,
    int Barrels,
    float TonnageMin,
    float TonnageMax,
    float MaxAllowedCaliber)
{
    private static readonly IReadOnlySet<string> NoTokens = new HashSet<string>();

    public string DisplayName { get; init; } = "";
    /// <summary>Uniform model scale; the game assigns it to the prefab root, replacing the prefab's own scale.</summary>
    public float Scale { get; init; } = 1f;
    public float CostMod { get; init; } = 1f;
    public int SectionsMin { get; init; } = 1;
    public int SectionsMax { get; init; } = 1;
    public float HullWeightRatio { get; init; }
    /// <summary>The range of the hull's beam and draught sliders, in percent; equal bounds mean no range.</summary>
    public float BeamMin { get; init; }
    public float BeamMax { get; init; }
    public float DraughtMin { get; init; }
    public float DraughtMax { get; init; }
    public float? BeamDisplacementExponent { get; init; }
    public float? DraughtDisplacementExponent { get; init; }
    public float SpeedLimiter { get; init; }
    /// <summary>Mount kinds this part fits, such as <c>center</c>, <c>si_barbette</c> or <c>casemate</c>.</summary>
    public IReadOnlySet<string> MountPoints { get; init; } = NoTokens;
    /// <summary>Nations that may use the part. Empty means every nation.</summary>
    public IReadOnlySet<string> Countries { get; init; } = NoTokens;
    public PartParams Params { get; init; } = PartParams.Empty;
    public IReadOnlyDictionary<string, float> Stats { get; init; } = new Dictionary<string, float>();

    /// <summary><c>parts.csv</c> stores millimetres; the mount limits and the hull maximum are in inches.</summary>
    public float CaliberInches => Caliber > 25f ? MathF.Round(Caliber / 25.4f) : Caliber;
}

public sealed record GunModelGrade(string Model, float Scale, float MaxScale, float WeightModifier, float LengthModifier);

/// <summary>One <c>partModels.csv</c> row. Rows whose <c>subName</c> is another row's name override it for some nations or ship types.</summary>
public sealed record GunModelSpec(
    string Name,
    string BaseName,
    IReadOnlySet<string> Countries,
    IReadOnlySet<string> ShipTypes,
    IReadOnlyList<GunModelGrade> Grades);

public sealed record GunSpec(
    string Name,
    float CaliberInch,
    float DamageMod,
    float ShootDelay,
    float HitChanceMult)
{
    /// <summary>Turret weight without barrels, in tons.</summary>
    public float BaseWeight { get; init; }
    /// <summary>Rounds per gun.</summary>
    public int Ammo { get; init; }
    /// <summary><c>K</c> in the accuracy curve <c>K^(x^b)</c>.</summary>
    public float HitChanceMaxRange { get; init; } = 0.01f;
    /// <summary><c>b</c> in the accuracy curve.</summary>
    public float HitChanceCurver { get; init; } = 1f;
    /// <summary>Scales the air drag on the gun's shells.</summary>
    public float DragX { get; init; } = 1f;
    /// <summary>Ladder-aiming progress added per double-shot salvo while ranging (&lt; 1).</summary>
    public float AimProgress { get; init; } = 0.05f;
    /// <summary>Multiplier for target-locked aim progress updates (&gt;= 1).</summary>
    public float LockedProgress { get; init; } = 50f;
    /// <summary>Minimum delay between ranging salvos while aim progress is below 1, in seconds (0 disables).</summary>
    public float AimSalvoDelay { get; init; }
    /// <summary>One column per gun mark, 1 to 5.</summary>
    public IReadOnlyList<GunMark> Marks { get; init; } = Array.Empty<GunMark>();

    /// <summary>Lower bound of the ship-level <c>shoot_timer_spread</c> delay between firing parts, in seconds.</summary>
    public float ShootDelayMin { get; init; }
    /// <summary>Upper bound of the ship-level <c>shoot_timer_spread</c> delay between firing parts, in seconds.</summary>
    public float ShootDelayMax { get; init; }

    public GunMark Mark(int grade) => Marks.Count == 0 ? new GunMark() : Marks[Math.Clamp(grade, 1, Marks.Count) - 1];
}

/// <summary>The per-mark columns of <c>guns.csv</c>: tons, rounds per minute, kilograms, m/s, metres and multipliers.</summary>
public sealed record GunMark(
    float BarrelWeight = 0f,
    float FireRate = 0f,
    float ShellWeightKg = 0f,
    float MuzzleVelocity = 0f,
    float RangeMeters = 0f,
    float Accuracy = 1f,
    float Penetration = 1f);

/// <summary>The design columns of <c>shipTypes.csv</c>.</summary>
public sealed record ShipTypeSpec(
    string Name,
    string DisplayName,
    float ShapeExpTonnage,
    float ShapeExpSpeed,
    float ShapeMult,
    float EngineWeightMod,
    float SpeedMin,
    float SpeedMax,
    float ArmorMax)
{
    /// <summary>Scales gun damage this type of ship receives.</summary>
    public float GunDamageTaken { get; init; } = 1f;
    /// <summary>The type's campaign range in km before technology and size (the <c>max_range</c> mark), if given.</summary>
    public float? MaxRangeKm { get; init; }
    /// <summary>Scales torpedo damage this type of ship receives.</summary>
    public float TorpedoDamageTaken { get; init; } = 1f;
    /// <summary>Ships of this type can lay a smoke screen (the type's <c>smoke</c> param).</summary>
    public bool CanLaySmoke { get; init; }
    /// <summary>Transports and hulls with <c>random_speed</c> draw their speed inside [SpeedMin, SpeedMax].</summary>
    public bool RandomSpeed { get; init; }
    /// <summary>Transports and hulls with <c>random_range</c> vary their operational range.</summary>
    public bool RandomRange { get; init; }
    /// <summary>The calibre range, in inches, counted as this type's main battery.</summary>
    public float MainFrom { get; init; }
    public float MainTo { get; init; } = 99f;
    /// <summary>0 to 1: how far, as a share of its weapon range, a screen of this type closes on the enemy.</summary>
    public float OptimalEnemyDistance { get; init; }
}

/// <summary>A <c>torpedoTubes.csv</c> row. The lists hold one multiplier per mark.</summary>
public sealed record TorpedoTubeRow(float BaseWeight, float BaseCost, IReadOnlyList<float> Weight, IReadOnlyList<float> Cost)
{
    public static float At(IReadOnlyList<float> marks, int grade) => marks.Count == 0 ? 1f : marks[Math.Clamp(grade, 1, marks.Count) - 1];
}

/// <summary>A <c>components.csv</c> row. <see cref="Weight"/> is the chance of picking it for a random design, not tons.</summary>
public sealed record ComponentSpec(
    string Name,
    string Type,
    float Weight);

public sealed record HullDataSpec(
    string Name,
    float Waterline,
    float StabilityForward,
    string Sectioning);

public sealed record MountSpec(
    string Key,
    string Parent,
    int Index,
    bool Enabled,
    float PosX,
    float PosY,
    float PosZ,
    float Rotation,
    string MountPosType,
    IReadOnlySet<string> Accepts,
    float CaliberMin,
    float CaliberMax,
    int BarrelsMin,
    int BarrelsMax,
    IReadOnlySet<string> CollisionFlags,
    float AngleLeft,
    float AngleRight);

/// <summary>
/// Typed Ship Designer catalog built from <see cref="LoadedGameData"/>
/// (<c>parts</c>, <c>guns</c>, <c>components</c>, <c>hullData</c>, <c>mounts</c>).
/// Binds every mount by its stable <c>parent/index</c> key to prevent mount-ID relocation bugs.
/// </summary>
public sealed class ShipCatalog
{
    private static readonly Regex Vec3Regex = new(
        @"^\(\s*([+-]?\d+(?:\.\d+)?)\s*,\s*([+-]?\d+(?:\.\d+)?)\s*,\s*([+-]?\d+(?:\.\d+)?)\s*\)$",
        RegexOptions.Compiled);

    public IReadOnlyDictionary<string, PartSpec> Parts { get; }
    public IReadOnlyDictionary<string, GunSpec> Guns { get; }
    public IReadOnlyDictionary<string, ComponentSpec> Components { get; }
    public IReadOnlyDictionary<string, HullDataSpec> HullData { get; }
    public IReadOnlyDictionary<string, MountSpec> Mounts { get; }
    public IReadOnlyDictionary<string, IReadOnlyList<MountSpec>> MountsByParent { get; }
    public IReadOnlyDictionary<string, ShipTypeSpec> ShipTypes { get; init; } = new Dictionary<string, ShipTypeSpec>();
    public IReadOnlyDictionary<string, TorpedoTubeRow> TorpedoTubes { get; init; } = new Dictionary<string, TorpedoTubeRow>();
    public IReadOnlyList<GunModelSpec> GunModels { get; init; } = Array.Empty<GunModelSpec>();
    /// <summary>The game's stat table; without it, stat effects on weights are neutral.</summary>
    public ShipStatTable? Stats { get; init; }

    /// <summary>
    /// Mirrors <c>Part.GetModelNameScale</c>: drop the <c>_side</c> suffix, take the first override that matches the
    /// nation and ship type, and fall back to the base row if that override has no model for the grade.
    /// </summary>
    /// <summary>
    /// Resolves the gun damage modifier for a gun mounted at <paramref name="actualCaliberInches"/>.
    /// The game rounds the actual caliber to one decimal of an inch, then lerps the table row for the
    /// whole inch toward the next row's value times 0.975 (never below the own value) by the fractional
    /// part. A caliber that rounds up to a whole inch uses that row unchanged.
    /// </summary>
    public float ResolveDamageMod(GunSpec gun, float actualCaliberInches)
    {
        float inches = MathF.Max(0f, actualCaliberInches);
        float rounded = MathF.Round(inches * 10f) / 10f;
        int whole = (int)MathF.Floor(rounded);
        float fraction = rounded - whole;
        if (fraction <= 1e-5f || !Guns.TryGetValue(whole.ToString(System.Globalization.CultureInfo.InvariantCulture), out var own)) return gun.DamageMod;
        if (!Guns.TryGetValue((whole + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), out var next)) return own.DamageMod;
        float target = MathF.Max(next.DamageMod * 0.975f, own.DamageMod);
        return own.DamageMod + (target - own.DamageMod) * fraction;
    }

    /// <summary>Returns a copy of <paramref name="gun"/> with <see cref="GunSpec.DamageMod"/> resolved for the caliber.</summary>
    public GunSpec ResolveGun(GunSpec gun, float actualCaliberInches) =>
        gun with { DamageMod = ResolveDamageMod(gun, actualCaliberInches) };

    public GunModelGrade? FindGunModel(string partName, string country, string shipType, int grade)
    {
        string name = partName.EndsWith("_side", StringComparison.Ordinal) ? partName[..^5] : partName;
        int index = Math.Clamp(grade, 1, 5) - 1;
        var match = GunModels.FirstOrDefault(m => m.BaseName == name && m.Name != name &&
            (m.Countries.Count == 0 || m.Countries.Contains(country)) &&
            (m.ShipTypes.Count == 0 || m.ShipTypes.Contains(shipType)));
        if (match is not null && match.Grades[index].Model.Length > 0) return match.Grades[index];
        var fallback = GunModels.FirstOrDefault(m => m.Name == name)?.Grades[index];
        return fallback is { Model.Length: > 0 } ? fallback : null;
    }

    public ShipCatalog(
        IReadOnlyDictionary<string, PartSpec> parts,
        IReadOnlyDictionary<string, GunSpec> guns,
        IReadOnlyDictionary<string, ComponentSpec> components,
        IReadOnlyDictionary<string, HullDataSpec> hullData,
        IReadOnlyDictionary<string, MountSpec> mounts)
    {
        Parts = parts;
        Guns = guns;
        Components = components;
        HullData = hullData;
        Mounts = mounts;

        var byParent = new Dictionary<string, List<MountSpec>>(StringComparer.Ordinal);
        foreach (var m in mounts.Values)
        {
            if (!byParent.TryGetValue(m.Parent, out var list))
            {
                list = new List<MountSpec>();
                byParent[m.Parent] = list;
            }
            list.Add(m);
        }
        MountsByParent = byParent.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<MountSpec>)kv.Value,
            StringComparer.Ordinal);
    }

    public static ShipCatalog FromGameData(LoadedGameData data)
    {
        var parts = new Dictionary<string, PartSpec>(StringComparer.Ordinal);
        if (data.GetTable("parts") is { } pt)
        {
            foreach (string id in pt.Order)
            {
                if (id is "default" or "start") continue;
                var r = pt.Rows[id];
                if (r.GetValueOrDefault("enabled", "").Trim() is "0" or "-1") continue;
                parts[id] = new PartSpec(
                    Name: id,
                    Type: r.GetValueOrDefault("type", "").Trim(),
                    Model: r.GetValueOrDefault("model", "").Trim(),
                    Weight: ParseFloat(r.GetValueOrDefault("weight", ""), 0f),
                    Cost: ParseFloat(r.GetValueOrDefault("cost", ""), 0f),
                    Crew: ParseFloat(r.GetValueOrDefault("crew", ""), 0f),
                    Caliber: ParseFloat(r.GetValueOrDefault("caliber", ""), 0f),
                    Barrels: (int)ParseFloat(r.GetValueOrDefault("barrels", ""), 0f),
                    TonnageMin: ParseFloat(r.GetValueOrDefault("tonnageMin", ""), 0f),
                    TonnageMax: ParseFloat(r.GetValueOrDefault("tonnageMax", ""), 0f),
                    MaxAllowedCaliber: ParseFloat(r.GetValueOrDefault("maxAllowedCaliber", ""), 0f))
                {
                    DisplayName = r.GetValueOrDefault("nameUi", "").Trim(),
                    Scale = ParseFloat(r.GetValueOrDefault("scale", ""), 1f),
                    CostMod = ParseFloat(r.GetValueOrDefault("costMod", ""), 1f),
                    SectionsMin = (int)ParseFloat(r.GetValueOrDefault("sectionsMin", ""), 1f),
                    SectionsMax = (int)ParseFloat(r.GetValueOrDefault("sectionsMax", ""), 1f),
                    HullWeightRatio = ParseFloat(r.GetValueOrDefault("hullWeightRatio", ""), 0f),
                    BeamMin = ReadWithDefault("beamMin", 0f),
                    BeamMax = ReadWithDefault("beamMax", 0f),
                    DraughtMin = ReadWithDefault("draughtMin", 0f),
                    DraughtMax = ReadWithDefault("draughtMax", 0f),
                    BeamDisplacementExponent = ReadExponent("beamCoef"),
                    DraughtDisplacementExponent = ReadExponent("draughtCoef"),
                    SpeedLimiter = ParseFloat(r.GetValueOrDefault("speedLimiter", ""), 32.5f),
                    MountPoints = ParseTokenSet(r.GetValueOrDefault("mountPoints", "")),
                    Countries = ParseTokenSet(r.GetValueOrDefault("countries", "")),
                    Params = PartParams.Parse(r.GetValueOrDefault("param", "")),
                    Stats = PartParams.ParseStats(r.GetValueOrDefault("stats", "")),
                };

                // An empty cell takes the value of the table's "default" row.
                float ReadWithDefault(string column, float fallback)
                {
                    float value = ParseFloat(pt.GetCell(id, column) ?? "", float.NaN);
                    if (!float.IsFinite(value))
                        value = ParseFloat(pt.GetCell("default", column) ?? "", float.NaN);
                    return float.IsFinite(value) ? value : fallback;
                }

                float? ReadExponent(string column)
                {
                    float value = ParseFloat(pt.GetCell(id, column) ?? "", float.NaN);
                    if (!float.IsFinite(value))
                        value = ParseFloat(pt.GetCell("default", column) ?? "", float.NaN);
                    return float.IsFinite(value) ? value : null;
                }
            }
        }

        var guns = new Dictionary<string, GunSpec>(StringComparer.Ordinal);
        if (data.GetTable("guns") is { } gt)
        {
            foreach (string id in gt.Order)
            {
                if (id is "default" or "start") continue;
                var r = gt.Rows[id];
                guns[id] = new GunSpec(
                    Name: id,
                    CaliberInch: ParseFloat(r.GetValueOrDefault("caliberInch", ""), 0f),
                    DamageMod: ParseFloat(r.GetValueOrDefault("damageMod", ""), 1f),
                    ShootDelay: ParseFloat(r.GetValueOrDefault("shootDelay", ""), 1f),
                    HitChanceMult: ParseFloat(r.GetValueOrDefault("hitChanceMult", ""), 1f))
                {
                    BaseWeight = ParseFloat(r.GetValueOrDefault("baseWeight", ""), 0f),
                    Ammo = (int)ParseFloat(r.GetValueOrDefault("ammo", ""), 0f),
                    HitChanceMaxRange = ParseFloat(r.GetValueOrDefault("hitChanceMaxRange", ""), 0.01f),
                    HitChanceCurver = ParseFloat(r.GetValueOrDefault("hitChanceCurver", ""), 1f),
                    DragX = ParseFloat(r.GetValueOrDefault("dragX", ""), 1f),
                    AimProgress = ParseFloat(r.GetValueOrDefault("aimProgress", ""), 0.05f),
                    LockedProgress = ParseFloat(r.GetValueOrDefault("lockedProgress", ""), 50f),
                    AimSalvoDelay = ParseFloat(r.GetValueOrDefault("aimSalvoDelay", ""), 0f),
                    ShootDelayMin = ParseFloat(r.GetValueOrDefault("shootDelayMin", ""), 0f),
                    ShootDelayMax = ParseFloat(r.GetValueOrDefault("shootDelayMax", ""), 0f),
                    Marks = Enumerable.Range(1, 5).Select(g => new GunMark(
                        ParseFloat(r.GetValueOrDefault($"barrelW_{g}", ""), 0f),
                        ParseFloat(r.GetValueOrDefault($"firerate_{g}", ""), 0f),
                        ParseFloat(r.GetValueOrDefault($"shellW_{g}", ""), 0f),
                        ParseFloat(r.GetValueOrDefault($"shellV_{g}", ""), 0f),
                        ParseFloat(r.GetValueOrDefault($"range_{g}", ""), 0f),
                        ParseFloat(r.GetValueOrDefault($"accuracy_{g}", ""), 1f),
                        ParseFloat(r.GetValueOrDefault($"penetration_{g}", ""), 1f))).ToArray(),
                };
            }
        }

        var components = new Dictionary<string, ComponentSpec>(StringComparer.Ordinal);
        if (data.GetTable("components") is { } ct)
        {
            foreach (string id in ct.Order)
            {
                if (id is "default" or "start") continue;
                var r = ct.Rows[id];
                if (r.GetValueOrDefault("enabled", "").Trim() is "0" or "-1") continue;
                components[id] = new ComponentSpec(
                    Name: id,
                    Type: r.GetValueOrDefault("type", "").Trim(),
                    Weight: ParseFloat(r.GetValueOrDefault("weight", ""), 0f));
            }
        }

        var hullData = new Dictionary<string, HullDataSpec>(StringComparer.Ordinal);
        if (data.GetTable("hullData") is { } ht)
        {
            foreach (string id in ht.Order)
            {
                var r = ht.Rows[id];
                hullData[id] = new HullDataSpec(
                    Name: id,
                    Waterline: ParseFloat(r.GetValueOrDefault("waterline", ""), 0f),
                    StabilityForward: ParseFloat(r.GetValueOrDefault("stabilityForward", ""), 0f),
                    Sectioning: r.GetValueOrDefault("sectioning", "cyclical").Trim());
            }
        }

        var mounts = new Dictionary<string, MountSpec>(StringComparer.Ordinal);
        if (data.GetTable("mounts") is { } mt)
        {
            foreach (string key in mt.Order)
            {
                var r = mt.Rows[key];
                string parent = r.GetValueOrDefault("parent", "").Trim();
                int index = (int)ParseFloat(r.GetValueOrDefault("index", ""), -1f);
                string enabledStr = r.GetValueOrDefault("enabled", "1").Trim();
                bool enabled = enabledStr is not ("0" or "false" or "f" or "n");
                var (px, py, pz) = ParseVec3(r.GetValueOrDefault("position", ""));
                mounts[key] = new MountSpec(
                    Key: key,
                    Parent: parent,
                    Index: index,
                    Enabled: enabled,
                    PosX: px,
                    PosY: py,
                    PosZ: pz,
                    Rotation: ParseFloat(r.GetValueOrDefault("rotation", ""), 0f),
                    MountPosType: r.GetValueOrDefault("mount_pos_type", "any").Trim(),
                    Accepts: ParseTokenSet(r.GetValueOrDefault("accepts", "")),
                    CaliberMin: ParseFloat(r.GetValueOrDefault("caliber_min", ""), 0f),
                    CaliberMax: ParseFloat(r.GetValueOrDefault("caliber_max", ""), 0f),
                    BarrelsMin: (int)ParseFloat(r.GetValueOrDefault("barrels_min", ""), 0f),
                    BarrelsMax: (int)ParseFloat(r.GetValueOrDefault("barrels_max", ""), 0f),
                    CollisionFlags: ParseTokenSet(r.GetValueOrDefault("collision", "")),
                    AngleLeft: ParseFloat(r.GetValueOrDefault("angle_left", ""), 0f),
                    AngleRight: ParseFloat(r.GetValueOrDefault("angle_right", ""), 0f));
            }
        }

        var gunModels = new List<GunModelSpec>();
        if (data.GetTable("partModels") is { } gm)
        {
            foreach (string id in gm.Order)
            {
                if (id is "default" or "start") continue;
                var r = gm.Rows[id];
                if (r.GetValueOrDefault("enabled", "").Trim() is "0" or "-1") continue;
                var grades = new GunModelGrade[5];
                for (int g = 1; g <= 5; g++)
                {
                    float scale = ParseFloat(r.GetValueOrDefault($"scale_{g}", ""), 1f);
                    grades[g - 1] = new GunModelGrade(
                        r.GetValueOrDefault($"model_{g}", "").Trim(),
                        scale,
                        ParseFloat(r.GetValueOrDefault($"max_scale_{g}", ""), scale),
                        ParseFloat(r.GetValueOrDefault($"weight_modifier_{g}", ""), 1f),
                        ParseFloat(r.GetValueOrDefault($"caliber_length_modifier_{g}", ""), 1f));
                }
                gunModels.Add(new GunModelSpec(id,
                    r.GetValueOrDefault("subName", "").Trim(),
                    ParseTokenSet(r.GetValueOrDefault("countries", "")),
                    ParseTokenSet(r.GetValueOrDefault("shipTypes", "")),
                    grades));
            }
        }

        var shipTypes = new Dictionary<string, ShipTypeSpec>(StringComparer.OrdinalIgnoreCase);
        if (data.GetTable("shipTypes") is { } st)
        {
            foreach (string id in st.Order)
            {
                if (id is "default" or "start") continue;
                var r = st.Rows[id];
                float Col(string name, float fallback) => ParseFloat(r.GetValueOrDefault(name, ""), fallback);
                var marks = PartParams.ParseStats(r.GetValueOrDefault("param", ""));
                shipTypes[id] = new ShipTypeSpec(id, r.GetValueOrDefault("nameFull", id).Trim(),
                    Col("shapeExpTonnage", 4f), Col("shapeExpSpeed", 3f), Col("shapeMult", 0.00002f), Col("engineWeightMod", 1e-16f),
                    Col("speedMin", 0f), Col("speedMax", 0f), Col("armorMax", 0f))
                {
                    GunDamageTaken = 1f + marks.GetValueOrDefault("gun_damage") / 100f,
                    TorpedoDamageTaken = 1f + marks.GetValueOrDefault("torpedo_damage") / 100f,
                    CanLaySmoke = PartParams.Parse(r.GetValueOrDefault("param", "")).Tags.Contains("smoke"),
                    RandomSpeed = PartParams.Parse(r.GetValueOrDefault("param", "")).Tags.Contains("random_speed"),
                    RandomRange = PartParams.Parse(r.GetValueOrDefault("param", "")).Tags.Contains("random_range"),
                    MainFrom = Col("mainFrom", 0f),
                    MainTo = Col("mainTo", 99f),
                    OptimalEnemyDistance = Col("optimalEnemyDistance", 0f),
                    MaxRangeKm = marks.TryGetValue("max_range", out float maxRange) && maxRange > 0f ? maxRange : null,
                };
            }
        }

        var tubes = new Dictionary<string, TorpedoTubeRow>(StringComparer.Ordinal);
        if (data.GetTable("torpedoTubes") is { } tt)
        {
            foreach (string id in tt.Order)
            {
                if (id is "default" or "start") continue;
                var r = tt.Rows[id];
                float Col(string name) => ParseFloat(r.GetValueOrDefault(name, ""), 1f);
                tubes[id] = new TorpedoTubeRow(Col("baseTorpWeight"), Col("baseTorpCost"),
                    Enumerable.Range(1, 5).Select(g => Col($"torpW_{g}")).ToArray(),
                    Enumerable.Range(1, 5).Select(g => Col($"torpCost_{g}")).ToArray());
            }
        }

        return new ShipCatalog(parts, guns, components, hullData, mounts) { GunModels = gunModels, ShipTypes = shipTypes, TorpedoTubes = tubes, Stats = ShipStatTable.FromGameData(data) };
    }

    private static (float X, float Y, float Z) ParseVec3(string raw)
    {
        var m = Vec3Regex.Match(raw.Trim());
        if (!m.Success) return (0f, 0f, 0f);
        return (
            ParseFloat(m.Groups[1].Value, 0f),
            ParseFloat(m.Groups[2].Value, 0f),
            ParseFloat(m.Groups[3].Value, 0f));
    }

    private static HashSet<string> ParseTokenSet(string raw)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw)) return set;
        foreach (string tok in raw.Split(','))
        {
            string t = tok.Trim();
            if (t.Length > 0) set.Add(t);
        }
        return set;
    }

    private static float ParseFloat(string raw, float fallback)
    {
        // guns.csv writes ranges as "17,500".
        if (!string.IsNullOrWhiteSpace(raw) &&
            float.TryParse(raw.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out float v) &&
            float.IsFinite(v))
        {
            return v;
        }
        return fallback;
    }
}
