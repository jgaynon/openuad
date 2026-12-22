using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenUad.Core.Battle;

/// <summary>The kinds of objective a campaign battle type gives each side.</summary>
public enum BattleObjectiveKind { Sink, Kill, Protect, SinkTonnage, Close }

/// <summary>
/// One objective: <c>sink</c>, <c>kill(percent;class)</c>, <c>protect(percent[;class])</c> or
/// <c>sink_tonnage(percent[;class])</c>. A null class means every ship.
/// </summary>
public sealed record BattleObjective(BattleObjectiveKind Kind, float Percent, string? ShipClass = null)
{
    /// <summary>For <c>close</c>: optional data-driven flagship distance threshold in metres (null uses the 1500 m default).</summary>
    public float? ThresholdMeters { get; init; }
}

/// <summary>What the objectives need to know of one ship in the battle.</summary>
public readonly record struct ObjectiveShip(int Side, string? ShipClass, float Tonnage, bool Out);

/// <summary>
/// The objectives of a typed campaign battle. <paramref name="MainSide"/> is the side whose objectives are checked (the
/// player's, as in the original, or the attacker's when no player fights). A time limit of zero or less means none.
/// </summary>
public sealed record BattleObjectiveSet(int AttackerSide, int MainSide, IReadOnlyList<BattleObjective> Attacker,
    IReadOnlyList<BattleObjective> Defender, float TimeLimitSeconds = 0f);

public static class BattleObjectives
{
    /// <summary>The share of the enemy that must be out for <c>sink</c>.</summary>
    public const float SinkPercent = 99f;

    /// <summary>Reads an objective list such as <c>"sink, kill(100;tr), protect(50)"</c>; entries it cannot read are skipped.</summary>
    public static IReadOnlyList<BattleObjective> Parse(string? text)
    {
        var result = new List<BattleObjective>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        int depth = 0, start = 0;
        var entries = new List<string>();
        for (int i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || (text[i] == ',' && depth == 0))
            {
                entries.Add(text[start..i].Trim());
                start = i + 1;
            }
            else if (text[i] == '(') depth++;
            else if (text[i] == ')') depth = Math.Max(0, depth - 1);
        }
        foreach (string entry in entries)
        {
            int open = entry.IndexOf('(');
            string name = (open < 0 ? entry : entry[..open]).Trim();
            string[] args = open < 0 ? Array.Empty<string>() :
                entry[(open + 1)..].TrimEnd(')', ' ').Split(';').Select(a => a.Trim()).ToArray();
            float? percent = args.Length > 0 && float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float p) &&
                float.IsFinite(p) ? p : null;
            string? shipClass = args.Length > 1 && args[1].Length > 0 ? args[1] : null;
            switch (name)
            {
                case "sink": result.Add(new BattleObjective(BattleObjectiveKind.Sink, SinkPercent)); break;
                case "kill" when percent is float k: result.Add(new BattleObjective(BattleObjectiveKind.Kill, k, shipClass)); break;
                case "protect" when percent is float q: result.Add(new BattleObjective(BattleObjectiveKind.Protect, q, shipClass)); break;
                case "sink_tonnage" when percent is float t: result.Add(new BattleObjective(BattleObjectiveKind.SinkTonnage, t, shipClass)); break;
                case "close":
                    result.Add(new BattleObjective(BattleObjectiveKind.Close, 100f)
                    {
                        ThresholdMeters = percent is float threshold && threshold > 0f ? threshold : null,
                    });
                    break;
            }
        }
        return result;
    }

    /// <summary>
    /// The side the objectives make the winner, or null when they decide nothing. During the battle the main side's
    /// objectives are checked in the original's order, a later one overriding an earlier: meeting <c>sink</c> wins for
    /// the main side, and meeting <c>kill</c> or <c>sink_tonnage</c> wins for the attacker. A failed <c>protect</c> does
    /// not end the battle. When time is up only <c>protect</c> counts: failing it gives the win to the attacker.
    /// </summary>
    public static int? Winner(BattleObjectiveSet set, IReadOnlyList<ObjectiveShip> ships, bool timeUp)
    {
        int main = set.MainSide, enemy = 1 - main;
        var own = main == set.AttackerSide ? set.Attacker : set.Defender;
        if (timeUp) return Protected(own, ships, main) ? null : set.AttackerSide;
        int? winner = null;
        if (own.Any(o => o.Kind == BattleObjectiveKind.Sink && Share(ships, enemy, null, lost: true) is float s && Reached(s, o)))
            winner = main;
        if (own.Any(o => o.Kind == BattleObjectiveKind.Kill && Share(ships, enemy, o.ShipClass, lost: true) is float k && Reached(k, o)))
            winner = set.AttackerSide;
        if (own.Any(o => o.Kind == BattleObjectiveKind.SinkTonnage && Reached(TonnageOut(ships, enemy, o.ShipClass), o)))
            winner = set.AttackerSide;
        return winner;
    }

    /// <summary>
    /// Whether a side has protected what it must: true without a <c>protect</c> objective, otherwise when for at least one
    /// of them the share of the side's own ships (of its class) still in the fight reaches the percentage.
    /// </summary>
    public static bool Protected(IReadOnlyList<BattleObjective> objectives, IReadOnlyList<ObjectiveShip> ships, int side)
    {
        bool any = false;
        foreach (var o in objectives)
        {
            if (o.Kind != BattleObjectiveKind.Protect) continue;
            any = true;
            if (Share(ships, side, o.ShipClass, lost: false) is float kept && Reached(kept, o)) return true;
        }
        return !any;
    }

    // Compared in percent with a small tolerance, so a share of exactly the threshold (1 of 5 at 20%, 1,002 of 10,000 tons at 10.02%) counts.
    private static bool Reached(float share, BattleObjective objective) => share * 100f >= objective.Percent - 1e-3f;

    // The share of a side's ships (of a class) that are out, or still in the fight, or null when it has none.
    private static float? Share(IReadOnlyList<ObjectiveShip> ships, int side, string? shipClass, bool lost)
    {
        int count = 0, matching = 0;
        foreach (var ship in ships)
        {
            if (ship.Side != side || (shipClass is not null && !string.Equals(ship.ShipClass, shipClass, StringComparison.OrdinalIgnoreCase))) continue;
            count++;
            if (ship.Out == lost) matching++;
        }
        return count == 0 ? null : (float)matching / count;
    }

    // The share of a side's tonnage (of a class) that is out; the total is never taken below a hundredth of a ton.
    private static float TonnageOut(IReadOnlyList<ObjectiveShip> ships, int side, string? shipClass)
    {
        float total = 0f, lost = 0f;
        foreach (var ship in ships)
        {
            if (ship.Side != side || (shipClass is not null && !string.Equals(ship.ShipClass, shipClass, StringComparison.OrdinalIgnoreCase))) continue;
            float tons = float.IsFinite(ship.Tonnage) ? Math.Max(0f, ship.Tonnage) : 0f;
            total += tons;
            if (ship.Out) lost += tons;
        }
        return lost / Math.Max(0.01f, total);
    }
}
