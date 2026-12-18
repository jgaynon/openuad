using System;
using OpenUad.Data;

namespace OpenUad.Core;

public enum PeaceTriggerReason
{
    None = 0,
    DecisiveVictory = 1,
    ProlongedWar = 2,
    FleetDefeated = 3,
}

/// <summary>
/// Clean-room implementation of the peace-eligibility, treaty-cooldown and blockade rules, preserving the
/// game's literal-space parameter keys (a CSV dialect quirk).
/// </summary>
public static class DiplomacyEngine
{
    public static PeaceTriggerReason EvaluatePeaceEligibility(
        DiplomaticRelation relation,
        ParamStore parameters)
    {
        if (!relation.AtWar || relation.PeaceOfferCooldownTurns > 0)
        {
            return PeaceTriggerReason.None;
        }

        float minVpDiff = parameters.GetFloat("peace_min_vp_difference", 10000.0f);
        float enemyVpRatio = parameters.GetFloat("peace_enemy_vp_ratio ", 2.0f);
        float prolongedSum = parameters.GetFloat("peace_vp_sum_prolonged_war", 150000.0f);

        float hi = Math.Max(relation.VictoryPointsA, relation.VictoryPointsB);
        float lo = Math.Min(relation.VictoryPointsA, relation.VictoryPointsB);
        float diff = hi - lo;
        float sum = hi + lo;

        if (diff >= minVpDiff && (lo <= 0f || hi / lo >= enemyVpRatio))
        {
            return PeaceTriggerReason.DecisiveVictory;
        }

        if (sum >= prolongedSum)
        {
            return PeaceTriggerReason.ProlongedWar;
        }

        return PeaceTriggerReason.None;
    }

    public static int RollDeclinedPeaceCooldown(
        Random rng,
        ParamStore parameters,
        OpenUadRuleset ruleset) =>
        RollDeclinedPeaceCooldown(max => rng.Next(0, max), parameters, ruleset);

    internal static int RollDeclinedPeaceCooldown(
        Func<int, int> roll,
        ParamStore parameters,
        OpenUadRuleset ruleset)
    {
        int maxTurns = Math.Max(1, parameters.GetInt("peace_event_cooldown_turns_rnd_max", 12));
        int rolled = roll(maxTurns);
        if (ruleset.FixPeaceCooldownMinOne && rolled < 1)
        {
            return 1;
        }
        return rolled;
    }

    public static void TickWarAndBlockades(
        DiplomaticRelation relation,
        NationState nationA,
        NationState nationB,
        ParamStore parameters)
    {
        if (relation.PeaceOfferCooldownTurns > 0)
        {
            relation.PeaceOfferCooldownTurns--;
        }

        if (!relation.AtWar)
        {
            return;
        }

        relation.WarMonths++;
        float blockadeVp = parameters.GetFloat("blockader_vp_per_turn", 100.0f);
        float blockadeUnrest = parameters.GetFloat("blockader_unrest_per_turn", 1.0f);

        if (relation.ABlockadesB)
        {
            relation.VictoryPointsA += blockadeVp;
            nationB.Unrest += blockadeUnrest;
        }
        if (relation.BBlockadesA)
        {
            relation.VictoryPointsB += blockadeVp;
            nationA.Unrest += blockadeUnrest;
        }
    }
}
