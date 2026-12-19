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

/// <summary>
/// The game's stat table. Parts carry stat values; a ship's total for a stat combines its parts' values with the
/// stat's operation, and effects turn those totals into multipliers.
/// </summary>
public sealed partial class ShipStatTable
{
    /// <summary>Stats whose effects follow the hull's beam and draught rather than a total; not yet modelled, so neutral.</summary>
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

    /// <summary>
    /// The ship's total for a stat over its parts: the largest value for a "max" stat, otherwise the sum.
    /// Technology contributions are not included.
    /// </summary>
    public float Total(string stat, IEnumerable<IReadOnlyDictionary<string, float>> parts)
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

    /// <summary>
    /// The multiplier for an effect: each stat that drives it maps its total from 0..100 onto the effect's two
    /// percentages (the total clamped to 0..200 first), and the resulting factors multiply. 1 when nothing drives it.
    /// </summary>
    public float Effect(string effect, Func<string, float> total)
    {
        float product = 1f;
        foreach (var stat in _stats.Values)
        {
            if (HullShapeStats.Contains(stat.Name)) continue;
            foreach (var e in stat.Effects)
            {
                if (e.Effect != effect) continue;
                float value = Math.Clamp(total(stat.Name), 0f, 200f);
                float percent = Math.Clamp(e.AtZero + (e.AtHundred - e.AtZero) * value / 100f, -99.99f, 3000f);
                product *= 1f + percent / 100f;
            }
        }
        return product;
    }

    /// <summary>
    /// How far away a ship can be seen, in metres: its parts' summed <c>vis</c>, scaled by the <c>vis_mod</c> effect and
    /// by its tonnage across the hull's range (0.9 at the lightest to 1.05 at the heaviest).
    /// </summary>
    public float Visibility(IReadOnlyList<IReadOnlyDictionary<string, float>> parts, float tonnage, float tonnageMin, float tonnageMax)
    {
        float size = tonnageMax > tonnageMin ? 0.9f + (tonnage - tonnageMin) / (tonnageMax - tonnageMin) * 0.15f : 1f;
        return Total("vis", parts) * Effect("vis_mod", stat => Total(stat, parts)) * size;
    }

    /// <summary>How far beyond a target's own visibility a ship sees, in metres: summed <c>spot</c> plus the best <c>tspot</c>.</summary>
    public float Spotting(IReadOnlyList<IReadOnlyDictionary<string, float>> parts) => Total("spot", parts) + Total("tspot", parts);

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
