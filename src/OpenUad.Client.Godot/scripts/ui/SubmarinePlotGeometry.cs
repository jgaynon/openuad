using System;
using Godot;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

/// <summary>Deterministic tactical-plot geometry and posture labels for <see cref="SubmarineActionPlot"/>.</summary>
public static class SubmarinePlotGeometry
{
    public const float SurfaceFraction = 0.27f;
    public const float DeepsFraction = 0.88f;

    /// <summary>Target submarine depth fraction (0 surface, 1 bottom) driven by round and last action.</summary>
    public static float DepthFraction(SubmarineBattleState? battle)
    {
        if (battle is null) return 0.58f;
        float fraction = 0.52f + (Math.Max(0, battle.Round) % 4) * 0.06f;
        if (battle.LastAction == "Evade") fraction += 0.12f;
        else if (battle.LastAction == "Attack") fraction -= 0.05f;
        else if (battle.LastAction == "Withdraw") fraction -= 0.02f;
        return Math.Clamp(fraction, 0.44f, DeepsFraction - 0.02f);
    }

    public static float DepthMeters(SubmarineBattleState? battle, float maxDepth = 100f) =>
        Math.Clamp((DepthFraction(battle) - SurfaceFraction) / (DeepsFraction - SurfaceFraction), 0f, 1f) * maxDepth;

    public static Vector2 TransportPoint(int index, float surfaceY, int round)
    {
        int row = index % 3;
        int col = index / 3;
        float drift = ((round + index) % 3 - 1) * 2.5f;
        return new Vector2(26f + col * 44f + drift, surfaceY + 20f + row * 30f);
    }

    public static Vector2 EscortPoint(int index, int count, float width, float surfaceY, int round)
    {
        float spacing = Math.Max(34f, width * 0.05f);
        float x = width * 0.56f + index * spacing + ((round + index) % 3 - 1) * 4f;
        float y = surfaceY - 8f + ((round + index * 2) % 2 == 0 ? 0f : 4f);
        return new Vector2(x, y);
    }

    public static Vector2 SubmarinePoint(float width, float height, float depthFraction) =>
        new Vector2(width * 0.47f, height * Math.Clamp(depthFraction, SurfaceFraction, DeepsFraction));

    public static float BarFraction(float value, float max) =>
        max <= 0f ? 0f : Math.Clamp(value / max, 0f, 1f);

    public static int VisibleTransports(SubmarineBattleState? battle, int cap = 12) =>
        Math.Clamp(battle?.Transports ?? 0, 0, Math.Max(0, cap));

    /// <summary>Short canonical English label for the boat's current tactical posture or battle outcome.</summary>
    public static string TacticalPosture(SubmarineBattleState? battle)
    {
        if (battle is null) return "No action";
        if (!battle.Active) return string.IsNullOrWhiteSpace(battle.Result) ? "Resolved" : battle.Result;
        return battle.LastAction switch
        {
            "Attack" => "Torpedo attack run",
            "Evade" => "Evading depth charges",
            "Withdraw" => "Withdrawing",
            _ => "Shadowing convoy",
        };
    }

    /// <summary>Localized tactical posture/result label using the Loc catalog with English fallback.</summary>
    public static string LocalizedPosture(SubmarineBattleState? battle)
    {
        string posture = TacticalPosture(battle);
        if (battle is not null && !battle.Active)
            return posture switch
            {
                "Victory" => Loc.T("submarines.result.victory", posture),
                "Defeat" => Loc.T("submarines.result.defeat", posture),
                "Withdrawn" => Loc.T("submarines.result.withdrawn", posture),
                _ => Loc.T("submarines.posture.resolved", posture),
            };
        return posture switch
        {
            "Torpedo attack run" => Loc.T("submarines.posture.attack", posture),
            "Evading depth charges" => Loc.T("submarines.posture.evade", posture),
            "Withdrawing" => Loc.T("submarines.posture.withdraw", posture),
            "Shadowing convoy" => Loc.T("submarines.posture.shadow", posture),
            _ => Loc.T("submarines.posture.noAction", posture),
        };
    }
}
