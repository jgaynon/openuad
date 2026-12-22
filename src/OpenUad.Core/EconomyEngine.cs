using System;
using OpenUad.Core.Battle;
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
                AiResearch: 1.03f), // ApplyDifficulty (2cf6b0): literal 0x3f83d70a
            CampaignDifficulty.Normal => new DifficultyMultipliers(
                AiIncome: parameters.GetFloat("ai_difficulty_normal_income_multiplier", 1.0f),
                AiAggression: parameters.GetFloat("ai_difficulty_normal_aggression_multiplier", 1.0f),
                AiTension: parameters.GetFloat("ai_difficulty_normal_tension_multiplier", 1.0f),
                AiResearch: 1.0625f), // ApplyDifficulty (2cf6b0): literal 0x3f880000
            CampaignDifficulty.Hard => new DifficultyMultipliers(
                AiIncome: parameters.GetFloat("ai_difficulty_hard_income_multiplier", 1.0f),
                AiAggression: parameters.GetFloat("ai_difficulty_hard_aggression_multiplier", 1.0f),
                AiTension: parameters.GetFloat("ai_difficulty_hard_tension_multiplier", 1.0f),
                AiResearch: parameters.GetFloat("ai_difficulty_hard_tech_multiplier", 1.0f)),
            CampaignDifficulty.Legendary => new DifficultyMultipliers(
                AiIncome: parameters.GetFloat("ai_difficulty_legendary_income_multiplier", 1.0f),
                AiAggression: parameters.GetFloat("ai_difficulty_legendary_aggression_multiplier", 1.0f),
                AiTension: parameters.GetFloat("ai_difficulty_legendary_tension_multiplier", 1.0f),
                AiResearch: parameters.GetFloat("ai_difficulty_legendary_tech_multiplier", 1.0f)),
            _ => new DifficultyMultipliers(1f, 1f, 1f, 1f),
        };

    public static EconomyBreakdown ComputeMonthlyBreakdown(
        NationState nation,
        ParamStore parameters,
        float aiIncomeMultiplier = 1f)
    {
        // Only the naval share of the state budget reaches the navy. Imported nations carry their own estimate;
        // others take the base percentage, before government, event and wartime effects.
        double navalShare = nation.ImportedNavalShareEstimate
            ?? Math.Clamp(parameters.GetFloat("naval_budget_percent", 5f), 0.1, 100) / 100;
        double baseMonthly = nation.StateBudget / 12.0 * navalShare;
        if (nation.ImportedNavalShareEstimate.HasValue && nation.ImportedEconomy is { } forecast)
        {
            double growthModifier = forecast.TransportCapacityRatio < 1 ? 1 - forecast.TransportGdpLoss * 0.1 : 1;
            double transportGrowth = Lerp(-0.002, 0.0017, forecast.TransportCapacityRatio);
            baseMonthly *= Math.Pow(1 + forecast.WealthGrowth * growthModifier + transportGrowth, 12);
        }
        else if (nation.ImportedEconomy is null && nation.WealthGrowthForecast is double growth)
        {
            baseMonthly *= Math.Pow(1 + growth, 12);
        }
        // The army's estimated allocation comes out of the state budget before the navy takes its share.
        baseMonthly -= nation.ImportedAnnualArmyBudget / 12 * navalShare;
        // A change of government lowers the naval share for a while, as the original's government-change penalty does.
        baseMonthly *= Math.Max(0d, 1d - nation.GovernmentChangePenalty * 0.05d);
        if (nation.ImportedEconomy is null)
        {
            // Transport capacity above full raises income; below full it loses some.
            double ratio = Math.Clamp(nation.TransportCapacity / 100.0, 0.0, 2.0);
            double transportFactor = ratio < 1.0
                ? Math.Clamp(1.0 - (1.0 - ratio) * 0.5, 0.5, 1.0)
                : 1.0 + (ratio - 1.0) * parameters.GetFloat("tr_capacity_bonus", 0.1f);
            baseMonthly *= transportFactor;
            if (ratio < 1.0 && nation.TransportIncomeLoss > 0f)
                baseMonthly *= Math.Clamp(1.0 - nation.TransportIncomeLoss, 0.5, 1.0);
        }
        double effectiveBudget = nation.IsHuman ? baseMonthly : baseMonthly * Math.Max(0f, aiIncomeMultiplier);
        if (nation.IsBlockaded)
            effectiveBudget *= Math.Clamp(1.0 - parameters.GetFloat("blockade_income_modifier", 0.5f), 0.0, 1.0);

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
        if (nation.ImportedEconomy is null && nation.ShipyardExpansionTotalMonths > 0 && nation.ShipyardExpansionMonthsLeft > 0)
        {
            float factor = 1f + 19f * Math.Clamp(nation.ShipyardTons / 350_000f, 0f, 1f);
            yardExp = parameters.GetFloat("shipyard_dev_cost", 25f) * factor *
                nation.ShipyardExpansionAmount / nation.ShipyardExpansionTotalMonths;
        }

        float trCost = parameters.GetFloat("tr_capacity_cost", 0.01f);
        double trExp = Math.Max(0f, nation.TransportCapacity) * trCost * (baseMonthly * 0.01);
        if (nation.ImportedEconomy is null)
        {
            trExp *= Math.Clamp((nation.TransportCapacityBudget + 1f) * 0.5f, 0f, 1f);
            double trRatio = Math.Clamp(nation.TransportCapacity / 100.0, 0.0, 2.0);
            if (trRatio < 1.0 && nation.TransportIncomeLoss > 0f)
                trExp += baseMonthly * nation.TransportIncomeLoss * 0.5;
        }
        if (nation.ImportedEconomy is { } imported && nation.ImportedAnnualIncomeEstimate is double annualIncome)
        {
            trExp = trCost * annualIncome *
                Lerp(1.25, 0.75, imported.TransportCapacityRatio * 0.5) *
                Lerp(1, 0.75, annualIncome / 1e12) *
                Lerp(0.75, 1.875, nation.StateBudget / 5e12) *
                (1 + imported.TransportInvestment) * 0.5;
            if (imported.TransportCapacityRatio < 1 && nation.ImportedNavalShareEstimate is double importedShare)
                trExp += annualIncome / 12 * importedShare * imported.TransportIncomeLoss * 0.5;
            yardExp = imported.ShipyardExpansionTotalMonths > 0 && imported.ShipyardExpansionMonthsLeft > 0
                ? parameters.GetFloat("shipyard_dev_cost", 25f) *
                    Lerp(1, 20, imported.ShipyardCapacity / 350_000.0) *
                    imported.ShipyardExpansionAmount / imported.ShipyardExpansionTotalMonths
                : 0;
        }

        var ships = nation.ImportedEconomy is null ? null : ImportedShipExpenses(nation, parameters);

        return new EconomyBreakdown(
            MonthlyBudget: effectiveBudget,
            TechExpense: techExp,
            IntelExpense: intelExp,
            TrainingExpense: trainExp,
            ShipyardExpense: yardExp,
            TransportExpense: trExp,
            ShipMaintenanceExpense: ships?.Maintenance ?? nation.ShipMaintenanceExpense + OwnShipUpkeep(nation, parameters),
            ShipBuildingExpense: ships?.Building ?? nation.ShipBuildingExpense,
            ShipRepairExpense: ships?.Repair ?? nation.ShipRepairExpense,
            ShipCommissioningExpense: ships?.Commissioning ?? nation.ShipCommissioningExpense,
            ShipRefitExpense: ships?.Refit ?? nation.ShipRefitExpense,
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

    /// <summary>
    /// Monthly upkeep, construction and commissioning of an imported nation's ships, from each design's price. Upkeep
    /// follows the ship's role and readiness, with a running cost at sea; building pays the price spread over the
    /// unhindered build time, and both are raised while the yards are over capacity. Ships without a price are left out.
    /// </summary>
    private static (double Maintenance, double Building, double Commissioning, double Repair, double Refit)? ImportedShipExpenses(
        NationState nation, ParamStore parameters)
    {
        float penalty = nation.ImportedSurfaceShipyardLoad is float load && nation.ImportedConstructionCapacity is >= 0f and var capacity
            ? CampaignSimulation.ConstructionPenalty(load, capacity) : 1f;
        float upkeepRate = parameters.GetFloat("ship_maintenance", 0.05f);
        double maintenance = 0, building = 0, commissioning = 0, repair = 0, refit = 0;
        foreach (var ship in nation.Fleet)
        {
            if (ship.IsSunk || ship.ImportedState is not { DesignCost: > 0f and var cost } state) continue;
            bool paused = state.Status == SavedVesselStatus.Building && state.BuildPaused == true;
            float repairPriority = ship.RepairPriority switch { 0 => 0.5f, 2 => 1.5f, 3 => 2f, _ => 1f };
            switch (state.Status)
            {
                case SavedVesselStatus.InPort or SavedVesselStatus.AtSea or SavedVesselStatus.Refitting or
                    SavedVesselStatus.Mothballed or SavedVesselStatus.LowCrew:
                case SavedVesselStatus.Building when paused:
                double upkeep = upkeepRate * cost * (state.MaintenanceTechFactor ?? 1f) * penalty;
                    if (state.Status is SavedVesselStatus.Mothballed or SavedVesselStatus.LowCrew)
                        upkeep *= parameters.GetFloat("mothball_maintenance_cost_multiplier", 0.3f);
                    else if (state.Status is not (SavedVesselStatus.Building or SavedVesselStatus.Refitting))
                        upkeep *= RoleMaintenance(state.Role, parameters);
                    if (paused) upkeep *= parameters.GetFloat("suspend_cost_multiplier", 0.3f);
                    // An over-full port raises the upkeep of the ships in it.
                    if (state.PortFullness is > 0f and float fullness)
                        upkeep *= 1 + parameters.GetFloat("port_capacity_penalty", 0.25f) * fullness;
                    if (state.Status == SavedVesselStatus.AtSea)
                    {
                        // A ship at sea low on fuel costs more to keep up; its running cost at sea is unchanged.
                        if (state.Fuel <= parameters.GetFloat("low_fuel_threshold", 10f))
                            upkeep *= parameters.GetFloat("lowfuel_maintenance_multiplier", 1.25f);
                        upkeep += cost * parameters.GetFloat("ship_movement_cost_turn", 0.0025f);
                    }
                    maintenance += upkeep;
                    break;
                // As in the shipyard, only a build known to be running is paid for.
                case SavedVesselStatus.Building when state.BuildPaused == false &&
                    BaseConstructionMonths(state, parameters) is int months:
                    building += cost / months * penalty;
                    break;
                case SavedVesselStatus.Commissioning when BaseConstructionMonths(state, parameters) is int months:
                    commissioning += parameters.GetFloat("commissioning_cost_mult", 0.7f) * cost / months;
                    break;
                case SavedVesselStatus.Repairing when state.RepairPaused != true:
                    repair += cost * parameters.GetFloat("ship_repair_cost_rate", 0.01f) * repairPriority;
                    break;
            }
        }
        return (maintenance, building, commissioning, repair, refit);
    }

    /// <summary>
    /// Monthly upkeep of the ships OpenUAD built itself that carry a price: <c>ship_maintenance</c> of the price, lowered
    /// by the design's maintenance technology, raised
    /// for a ship at sea low on fuel, plus the running cost at sea, as for imported ships at sea.
    /// </summary>
    internal static double OwnShipUpkeep(NationState nation, ParamStore parameters)
    {
        float upkeepRate = parameters.GetFloat("ship_maintenance", 0.05f);
        double total = 0;
        foreach (var ship in nation.Fleet)
        {
            if (ship.IsSunk || ship.ImportedState is not null || ship.DesignCost is not (> 0f and float cost)) continue;
            double upkeep = upkeepRate * cost * OwnMaintenanceTechFactor(ship);
            if (ship.Mothballed) upkeep *= parameters.GetFloat("mothball_maintenance_cost_multiplier", 0.3f);
            else if (!ship.Refitting) upkeep *= RoleMaintenance(ship.Role, parameters);
            // An over-full port raises the upkeep of the ships in it.
            if (!nation.OwnFleetAtSea && nation.OwnPortFullness > 0f)
                upkeep *= 1 + parameters.GetFloat("port_capacity_penalty", 0.25f) * nation.OwnPortFullness;
            if (nation.OwnFleetAtSea)
            {
                if (ship.RangeKm is > 0 && ship.Fuel <= parameters.GetFloat("low_fuel_threshold", 10f))
                    upkeep *= parameters.GetFloat("lowfuel_maintenance_multiplier", 1.25f);
                upkeep += cost * parameters.GetFloat("ship_movement_cost_turn", 0.0025f);
            }
            total += upkeep;
        }
        foreach (var submarine in nation.Submarines)
        {
            if (submarine.Condition <= 0f) continue;
            double upkeep = submarine.Upkeep;
            if (upkeep <= 0d) continue;
            if (submarine.Mothballed) upkeep *= parameters.GetFloat("mothball_maintenance_cost_multiplier", 0.3f);
            else
            {
                string key = submarine.SubRole switch
                {
                    SubmarineRole.Defend => "sub_defend_maintenance_multiplier",
                    SubmarineRole.Unrestricted => "sub_unrestricted_maintenance_multiplier",
                    _ => "sub_restricted_maintenance_multiplier",
                };
                upkeep *= parameters.GetFloat(key, 1f);
            }
            total += upkeep;
        }
        return total;
    }

    /// <summary>One less a hundredth of the design's <c>maintenance_tech</c> technology, never below zero; 1 without a design.</summary>
    internal static float OwnMaintenanceTechFactor(FleetShip ship) =>
        ship.Blueprint?.Tech.Effects.GetValueOrDefault("maintenance_tech") is float reduction && float.IsFinite(reduction)
            ? MathF.Max(0f, 1f - reduction / 100f) : 1f;

    private static float RoleMaintenance(int? role, ParamStore parameters) => role switch
    {
        1 => parameters.GetFloat("sea_control_maintenance_multiplier", 1.2f),
        2 => parameters.GetFloat("limited_maintenance_multiplier", 0.5f),
        3 => parameters.GetFloat("invade_role_maintenance_multiplier", 1.2f),
        4 => parameters.GetFloat("protect_role_maintenance_multiplier", 1.2f),
        5 => parameters.GetFloat("defend_maintenance_multiplier", 0.65f),
        _ => 1f,
    };

    /// <summary>The build time of an imported ship before any capacity penalty, as the shipyard rounds it.</summary>
    internal static int? BaseConstructionMonths(SavedVesselState state, ParamStore parameters)
    {
        if (state is not { ConstructionDisplacement: > 0f and var displacement, ConstructionTechnologyFactor: float technology })
            return null;
        float duration = (5f + MathF.Sqrt(displacement) * parameters.GetFloat("ship_construction_time_modifier", 1f) / 7f) * technology;
        return float.IsFinite(duration) ? CampaignSimulation.RoundedMonths(duration) : null;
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
        double trRatio = nation.ImportedEconomy is { } imported
            ? Math.Clamp(imported.TransportCapacityRatio, 0.0, 2.0)
            : Math.Clamp(nation.TransportCapacity / 100.0, 0.0, 2.0);
        if (trRatio < 1.0 && nation.TransportGdpLoss > 0f)
            monthlyGrowthRate *= Math.Max(0.0, 1.0 - nation.TransportGdpLoss * 0.1);
        nation.StateBudget = Math.Max(1.0, nation.StateBudget * (1.0 + monthlyGrowthRate));
        return breakdown;
    }
}
