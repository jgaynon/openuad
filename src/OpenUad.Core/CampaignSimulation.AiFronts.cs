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
        var raw = new List<(string AreaId, string? EnemyId, bool Invasion, float InvasionTonnage, bool HomePatrol)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var conquest = ConquestEvents.FirstOrDefault(c => c.Active && c.AttackerId == nation.Id);
        if (conquest is not null)
        {
            var enemy = Nation(conquest.DefenderId);
            string? invasionArea = FindAiTargetSeaArea(nation, enemy, conquest.ProvinceId, theatre) ??
                (enemy is not null ? FindAiTargetSeaArea(nation, enemy, null, theatre) : null);
            if (invasionArea is not null && seen.Add(invasionArea))
                raw.Add((invasionArea, conquest.DefenderId, true, conquest.RequiredTonnage, false));
        }
        var warEnemies = Relations.Where(r => r.AtWar && (r.NationA == nation.Id || r.NationB == nation.Id))
            .Select(r => Nation(r.NationA == nation.Id ? r.NationB : r.NationA))
            .Where(n => n is not null && !n.IsDisabled)
            .OrderByDescending(n => n!.IsHuman).ThenBy(n => n!.Id, StringComparer.Ordinal)
            .Select(n => n!).ToList();
        foreach (var enemy in warEnemies)
        {
            string? area = FindAiTargetSeaArea(nation, enemy, null, theatre);
            if (area is null) continue;
            int existing = raw.FindIndex(r => string.Equals(r.AreaId, area, StringComparison.Ordinal));
            if (existing >= 0)
            {
                if (raw[existing].EnemyId is null)
                    raw[existing] = (raw[existing].AreaId, enemy.Id, raw[existing].Invasion, raw[existing].InvasionTonnage, raw[existing].HomePatrol);
                continue;
            }
            seen.Add(area);
            raw.Add((area, enemy.Id, false, 0f, false));
        }
        string? homeArea = theatre.StationFor(nation.Id)?.PatrolAreaId;
        if (homeArea is not null && theatre.Map.FindPlace(homeArea)?.Kind == CampaignPlaceKind.SeaArea && seen.Add(homeArea))
            raw.Add((homeArea, null, false, 0f, true));
        if (raw.Count == 0)
        {
            var fallback = theatre.Map.Places.FirstOrDefault(p => p.Kind == CampaignPlaceKind.SeaArea)?.Id;
            if (fallback is not null) raw.Add((fallback, null, false, 0f, false));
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
                float enemyTonnage = item.EnemyId is not null && Nation(item.EnemyId) is { } enemy ? NavalTonnage(enemy) : 0f;
                needed = MathF.Max(minimum, enemyTonnage * ratio);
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
                DistanceMonths = distance,
            });
        }
        return plans;
    }

    private float NavalTonnage(NationState nation) =>
        (float)nation.Fleet.Where(IsDeployable).Sum(s => (double)s.Spec.Tonnage) +
        nation.Submarines.Where(s => !s.Mothballed).Sum(s => SubmarineClass(s.ClassId)?.Displacement ?? 0f);

    private static bool TaskForceCoversArea(TaskForceState force, string areaId) =>
        string.Equals(force.PatrolAreaId, areaId, StringComparison.Ordinal) ||
        (force.Route.Count > 0 && string.Equals(force.Route[^1], areaId, StringComparison.Ordinal)) ||
        (!force.IsMain && string.Equals(force.LocationId, areaId, StringComparison.Ordinal));

    /// <summary>Moves ships from the main reserve or over-tonnage detachments into under-tonnage front squadrons.</summary>
    private void RebalanceAiDetachments(NationState nation, TaskForceState main, List<TaskForceState> detachments,
        IReadOnlyList<AiFrontPlan> detachmentPlans, IReadOnlyList<AiFrontPlan> plans, int maxShipsPerDetachment,
        float reserveFraction)
    {
        if (detachments.Count == 0 || plans.Count == 0) return;
        float ShipTonnage(string name) => nation.Fleet.FirstOrDefault(s => s.Name == name)?.Spec.Tonnage ?? 0f;
        float MainTonnage() => main.ShipNames.Sum(ShipTonnage);
        float DetachmentTonnage(TaskForceState force) => force.ShipNames.Sum(ShipTonnage);
        float reserveTonnage = MainTonnage() * Math.Clamp(reserveFraction, 0f, 0.8f);
        foreach (var plan in plans)
        {
            var targetIndices = new List<int>();
            for (int i = 0; i < detachments.Count; i++)
                if (string.Equals(detachmentPlans[i].AreaId, plan.AreaId, StringComparison.Ordinal)) targetIndices.Add(i);
            if (targetIndices.Count == 0) continue;
            float assigned = targetIndices.Sum(i => DetachmentTonnage(detachments[i]));
            while (assigned < plan.NeededTonnage)
            {
                var target = targetIndices.Select(i => detachments[i])
                    .FirstOrDefault(force => force.ShipNames.Count < maxShipsPerDetachment);
                if (target is null) break;
                bool moved = false;
                var mainShip = main.ShipNames
                    .Select(name => (Name: name, Ship: nation.Fleet.FirstOrDefault(s => s.Name == name)))
                    .Where(x => x.Ship is not null && !x.Ship.IsSunk)
                    .OrderByDescending(x => x.Ship!.Spec.Tonnage).ThenBy(x => x.Name, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (mainShip.Ship is not null && main.ShipNames.Count > 2)
                {
                    float tonnage = mainShip.Ship.Spec.Tonnage;
                    if (MainTonnage() - tonnage >= reserveTonnage)
                    {
                        main.ShipNames.Remove(mainShip.Name);
                        target.ShipNames.Add(mainShip.Name);
                        assigned += tonnage;
                        moved = true;
                    }
                }
                if (!moved)
                {
                    for (int donorIndex = 0; donorIndex < detachments.Count && !moved; donorIndex++)
                    {
                        if (targetIndices.Contains(donorIndex)) continue;
                        var donor = detachments[donorIndex];
                        if (donor.ShipNames.Count <= 1) continue;
                        var donorPlan = detachmentPlans[donorIndex];
                        float donorAssigned = DetachmentTonnage(donor);
                        string? donorShip = donor.ShipNames
                            .Select(name => (Name: name, Ship: nation.Fleet.FirstOrDefault(s => s.Name == name)))
                            .Where(x => x.Ship is not null && !x.Ship.IsSunk)
                            .OrderByDescending(x => x.Ship!.Spec.Tonnage).ThenBy(x => x.Name, StringComparer.Ordinal)
                            .Select(x => x.Name)
                            .FirstOrDefault(name => donorAssigned - ShipTonnage(name) >= donorPlan.NeededTonnage);
                        if (donorShip is null) continue;
                        float tonnage = ShipTonnage(donorShip);
                        donor.ShipNames.Remove(donorShip);
                        target.ShipNames.Add(donorShip);
                        assigned += tonnage;
                        moved = true;
                    }
                }
                if (!moved) break;
            }
        }
    }
}
