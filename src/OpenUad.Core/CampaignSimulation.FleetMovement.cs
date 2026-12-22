namespace OpenUad.Core;

public enum FleetPosition { HomePort, PatrolArea, InTransit }
public enum FleetOrder { Patrol, ReturnToPort }

/// <summary>The destination and, while crossing a passage, the next waypoint and time remaining.</summary>
public sealed record FleetRoute(string DestinationId, string? NextLocationId = null, int RemainingLegMonths = 0,
    string? WaypointId = null);

/// <summary>One nation's fleet and its movement state.</summary>
public sealed record FleetStation(
    string NationId, string HomePort, FleetPosition Position = FleetPosition.HomePort, FleetOrder? PendingOrder = null)
{
    public string? HomePortId { get; init; }
    public string? PatrolAreaId { get; init; }
    public string? LocationId { get; init; }
    public FleetRoute? Route { get; init; }
}

public sealed class FleetTheatre
{
    private readonly FleetStation[] _stations;
    public CampaignMap Map { get; }
    public string PatrolArea => Map.Places.First(place => place.Kind == CampaignPlaceKind.SeaArea).Name;
    public IReadOnlyList<FleetStation> Stations { get; }

    internal FleetTheatre(CampaignMap map, FleetStation[] stations)
    {
        Map = map;
        _stations = stations;
        Stations = Array.AsReadOnly(stations);
    }

    public FleetStation? StationFor(string nationId) => Array.Find(_stations, station => station.NationId == nationId);

    public string? PortOwner(CampaignPlace port) =>
        port.OwnerId ?? Array.Find(_stations, station => station.HomePortId == port.Id)?.NationId;

    internal static bool CanDock(FleetStation station, CampaignPlace port) =>
        port.Kind == CampaignPlaceKind.Port &&
        (port.OwnerId is { } owner ? owner == station.NationId : port.Id == station.HomePortId);

    public SeaRoute? RemainingRoute(FleetStation station)
    {
        if (station.Route is not { } route) return null;
        var remaining = Map.FindRoute(route.NextLocationId ?? station.LocationId!, route.DestinationId, route.WaypointId);
        if (remaining is null || route.NextLocationId is not { } next) return remaining;
        var underway = Map.FindPassage(station.LocationId!, next)! with { Months = route.RemainingLegMonths };
        return new SeaRoute(Array.AsReadOnly(remaining.Legs.Prepend(underway).ToArray()), remaining.Months + underway.Months);
    }

    internal bool CanMeet(string first, string second) =>
        StationFor(first) is { Position: FleetPosition.PatrolArea } a &&
        StationFor(second) is { Position: FleetPosition.PatrolArea } b && a.LocationId == b.LocationId;

    internal void Update(FleetStation station)
    {
        int index = Array.FindIndex(_stations, existing => existing.NationId == station.NationId);
        _stations[index] = station;
    }
}

public sealed partial class CampaignSimulation
{
    private const int RivalResponseMonths = 3;

    public FleetTheatre? FleetTheatre { get; private set; }

    /// <summary>Creates a theatre from the original single-area format, including saved positions and orders.</summary>
    public void ConfigureFleetTheatre(string patrolArea, IEnumerable<FleetStation> stations)
    {
        var legacy = stations.ToArray();
        if (string.IsNullOrWhiteSpace(patrolArea) || legacy.Any(s => s is null || s.Position == FleetPosition.InTransit ||
            !Enum.IsDefined(s.Position) || (s.PendingOrder is { } order && (!Enum.IsDefined(order) ||
                (order == FleetOrder.Patrol) == (s.Position == FleetPosition.PatrolArea)))))
            throw new ArgumentException("The single-area fleet state is invalid.", nameof(stations));

        bool isNorthSea = patrolArea == "North Sea" && legacy.Length == 2 &&
            legacy.Count(s => s.HomePort == "Western port") == 1 && legacy.Count(s => s.HomePort == "Eastern port") == 1;
        string seaId = isNorthSea ? NorthSeaCampaignMap.NorthSea : "patrol";
        var migrated = legacy.Select(s =>
        {
            string home = isNorthSea
                ? (s.HomePort == "Western port" ? NorthSeaCampaignMap.WesternPort : NorthSeaCampaignMap.EasternPort)
                : $"port-{s.NationId}";
            return s with
            {
                HomePortId = home,
                PatrolAreaId = seaId,
                LocationId = s.Position == FleetPosition.HomePort ? home : seaId,
                Route = s.PendingOrder is { } order ? new FleetRoute(order == FleetOrder.Patrol ? seaId : home) : null,
            };
        }).ToArray();
        var map = isNorthSea ? NorthSeaCampaignMap.Create() : new CampaignMap(
            migrated.Select((s, i) => new CampaignPlace(s.HomePortId!, s.HomePort, CampaignPlaceKind.Port, i * 6d / migrated.Length - 3d, -3))
                .Append(new CampaignPlace(seaId, patrolArea, CampaignPlaceKind.SeaArea, 0, 1)),
            migrated.Select(s => new SeaPassage(s.HomePortId!, seaId, 1)));
        ConfigureFleetTheatre(map, migrated);
    }

    /// <summary>Enables movement for the given fleets. Campaigns without a theatre keep the existing encounter rules.</summary>
    public void ConfigureFleetTheatre(CampaignMap map, IEnumerable<FleetStation> stations)
    {
        if (!IsAtTurnBoundary || FleetTheatre is not null)
            throw new InvalidOperationException("Set up a fleet theatre once, between turns.");
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        var nationIds = Nations.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var fleetStations = stations.ToArray();
        if (fleetStations.Length < 2 || fleetStations.Any(station => station is null || !nationIds.Contains(station.NationId) ||
            !assigned.Add(station.NationId) || !ValidStation(map, station)))
            throw new ArgumentException("Assign each fleet to a known nation, home port and patrol area, with a valid location and route.", nameof(stations));
        FleetTheatre = new FleetTheatre(map, fleetStations);
        UpdateOwnFleetsAtSea();
    }

    private static bool ValidStation(CampaignMap map, FleetStation station)
    {
        if (station.HomePortId is not { } homeId || map.FindPlace(homeId) is not { Kind: CampaignPlaceKind.Port } home ||
            home.Name != station.HomePort || !FleetTheatre.CanDock(station, home) || station.PatrolAreaId is not { } patrolId ||
            map.FindPlace(patrolId)?.Kind != CampaignPlaceKind.SeaArea || map.FindRoute(homeId, patrolId) is null ||
            station.LocationId is not { } location || map.FindPlace(location) is not { } place ||
            (place.Kind == CampaignPlaceKind.Port && !FleetTheatre.CanDock(station, place)) || !Enum.IsDefined(station.Position) ||
            (station.Position != FleetPosition.InTransit && station.Position != PositionAt(place)))
            return false;
        if (station.Route is not { } route)
            return station.Position != FleetPosition.InTransit && station.PendingOrder is null;

        if (route.DestinationId is null || route.DestinationId == location || route.WaypointId == location ||
            map.FindPlace(route.DestinationId) is not { } destination ||
            (destination.Kind == CampaignPlaceKind.Port && !FleetTheatre.CanDock(station, destination)) ||
            station.PendingOrder != OrderFor(destination))
            return false;

        if (route.NextLocationId is not { } next)
            return route.RemainingLegMonths == 0 && map.FindRoute(location, destination.Id, route.WaypointId) is not null &&
                (station.Position != FleetPosition.InTransit || place.Kind == CampaignPlaceKind.SeaArea);
        return station.Position == FleetPosition.InTransit &&
            map.FindPassage(location, next) is { } passage &&
            route.RemainingLegMonths > 0 && route.RemainingLegMonths < passage.Months &&
            (next != destination.Id || route.WaypointId is null) &&
            map.FindRoute(next, destination.Id, route.WaypointId) is not null &&
            (next == destination.Id || map.FindPlace(next)?.Kind == CampaignPlaceKind.SeaArea);
    }

    public bool CanSetFleetOrder(string nationId, FleetOrder? order) =>
        FleetTheatre?.StationFor(nationId) is { } station && order switch
        {
            null => IsAtTurnBoundary && station.Position != FleetPosition.InTransit && station.Route is not null &&
                Nations.Find(n => n.Id == nationId) is { IsHuman: true },
            FleetOrder.Patrol => CanSetPatrolOrder(nationId, station.PatrolAreaId!),
            FleetOrder.ReturnToPort => CanRouteTo(nationId, station.HomePortId!),
            _ => false,
        };

    public bool CanSetPatrolOrder(string nationId, string areaId, string? waypointId = null) =>
        FleetTheatre?.Map.FindPlace(areaId)?.Kind == CampaignPlaceKind.SeaArea && CanRouteTo(nationId, areaId, waypointId);

    public bool CanDockAt(string nationId, string portId) =>
        FleetTheatre is { } theatre && theatre.StationFor(nationId) is { } station &&
        theatre.Map.FindPlace(portId) is { } port && FleetTheatre.CanDock(station, port);

    public bool CanSetDockOrder(string nationId, string portId, string? waypointId = null) =>
        CanDockAt(nationId, portId) && CanRouteTo(nationId, portId, waypointId);

    public bool TrySetDockOrder(string nationId, string portId, string? waypointId = null)
    {
        if (!CanSetDockOrder(nationId, portId, waypointId)) return false;
        SetDestination(nationId, portId, waypointId);
        return true;
    }

    /// <summary>Queues an AI station's route directly (used by AI task-force deployment instead of the legacy routine).</summary>
    private bool TrySetAiStationOrder(string nationId, string destinationId)
    {
        if (!IsAtTurnBoundary || FleetTheatre is not { } theatre ||
            theatre.StationFor(nationId) is not { Position: not FleetPosition.InTransit } station ||
            station.LocationId == destinationId) return false;
        var destination = theatre.Map.FindPlace(destinationId);
        if (destination is null) return false;
        if (destination.Kind == CampaignPlaceKind.Port && !FleetTheatre.CanDock(station, destination)) return false;
        if (theatre.Map.FindRoute(station.LocationId!, destinationId) is null) return false;
        SetDestination(nationId, destinationId);
        return true;
    }

    private bool CanRouteTo(string nationId, string destinationId, string? waypointId = null)
    {
        if (!IsAtTurnBoundary || FleetTheatre is not { } theatre ||
            theatre.StationFor(nationId) is not { Position: not FleetPosition.InTransit } station ||
            Nations.Find(n => n.Id == nationId) is not { IsHuman: true } nation ||
            station.LocationId == destinationId || (waypointId is not null && station.LocationId == waypointId) ||
            (station.Route is { } queued && queued.DestinationId == destinationId && queued.WaypointId == waypointId))
            return false;
        return (CanDockAt(nationId, destinationId) || HasReadyShips(nation)) &&
            theatre.Map.FindRoute(station.LocationId!, destinationId, waypointId) is not null;
    }

    public bool TrySetPatrolOrder(string nationId, string areaId, string? waypointId = null)
    {
        if (!CanSetPatrolOrder(nationId, areaId, waypointId)) return false;
        SetDestination(nationId, areaId, waypointId);
        return true;
    }

    /// <summary>Queues a default patrol or return to port. Null cancels a departure that has not begun.</summary>
    public bool TrySetFleetOrder(string nationId, FleetOrder? order)
    {
        if (!CanSetFleetOrder(nationId, order)) return false;
        var station = FleetTheatre!.StationFor(nationId)!;
        SetDestination(nationId, order switch
        {
            FleetOrder.Patrol => station.PatrolAreaId,
            FleetOrder.ReturnToPort => station.HomePortId,
            _ => null,
        });
        return true;
    }

    private void SetDestination(string nationId, string? destination, string? waypointId = null)
    {
        var theatre = FleetTheatre!;
        var station = theatre.StationFor(nationId)!;
        theatre.Update(destination is null
            ? station with { Route = null, PendingOrder = null }
            : Queue(station, theatre.Map.FindPlace(destination)!, waypointId));
    }

    private static FleetStation Queue(FleetStation station, CampaignPlace destination, string? waypointId = null) =>
        station with { Route = new FleetRoute(destination.Id, WaypointId: waypointId), PendingOrder = OrderFor(destination) };

    private void AdvanceFleetOrders(Dictionary<string, NationState> nations)
    {
        if (FleetTheatre is not { } theatre) return;
        // Every rival responds to the same positions at the start of the month.
        var stations = theatre.Stations.ToDictionary(station => station.NationId, StringComparer.Ordinal);
        // Ships in port (home or another the nation may dock at) refuel before any fleet moves, so every fleet sees
        // the ports as they stood at the start of the month.
        var rooms = stations.Values.Where(s => s is { Position: FleetPosition.HomePort, LocationId: not null })
            .Select(s => s.LocationId!).Distinct(StringComparer.Ordinal)
            .ToDictionary(port => port, TheatrePortRoom, StringComparer.Ordinal);
        foreach (var station in stations.Values)
            if (station.Position == FleetPosition.HomePort && nations.TryGetValue(station.NationId, out var docked))
                RefuelStationFleet(docked, station, rooms[station.LocationId!]);
        foreach (var station in stations.Values)
        {
            if (!nations.TryGetValue(station.NationId, out var nation)) continue;
            var moving = station;
            if (station.Position != FleetPosition.InTransit)
            {
                bool ready = HasReadyShips(nation);
                if (!nation.IsHuman && station.Route is null)
                {
                    string goal = RivalDestination(theatre.Map, station, ready, nations, stations);
                    if (goal == station.LocationId) continue;
                    moving = Queue(station, theatre.Map.FindPlace(goal)!);
                }
                if (moving.PendingOrder == FleetOrder.Patrol && !ready)
                    moving = moving with { Route = null, PendingOrder = null };
            }
            if (StationLegKm(theatre.Map, moving) is double km) BurnStationFuel(nation, km);
            var moved = AdvanceRoute(theatre.Map, moving);
            theatre.Update(moved);
            if (moved.Position != FleetPosition.HomePort) RefuelStationAtSea(theatre, nation, moved);
        }
        UpdateOwnFleetsAtSea();
    }

    private static FleetStation AdvanceRoute(CampaignMap map, FleetStation station)
    {
        if (station.Route is not { } route) return station;
        string next;
        int months;
        if (route.NextLocationId is { } activeLeg)
        {
            next = activeLeg;
            months = route.RemainingLegMonths;
        }
        else
        {
            var leg = map.FindRoute(station.LocationId!, route.DestinationId, route.WaypointId)!.Legs[0];
            next = leg.ToId;
            months = leg.Months;
        }

        if (months > 1)
            return station with { Position = FleetPosition.InTransit, Route = route with { NextLocationId = next, RemainingLegMonths = months - 1 } };
        if (next == route.DestinationId)
            return station with { LocationId = next, Position = PositionAt(map.FindPlace(next)!), Route = null, PendingOrder = null };
        return station with
        {
            LocationId = next, Position = FleetPosition.InTransit,
            Route = new FleetRoute(route.DestinationId, WaypointId: next == route.WaypointId ? null : route.WaypointId),
        };
    }

    private string RivalDestination(CampaignMap map, FleetStation station, bool ready,
        Dictionary<string, NationState> nations, Dictionary<string, FleetStation> stations)
    {
        if (!ready) return station.HomePortId!;
        bool hasEnemy = false;
        string? target = null;
        long closest = RivalResponseMonths + 1;
        foreach (var relation in Relations)
        {
            if (!relation.AtWar || relation.NationA == relation.NationB) continue;
            string? opponentId = relation.NationA == station.NationId ? relation.NationB :
                relation.NationB == station.NationId ? relation.NationA : null;
            if (opponentId is null || !stations.TryGetValue(opponentId, out var opponent)) continue;
            hasEnemy = true;
            if (opponent is not { Position: FleetPosition.PatrolArea, LocationId: { } area } ||
                !nations.TryGetValue(opponentId, out var nation) || !HasReadyShips(nation) ||
                map.FindRoute(station.LocationId!, area) is not { Months: <= RivalResponseMonths } route)
                continue;
            if (route.Months < closest || (route.Months == closest && StringComparer.Ordinal.Compare(area, target) < 0))
            {
                target = area;
                closest = route.Months;
            }
        }
        return target ?? (hasEnemy ? station.PatrolAreaId! : station.HomePortId!);
    }

    private bool HasReadyShips(NationState nation) => nation.Fleet.Any(IsDeployable);

    private bool CanBlockade(FleetTheatre theatre, NationState attacker, NationState defender)
    {
        if (theatre.StationFor(attacker.Id) is not { Position: FleetPosition.PatrolArea, LocationId: { } area } ||
            theatre.StationFor(defender.Id) is not { } destination || !HasReadyShips(attacker) ||
            theatre.Map.FindPassage(area, destination.HomePortId!) is null)
            return false;
        return destination.Position != FleetPosition.PatrolArea || destination.LocationId != area || !HasReadyShips(defender);
    }

    private static FleetPosition PositionAt(CampaignPlace place) =>
        place.Kind == CampaignPlaceKind.Port ? FleetPosition.HomePort : FleetPosition.PatrolArea;
    private static FleetOrder OrderFor(CampaignPlace place) =>
        place.Kind == CampaignPlaceKind.Port ? FleetOrder.ReturnToPort : FleetOrder.Patrol;
}
