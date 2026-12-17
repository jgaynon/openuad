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
        _fleetPosition.Text = station.Position == FleetPosition.HomePort
            ? $"Your fleet is at {station.HomePort}" : $"Your fleet is patrolling the {theatre.PatrolArea}";
        _queuedFleetOrder.Text = station.PendingOrder switch
        {
            FleetOrder.Patrol => $"Next turn · Patrol the {theatre.PatrolArea}",
            FleetOrder.ReturnToPort => $"Next turn · Return to {station.HomePort}",
            _ => "",
        };
        _queuedFleetOrder.Visible = station.PendingOrder is not null;
        _patrolFleet.Text = $"Patrol the {theatre.PatrolArea}";
        _patrolFleet.Disabled = !_sim.CanSetFleetOrder(player.Id, FleetOrder.Patrol);
        _returnFleet.Disabled = !_sim.CanSetFleetOrder(player.Id, FleetOrder.ReturnToPort);
        _cancelFleetOrder.Visible = station.PendingOrder is not null;
        _cancelFleetOrder.Disabled = !_sim.CanSetFleetOrder(player.Id, null);
    }
}
