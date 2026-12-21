using System;
using OpenUad.Core;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    /// <summary>
    /// Applies the original imported-campaign AI budget updates (battle formulas 20). This pass models
    /// <c>AiTechBudget</c> after the monthly tick and after research resolves, so the result is the tech budget
    /// the next snapshot carries; transport, training and shipyard budget passes remain future follow-ups.
    /// </summary>
    private void ApplyImportedAiBudgets(NationState nation, EconomyBreakdown breakdown)
    {
        if (nation.IsHuman || !nation.IsMajorPower || nation.ImportedEconomy is null) return;
        if (nation.Personality is not { } personality) return;

        // AiTechBudget (2ce0f0): CashAndIncome(useOnlyNegativeIncome: true) excludes positive monthly income.
        double cashAndIncome = nation.Cash + Math.Min(0d, breakdown.NetMonthlyIncome);
        if (cashAndIncome <= 0d)
        {
            nation.TechBudgetPercent = 0.3f;
            return;
        }
        double techExpense = breakdown.TechExpense;
        double share = Math.Clamp(1d - techExpense * personality.TechMod / cashAndIncome, 0.4d, 1d);
        float max = Params.GetFloat("tech_budget_max", 100f);
        nation.TechBudgetPercent = (float)(Math.Min(max * 0.01d, share) * 100d);
    }
}
