using System;
using System.Linq;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    /// <summary>
    /// Applies the original imported-campaign AI budget updates (battle formulas 20): <c>AiTechBudget</c>,
    /// <c>AiTransportCapacityBudget</c> and <c>AiCrewTrainingBudget</c> after the monthly tick and after research
    /// resolves, so the result is the budget state the next snapshot carries. Shipyard expansion remains future work.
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

        nation.ImportedEconomy = economy with
        {
            TransportInvestment = transportBudget,
            TrainingBudgetFraction = trainingBudget,
        };
    }
}
