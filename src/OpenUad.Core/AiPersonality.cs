using System;
using System.Collections.Generic;
using System.Globalization;
using OpenUad.Core.Battle;
using OpenUad.Data;
using UadCalendar;

namespace OpenUad.Core;

/// <summary>
/// A computer nation's temperament from the game's AI personality table: how readily it attacks and how readily it
/// holds back. Battles weigh retreats by defence over offence.
/// </summary>
public sealed record AiPersonality(string Id, float Offense, float Defense)
{
    private static readonly IReadOnlyDictionary<string, float> EmptyRatios =
        new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Per-class build ratios parsed from <c>aiParams</c> (<c>buildRatio(class;weight)</c>).</summary>
    public IReadOnlyDictionary<string, float> BuildRatios { get; init; } = EmptyRatios;

    /// <summary>The personality's research-budget multiplier (<c>aiTechMod</c>); 1 when absent.</summary>
    public float TechMod { get; init; } = 1f;
    /// <summary>The personality's crew-training multiplier (<c>aiTrainingMod</c>); 1 when absent.</summary>
    public float TrainingMod { get; init; } = 1f;
    /// <summary>The personality's shipyard-development multiplier (<c>aiShipyardMod</c>); 1 when absent.</summary>
    public float ShipyardMod { get; init; } = 1f;
    /// <summary>The personality's transport-budget multiplier (<c>aiTrMod</c>); 1 when absent.</summary>
    public float TransportMod { get; init; } = 1f;
    /// <summary>The personality's willingness to spend on shipbuilding (<c>aiShipbuilding</c>); 1 when absent.</summary>
    public float Shipbuilding { get; init; } = 1f;
    /// <summary>How active the nation is diplomatically (<c>aiAction</c>); 1 when absent.</summary>
    public float Action { get; init; } = 1f;
    /// <summary>How readily the nation launches naval invasions (<c>aiNavalnvasion</c>); 0.5 when absent.</summary>
    public float NavalInvasion { get; init; } = 0.5f;
    /// <summary>How readily the nation refits ships (<c>aiRefit</c>); 0.25 when absent.</summary>
    public float Refit { get; init; } = 0.25f;
    /// <summary>Probability weight for sea-control fleet roles (<c>seaControlProbability</c>); 0.5 default.</summary>
    public float SeaControlProbability { get; init; } = 0.5f;
    /// <summary>Probability weight for invasion fleet roles (<c>invadeProbability</c>); 0.5 default.</summary>
    public float InvadeProbability { get; init; } = 0.5f;
    /// <summary>Probability weight for protect fleet roles (<c>protectProbability</c>); 0.5 default.</summary>
    public float ProtectProbability { get; init; } = 0.5f;
    /// <summary>Probability weight for unrestricted submarine warfare (<c>unrestrictedProbability</c>); 0.5 default.</summary>
    public float UnrestrictedProbability { get; init; } = 0.5f;
    /// <summary>Historical admiral names from <c>aiTextName</c>, one per ten-year bucket from 1890.</summary>
    public IReadOnlyList<string> AdmiralNamesByDecade { get; init; } = Array.Empty<string>();

    /// <summary>The historical admiral name for a calendar year, clamped to the listed decades, or null.</summary>
    public string? AdmiralNameAt(int year)
    {
        if (AdmiralNamesByDecade.Count == 0) return null;
        int index = Math.Clamp((year - CampaignLifecycle.MinStartYear) / 10, 0, AdmiralNamesByDecade.Count - 1);
        return AdmiralNamesByDecade[index];
    }

    /// <summary>Picks a deterministic admiral from the game's <c>aiAdmirals</c> table for a nation.</summary>
    public static string? RandomAdmiral(LoadedGameData data, string nationId, ulong seed)
    {
        if (data.GetTable("aiAdmirals") is not { } table) return null;
        var names = new List<string>();
        foreach (string id in table.Order)
        {
            if (!table.Rows.TryGetValue(id, out var row)) continue;
            string nation = row.GetValueOrDefault("Nation", row.GetValueOrDefault("nation", "")).Trim();
            if (!nation.Equals(nationId, StringComparison.OrdinalIgnoreCase)) continue;
            string first = row.GetValueOrDefault("AdmiralName", row.GetValueOrDefault("admiralName", "")).Trim();
            string last = row.GetValueOrDefault("AdmiralSurname", row.GetValueOrDefault("admiralSurname", "")).Trim();
            string full = $"{first} {last}".Trim();
            if (full.Length > 0) names.Add(full);
        }
        return names.Count == 0 ? null : names[new BattleRandom(seed).Index(names.Count)];
    }

    /// <summary>The personality's build ratio for <paramref name="shipClass"/>, or 0 when absent.</summary>
    public float GetShipBuildRatio(string shipClass) =>
        !string.IsNullOrEmpty(shipClass) && BuildRatios.TryGetValue(shipClass, out float ratio) && float.IsFinite(ratio) && ratio > 0f
            ? ratio
            : 0f;

    /// <summary>Value equality on identity and retreat temperament so existing callers comparing constructed records keep working.</summary>
    public bool Equals(AiPersonality? other) =>
        other is not null &&
        string.Equals(Id, other.Id, StringComparison.Ordinal) &&
        Offense.Equals(other.Offense) &&
        Defense.Equals(other.Defense);

    public override int GetHashCode() => HashCode.Combine(Id, Offense, Defense);

    /// <summary>Defence over offence, clamped to <paramref name="min"/>..<paramref name="max"/>; 1 when undefined.</summary>
    public float RetreatScale(float min, float max) => Scale(Offense, Defense, min, max);

    /// <summary>
    /// <paramref name="defense"/> over <paramref name="offense"/>, clamped to <paramref name="min"/>..<paramref name="max"/>.
    /// A zero offence (either sign) counts as positive zero, so a positive defence scales to the maximum; 0/0 and
    /// other undefined ratios scale by 1.
    /// </summary>
    public static float Scale(float offense, float defense, float min, float max)
    {
        if (offense == 0f) offense = 0f; // turn -0 into +0
        float ratio = defense / offense;
        return float.IsNaN(ratio) ? Math.Clamp(1f, min, max) : Math.Clamp(ratio, min, max);
    }

    /// <summary>
    /// The personalities in the game's <c>aiPersonalities</c> table. A blank offence or defence takes the table's
    /// <c>default</c> row's value, then 1.
    /// </summary>
    public static IReadOnlyDictionary<string, AiPersonality> FromGameData(LoadedGameData data) => Read(data).Personalities;

    private static (Dictionary<string, AiPersonality> Personalities, List<AiPersonality> Random) Read(LoadedGameData data)
    {
        var result = new Dictionary<string, AiPersonality>(StringComparer.Ordinal);
        var random = new List<AiPersonality>();
        if (data.GetTable("aiPersonalities") is not { } table) return (result, random);
        table.Rows.TryGetValue("default", out var defaults);
        float Value(IReadOnlyDictionary<string, string> row, string column)
        {
            foreach (var source in new[] { row, defaults })
                if (source is not null && float.TryParse(source.GetValueOrDefault(column, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)
                    && float.IsFinite(v))
                    return v;
            return 1f;
        }
        float Probability(IReadOnlyDictionary<string, string> row, string column)
        {
            foreach (var source in new[] { row, defaults })
                if (source is not null && float.TryParse(source.GetValueOrDefault(column, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)
                    && float.IsFinite(v))
                    return Math.Clamp(v, 0f, 1f);
            return 0.5f;
        }
        Dictionary<string, float> ParseRatios(IReadOnlyDictionary<string, string>? source, IReadOnlyDictionary<string, float>? fallback = null)
        {
            var ratios = fallback is null
                ? new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, float>(fallback, StringComparer.OrdinalIgnoreCase);
            if (source is null) return ratios;
            foreach (string[] args in ShipDesign.PartParams.Parse(source.GetValueOrDefault("aiParams", "")).Calls("buildRatio"))
            {
                if (args.Length < 2) continue;
                string shipClass = args[0].Trim().ToLowerInvariant();
                if (shipClass.Length > 0 &&
                    float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float weight) &&
                    float.IsFinite(weight) && weight >= 0f)
                {
                    ratios[shipClass] = weight;
                }
            }
            return ratios;
        }
        var baseRatios = ParseRatios(defaults);
        if (table.Rows.TryGetValue("default_ai", out var defaultAiRow))
            baseRatios = ParseRatios(defaultAiRow, baseRatios);
        foreach (string id in table.Order)
        {
            if (!table.Rows.TryGetValue(id, out var row)) continue;
            var ratios = id is "default" or "default_ai" ? baseRatios : ParseRatios(row, baseRatios);
            var personality = result[id] = new AiPersonality(id, Value(row, "aiOffense"), Value(row, "aiDefense"))
            {
                BuildRatios = ratios,
                TechMod = Value(row, "aiTechMod"),
                TrainingMod = Value(row, "aiTrainingMod"),
                ShipyardMod = Value(row, "aiShipyardMod"),
                TransportMod = Value(row, "aiTrMod"),
                Shipbuilding = Value(row, "aiShipbuilding"),
                Action = Value(row, "aiAction"),
                NavalInvasion = Value(row, "aiNavalnvasion"),
                Refit = Value(row, "aiRefit"),
                SeaControlProbability = Probability(row, "seaControlProbability"),
                InvadeProbability = Probability(row, "invadeProbability"),
                ProtectProbability = Probability(row, "protectProbability"),
                UnrestrictedProbability = Probability(row, "unrestrictedProbability"),
                AdmiralNamesByDecade = row.GetValueOrDefault("aiTextName", "")
                    .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Where(n => n != "-1").ToArray(),
            };
            string flag = row.GetValueOrDefault("random", "").Trim();
            if (flag == "1" || flag.Equals("true", StringComparison.OrdinalIgnoreCase)) random.Add(personality);
        }
        return (result, random);
    }

    /// <summary>
    /// Gives each computer nation the personality the players table names for it (the original's historical AI); a
    /// nation the table names none for, or names a missing one, keeps none. The player's nation keeps none.
    /// </summary>
    /// <remarks>
    /// Without <paramref name="historical"/>, each computer nation instead takes one of the personalities marked
    /// random, all equally likely (as in the original), drawn from <paramref name="seed"/> and the nation's id so the
    /// same campaign always gives a nation the same one.
    /// </remarks>
    public static void Assign(IEnumerable<NationState> nations, LoadedGameData data, bool historical = true, int seed = 0)
    {
        var (personalities, random) = Read(data);
        var players = data.GetTable("players");
        foreach (var nation in nations)
        {
            if (nation.IsHuman)
            {
                nation.Personality = null;
                continue;
            }
            if (!historical)
            {
                nation.Personality = random.Count == 0 ? null
                    : random[new BattleRandom(Mix(nation.Id, seed)).Index(random.Count)];
                continue;
            }
            string id = players?.GetCell(nation.Id, "aiPersonality")?.Trim() ?? "";
            nation.Personality = id.Length > 0 && personalities.TryGetValue(id, out var personality) ? personality : null;
        }
    }

    // FNV-1a over the id, mixed with the seed: stable across runs, unlike string.GetHashCode.
    internal static ulong Mix(string id, int seed)
    {
        ulong hash = 14695981039346656037UL ^ (uint)seed;
        foreach (char c in id) hash = (hash ^ c) * 1099511628211UL;
        return hash * 6364136223846793005UL + 1442695040888963407UL;
    }
}
