using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenUad.Data;

namespace OpenUad.Core.Battle;

/// <summary>One choosable battle condition, such as a time of day or a kind of weather.</summary>
public sealed record BattleConditionOption(string Group, string Id, string SubName, string Label, float AccuracyPercent)
{
    /// <summary>The percentage change this condition makes to detection ranges.</summary>
    public float DetectionPercent { get; init; }

    /// <summary>How often this condition is rolled when the battle does not choose; zero or less never rolls it.</summary>
    public float Weight { get; init; }
}

/// <summary>The conditions rolled for a battle; any can be missing when the table lacks that group.</summary>
public sealed record BattleWeather(BattleConditionOption? Daytime, BattleConditionOption? Weather,
    BattleConditionOption? Wind, BattleConditionOption? Waves)
{
    public BattleConditions Conditions => BattleConditionOptions.Conditions(Daytime, Weather, Wind, Waves);
}

/// <summary>
/// The time-of-day, weather, wind, sea and glare choices offered for a battle, read from the game's accuracy table.
/// Each group's rows become options; the group's own header row is skipped.
/// </summary>
public sealed class BattleConditionOptions
{
    public const string Daytime = "daytime", Weather = "weather", Wind = "wind", Waves = "waves", Glare = "glare";
    private static readonly string[] Groups = { Daytime, Weather, Wind, Waves, Glare };
    private readonly Dictionary<string, List<BattleConditionOption>> _groups = new(StringComparer.Ordinal);

    public BattleConditionOptions(IEnumerable<BattleConditionOption> options)
    {
        foreach (var option in options)
        {
            if (!Groups.Contains(option.Group)) continue;
            if (!_groups.TryGetValue(option.Group, out var list)) _groups[option.Group] = list = new List<BattleConditionOption>();
            list.Add(option);
        }
    }

    public static BattleConditionOptions FromGameData(LoadedGameData data)
    {
        var table = data.GetTable("accuracies");
        if (table is null) return new BattleConditionOptions(Array.Empty<BattleConditionOption>());
        var options = new List<BattleConditionOption>();
        foreach (string id in table.Order)
        {
            if (!table.Rows.TryGetValue(id, out var row)) continue;
            string group = row.GetValueOrDefault("type", ""), sub = row.GetValueOrDefault("subName", "");
            if (group.Length == 0 || sub.Length == 0) continue;
            float.TryParse(row.GetValueOrDefault("accuracy", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float accuracy);
            float.TryParse(row.GetValueOrDefault("detection", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float detection);
            float.TryParse(row.GetValueOrDefault("weight", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float weight);
            string label = row.GetValueOrDefault("nameUi", "");
            options.Add(new BattleConditionOption(group, id, sub, label.Length > 0 ? label : sub, float.IsFinite(accuracy) ? accuracy : 0f)
            {
                DetectionPercent = float.IsFinite(detection) ? detection : 0f,
                Weight = float.IsFinite(weight) ? weight : 0f,
            });
        }
        return new BattleConditionOptions(options);
    }

    /// <summary>The options in a group, in table order; empty when the table has none.</summary>
    public IReadOnlyList<BattleConditionOption> In(string group) =>
        _groups.TryGetValue(group, out var list) ? list : Array.Empty<BattleConditionOption>();

    /// <summary>The option with this sub-name in a group, if the table has it.</summary>
    public BattleConditionOption? Find(string group, string subName) =>
        In(group).FirstOrDefault(o => string.Equals(o.SubName, subName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Gunnery and detection conditions for the chosen options. A missing choice is neutral. Glare affects gunnery
    /// only; the other four add their detection percentages together.
    /// </summary>
    public static BattleConditions Conditions(BattleConditionOption? daytime, BattleConditionOption? weather,
        BattleConditionOption? wind, BattleConditionOption? waves, BattleConditionOption? glare = null) =>
        new(daytime?.AccuracyPercent ?? 0f, weather?.AccuracyPercent ?? 0f, wind?.AccuracyPercent ?? 0f,
            waves?.AccuracyPercent ?? 0f, glare?.AccuracyPercent ?? 0f)
        {
            DetectionPercent = (daytime?.DetectionPercent ?? 0f) + (weather?.DetectionPercent ?? 0f) +
                (wind?.DetectionPercent ?? 0f) + (waves?.DetectionPercent ?? 0f),
            WaveClass = WaveClassOf(waves),
        };

    /// <summary>The sea states from calm to very rough, by the waves rows' sub-names.</summary>
    public static readonly IReadOnlyList<string> WaveClasses = new[] { "none", "very_light", "light", "average", "heavy", "very_heavy" };

    /// <summary>The wave class of a waves option; calm when none is chosen or the sub-name is unknown.</summary>
    public static int WaveClassOf(BattleConditionOption? waves) =>
        waves is null ? 0 : Math.Max(0, WaveClasses.ToList().FindIndex(c => string.Equals(c, waves.SubName, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The wind strengths from calm to a strong gale, by the wind rows' sub-names.</summary>
    public static readonly IReadOnlyList<string> WindClasses = new[] { "none", "very_light", "light", "average", "strong", "very_strong" };

    /// <summary>
    /// The wind classes a kind of weather draws from, lowest first and highest exclusive. Unknown weather draws as a
    /// clear sky.
    /// </summary>
    public static (int Min, int Max) WindRange(BattleConditionOption? weather) =>
        weather?.SubName.ToLowerInvariant() switch
        {
            "overcast" => (1, 4),
            "rain" => (3, 5),
            "storm" => (4, 6),
            _ => (0, 2),
        };

    /// <summary>
    /// Rolls the conditions of a battle that chooses none: daytime and weather by their table weights, then the wind
    /// from the weather's range. The sea's wave class follows the wind's.
    /// </summary>
    public BattleWeather Roll(ulong seed)
    {
        var random = new BattleRandom(seed * 6364136223846793005UL + 1442695040888963407UL);
        var daytime = Weighted(random, In(Daytime));
        var weather = Weighted(random, In(Weather));
        var (min, max) = WindRange(weather);
        int windClass = min + random.Index(max - min);
        return new BattleWeather(daytime, weather, Find(Wind, WindClasses[windClass]), Find(Waves, WaveClasses[windClass]));
    }

    private static BattleConditionOption? Weighted(BattleRandom random, IReadOnlyList<BattleConditionOption> options)
    {
        // Summed in double precision so large weights cannot overflow.
        double total = 0d;
        foreach (var option in options)
            if (option.Weight > 0f && float.IsFinite(option.Weight)) total += option.Weight;
        if (!(total > 0d)) return null;
        double roll = random.NextFloat() * total;
        BattleConditionOption? last = null;
        foreach (var option in options)
        {
            if (!(option.Weight > 0f) || !float.IsFinite(option.Weight)) continue;
            last = option;
            if (roll < option.Weight) return option;
            roll -= option.Weight;
        }
        return last;
    }
}
