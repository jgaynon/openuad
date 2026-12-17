using System;
using OpenUad.Data;

namespace OpenUad.Core;

public sealed record DifficultyMultipliers(
    float AiIncome,
    float AiAggression,
    float AiTension,
    float AiResearch);

public sealed record EconomyBreakdown(
    double MonthlyBudget,
    double TechExpense,
    double IntelExpense,
    double TrainingExpense,
    double ShipyardExpense,
    double TransportExpense,
    double ShipMaintenanceExpense,
    double ShipBuildingExpense,
    double ShipRepairExpense,
    double ShipCommissioningExpense,
    double ShipRefitExpense,
    double AmmunitionExpense,
    double FuelExpense)
{
    /// <summary>Single source of truth for total monthly expenses (eliminating vanilla Player.Expenses UI drift).</summary>
    public double TotalExpenses =>
        TechExpense + IntelExpense + TrainingExpense + ShipyardExpense + TransportExpense +
        ShipMaintenanceExpense + ShipBuildingExpense + ShipRepairExpense +
        ShipCommissioningExpense + ShipRefitExpense + AmmunitionExpense + FuelExpense;

    public double NetMonthlyIncome => MonthlyBudget - TotalExpenses;
}

/// <summary>
/// Clean-room economy &amp; difficulty model (single-source-of-truth expenses, AI difficulty scaling,
/// and clamped GDP/province growth).
/// </summary>
public static class EconomyEngine
{
    public static DifficultyMultipliers ReadDifficultyMultipliers(CampaignDifficulty difficulty, ParamStore parameters) =>
        difficulty switch
        {
            CampaignDifficulty.Easy => new DifficultyMultipliers(
                AiIncome: parameters.GetFloat("ai_difficulty_easy_income_multiplier", 1.0f),
                AiAggression: parameters.GetFloat("ai_difficulty_easy_aggression_multiplier", 1.0f),
                AiTension: parameters.GetFloat("ai_difficulty_easy_tension_multiplier", 1.0f),
                AiResearch: 1.0f),
            CampaignDifficulty.Normal => new DifficultyMultipliers(
                AiIncome: parameters.GetFloat("ai_difficulty_normal_income_multiplier", 1.0f),
                AiAggression: parameters.GetFloat("ai_difficulty_normal_aggression_multiplier", 1.0f),
                AiTension: 1.0f,
                AiResearch: 1.0f),
            CampaignDifficulty.Hard => new DifficultyMultipliers(
                AiIncome: parameters.GetFloat("ai_difficulty_hard_income_multiplier", 1.0f),
                AiAggression: parameters.GetFloat("ai_difficulty_hard_aggression_multiplier", 1.0f),
                AiTension: 1.0f,
                AiResearch: parameters.GetFloat("ai_difficulty_hard_tech_multiplier", 1.0f)),
            CampaignDifficulty.Legendary => new DifficultyMultipliers(
                AiIncome: parameters.GetFloat("ai_difficulty_legendary_income_multiplier", 1.0f),
                AiAggression: parameters.GetFloat("ai_difficulty_legendary_aggression_multiplier", 1.0f),
                AiTension: 1.0f,
                AiResearch: parameters.GetFloat("ai_difficulty_legendary_tech_multiplier", 1.0f)),
            _ => new DifficultyMultipliers(1f, 1f, 1f, 1f),
        };

    public static EconomyBreakdown ComputeMonthlyBreakdown(
        NationState nation,
        ParamStore parameters,
        float aiIncomeMultiplier = 1f)
    {
        double baseMonthly = nation.StateBudget / 12.0;
        double effectiveBudget = nation.IsHuman ? baseMonthly : baseMonthly * Math.Max(0f, aiIncomeMultiplier);

        double techExp = effectiveBudget * (nation.TechBudgetPercent / 100.0);
        double intelExp = effectiveBudget * (nation.IntelBudgetPercent / 100.0);
        double trainExp = effectiveBudget * (nation.TrainingBudgetPercent / 100.0);
        double yardExp = effectiveBudget * (nation.ShipyardBudgetPercent / 100.0);

        float trCost = parameters.GetFloat("tr_capacity_cost", 0.01f);
        double trExp = Math.Max(0f, nation.TransportCapacity) * trCost * (baseMonthly * 0.01);

        return new EconomyBreakdown(
            MonthlyBudget: effectiveBudget,
            TechExpense: techExp,
            IntelExpense: intelExp,
            TrainingExpense: trainExp,
            ShipyardExpense: yardExp,
            TransportExpense: trExp,
            ShipMaintenanceExpense: nation.ShipMaintenanceExpense,
            ShipBuildingExpense: nation.ShipBuildingExpense,
            ShipRepairExpense: nation.ShipRepairExpense,
            ShipCommissioningExpense: nation.ShipCommissioningExpense,
            ShipRefitExpense: nation.ShipRefitExpense,
            AmmunitionExpense: nation.AmmunitionExpense,
            FuelExpense: nation.FuelExpense);
    }

    public static EconomyBreakdown ApplyMonthlyTick(
        NationState nation,
        ParamStore parameters,
        float aiIncomeMultiplier = 1f)
    {
        var breakdown = ComputeMonthlyBreakdown(nation, parameters, aiIncomeMultiplier);
        nation.Cash += breakdown.NetMonthlyIncome;

        // Apply clamped GDP growth
        float maxGrowth = parameters.GetFloat("change_limit_wealth_growth", 0.02f);
        double monthlyGrowthRate = Math.Clamp(0.002, -maxGrowth, maxGrowth);
        nation.StateBudget = Math.Max(1.0, nation.StateBudget * (1.0 + monthlyGrowthRate));
        return breakdown;
    }
}
