using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    /// <summary>True when a simulated medium/minor nation is independently at war with the given owner id.</summary>
    public bool IsMinorAtWarWith(string minorId, string otherId)
    {
        var minor = MinorNationById(minorId);
        return minor is { IsDissolved: false } && string.Equals(minor.WarTargetId, otherId, StringComparison.Ordinal);
    }

    /// <summary>
    /// True when a minor is hostile to an owner: independently at war, or allied to a major at war with that owner.
    /// </summary>
    public bool IsMinorHostileTo(string minorId, string otherId)
    {
        if (IsMinorAtWarWith(minorId, otherId)) return true;
        var alliance = MinorAlliances.FirstOrDefault(a => string.Equals(a.Minor, minorId, StringComparison.Ordinal));
        return alliance is not null && !string.Equals(alliance.Major, otherId, StringComparison.Ordinal) &&
            FindRelation(alliance.Major, otherId) is { AtWar: true };
    }

    /// <summary>
    /// Advances each medium/minor nation's own diplomacy: choosing a rival, drifting tension and declaring war when it
    /// boils over, then making peace after a minimum war length. Deterministic and saved on the minor record.
    /// </summary>
    private void AdvanceMinorDiplomacy()
    {
        if (MinorNations.Count == 0) return;
        float eventChance = Math.Clamp(Params.GetFloat("minor_diplomacy_event_chance", 0.15f), 0f, 1f);
        float tensionGain = Math.Max(1f, Params.GetFloat("minor_tension_gain", 12f));
        float threshold = Math.Max(1f, Params.GetFloat("minor_war_tension_threshold", 100f));
        float peaceChance = Math.Clamp(Params.GetFloat("minor_peace_chance", 0.15f), 0f, 1f);
        int minMonths = Math.Max(1, Params.GetInt("minor_war_min_months", 12));
        for (int i = 0; i < MinorNations.Count; i++)
        {
            var minor = MinorNations[i];
            if (minor.IsDissolved) continue;
            var random = new BattleRandom(AiPersonality.Mix($"minor-diplo/{minor.Id}/{CurrentTurn}", RandomSeed));
            string? targetId = minor.WarTargetId;
            if (!string.IsNullOrEmpty(targetId))
            {
                bool targetAlive = Nation(targetId) is { IsDisabled: false } ||
                    MinorNationById(targetId) is { IsDissolved: false };
                if (!targetAlive)
                {
                    var former = targetId;
                    minor = minor with { WarTargetId = null, WarStartTurn = 0, Tension = 0f };
                    Report("Diplomacy", $"{minor.DisplayName}'s war with {OwnerDisplayName(former)} ended.");
                }
                else if (CurrentTurn - minor.WarStartTurn >= minMonths && random.NextFloat() < peaceChance)
                {
                    minor = minor with { WarTargetId = null, WarStartTurn = 0, Tension = -20f };
                    Report("Diplomacy", $"{minor.DisplayName} made peace with {OwnerDisplayName(targetId)}.");
                }
                if (minor.WarTargetId is not null)
                {
                    MinorNations[i] = minor;
                    continue;
                }
            }

            bool AlliedPatron(string id) =>
                MinorAlliances.Any(a => string.Equals(a.Minor, minor.Id, StringComparison.Ordinal) &&
                    string.Equals(a.Major, id, StringComparison.Ordinal));
            string? rival = minor.RivalId;
            bool rivalValid = !string.IsNullOrEmpty(rival) && !string.Equals(rival, minor.Id, StringComparison.Ordinal) &&
                (Nation(rival) is { IsDisabled: false } || MinorNationById(rival) is { IsDissolved: false }) &&
                !AlliedPatron(rival!);
            if (!rivalValid)
            {
                var candidates = MinorNations.Where(m => !m.IsDissolved && !string.Equals(m.Id, minor.Id, StringComparison.Ordinal) &&
                        !AlliedPatron(m.Id))
                    .Select(m => m.Id)
                    .Concat(Nations.Where(n => !n.IsDisabled && !AlliedPatron(n.Id)).Select(n => n.Id))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .ToList();
                if (candidates.Count == 0)
                {
                    MinorNations[i] = minor with { RivalId = null, Tension = 0f };
                    continue;
                }
                rival = candidates[random.Index(candidates.Count)];
                minor = minor with { RivalId = rival, Tension = random.Range(0f, MathF.Min(20f, threshold * 0.2f)) };
            }
            if (eventChance > 0f && random.NextFloat() < eventChance)
            {
                float gain = tensionGain * (1f + Math.Clamp(minor.Unrest / 200f, 0f, 0.5f));
                float tension = Math.Clamp(minor.Tension + gain, -100f, 100f);
                minor = minor with { Tension = tension };
                if (tension >= threshold)
                {
                    minor = minor with { WarTargetId = rival, WarStartTurn = Math.Max(0, CurrentTurn), Tension = 100f };
                    Report("Diplomacy", $"{minor.DisplayName} declared war on {OwnerDisplayName(rival)}.");
                }
            }
            MinorNations[i] = minor;
        }
    }

    /// <summary>
    /// Resolves abstract surface skirmishes when a minor at war shares a sea area with an enemy task force. Real
    /// tactical battles remain the major powers' encounters; minors lose ships and damage enemy ships here.
    /// </summary>
    private void ResolveMinorTaskForceBattles()
    {
        if (MinorNations.Count == 0 || FleetTheatre is not { } theatre) return;
        var processed = new HashSet<string>(StringComparer.Ordinal);
        bool anyCasualty = false;
        foreach (var snapshot in MinorNations.Where(m => !m.IsDissolved && m.WarTargetId is { Length: > 0 } && m.Ships > 0).ToArray())
        {
            var minor = MinorNationById(snapshot.Id);
            if (minor is null || minor.IsDissolved || minor.WarTargetId is not { Length: > 0 } targetId) continue;
            var force = TaskForces.FirstOrDefault(t => t.NationId == minor.Id);
            if (force is null || !IsTaskForceAtSea(force)) continue;
            string location = force.LocationId;
            if (theatre.Map.FindPlace(location)?.Kind != CampaignPlaceKind.SeaArea) continue;
            if (Nation(targetId) is { IsDisabled: false } targetNation)
            {
                var targetForces = TaskForcesOf(targetId).Where(t => IsTaskForceAtSea(t) && t.LocationId == location).ToArray();
                if (targetForces.Length == 0) continue;
                float enemyPower = targetForces.Sum(TaskForcePower);
                if (enemyPower <= 0f) enemyPower = targetNation.Fleet.Where(IsDeployable).Sum(ShipPower);
                if (enemyPower <= 0f) continue;
                var random = new BattleRandom(AiPersonality.Mix(
                    $"minor-battle/{minor.Id}/{targetId}/{CurrentTurn}/{location}", RandomSeed));
                float ratio = minor.FleetPower / (minor.FleetPower + enemyPower);
                int losses = Math.Min(minor.Ships, (int)((1f - ratio) * 2.5f + random.NextFloat()));
                if (ratio < 0.5f && losses == 0) losses = 1;
                float damageChance = Math.Clamp(ratio * 0.25f, 0.02f, 0.30f);
                var targetNames = targetForces.SelectMany(t => t.ShipNames).ToHashSet(StringComparer.Ordinal);
                string? damagedShip = null;
                for (int i = 0; i < targetNation.Fleet.Count; i++)
                {
                    var ship = targetNation.Fleet[i];
                    if (!targetNames.Contains(ship.Name) || !IsDeployable(ship)) continue;
                    if (random.NextFloat() >= Math.Clamp(0.5f + ratio, 0.5f, 1f)) continue;
                    targetNation.Fleet[i] = ship with { Condition = Math.Clamp(ship.Condition - damageChance, 0.05f, 1f) };
                    damagedShip = ship.Name;
                    break;
                }
                ApplyMinorBattleResult(minor.Id, losses);
                anyCasualty = true;
                string resultText = losses > 0 ? $"{losses} ship(s) lost" : "no ships lost";
                if (damagedShip is not null) resultText += $", {damagedShip} damaged";
                Report("Battle", $"{minor.DisplayName} squadron fought {targetNation.DisplayName} at {location}: {resultText}.");
            }
            else if (MinorNationById(targetId) is { IsDissolved: false } targetMinor)
            {
                string key = string.CompareOrdinal(minor.Id, targetId) < 0 ? $"{minor.Id}|{targetId}" : $"{targetId}|{minor.Id}";
                if (!processed.Add(key)) continue;
                var targetForce = TaskForces.FirstOrDefault(t => t.NationId == targetId && IsTaskForceAtSea(t) && t.LocationId == location);
                if (targetForce is null) continue;
                var currentTarget = MinorNationById(targetId);
                if (currentTarget is null || currentTarget.IsDissolved || currentTarget.Ships <= 0) continue;
                var random = new BattleRandom(AiPersonality.Mix(
                    $"minor-battle/{minor.Id}/{targetId}/{CurrentTurn}/{location}", RandomSeed));
                float aPower = minor.FleetPower, bPower = currentTarget.FleetPower;
                float total = aPower + bPower;
                float aRatio = total > 0f ? aPower / total : 0.5f;
                int aLosses = Math.Min(minor.Ships, (int)((1f - aRatio) * 2.5f + random.NextFloat()));
                int bLosses = Math.Min(currentTarget.Ships, (int)(aRatio * 2.5f + random.NextFloat()));
                ApplyMinorBattleResult(minor.Id, aLosses);
                ApplyMinorBattleResult(targetId, bLosses);
                anyCasualty = true;
                Report("Battle", $"{minor.DisplayName} and {currentTarget.DisplayName} squadrons fought at {location}: " +
                    $"{aLosses} and {bLosses} ship(s) lost.");
            }
        }
        if (anyCasualty) EnsureMinorTaskForces();
    }

    private void ApplyMinorBattleResult(string minorId, int losses)
    {
        int index = MinorNations.FindIndex(m => string.Equals(m.Id, minorId, StringComparison.Ordinal));
        if (index < 0) return;
        var minor = MinorNations[index];
        int ships = Math.Max(0, minor.Ships - Math.Max(0, losses));
        float power = ships * (400f + minor.ResearchLevel * 75f);
        MinorNations[index] = minor with
        {
            Ships = ships,
            FleetPower = power,
            ShipsLost = minor.ShipsLost + Math.Max(0, losses),
            BattlesFought = minor.BattlesFought + 1,
        };
    }

    /// <summary>Proposes a major-minor sphere alliance to a simulated minor nation; the roll is deterministic per turn.</summary>
    public bool TryProposeMinorAlliance(NationState major, string minorId, out string? problem)
    {
        problem = null;
        if (!IsAtTurnBoundary || !Nations.Contains(major) || major.IsDisabled)
        {
            problem = "Wait for the turn boundary.";
            return false;
        }
        var minor = MinorNationById(minorId);
        if (minor is null || minor.IsDissolved)
        {
            problem = "That minor nation is no longer active.";
            return false;
        }
        if (minor.ProvinceCount <= 0)
        {
            problem = "That minor nation has no home provinces.";
            return false;
        }
        if (MinorAlliances.Any(a => string.Equals(a.Minor, minorId, StringComparison.Ordinal)))
        {
            problem = "An alliance with that minor nation is already in force.";
            return false;
        }
        if (IsMinorHostileTo(minorId, major.Id) || IsMinorAtWarWith(minorId, major.Id))
        {
            problem = "Make peace before proposing an alliance.";
            return false;
        }
        float chance = Params.GetFloat("minor_alliance_proposal_chance", 0.5f) +
            (major.LikedNations.Contains(minorId, StringComparer.Ordinal) ? 0.25f : 0f);
        var random = new BattleRandom(AiPersonality.Mix(
            $"minor-alliance-proposal/{major.Id}/{minorId}/{CurrentTurn}", RandomSeed));
        if (random.NextFloat() > Math.Clamp(chance, 0f, 1f))
        {
            problem = $"{minor.DisplayName} declined an alliance for now.";
            return false;
        }
        double share = Params.GetFloat("medium_nation_province_income_percent", 0.1f) * minor.ProvinceIncome;
        MinorAlliances.Add(new MinorAllianceState(major.Id, minor.Id, Math.Max(0, CurrentTurn), share));
        major.StateBudget += share;
        Report("Diplomacy", $"{minor.DisplayName} joined {major.DisplayName}'s sphere of influence.");
        return true;
    }

    /// <summary>Ends a major-minor sphere alliance and removes its budget share.</summary>
    public bool TryCancelMinorAlliance(NationState major, string minorId, out string? problem)
    {
        problem = null;
        if (!IsAtTurnBoundary || !Nations.Contains(major) || major.IsDisabled)
        {
            problem = "Wait for the turn boundary.";
            return false;
        }
        int index = MinorAlliances.FindIndex(a => string.Equals(a.Minor, minorId, StringComparison.Ordinal) &&
            string.Equals(a.Major, major.Id, StringComparison.Ordinal));
        if (index < 0)
        {
            problem = "No alliance with that minor nation is in force.";
            return false;
        }
        var alliance = MinorAlliances[index];
        MinorAlliances.RemoveAt(index);
        major.StateBudget = Math.Max(0, major.StateBudget - alliance.BudgetShare);
        Report("Diplomacy", $"{OwnerDisplayName(minorId)} left {major.DisplayName}'s sphere of influence.");
        return true;
    }

    /// <summary>Starts a direct war between a major nation and a simulated minor nation.</summary>
    public bool TryDeclareWarOnMinor(NationState attacker, string minorId, out string? problem)
    {
        problem = null;
        if (!IsAtTurnBoundary || !Nations.Contains(attacker) || attacker.IsDisabled)
        {
            problem = "Wait for the turn boundary.";
            return false;
        }
        int index = MinorNations.FindIndex(m => string.Equals(m.Id, minorId, StringComparison.Ordinal));
        if (index < 0 || MinorNations[index].IsDissolved)
        {
            problem = "That minor nation is no longer active.";
            return false;
        }
        var minor = MinorNations[index];
        if (MinorAlliances.Any(a => string.Equals(a.Minor, minorId, StringComparison.Ordinal) &&
            string.Equals(a.Major, attacker.Id, StringComparison.Ordinal)))
        {
            problem = "Cancel the alliance before declaring war.";
            return false;
        }
        if (IsMinorAtWarWith(minorId, attacker.Id))
        {
            problem = "You are already at war with that minor nation.";
            return false;
        }
        MinorNations[index] = minor with
        {
            WarTargetId = attacker.Id, WarStartTurn = Math.Max(0, CurrentTurn),
            RivalId = attacker.Id, Tension = 100f,
        };
        Report("Diplomacy", $"{attacker.DisplayName} declared war on {minor.DisplayName}.");
        return true;
    }

    /// <summary>Makes direct peace between a major nation and a simulated minor nation.</summary>
    public bool TryOfferMinorPeace(NationState major, string minorId, out string? problem)
    {
        problem = null;
        if (!IsAtTurnBoundary || !Nations.Contains(major) || major.IsDisabled)
        {
            problem = "Wait for the turn boundary.";
            return false;
        }
        int index = MinorNations.FindIndex(m => string.Equals(m.Id, minorId, StringComparison.Ordinal));
        if (index < 0 || MinorNations[index].IsDissolved)
        {
            problem = "That minor nation is no longer active.";
            return false;
        }
        var minor = MinorNations[index];
        if (!string.Equals(minor.WarTargetId, major.Id, StringComparison.Ordinal))
        {
            problem = "You are not directly at war with that minor nation.";
            return false;
        }
        MinorNations[index] = minor with
        {
            WarTargetId = null, WarStartTurn = 0, Tension = -20f, RivalId = major.Id,
        };
        Report("Diplomacy", $"{major.DisplayName} made peace with {minor.DisplayName}.");
        return true;
    }
}
