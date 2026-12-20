namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    private static bool UsesPortRoom(SavedVesselStatus status) => status is SavedVesselStatus.InPort or
        SavedVesselStatus.Repairing or SavedVesselStatus.Commissioning or SavedVesselStatus.LowCrew;

    private static float PortWeight(Battle.FleetShip ship) => ship.ImportedState?.ConstructionDisplacement ?? ship.Spec.Tonnage;

    /// <summary>Refuels imported ships lying in ports of provinces their nation holds.</summary>
    private void ReplenishImportedFuelInPorts()
    {
        if (ImportedPorts.Count == 0) return;
        var inPort = Nations.SelectMany(n => n.Fleet)
            .Where(s => !s.IsSunk && s.ImportedState is { Port: not null } state && UsesPortRoom(state.Status))
            .ToLookup(s => s.ImportedState!.Port!, StringComparer.Ordinal);
        foreach (var nation in Nations)
        {
            if (nation.ImportedEconomy is not { } economy) continue;
            var held = Provinces.Where(p => p.ControllerId == nation.Id).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            var free = ImportedPorts
                .Where(p => p.EffectiveCapacity is int && p.ProvinceId is { } province && held.Contains(province))
                .ToDictionary(p => p.Id, p => p.EffectiveCapacity!.Value - inPort[p.Id].Sum(PortWeight), StringComparer.Ordinal);
            for (int i = 0; i < nation.Fleet.Count; i++)
            {
                var ship = nation.Fleet[i];
                if (ship.IsSunk || ship.ImportedState is not { Port: { } port, Fuel: float fuel } state ||
                    !UsesPortRoom(state.Status) || fuel >= 100f || !free.TryGetValue(port, out float room)) continue;
                float refuelled = CampaignFuel.PortRefuel(fuel, PortWeight(ship), state.FuelTechFactor ?? 1f, room,
                    economy.TransportCapacityRatio, !nation.IsHuman, Params, out float replenished);
                nation.Fleet[i] = ship with { ImportedState = state with { Fuel = refuelled, FuelReplenished = replenished } };
            }
        }
    }

    /// <summary>
    /// Task forces at sea draw fuel from their nation's nearest held port, placed at the centre of its sea area, by
    /// the port arithmetic scaled by <see cref="CampaignFuel.SeaModifier"/>. The port's free room is its capacity
    /// less the weight of every ship assigned to it.
    /// </summary>
    private void ReplenishImportedFuelAtSea()
    {
        if (ImportedTaskForces.Count == 0 || ImportedPorts.Count == 0) return;
        var centres = ImportedSeaAreas.Where(a => a.VirtualCenter is not null)
            .ToDictionary(a => a.Id, a => a.VirtualCenter!, StringComparer.Ordinal);
        var assigned = Nations.SelectMany(n => n.Fleet)
            .Where(s => !s.IsSunk && s.ImportedState is { Port: not null } state &&
                state.Status is not (SavedVesselStatus.Sunk or SavedVesselStatus.Scrapped or SavedVesselStatus.Removed))
            .ToLookup(s => s.ImportedState!.Port!, StringComparer.Ordinal);
        var ships = new Dictionary<string, (NationState Nation, int Index)>(StringComparer.Ordinal);
        foreach (var nation in Nations)
            for (int i = 0; i < nation.Fleet.Count; i++)
                if (nation.Fleet[i].ImportedState?.VesselId is { } id) ships.TryAdd(id, (nation, i));
        foreach (var force in ImportedTaskForces)
        {
            if (force.Position is not { } position ||
                Nations.FirstOrDefault(n => n.Id == force.Nation) is not { ImportedEconomy: { } economy } owner) continue;
            var held = Provinces.Where(p => p.ControllerId == owner.Id).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            var nearest = ImportedPorts
                .Where(p => p.EffectiveCapacity is int && p.ProvinceId is { } province && held.Contains(province) &&
                    p.SeaAreaId is { } area && centres.ContainsKey(area))
                .Select(p => (Port: p, Distance: Distance(centres[p.SeaAreaId!], position)))
                .OrderBy(p => p.Distance).ThenBy(p => p.Port.Id, StringComparer.Ordinal).FirstOrDefault();
            if (nearest.Port is null) continue;
            float room = nearest.Port.EffectiveCapacity!.Value - assigned[nearest.Port.Id].Sum(PortWeight);
            float modifier = CampaignFuel.SeaModifier(nearest.Distance, economy.TransportCapacityRatio, !owner.IsHuman, Params);
            foreach (string id in force.VesselIds)
            {
                if (!ships.TryGetValue(id, out var at) || at.Nation != owner) continue;
                var ship = owner.Fleet[at.Index];
                if (ship.IsSunk || ship.ImportedState is not { Fuel: float fuel } state || fuel >= 100f) continue;
                float refuelled = CampaignFuel.PortRefuel(fuel, PortWeight(ship), state.FuelTechFactor ?? 1f, room,
                    economy.TransportCapacityRatio, !owner.IsHuman, Params, out float replenished, modifier);
                owner.Fleet[at.Index] = ship with { ImportedState = state with { Fuel = refuelled, FuelReplenished = replenished } };
            }
        }

        static double Distance(CampaignWorldPoint a, CampaignWorldPoint b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }

    /// <summary>
    /// Records on every imported ship assigned to a port how over-full that port is: the tonnage of all ships
    /// assigned to it, other than those at sea or gone, against its capacity.
    /// </summary>
    internal void UpdateImportedPortFullness()
    {
        var assigned = Nations.SelectMany(n => n.Fleet)
            .Where(s => !s.IsSunk && s.ImportedState is { Port: not null } state && state.Status is not
                (SavedVesselStatus.AtSea or SavedVesselStatus.Sunk or SavedVesselStatus.Scrapped or SavedVesselStatus.Removed))
            .ToLookup(s => s.ImportedState!.Port!, StringComparer.Ordinal);
        var fullness = ImportedPorts.Where(p => p.EffectiveCapacity is int)
            .ToDictionary(p => p.Id, p => CampaignFuel.PortFullness(assigned[p.Id].Sum(PortWeight), p.EffectiveCapacity!.Value, Params),
                StringComparer.Ordinal);
        foreach (var nation in Nations)
            for (int i = 0; i < nation.Fleet.Count; i++)
            {
                var ship = nation.Fleet[i];
                if (ship.ImportedState is not { } state) continue;
                float? value = !ship.IsSunk && state.Port is { } port && fullness.TryGetValue(port, out float f) &&
                    state.Status is not (SavedVesselStatus.AtSea or SavedVesselStatus.Sunk or SavedVesselStatus.Scrapped or SavedVesselStatus.Removed)
                    ? f : null;
                if (value != state.PortFullness) nation.Fleet[i] = ship with { ImportedState = state with { PortFullness = value } };
            }
    }
}
