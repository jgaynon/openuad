using OpenUad.Core.Battle;

namespace OpenUad.Core;

/// <summary>Fuel for fleets OpenUAD built itself, which move between the theatre's places rather than along saved paths.</summary>
public sealed partial class CampaignSimulation
{
    private const double EarthRadiusKm = 6371.0;

    /// <summary>Marks each nation whose theatre fleet is away from port, for its ships' upkeep.</summary>
    internal void UpdateOwnFleetsAtSea()
    {
        foreach (var nation in Nations)
            nation.OwnFleetAtSea = FleetTheatre?.StationFor(nation.Id) is { Position: not FleetPosition.HomePort };
    }

    /// <summary>
    /// Fills every ship of the nation's own fleet that has a range. This runs in any port the fleet can dock at, as the
    /// original refuels ships in every port their nation holds; the theatre's ports have no capacity limit.
    /// </summary>
    private static void RefuelStationFleet(NationState nation)
    {
        for (int i = 0; i < nation.Fleet.Count; i++)
            if (nation.Fleet[i] is { IsSunk: false, ImportedState: null, RangeKm: > 0, Fuel: < 100f } ship)
                nation.Fleet[i] = ship with { Fuel = 100f };
    }

    /// <summary>
    /// The km a station sails this month: the passage it is on, by great circle (through its bend, if any), spread
    /// evenly over the passage's months. Null when it is not moving.
    /// </summary>
    internal static double? StationLegKm(CampaignMap map, FleetStation station)
    {
        if (station.Route is not { } route || station.LocationId is not { } from) return null;
        string? to = route.NextLocationId ?? map.FindRoute(from, route.DestinationId, route.WaypointId)?.Legs[0].ToId;
        if (to is null || map.FindPassage(from, to) is not { Months: > 0 } passage ||
            map.FindPlace(from) is not { } a || map.FindPlace(to) is not { } b)
            return null;
        double km = passage.Bend is { } bend
            ? GreatCircleKm(a.Longitude, a.Latitude, bend.Longitude, bend.Latitude) + GreatCircleKm(bend.Longitude, bend.Latitude, b.Longitude, b.Latitude)
            : GreatCircleKm(a.Longitude, a.Latitude, b.Longitude, b.Latitude);
        return km / passage.Months;
    }

    internal static double GreatCircleKm(double lon1, double lat1, double lon2, double lat2)
    {
        double rad = Math.PI / 180.0, dLat = (lat2 - lat1) * rad, dLon = (lon2 - lon1) * rad;
        double h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
            Math.Cos(lat1 * rad) * Math.Cos(lat2 * rad) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadiusKm * Math.Asin(Math.Min(1.0, Math.Sqrt(h)));
    }

    /// <summary>Burns a month's movement fuel, as for imported task forces, for each of the nation's ships with a range.</summary>
    private void BurnStationFuel(NationState nation, double km)
    {
        double zoneRadius = Params.GetFloat("denial_zone_radius_min", 100f);
        for (int i = 0; i < nation.Fleet.Count; i++)
        {
            if (nation.Fleet[i] is not { IsSunk: false, ImportedState: null, RangeKm: int range } ship || range <= 0 || ship.Fuel <= 0f)
                continue;
            double roll = NextCampaignInt(1_000_001) / 1_000_000.0;
            nation.Fleet[i] = ship with { Fuel = CampaignFuel.MovementFuel(ship.Fuel, km, zoneRadius, roll, range, Params) };
        }
    }
}
