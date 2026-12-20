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
}
