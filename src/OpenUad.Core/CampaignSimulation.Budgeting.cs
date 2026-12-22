using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    private DesignUnlocks? _designUnlocks;

    /// <summary>Unlock data from the game's technologies table; every hull and part is allowed when absent.</summary>
    public DesignUnlocks? DesignUnlocks => _designUnlocks;

    public void ConfigureDesignUnlocks(LoadedGameData data) => _designUnlocks = DesignUnlocks.FromGameData(data);

    public bool IsHullUnlocked(NationState nation, string hullPartName) =>
        _designUnlocks?.IsHullUnlocked(nation, hullPartName) ?? true;

    public bool IsPartUnlocked(NationState nation, string partName) =>
        _designUnlocks?.IsPartUnlocked(nation, partName) ?? true;

    /// <summary>The design technology a nation has actually researched, counting the chosen components.</summary>
    public DesignTech TechForNation(NationState nation, IEnumerable<string> components, LoadedGameData data) =>
        DesignUnlocks.TechForNation(data, nation, components);

    private static void RequireHumanAtBoundary(CampaignSimulation sim, NationState nation)
    {
        if (!sim.IsAtTurnBoundary || !sim.Nations.Contains(nation) || !nation.IsHuman)
            throw new InvalidOperationException("Campaign changes are made between turns for the player's nation.");
    }

    /// <summary>Sets the research budget slider (percentage of the monthly naval budget).</summary>
    public bool SetTechBudget(NationState nation, float percent)
    {
        RequireHumanAtBoundary(this, nation);
        if (!float.IsFinite(percent)) return false;
        float max = Math.Max(1f, Params.GetFloat("tech_budget_max", 100f));
        nation.TechBudgetPercent = Math.Clamp(percent, 0f, max);
        return true;
    }

    /// <summary>Sets the crew training budget slider (0 to 1).</summary>
    public bool SetTrainingBudget(NationState nation, float fraction)
    {
        RequireHumanAtBoundary(this, nation);
        if (!float.IsFinite(fraction)) return false;
        fraction = Math.Clamp(fraction, 0f, 1f);
        nation.TrainingBudgetPercent = fraction * 100f;
        if (nation.ImportedEconomy is { } economy)
            nation.ImportedEconomy = economy with { TrainingBudgetFraction = fraction };
        return true;
    }

    /// <summary>Sets the transport capacity investment slider (-1 to 1, 0 neutral).</summary>
    public bool SetTransportBudget(NationState nation, float value)
    {
        RequireHumanAtBoundary(this, nation);
        if (!float.IsFinite(value)) return false;
        value = Math.Clamp(value, -1f, 1f);
        nation.TransportCapacityBudget = value;
        if (nation.ImportedEconomy is { } economy)
            nation.ImportedEconomy = economy with { TransportInvestment = value };
        return true;
    }

    public bool SetIntelBudget(NationState nation, float percent)
    {
        RequireHumanAtBoundary(this, nation);
        if (!float.IsFinite(percent)) return false;
        float max = Math.Max(1f, Params.GetFloat("intel_budget_max", 25f));
        nation.IntelBudgetPercent = Math.Clamp(percent, 0f, max);
        return true;
    }

    // ---- Shipyard development ----

    public float ShipyardSize(NationState nation) =>
        nation.ImportedEconomy is { } economy ? economy.ShipyardCapacity : nation.ShipyardTons;

    public int ShipyardExpansionMonthsLeft(NationState nation) =>
        nation.ImportedEconomy is { } economy ? economy.ShipyardExpansionMonthsLeft : nation.ShipyardExpansionMonthsLeft;

    public int ShipyardExpansionTotalMonths(NationState nation) =>
        nation.ImportedEconomy is { } economy ? economy.ShipyardExpansionTotalMonths : nation.ShipyardExpansionTotalMonths;

    public float ShipyardExpansionAmount(NationState nation) =>
        nation.ImportedEconomy is { } economy ? economy.ShipyardExpansionAmount : nation.ShipyardExpansionAmount;

    public float ShipyardDevelopmentCostPerMonth(NationState nation, float amountTons, int months)
    {
        if (!float.IsFinite(amountTons) || amountTons <= 0f || months <= 0) return 0f;
        float factor = 1f + 19f * Math.Clamp(ShipyardSize(nation) / 350_000f, 0f, 1f);
        return Params.GetFloat("shipyard_dev_cost", 25f) * factor * amountTons / months;
    }

    public float ShipyardDevelopmentTotalCost(NationState nation, float amountTons, int months) =>
        ShipyardDevelopmentCostPerMonth(nation, amountTons, months) * months;

    public (float MinAmount, float MaxAmount, float MinMonths, float MaxMonths) ShipyardDevelopmentLimits(float yearMultiplier = 1f)
    {
        float minAmount = Params.GetFloat("shipyard_dev_min_amount_tons", 500f) * yearMultiplier;
        float maxAmount = Params.GetFloat("shipyard_dev_max_amount_tons", 4000f) * yearMultiplier;
        return (Math.Min(minAmount, maxAmount), Math.Max(minAmount, maxAmount),
            Math.Max(1f, Params.GetFloat("shipyard_dev_min_time_months", 6f)),
            Math.Max(1f, Params.GetFloat("shipyard_dev_max_time_months", 24f)));
    }

    public bool CanStartShipyardDevelopment(NationState nation, out string? problem)
    {
        problem = null;
        if (!IsAtTurnBoundary || !Nations.Contains(nation) || !nation.IsHuman) { problem = "Wait for the turn to end."; return false; }
        if (ShipyardExpansionMonthsLeft(nation) > 0) { problem = "Shipyard development is already under way."; return false; }
        if (nation.StateBudget <= 0d) { problem = "The state budget cannot support development."; return false; }
        return true;
    }

    public bool TryStartShipyardDevelopment(NationState nation, float amountTons, int months, out string? problem)
    {
        if (!CanStartShipyardDevelopment(nation, out problem)) return false;
        var (minAmount, maxAmount, minMonths, maxMonths) = ShipyardDevelopmentLimits();
        if (!float.IsFinite(amountTons) || amountTons < minAmount || amountTons > maxAmount)
        {
            problem = $"Choose between {minAmount:N0} and {maxAmount:N0} tons.";
            return false;
        }
        if (months < minMonths || months > maxMonths)
        {
            problem = $"Choose between {minMonths:N0} and {maxMonths:N0} months.";
            return false;
        }
        SetShipyardExpansion(nation, months, months, amountTons);
        return true;
    }

    public bool CancelShipyardDevelopment(NationState nation, out float retainedTons)
    {
        retainedTons = 0f;
        if (!IsAtTurnBoundary || !Nations.Contains(nation) || !nation.IsHuman) return false;
        int monthsLeft = ShipyardExpansionMonthsLeft(nation), total = ShipyardExpansionTotalMonths(nation);
        if (total <= 0 || monthsLeft <= 0) return false;
        float amount = ShipyardExpansionAmount(nation);
        float penalty = Params.GetFloat("shipyard_cancel_built_penalty", 0.5f);
        retainedTons = (1f - (monthsLeft + 1f) / (total + 1f)) * amount * penalty;
        SetShipyardExpansion(nation, 0, 0, 0f);
        if (retainedTons > 0f) AddShipyardSize(nation, retainedTons);
        return true;
    }

    private void SetShipyardExpansion(NationState nation, int monthsLeft, int totalMonths, float amount)
    {
        if (nation.ImportedEconomy is { } economy)
        {
            nation.ImportedEconomy = economy with
            {
                ShipyardExpansionMonthsLeft = monthsLeft,
                ShipyardExpansionTotalMonths = totalMonths,
                ShipyardExpansionAmount = amount,
            };
        }
        else
        {
            nation.ShipyardExpansionMonthsLeft = monthsLeft;
            nation.ShipyardExpansionTotalMonths = totalMonths;
            nation.ShipyardExpansionAmount = amount;
        }
    }

    private void AddShipyardSize(NationState nation, float tons)
    {
        if (tons <= 0f) return;
        if (nation.ImportedEconomy is { } economy)
        {
            nation.ImportedEconomy = economy with { ShipyardCapacity = economy.ShipyardCapacity + tons };
            if (nation.ImportedConstructionCapacity is float capacity) nation.ImportedConstructionCapacity = capacity + tons;
        }
        else
        {
            nation.ShipyardTons += tons;
        }
    }

    /// <summary>Advances a player's or non-imported nation's shipyard development one month.</summary>
    private void AdvanceShipyardDevelopment(NationState nation)
    {
        // Imported AI schemes are already ticked by ApplyImportedAiBudgets, which also completes them.
        if (nation.ImportedEconomy is not null && !nation.IsHuman) return;
        int monthsLeft = ShipyardExpansionMonthsLeft(nation);
        int total = ShipyardExpansionTotalMonths(nation);
        if (total <= 0 || monthsLeft <= 0) return;
        if (nation.IsBlockaded)
        {
            float stallChance = Math.Clamp(Params.GetFloat("blockade_shipyard_stall_chance", 0.25f), 0f, 1f);
            if (stallChance > 0f)
            {
                var random = new BattleRandom(AiPersonality.Mix(
                    $"blockade-development/{nation.Id}/{CurrentTurn}", RandomSeed));
                if (random.NextFloat() < stallChance)
                {
                    if (LastReports is not null)
                        LastReports.Add($"{nation.DisplayName}: shipyard development stalled by the blockade.");
                    return;
                }
            }
        }
        float amount = ShipyardExpansionAmount(nation);
        monthsLeft--;
        if (monthsLeft <= 0)
        {
            SetShipyardExpansion(nation, 0, 0, 0f);
            AddShipyardSize(nation, amount);
            if (LastReports is not null)
                LastReports.Add($"{nation.DisplayName}: shipyard development completed (+{amount:N0} t).");
        }
        else
        {
            SetShipyardExpansion(nation, monthsLeft, total, amount);
        }
    }

    /// <summary>Applies the month's transport capacity growth for table-built campaigns (imported campaigns keep the saved ratio).</summary>
    private void AdvanceTransportCapacity(NationState nation)
    {
        if (nation.ImportedEconomy is not null || !nation.IsMajorPower) return;
        float ratio = Math.Clamp(nation.TransportCapacity / 100f, 0f, 2f);
        float lerp = 3f + (0.7f - 3f) * Math.Clamp(ratio * 0.5f, 0f, 1f);
        float delta = Params.GetFloat("transport_capacity_growth", 0.01f) * nation.TransportCapacityBudget * lerp;
        ratio = Math.Clamp(ratio + delta, 0f, 2f);
        nation.TransportCapacity = ratio * 100f;
    }

    /// <summary>Toggles a technology type among the player's three research priorities; adding a fourth drops the oldest.</summary>
    public bool ToggleResearchPriority(NationState nation, string techType)
    {
        if (!IsAtTurnBoundary || !Nations.Contains(nation) || !nation.IsHuman || string.IsNullOrWhiteSpace(techType)) return false;
        var priorities = nation.PriorityTechTypes;
        if (priorities.Contains(techType))
        {
            priorities.Remove(techType);
            return true;
        }
        if (priorities.Count >= 3)
        {
            // Deterministic eviction: set ordering is insertion-ordered enough for a small priority list.
            string oldest = priorities.First();
            priorities.Remove(oldest);
        }
        priorities.Add(techType);
        return true;
    }

    public IReadOnlyList<string> ResearchPriorities(NationState nation) => nation.PriorityTechTypes.ToArray();

    /// <summary>Adds a player's saved design, replacing any earlier design of the same name.</summary>
    public bool SavePlayerDesign(NationState nation, ShipBlueprint blueprint)
    {
        if (!IsAtTurnBoundary || !Nations.Contains(nation) || !nation.IsHuman || string.IsNullOrWhiteSpace(blueprint.Name)) return false;
        int existing = nation.Designs.FindIndex(d => string.Equals(d.Name, blueprint.Name, StringComparison.Ordinal));
        if (existing >= 0) nation.Designs[existing] = blueprint;
        else nation.Designs.Insert(0, blueprint);
        return true;
    }

    public bool DeletePlayerDesign(NationState nation, string name)
    {
        if (!IsAtTurnBoundary || !Nations.Contains(nation) || !nation.IsHuman) return false;
        nation.ObsoleteDesigns.RemoveAll(n => string.Equals(n, name, StringComparison.Ordinal));
        return nation.Designs.RemoveAll(d => string.Equals(d.Name, name, StringComparison.Ordinal)) > 0;
    }

    /// <summary>Marks or clears a saved design as obsolete; obsolete designs cannot be ordered anew.</summary>
    public bool SetDesignObsolete(NationState nation, string name, bool obsolete)
    {
        if (!IsAtTurnBoundary || !Nations.Contains(nation) || string.IsNullOrWhiteSpace(name)) return false;
        nation.ObsoleteDesigns.RemoveAll(n => string.Equals(n, name, StringComparison.Ordinal));
        if (obsolete) nation.ObsoleteDesigns.Add(name);
        return true;
    }

    public bool IsDesignObsolete(NationState nation, string name) =>
        nation.ObsoleteDesigns.Contains(name, StringComparer.Ordinal);
}
