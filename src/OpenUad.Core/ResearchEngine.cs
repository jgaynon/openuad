using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>
/// Clean-room implementation of the research-speed and technology-progress rules, fixing the vanilla
/// lexicographical string-Max prerequisite bug for tech levels &gt;= 10 when
/// <c>FixTechPrereqNumericMax</c> is enabled.
/// </summary>
public static class ResearchEngine
{
    public static float ComputeMonthlySpeed(
        NationState nation,
        TechState tech,
        int startYear,
        int currentTurn,
        double maxMajorStateBudget,
        ParamStore parameters,
        float aiResearchMultiplier = 1f)
    {
        float progressBase = parameters.GetFloat("research_progress_base", 1.0f);

        // 1. Date modifier (ahead vs behind historical tech year)
        int monthsDelta = currentTurn + (startYear - tech.Year) * 12;
        string yearKey = monthsDelta < 1 ? "research_early_years_to_stall" : "research_late_years_to_double";
        float yearScaleMonths = parameters.GetFloat(yearKey, 10.0f) * 12.0f;
        float timeMin = parameters.GetFloat("research_time_mod_min", 0.1f);
        float timeMax = parameters.GetFloat("research_time_mod_max", 5.0f);
        float dateMod = yearScaleMonths > 0f
            ? Math.Clamp(monthsDelta / yearScaleMonths + 1.0f, timeMin, timeMax)
            : 1.0f;

        // 2. State budget lerp relative to richest major power
        float budgetMin = parameters.GetFloat("research_budget_mod_min", 0.5f);
        float budgetMax = parameters.GetFloat("research_budget_mod_max", 1.5f);
        float budgetT = (float)Math.Clamp(nation.StateBudget / (maxMajorStateBudget + 1.0), 0.0, 1.0);
        float budgetMod = budgetMin + (budgetMax - budgetMin) * budgetT;

        // 3. Tech spending slider curve (tanh-shaped around midpoint of tech_budget_max)
        float techBudgetMax = Math.Max(0.01f, parameters.GetFloat("tech_budget_max", 20.0f));
        float midpoint = techBudgetMax * 0.5f;
        string spendKey = nation.TechBudgetPercent < midpoint ? "tech_budget_reduce" : "tech_budget_boost";
        float spendScale = parameters.GetFloat(spendKey, 100.0f);
        float curver = Math.Max(0.01f, parameters.GetFloat("tech_budget_curver", 8.0f));
        float num = MathF.Tanh((nation.TechBudgetPercent / techBudgetMax - 0.5f) * curver);
        float den = MathF.Tanh(curver * 0.5f);
        float spendMod = Math.Max(0f, ((num / den) * spendScale) / 100.0f + 1.0f);

        // 4. Priority factor
        float priorityMod = 1.0f;
        if (nation.PriorityTechTypes.Count > 0)
        {
            float weight = parameters.GetFloat("research_priority_weight", 2.0f);
            float penalty = parameters.GetFloat("research_priority_penalty", 1.0f);
            bool isPriority = nation.PriorityTechTypes.Contains(tech.TechType);
            float denom = 1.0f + nation.PriorityTechTypes.Count * penalty;
            priorityMod = isPriority ? (1.0f + weight) / Math.Max(0.1f, denom) * 1.5f : 1.0f / Math.Max(1.0f, denom * 0.5f);
        }

        // 5. Tech-type modifier and cost divisor
        float typeMod = nation.TechModifiers.TryGetValue(tech.TechType, out float tm) ? tm : 1.0f;
        float diffMult = nation.IsHuman ? 1.0f : Math.Max(0f, aiResearchMultiplier);

        float speed = progressBase * dateMod * budgetMod * spendMod * priorityMod * typeMod * diffMult / tech.Cost;
        return Math.Max(0f, speed);
    }

    public static bool IsPrerequisiteMet(NationState nation, TechState tech, bool fixNumericMax = true)
    {
        if (string.IsNullOrEmpty(tech.PrerequisiteType) || tech.PrerequisiteLevel <= 0)
        {
            return true;
        }

        var completedLevels = nation.Technologies
            .Where(t => t.TechType == tech.PrerequisiteType && t.IsResearched)
            .Select(t => t.Level)
            .ToList();

        if (completedLevels.Count == 0)
        {
            return false;
        }

        int maxLevel;
        if (fixNumericMax)
        {
            maxLevel = completedLevels.Max();
        }
        else
        {
            // Mirrors the vanilla lexicographical bug: Enumerable.Max on string representations ("9" > "10")
            string lexMax = completedLevels.Select(l => l.ToString()).Max(StringComparer.Ordinal)!;
            maxLevel = int.Parse(lexMax);
        }

        return maxLevel >= tech.PrerequisiteLevel;
    }

    public static IReadOnlyList<string> AdvanceOneMonth(
        NationState nation,
        int startYear,
        int currentTurn,
        double maxMajorStateBudget,
        ParamStore parameters,
        OpenUadRuleset ruleset,
        float aiResearchMultiplier = 1f)
    {
        var newlyCompleted = new List<string>();
        var byType = nation.Technologies.GroupBy(t => t.TechType);

        foreach (var group in byType)
        {
            var nextTech = group.Where(t => !t.IsResearched).OrderBy(t => t.Level).FirstOrDefault();
            if (nextTech is null) continue;

            if (!IsPrerequisiteMet(nation, nextTech, ruleset.FixTechPrereqNumericMax))
            {
                nextTech.Progress = 0f;
                continue;
            }

            float delta = ComputeMonthlySpeed(
                nation, nextTech, startYear, currentTurn, maxMajorStateBudget, parameters, aiResearchMultiplier);
            nextTech.Progress = Math.Clamp(nextTech.Progress + delta, 0f, 100f);
            if (nextTech.IsResearched)
            {
                newlyCompleted.Add(nextTech.Id);
            }
        }

        return newlyCompleted;
    }
}
