using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;

namespace OpenUad.Core;

/// <summary>Summary of the forces at one map place, for the region/area UI.</summary>
public sealed record TaskForceAreaSummary(string PlaceId, string PlaceName, float Tonnage, float Power,
    IReadOnlyList<TaskForceState> TaskForces, IReadOnlyList<MinefieldState> Minefields)
{
    public IReadOnlyList<SubmarineState> Submarines { get; init; } = Array.Empty<SubmarineState>();
    public float SubmarineRaidingPower { get; init; }
}

/// <summary>Nation overview figures for the country info / fleet summary card.</summary>
public sealed record NationFleetSummary(int TaskForces, int Submarines, int ShipsBuilding, int ShipsRepairing,
    int ShipsRefitting, int SubmarinesBuilding, float NavyTonnage, float NavyPower, float ShipyardSize,
    double MonthlyBalance, int Wars, int Blockades);

public sealed partial class CampaignSimulation
{
    private int _taskForceCounter;

    public TaskForceState? TaskForce(string id) => TaskForces.FirstOrDefault(t => t.Id == id);

    public IEnumerable<TaskForceState> TaskForcesOf(string nationId) =>
        TaskForces.Where(t => t.NationId == nationId).OrderByDescending(t => t.IsMain).ThenBy(t => t.Name, StringComparer.Ordinal);

    /// <summary>Creates a main national task force for every nation that has none, holding its ships.</summary>
    public void EnsureTaskForces()
    {
        foreach (var nation in Nations)
        {
            if (TaskForces.Any(t => t.NationId == nation.Id && t.IsMain)) continue;
            if (TaskForces.Any(t => t.NationId == nation.Id)) continue;
            var station = FleetTheatre?.StationFor(nation.Id);
            string home = station?.HomePortId ?? $"port-{nation.Id}";
            string location = station?.LocationId ?? home;
            var main = new TaskForceState
            {
                Id = $"tf-{nation.Id}-main",
                Name = $"{nation.DisplayName} Home Fleet",
                NationId = nation.Id,
                HomePortId = home,
                LocationId = location,
                PatrolAreaId = station?.PatrolAreaId ?? FleetTheatre?.Map.Places.FirstOrDefault(p => p.Kind == CampaignPlaceKind.SeaArea)?.Id,
                IsMain = true,
                CreatedTurn = CurrentTurn,
            };
            foreach (var ship in nation.Fleet.Where(s => !s.IsSunk))
                main.ShipNames.Add(ship.Name);
            if (station?.Route is not null) ApplyStationRoute(main, station);
            TaskForces.Add(main);
        }
        // New ships join a task force; sunk or removed ships leave them.
        foreach (var nation in Nations)
        {
            var inTaskForce = TaskForces.Where(t => t.NationId == nation.Id).SelectMany(t => t.ShipNames)
                .ToHashSet(StringComparer.Ordinal);
            var main = TaskForces.FirstOrDefault(t => t.NationId == nation.Id)
                ?? TaskForces.FirstOrDefault(t => t.NationId == nation.Id && t.IsMain);
            if (main is null) continue;
            foreach (var ship in nation.Fleet)
            {
                if (!ship.IsSunk && !inTaskForce.Contains(ship.Name)) main.ShipNames.Add(ship.Name);
            }
            var live = nation.Fleet.Where(s => !s.IsSunk).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var tf in TaskForces.Where(t => t.NationId == nation.Id))
                tf.ShipNames.RemoveAll(name => !live.Contains(name));
        }
        EnsureMinorTaskForces();
    }

    private void ApplyStationRoute(TaskForceState taskForce, FleetStation station)
    {
        if (!string.IsNullOrEmpty(station.HomePortId)) taskForce.HomePortId = station.HomePortId;
        if (FleetTheatre?.Map.FindPlace(taskForce.LocationId) is null && station.LocationId is not null)
            taskForce.LocationId = station.LocationId;
        taskForce.LocationId = station.LocationId ?? taskForce.LocationId;
        taskForce.PatrolAreaId = station.PatrolAreaId ?? taskForce.PatrolAreaId;
        taskForce.Route = new List<string>();
        taskForce.LegMonthsRemaining = 0;
        taskForce.InTransit = station.Position == FleetPosition.InTransit;
        if (station.Route is not { } route || FleetTheatre is not { } theatre) return;
        string? destination = route.DestinationId;
        if (destination is null) return;
        var legs = theatre.Map.FindRoute(station.LocationId!, destination, route.WaypointId);
        if (legs is null) return;
        foreach (var leg in legs.Legs) taskForce.Route.Add(leg.ToId);
        if (route.NextLocationId is { } next && route.RemainingLegMonths > 0)
        {
            // The first leg is already under way; keep its remaining months.
            if (taskForce.Route.Count == 0 || taskForce.Route[0] != next) taskForce.Route.Insert(0, next);
            taskForce.LegMonthsRemaining = route.RemainingLegMonths;
            taskForce.InTransit = true;
        }
    }

    private void EnsureTaskForce(string nationId)
    {
        if (!TaskForces.Any(t => t.NationId == nationId)) EnsureTaskForces();
    }

    private bool TaskForceAtBoundary(NationState nation, string? problemWait = null) =>
        IsAtTurnBoundary && !HasPendingFleetBattle && PendingWartimeEncounter is null && Nations.Contains(nation);

    private static bool IsTaskForceInPort(TaskForceState taskForce) =>
        taskForce.Route.Count == 0 && !taskForce.InTransit && taskForce.LocationId == taskForce.HomePortId;

    private bool IsTaskForceAtSea(TaskForceState taskForce)
    {
        if (taskForce.InTransit) return true;
        if (FleetTheatre?.Map.FindPlace(taskForce.LocationId) is { Kind: CampaignPlaceKind.SeaArea }) return true;
        return taskForce.Route.Count > 0;
    }

    /// <summary>Creates a new task force from some of another task force's ships.</summary>
    public bool TrySplitTaskForce(NationState nation, TaskForceState source, IEnumerable<string> shipNames,
        string? newName, out TaskForceState? created, out string? problem)
    {
        created = null;
        problem = null;
        EnsureTaskForce(nation.Id);
        if (!TaskForceAtBoundary(nation)) { problem = "Finish the turn first."; return false; }
        if (!nation.IsHuman) { problem = "Only the player's fleets can be reorganised."; return false; }
        if (!TaskForces.Contains(source) || source.NationId != nation.Id) { problem = "Unknown task force."; return false; }
        var moving = shipNames.Distinct(StringComparer.Ordinal).Where(source.ShipNames.Contains).ToList();
        if (moving.Count == 0) { problem = "Choose at least one ship to move."; return false; }
        if (moving.Count >= source.ShipNames.Count) { problem = "Leave at least one ship in the original task force."; return false; }
        source.ShipNames.RemoveAll(moving.Contains);
        _taskForceCounter++;
        string name = string.IsNullOrWhiteSpace(newName) ? $"{nation.DisplayName} Task Force {_taskForceCounter}" : newName.Trim();
        created = new TaskForceState
        {
            Id = $"tf-{nation.Id}-{CurrentTurn}-{_taskForceCounter}",
            Name = name,
            NationId = nation.Id,
            HomePortId = source.HomePortId,
            LocationId = source.LocationId,
            PatrolAreaId = source.PatrolAreaId,
            RoleIndex = source.RoleIndex,
            RepairPriority = source.RepairPriority,
            CreatedTurn = CurrentTurn,
        };
        created.ShipNames.AddRange(moving);
        TaskForces.Add(created);
        Report("Fleet", $"{nation.DisplayName} formed {name} ({moving.Count} ships).");
        return true;
    }

    /// <summary>Moves ships from one task force to another at the same location.</summary>
    public bool TryTransferTaskForceShips(NationState nation, TaskForceState from, TaskForceState to,
        IEnumerable<string> shipNames, out string? problem)
    {
        problem = null;
        EnsureTaskForce(nation.Id);
        if (!TaskForceAtBoundary(nation)) { problem = "Finish the turn first."; return false; }
        if (!nation.IsHuman) { problem = "Only the player's fleets can be reorganised."; return false; }
        if (!TaskForces.Contains(from) || !TaskForces.Contains(to) || from == to ||
            from.NationId != nation.Id || to.NationId != nation.Id) { problem = "Unknown task force."; return false; }
        if (from.LocationId != to.LocationId || from.Route.Count > 0 || to.Route.Count > 0 || from.InTransit || to.InTransit)
        {
            problem = "Both task forces must lie at the same place.";
            return false;
        }
        var moving = shipNames.Distinct(StringComparer.Ordinal).Where(from.ShipNames.Contains).ToList();
        if (moving.Count == 0) { problem = "Choose at least one ship."; return false; }
        from.ShipNames.RemoveAll(moving.Contains);
        foreach (string name in moving) if (!to.ShipNames.Contains(name)) to.ShipNames.Add(name);
        Report("Fleet", $"{moving.Count} ships transferred to {to.Name}.");
        return true;
    }

    /// <summary>Merges a task force into another at the same place.</summary>
    public bool TryMergeTaskForces(NationState nation, TaskForceState source, TaskForceState target, out string? problem)
    {
        problem = null;
        EnsureTaskForce(nation.Id);
        if (!TaskForceAtBoundary(nation)) { problem = "Finish the turn first."; return false; }
        if (!nation.IsHuman) { problem = "Only the player's fleets can be reorganised."; return false; }
        if (source == target || !TaskForces.Contains(source) || !TaskForces.Contains(target) ||
            source.NationId != nation.Id || target.NationId != nation.Id) { problem = "Unknown task force."; return false; }
        if (source.LocationId != target.LocationId || source.Route.Count > 0 || target.Route.Count > 0 ||
            source.InTransit || target.InTransit)
        {
            problem = "Both task forces must lie at the same place.";
            return false;
        }
        if (!TryTransferTaskForceShips(nation, source, target, source.ShipNames.ToArray(), out problem)) return false;
        TaskForces.Remove(source);
        if (source.IsMain) target.IsMain = true;
        Report("Fleet", $"{source.Name} merged into {target.Name}.");
        return true;
    }

    /// <summary>Gives a task force a move, patrol or docking order along a passable route.</summary>
    public bool TryOrderTaskForce(NationState nation, TaskForceState taskForce, string destinationId, out string? problem)
    {
        problem = null;
        EnsureTaskForce(nation.Id);
        if (!TaskForceAtBoundary(nation)) { problem = "Finish the turn first."; return false; }
        if (!nation.IsHuman) { problem = "Only the player's task forces take orders."; return false; }
        if (!TaskForces.Contains(taskForce) || taskForce.NationId != nation.Id) { problem = "Unknown task force."; return false; }
        if ((taskForce.ShipNames.Count == 0 || !HasShipsForTaskForce(nation, taskForce)) && destinationId != taskForce.HomePortId)
        {
            problem = "The task force has no ships.";
            return false;
        }
        if (FleetTheatre is not { } theatre) { problem = "This campaign has no map to sail on."; return false; }
        if (theatre.Map.FindPlace(destinationId) is not { } destination) { problem = "Unknown destination."; return false; }
        if (destination.Kind == CampaignPlaceKind.Port && !FleetTheatre.CanDock(theatre.StationFor(nation.Id) ?? new FleetStation(nation.Id, taskForce.HomePortId), destination) &&
            destination.OwnerId != nation.Id && !IsPortOwnedByOrAllied(nation, destination))
        {
            problem = "You cannot dock at that port.";
            return false;
        }
        if (taskForce.LocationId == destinationId && taskForce.Route.Count == 0)
        {
            problem = "The task force is already there.";
            return false;
        }
        var route = FindPassableRoute(nation.Id, taskForce.LocationId, destinationId);
        if (route is null || route.Count == 0) { problem = "No passable route to the destination."; return false; }
        if (taskForce.IsMain && theatre.StationFor(nation.Id) is { Position: not FleetPosition.InTransit })
        {
            // Keep the old national fleet station in step so encounters, fuel and the legacy orders window agree.
            if (destination.Kind == CampaignPlaceKind.Port)
            {
                if (!TrySetDockOrder(nation.Id, destinationId)) { problem = "Cannot sail to that port."; return false; }
            }
            else if (!TrySetPatrolOrder(nation.Id, destinationId))
            {
                problem = "Cannot sail to that area.";
                return false;
            }
        }
        taskForce.Route = route;
        taskForce.LegMonthsRemaining = theatre.Map.FindPassage(taskForce.LocationId, route[0])?.Months ?? 1;
        taskForce.InTransit = true;
        return true;
    }

    public bool TryOrderTaskForcePatrol(NationState nation, TaskForceState taskForce, string areaId, out string? problem) =>
        TryOrderTaskForce(nation, taskForce, areaId, out problem);

    public bool TryOrderTaskForceReturn(NationState nation, TaskForceState taskForce, out string? problem) =>
        TryOrderTaskForce(nation, taskForce, taskForce.HomePortId, out problem);

    public bool TryCancelTaskForceOrder(NationState nation, TaskForceState taskForce, out string? problem)
    {
        problem = null;
        EnsureTaskForce(nation.Id);
        if (!TaskForceAtBoundary(nation) || !nation.IsHuman) { problem = "Wait for the turn boundary."; return false; }
        if (taskForce.Route.Count == 0 && !taskForce.InTransit) { problem = "The task force has no order to cancel."; return false; }
        if (taskForce.IsMain && FleetTheatre is { } theatre && theatre.StationFor(nation.Id) is { PendingOrder: not null })
        {
            TrySetFleetOrder(nation.Id, null);
        }
        taskForce.Route.Clear();
        taskForce.LegMonthsRemaining = 0;
        taskForce.InTransit = false;
        return true;
    }

    public bool SetTaskForceRole(NationState nation, TaskForceState taskForce, int role, out string? problem)
    {
        problem = null;
        EnsureTaskForce(nation.Id);
        if (!TaskForceAtBoundary(nation) || !nation.IsHuman) { problem = "Wait for the turn boundary."; return false; }
        if (role is < 0 or > 5) { problem = "Unknown role."; return false; }
        if (!TaskForces.Contains(taskForce) || taskForce.NationId != nation.Id) { problem = "Unknown task force."; return false; }
        taskForce.RoleIndex = role;
        foreach (var ship in nation.Fleet.Where(s => taskForce.ShipNames.Contains(s.Name)).ToArray())
            SetShipRole(nation, ship, role, out _);
        return true;
    }

    public bool SetTaskForceRepairPriority(NationState nation, TaskForceState taskForce, int priority, out string? problem)
    {
        problem = null;
        EnsureTaskForce(nation.Id);
        if (!TaskForceAtBoundary(nation) || !nation.IsHuman) { problem = "Wait for the turn boundary."; return false; }
        if (priority is < 0 or > 3) { problem = "Unknown repair priority."; return false; }
        if (!TaskForces.Contains(taskForce) || taskForce.NationId != nation.Id) { problem = "Unknown task force."; return false; }
        taskForce.RepairPriority = priority;
        foreach (var ship in nation.Fleet.Where(s => taskForce.ShipNames.Contains(s.Name)).ToArray())
            SetShipRepairPriority(nation, ship, priority, out _);
        return true;
    }

    private bool HasShipsForTaskForce(NationState nation, TaskForceState taskForce) =>
        nation.Fleet.Any(s => !s.IsSunk && taskForce.ShipNames.Contains(s.Name));

    private bool IsPortOwnedByOrAllied(NationState nation, CampaignPlace port)
    {
        if (port.OwnerId is null) return port.Id == $"port-{nation.Id}";
        if (port.OwnerId == nation.Id) return true;
        if (!AreAllied(nation.Id, port.OwnerId)) return false;
        return FindRelation(nation.Id, port.OwnerId) is { AtWar: false };
    }

    /// <summary>Advances routes of task forces that are not the national station fleet, then syncs the main fleets.</summary>
    private void AdvanceTaskForces(Dictionary<string, NationState> nations)
    {
        EnsureTaskForces();
        var previousLocations = TaskForces.ToDictionary(t => t.Id, t => t.LocationId, StringComparer.Ordinal);
        if (FleetTheatre is { } theatre)
        {
            foreach (var taskForce in TaskForces.Where(t => t.IsMain && nations.ContainsKey(t.NationId)).ToArray())
            {
                if (theatre.StationFor(taskForce.NationId) is { } station) ApplyStationRoute(taskForce, station);
            }
            foreach (var taskForce in TaskForces.Where(t => !t.IsMain && t.Route.Count > 0).ToArray())
            {
                if (taskForce.LegMonthsRemaining > 1)
                {
                    taskForce.LegMonthsRemaining--;
                    taskForce.InTransit = true;
                    continue;
                }
                string next = taskForce.Route[0];
                taskForce.Route.RemoveAt(0);
                taskForce.LocationId = next;
                taskForce.InTransit = taskForce.Route.Count > 0;
                if (taskForce.Route.Count > 0)
                {
                    var passage = theatre.Map.FindPassage(next, taskForce.Route[0]);
                    taskForce.LegMonthsRemaining = passage?.Months ?? 1;
                    if (theatre.Map.FindPlace(taskForce.Route[0])?.Kind == CampaignPlaceKind.SeaArea) taskForce.PatrolAreaId = taskForce.Route[0];
                }
                else
                {
                    if (theatre.Map.FindPlace(next)?.Kind == CampaignPlaceKind.SeaArea) taskForce.PatrolAreaId = next;
                    taskForce.LegMonthsRemaining = 0;
                }
            }
        }
        // Sweep and damage any minefield along the leg just completed, and remember the check so the end-of-turn
        // mine pass does not hit the same force twice in one month.
        foreach (var taskForce in TaskForces)
        {
            if (!previousLocations.TryGetValue(taskForce.Id, out string? previous) ||
                string.Equals(previous, taskForce.LocationId, StringComparison.Ordinal)) continue;
            if (Nation(taskForce.NationId) is not { } nation) continue;
            ApplyMinefieldsToTaskForce(nation, taskForce, taskForce.LocationId, previous);
            taskForce.LastMineCheckedTurn = CurrentTurn;
        }
        EnsureTaskForces();
    }

    /// <summary>
    /// Finds hostile task forces (including detached ones) sharing a sea area even when the national fleet stations
    /// are elsewhere, so detached forces fight their own meeting battles.
    /// </summary>
    private (FleetShip[] First, FleetShip[] Second)? FindTaskForceMeeting(NationState first, NationState second)
    {
        if (FleetTheatre is not { } theatre) return null;
        EnsureTaskForces();
        var firstAtSea = TaskForcesOf(first.Id).Where(t => !IsTaskForceInPort(t) &&
            theatre.Map.FindPlace(t.LocationId)?.Kind == CampaignPlaceKind.SeaArea).ToArray();
        var secondAtSea = TaskForcesOf(second.Id).Where(t => !IsTaskForceInPort(t) &&
            theatre.Map.FindPlace(t.LocationId)?.Kind == CampaignPlaceKind.SeaArea).ToArray();
        if (firstAtSea.Length == 0 || secondAtSea.Length == 0) return null;
        foreach (string location in firstAtSea.Select(t => t.LocationId).Distinct(StringComparer.Ordinal))
        {
            if (theatre.Map.FindPlace(location) is not { Kind: CampaignPlaceKind.SeaArea }) continue;
            var secondHere = secondAtSea.Where(t => t.LocationId == location).ToArray();
            if (secondHere.Length == 0) continue;
            var firstNames = firstAtSea.Where(t => t.LocationId == location).SelectMany(t => t.ShipNames).ToHashSet(StringComparer.Ordinal);
            var secondNames = secondHere.SelectMany(t => t.ShipNames).ToHashSet(StringComparer.Ordinal);
            var a = first.Fleet.Where(s => IsDeployable(s) && firstNames.Contains(s.Name)).ToArray();
            var b = second.Fleet.Where(s => IsDeployable(s) && secondNames.Contains(s.Name)).ToArray();
            if (a.Length > 0 && b.Length > 0) return (a, b);
        }
        return null;
    }

    /// <summary>Power of a task force's ships (a simple tonnage, gun and price estimate).</summary>
    public static float ShipPower(FleetShip ship) =>
        ship.Spec.Tonnage * 0.01f + ship.Spec.Guns.Count * 2f + ship.Spec.Torpedoes.Count * 0.5f +
        (ship.DesignCost ?? ship.Spec.Price) * 0.001f;

    public float TaskForcePower(TaskForceState taskForce)
    {
        var nation = Nation(taskForce.NationId);
        if (nation is not null)
            return nation.Fleet.Where(s => !s.IsSunk && taskForce.ShipNames.Contains(s.Name)).Sum(ShipPower);
        var minor = MinorNationById(taskForce.NationId);
        return minor is { IsDissolved: false } ? minor.FleetPower : 0f;
    }

    public float TaskForceTonnage(TaskForceState taskForce)
    {
        var nation = Nation(taskForce.NationId);
        if (nation is not null)
            return nation.Fleet.Where(s => !s.IsSunk && taskForce.ShipNames.Contains(s.Name)).Sum(s => s.Spec.Tonnage);
        var minor = MinorNationById(taskForce.NationId);
        return minor is { IsDissolved: false } ? minor.Ships * 1500f : 0f;
    }

    private float NationSeaPower(string nationId, string? locationId = null)
    {
        EnsureTaskForce(nationId);
        float total = 0f;
        foreach (var tf in TaskForces.Where(t => t.NationId == nationId))
        {
            if (locationId is not null) { if (tf.LocationId == locationId) total += TaskForcePower(tf); continue; }
            if (IsTaskForceAtSea(tf)) total += TaskForcePower(tf);
        }
        if (TaskForces.Any(t => t.NationId == nationId)) return total;
        var nation = Nation(nationId);
        return nation is null ? 0f : nation.Fleet.Where(IsDeployable).Sum(ShipPower);
    }

    /// <summary>Forces, tonnage and minefields at each place with activity, for the region/area panel.</summary>
    public IReadOnlyList<TaskForceAreaSummary> AreaSummaries()
    {
        EnsureTaskForces();
        var places = FleetTheatre?.Map.Places ?? Array.Empty<CampaignPlace>();
        var list = new List<TaskForceAreaSummary>();
        EnsureSubmarineLocations();
        var allSubs = Nations.SelectMany(n => n.Submarines.Where(s => !s.Mothballed && s.Condition > 0f)).ToArray();
        foreach (var place in places)
        {
            var forces = TaskForces.Where(t => t.LocationId == place.Id).ToArray();
            var fields = Minefields.Where(m => m.Active && m.LocationId == place.Id).ToArray();
            var submarines = allSubs.Where(s => s.LocationId == place.Id).ToArray();
            if (forces.Length == 0 && fields.Length == 0 && submarines.Length == 0) continue;
            list.Add(new TaskForceAreaSummary(place.Id, place.Name, forces.Sum(TaskForceTonnage), forces.Sum(TaskForcePower),
                forces, fields)
            {
                Submarines = submarines,
                SubmarineRaidingPower = submarines.Sum(s => (SubmarineClass(s.ClassId)?.RaidingPower ?? 0f) / 1_000_000f),
            });
        }
        // Locations that do not exist on the map (synthetic campaigns without a theatre) are still listed.
        foreach (var group in TaskForces.GroupBy(t => t.LocationId).Where(g => list.All(s => s.PlaceId != g.Key)))
        {
            var fields = Minefields.Where(m => m.Active && m.LocationId == group.Key).ToArray();
            list.Add(new TaskForceAreaSummary(group.Key, group.Key, group.Sum(TaskForceTonnage), group.Sum(TaskForcePower),
                group.ToArray(), fields));
        }
        return list;
    }

    public NationFleetSummary FleetSummary(NationState nation)
    {
        EnsureTaskForce(nation.Id);
        int building = nation.Fleet.Count(s => s.ImportedState is { Status: SavedVesselStatus.Building }) + nation.Shipyard.Count;
        int repairing = nation.Fleet.Count(s => s.Condition < 1f || s.ImportedState is { Status: SavedVesselStatus.Repairing });
        int refitting = nation.Fleet.Count(s => s.Refitting || s.ImportedState is { Status: SavedVesselStatus.Refitting });
        int wars = Relations.Count(r => r.AtWar && (r.NationA == nation.Id || r.NationB == nation.Id));
        int blockades = Blockades.Count(b => b.Active && (b.BlockaderId == nation.Id || b.BlockedId == nation.Id ||
            b.BlockaderAllies.Contains(nation.Id) || b.BlockedAllies.Contains(nation.Id)));
        var bd = EconomyEngine.ComputeMonthlyBreakdown(nation, Params);
        return new NationFleetSummary(
            TaskForces.Count(t => t.NationId == nation.Id), nation.Submarines.Count, building, repairing, refitting,
            nation.SubmarineOrders.Count, (float)nation.Fleet.Where(s => !s.IsSunk).Sum(s => (double)s.Spec.Tonnage),
            nation.Fleet.Where(s => !s.IsSunk).Sum(ShipPower), ShipyardSize(nation), bd.NetMonthlyIncome, wars, blockades);
    }

    /// <summary>Moves one ship from its old task force to another (convenience for the UI).</summary>
    public bool TryMoveShipToTaskForce(NationState nation, FleetShip ship, TaskForceState target, out string? problem)
    {
        problem = null;
        EnsureTaskForce(nation.Id);
        var source = TaskForces.FirstOrDefault(t => t.NationId == nation.Id && t.ShipNames.Contains(ship.Name));
        if (source is null) { problem = "The ship is not in a task force."; return false; }
        if (source == target) { problem = "The ship is already there."; return false; }
        if (!TryTransferTaskForceShips(nation, source, target, new[] { ship.Name }, out problem)) return false;
        return true;
    }
}
