namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    /// <summary>
    /// Monthly map-unit step for a new imported task force order: 12 units, about 2,404 km at 200.375 km per unit.
    /// (The median saved route step across the 1900 saves is 12.2 to 12.4 units, p90 16.3.)
    /// </summary>
    public const double ImportedOrderMonthlyStepUnits = 12.0;

    /// <summary>
    /// Orders an imported task force to a port or sea area. Returns null when the route was set, otherwise the reason
    /// it was refused. The original's route finding needs its navigation mesh, which OpenUAD does not import, so the
    /// new route is a straight series of monthly points from the force's current position to the destination sea
    /// area's saved centre; the force then sails, burns fuel and docks (at a port) exactly like a saved route.
    /// </summary>
    public string? OrderImportedTaskForce(string forceId, string destinationId)
    {
        if (!IsAtTurnBoundary) return "Finish the turn or battle before ordering task forces.";
        int index = -1;
        for (int i = 0; i < ImportedTaskForces.Count; i++)
            if (ImportedTaskForces[i].Id == forceId) { index = i; break; }
        if (index < 0) return "That task force is no longer in the campaign.";
        var force = ImportedTaskForces[index];
        if (force.VesselIds.Count == 0) return "That task force has no ships.";
        if (force.PendingBattleTurn == CurrentTurn) return "That task force is waiting on a battle this turn.";
        if (ResolveImportedDestination(destinationId) is not { } destination)
            return "That destination has no charted position.";
        CampaignWorldPoint? origin = force.Path.Count > 0 && force.PathIndex >= 0 && force.PathIndex < force.Path.Count
            ? force.Path[force.PathIndex]
            : force.Position;
        if (origin is not { } from) return "That task force has no known position.";

        double dx = destination.Point.X - from.X, dz = destination.Point.Z - from.Z, dy = destination.Point.Y - from.Y;
        // The map wraps at 100 units to either side of the origin, as the fuel distance rule does.
        if (dx > 100) dx -= 200; else if (dx < -100) dx += 200;
        double distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        int months = Math.Max(1, (int)Math.Ceiling(distance / ImportedOrderMonthlyStepUnits));
        var path = new List<CampaignWorldPoint>(months + 1);
        for (int step = 0; step <= months; step++)
        {
            double share = step / (double)months;
            path.Add(new CampaignWorldPoint(
                WrapImportedMapX(from.X + (float)(dx * share)),
                from.Y + (float)(dy * share),
                from.Z + (float)(dz * share)));
        }
        var ordered = force with
        {
            Path = path,
            FullPath = path,
            PathIndex = 0,
            Position = path[0],
            Destination = destination.PortId ?? destinationId,
            PathInvalid = false,
            PendingBattleTurn = 0,
        };
        var forces = ImportedTaskForces.ToArray();
        forces[index] = ordered;
        ImportedTaskForces = forces;
        return null;
    }

    /// <summary>Whether a port or sea area has the saved charted centre an imported movement order needs.</summary>
    public bool IsChartedImportedDestination(string destinationId) => ResolveImportedDestination(destinationId) is not null;

    private (CampaignWorldPoint Point, string? PortId)? ResolveImportedDestination(string destinationId)
    {
        string? portId = null;
        CampaignWorldPoint? centre;
        var port = ImportedPorts.FirstOrDefault(p => p.Id == destinationId);
        if (port is not null)
        {
            portId = port.Id;
            string? areaId = port.SeaAreaId;
            if (string.IsNullOrEmpty(areaId) && port.ProvinceId is { Length: > 0 } province)
                areaId = ImportedSeaAreas.FirstOrDefault(a => a.ProvinceIds.Contains(province))?.Id;
            centre = ImportedSeaAreas.FirstOrDefault(a => a.Id == areaId)?.VirtualCenter;
        }
        else
        {
            centre = ImportedSeaAreas.FirstOrDefault(a => a.Id == destinationId)?.VirtualCenter;
        }
        // A centre at the map origin is a placeholder (recorded saves have no area centres before any task force exists).
        if (centre is not { } point || (Math.Abs(point.X) < 0.01 && Math.Abs(point.Z) < 0.01)) return null;
        return (point, portId);
    }

    private static float WrapImportedMapX(float x)
    {
        float wrapped = (x + 100f) % 200f;
        if (wrapped < 0f) wrapped += 200f;
        return wrapped - 100f;
    }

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
