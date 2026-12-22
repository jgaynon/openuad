using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    /// <summary>Whether any province carries port data; when none does (synthetic fixtures), every province may be invaded.</summary>
    private bool HasProvincePortData => Provinces.Any(p => p.HasPort);

    /// <summary>Transfers a province to a new major owner, moving its yearly income between the two state budgets.</summary>
    public bool TransferProvince(ProvinceState province, NationState newOwner, NationState? oldOwner, string reason) =>
        TransferProvinceToOwner(province, newOwner.Id, oldOwner?.Id ?? province.ControllerId, reason);

    /// <summary>Transfers a province to any owner id (major or simulated medium/minor nation).</summary>
    public bool TransferProvinceToOwner(ProvinceState province, string newOwnerId, string reason = "transfer") =>
        TransferProvinceToOwner(province, newOwnerId, province.ControllerId, reason);

    private bool TransferProvinceToOwner(ProvinceState province, string newOwnerId, string oldOwnerId, string reason)
    {
        if (!Provinces.Contains(province) || province.ControllerId != oldOwnerId || oldOwnerId == newOwnerId) return false;
        var oldNation = Nation(oldOwnerId);
        var oldMinor = MinorNationById(oldOwnerId);
        var newNation = Nation(newOwnerId);
        var newMinor = MinorNationById(newOwnerId);
        if (newNation is null && (newMinor is null || newMinor.IsDissolved)) return false;
        double income = province.AnnualIncome;
        if (income <= 0d)
        {
            float yearFraction = Math.Clamp((StartYear + CurrentTurn / 12f - 1890f) / 50f, 0f, 1f);
            income = Math.Max(0.01, province.Development * Params.GetFloat("province_income", 1_000_000f) *
                (1 + (Params.GetFloat("province_income_max_modifier", 4f) - 1) * yearFraction));
            province.AnnualIncome = income;
        }
        if (oldNation is not null)
        {
            oldNation.StateBudget = Math.Max(1d, oldNation.StateBudget - income);
            if (oldNation.ImportedAnnualIncomeEstimate is double oldIncome)
                oldNation.ImportedAnnualIncomeEstimate = Math.Max(0d, oldIncome - income);
        }
        else if (oldMinor is not null)
        {
            AdjustMinorOwnership(oldOwnerId, -income, -1);
        }
        province.PreviousOwner = oldOwnerId;
        province.ControllerId = newOwnerId;
        province.RevoltCooldown = 24;
        province.RevoltChance = 0.02f;
        if (string.IsNullOrWhiteSpace(province.Claimant)) province.Claimant = oldOwnerId;
        if (newNation is not null)
        {
            newNation.StateBudget += income;
            if (newNation.ImportedAnnualIncomeEstimate is double newIncome)
                newNation.ImportedAnnualIncomeEstimate = newIncome + income;
        }
        else if (newMinor is not null)
        {
            AdjustMinorOwnership(newOwnerId, income, +1);
        }
        if (oldMinor is not null && MinorNationById(oldOwnerId) is { IsDissolved: false } &&
            !Provinces.Any(p => string.Equals(p.ControllerId, oldOwnerId, StringComparison.Ordinal)))
        {
            TryDissolveMinorNation(oldOwnerId, "lost all home provinces");
        }
        // An invasion or land battle over the province is settled by the transfer.
        foreach (var conquest in ConquestEvents.Where(c => c.Active && c.ProvinceId == province.Id))
            conquest.Active = false;
        foreach (var battle in ProvinceBattles.Where(b => b.Active && b.ProvinceId == province.Id))
            battle.Active = false;
        Report("Provinces", $"{OwnerDisplayName(newOwnerId)} took {province.Id} from {OwnerDisplayName(oldOwnerId)} ({reason}).");
        return true;
    }

    private void AdjustMinorOwnership(string minorId, double incomeDelta, int provinceDelta)
    {
        int index = MinorNations.FindIndex(m => string.Equals(m.Id, minorId, StringComparison.Ordinal));
        if (index < 0) return;
        var minor = MinorNations[index];
        double oldIncome = minor.ProvinceIncome;
        double newIncome = Math.Max(0, oldIncome + incomeDelta);
        int newCount = Math.Max(0, minor.ProvinceCount + provinceDelta);
        MinorNations[index] = minor with { ProvinceIncome = newIncome, ProvinceCount = newCount };
        if (Math.Abs(newIncome - oldIncome) <= 1e-9) return;
        for (int i = 0; i < MinorAlliances.Count; i++)
        {
            var alliance = MinorAlliances[i];
            if (!string.Equals(alliance.Minor, minorId, StringComparison.Ordinal)) continue;
            double ratio = oldIncome > 1e-9 ? newIncome / oldIncome : 0;
            double newShare = Math.Max(0, alliance.BudgetShare * ratio);
            double diff = newShare - alliance.BudgetShare;
            if (Nation(alliance.Major) is { } major)
                major.StateBudget = Math.Max(0, major.StateBudget + diff);
            MinorAlliances[i] = alliance with { BudgetShare = newShare };
        }
    }

    private float DeployableTonnage(NationState nation) =>
        nation.Fleet.Where(IsDeployable).Sum(s => (double)s.Spec.Tonnage) > 0f
            ? (float)nation.Fleet.Where(IsDeployable).Sum(s => (double)s.Spec.Tonnage) : 0f;

    /// <summary>The tonnage a nation has at sea for invasion: its whole fleet when no theatre exists, otherwise only when at sea.</summary>
    private float InvasionTonnage(NationState nation)
    {
        float alliedMinor = MinorAlliedInvasionTonnage(nation.Id);
        if (FleetTheatre is { } theatre && theatre.StationFor(nation.Id) is { Position: FleetPosition.HomePort } or { Position: FleetPosition.InTransit })
            return alliedMinor;
        return DeployableTonnage(nation) + alliedMinor;
    }

    /// <summary>Starts a naval invasion of an enemy coastal province.</summary>
    public bool TryStartNavalInvasion(NationState attacker, NationState defender, string provinceId, out string? problem) =>
        StartNavalInvasion(attacker, defender, provinceId, duringTurn: false, out problem);

    private bool StartNavalInvasion(NationState attacker, NationState defender, string provinceId, bool duringTurn, out string? problem)
    {
        problem = null;
        if (!duringTurn && (!IsAtTurnBoundary || HasPendingFleetBattle || PendingWartimeEncounter is not null))
        {
            problem = "Finish the turn first.";
            return false;
        }
        var province = Provinces.FirstOrDefault(p => p.Id == provinceId);
        if (province is null || province.ControllerId != defender.Id) { problem = "Choose an enemy province."; return false; }
        var relation = FindRelation(attacker.Id, defender.Id);
        if (relation is not { AtWar: true }) { problem = "You are not at war with that nation."; return false; }
        if (HasProvincePortData && !province.HasPort) { problem = "That province has no port for a landing."; return false; }
        if (ConquestEvents.Any(c => c.Active && c.ProvinceId == province.Id) || ProvinceBattles.Any(b => b.Active && b.ProvinceId == province.Id))
        {
            problem = "An operation is already under way there.";
            return false;
        }
        float required = Math.Max(5_000f, province.Development * Params.GetFloat("invasion_tonnage_per_development", 5_000f));
        if (DeployableTonnage(attacker) < Math.Min(required, 20_000f))
        {
            problem = $"The fleet is too small to land ({DeployableTonnage(attacker):N0} t; {required:N0} t needed in the province).";
            return false;
        }
        int duration = Math.Clamp((int)MathF.Ceiling(required / 20_000f), 3, 12);
        var conquest = new ConquestEvent
        {
            AttackerId = attacker.Id, DefenderId = defender.Id, ProvinceId = province.Id,
            RequiredTonnage = required, CurrentTonnage = InvasionTonnage(attacker),
            DurationCurrent = 0, DurationTotal = duration, StartedTurn = CurrentTurn, Active = true,
        };
        ConquestEvents.Add(conquest);
        Report("Provinces", $"{attacker.DisplayName} began a naval invasion of {province.Id} (needs {required:N0} t for {duration} months).");
        return true;
    }

    private float LandArmy(NationState nation)
    {
        double budget = Math.Max(1d, nation.StateBudget);
        return (float)Math.Clamp(budget / 1e9, 1d, 1000d);
    }

    /// <summary>Starts a land offensive against an enemy province held in an ongoing war.</summary>
    public bool TryStartProvinceBattle(NationState attacker, NationState defender, string provinceId, out string? problem)
    {
        problem = null;
        if (!IsAtTurnBoundary || HasPendingFleetBattle || PendingWartimeEncounter is not null)
        {
            problem = "Finish the turn first.";
            return false;
        }
        var province = Provinces.FirstOrDefault(p => p.Id == provinceId);
        if (province is null || province.ControllerId != defender.Id) { problem = "Choose an enemy province."; return false; }
        var relation = FindRelation(attacker.Id, defender.Id);
        if (relation is not { AtWar: true }) { problem = "You are not at war with that nation."; return false; }
        if (ConquestEvents.Any(c => c.Active && c.ProvinceId == province.Id) || ProvinceBattles.Any(b => b.Active && b.ProvinceId == province.Id))
        {
            problem = "An operation is already under way there.";
            return false;
        }
        float attackerStrength = LandArmy(attacker);
        float defenderStrength = LandArmy(defender) * (province.PreviousOwner == defender.Id ? 1.15f : 1f);
        var battle = new ProvinceBattle
        {
            ProvinceId = province.Id, AttackerId = attacker.Id, DefenderId = defender.Id,
            StartedTurn = CurrentTurn, AttackerStrength = attackerStrength, DefenderStrength = defenderStrength, Active = true,
        };
        ProvinceBattles.Add(battle);
        Report("Provinces", $"{attacker.DisplayName} launched a land offensive into {province.Id}.");
        return true;
    }

    /// <summary>Advances invasions, land battles and province revolts at the end of the month.</summary>
    private void AdvanceProvinceChanges()
    {
        AdvanceConquestEvents();
        AdvanceProvinceBattles();
        CheckProvinceRevolts();
        if (FleetTheatre is not null) ProcessAiProvinceActions();
    }

    private void AdvanceConquestEvents()
    {
        foreach (var eventItem in ConquestEvents.Where(c => c.Active).ToArray())
        {
            var attacker = Nation(eventItem.AttackerId);
            var defender = Nation(eventItem.DefenderId);
            var province = Provinces.FirstOrDefault(p => p.Id == eventItem.ProvinceId);
            if (attacker is null || defender is null || province is null || province.ControllerId != defender.Id || attacker.IsDisabled)
            {
                eventItem.Active = false;
                continue;
            }
            if (FindRelation(attacker.Id, defender.Id) is not { AtWar: true })
            {
                eventItem.Active = false;
                continue;
            }
            float tonnage = InvasionTonnage(attacker);
            eventItem.CurrentTonnage = tonnage;
            bool defenderAtSea = FleetTheatre is { } theatre && theatre.StationFor(defender.Id) is { Position: FleetPosition.PatrolArea } &&
                HasReadyShips(defender);
            if (tonnage >= eventItem.RequiredTonnage && !defenderAtSea)
            {
                eventItem.DurationCurrent++;
                if (eventItem.DurationCurrent >= eventItem.DurationTotal)
                {
                    TransferProvince(province, attacker, defender, "naval invasion");
                    eventItem.Active = false;
                }
            }
        }
        ConquestEvents.RemoveAll(c => !c.Active && CurrentTurn - c.StartedTurn > 60);
    }

    private void AdvanceProvinceBattles()
    {
        foreach (var battle in ProvinceBattles.Where(b => b.Active).ToArray())
        {
            var attacker = Nation(battle.AttackerId);
            var defender = Nation(battle.DefenderId);
            var province = Provinces.FirstOrDefault(p => p.Id == battle.ProvinceId);
            if (attacker is null || defender is null || province is null || province.ControllerId != defender.Id || attacker.IsDisabled)
            {
                battle.Active = false;
                continue;
            }
            if (FindRelation(attacker.Id, defender.Id) is not { AtWar: true })
            {
                battle.Active = false;
                continue;
            }
            float total = battle.AttackerStrength + battle.DefenderStrength;
            float ratio = total > 0f ? battle.AttackerStrength / total : 0f;
            battle.AttackerAdvance = Math.Min(100f, battle.AttackerAdvance + 8f + 35f * ratio);
            battle.AttackerLosses += (int)MathF.Round(100f * (1f - ratio));
            battle.DefenderLosses += (int)MathF.Round(100f * ratio);
            battle.AttackerStrength *= 0.93f;
            battle.DefenderStrength *= 0.93f;
            if (battle.AttackerAdvance >= 100f)
            {
                TransferProvince(province, attacker, defender, battle.AttackerId == province.Claimant ? "rebellion" : "land offensive");
                battle.Active = false;
            }
            else if (CurrentTurn - battle.StartedTurn >= 12 || battle.AttackerStrength <= 0.05f)
            {
                battle.Active = false;
                Report("Provinces", $"{attacker.DisplayName}'s offensive into {province.Id} failed.");
            }
        }
        ProvinceBattles.RemoveAll(b => !b.Active && CurrentTurn - b.StartedTurn > 60);
    }

    private void CheckProvinceRevolts()
    {
        foreach (var province in Provinces)
        {
            if (province.RevoltCooldown > 0 || province.RevoltChance <= 0f) continue;
            if (ConquestEvents.Any(c => c.Active && c.ProvinceId == province.Id) ||
                ProvinceBattles.Any(b => b.Active && b.ProvinceId == province.Id)) continue;
            var owner = Nation(province.ControllerId);
            if (owner is null || owner.IsDisabled) continue;
            var claimant = Nation(province.Claimant) ?? Nation(province.PreviousOwner);
            if (claimant is null || claimant.Id == owner.Id || claimant.IsDisabled) continue;
            var random = new BattleRandom(AiPersonality.Mix($"revolt/{province.Id}/{CurrentTurn}", RandomSeed));
            float chance = Math.Clamp(province.RevoltChance + owner.Unrest / 1000f, 0f, 0.3f);
            if (random.NextFloat() >= chance) continue;
            var battle = new ProvinceBattle
            {
                ProvinceId = province.Id, AttackerId = claimant.Id, DefenderId = owner.Id, StartedTurn = CurrentTurn,
                AttackerStrength = LandArmy(claimant) * 0.8f, DefenderStrength = LandArmy(owner) * 1.1f, Active = true,
            };
            ProvinceBattles.Add(battle);
            Report("Provinces", $"Rebellion in {province.Id}: {claimant.DisplayName} rises against {owner.DisplayName}.");
        }
    }

    private void ProcessAiProvinceActions()
    {
        foreach (var relation in Relations.ToArray())
        {
            if (!relation.AtWar) continue;
            var first = Nation(relation.NationA);
            var second = Nation(relation.NationB);
            if (first is null || second is null || first.IsDisabled || second.IsDisabled) continue;
            foreach (var (actor, target) in new[] { (first, second), (second, first) })
            {
                if (actor.IsHuman || actor.Personality is null) continue;
                var random = new BattleRandom(AiPersonality.Mix($"ai-province/{relation.NationA}/{relation.NationB}/{actor.Id}/{CurrentTurn}", RandomSeed));
                if (random.NextFloat() >= Math.Clamp(0.015f * actor.Personality.NavalInvasion, 0f, 0.1f)) continue;
                var targets = Provinces.Where(p => p.ControllerId == target.Id && (!HasProvincePortData || p.HasPort) &&
                    !ConquestEvents.Any(c => c.Active && c.ProvinceId == p.Id) && !ProvinceBattles.Any(b => b.Active && b.ProvinceId == p.Id)).ToList();
                if (targets.Count == 0) continue;
                var province = targets[random.Index(targets.Count)];
                StartNavalInvasion(actor, target, province.Id, duringTurn: true, out _);
            }
        }
    }
}
