using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;

namespace OpenUad.Core;

/// <summary>One AI sea-control/invasion front and how much tonnage it needs and has been given.</summary>
public sealed record AiFrontPlan(
    string AreaId,
    string AreaName,
    string? EnemyId,
    bool IsInvasion,
    float NeededTonnage,
    float AssignedTonnage,
    int RoleIndex)
{
    public bool IsHomePatrol { get; init; }
    public bool IsSecondary { get; init; }
    public float DistanceMonths { get; init; }
    public float Deficit => MathF.Max(0f, NeededTonnage - AssignedTonnage);
}

public sealed partial class CampaignSimulation
{
    /// <summary>The war fronts an AI nation is currently planning for, with needed and assigned tonnage.</summary>
    public IReadOnlyList<AiFrontPlan> AiFrontPlans(NationState nation)
    {
        if (FleetTheatre is not { } theatre || nation.IsHuman || nation.IsDisabled ||
            !nation.IsMajorPower || nation.Personality is not { } personality) return Array.Empty<AiFrontPlan>();
        bool atWar = Relations.Any(r => r.AtWar && (r.NationA == nation.Id || r.NationB == nation.Id));
        return atWar ? BuildAiFrontPlans(nation, personality, theatre) : Array.Empty<AiFrontPlan>();
    }

    private List<AiFrontPlan> BuildAiFrontPlans(NationState nation, AiPersonality personality, FleetTheatre theatre)
    {
        EnsureTaskForces();
        var raw = new List<(string AreaId, string? EnemyId, bool Invasion, float InvasionTonnage, bool HomePatrol,
            float Scale, bool IsSecondary)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var conquest = ConquestEvents.FirstOrDefault(c => c.Active && c.AttackerId == nation.Id);
        if (conquest is not null)
        {
            var enemy = Nation(conquest.DefenderId);
            string? invasionArea = FindAiTargetSeaArea(nation, enemy, conquest.ProvinceId, theatre) ??
                (enemy is not null ? FindAiTargetSeaArea(nation, enemy, null, theatre) : null);
            if (invasionArea is not null && seen.Add(invasionArea))
                raw.Add((invasionArea, conquest.DefenderId, true, conquest.RequiredTonnage, false, 1f, false));
        }
        var warEnemies = Relations.Where(r => r.AtWar && (r.NationA == nation.Id || r.NationB == nation.Id))
            .Select(r => Nation(r.NationA == nation.Id ? r.NationB : r.NationA))
            .Where(n => n is not null && !n.IsDisabled)
            .OrderByDescending(n => n!.IsHuman).ThenBy(n => n!.Id, StringComparer.Ordinal)
            .Select(n => n!).ToList();
        float secondaryFraction = Math.Clamp(Params.GetFloat("ai_secondary_front_tonnage_fraction", 0.4f), 0.05f, 1f);
        foreach (var enemy in warEnemies)
        {
            var areas = AiEnemyTargetAreas(nation, enemy, null, theatre);
            for (int areaIndex = 0; areaIndex < areas.Count; areaIndex++)
            {
                string area = areas[areaIndex];
                bool secondary = areaIndex > 0;
                int existing = raw.FindIndex(r => string.Equals(r.AreaId, area, StringComparison.Ordinal));
                if (existing >= 0)
                {
                    if (raw[existing].EnemyId is null)
                        raw[existing] = (raw[existing].AreaId, enemy.Id, raw[existing].Invasion,
                            raw[existing].InvasionTonnage, raw[existing].HomePatrol, raw[existing].Scale, raw[existing].IsSecondary);
                    continue;
                }
                if (!seen.Add(area)) continue;
                raw.Add((area, enemy.Id, false, 0f, false, secondary ? secondaryFraction : 1f, secondary));
            }
        }
        string? homeArea = theatre.StationFor(nation.Id)?.PatrolAreaId;
        if (homeArea is not null && theatre.Map.FindPlace(homeArea)?.Kind == CampaignPlaceKind.SeaArea && seen.Add(homeArea))
            raw.Add((homeArea, null, false, 0f, true, 1f, false));
        if (raw.Count == 0)
        {
            var fallback = theatre.Map.Places.FirstOrDefault(p => p.Kind == CampaignPlaceKind.SeaArea)?.Id;
            if (fallback is not null) raw.Add((fallback, null, false, 0f, false, 1f, false));
        }
        float minimum = MathF.Max(0f, Params.GetFloat("ai_needed_tonnage_min", 10_000f));
        float ratio = MathF.Max(0.05f, Params.GetFloat("ai_needed_tonnage_ratio", 0.75f));
        float ownTonnage = NavalTonnage(nation);
        string origin = theatre.StationFor(nation.Id)?.HomePortId ?? theatre.StationFor(nation.Id)?.LocationId ??
            theatre.Map.Places.FirstOrDefault(p => p.Kind == CampaignPlaceKind.SeaArea)?.Id ?? "";
        var forces = TaskForces.Where(t => t.NationId == nation.Id).ToArray();
        var plans = new List<AiFrontPlan>();
        foreach (var item in raw)
        {
            float needed;
            if (item.HomePatrol)
            {
                float homeMinimum = Params.GetFloat("ai_home_patrol_min_tonnage", 5_000f);
                float homeFraction = Math.Clamp(Params.GetFloat("ai_home_patrol_fraction", 0.1f), 0f, 1f);
                needed = MathF.Max(MathF.Max(homeMinimum, minimum * 0.5f), ownTonnage * homeFraction);
            }
            else
            {
                float enemyTonnage = item.EnemyId is not null && Nation(item.EnemyId) is { } enemy
                    ? EnemyCoalitionTonnage(nation, enemy) : 0f;
                needed = item.IsSecondary
                    ? MathF.Max(minimum * 0.5f, enemyTonnage * ratio * item.Scale)
                    : MathF.Max(minimum, enemyTonnage * ratio);
                if (item.Invasion && item.InvasionTonnage > needed) needed = item.InvasionTonnage;
            }
            float assigned = forces.Where(t => TaskForceCoversArea(t, item.AreaId)).Sum(TaskForceTonnage);
            int role = item.Invasion ? 3 : item.HomePatrol
                ? (personality.ProtectProbability >= 0.5f ? 4 : 1)
                : personality.SeaControlProbability >= 0.5f ? 1 : 4;
            string name = theatre.Map.FindPlace(item.AreaId)?.Name ?? item.AreaId;
            float distance = item.HomePatrol ? 0f : FindRoute(theatre, origin, item.AreaId)?.Months ?? 0f;
            plans.Add(new AiFrontPlan(item.AreaId, name, item.EnemyId, item.Invasion, needed, assigned, role)
            {
                IsHomePatrol = item.HomePatrol,
                IsSecondary = item.IsSecondary,
                DistanceMonths = distance,
            });
        }
        return plans;
    }

    private float NavalTonnage(NationState nation) =>
        (float)nation.Fleet.Where(IsDeployable).Sum(s => (double)s.Spec.Tonnage) +
        nation.Submarines.Where(s => !s.Mothballed).Sum(s => SubmarineClass(s.ClassId)?.Displacement ?? 0f);

    /// <summary>Enemy tonnage estimate including active allied major navies and allied minor squadrons.</summary>
    private float EnemyCoalitionTonnage(NationState nation, NationState enemy)
    {
        float total = NavalTonnage(enemy);
        var counted = new HashSet<string>(StringComparer.Ordinal) { nation.Id, enemy.Id };
        foreach (var other in Nations)
        {
            if (other.IsDisabled || !other.IsMajorPower || !counted.Add(other.Id)) continue;
            if (!AreAllied(enemy.Id, other.Id)) continue;
            if (FindRelation(other.Id, enemy.Id) is { AtWar: true }) continue;
            total += NavalTonnage(other);
        }
        float minorPower = MinorAllianceFleetPower(enemy.Id);
        if (minorPower > 0f)
            total += minorPower * Math.Max(0f, Params.GetFloat("ai_minor_tonnage_per_power", 12f));
        return total;
    }

    /// <summary>Primary enemy sea area plus secondary reachable sea areas connected to enemy ports.</summary>
    private List<string> AiEnemyTargetAreas(NationState nation, NationState enemy, string? targetProvince, FleetTheatre theatre)
    {
        var result = new List<string>();
        string? primary = FindAiTargetSeaArea(nation, enemy, targetProvince, theatre);
        if (primary is null) return result;
        result.Add(primary);
        int extras = Math.Max(0, Params.GetInt("ai_secondary_front_areas", 1));
        if (extras <= 0) return result;
        float maxRouteMonths = MathF.Max(0.5f, Params.GetFloat("ai_secondary_front_max_route_months", 2f));
        string? origin = theatre.StationFor(nation.Id)?.HomePortId ?? theatre.StationFor(nation.Id)?.LocationId;
        var enemyPorts = theatre.Map.Places.Where(p => p.Kind == CampaignPlaceKind.Port &&
            (p.OwnerId == enemy.Id || theatre.StationFor(enemy.Id)?.HomePortId == p.Id)).ToList();
        var candidates = theatre.Map.Places.Where(p => p.Kind == CampaignPlaceKind.SeaArea)
            .Where(a => !string.Equals(a.Id, primary, StringComparison.Ordinal))
            .Select(a => (Area: a,
                PortMonths: enemyPorts.Count == 0 ? float.MaxValue : enemyPorts.Min(port => FindRoute(theatre, port.Id, a.Id)?.Months ?? float.MaxValue),
                PrimaryMonths: FindRoute(theatre, primary, a.Id)?.Months ?? float.MaxValue))
            .Where(x => origin is null || FindRoute(theatre, origin, x.Area.Id) is not null)
            .Where(x => x.PortMonths <= maxRouteMonths || x.PrimaryMonths <= maxRouteMonths)
            .OrderBy(x => x.PortMonths + x.PrimaryMonths)
            .ThenBy(x => x.Area.Id, StringComparer.Ordinal)
            .Select(x => x.Area.Id)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        foreach (string area in candidates)
        {
            result.Add(area);
            if (--extras <= 0) break;
        }
        return result;
    }

    private static bool TaskForceCoversArea(TaskForceState force, string areaId) =>
        string.Equals(force.PatrolAreaId, areaId, StringComparison.Ordinal) ||
        (force.Route.Count > 0 && string.Equals(force.Route[^1], areaId, StringComparison.Ordinal)) ||
        (!force.IsMain && string.Equals(force.LocationId, areaId, StringComparison.Ordinal));

    /// <summary>Front weight for allocation: objective urgency adjusted for sea-route distance.</summary>
    private float AiFrontWeight(AiFrontPlan plan)
    {
        float baseWeight = plan.IsInvasion ? 1.5f : plan.IsHomePatrol ? 0.4f : plan.IsSecondary ? 0.7f : 1f;
        float penalty = Math.Clamp(Params.GetFloat("ai_front_distance_penalty", 0.15f), 0f, 1f);
        return baseWeight / (1f + MathF.Max(0f, plan.DistanceMonths) * penalty);
    }

    /// <summary>
    /// Greedily moves ships from the main reserve or other detachments to the front where the weighted
    /// reduction in unmet needed tonnage is largest, allowing redistribution from over-covered detachments
    /// even when removing a ship drops the donor below its own requirement.
    /// </summary>
    private void RebalanceAiDetachments(NationState nation, TaskForceState main, List<TaskForceState> detachments,
        IReadOnlyList<AiFrontPlan> detachmentPlans, IReadOnlyList<AiFrontPlan> plans, int maxShipsPerDetachment,
        float reserveFraction)
    {
        if (detachments.Count == 0 || plans.Count == 0) return;
        int linked = Math.Min(detachments.Count, detachmentPlans.Count);
        if (linked == 0) return;
        float ShipTonnage(string name) => nation.Fleet.FirstOrDefault(s => s.Name == name)?.Spec.Tonnage ?? 0f;
        float MainTonnage() => main.ShipNames.Sum(ShipTonnage);
        float DetachmentTonnage(TaskForceState force) => force.ShipNames.Sum(ShipTonnage);
        float Weight(AiFrontPlan plan) => AiFrontWeight(plan);

        var planIndices = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int i = 0; i < linked; i++)
        {
            string areaId = detachmentPlans[i].AreaId;
            if (!planIndices.TryGetValue(areaId, out var list))
            {
                list = new List<int>();
                planIndices[areaId] = list;
            }
            list.Add(i);
        }
        float reserveTonnage = MainTonnage() * Math.Clamp(reserveFraction, 0f, 0.8f);

        for (int guard = 0; guard < 256; guard++)
        {
            float bestGain = 0.05f;
            string? bestShip = null;
            int bestTarget = -1, bestDonor = -1;
            bool bestFromMain = false;
            foreach (var plan in plans.OrderBy(p => p.AreaId, StringComparer.Ordinal))
            {
                if (!planIndices.TryGetValue(plan.AreaId, out var targetIndices)) continue;
                int targetIndex = -1;
                foreach (int index in targetIndices)
                    if (detachments[index].ShipNames.Count < maxShipsPerDetachment) { targetIndex = index; break; }
                if (targetIndex < 0) continue;
                float assigned = targetIndices.Sum(index => DetachmentTonnage(detachments[index]));
                float targetWeight = Weight(plan);
                float GainFor(float tonnes) => targetWeight *
                    (MathF.Min(plan.NeededTonnage, assigned + tonnes) - MathF.Min(plan.NeededTonnage, assigned));

                if (main.ShipNames.Count > 2)
                {
                    foreach (string name in main.ShipNames.OrderBy(n => n, StringComparer.Ordinal))
                    {
                        var ship = nation.Fleet.FirstOrDefault(s => s.Name == name);
                        if (ship is null || ship.IsSunk) continue;
                        float tonnes = ship.Spec.Tonnage;
                        if (MainTonnage() - tonnes + 1e-4f < reserveTonnage) continue;
                        float gain = GainFor(tonnes);
                        if (gain > bestGain)
                        {
                            bestGain = gain;
                            bestShip = name;
                            bestTarget = targetIndex;
                            bestDonor = -1;
                            bestFromMain = true;
                        }
                    }
                }
                for (int donorIndex = 0; donorIndex < linked; donorIndex++)
                {
                    if (donorIndex == targetIndex) continue;
                    if (string.Equals(detachmentPlans[donorIndex].AreaId, plan.AreaId, StringComparison.Ordinal)) continue;
                    var donor = detachments[donorIndex];
                    if (donor.ShipNames.Count <= 1) continue;
                    float donorAssigned = DetachmentTonnage(donor);
                    float donorNeeded = detachmentPlans[donorIndex].NeededTonnage;
                    float donorWeight = Weight(detachmentPlans[donorIndex]);
                    foreach (string name in donor.ShipNames.OrderBy(n => n, StringComparer.Ordinal))
                    {
                        var ship = nation.Fleet.FirstOrDefault(s => s.Name == name);
                        if (ship is null || ship.IsSunk) continue;
                        float tonnes = ship.Spec.Tonnage;
                        float targetGain = GainFor(tonnes);
                        if (targetGain <= 0f) continue;
                        float donorBefore = MathF.Min(donorNeeded, donorAssigned);
                        float donorAfter = MathF.Min(donorNeeded, donorAssigned - tonnes);
                        float gain = targetGain - donorWeight * MathF.Max(0f, donorBefore - donorAfter);
                        if (gain > bestGain)
                        {
                            bestGain = gain;
                            bestShip = name;
                            bestTarget = targetIndex;
                            bestDonor = donorIndex;
                            bestFromMain = false;
                        }
                    }
                }
            }
            if (bestShip is null) break;
            if (bestFromMain) main.ShipNames.Remove(bestShip);
            else detachments[bestDonor].ShipNames.Remove(bestShip);
            detachments[bestTarget].ShipNames.Add(bestShip);
        }
    }
}
