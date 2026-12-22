using System;
using System.Linq;
using OpenUad.Core.Battle;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    /// <summary>
    /// Applies the original imported-campaign AI budget updates (battle formulas 20): <c>AiTechBudget</c>,
    /// <c>AiTransportCapacityBudget</c>, <c>AiCrewTrainingBudget</c> and shipyard development after the monthly tick
    /// and after research resolves, so the result is the budget state the next snapshot carries.
    /// </summary>
    private void ApplyImportedAiBudgets(NationState nation, EconomyBreakdown breakdown)
    {
        if (nation.IsHuman || !nation.IsMajorPower || nation.ImportedEconomy is not { } economy) return;
        if (nation.Personality is not { } personality) return;

        // CashAndIncome(useOnlyNegativeIncome: true): positive monthly income is excluded from the cash figure.
        double cashAndIncome = nation.Cash + Math.Min(0d, breakdown.NetMonthlyIncome);

        // AiTechBudget (2ce0f0): clamp the share to 0.4..1 and cap at tech_budget_max percent.
        if (cashAndIncome <= 0d)
        {
            nation.TechBudgetPercent = 0.3f;
        }
        else
        {
            double share = Math.Clamp(1d - breakdown.TechExpense * personality.TechMod / cashAndIncome, 0.4d, 1d);
            float max = Params.GetFloat("tech_budget_max", 100f);
            nation.TechBudgetPercent = (float)(Math.Min(max * 0.01d, share) * 100d);
        }

        // AiTransportCapacityBudget (2ce020): InverseLerp from ai_min_tr_capacity_expenses * cash * aiTrMod
        // to ai_max_tr_capacity_expenses * cash, mapped from 0..1 onto -1..1. No cash leaves the slider at 0.2.
        float transportBudget;
        if (cashAndIncome <= 0d)
        {
            transportBudget = 0.2f;
        }
        else
        {
            float min = Params.GetFloat("ai_min_tr_capacity_expenses", 0.1f);
            float max = Params.GetFloat("ai_max_tr_capacity_expenses", 1f);
            double a = min * cashAndIncome * personality.TransportMod;
            double b = max * cashAndIncome;
            double inverse = a == b ? 0d : Math.Clamp((breakdown.TransportExpense - a) / (b - a), 0d, 1d);
            transportBudget = (float)(-1d + 2d * inverse);
        }

        // AiCrewTrainingBudget (2cda00): when the crew pool cannot meet the shortages, train at full budget;
        // otherwise map current training expense between the personality-scaled min and max cash fractions.
        float trainingBudget;
        if (cashAndIncome <= 0d)
        {
            trainingBudget = 0.1f;
        }
        else
        {
            double needed = nation.Fleet
                .Where(ship => ship.ImportedState is null || ship.ImportedState.CrewPercent is < 1f)
                .Sum(ship => (double)ship.Spec.TotalCrew);
            if ((economy.CrewPool ?? 0) <= needed)
            {
                trainingBudget = 1f;
            }
            else
            {
                float min = Params.GetFloat("ai_min_crew_training_expenses", 1f);
                float max = Params.GetFloat("ai_max_crew_training_expenses", 0.1f);
                double a = min * cashAndIncome * personality.TrainingMod;
                double b = max * cashAndIncome;
                trainingBudget = (float)(a == b ? 0d : Math.Clamp((breakdown.TrainingExpense - a) / (b - a), 0d, 1d));
            }
        }

        // Shipyard development (2ce190): active work ticks down; an AI with no work starts a scheme when the
        // expected monthly cost clears ai_shipyard_threshold_cost; negative cash cancels the work.
        int previousMonths = economy.ShipyardExpansionMonthsLeft;
        bool blockadeStalled = false;
        if (nation.IsBlockaded)
        {
            float stallChance = Math.Clamp(Params.GetFloat("blockade_shipyard_stall_chance", 0.25f), 0f, 1f);
            if (stallChance > 0f)
            {
                var random = new BattleRandom(AiPersonality.Mix(
                    $"blockade-ai-development/{nation.Id}/{CurrentTurn}", RandomSeed));
                if (random.NextFloat() < stallChance) blockadeStalled = true;
            }
        }
        int monthsLeft = blockadeStalled ? previousMonths : Math.Max(0, previousMonths - 1);
        int totalMonths = economy.ShipyardExpansionTotalMonths;
        float amount = economy.ShipyardExpansionAmount;
        if (monthsLeft == 0)
        {
            totalMonths = 0;
            amount = 0f;
        }
        if (cashAndIncome <= 0d)
        {
            monthsLeft = 0;
            totalMonths = 0;
            amount = 0f;
        }
        else if (monthsLeft == 0 && !blockadeStalled)
        {
            float rate = 0.5f;
            float minTime = Params.GetFloat("shipyard_dev_min_time_months", 6f);
            float maxTime = Params.GetFloat("shipyard_dev_max_time_months", 24f);
            float minTons = Params.GetFloat("shipyard_dev_min_amount_tons", 500f);
            float maxTons = Params.GetFloat("shipyard_dev_max_amount_tons", 4000f);
            int year = StartYear + CurrentTurn / 12;
            // GetBaseYearMultiplier(8, 1, current year) at the 1900 start is 2.0 and rises by 0.1/year.
            float yearMultiplier = 2f + 0.1f * (year - 1900);
            float schemeMonths = minTime + (maxTime - minTime) * rate;
            float schemeTons = (minTons * yearMultiplier) + ((maxTons - minTons) * yearMultiplier) * rate;
            float shipyardFactor = 1f + 19f * Math.Clamp(economy.ShipyardCapacity / 350_000f, 0f, 1f);
            float cost = Params.GetFloat("shipyard_dev_cost", 25f);
            float threshold = Params.GetFloat("ai_shipyard_threshold_cost", 0.25f);
            float shipyardMod = MathF.Max(0.001f, personality.ShipyardMod);
            if (((cost * schemeTons * shipyardFactor) / schemeMonths) * threshold / shipyardMod < cashAndIncome)
            {
                monthsLeft = (int)MathF.Ceiling(schemeMonths);
                totalMonths = monthsLeft;
                amount = schemeTons;
            }
        }

        nation.ImportedEconomy = economy with
        {
            TransportInvestment = transportBudget,
            TrainingBudgetFraction = trainingBudget,
            ShipyardExpansionMonthsLeft = monthsLeft,
            ShipyardExpansionTotalMonths = totalMonths,
            ShipyardExpansionAmount = amount,
        };
        if (previousMonths > 0 && monthsLeft == 0 && cashAndIncome > 0d)
        {
            float completed = economy.ShipyardExpansionAmount;
            if (completed > 0f)
            {
                nation.ImportedEconomy = nation.ImportedEconomy with { ShipyardCapacity = economy.ShipyardCapacity + completed };
                if (nation.ImportedConstructionCapacity is float capacity) nation.ImportedConstructionCapacity = capacity + completed;
            }
        }
        nation.ShipyardTons = nation.ImportedEconomy.ShipyardCapacity;
    }
}
