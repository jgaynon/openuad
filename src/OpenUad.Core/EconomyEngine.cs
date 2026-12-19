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
        double baseMonthly = nation.StateBudget / 12.0 * (nation.ImportedNavalShareEstimate ?? 1.0);
        if (nation.ImportedNavalShareEstimate.HasValue && nation.ImportedEconomy is { } forecast)
        {
            double growthModifier = forecast.TransportCapacityRatio < 1 ? 1 - forecast.TransportGdpLoss * 0.1 : 1;
            double transportGrowth = Lerp(-0.002, 0.0017, forecast.TransportCapacityRatio);
            baseMonthly *= Math.Pow(1 + forecast.WealthGrowth * growthModifier + transportGrowth, 12);
            baseMonthly -= nation.ImportedAnnualArmyBudget / 12 * nation.ImportedNavalShareEstimate.Value;
        }
        double effectiveBudget = nation.IsHuman ? baseMonthly : baseMonthly * Math.Max(0f, aiIncomeMultiplier);

        double techIncomeFactor = nation.ImportedAnnualIncomeEstimate is double income
            ? 1 - 0.65 * Math.Clamp(income / 1e12, 0, 1) : 1;
        double techExp = effectiveBudget * (nation.TechBudgetPercent / 100.0) * techIncomeFactor;
        double intelExp = nation.ImportedAnnualIncomeEstimate.HasValue
            ? 0 : effectiveBudget * (nation.IntelBudgetPercent / 100.0);
        double trainExp = nation.ImportedEconomy is { TrainingBudgetFraction: float trainingFraction, CrewPool: int crewPool } &&
            CrewTrainingCeiling(nation, crewPool, parameters) is double ceiling
            ? Lerp(0.75, 5, nation.StateBudget / 5e12) * trainingFraction * ceiling
            : effectiveBudget * (nation.TrainingBudgetPercent / 100.0);
        double yardExp = effectiveBudget * (nation.ShipyardBudgetPercent / 100.0);

        float trCost = parameters.GetFloat("tr_capacity_cost", 0.01f);
        double trExp = Math.Max(0f, nation.TransportCapacity) * trCost * (baseMonthly * 0.01);
        if (nation.ImportedEconomy is { } imported && nation.ImportedAnnualIncomeEstimate is double annualIncome)
        {
            trExp = trCost * annualIncome *
                Lerp(1.25, 0.75, imported.TransportCapacityRatio * 0.5) *
                Lerp(1, 0.75, annualIncome / 1e12) *
                Lerp(0.75, 1.875, nation.StateBudget / 5e12) *
                (1 + imported.TransportInvestment) * 0.5;
            if (imported.TransportCapacityRatio < 1 && nation.ImportedNavalShareEstimate is double navalShare)
                trExp += annualIncome / 12 * navalShare * imported.TransportIncomeLoss * 0.5;
            yardExp = imported.ShipyardExpansionTotalMonths > 0
                ? parameters.GetFloat("shipyard_dev_cost", 25f) *
                    Lerp(1, 20, imported.ShipyardCapacity / 350_000.0) *
                    imported.ShipyardExpansionAmount / imported.ShipyardExpansionTotalMonths
                : 0;
        }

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

    /// <summary>
    /// The most an imported nation can spend on crew training in a month: a fixed cost per man for the complement of
    /// its active fleet, plus its reserve pool, which counts for less the larger it is relative to that fleet.
    /// Null when an active ship's complement is unknown, so the fleet cannot be costed.
    /// </summary>
    private static double? CrewTrainingCeiling(NationState nation, int crewPool, ParamStore parameters)
    {
        double fleetCrew = 1;
        foreach (var ship in nation.Fleet)
        {
            if (ship.IsSunk || ship.ImportedState is not { } state || !IsTrainedFleet(state.Status)) continue;
            if (state.CommissioningCrewRequired is not int crew) return null;
            fleetCrew += crew;
        }
        double poolLimit = parameters.GetFloat("crew_pool_max_ratio", 5f) * fleetCrew;
        double poolShare = poolLimit > 0 ? Math.Clamp(crewPool / poolLimit, 0, 1) : crewPool > 0 ? 1 : 0;
        return (crewPool * Lerp(1, 0.05, poolShare) + fleetCrew) * parameters.GetFloat("crew_budget_cost_modifier", 10f);
    }

    private static bool IsTrainedFleet(SavedVesselStatus status) => status is not (SavedVesselStatus.Building or
        SavedVesselStatus.Inactive or SavedVesselStatus.Sunk or SavedVesselStatus.Scrapped or SavedVesselStatus.Removed or
        SavedVesselStatus.Mothballed or SavedVesselStatus.LowCrew);

    private static double Lerp(double from, double to, double fraction) =>
        from + (to - from) * Math.Clamp(fraction, 0, 1);

    internal static double EstimateAnnualArmyBudget(double stateBudget, double homePopulation, double totalPopulation,
        bool highTension, bool atWar, double militaryModifier, int turn, SavedEconomyInputs inputs, ParamStore parameters)
    {
        double turnsAtWar = inputs.WarStarted < 0 ? 0 : inputs.WarEnded < 0 ? turn - inputs.WarStarted
            : Math.Truncate((inputs.WarEnded - inputs.WarStarted) * inputs.ConscriptionRetention / 100.0);
        double budgetPerCapita = Lerp(0.35, 1, stateBudget / ((homePopulation + 1) * 1000));
        double conscription = Lerp(highTension ? 0.03 : 0.015, 0.115, turnsAtWar / 60 * militaryModifier) *
            budgetPerCapita * (inputs.ConscriptionBudgetPercent == 0 ? 1 : inputs.ConscriptionBudgetPercent / 100.0);
        double colonyContribution = (totalPopulation - homePopulation) * parameters.GetFloat("colony_percent_army", 0.05f);
        double armySize = (homePopulation + colonyContribution) * parameters.GetFloat("effective_men_ratio", 0.35f) * conscription;
        if (!atWar && homePopulation >= 200_000_000)
            armySize *= Lerp(1, 0.2, homePopulation / 500_000_000);
        double cost = armySize * parameters.GetFloat("Army_Force_Cost_Factor", 2000f) *
            Lerp(0.75, 1.35, totalPopulation / 750_000_000);
        return Math.Min(Math.Max(cost, 0.01), stateBudget * 0.55);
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
