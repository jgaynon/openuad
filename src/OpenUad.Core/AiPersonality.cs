using System;
using System.Collections.Generic;
using System.Globalization;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>
/// A computer nation's temperament from the game's AI personality table: how readily it attacks and how readily it
/// holds back. Battles weigh retreats by defence over offence.
/// </summary>
public sealed record AiPersonality(string Id, float Offense, float Defense)
{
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
    public static IReadOnlyDictionary<string, AiPersonality> FromGameData(LoadedGameData data)
    {
        var result = new Dictionary<string, AiPersonality>(StringComparer.Ordinal);
        if (data.GetTable("aiPersonalities") is not { } table) return result;
        table.Rows.TryGetValue("default", out var defaults);
        float Value(IReadOnlyDictionary<string, string> row, string column)
        {
            foreach (var source in new[] { row, defaults })
                if (source is not null && float.TryParse(source.GetValueOrDefault(column, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)
                    && float.IsFinite(v))
                    return v;
            return 1f;
        }
        foreach (var (id, row) in table.Rows)
            result[id] = new AiPersonality(id, Value(row, "aiOffense"), Value(row, "aiDefense"));
        return result;
    }

    /// <summary>
    /// Gives each computer nation the personality the players table names for it (the original's historical AI); a
    /// nation the table names none for, or names a missing one, keeps none. The player's nation keeps none.
    /// </summary>
    public static void Assign(IEnumerable<NationState> nations, LoadedGameData data)
    {
        var personalities = FromGameData(data);
        var players = data.GetTable("players");
        foreach (var nation in nations)
        {
            string id = nation.IsHuman ? "" : players?.GetCell(nation.Id, "aiPersonality")?.Trim() ?? "";
            nation.Personality = id.Length > 0 && personalities.TryGetValue(id, out var personality) ? personality : null;
        }
    }
}
