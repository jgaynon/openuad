using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private VBoxContainer? _taskForceBody;
    private string? _selectedTaskForceId;
    private string? _selectedTaskForceShip;
    private string? _selectedTaskForceDestination;
    private string? _selectedTaskForceTarget;
    private string _taskForceMessage = "";
    private VBoxContainer? _blockadeBody;

    private void BuildTaskForceManagement(VBoxContainer parent)
    {
        var (panel, body) = Ui.Panel(Loc.T("taskforces.panel", "Task forces, areas and canals"));
        panel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _taskForceBody = body;
        parent.AddChild(panel);
        RefreshTaskForceView();
    }

    private void RefreshTaskForceView()
    {
        if (_taskForceBody is null || _sim is null) return;
        var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (human is null) return;
        Ui.ClearChildren(_taskForceBody);
        var box = _taskForceBody;
        _sim.EnsureTaskForces();
        bool boundary = _sim.IsAtTurnBoundary && _sim.PendingWartimeEncounter is null && !_sim.HasPendingFleetBattle;
        var summary = _sim.FleetSummary(human);
        box.AddChild(Ui.Label($"{summary.TaskForces} task forces - {summary.NavyTonnage:N0} t - {summary.NavyPower:N0} power - " +
            $"{summary.Submarines} submarines - {summary.ShipsBuilding} building - {summary.ShipsRepairing} repairing - " +
            $"{summary.ShipsRefitting} refitting", 12, UiTheme.TextSecondary));
        box.AddChild(Ui.Label($"Wars: {summary.Wars} - Blockades: {summary.Blockades}" +
            (human.IsBlockaded ? " (your trade is blockaded)" : ""), 12, human.IsBlockaded ? UiTheme.Danger : UiTheme.TextSecondary));

        var forces = _sim.TaskForcesOf(human.Id).ToList();
        if (forces.Count == 0)
        {
            box.AddChild(Ui.Label(Loc.T("taskforces.noForces", "No task forces yet."), 12, UiTheme.TextSecondary));
            return;
        }
        if (_selectedTaskForceId is null || forces.All(t => t.Id != _selectedTaskForceId))
            _selectedTaskForceId = forces[0].Id;
        var selected = forces.First(t => t.Id == _selectedTaskForceId);
        var picker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foreach (var force in forces)
        {
            picker.AddItem($"{force.Name}  ({force.ShipNames.Count} ships, {_sim.TaskForceTonnage(force):N0} t)");
            picker.SetItemMetadata(picker.ItemCount - 1, force.Id);
            if (force.Id == selected.Id) picker.Selected = picker.ItemCount - 1;
        }
        picker.ItemSelected += index =>
        {
            _selectedTaskForceId = picker.GetItemMetadata((int)index).AsString();
            _selectedTaskForceShip = null;
            RefreshTaskForceView();
        };
        box.AddChild(picker);

        string placeName(string id) => _sim.FleetTheatre?.Map.FindPlace(id)?.Name ?? id;
        string routeText = selected.Route.Count > 0
            ? $" under way to {placeName(selected.Route[^1])} ({selected.Route.Count} legs, next {selected.LegMonthsRemaining} mo)"
            : "";
        box.AddChild(Ui.Label($"{selected.Name}: at {placeName(selected.LocationId)}{routeText}; " +
            $"role {CampaignSimulation.RoleName(selected.RoleIndex)}, repair {CampaignSimulation.RepairPriorityName(selected.RepairPriority)}, " +
            $"{selected.ShipNames.Count} ships, {_sim.TaskForcePower(selected):N0} power, sweep {_sim.TaskForceMinesweeping(selected):F0}",
            11, UiTheme.TextPrimary));

        var controls = new GridContainer { Columns = 2 };
        controls.AddThemeConstantOverride("h_separation", 6);
        controls.AddThemeConstantOverride("v_separation", 4);
        if (_sim.FleetTheatre is { } theatre)
        {
            if (_selectedTaskForceDestination is null || theatre.Map.FindPlace(_selectedTaskForceDestination) is null)
                _selectedTaskForceDestination = theatre.Map.Places.FirstOrDefault(p => p.Kind == CampaignPlaceKind.SeaArea)?.Id;
            var dest = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            foreach (var place in theatre.Map.Places)
            {
                dest.AddItem($"{place.Name} ({(place.Kind == CampaignPlaceKind.SeaArea ? "sea" : "port")})");
                dest.SetItemMetadata(dest.ItemCount - 1, place.Id);
                if (place.Id == _selectedTaskForceDestination) dest.Selected = dest.ItemCount - 1;
            }
            dest.ItemSelected += index =>
            {
                _selectedTaskForceDestination = dest.GetItemMetadata((int)index).AsString();
                RefreshTaskForceView();
            };
            controls.AddChild(new Label { Text = Loc.T("taskforces.destination", "Destination") });
            controls.AddChild(dest);
            var sail = new Button { Text = Loc.T("taskforces.sailHere", "Sail here"), Disabled = !boundary };
            sail.Pressed += () =>
            {
                _taskForceMessage = _sim.TryOrderTaskForce(human, selected, _selectedTaskForceDestination!, out string? problem)
                    ? $"{selected.Name} sails for {placeName(_selectedTaskForceDestination!)}." : problem ?? "Cannot sail there.";
                RefreshAllViews();
            };
            controls.AddChild(new Label { Text = "" });
            controls.AddChild(sail);
        }
        var role = new OptionButton { Disabled = !boundary };
        for (int i = 0; i <= 5; i++) role.AddItem(CampaignSimulation.RoleName(i));
        role.Selected = Math.Clamp(selected.RoleIndex, 0, 5);
        role.ItemSelected += index =>
        {
            _sim.SetTaskForceRole(human, selected, (int)index, out string? problem);
            _taskForceMessage = problem ?? $"{selected.Name} role set to {CampaignSimulation.RoleName((int)index)}.";
            RefreshAllViews();
        };
        controls.AddChild(new Label { Text = Loc.T("taskforces.role", "Role") });
        controls.AddChild(role);
        var priority = new OptionButton { Disabled = !boundary };
        for (int i = 0; i <= 3; i++) priority.AddItem(CampaignSimulation.RepairPriorityName(i));
        priority.Selected = Math.Clamp(selected.RepairPriority, 0, 3);
        priority.ItemSelected += index =>
        {
            _sim.SetTaskForceRepairPriority(human, selected, (int)index, out string? problem);
            _taskForceMessage = problem ?? $"{selected.Name} repair priority set to {CampaignSimulation.RepairPriorityName((int)index)}.";
            RefreshAllViews();
        };
        controls.AddChild(new Label { Text = Loc.T("taskforces.repairPriority", "Repair priority") });
        controls.AddChild(priority);
        box.AddChild(controls);

        var actionRow = new HBoxContainer();
        actionRow.AddThemeConstantOverride("separation", 6);
        var back = new Button { Text = Loc.T("map.returnPort", "Return to port"), Disabled = !boundary || selected.Route.Count == 0 && selected.LocationId == selected.HomePortId };
        back.Pressed += () =>
        {
            _taskForceMessage = _sim.TryOrderTaskForceReturn(human, selected, out string? problem)
                ? $"{selected.Name} returns to port." : problem ?? "Cannot return.";
            RefreshAllViews();
        };
        var cancel = new Button { Text = Loc.T("map.cancelOrder", "Cancel order"), Disabled = !boundary || selected.Route.Count == 0 };
        cancel.Pressed += () =>
        {
            _sim.TryCancelTaskForceOrder(human, selected, out string? problem);
            _taskForceMessage = problem ?? "Order cancelled.";
            RefreshAllViews();
        };
        actionRow.AddChild(back);
        actionRow.AddChild(cancel);
        box.AddChild(actionRow);

        // Split off a ship and rejoin it later: move selected ship to another task force at the same place.
        var ships = human.Fleet.Where(s => !s.IsSunk && selected.ShipNames.Contains(s.Name)).ToList();
        if (ships.Count > 0)
        {
            if (_selectedTaskForceShip is null || ships.All(s => s.Name != _selectedTaskForceShip))
                _selectedTaskForceShip = ships[0].Name;
            var shipPicker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            foreach (var ship in ships)
            {
                shipPicker.AddItem(ship.Name);
                shipPicker.SetItemMetadata(shipPicker.ItemCount - 1, ship.Name);
                if (ship.Name == _selectedTaskForceShip) shipPicker.Selected = shipPicker.ItemCount - 1;
            }
            shipPicker.ItemSelected += index =>
            {
                _selectedTaskForceShip = shipPicker.GetItemMetadata((int)index).AsString();
                RefreshTaskForceView();
            };
            box.AddChild(shipPicker);
            var splitRow = new HBoxContainer();
            splitRow.AddThemeConstantOverride("separation", 6);
            var split = new Button { Text = Loc.T("taskforces.splitNew", "Split off into new task force"), Disabled = !boundary || ships.Count < 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            split.Pressed += () =>
            {
                if (_sim.TrySplitTaskForce(human, selected, new[] { _selectedTaskForceShip! }, null, out var created, out string? problem))
                {
                    _taskForceMessage = $"Formed {created!.Name}.";
                    _selectedTaskForceId = created.Id;
                }
                else _taskForceMessage = problem ?? "Cannot split.";
                RefreshAllViews();
            };
            splitRow.AddChild(split);
            if (forces.Count > 1)
            {
                var targets = forces.Where(t => t.Id != selected.Id).ToList();
                if (_selectedTaskForceTarget is null || targets.All(t => t.Id != _selectedTaskForceTarget))
                    _selectedTaskForceTarget = targets[0].Id;
                var targetPicker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
                foreach (var target in targets)
                {
                    targetPicker.AddItem(target.Name);
                    targetPicker.SetItemMetadata(targetPicker.ItemCount - 1, target.Id);
                    if (target.Id == _selectedTaskForceTarget) targetPicker.Selected = targetPicker.ItemCount - 1;
                }
                targetPicker.ItemSelected += index =>
                {
                    _selectedTaskForceTarget = targetPicker.GetItemMetadata((int)index).AsString();
                    RefreshTaskForceView();
                };
                splitRow.AddChild(targetPicker);
                var move = new Button { Text = Loc.T("taskforces.moveShip", "Move ship / merge"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
                move.Pressed += () =>
                {
                    var target = _sim.TaskForce(_selectedTaskForceTarget!);
                    if (target is null) return;
                    bool moved = _sim.TryMoveShipToTaskForce(human, human.Fleet.First(s => s.Name == _selectedTaskForceShip), target, out string? problem);
                    _taskForceMessage = moved ? $"{_selectedTaskForceShip} moved to {target.Name}."
                        : problem ?? "Cannot move the ship.";
                    RefreshAllViews();
                };
                splitRow.AddChild(move);
            }
            box.AddChild(splitRow);
        }
        if (_taskForceMessage.Length > 0) box.AddChild(Ui.Label(_taskForceMessage, 12, UiTheme.Accent));

        // Area summaries.
        var areas = _sim.AreaSummaries();
        if (areas.Count > 0)
        {
            box.AddChild(new HSeparator());
            box.AddChild(Ui.Label(Loc.T("taskforces.areas", "Areas"), 13, UiTheme.TextPrimary));
            var areaTable = new SimpleTable(Loc.T("taskforces.area", "Area"), Loc.T("taskforces.fleets", "Fleets"), Loc.T("taskforces.subs", "Subs"), Loc.T("taskforces.tonnage", "Tonnage"), Loc.T("taskforces.power", "Power"), Loc.T("taskforces.minefields", "Minefields"));
            foreach (var area in areas)
            {
                string fleets = string.Join(", ", area.TaskForces.Select(t => t.Name));
                string subs = area.Submarines.Count == 0 ? "-" : string.Join(", ", area.Submarines.Select(s => s.Name));
                string mines = area.Minefields.Count == 0 ? "-" : string.Join(", ", area.Minefields.Select(m =>
                    $"{_sim.Nation(m.OwnerId)?.DisplayName ?? m.OwnerId} {(m.SubmarineLaid ? "sub" : "naval")} {m.Strength:F0}"));
                areaTable.AddRow(area.PlaceName, fleets, subs, $"{area.Tonnage:N0}", $"{area.Power:N0}", mines);
            }
            box.AddChild(areaTable);
        }
        if (_sim.Minefields.Count > 0)
        {
            box.AddChild(Ui.Label(Loc.T("taskforces.minefields", "Minefields") + ": " + string.Join("; ", _sim.Minefields.Where(m => m.Active).Select(m =>
                $"{placeName(m.LocationId)} - {_sim.Nation(m.OwnerId)?.DisplayName ?? m.OwnerId} {m.Strength:F0}" +
                $"{(m.SubmarineLaid ? " (submarine)" : "")}{(m.Polygon.Count >= 3 ? $" (polygon {m.Polygon.Count} pts)" : "")}")),
                11, UiTheme.TextSecondary));
        }
        if (_sim.Canals.Count > 0)
        {
            box.AddChild(new HSeparator());
            box.AddChild(Ui.Label(Loc.T("taskforces.canalHeader", "Canals and straits"), 13, UiTheme.TextPrimary));
            var canalTable = new SimpleTable(Loc.T("taskforces.waterway", "Waterway"), Loc.T("taskforces.province", "Province"), Loc.T("taskforces.opens", "Opens"), Loc.T("taskforces.status", "Status"));
            foreach (var canal in _sim.Canals)
            {
                string status = canal.Open ? (_sim.IsCanalPassable(canal, human.Id) ? "open" : "closed to you") :
                    $"opens {canal.AvailabilityYear}";
                canalTable.AddRow(canal.Name, canal.ProvinceId, canal.AvailabilityYear.ToString(), status);
            }
            box.AddChild(canalTable);
        }
    }

    private void BuildBlockadeManagement(VBoxContainer parent)
    {
        var (panel, body) = Ui.Panel(Loc.T("taskforces.blockades", "Blockades"));
        panel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _blockadeBody = body;
        parent.AddChild(panel);
        RefreshBlockadeView();
    }

    private void RefreshBlockadeView()
    {
        if (_blockadeBody is null || _sim is null) return;
        Ui.ClearChildren(_blockadeBody);
        var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (human is null) return;
        if (_sim.Blockades.Count == 0)
        {
            _blockadeBody.AddChild(Ui.Label(Loc.T("taskforces.noBlockades", "No blockades are in force. Blockades need naval control of the enemy coast (or task forces at sea against a weaker navy) during a war."), 12, UiTheme.TextSecondary));
            return;
        }
        var table = new SimpleTable(Loc.T("taskforces.blockader", "Blockader"), Loc.T("taskforces.blocked", "Blocked"), Loc.T("taskforces.state", "State"), Loc.T("taskforces.influence", "Influence"), Loc.T("taskforces.power", "Power"));
        foreach (var blockade in _sim.Blockades.OrderByDescending(b => b.Active).ThenByDescending(b => b.Influence))
        {
            string state = blockade.Active ? "active" : blockade.Ending ? $"lifting ({blockade.EndingTurnsLeft} mo)" : "ended";
            string allies = blockade.BlockaderAllies.Count + blockade.BlockedAllies.Count > 0
                ? $" (alliance bloc: {string.Join(", ", blockade.BlockaderAllies.Concat(blockade.BlockedAllies).Select(id => _sim.Nation(id)?.DisplayName ?? id))})" : "";
            table.AddRow((_sim.Nation(blockade.BlockaderId)?.DisplayName ?? blockade.BlockaderId) + allies,
                _sim.Nation(blockade.BlockedId)?.DisplayName ?? blockade.BlockedId, state, $"{blockade.Influence:P0}",
                $"{blockade.BlockaderPower:N0} vs {blockade.BlockedPower:N0}");
        }
        _blockadeBody.AddChild(table);
    }
}
