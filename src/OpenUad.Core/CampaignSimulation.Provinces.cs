using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    /// <summary>Whether any province carries port data; when none does (synthetic fixtures), every province may be invaded.</summary>
    private bool HasProvincePortData => Provinces.Any(p => p.HasPort);

    private bool OwnerExists(string id) =>
        Nation(id) is not null || MinorNationById(id) is { IsDissolved: false };

    private bool OwnerAvailable(string id) =>
        Nation(id) is { IsDisabled: false } || MinorNationById(id) is { IsDissolved: false };

    private bool OwnersAtWar(string firstId, string secondId)
    {
        if (string.Equals(firstId, secondId, StringComparison.Ordinal)) return false;
        if (FindRelation(firstId, secondId) is { AtWar: true }) return true;
        bool firstIsNation = Nation(firstId) is not null;
        bool secondIsNation = Nation(secondId) is not null;
        bool firstIsMinor = MinorNationById(firstId) is not null;
        bool secondIsMinor = MinorNationById(secondId) is not null;
        if (firstIsNation && secondIsMinor) return IsMinorHostileTo(secondId, firstId);
        if (secondIsNation && firstIsMinor) return IsMinorHostileTo(firstId, secondId);
        if (firstIsMinor && secondIsMinor)
            return IsMinorHostileTo(firstId, secondId) || IsMinorHostileTo(secondId, firstId);
        return false;
    }

    private float OwnerArmy(string id)
    {
        if (Nation(id) is { } nation) return LandArmy(nation);
        if (MinorNationById(id) is { } minor)
        {
            float budgetArmy = (float)Math.Clamp(Math.Max(1d, minor.ProvinceIncome) / 1e9, 1d, 1000d);
            return Math.Clamp(budgetArmy + minor.Ships * 0.5f, 1f, 1000f);
        }
        return 1f;
    }

    private float OwnerInvasionTonnage(string id)
    {
        if (Nation(id) is { } nation) return InvasionTonnage(nation);
        return MinorNationById(id) is { IsDissolved: false } minor ? minor.Ships * 1500f : 0f;
    }

    private bool OwnerDefenderAtSea(string id)
    {
        if (Nation(id) is { } nation)
            return FleetTheatre is { } theatre && theatre.StationFor(nation.Id) is { Position: FleetPosition.PatrolArea } &&
                HasReadyShips(nation);
        if (MinorNationById(id) is { IsDissolved: false, Ships: > 0 })
        {
            var force = TaskForces.FirstOrDefault(t => t.NationId == id);
            return force is not null && IsTaskForceAtSea(force) &&
                FleetTheatre?.Map.FindPlace(force.LocationId)?.Kind == CampaignPlaceKind.SeaArea;
        }
        return false;
    }

    private float OwnerUnrest(string id) => Nation(id)?.Unrest ?? MinorNationById(id)?.Unrest ?? 0f;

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
        StartNavalInvasion(attacker.Id, defender.Id, provinceId, duringTurn: false, out problem);

    /// <summary>Starts a naval invasion against any active owner (major or simulated medium/minor nation).</summary>
    public bool TryStartNavalInvasion(NationState attacker, string defenderId, string provinceId, out string? problem) =>
        StartNavalInvasion(attacker.Id, defenderId, provinceId, duringTurn: false, out problem);

    /// <summary>Starts a naval invasion by any active owner id (major or simulated medium/minor nation).</summary>
    public bool TryStartNavalInvasion(string attackerId, string defenderId, string provinceId, out string? problem) =>
        StartNavalInvasion(attackerId, defenderId, provinceId, duringTurn: false, out problem);

    private bool StartNavalInvasion(string attackerId, string defenderId, string provinceId, bool duringTurn, out string? problem)
    {
        problem = null;
        if (!duringTurn && (!IsAtTurnBoundary || HasPendingFleetBattle || PendingWartimeEncounter is not null))
        {
            problem = "Finish the turn first.";
            return false;
        }
        if (!OwnerAvailable(attackerId) || !OwnerExists(defenderId))
        {
            problem = "Choose two active nations.";
            return false;
        }
        var province = Provinces.FirstOrDefault(p => p.Id == provinceId);
        if (province is null || province.ControllerId != defenderId) { problem = "Choose an enemy province."; return false; }
        if (!OwnersAtWar(attackerId, defenderId)) { problem = "You are not at war with that nation."; return false; }
        if (HasProvincePortData && !province.HasPort) { problem = "That province has no port for a landing."; return false; }
        if (ConquestEvents.Any(c => c.Active && c.ProvinceId == province.Id) || ProvinceBattles.Any(b => b.Active && b.ProvinceId == province.Id))
        {
            problem = "An operation is already under way there.";
            return false;
        }
        float required = Math.Max(5_000f, province.Development * Params.GetFloat("invasion_tonnage_per_development", 5_000f));
        float attackerTonnage = Nation(attackerId) is { } attacker
            ? DeployableTonnage(attacker) : OwnerInvasionTonnage(attackerId);
        if (attackerTonnage < Math.Min(required, 20_000f))
        {
            problem = $"The fleet is too small to land ({attackerTonnage:N0} t; {required:N0} t needed in the province).";
            return false;
        }
        int duration = Math.Clamp((int)MathF.Ceiling(required / 20_000f), 3, 12);
        var conquest = new ConquestEvent
        {
            AttackerId = attackerId, DefenderId = defenderId, ProvinceId = province.Id,
            RequiredTonnage = required, CurrentTonnage = OwnerInvasionTonnage(attackerId),
            DurationCurrent = 0, DurationTotal = duration, StartedTurn = CurrentTurn, Active = true,
        };
        ConquestEvents.Add(conquest);
        Report("Provinces", $"{OwnerDisplayName(attackerId)} began a naval invasion of {province.Id} (needs {required:N0} t for {duration} months).");
        return true;
    }

    private float LandArmy(NationState nation)
    {
        double budget = Math.Max(1d, nation.StateBudget);
        return (float)Math.Clamp(budget / 1e9, 1d, 1000d);
    }

    /// <summary>Starts a land offensive against an enemy province held in an ongoing war.</summary>
    public bool TryStartProvinceBattle(NationState attacker, NationState defender, string provinceId, out string? problem) =>
        StartProvinceBattle(attacker.Id, defender.Id, provinceId, out problem);

    /// <summary>Starts a land offensive against any active owner (major or simulated medium/minor nation).</summary>
    public bool TryStartProvinceBattle(NationState attacker, string defenderId, string provinceId, out string? problem) =>
        StartProvinceBattle(attacker.Id, defenderId, provinceId, out problem);

    /// <summary>Starts a land offensive by any active owner id (major or simulated medium/minor nation).</summary>
    public bool TryStartProvinceBattle(string attackerId, string defenderId, string provinceId, out string? problem) =>
        StartProvinceBattle(attackerId, defenderId, provinceId, out problem);

    private bool StartProvinceBattle(string attackerId, string defenderId, string provinceId, out string? problem)
    {
        problem = null;
        if (!IsAtTurnBoundary || HasPendingFleetBattle || PendingWartimeEncounter is not null)
        {
            problem = "Finish the turn first.";
            return false;
        }
        if (!OwnerAvailable(attackerId) || !OwnerExists(defenderId))
        {
            problem = "Choose two active nations.";
            return false;
        }
        var province = Provinces.FirstOrDefault(p => p.Id == provinceId);
        if (province is null || province.ControllerId != defenderId) { problem = "Choose an enemy province."; return false; }
        if (!OwnersAtWar(attackerId, defenderId)) { problem = "You are not at war with that nation."; return false; }
        if (ConquestEvents.Any(c => c.Active && c.ProvinceId == province.Id) || ProvinceBattles.Any(b => b.Active && b.ProvinceId == province.Id))
        {
            problem = "An operation is already under way there.";
            return false;
        }
        float attackerStrength = OwnerArmy(attackerId);
        float defenderStrength = OwnerArmy(defenderId) * (province.PreviousOwner == defenderId ? 1.15f : 1f);
        float initialEntrenchment = Math.Clamp(province.Development * 0.03f, 0.1f, 0.4f);
        var battle = new ProvinceBattle
        {
            ProvinceId = province.Id, AttackerId = attackerId, DefenderId = defenderId,
            StartedTurn = CurrentTurn, AttackerStrength = attackerStrength, DefenderStrength = defenderStrength,
            Active = true, AttackerSupply = 1f, DefenderEntrenchment = initialEntrenchment,
            LastReport = $"Offensive opened with entrenchment {initialEntrenchment:P0}.",
        };
        ProvinceBattles.Add(battle);
        Report("Provinces", $"{OwnerDisplayName(attackerId)} launched a land offensive into {province.Id}.");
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
            var province = Provinces.FirstOrDefault(p => p.Id == eventItem.ProvinceId);
            if (province is null || province.ControllerId != eventItem.DefenderId ||
                !OwnerAvailable(eventItem.AttackerId) || !OwnerExists(eventItem.DefenderId) ||
                !OwnersAtWar(eventItem.AttackerId, eventItem.DefenderId))
            {
                eventItem.Active = false;
                continue;
            }
            float tonnage = OwnerInvasionTonnage(eventItem.AttackerId);
            eventItem.CurrentTonnage = tonnage;
            bool defenderAtSea = OwnerDefenderAtSea(eventItem.DefenderId);
            if (tonnage >= eventItem.RequiredTonnage && !defenderAtSea)
            {
                eventItem.DurationCurrent++;
                if (eventItem.DurationCurrent >= eventItem.DurationTotal)
                {
                    TransferProvinceToOwner(province, eventItem.AttackerId, eventItem.DefenderId, "naval invasion");
                    eventItem.Active = false;
                }
            }
        }
        ConquestEvents.RemoveAll(c => !c.Active && CurrentTurn - c.StartedTurn > 60);
    }

    /// <summary>Terrain and population defense multiplier for a province.</summary>
    private float ProvinceDefenseFactor(ProvinceState province)
    {
        float devFactor = Math.Clamp(Params.GetFloat("land_battle_defense_development_factor", 0.03f), 0f, 0.5f);
        float popFactor = Math.Clamp(Params.GetFloat("land_battle_defense_population_factor", 0.1f), 0f, 0.5f);
        float development = Math.Clamp(devFactor * Math.Max(0f, province.Development - 1f), 0f, 0.35f);
        float population = Math.Clamp(popFactor * (float)Math.Clamp(province.Population / 10_000_000d, 0d, 1d), 0f, 0.1f);
        return 1f + development + population;
    }

    private void AdvanceProvinceBattles()
    {
        foreach (var battle in ProvinceBattles.Where(b => b.Active).ToArray())
        {
            var province = Provinces.FirstOrDefault(p => p.Id == battle.ProvinceId);
            if (province is null || province.ControllerId != battle.DefenderId ||
                !OwnerAvailable(battle.AttackerId) || !OwnerExists(battle.DefenderId) ||
                !OwnersAtWar(battle.AttackerId, battle.DefenderId))
            {
                battle.Active = false;
                continue;
            }
            if (battle.AttackerSupply <= 0f) battle.AttackerSupply = 0.25f;
            float supply = Math.Clamp(battle.AttackerSupply, 0.25f, 1f);
            float entrenchment = Math.Clamp(battle.DefenderEntrenchment, 0f, 1f);
            float defenseFactor = ProvinceDefenseFactor(province) * (1f + 0.25f * entrenchment);
            float attackerPower = battle.AttackerStrength * (0.6f + 0.4f * supply);
            float defenderPower = battle.DefenderStrength * defenseFactor;
            float total = attackerPower + defenderPower;
            float ratio = total > 0f ? attackerPower / total : 0f;
            float baseAdvance = MathF.Max(0f, Params.GetFloat("land_battle_base_advance", 2f));
            float ratioAdvance = MathF.Max(0f, Params.GetFloat("land_battle_ratio_advance", 48f));
            float variance = Math.Clamp(Params.GetFloat("land_battle_roll_variance", 0.15f), 0f, 0.5f);
            var random = new BattleRandom(AiPersonality.Mix(
                $"land-battle/{province.Id}/{battle.StartedTurn}/{CurrentTurn}", RandomSeed));
            float roll = 1f + (random.NextFloat() * 2f - 1f) * variance;
            float gain = (baseAdvance + ratioAdvance * ratio) * (0.75f + 0.25f * supply) * roll;
            battle.AttackerAdvance = Math.Min(100f, battle.AttackerAdvance + MathF.Max(0f, gain));
            float lossBase = MathF.Max(0f, Params.GetFloat("land_battle_monthly_losses", 100f));
            float efficiency = 0.75f + 0.25f * supply;
            battle.AttackerLosses += (int)MathF.Round(lossBase * (1f - ratio) * (2f - efficiency));
            battle.DefenderLosses += (int)MathF.Round(lossBase * ratio * efficiency);
            float attrition = Math.Clamp(Params.GetFloat("land_battle_monthly_attrition", 0.93f), 0.5f, 1f);
            battle.AttackerStrength *= attrition;
            battle.DefenderStrength *= attrition;
            float supplyDecay = Math.Clamp(Params.GetFloat("land_battle_supply_decay", 0.06f), 0f, 0.25f);
            battle.AttackerSupply = Math.Max(0.25f, supply - supplyDecay);
            float stallThreshold = MathF.Max(0f, Params.GetFloat("land_battle_stall_threshold", 20f));
            float entrenchGain = Math.Clamp(Params.GetFloat("land_battle_entrenchment_gain", 0.12f), 0f, 0.5f);
            float entrenchmentDelta = gain < stallThreshold ? entrenchGain : entrenchGain * 0.25f;
            battle.DefenderEntrenchment = Math.Clamp(entrenchment + entrenchmentDelta, 0f, 1f);
            string monthSummary = $"month {Math.Max(1, CurrentTurn - battle.StartedTurn)}: advance {battle.AttackerAdvance:F0}%, " +
                $"losses {battle.AttackerLosses}/{battle.DefenderLosses}, supply {battle.AttackerSupply:P0}, " +
                $"entrenchment {battle.DefenderEntrenchment:P0}";
            battle.LastReport = monthSummary;
            int maxMonths = Math.Max(1, Params.GetInt("land_battle_max_months", 12));
            if (battle.AttackerAdvance >= 100f)
            {
                battle.Active = false;
                battle.LastReport = $"{province.Id} captured after {Math.Max(1, CurrentTurn - battle.StartedTurn)} month(s): " +
                    $"losses {battle.AttackerLosses}/{battle.DefenderLosses}.";
                Report("Provinces", $"{OwnerDisplayName(battle.AttackerId)} captured {province.Id} " +
                    $"after {Math.Max(1, CurrentTurn - battle.StartedTurn)} month(s) (losses {battle.AttackerLosses}/{battle.DefenderLosses}).");
                TransferProvinceToOwner(province, battle.AttackerId, battle.DefenderId,
                    battle.IsRebellion || battle.AttackerId == province.Claimant ? "rebellion" : "land offensive");
            }
            else if (CurrentTurn - battle.StartedTurn >= maxMonths || battle.AttackerStrength <= 0.05f)
            {
                battle.Active = false;
                battle.LastReport = $"{province.Id} offensive failed after {Math.Max(1, CurrentTurn - battle.StartedTurn)} month(s): " +
                    $"advance {battle.AttackerAdvance:F0}%, losses {battle.AttackerLosses}/{battle.DefenderLosses}.";
                Report("Provinces", $"{OwnerDisplayName(battle.AttackerId)}'s offensive into {province.Id} failed " +
                    $"after {Math.Max(1, CurrentTurn - battle.StartedTurn)} month(s) (advance {battle.AttackerAdvance:F0}%).");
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
            string ownerId = province.ControllerId;
            if (!OwnerAvailable(ownerId)) continue;
            string? claimantId = province.Claimant ?? province.PreviousOwner;
            if (claimantId is null || claimantId == ownerId || !OwnerAvailable(claimantId)) continue;
            var random = new BattleRandom(AiPersonality.Mix($"revolt/{province.Id}/{CurrentTurn}", RandomSeed));
            float chance = Math.Clamp(province.RevoltChance + OwnerUnrest(ownerId) / 1000f, 0f, 0.3f);
            if (random.NextFloat() >= chance) continue;
            var battle = new ProvinceBattle
            {
                ProvinceId = province.Id, AttackerId = claimantId, DefenderId = ownerId, StartedTurn = CurrentTurn,
                AttackerStrength = OwnerArmy(claimantId) * 0.8f, DefenderStrength = OwnerArmy(ownerId) * 1.1f, Active = true,
                IsRebellion = true, AttackerSupply = 1f,
                DefenderEntrenchment = Math.Clamp(province.Development * 0.02f, 0.05f, 0.3f),
                LastReport = $"Rebellion opened with entrenchment {Math.Clamp(province.Development * 0.02f, 0.05f, 0.3f):P0}.",
            };
            ProvinceBattles.Add(battle);
            Report("Provinces", $"Rebellion in {province.Id}: {OwnerDisplayName(claimantId)} rises against {OwnerDisplayName(ownerId)}.");
        }
    }

    private void ProcessAiProvinceActions()
    {
        var actors = Nations.Where(n => n.IsMajorPower && !n.IsHuman && !n.IsDisabled && n.Personality is not null).ToArray();
        foreach (var actor in actors)
        {
            var opponents = new List<string>();
            foreach (var relation in Relations.ToArray())
            {
                if (!relation.AtWar) continue;
                var first = Nation(relation.NationA);
                var second = Nation(relation.NationB);
                if (first is null || second is null || first.IsDisabled || second.IsDisabled) continue;
                if (first.Id == actor.Id) opponents.Add(second.Id);
                else if (second.Id == actor.Id) opponents.Add(first.Id);
            }
            foreach (var minor in MinorNations.Where(m => !m.IsDissolved && OwnersAtWar(actor.Id, m.Id)).ToArray())
                opponents.Add(minor.Id);
            foreach (string opponentId in opponents.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal))
            {
                if (!OwnersAtWar(actor.Id, opponentId)) continue;
                var random = new BattleRandom(AiPersonality.Mix(
                    $"ai-province/{actor.Id}/{opponentId}/{actor.Id}/{CurrentTurn}", RandomSeed));
                if (random.NextFloat() >= Math.Clamp(0.015f * actor.Personality!.NavalInvasion, 0f, 0.1f)) continue;
                var targets = Provinces.Where(p => p.ControllerId == opponentId && (!HasProvincePortData || p.HasPort) &&
                    !ConquestEvents.Any(c => c.Active && c.ProvinceId == p.Id) &&
                    !ProvinceBattles.Any(b => b.Active && b.ProvinceId == p.Id)).ToList();
                if (targets.Count == 0) continue;
                var province = targets[random.Index(targets.Count)];
                StartNavalInvasion(actor.Id, opponentId, province.Id, duringTurn: true, out _);
            }
        }
        foreach (var minor in MinorNations.Where(m => !m.IsDissolved && m.WarTargetId is { Length: > 0 }).ToArray())
        {
            string? targetId = minor.WarTargetId;
            if (targetId is null || !OwnerAvailable(targetId) || !OwnersAtWar(minor.Id, targetId)) continue;
            var random = new BattleRandom(AiPersonality.Mix(
                $"ai-minor-province/{minor.Id}/{targetId}/{CurrentTurn}", RandomSeed));
            float chance = Math.Clamp(Params.GetFloat("minor_invasion_chance", 0.04f) * (1f + minor.Ships * 0.05f), 0f, 0.25f);
            if (random.NextFloat() >= chance) continue;
            var targets = Provinces.Where(p => p.ControllerId == targetId && (!HasProvincePortData || p.HasPort) &&
                !ConquestEvents.Any(c => c.Active && c.ProvinceId == p.Id) &&
                !ProvinceBattles.Any(b => b.Active && b.ProvinceId == p.Id)).ToList();
            if (targets.Count == 0) continue;
            var province = targets[random.Index(targets.Count)];
            StartNavalInvasion(minor.Id, targetId, province.Id, duringTurn: true, out _);
        }
    }
}
