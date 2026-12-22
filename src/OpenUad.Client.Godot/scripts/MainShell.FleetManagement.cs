using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Assets;
using OpenUad.Core;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private OptionButton _fleetShipPicker = null!;
    private OptionButton _shipRolePicker = null!;
    private OptionButton _shipPriorityPicker = null!;
    private OptionButton _shipPortPicker = null!;
    private Button _shipMothballButton = null!;
    private Button _shipRepairButton = null!;
    private Button _shipScrapButton = null!;
    private Button _shipPortButton = null!;
    private Button _shipRefitButton = null!;
    private Button _shipRefitPauseButton = null!;
    private Button _shipRefitCancelButton = null!;
    private Label _shipManageDetails = null!;
    private Label _shipActionStatus = null!;
    private VBoxContainer _shipyardOrdersList = null!;
    private ConfirmationDialog? _scrapDialog;
    private string? _selectedFleetShipName;
    private string? _scrapTargetName;
    private bool _refreshingShipManagement;

    private void BuildFleetManagement(VBoxContainer parent)
    {
        var (card, box) = Ui.Panel("Ship management");
        box.AddThemeConstantOverride("separation", 4);
        _fleetShipPicker = new OptionButton { FitToLongestItem = false, ClipText = true, TooltipText = "Select one of your ships to manage." };
        _fleetShipPicker.ItemSelected += index =>
        {
            if (_refreshingShipManagement) return;
            _selectedFleetShipName = _fleetShipPicker.GetItemMetadata((int)index).AsString();
            RefreshFleetManagement();
        };
        box.AddChild(_fleetShipPicker);
        _shipManageDetails = Ui.Label("", 12, UiTheme.TextSecondary);
        _shipManageDetails.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(_shipManageDetails);

        var row1 = new HBoxContainer();
        row1.AddThemeConstantOverride("separation", 6);
        row1.AddChild(Ui.Label("Role", 12, UiTheme.TextSecondary));
        _shipRolePicker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        for (int i = 0; i < 6; i++) _shipRolePicker.AddItem(CampaignSimulation.RoleName(i));
        _shipRolePicker.ItemSelected += index =>
        {
            if (_refreshingShipManagement || SelectedManagedShip() is not { } ship || PlayerNation() is not { } player) return;
            string? problem = null;
            _sim.SetShipRole(player, ship, (int)index, out problem);
            _shipActionStatus.Text = problem ?? $"{ship.Name}: role {CampaignSimulation.RoleName((int)index)}.";
            RefreshFleetManagement();
        };
        row1.AddChild(_shipRolePicker);
        row1.AddChild(Ui.Label("Repair", 12, UiTheme.TextSecondary));
        _shipPriorityPicker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        for (int i = 0; i < 4; i++) _shipPriorityPicker.AddItem(CampaignSimulation.RepairPriorityName(i));
        _shipPriorityPicker.ItemSelected += index =>
        {
            if (_refreshingShipManagement || SelectedManagedShip() is not { } ship || PlayerNation() is not { } player) return;
            string? problem = null;
            _sim.SetShipRepairPriority(player, ship, (int)index, out problem);
            _shipActionStatus.Text = problem ?? $"{ship.Name}: repair priority {CampaignSimulation.RepairPriorityName((int)index)}.";
            RefreshFleetManagement();
        };
        row1.AddChild(_shipPriorityPicker);
        box.AddChild(row1);

        var row2 = new HBoxContainer();
        row2.AddThemeConstantOverride("separation", 6);
        _shipMothballButton = new Button { Text = "Mothball", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _shipMothballButton.Pressed += () => ManageSelectedShip("Mothball", (player, ship) =>
        {
            bool ok = _sim.ToggleMothball(player, ship, out string? problem);
            return (ok, problem ?? $"{ship.Name}: {(ship.Mothballed || ship.ImportedState?.Status == SavedVesselStatus.Mothballed ? "reactivated" : "laid up")}.");
        });
        row2.AddChild(_shipMothballButton);
        _shipRepairButton = new Button { Text = "Repair", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _shipRepairButton.Pressed += () => ManageSelectedShip("Repair", (player, ship) =>
        {
            bool ok = _sim.OrderRepair(player, ship, out string? problem);
            return (ok, problem ?? $"{ship.Name}: repair ordered.");
        });
        row2.AddChild(_shipRepairButton);
        _shipScrapButton = new Button { Text = "Scrap", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _shipScrapButton.Pressed += () =>
        {
            if (SelectedManagedShip() is not { } ship) return;
            _scrapTargetName = ship.Name;
            _scrapDialog ??= BuildScrapDialog();
            _scrapDialog.DialogText = $"Scrap {ship.Name} for ${_sim.ScrapIncome(ship):N0}? This cannot be undone.";
            _scrapDialog.PopupCentered();
        };
        row2.AddChild(_shipScrapButton);
        _shipRefitButton = new Button { Text = "Refit to current design", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _shipRefitButton.Pressed += () => ManageSelectedShip("Refit", (player, ship) =>
        {
            if (CurrentConstructorFleetShip(ship.Name) is not { } target)
                return (false, "Design a valid ship in the Ship Constructor first.");
            bool ok = _sim.BeginRefit(player, ship, target, out float cost, out string? problem);
            return (ok, problem ?? $"{ship.Name}: refit to {target.Blueprint?.Name ?? target.Name} started (${cost:N0}).");
        });
        row2.AddChild(_shipRefitButton);
        box.AddChild(row2);

        var row3 = new HBoxContainer();
        row3.AddThemeConstantOverride("separation", 6);
        _shipRefitPauseButton = new Button { Text = "Pause refit", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _shipRefitPauseButton.Pressed += () => ManageSelectedShip("Pause", (player, ship) =>
        {
            bool paused = ship.ImportedState is { Status: SavedVesselStatus.Refitting } state ? state.RefitPaused == true : ship.RefitPaused;
            bool ok = _sim.SetRefitPaused(player, ship, !paused, out string? problem);
            return (ok, problem ?? $"{ship.Name}: refit {(paused ? "resumed" : "paused")}.");
        });
        row3.AddChild(_shipRefitPauseButton);
        _shipRefitCancelButton = new Button { Text = "Cancel refit", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _shipRefitCancelButton.Pressed += () => ManageSelectedShip("Cancel refit", (player, ship) =>
        {
            bool ok = _sim.CancelRefit(player, ship, out string? problem);
            return (ok, problem ?? $"{ship.Name}: refit cancelled.");
        });
        row3.AddChild(_shipRefitCancelButton);
        _shipPortPicker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill, TooltipText = "Port to move the selected imported ship to" };
        row3.AddChild(_shipPortPicker);
        _shipPortButton = new Button { Text = "Move to port" };
        _shipPortButton.Pressed += () => ManageSelectedShip("Port", (player, ship) =>
        {
            if (_shipPortPicker.GetItemMetadata(_shipPortPicker.Selected).AsString() is not { Length: > 0 } port)
                return (false, "No owned port is available.");
            bool ok = _sim.TryChangeShipPort(player, ship, port, out string? problem);
            return (ok, problem ?? $"{ship.Name}: moved to port {port}.");
        });
        row3.AddChild(_shipPortButton);
        box.AddChild(row3);

        _shipActionStatus = Ui.Label("", 12, UiTheme.TextSecondary);
        _shipActionStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(_shipActionStatus);

        box.AddChild(new HSeparator());
        _shipyardOrdersList = new VBoxContainer();
        box.AddChild(_shipyardOrdersList);
        parent.AddChild(card);
    }

    private ConfirmationDialog BuildScrapDialog()
    {
        var dialog = new ConfirmationDialog { Title = "Scrap ship", OkButtonText = "Scrap" };
        dialog.Confirmed += () =>
        {
            if (_scrapTargetName is not { } name || PlayerNation() is not { } player) return;
            var ship = player.Fleet.FirstOrDefault(s => s.Name == name);
            if (ship is null) { RefreshFleetManagement(); return; }
            bool ok = _sim.ScrapShip(player, ship, out string? problem);
            _shipActionStatus.Text = problem ?? $"{name} scrapped for ${_sim.ScrapIncome(ship):N0}.";
            _selectedFleetShipName = null;
            RefreshAllViews();
        };
        AddChild(dialog);
        return dialog;
    }

    private NationState? PlayerNation() => _sim?.Nations.FirstOrDefault(n => n.IsHuman);

    private FleetShip? SelectedManagedShip()
    {
        var player = PlayerNation();
        if (player is null || player.Fleet.Count == 0) return null;
        return player.Fleet.FirstOrDefault(s => s.Name == _selectedFleetShipName && !s.IsSunk) ??
               player.Fleet.FirstOrDefault(s => !s.IsSunk);
    }

    private void ManageSelectedShip(string label, Func<NationState, FleetShip, (bool Ok, string? Message)> action)
    {
        if (!_sim.IsAtTurnBoundary) { _shipActionStatus.Text = "Finish the turn before changing ships."; return; }
        if (PlayerNation() is not { } player || SelectedManagedShip() is not { } ship)
        {
            _shipActionStatus.Text = "Select one of your ships first.";
            return;
        }
        var (ok, message) = action(player, ship);
        _shipActionStatus.Text = message ?? (ok ? "Done." : "That action is not available.");
        if (ok) RefreshAllViews(); else RefreshFleetManagement();
    }

    private void RefreshFleetManagement()
    {
        if (_fleetShipPicker is null) return;
        _refreshingShipManagement = true;
        var player = PlayerNation();
        _fleetShipPicker.Clear();
        if (player is null)
        {
            _fleetShipPicker.AddItem("No player nation");
            _refreshingShipManagement = false;
            return;
        }
        var ships = player.Fleet.Where(s => !s.IsSunk).ToList();
        if (ships.Count == 0)
        {
            _fleetShipPicker.AddItem("No ships");
            _selectedFleetShipName = null;
        }
        else
        {
            if (_selectedFleetShipName is null || ships.All(s => s.Name != _selectedFleetShipName))
                _selectedFleetShipName = ships[0].Name;
            foreach (var ship in ships)
            {
                string status = ShipStatusText(ship);
                _fleetShipPicker.AddItem($"{ship.Name} ({ship.ShipClass.ToUpperInvariant()}, {status})");
                _fleetShipPicker.SetItemMetadata(_fleetShipPicker.ItemCount - 1, ship.Name);
                if (ship.Name == _selectedFleetShipName) _fleetShipPicker.Selected = _fleetShipPicker.ItemCount - 1;
            }
        }
        var selected = SelectedManagedShip();
        bool canAct = _sim.IsAtTurnBoundary;
        _shipManageDetails.Text = selected is null ? "No ship selected." : ShipDetailsText(selected);
        _shipRolePicker.Selected = selected is null ? 0 : CampaignSimulation.RoleOf(selected);
        _shipPriorityPicker.Selected = selected?.RepairPriority ?? 1;
        _shipRolePicker.Disabled = !canAct || selected is null;
        _shipPriorityPicker.Disabled = !canAct || selected is null;
        _shipMothballButton.Disabled = !canAct || selected is null;
        _shipMothballButton.Text = selected is not null && (selected.Mothballed || selected.ImportedState?.Status == SavedVesselStatus.Mothballed)
            ? "Reactivate" : "Mothball";
        _shipRepairButton.Disabled = !canAct || selected is null;
        _shipScrapButton.Disabled = !canAct || selected is null;
        _shipRefitButton.Disabled = !canAct || selected is null;
        bool refitting = selected is not null && (selected.Refitting || selected.ImportedState?.Status == SavedVesselStatus.Refitting);
        _shipRefitPauseButton.Disabled = !canAct || !refitting;
        _shipRefitCancelButton.Disabled = !canAct || !refitting;
        bool paused = selected is not null && (selected.RefitPaused || selected.ImportedState?.RefitPaused == true);
        _shipRefitPauseButton.Text = paused ? "Resume refit" : "Pause refit";

        // Port picker for saved ships: the nation's own ports.
        string? previousPort = _shipPortPicker.ItemCount > 0 && _shipPortPicker.Selected >= 0
            ? _shipPortPicker.GetItemMetadata(_shipPortPicker.Selected).AsString() : null;
        _shipPortPicker.Clear();
        var ownedProvinces = _sim.Provinces.Where(p => p.ControllerId == player.Id).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var port in _sim.ImportedPorts)
        {
            if (port.ProvinceId is null || !ownedProvinces.Contains(port.ProvinceId)) continue;
            string label = port.Id;
            if (_listedMap?.FindPlace(port.Id) is { } place) label = place.Name;
            _shipPortPicker.AddItem(label);
            _shipPortPicker.SetItemMetadata(_shipPortPicker.ItemCount - 1, port.Id);
            if (port.Id == previousPort) _shipPortPicker.Selected = _shipPortPicker.ItemCount - 1;
        }
        bool canPort = canAct && selected?.ImportedState is { Status: not (SavedVesselStatus.AtSea or SavedVesselStatus.Building or SavedVesselStatus.Refitting) }
            && _shipPortPicker.ItemCount > 0;
        _shipPortPicker.Disabled = !canPort;
        _shipPortButton.Disabled = !canPort;
        if (_shipPortPicker.ItemCount == 0) _shipPortPicker.AddItem("No owned ports");

        // Shipyard orders with cancel buttons.
        foreach (var child in _shipyardOrdersList.GetChildren()) child.QueueFree();
        _shipyardOrdersList.AddChild(Ui.Label("Shipyard orders", 13, UiTheme.TextPrimary));
        if (player.Shipyard.Count == 0)
        {
            _shipyardOrdersList.AddChild(Ui.Label("No ships under construction.", 12, UiTheme.TextSecondary));
        }
        else
        {
            for (int i = 0; i < player.Shipyard.Count; i++)
            {
                var order = player.Shipyard[i];
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 6);
                var label = Ui.Label($"{order.Ship.Name} — {order.MonthsRemaining} mo, ${order.PaidCost:N0}", 12);
                label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                row.AddChild(label);
                var cancel = new Button { Text = "Cancel", Disabled = !canAct };
                int orderIndex = i;
                cancel.Pressed += () =>
                {
                    if (_sim.CancelShipyardOrder(player, orderIndex, out double refund))
                        _shipActionStatus.Text = $"Order cancelled; ${refund:N0} refunded.";
                    else _shipActionStatus.Text = "The order could not be cancelled.";
                    RefreshAllViews();
                };
                row.AddChild(cancel);
                _shipyardOrdersList.AddChild(row);
            }
        }
        _refreshingShipManagement = false;
    }

    private static string ShipStatusText(FleetShip ship)
    {
        if (ship.ImportedState is { } state)
        {
            if (state.Status == SavedVesselStatus.Refitting) return "refitting";
            if (state.Status == SavedVesselStatus.Repairing) return "repairing";
            if (state.Status == SavedVesselStatus.Mothballed) return "mothballed";
            return ship.Condition < 0.999f ? $"damaged {ship.Condition:P0}" : state.Status.ToString();
        }
        if (ship.Refitting) return "refitting";
        if (ship.Mothballed) return "mothballed";
        return ship.Condition < 0.999f ? $"damaged {ship.Condition:P0}" : "ready";
    }

    private static string ShipDetailsText(FleetShip ship)
    {
        string line = $"{ship.Name} — {ship.ShipClass.ToUpperInvariant()}, {ship.Spec.Tonnage:N0} t, condition {ship.Condition:P0}, " +
            $"role {CampaignSimulation.RoleName(CampaignSimulation.RoleOf(ship))}, priority {CampaignSimulation.RepairPriorityName(ship.RepairPriority)}";
        if (ship.ImportedState is { } state)
        {
            if (state.Status == SavedVesselStatus.Refitting || ship.RefitSpec is not null)
            {
                float progress = state.RefitProgress ?? ship.RefitProgress;
                line += $"\nRefit progress {progress:F0}%" + (state.RefitPaused == true || ship.RefitPaused ? " (paused)" : "");
            }
            else if (state.Status == SavedVesselStatus.Repairing)
            {
                line += $"\nRepair progress {state.RepairProgress ?? 0f:F0}%";
            }
            if (state.Fuel is float fuel) line += $" — fuel {fuel:F0}%";
        }
        else if (ship.Refitting)
        {
            line += $"\nRefit progress {ship.RefitProgress:F0}%" + (ship.RefitPaused ? " (paused)" : "");
        }
        if (ship.ConstructionFlaw is { } flaw) line += $"\nConstruction flaw: {flaw.Replace('_', ' ')}";
        return line;
    }

    /// <summary>The ship the constructor would order now, named for the refitting ship (same spec, no new hull name).</summary>
    private FleetShip? CurrentConstructorFleetShip(string shipName)
    {
        if (_ship is not { } ship || _gameData is not { } data || !_sim.IsAtTurnBoundary) return null;
        var design = ConstructorBlueprint(ship) with { Name = shipName };
        var evaluation = ShipDesignEvaluator.Evaluate(design, _shipCatalog, _sim.Params);
        if (!evaluation.IsValid) return null;
        var torpedoTech = TorpedoTech.ForYear(data, OutfittedDesign.YearOf(ship.Hull));
        var spec = OutfittedDesign.ToBattleSpec(ship, design, _shipCatalog, torpedoTech, side: 0, name: shipName, stats: _shipStats)
            with { TotalCrew = evaluation.TotalCrew };
        return new FleetShip(shipName, ship.Hull.Params.ShipType, spec)
        {
            Blueprint = design, HullPartName = ship.Hull.Name, RangeKm = CampaignFleet.DesignRangeKm(design, _shipCatalog),
            DesignCost = evaluation.TotalCost,
        };
    }
}
