using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    /// <summary>
    /// Gives simulated medium/minor nations a lightweight map task force reflecting their ship count, using the
    /// campaign's sea areas as its station because medium nations do not own full FleetStation entries.
    /// </summary>
    private void EnsureMinorTaskForces()
    {
        if (MinorNations.Count == 0) return;
        if (FleetTheatre is not { } theatre) return;
        var areas = theatre.Map.Places.Where(p => p.Kind == CampaignPlaceKind.SeaArea)
            .OrderBy(p => p.Id, StringComparer.Ordinal).ToList();
        if (areas.Count == 0) return;
        foreach (var minor in MinorNations.ToArray())
        {
            var existing = TaskForces.Where(t => t.NationId == minor.Id).ToList();
            if (minor.IsDissolved || !minor.HasPorts || minor.Ships <= 0)
            {
                foreach (var force in existing) TaskForces.Remove(force);
                continue;
            }
            string home = theatre.Map.Places.FirstOrDefault(p => p.Kind == CampaignPlaceKind.Port && p.OwnerId == minor.Id)?.Id
                ?? areas[0].Id;
            if (existing.Count == 0)
            {
                var created = new TaskForceState
                {
                    Id = $"tf-{minor.Id}-fleet",
                    Name = $"{minor.DisplayName} Squadron",
                    NationId = minor.Id,
                    HomePortId = home,
                    LocationId = home,
                    PatrolAreaId = areas[0].Id,
                    RoleIndex = 1,
                    CreatedTurn = CurrentTurn,
                };
                for (int i = 0; i < minor.Ships; i++) created.ShipNames.Add($"{minor.Id}-ship-{i + 1}");
                TaskForces.Add(created);
                continue;
            }
            var keptForce = existing[0];
            while (keptForce.ShipNames.Count < minor.Ships)
                keptForce.ShipNames.Add($"{minor.Id}-ship-{keptForce.ShipNames.Count + 1}");
            if (keptForce.ShipNames.Count > minor.Ships)
                keptForce.ShipNames.RemoveRange(minor.Ships, keptForce.ShipNames.Count - minor.Ships);
            for (int i = existing.Count - 1; i >= 1; i--) TaskForces.Remove(existing[i]);
        }
    }

    /// <summary>
    /// Medium/minor naval diplomacy: an allied squadron patrols its major ally's station or deploys toward the ally's
    /// enemy sea area, and returns to its home station when no alliance or war directs it.
    /// </summary>
    private void AdvanceMinorTaskForces()
    {
        EnsureMinorTaskForces();
        if (FleetTheatre is not { } theatre) return;
        var areas = theatre.Map.Places.Where(p => p.Kind == CampaignPlaceKind.SeaArea).ToList();
        if (areas.Count == 0) return;
        foreach (var minor in MinorNations.Where(m => !m.IsDissolved && m.HasPorts && m.Ships > 0).ToArray())
        {
            var force = TaskForces.FirstOrDefault(t => t.NationId == minor.Id);
            if (force is null || force.Route.Count > 0 || force.InTransit) continue;
            string? target = null;
            if (minor.WarTargetId is { Length: > 0 } warTarget)
            {
                if (Nation(warTarget) is { IsDisabled: false } enemy)
                {
                    var enemyStation = theatre.StationFor(enemy.Id);
                    if (enemyStation?.PatrolAreaId is { } enemyPatrol && areas.Any(a => a.Id == enemyPatrol))
                        target = enemyPatrol;
                    else if (enemyStation?.HomePortId is { } enemyHome)
                        target = areas.Where(a => FindPassableRoute(minor.Id, force.LocationId, a.Id) is { Count: > 0 })
                            .OrderBy(a => theatre.Map.FindPassage(enemyHome, a.Id)?.Months ?? 99).Select(a => a.Id).FirstOrDefault();
                }
                else if (MinorNationById(warTarget) is { IsDissolved: false } enemyMinor)
                {
                    var enemyForce = TaskForces.FirstOrDefault(t => t.NationId == warTarget);
                    if (enemyForce is not null && areas.Any(a => a.Id == enemyForce.LocationId))
                        target = enemyForce.LocationId;
                    else if (enemyForce is not null && areas.Any(a => a.Id == enemyForce.PatrolAreaId))
                        target = enemyForce.PatrolAreaId;
                    else
                    {
                        string? enemyHome = theatre.Map.Places.FirstOrDefault(p => p.Kind == CampaignPlaceKind.Port &&
                            string.Equals(p.OwnerId, warTarget, StringComparison.Ordinal))?.Id;
                        if (enemyHome is not null)
                            target = areas.Where(a => FindPassableRoute(minor.Id, force.LocationId, a.Id) is { Count: > 0 })
                                .OrderBy(a => theatre.Map.FindPassage(enemyHome, a.Id)?.Months ?? 99).Select(a => a.Id).FirstOrDefault();
                    }
                }
            }
            var alliance = MinorAlliances.FirstOrDefault(a => a.Minor == minor.Id);
            if (target is null && alliance is not null && Nation(alliance.Major) is { IsDisabled: false } ally)
            {
                var enemy = Relations.Where(r => r.AtWar && (r.NationA == ally.Id || r.NationB == ally.Id))
                    .Select(r => Nation(r.NationA == ally.Id ? r.NationB : r.NationA))
                    .FirstOrDefault(n => n is not null && !n.IsDisabled);
                if (enemy is not null)
                {
                    var enemyStation = theatre.StationFor(enemy.Id);
                    if (enemyStation?.PatrolAreaId is { } enemyPatrol && areas.Any(a => a.Id == enemyPatrol))
                        target = enemyPatrol;
                    else if (enemyStation?.HomePortId is { } enemyHome)
                        target = areas.Where(a => FindPassableRoute(minor.Id, force.LocationId, a.Id) is { Count: > 0 })
                            .OrderBy(a => theatre.Map.FindPassage(enemyHome, a.Id)?.Months ?? 99).Select(a => a.Id).FirstOrDefault();
                }
                if (target is null && theatre.StationFor(ally.Id)?.PatrolAreaId is { } allyPatrol && areas.Any(a => a.Id == allyPatrol))
                    target = allyPatrol;
            }
            target ??= force.PatrolAreaId ?? areas[0].Id;
            if (target == force.LocationId)
            {
                force.PatrolAreaId = target;
                continue;
            }
            var route = FindPassableRoute(minor.Id, force.LocationId, target);
            if (route is null || route.Count == 0) continue;
            force.Route = route;
            force.LegMonthsRemaining = theatre.Map.FindPassage(force.LocationId, route[0])?.Months ?? 1;
            force.InTransit = true;
            force.PatrolAreaId = target;
        }
    }

    /// <summary>Sea-going ships of a major's allied medium/minor squadrons add landing tonnage to its invasions.</summary>
    public float MinorAlliedInvasionTonnage(string majorId)
    {
        float total = 0f;
        foreach (var alliance in MinorAlliances)
        {
            if (alliance.Major != majorId) continue;
            var minor = MinorNations.FirstOrDefault(m => m.Id == alliance.Minor && !m.IsDissolved);
            if (minor is null || !minor.HasPorts || minor.Ships <= 0) continue;
            var force = TaskForces.FirstOrDefault(t => t.NationId == minor.Id);
            if (force is null || FleetTheatre?.Map.FindPlace(force.LocationId)?.Kind != CampaignPlaceKind.SeaArea) continue;
            total += minor.Ships * 1500f;
        }
        return total;
    }
}
