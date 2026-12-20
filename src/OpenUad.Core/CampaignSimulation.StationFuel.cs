using OpenUad.Core.Battle;

namespace OpenUad.Core;

/// <summary>Fuel for fleets OpenUAD built itself, which move between the theatre's places rather than along saved paths.</summary>
public sealed partial class CampaignSimulation
{
    private const double EarthRadiusKm = 6371.0;

    /// <summary>
    /// Capacity, in tons, of theatre ports that have one, by place id. Ports without an entry have room for any fleet.
    /// Derived from game data by the client (see <see cref="CampaignFactory.TheatrePortCapacities"/>) and not saved.
    /// </summary>
    public IReadOnlyDictionary<string, int> TheatrePortCapacities
    {
        get => _theatrePortCapacities;
        set
        {
            _theatrePortCapacities = value;
            UpdateOwnFleetsAtSea();
        }
    }
    private IReadOnlyDictionary<string, int> _theatrePortCapacities = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>
    /// Marks each nation whose theatre fleet is away from port, and how over-full the port is for a fleet lying in one,
    /// for its ships' upkeep.
    /// </summary>
    internal void UpdateOwnFleetsAtSea()
    {
        foreach (var nation in Nations)
        {
            var station = FleetTheatre?.StationFor(nation.Id);
            nation.OwnFleetAtSea = station is { Position: not FleetPosition.HomePort };
            nation.OwnPortFullness = station is { Position: FleetPosition.HomePort, LocationId: { } port } &&
                _theatrePortCapacities.TryGetValue(port, out int capacity)
                ? CampaignFuel.PortFullness(TheatrePortWeight(port), capacity, Params) : 0f;
        }
    }

    /// <summary>The tonnage of the own ships of every fleet lying in a theatre port.</summary>
    private float TheatrePortWeight(string portId)
    {
        if (FleetTheatre is not { } theatre) return 0f;
        float weight = 0f;
        foreach (var station in theatre.Stations)
        {
            if (station is not { Position: FleetPosition.HomePort } || station.LocationId != portId ||
                Nations.Find(n => n.Id == station.NationId) is not { } nation) continue;
            foreach (var ship in nation.Fleet)
                if (!ship.IsSunk && ship.ImportedState is null) weight += ship.Spec.Tonnage;
        }
        return weight;
    }

    /// <summary>A theatre port's free room in tons, or no limit for a port without a capacity.</summary>
    private float TheatrePortRoom(string portId) =>
        _theatrePortCapacities.TryGetValue(portId, out int capacity) ? capacity - TheatrePortWeight(portId) : float.MaxValue;

    /// <summary>
    /// Refuels the ships of a fleet lying in port, as imported ships refuel in port: a full load when the port's free
    /// room covers it, otherwise 25 points. This runs in any port the fleet can dock at, as the original refuels ships
    /// in every port their nation holds. A port without a capacity always has room.
    /// </summary>
    private void RefuelStationFleet(NationState nation, FleetStation station, float room)
    {
        if (station.LocationId is not { } port) return;
        bool unlimited = !_theatrePortCapacities.ContainsKey(port);
        float transport = Math.Clamp(nation.TransportCapacity / 100f, 0f, 1f);
        for (int i = 0; i < nation.Fleet.Count; i++)
            if (nation.Fleet[i] is { IsSunk: false, ImportedState: null, RangeKm: > 0, Fuel: < 100f } ship)
                nation.Fleet[i] = ship with
                {
                    Fuel = unlimited ? 100f : CampaignFuel.PortRefuel(ship.Fuel, ship.Spec.Tonnage, ship.Blueprint?.Tech.FuelWeight ?? 1f, room,
                        transport, !nation.IsHuman, Params, out _),
                };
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

    /// <summary>The length of one map unit in km, as the original measures distances (its 200-unit width round the world).</summary>
    private const double KmPerMapUnit = 200.375;

    /// <summary>
    /// Refuelling at sea, as for imported task forces: the nearest port the fleet can dock at (by great circle from
    /// its current place; ties by id) supplies it at <see cref="CampaignFuel.SeaModifier"/> of a port's rate, falling
    /// with distance in map units. The supply is limited by that port's free room, if it has a capacity.
    /// </summary>
    private void RefuelStationAtSea(FleetTheatre theatre, NationState nation, FleetStation station)
    {
        if (station.LocationId is not { } locationId || theatre.Map.FindPlace(locationId) is not { } here) return;
        if (!nation.Fleet.Any(s => s is { IsSunk: false, ImportedState: null, RangeKm: > 0, Fuel: < 100f })) return;
        var nearest = theatre.Map.Places
            .Where(p => FleetTheatre.CanDock(station, p))
            .Select(p => (Port: p, Km: GreatCircleKm(here.Longitude, here.Latitude, p.Longitude, p.Latitude)))
            .OrderBy(p => p.Km).ThenBy(p => p.Port.Id, StringComparer.Ordinal).FirstOrDefault();
        if (nearest.Port is null) return;
        float transport = Math.Clamp(nation.TransportCapacity / 100f, 0f, 1f);
        float room = TheatrePortRoom(nearest.Port.Id);
        float modifier = CampaignFuel.SeaModifier(nearest.Km / KmPerMapUnit, transport, !nation.IsHuman, Params);
        for (int i = 0; i < nation.Fleet.Count; i++)
        {
            if (nation.Fleet[i] is not { IsSunk: false, ImportedState: null, RangeKm: > 0, Fuel: < 100f } ship) continue;
            float refuelled = CampaignFuel.PortRefuel(ship.Fuel, ship.Spec.Tonnage, ship.Blueprint?.Tech.FuelWeight ?? 1f,
                room, transport, !nation.IsHuman, Params, out _, modifier);
            nation.Fleet[i] = ship with { Fuel = refuelled };
        }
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
