namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    private void AdvanceImportedTaskForcePaths()
    {
        if (ImportedTaskForces.Count == 0) return;
        var previous = ImportedTaskForces.ToArray();
        var forces = new SavedTaskForce[ImportedTaskForces.Count];
        for (int i = 0; i < forces.Length; i++)
        {
            var force = ImportedTaskForces[i];
            // The saved route already contains the monthly movement points.
            // Battle handling, path recalculation and arrival are separate operations.
            forces[i] = !force.PathInvalid && force.PendingBattleTurn != CurrentTurn &&
                force.VesselIds.Count > 0 && force.PathIndex >= 0 && force.PathIndex < force.Path.Count - 1
                ? force with { PathIndex = force.PathIndex + 1, Position = force.Path[force.PathIndex + 1] }
                : force;
        }
        ImportedTaskForces = forces;
        BurnImportedTaskForceFuel(ImportedTaskForces, previous);
        DockArrivedTaskForces(previous);
        ReplenishImportedFuelAtSea();
    }

    /// <summary>
    /// A force that has just sailed the last step of its route to a destination port puts its ships into that port
    /// (status in port, located in the port's sea area, no task force) and is dissolved. Forces ending at a point at
    /// sea stay where they are.
    /// </summary>
    private void DockArrivedTaskForces(SavedTaskForce[] previous)
    {
        var ports = ImportedPorts.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var remaining = new List<SavedTaskForce>(ImportedTaskForces.Count);
        for (int f = 0; f < ImportedTaskForces.Count; f++)
        {
            var force = ImportedTaskForces[f];
            bool arrived = force.PathIndex != previous[f].PathIndex && force.PathIndex == force.Path.Count - 1 &&
                !string.IsNullOrEmpty(force.Destination) && ports.ContainsKey(force.Destination);
            if (!arrived)
            {
                remaining.Add(force);
                continue;
            }
            // The force dissolves on arrival even if its nation is no longer in the campaign.
            if (Nations.FirstOrDefault(n => n.Id == force.Nation) is not { } owner) continue;
            var port = ports[force.Destination!];
            var members = force.VesselIds.ToHashSet(StringComparer.Ordinal);
            for (int i = 0; i < owner.Fleet.Count; i++)
            {
                var ship = owner.Fleet[i];
                if (ship.IsSunk || ship.ImportedState is not { VesselId: { } id } state || !members.Contains(id)) continue;
                owner.Fleet[i] = ship with { ImportedState = state with
                {
                    Status = SavedVesselStatus.InPort, Port = port.Id, Location = port.SeaAreaId ?? state.Location,
                    TaskForceId = Guid.Empty.ToString(),
                } };
            }
        }
        ImportedTaskForces = remaining.ToArray();
    }

    /// <summary>
    /// Every moving force with a route of two or more points burns fuel for the step it sailed (none if it held) and for
    /// its zone. The zone radius is taken at <c>denial_zone_radius_min</c> (fallback 100): the original widens it with
    /// the force's power projection, which the shipped scaling keeps within a few km of the minimum.
    /// </summary>
    private void BurnImportedTaskForceFuel(IReadOnlyList<SavedTaskForce> forces, SavedTaskForce[] previous)
    {
        double zoneRadius = Params.GetFloat("denial_zone_radius_min", 100f);
        var ships = new Dictionary<string, (NationState Nation, int Index)>(StringComparer.Ordinal);
        foreach (var nation in Nations)
            for (int i = 0; i < nation.Fleet.Count; i++)
                if (nation.Fleet[i].ImportedState?.VesselId is { } id) ships.TryAdd(id, (nation, i));
        for (int f = 0; f < forces.Count; f++)
        {
            var force = forces[f];
            // As with advancing, a force whose route failed or that waits on a battle does not move this turn.
            if (force.Path.Count < 2 || force.PathInvalid || force.PendingBattleTurn == CurrentTurn) continue;
            double distance = force.PathIndex != previous[f].PathIndex && force.PathIndex > 0
                ? CampaignFuel.StepDistanceKm(force.Path[force.PathIndex - 1], force.Path[force.PathIndex]) : 0;
            foreach (string id in force.VesselIds)
            {
                if (!ships.TryGetValue(id, out var at)) continue;
                var ship = at.Nation.Fleet[at.Index];
                if (ship.IsSunk || ship.ImportedState is not { Fuel: float fuel, RangeKm: int range } state || range <= 0 ||
                    fuel <= 0f) continue;
                double roll = NextCampaignInt(1_000_001) / 1_000_000.0;
                at.Nation.Fleet[at.Index] = ship with { ImportedState = state with
                    { Fuel = CampaignFuel.MovementFuel(fuel, distance, zoneRadius, roll, range, Params) } };
            }
        }
    }
}
