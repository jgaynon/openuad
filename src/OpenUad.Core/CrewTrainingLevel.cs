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

    /// <summary>How many training points make one level.</summary>
    public const float PointsPerLevel = 100f / 6f;

    /// <summary>The level names from least to most trained; training points pick among them in this order.</summary>
    public static readonly string[] Names = { "Cadets", "Green", "Trained", "Regular", "Seasoned", "Veterans" };

    /// <summary>The whole training level for an amount: 0 for Cadets up to 5 for Veterans.</summary>
    public static int Index(float points) =>
        float.IsFinite(points) ? Math.Clamp((int)(Math.Clamp(points, 0f, 100f) / PointsPerLevel), 0, Names.Length - 1) : 0;

    /// <summary>
    /// A crew's modifiers at a training amount (0 to 100): each 1/6 of the range is one level, and the values blend
    /// towards the next level across it. A level missing from the table counts as neutral.
    /// </summary>
    public static CrewTrainingLevel At(IReadOnlyList<CrewTrainingLevel> levels, float points)
    {
        points = float.IsFinite(points) ? Math.Clamp(points, 0f, 100f) : 0f;
        int index = Index(points);
        int next = Math.Min(index + 1, Names.Length - 1);
        float t = Math.Clamp((points - index * PointsPerLevel) / PointsPerLevel, 0f, 1f);
        CrewTrainingLevel Find(int i)
        {
            foreach (var level in levels)
                if (string.Equals(level.Name, Names[i], StringComparison.OrdinalIgnoreCase)) return level;
            return new CrewTrainingLevel(Names[i], 1f, 1f, 1f, 1f);
        }
        var a = Find(index);
        var b = Find(next);
        static float Lerp(float x, float y, float f) => x + (y - x) * f;
        return new CrewTrainingLevel(a.Name, Lerp(a.Accuracy, b.Accuracy, t), Lerp(a.Aiming, b.Aiming, t),
            Lerp(a.Reload, b.Reload, t), Lerp(a.DamageControl, b.DamageControl, t));
    }

    /// <summary>A modifier as a signed percentage change, e.g. 0.85 as "-15.0%".</summary>
    public static string Percent(float modifier) => ((modifier - 1f) * 100f).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "%";
}
