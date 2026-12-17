using System;
using System.Globalization;
using OpenUad.Data;

namespace OpenUad.Core.ShipDesign;

/// <summary>
/// The newest torpedo of a year, from <c>technologies.csv</c>. Speed, range and warhead come from the newest propulsion and size;
/// the game's smaller range and speed modifiers are left out. Reliability and accuracy add up over all technologies known by then.
/// </summary>
public sealed record TorpedoTech(float SpeedKnots = 25f, float RangeMeters = 850f, float DamageMod = 1f)
{
    /// <summary>Scales every chance of a dud, an early explosion or a torpedo running off course.</summary>
    public float DudMod { get; init; } = 1f;
    /// <summary>Divides the random error at launch.</summary>
    public float AccuracyMod { get; init; } = 1f;

    public static TorpedoTech ForYear(LoadedGameData data, int year)
    {
        var result = new TorpedoTech();
        if (data.GetTable("technologies") is not { } table) return result;
        int propulsion = 0, size = 0;
        float reliability = 0f, accuracy = 0f, sizeReliability = 0f;
        foreach (string id in table.Order)
        {
            var r = table.Rows[id];
            if (!int.TryParse(r.GetValueOrDefault("year", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) || y > year) continue;
            string effect = r.GetValueOrDefault("effect", "");
            var effects = PartParams.ParseStats(effect);
            if (PartParams.Parse(effect).Tags.Contains("end")) continue; // open-ended, only adds small repeatable bonuses
            string type = r.GetValueOrDefault("type", "").Trim();
            // A technology that unlocks a component only counts on ships with that component.
            if (r.GetValueOrDefault("component", "").Trim().Length == 0)
            {
                reliability += effects.GetValueOrDefault("torpedo_dud");
                accuracy += effects.GetValueOrDefault("torpedo_accuracy");
            }
            if (type == "torpedo_prop" && y >= propulsion && effects.TryGetValue("torpedo_range", out float range) && effects.TryGetValue("torpedo_speed", out float speed))
            {
                propulsion = y;
                result = result with { SpeedKnots = speed, RangeMeters = range };
            }
            else if (type == "torpedo_size" && y >= size && effects.TryGetValue("torpedo_damage", out float damage))
            {
                size = y;
                sizeReliability = effects.GetValueOrDefault("torpedo_dud");
                result = result with { DamageMod = 1f + damage / 100f };
            }
        }
        return result with
        {
            DudMod = MathF.Max(0f, 1f - (reliability + sizeReliability) / 100f),
            AccuracyMod = MathF.Max(0.01f, 1f + accuracy / 100f),
        };
    }
}
