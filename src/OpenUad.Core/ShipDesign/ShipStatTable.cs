using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using OpenUad.Data;

namespace OpenUad.Core.ShipDesign;

/// <summary>One effect a stat drives: the percentage change at a stat value of 0 and at 100.</summary>
public sealed record ShipStatEffect(string Effect, float AtZero, float AtHundred);

/// <summary>A ship stat: how the parts' values combine, and which effects it drives.</summary>
public sealed record ShipStatDefinition(string Name, string Operation, IReadOnlyList<ShipStatEffect> Effects);

/// <summary>The hull's beam and draught sliders (percent) and the ranges its hull allows.</summary>
public readonly record struct HullShape(float Beam, float BeamMin, float BeamMax, float Draught, float DraughtMin, float DraughtMax)
{
    /// <summary>A design with both sliders at zero, as OpenUAD's own designs are.</summary>
    public static HullShape Neutral(PartSpec hull) =>
        new(0f, hull.BeamMin, hull.BeamMax, 0f, hull.DraughtMin, hull.DraughtMax);
}

/// <summary>
/// The game's stat table. Parts carry stat values; a ship's total for a stat combines its parts' values with the
/// stat's operation, and effects turn those totals into multipliers.
/// </summary>
public sealed partial class ShipStatTable
{
    /// <summary>Stats whose effects follow the hull's beam and draught sliders rather than a total.</summary>
    private static readonly HashSet<string> HullShapeStats = new(StringComparer.Ordinal) { "beam", "draught" };
    private readonly Dictionary<string, ShipStatDefinition> _stats = new(StringComparer.Ordinal);

    public ShipStatTable(IEnumerable<ShipStatDefinition> stats)
    {
        foreach (var stat in stats) _stats[stat.Name] = stat;
    }

    public static ShipStatTable FromGameData(LoadedGameData data)
    {
        var table = data.GetTable("stats");
        var stats = new List<ShipStatDefinition>();
        if (table is not null)
            foreach (string id in table.Order)
                if (table.Rows.TryGetValue(id, out var row))
                    stats.Add(new ShipStatDefinition(id, row.GetValueOrDefault("op", "").Trim(), ParseEffects(row.GetValueOrDefault("effect", ""))));
        return new ShipStatTable(stats);
    }

    public bool Has(string stat) => _stats.ContainsKey(stat);

    /// <summary>The effects a stat drives; empty for an unknown stat.</summary>
    public IReadOnlyList<ShipStatEffect> EffectsOf(string stat) =>
        _stats.TryGetValue(stat, out var definition) ? definition.Effects : Array.Empty<ShipStatEffect>();

    /// <summary>
    /// The ship's total for a stat over its parts: the largest value for a "max" stat, otherwise the sum. With
    /// <paramref name="techPercent"/>, technology then adds its percentage of that total for each stat it names.
    /// </summary>
    public float Total(string stat, IEnumerable<IReadOnlyDictionary<string, float>> parts,
        IReadOnlyDictionary<string, float>? techPercent = null)
    {
        float basic = PartsTotal(stat, parts);
        return techPercent is not null && techPercent.TryGetValue(stat, out float percent) && float.IsFinite(percent)
            ? basic + basic * percent / 100f
            : basic;
    }

    private float PartsTotal(string stat, IEnumerable<IReadOnlyDictionary<string, float>> parts)
    {
        bool max = _stats.TryGetValue(stat, out var definition) && definition.Operation == "max";
        float total = 0f;
        bool any = false;
        foreach (var part in parts)
        {
            if (!part.TryGetValue(stat, out float value) || !float.IsFinite(value)) continue;
            total = !any ? value : max ? MathF.Max(total, value) : total + value;
            any = true;
        }
        return total;
    }

    /// <summary>One stat's factor on an effect for a total, clamped to 0..200 and mapped from 0..100 onto its percentages.</summary>
    public static float Factor(ShipStatEffect effect, float total) =>
        FactorAt(effect, Math.Clamp(total, 0f, 200f) / 100f);

    private static float FactorAt(ShipStatEffect effect, float fraction)
    {
        float percent = Math.Clamp(effect.AtZero + (effect.AtHundred - effect.AtZero) * fraction, -99.99f, 3000f);
        return 1f + percent / 100f;
    }

    /// <summary>
    /// The multiplier for an effect: each stat that drives it maps its total from 0..100 onto the effect's two
    /// percentages (the total clamped to 0..200 first), and the resulting factors multiply. 1 when nothing drives it.
    /// Beam and draught instead map the slider's place in the hull's range, unclamped; without a
    /// <paramref name="shape"/>, or for a hull with no range, they are neutral.
    /// </summary>
    public float Effect(string effect, Func<string, float> total, HullShape? shape = null)
    {
        float product = 1f;
        foreach (var stat in _stats.Values)
        {
            bool hullShape = HullShapeStats.Contains(stat.Name);
            float? position = null;
            if (hullShape)
            {
                if (shape is not { } s) continue;
                var (value, min, max) = stat.Name == "beam" ? (s.Beam, s.BeamMin, s.BeamMax) : (s.Draught, s.DraughtMin, s.DraughtMax);
                if (!(max > min) || !float.IsFinite(value)) continue;
                position = (value - min) / (max - min);
            }
            foreach (var e in stat.Effects)
            {
                if (e.Effect != effect) continue;
                product *= position is float p ? FactorAt(e, p) : Factor(e, total(stat.Name));
            }
        }
        return product;
    }

    /// <summary>
    /// The multiplier on engine weight from the hull's form and its beam and draught sliders. This is the game's "crude"
    /// stat effect: the parts' raw totals without technology, every stat (beam and draught included) clamped to 0..200
    /// and mapped onto its percentages, and the percentages summed rather than multiplied, the sum held to -99.2..3000.
    /// </summary>
    public float EngineWeight(IEnumerable<IReadOnlyDictionary<string, float>> parts, HullShape shape) =>
        CrudeEffect("engine_weight", parts, shape);

    /// <summary>The game's "crude" stat effect for <paramref name="effect"/>; see <see cref="EngineWeight"/>.</summary>
    public float CrudeEffect(string effect, IEnumerable<IReadOnlyDictionary<string, float>> parts, HullShape shape)
    {
        var list = parts as IReadOnlyList<IReadOnlyDictionary<string, float>> ?? new List<IReadOnlyDictionary<string, float>>(parts);
        float sum = 0f;
        foreach (var stat in _stats.Values)
        {
            float? value = null;
            if (HullShapeStats.Contains(stat.Name))
            {
                var (slider, min, max) = stat.Name == "beam" ? (shape.Beam, shape.BeamMin, shape.BeamMax) : (shape.Draught, shape.DraughtMin, shape.DraughtMax);
                if (!(max > min) || !float.IsFinite(slider)) continue;
                value = (slider - min) / (max - min) * 100f;
            }
            foreach (var e in stat.Effects)
            {
                if (e.Effect != effect) continue;
                float v = Math.Clamp(value ?? Total(stat.Name, list), 0f, 200f);
                sum += e.AtZero + (e.AtHundred - e.AtZero) * v / 100f;
            }
        }
        return 1f + 0.01f * Math.Clamp(sum, -99.2f, 3000f);
    }

    /// <summary>
    /// How far away a ship can be seen, in metres: its parts' summed <c>vis</c>, scaled by the <c>vis_mod</c> effect and
    /// by its tonnage across the hull's range (0.9 at the lightest to 1.05 at the heaviest).
    /// </summary>
    public float Visibility(IReadOnlyList<IReadOnlyDictionary<string, float>> parts, float tonnage, float tonnageMin, float tonnageMax,
        HullShape? shape = null, IReadOnlyDictionary<string, float>? techPercent = null)
    {
        float size = tonnageMax > tonnageMin ? 0.9f + (tonnage - tonnageMin) / (tonnageMax - tonnageMin) * 0.15f : 1f;
        return Total("vis", parts, techPercent) * Effect("vis_mod", stat => Total(stat, parts, techPercent), shape) * size;
    }

    /// <summary>How far beyond a target's own visibility a ship sees, in metres: summed <c>spot</c> plus the best <c>tspot</c>.</summary>
    public float Spotting(IReadOnlyList<IReadOnlyDictionary<string, float>> parts, IReadOnlyDictionary<string, float>? techPercent = null) =>
        Total("spot", parts, techPercent) + Total("tspot", parts, techPercent);

    /// <summary>Reads an effect list such as <c>"hit_size(0;+60), vis_mod(0;+55)"</c>; malformed entries are skipped.</summary>
    public static IReadOnlyList<ShipStatEffect> ParseEffects(string raw)
    {
        var effects = new List<ShipStatEffect>();
        foreach (Match m in EffectPattern().Matches(raw))
        {
            if (float.TryParse(m.Groups[2].Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float atZero) &&
                float.TryParse(m.Groups[3].Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float atHundred) &&
                float.IsFinite(atZero) && float.IsFinite(atHundred))
                effects.Add(new ShipStatEffect(m.Groups[1].Value, atZero, atHundred));
        }
        return effects;
    }

    [GeneratedRegex(@"([A-Za-z_][A-Za-z0-9_]*)\s*\(\s*([^;()]*);([^;()]*)\)")]
    private static partial Regex EffectPattern();
}
