namespace OpenUad.Core;

public enum FleetPosition { HomePort, PatrolArea }
public enum FleetOrder { Patrol, ReturnToPort }

/// <summary>One nation's fleet and its order for the next month, if any.</summary>
public sealed record FleetStation(
    string NationId, string HomePort, FleetPosition Position = FleetPosition.HomePort, FleetOrder? PendingOrder = null);

/// <summary>A group of home ports that connect to one shared sea area in a single turn.</summary>
public sealed class FleetTheatre
{
    private readonly FleetStation[] _stations;
    public string PatrolArea { get; }
    public IReadOnlyList<FleetStation> Stations { get; }

    internal FleetTheatre(string patrolArea, FleetStation[] stations)
    {
        PatrolArea = patrolArea;
        _stations = stations;
        Stations = Array.AsReadOnly(stations);
    }

    public FleetStation? StationFor(string nationId) => Array.Find(_stations, station => station.NationId == nationId);

    internal bool CanMeet(string first, string second) =>
        StationFor(first)?.Position == FleetPosition.PatrolArea && StationFor(second)?.Position == FleetPosition.PatrolArea;

    internal void Update(FleetStation station)
    {
        int index = Array.FindIndex(_stations, existing => existing.NationId == station.NationId);
        _stations[index] = station;
    }
}

public sealed partial class CampaignSimulation
{
    public FleetTheatre? FleetTheatre { get; private set; }

    /// <summary>Enables movement for the given fleets. Campaigns without a theatre use the existing encounter rules.</summary>
    public void ConfigureFleetTheatre(string patrolArea, IEnumerable<FleetStation> stations)
    {
        if (!IsAtTurnBoundary || FleetTheatre is not null)
            throw new InvalidOperationException("Set up a fleet theatre once, between turns.");
        if (string.IsNullOrWhiteSpace(patrolArea)) throw new ArgumentException("The patrol area needs a name.", nameof(patrolArea));
        var fleetStations = stations.ToArray();
        var nationIds = Nations.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        if (fleetStations.Length < 2 || fleetStations.Any(station =>
            station is null || !nationIds.Contains(station.NationId) || !assigned.Add(station.NationId) ||
            string.IsNullOrWhiteSpace(station.HomePort) || !Enum.IsDefined(station.Position) ||
            (station.PendingOrder is { } order && (!Enum.IsDefined(order) || Destination(order) == station.Position))))
            throw new ArgumentException("Assign each fleet to a known nation and home port, with a valid position and order.", nameof(stations));
        FleetTheatre = new FleetTheatre(patrolArea, fleetStations);
    }

    public bool CanSetFleetOrder(string nationId, FleetOrder? order)
    {
        if (!IsAtTurnBoundary || FleetTheatre?.StationFor(nationId) is not { } station ||
            Nations.Find(n => n.Id == nationId) is not { IsHuman: true } nation || station.PendingOrder == order)
            return false;
        return order switch
        {
            null => true,
            FleetOrder.Patrol => station.Position == FleetPosition.HomePort && HasReadyShips(nation),
            FleetOrder.ReturnToPort => station.Position == FleetPosition.PatrolArea,
            _ => false,
        };
    }

    /// <summary>Queues an order for the next month. Null clears a queued order.</summary>
    public bool TrySetFleetOrder(string nationId, FleetOrder? order)
    {
        if (!CanSetFleetOrder(nationId, order)) return false;
        var theatre = FleetTheatre!;
        theatre.Update(theatre.StationFor(nationId)! with { PendingOrder = order });
        return true;
    }

    private void AdvanceFleetOrders(Dictionary<string, NationState> nations)
    {
        if (FleetTheatre is not { } theatre) return;
        foreach (var station in theatre.Stations)
        {
            if (!nations.TryGetValue(station.NationId, out var nation)) continue;
            bool ready = HasReadyShips(nation);
            var order = nation.IsHuman ? station.PendingOrder : RivalOrder(theatre, nation.Id, ready);
            if (order is FleetOrder.Patrol && !ready) order = null;
            theatre.Update(station with
            {
                Position = order is { } activeOrder ? Destination(activeOrder) : station.Position,
                PendingOrder = null,
            });
        }
    }

    private FleetOrder RivalOrder(FleetTheatre theatre, string nationId, bool ready)
    {
        bool hasEnemy = Relations.Any(r => r.AtWar &&
            ((r.NationA == nationId && theatre.StationFor(r.NationB) is not null) ||
             (r.NationB == nationId && theatre.StationFor(r.NationA) is not null)));
        return ready && hasEnemy ? FleetOrder.Patrol : FleetOrder.ReturnToPort;
    }

    private static bool HasReadyShips(NationState nation) => nation.Fleet.Any(s => !s.IsSunk && s.Condition > 0f);
    private static FleetPosition Destination(FleetOrder order) =>
        order == FleetOrder.Patrol ? FleetPosition.PatrolArea : FleetPosition.HomePort;
}
