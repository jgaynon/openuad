using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private VBoxContainer? _submarinesList;
    private string? _selectedSubmarineClass;
    private string _submarineMessage = "";
    private string _submarineBattleMessage = "";
    private string? _submarineBattleSub;
    private string? _submarineBattleEnemy;
    private string? _submarinePatrolArea;

    /// <summary>Interactive submarine arm: class picker, construction, roles, refit/mothball/scrap and raiding summary.</summary>
    private Control BuildSubmarinesTab()
    {
        var (scroll, box) = Ui.Scroll();
        _submarinesList = box;
        RefreshSubmarinesView();
        return scroll;
    }

    private void RefreshSubmarinesView()
    {
        if (_submarinesList is null || _sim is null) return;
        Ui.ClearChildren(_submarinesList);
        var list = _submarinesList;
        var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (human is null)
        {
            list.AddChild(Ui.Label("No player nation.", 14, UiTheme.TextSecondary));
            return;
        }
        bool boundary = _sim.IsAtTurnBoundary;

        list.AddChild(Ui.SectionHeader("Submarines"));
        int active = human.Submarines.Count(s => !s.Mothballed && s.Condition > 0f);
        var summary = Ui.Label($"{human.Submarines.Count} boats ({active} active) - {human.SubmarineOrders.Count} building - " +
            $"{_sim.SubmarineClasses.Count} classes in the game data", 0, UiTheme.TextSecondary);
        list.AddChild(summary);

        // Construction.
        var available = _sim.AvailableSubmarineClasses(human).ToList();
        var (buildCard, buildBox) = Ui.Panel("Order a submarine");
        if (available.Count == 0)
        {
            buildBox.AddChild(Ui.Label(_sim.SubmarineClasses.Count == 0
                ? "No submarine table is loaded in this data set."
                : "No submarine class has been researched yet.", 13, UiTheme.TextSecondary));
        }
        else
        {
            if (_selectedSubmarineClass is null || available.All(c => c.Id != _selectedSubmarineClass))
                _selectedSubmarineClass = available[0].Id;
            var picker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            foreach (var spec in available)
            {
                picker.AddItem($"{spec.Name}  ({spec.Displacement:N0} t, ${Ui.Money(spec.Cost)})");
                picker.SetItemMetadata(picker.ItemCount - 1, spec.Id);
                if (spec.Id == _selectedSubmarineClass) picker.Selected = picker.ItemCount - 1;
            }
            picker.ItemSelected += index =>
            {
                _selectedSubmarineClass = picker.GetItemMetadata((int)index).AsString();
                RefreshSubmarinesView();
            };
            buildBox.AddChild(picker);
            var selected = available.First(c => c.Id == _selectedSubmarineClass);
            buildBox.AddChild(Ui.Label($"Attack {selected.Attack:F1}  Stealth {selected.Stealth:F1}  Hull {selected.HullStrength:F1}  " +
                $"Raiding {selected.RaidingPower / 1_000_000f:F1}M  Speed {selected.Speed:F0} kn  Range {selected.RangeKm:N0} km" +
                (selected.Mines > 0 ? $"  Mines {selected.Mines:F0}" : ""), 12, UiTheme.TextSecondary));
            buildBox.AddChild(Ui.Label($"Build time: {CampaignSimulation.SubmarineBuildMonths(selected)} months. " +
                $"Role Defend/Restricted/Unrestricted sets upkeep and raiding power.", 12, UiTheme.TextSecondary));
            var orderButton = new Button { Text = $"Order {selected.Name} - ${Ui.Money(selected.Cost)}", Disabled = !boundary };
            bool canOrder = _sim.CanOrderSubmarine(human, selected.Id, out string? problem);
            orderButton.Disabled = !boundary || !canOrder;
            orderButton.TooltipText = canOrder ? "Place the submarine in the construction queue." : problem ?? "";
            orderButton.Pressed += () =>
            {
                if (_sim.TryOrderSubmarine(human, selected.Id, out string? orderProblem))
                    _submarineMessage = $"Ordered {selected.Name}.";
                else _submarineMessage = orderProblem ?? "Cannot order that submarine.";
                RefreshAllViews();
            };
            buildBox.AddChild(orderButton);
        }
        if (_submarineMessage.Length > 0)
            buildBox.AddChild(Ui.Label(_submarineMessage, 12, UiTheme.Accent));
        list.AddChild(buildCard);

        // Construction queue.
        if (human.SubmarineOrders.Count > 0)
        {
            var (queueCard, queueBox) = Ui.Panel("Submarine construction");
            foreach (var order in human.SubmarineOrders.ToArray())
            {
                var spec = _sim.SubmarineClass(order.ClassId);
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 8);
                var label = Ui.Label($"{order.Name} - {(spec?.Name ?? order.ClassId)} - {order.MonthsRemaining} mo left", 13, UiTheme.TextPrimary);
                label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                row.AddChild(label);
                var cancel = new Button { Text = "Cancel", Disabled = !boundary };
                cancel.Pressed += () =>
                {
                    if (_sim.CancelSubmarineOrderByName(human, order.Name, out double refund))
                        _submarineMessage = $"Cancelled {order.Name}; refunded ${refund:N0}.";
                    RefreshAllViews();
                };
                row.AddChild(cancel);
                queueBox.AddChild(row);
            }
            list.AddChild(queueCard);
        }

        // Own boats.
        var (fleetCard, fleetBox) = Ui.Panel("Your submarines");
        if (human.Submarines.Count == 0)
            fleetBox.AddChild(Ui.Label("No submarines afloat yet.", 13, UiTheme.TextSecondary));
        foreach (var sub in human.Submarines.ToArray())
        {
            var spec = _sim.SubmarineClass(sub.ClassId);
            var row = new VBoxContainer();
            row.AddThemeConstantOverride("separation", 2);
            string where = _sim.FleetTheatre?.Map.FindPlace(sub.LocationId ?? "")?.Name ?? sub.LocationId ?? "home port";
            string routeInfo = sub.Route is { Count: > 0 } ? $" - under way ({sub.LegMonthsRemaining} mo, {sub.Route.Count} legs)" : "";
            row.AddChild(Ui.Label($"{sub.Name}  {(spec?.Name ?? sub.ClassId)} - {CampaignSimulation.SubmarineRoleName(sub.Role)}" +
                (sub.Mothballed ? " (mothballed)" : "") + $" - condition {sub.Condition:P0} - at {where}{routeInfo}", 13, UiTheme.TextPrimary));
            row.AddChild(Ui.Label($"Attack {spec?.Attack ?? 0f:F1}  Stealth {spec?.Stealth ?? 0f:F1}  Hull {spec?.HullStrength ?? 0f:F1}  " +
                $"Raiding {(spec?.RaidingPower ?? 0f) / 1_000_000f:F1}M", 11, UiTheme.TextSecondary));
            var controls = new HBoxContainer();
            controls.AddThemeConstantOverride("separation", 4);
            var rolePicker = new OptionButton { Disabled = !boundary };
            foreach (var role in new[] { 0, 1, 2 })
            {
                rolePicker.AddItem(CampaignSimulation.SubmarineRoleName(role));
                rolePicker.SetItemMetadata(rolePicker.ItemCount - 1, role);
                if (role == sub.Role) rolePicker.Selected = rolePicker.ItemCount - 1;
            }
            rolePicker.ItemSelected += index =>
            {
                int role = rolePicker.GetItemMetadata((int)index).AsInt32();
                _sim.SetSubmarineRole(human, sub.Name, role, out string? problem);
                if (problem is not null) _submarineMessage = problem;
                RefreshAllViews();
            };
            controls.AddChild(rolePicker);
            var toggle = new Button { Text = sub.Mothballed ? "Reactivate" : "Mothball", Disabled = !boundary };
            toggle.Pressed += () =>
            {
                _sim.SetSubmarineMothballed(human, sub.Name, !sub.Mothballed, out string? problem);
                if (problem is not null) _submarineMessage = problem;
                RefreshAllViews();
            };
            controls.AddChild(toggle);
            var scrap = new Button { Text = "Scrap", Disabled = !boundary };
            scrap.Pressed += () =>
            {
                if (_sim.ScrapSubmarine(human, sub.Name, out float refund, out string? problem))
                    _submarineMessage = $"Scrapped {sub.Name} for ${refund:N0}.";
                else if (problem is not null) _submarineMessage = problem;
                RefreshAllViews();
            };
            controls.AddChild(scrap);
            row.AddChild(controls);
            if (_sim.FleetTheatre is { } patrolTheatre && !sub.Mothballed)
            {
                var areas = patrolTheatre.Map.Places.Where(p => p.Kind == CampaignPlaceKind.SeaArea).ToList();
                if (areas.Count > 0)
                {
                    if (_submarinePatrolArea is null || areas.All(a => a.Id != _submarinePatrolArea))
                        _submarinePatrolArea = areas[0].Id;
                    var patrolRow = new HBoxContainer();
                    patrolRow.AddThemeConstantOverride("separation", 4);
                    var areaPicker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
                    foreach (var area in areas)
                    {
                        areaPicker.AddItem(area.Name);
                        areaPicker.SetItemMetadata(areaPicker.ItemCount - 1, area.Id);
                        if (area.Id == _submarinePatrolArea) areaPicker.Selected = areaPicker.ItemCount - 1;
                    }
                    areaPicker.ItemSelected += index =>
                    {
                        _submarinePatrolArea = areaPicker.GetItemMetadata((int)index).AsString();
                    };
                    patrolRow.AddChild(areaPicker);
                    var sail = new Button { Text = "Sail to area", Disabled = !boundary };
                    sail.Pressed += () =>
                    {
                        _submarinePatrolArea ??= areas[0].Id;
                        if (_sim.TryOrderSubmarinePatrol(human, sub.Name, _submarinePatrolArea, out string? problem))
                            _submarineMessage = $"{sub.Name} ordered to patrol {patrolTheatre.Map.FindPlace(_submarinePatrolArea)?.Name ?? _submarinePatrolArea}.";
                        else _submarineMessage = problem ?? "Cannot order patrol.";
                        RefreshAllViews();
                    };
                    patrolRow.AddChild(sail);
                    var home = new Button { Text = "Return", Disabled = !boundary };
                    home.Pressed += () =>
                    {
                        _sim.TryReturnSubmarine(human, sub.Name, out string? problem);
                        if (problem is not null) _submarineMessage = problem;
                        RefreshAllViews();
                    };
                    patrolRow.AddChild(home);
                    row.AddChild(patrolRow);
                }
            }
            fleetBox.AddChild(row);
        }
        list.AddChild(fleetCard);

        // Tactical submarine actions: choose a boat and a wartime enemy, then attack, evade or withdraw each round.
        var (opsCard, opsBox) = Ui.Panel("Submarine operations");
        var activeBattle = _sim.ActiveSubmarineBattle(human);
        if (activeBattle is not null)
        {
            var enemyNation = _sim.Nation(activeBattle.DefenderNationId);
            string enemyName = enemyNation?.DisplayName ?? activeBattle.DefenderNationId;
            opsBox.AddChild(Ui.Label($"{(activeBattle.MissionTitle.Length > 0 ? activeBattle.MissionTitle : "Engagement")} off {activeBattle.LocationId}: " +
                $"{activeBattle.SubmarineName} vs {enemyName} - round {activeBattle.Round}" +
                (activeBattle.BattleTypeId is { Length: > 0 } typeId ? $" [{typeId}]" : ""), 13, UiTheme.Accent));
            if (activeBattle.MissionText.Length > 0)
                opsBox.AddChild(Ui.Label(activeBattle.MissionText, 11, UiTheme.TextSecondary));
            opsBox.AddChild(new SubmarineActionPlot(activeBattle, _sim.SubmarineClass(activeBattle.SubmarineClassId),
                human.DisplayName, enemyName) { SizeFlagsHorizontal = SizeFlags.ExpandFill });
            opsBox.AddChild(Ui.Label($"Tactical posture: {SubmarinePlotGeometry.TacticalPosture(activeBattle)} - " +
                $"depth {SubmarinePlotGeometry.DepthMeters(activeBattle):F0} m - war score {activeBattle.VictoryPointsGained:F1} - " +
                $"transport damage {activeBattle.TransportDamage:P0}", 12, UiTheme.Accent));
            opsBox.AddChild(Ui.Label($"Boat hull {activeBattle.SubmarineHull:F0} - escort hull {activeBattle.EscortHull:F0} - " +
                $"transports left {activeBattle.Transports} (sunk {activeBattle.TransportsSunk}) - " +
                $"torpedo hits {activeBattle.TorpedoHits} / escort hits {activeBattle.EscortHits} - " +
                $"depth-charge hits {activeBattle.DepthChargeHits}, misses {activeBattle.DepthChargesMissed}", 12, UiTheme.TextPrimary));
            if (activeBattle.Log.Count > 0)
            {
                var (logScroll, logBox) = Ui.Scroll();
                logScroll.CustomMinimumSize = new Vector2(0, 92);
                logScroll.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled;
                foreach (string entry in activeBattle.Log.TakeLast(10))
                {
                    var line = Ui.Label(entry, 11, UiTheme.TextSecondary);
                    line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                    logBox.AddChild(line);
                }
                opsBox.AddChild(logScroll);
            }
            var actions = new HBoxContainer();
            actions.AddThemeConstantOverride("separation", 6);
            foreach (var action in new[] { SubmarineBattleAction.Attack, SubmarineBattleAction.Evade, SubmarineBattleAction.Withdraw })
            {
                var act = action;
                var button = new Button
                {
                    Text = act.ToString(), SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    TooltipText = act switch
                    {
                        SubmarineBattleAction.Attack => "Fire a torpedo spread at transports and escorts.",
                        SubmarineBattleAction.Evade => "Go deep and try to slip away from the escorts.",
                        _ => "Break off the attack and withdraw.",
                    },
                };
                button.Pressed += () =>
                {
                    _submarineBattleMessage = _sim.ResolveSubmarineBattleAction(activeBattle.Id, act);
                    RefreshAllViews();
                };
                actions.AddChild(button);
            }
            opsBox.AddChild(actions);
        }
        else
        {
            var boats = human.Submarines.Where(s => !s.Mothballed && s.Condition > 0f).ToList();
            var enemies = _sim.Relations.Where(r => r.AtWar && (r.NationA == human.Id || r.NationB == human.Id))
                .Select(r => _sim.Nation(r.NationA == human.Id ? r.NationB : r.NationA))
                .Where(n => n is not null && !n.IsDisabled).Select(n => n!).ToList();
            if (boats.Count == 0 || enemies.Count == 0)
            {
                opsBox.AddChild(Ui.Label(boats.Count == 0 ? "Order a submarine first." : "Submarine actions need a war with another nation.",
                    12, UiTheme.TextSecondary));
            }
            else
            {
                if (_submarineBattleSub is null || boats.All(s => s.Name != _submarineBattleSub))
                    _submarineBattleSub = boats[0].Name;
                if (_submarineBattleEnemy is null || enemies.All(e => e.Id != _submarineBattleEnemy))
                    _submarineBattleEnemy = enemies[0].Id;
                var boatPicker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
                foreach (var boat in boats)
                {
                    boatPicker.AddItem(boat.Name);
                    boatPicker.SetItemMetadata(boatPicker.ItemCount - 1, boat.Name);
                    if (boat.Name == _submarineBattleSub) boatPicker.Selected = boatPicker.ItemCount - 1;
                }
                boatPicker.ItemSelected += index =>
                {
                    _submarineBattleSub = boatPicker.GetItemMetadata((int)index).AsString();
                    RefreshSubmarinesView();
                };
                opsBox.AddChild(boatPicker);
                var enemyPicker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
                foreach (var enemy in enemies)
                {
                    enemyPicker.AddItem(enemy.DisplayName);
                    enemyPicker.SetItemMetadata(enemyPicker.ItemCount - 1, enemy.Id);
                    if (enemy.Id == _submarineBattleEnemy) enemyPicker.Selected = enemyPicker.ItemCount - 1;
                }
                enemyPicker.ItemSelected += index =>
                {
                    _submarineBattleEnemy = enemyPicker.GetItemMetadata((int)index).AsString();
                    RefreshSubmarinesView();
                };
                opsBox.AddChild(enemyPicker);
                var launch = new Button { Text = "Launch submarine attack", Disabled = !boundary };
                launch.Pressed += () =>
                {
                    var enemy = _sim.Nation(_submarineBattleEnemy);
                    if (enemy is null) return;
                    _submarineBattleMessage = _sim.TryStartSubmarineBattle(human, _submarineBattleSub!, enemy, out string? problem)
                        ? "Submarine attack underway: choose Attack, Evade or Withdraw each round." : problem ?? "Cannot start submarine action.";
                    RefreshAllViews();
                };
                opsBox.AddChild(launch);
            }
        }
        if (_submarineBattleMessage.Length > 0)
            opsBox.AddChild(Ui.Label(_submarineBattleMessage, 12, UiTheme.Accent));
        var history = _sim.SubmarineBattles.Where(b => !b.Active).OrderByDescending(b => b.StartedTurn).Take(5).ToList();
        if (history.Count > 0)
        {
            opsBox.AddChild(new HSeparator());
            opsBox.AddChild(Ui.Label("Recent submarine actions:", 12, UiTheme.TextSecondary));
            foreach (var battle in history)
                opsBox.AddChild(Ui.Label($"Turn {battle.StartedTurn}: {battle.SubmarineName} vs {_sim.Nation(battle.DefenderNationId)?.DisplayName ?? battle.DefenderNationId} - " +
                    $"{battle.Result} - {battle.TransportsSunk} transports sunk, {battle.VictoryPointsGained:F1} war score", 11, UiTheme.TextSecondary));
        }
        list.AddChild(opsCard);

        // Other navies.
        var (otherCard, otherBox) = Ui.Panel("Other navies");
        var table = new SimpleTable("Nation", "Boats", "Building", "Active");
        foreach (var nation in _sim.Nations.Where(n => n.Id != human.Id && (n.Submarines.Count > 0 || n.SubmarineOrders.Count > 0))
            .OrderByDescending(n => n.Submarines.Count).ThenBy(n => n.DisplayName, StringComparer.Ordinal))
        {
            table.AddRow(nation.DisplayName, $"{nation.Submarines.Count}", $"{nation.SubmarineOrders.Count}",
                $"{nation.Submarines.Count(s => !s.Mothballed && s.Condition > 0f)}");
        }
        if (_sim.Nations.All(n => n.Id == human.Id || (n.Submarines.Count == 0 && n.SubmarineOrders.Count == 0)))
            otherBox.AddChild(Ui.Label("No other navy has submarines yet.", 12, UiTheme.TextSecondary));
        else otherBox.AddChild(table);
        otherBox.AddChild(Ui.Label("Submarines raid enemy shipping each month (cutting transport capacity and scoring war score); " +
            "Defend boats guard home waters, Restricted/Unrestricted boats raid, and minelaying boats lay fields at sea.",
            11, UiTheme.TextSecondary));
        list.AddChild(otherCard);
    }
}
