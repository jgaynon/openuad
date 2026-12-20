using System;
using System.Collections.Generic;
using System.Globalization;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>
/// One row of the game's crew training levels: how a crew of that level scales its accuracy, aiming, reload time and
/// damage control (1 is untrained-neutral).
/// </summary>
public sealed record CrewTrainingLevel(string Name, float Accuracy, float Aiming, float Reload, float DamageControl)
{
    /// <summary>The levels in table order, least trained first; the table's default row is left out.</summary>
    public static IReadOnlyList<CrewTrainingLevel> FromGameData(LoadedGameData data)
    {
        var result = new List<CrewTrainingLevel>();
        if (data.GetTable("crewTrainingLevels") is not { } table) return result;
        foreach (string id in table.Order)
        {
            if (id == "default" || !table.Rows.TryGetValue(id, out var row)) continue;
            float Value(string column) =>
                float.TryParse(row.GetValueOrDefault(column, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) ? v : 1f;
            result.Add(new CrewTrainingLevel(id, Value("Accuracy"), Value("Aiming"), Value("Reload"), Value("DamageControl")));
        }
        return result;
    }

    /// <summary>A modifier as a signed percentage change, e.g. 0.85 as "-15.0%".</summary>
    public static string Percent(float modifier) => ((modifier - 1f) * 100f).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "%";
}
