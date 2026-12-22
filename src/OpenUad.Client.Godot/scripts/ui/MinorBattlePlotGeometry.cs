using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>Deterministic tactical geometry and localized outcome labels for <see cref="MinorBattlePlot"/>.</summary>
public static class MinorBattlePlotGeometry
{
    public static float PowerShare(float attackerPower, float defenderPower)
    {
        float total = attackerPower + defenderPower;
        return total <= 0f ? 0.5f : Math.Clamp(attackerPower / total, 0f, 1f);
    }

    public static IReadOnlyList<Vector2> ShipSlots(int count, float startX, float y, float spacing, int max = 8)
    {
        int shown = Math.Clamp(count, 0, Math.Max(0, max));
        return Enumerable.Range(0, shown).Select(i => new Vector2(startX + i * spacing, y)).ToList();
    }

    public static float LossRatio(int shipsBefore, int losses) =>
        shipsBefore <= 0 ? 0f : Math.Clamp(losses / (float)shipsBefore, 0f, 1f);

    public static string LocalizedOutcome(string? result) => result switch
    {
        "Attacker victory" => Loc.T("minorBattle.resultAttacker", "Attacker victory"),
        "Defender victory" => Loc.T("minorBattle.resultDefender", "Defender victory"),
        "Stalemate" => Loc.T("minorBattle.resultStalemate", "Stalemate"),
        "Raid repelled" => Loc.T("minorBattle.resultRepelled", "Raid repelled"),
        _ => result ?? "",
    };

    public static Color OutcomeColor(string? result) => result switch
    {
        "Attacker victory" => new Color("#7fd7b0"),
        "Defender victory" => new Color("#ffb26b"),
        "Stalemate" => new Color("#9bd8f0"),
        "Raid repelled" => new Color("#d9c77f"),
        _ => new Color("#cfe3ea"),
    };
}
