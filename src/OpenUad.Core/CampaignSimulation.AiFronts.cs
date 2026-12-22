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
        var raw = new List<(string AreaId, string? EnemyId, bool Invasion, float InvasionTonnage)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var conquest = ConquestEvents.FirstOrDefault(c => c.Active && c.AttackerId == nation.Id);
        if (conquest is not null)
        {
            var enemy = Nation(conquest.DefenderId);
            string? invasionArea = FindAiTargetSeaArea(nation, enemy, conquest.ProvinceId, theatre) ??
                (enemy is not null ? FindAiTargetSeaArea(nation, enemy, null, theatre) : null);
            if (invasionArea is not null && seen.Add(invasionArea))
                raw.Add((invasionArea, conquest.DefenderId, true, conquest.RequiredTonnage));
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
                if (raw[existing].EnemyId is null) raw[existing] = (raw[existing].AreaId, enemy.Id, raw[existing].Invasion, raw[existing].InvasionTonnage);
                continue;
            }
            seen.Add(area);
            raw.Add((area, enemy.Id, false, 0f));
        }
        if (raw.Count == 0)
        {
            var fallback = theatre.Map.Places.FirstOrDefault(p => p.Kind == CampaignPlaceKind.SeaArea)?.Id;
            if (fallback is not null) raw.Add((fallback, null, false, 0f));
        }
        float minimum = MathF.Max(0f, Params.GetFloat("ai_needed_tonnage_min", 10_000f));
        float ratio = MathF.Max(0.05f, Params.GetFloat("ai_needed_tonnage_ratio", 0.75f));
        var forces = TaskForces.Where(t => t.NationId == nation.Id).ToArray();
        var plans = new List<AiFrontPlan>();
        foreach (var item in raw)
        {
            float enemyTonnage = item.EnemyId is not null && Nation(item.EnemyId) is { } enemy ? EnemyNavalTonnage(enemy) : 0f;
            float needed = MathF.Max(minimum, enemyTonnage * ratio);
            if (item.Invasion && item.InvasionTonnage > needed) needed = item.InvasionTonnage;
            float assigned = forces.Where(t => TaskForceCoversArea(t, item.AreaId)).Sum(TaskForceTonnage);
            int role = item.Invasion ? 3 : personality.SeaControlProbability >= 0.5f ? 1 : 4;
            string name = theatre.Map.FindPlace(item.AreaId)?.Name ?? item.AreaId;
            plans.Add(new AiFrontPlan(item.AreaId, name, item.EnemyId, item.Invasion, needed, assigned, role));
        }
        return plans;
    }

    private float EnemyNavalTonnage(NationState enemy) =>
        (float)enemy.Fleet.Where(IsDeployable).Sum(s => (double)s.Spec.Tonnage) +
        enemy.Submarines.Where(s => !s.Mothballed).Sum(s => SubmarineClass(s.ClassId)?.Displacement ?? 0f);

    private static bool TaskForceCoversArea(TaskForceState force, string areaId) =>
        string.Equals(force.PatrolAreaId, areaId, StringComparison.Ordinal) ||
        (force.Route.Count > 0 && string.Equals(force.Route[^1], areaId, StringComparison.Ordinal)) ||
        (!force.IsMain && string.Equals(force.LocationId, areaId, StringComparison.Ordinal));
}
