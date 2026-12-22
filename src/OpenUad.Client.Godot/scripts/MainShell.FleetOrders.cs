using System.Linq;
using Godot;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private VBoxContainer _fleetOrders = null!;
    private Label _fleetPosition = null!;
    private Label _queuedFleetOrder = null!;
    private Button _patrolFleet = null!;
    private Button _returnFleet = null!;
    private Button _cancelFleetOrder = null!;

    private static void ConfigureDefaultFleetTheatre(CampaignSimulation campaign)
    {
        if (campaign.FleetTheatre is not null || campaign.BattleRules is null ||
            campaign.Nations.FirstOrDefault(n => n.IsHuman) is not { } player ||
            FindFleetRival(campaign) is not { } rival) return;
        campaign.ConfigureFleetTheatre("North Sea", new[]
        {
            new FleetStation(player.Id, "Western port"),
            new FleetStation(rival.Id, "Eastern port"),
        });
    }

    /// <summary>Gives the theatre's ports the capacities of the game's matching ports, when game data is loaded.</summary>
    private void ApplyTheatrePortCapacities(CampaignSimulation campaign)
    {
        if (_gameData is not null && campaign.FleetTheatre is { } theatre)
            campaign.TheatrePortCapacities = CampaignFactory.TheatrePortCapacities(theatre.Map, _gameData, campaign.StartYear);
    }

    private void BuildFleetOrders(VBoxContainer parent)
    {
        _fleetOrders = new VBoxContainer();
        parent.AddChild(_fleetOrders);
        _fleetPosition = new Label();
        _queuedFleetOrder = new Label();
        _fleetOrders.AddChild(_fleetPosition);
        _fleetOrders.AddChild(_queuedFleetOrder);

        var actions = new HBoxContainer();
        _fleetOrders.AddChild(actions);
        _patrolFleet = new Button { Text = "Patrol" };
        _returnFleet = new Button { Text = "Return to port" };
        _cancelFleetOrder = new Button { Text = "Cancel order" };
        _patrolFleet.Pressed += () => SetFleetOrder(FleetOrder.Patrol);
        _returnFleet.Pressed += () => SetFleetOrder(FleetOrder.ReturnToPort);
        _cancelFleetOrder.Pressed += () => SetFleetOrder(null);
        actions.AddChild(_patrolFleet);
        actions.AddChild(_returnFleet);
        actions.AddChild(_cancelFleetOrder);
    }

    private void SetFleetOrder(FleetOrder? order)
    {
        var player = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (player is not null && _sim.TrySetFleetOrder(player.Id, order)) RefreshFleetView();
    }

    private void RefreshFleetOrders()
    {
        var player = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (_sim.FleetTheatre is not { } theatre || player is null ||
            theatre.StationFor(player.Id) is not { } station || _sim.PendingWartimeEncounter is not null)
        {
            _fleetOrders.Hide();
            return;
        }

        _fleetOrders.Show();
        _fleetPosition.Text = FleetLocationText(theatre, station);
        _queuedFleetOrder.Text = FleetRouteText(theatre, station);
        _queuedFleetOrder.Visible = station.PendingOrder is not null;
        _patrolFleet.Text = Loc.Format("fleetOrders.patrolArea", "Patrol {0}",
            theatre.Map.FindPlace(station.PatrolAreaId!)!.Name);
        _patrolFleet.Disabled = !_sim.CanSetFleetOrder(player.Id, FleetOrder.Patrol);
        _returnFleet.Disabled = !_sim.CanSetFleetOrder(player.Id, FleetOrder.ReturnToPort);
        _cancelFleetOrder.Visible = station.PendingOrder is not null;
        _cancelFleetOrder.Disabled = !_sim.CanSetFleetOrder(player.Id, null);
    }

    private static string FleetLocationText(FleetTheatre theatre, FleetStation station) => station.Position switch
    {
        FleetPosition.HomePort => Loc.Format("fleetOrders.atPort", "At {0}", theatre.Map.FindPlace(station.LocationId!)!.Name),
        FleetPosition.PatrolArea => Loc.Format("fleetOrders.patrolling", "Patrolling {0}",
            theatre.Map.FindPlace(station.LocationId!)!.Name),
        _ => Loc.Format("fleetOrders.underway", "Underway from {0}", theatre.Map.FindPlace(station.LocationId!)!.Name),
    };

    private static string FleetRouteText(FleetTheatre theatre, FleetStation station)
    {
        if (station.Route is not { } order || theatre.RemainingRoute(station) is not { } route) return "";
        string via = order.WaypointId is { } waypoint
            ? Loc.Format("fleetOrders.via", " via {0}", theatre.Map.FindPlace(waypoint)!.Name) : "";
        return Loc.Format("fleetOrders.route", "{0}{1} - {2} remaining",
            theatre.Map.FindPlace(order.DestinationId)!.Name, via, TravelTime(route.Months));
    }

    private static string TravelTime(long months) => months == 1
        ? Loc.T("fleetOrders.oneMonth", "1 month")
        : Loc.Format("fleetOrders.months", "{0} months", months);
}
