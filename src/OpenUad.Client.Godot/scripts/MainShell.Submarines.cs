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

    private static string SubmarineRoleLabel(int role) => role switch
    {
        0 => Loc.T("submarines.role.defend", CampaignSimulation.SubmarineRoleName(role)),
        1 => Loc.T("submarines.role.restricted", CampaignSimulation.SubmarineRoleName(role)),
        2 => Loc.T("submarines.role.unrestricted", CampaignSimulation.SubmarineRoleName(role)),
        _ => CampaignSimulation.SubmarineRoleName(role),
    };

    private static string SubmarineActionLabel(SubmarineBattleAction action) => action switch
    {
        SubmarineBattleAction.Attack => Loc.T("submarines.action.attack", "Attack"),
        SubmarineBattleAction.Evade => Loc.T("submarines.action.evade", "Evade"),
        _ => Loc.T("submarines.action.withdraw", "Withdraw"),
    };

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
            list.AddChild(Ui.Label(Loc.T("submarines.noPlayer", "No player nation."), 14, UiTheme.TextSecondary));
            return;
        }
        bool boundary = _sim.IsAtTurnBoundary;

        list.AddChild(Ui.SectionHeader(Loc.T("submarines.title", "Submarines")));
        int active = human.Submarines.Count(s => !s.Mothballed && s.Condition > 0f);
        var summary = Ui.Label(Loc.Format("submarines.summary",
            "{0} boats ({1} active) - {2} building - {3} classes in the game data",
            human.Submarines.Count, active, human.SubmarineOrders.Count, _sim.SubmarineClasses.Count), 0, UiTheme.TextSecondary);
        list.AddChild(summary);

        // Construction.
        var available = _sim.AvailableSubmarineClasses(human).ToList();
        var (buildCard, buildBox) = Ui.Panel(Loc.T("submarines.orderTitle", "Order a submarine"));
        if (available.Count == 0)
        {
            buildBox.AddChild(Ui.Label(_sim.SubmarineClasses.Count == 0
                ? Loc.T("submarines.noTable", "No submarine table is loaded in this data set.")
                : Loc.T("submarines.noneResearched", "No submarine class has been researched yet."), 13, UiTheme.TextSecondary));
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
            string mineText = selected.Mines > 0
                ? Loc.Format("submarines.mines", "  Mines {0}", $"{selected.Mines:F0}") : "";
            buildBox.AddChild(Ui.Label(Loc.Format("submarines.stats",
                "Attack {0}  Stealth {1}  Hull {2}  Raiding {3}M  Speed {4} kn  Range {5} km{6}",
                $"{selected.Attack:F1}", $"{selected.Stealth:F1}", $"{selected.HullStrength:F1}",
                $"{selected.RaidingPower / 1_000_000f:F1}", $"{selected.Speed:F0}", $"{selected.RangeKm:N0}", mineText),
                12, UiTheme.TextSecondary));
            buildBox.AddChild(Ui.Label(Loc.Format("submarines.buildTime",
                "Build time: {0} months. Role Defend/Restricted/Unrestricted sets upkeep and raiding power.",
                CampaignSimulation.SubmarineBuildMonths(selected)), 12, UiTheme.TextSecondary));
            var orderButton = new Button
            {
                Text = Loc.Format("submarines.orderButton", "Order {0} - ${1}", selected.Name, Ui.Money(selected.Cost)),
                Disabled = !boundary,
            };
            bool canOrder = _sim.CanOrderSubmarine(human, selected.Id, out string? problem);
            orderButton.Disabled = !boundary || !canOrder;
            orderButton.TooltipText = canOrder
                ? Loc.T("submarines.orderTip", "Place the submarine in the construction queue.") : problem ?? "";
            orderButton.Pressed += () =>
            {
                if (_sim.TryOrderSubmarine(human, selected.Id, out string? orderProblem))
                    _submarineMessage = Loc.Format("submarines.ordered", "Ordered {0}.", selected.Name);
                else _submarineMessage = orderProblem ?? Loc.T("submarines.cannotOrder", "Cannot order that submarine.");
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
            var (queueCard, queueBox) = Ui.Panel(Loc.T("submarines.queueTitle", "Submarine construction"));
            foreach (var order in human.SubmarineOrders.ToArray())
            {
                var spec = _sim.SubmarineClass(order.ClassId);
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 8);
                var label = Ui.Label(Loc.Format("submarines.queueRow", "{0} - {1} - {2} mo left",
                    order.Name, spec?.Name ?? order.ClassId, order.MonthsRemaining), 13, UiTheme.TextPrimary);
                label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                row.AddChild(label);
                var cancel = new Button { Text = Loc.T("submarines.cancel", "Cancel"), Disabled = !boundary };
                cancel.Pressed += () =>
                {
                    if (_sim.CancelSubmarineOrderByName(human, order.Name, out double refund))
                        _submarineMessage = Loc.Format("submarines.cancelled",
                            "Cancelled {0}; refunded ${1}.", order.Name, $"{refund:N0}");
                    RefreshAllViews();
                };
                row.AddChild(cancel);
                queueBox.AddChild(row);
            }
            list.AddChild(queueCard);
        }

        // Own boats.
        var (fleetCard, fleetBox) = Ui.Panel(Loc.T("submarines.fleetTitle", "Your submarines"));
        if (human.Submarines.Count == 0)
            fleetBox.AddChild(Ui.Label(Loc.T("submarines.noBoats", "No submarines afloat yet."), 13, UiTheme.TextSecondary));
        foreach (var sub in human.Submarines.ToArray())
        {
            var spec = _sim.SubmarineClass(sub.ClassId);
            var row = new VBoxContainer();
            row.AddThemeConstantOverride("separation", 2);
            string where = _sim.FleetTheatre?.Map.FindPlace(sub.LocationId ?? "")?.Name ?? sub.LocationId ??
                Loc.T("submarines.homePort", "home port");
            string routeInfo = sub.Route is { Count: > 0 }
                ? Loc.Format("submarines.route", " - under way ({0} mo, {1} legs)",
                    sub.LegMonthsRemaining, sub.Route.Count) : "";
            row.AddChild(Ui.Label(Loc.Format("submarines.boatRow",
                "{0}  {1} - {2}{3} - condition {4} - at {5}{6}", sub.Name, spec?.Name ?? sub.ClassId,
                SubmarineRoleLabel(sub.Role), sub.Mothballed ? Loc.T("submarines.mothballed", " (mothballed)") : "",
                $"{sub.Condition:P0}", where, routeInfo), 13, UiTheme.TextPrimary));
            row.AddChild(Ui.Label(Loc.Format("submarines.boatStats",
                "Attack {0}  Stealth {1}  Hull {2}  Raiding {3}M",
                $"{spec?.Attack ?? 0f:F1}", $"{spec?.Stealth ?? 0f:F1}", $"{spec?.HullStrength ?? 0f:F1}",
                $"{(spec?.RaidingPower ?? 0f) / 1_000_000f:F1}"), 11, UiTheme.TextSecondary));
            var controls = new HBoxContainer();
            controls.AddThemeConstantOverride("separation", 4);
            var rolePicker = new OptionButton { Disabled = !boundary };
            foreach (var role in new[] { 0, 1, 2 })
            {
                rolePicker.AddItem(SubmarineRoleLabel(role));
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
            var toggle = new Button
            {
                Text = sub.Mothballed ? Loc.T("submarines.reactivate", "Reactivate") : Loc.T("submarines.mothball", "Mothball"),
                Disabled = !boundary,
            };
            toggle.Pressed += () =>
            {
                _sim.SetSubmarineMothballed(human, sub.Name, !sub.Mothballed, out string? problem);
                if (problem is not null) _submarineMessage = problem;
                RefreshAllViews();
            };
            controls.AddChild(toggle);
            var scrap = new Button { Text = Loc.T("submarines.scrap", "Scrap"), Disabled = !boundary };
            scrap.Pressed += () =>
            {
                if (_sim.ScrapSubmarine(human, sub.Name, out float refund, out string? problem))
                    _submarineMessage = Loc.Format("submarines.scrapped", "Scrapped {0} for ${1}.",
                        sub.Name, $"{refund:N0}");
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
                    var sail = new Button { Text = Loc.T("submarines.sail", "Sail to area"), Disabled = !boundary };
                    sail.Pressed += () =>
                    {
                        _submarinePatrolArea ??= areas[0].Id;
                        if (_sim.TryOrderSubmarinePatrol(human, sub.Name, _submarinePatrolArea, out string? problem))
                            _submarineMessage = Loc.Format("submarines.sailOrdered", "{0} ordered to patrol {1}.",
                                sub.Name, patrolTheatre.Map.FindPlace(_submarinePatrolArea)?.Name ?? _submarinePatrolArea);
                        else _submarineMessage = problem ?? Loc.T("submarines.cannotPatrol", "Cannot order patrol.");
                        RefreshAllViews();
                    };
                    patrolRow.AddChild(sail);
                    var home = new Button { Text = Loc.T("submarines.return", "Return"), Disabled = !boundary };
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
        var (opsCard, opsBox) = Ui.Panel(Loc.T("submarines.opsTitle", "Submarine operations"));
        var activeBattle = _sim.ActiveSubmarineBattle(human);
        if (activeBattle is not null)
        {
            var enemyNation = _sim.Nation(activeBattle.DefenderNationId);
            string enemyName = enemyNation?.DisplayName ?? activeBattle.DefenderNationId;
            opsBox.AddChild(Ui.Label(Loc.Format("submarines.activeHeader",
                "{0} off {1}: {2} vs {3} - round {4}{5}",
                activeBattle.MissionTitle.Length > 0 ? activeBattle.MissionTitle : Loc.T("submarines.engagement", "Engagement"),
                activeBattle.LocationId, activeBattle.SubmarineName, enemyName, activeBattle.Round,
                activeBattle.BattleTypeId is { Length: > 0 } typeId ? $" [{typeId}]" : ""), 13, UiTheme.Accent));
            if (activeBattle.MissionText.Length > 0)
                opsBox.AddChild(Ui.Label(activeBattle.MissionText, 11, UiTheme.TextSecondary));
            opsBox.AddChild(new SubmarineActionPlot(activeBattle, _sim.SubmarineClass(activeBattle.SubmarineClassId),
                human.DisplayName, enemyName) { SizeFlagsHorizontal = SizeFlags.ExpandFill });
            opsBox.AddChild(Ui.Label(Loc.Format("submarines.postureLine",
                "Tactical posture: {0} - depth {1} m - war score {2} - transport damage {3}",
                SubmarinePlotGeometry.LocalizedPosture(activeBattle),
                $"{SubmarinePlotGeometry.DepthMeters(activeBattle):F0}", $"{activeBattle.VictoryPointsGained:F1}",
                $"{activeBattle.TransportDamage:P0}"), 12, UiTheme.Accent));
            opsBox.AddChild(Ui.Label(Loc.Format("submarines.battleCounters",
                "Boat hull {0} - escort hull {1} - transports left {2} (sunk {3}) - torpedo hits {4} / escort hits {5} - depth-charge hits {6}, misses {7}",
                $"{activeBattle.SubmarineHull:F0}", $"{activeBattle.EscortHull:F0}", activeBattle.Transports,
                activeBattle.TransportsSunk, activeBattle.TorpedoHits, activeBattle.EscortHits,
                activeBattle.DepthChargeHits, activeBattle.DepthChargesMissed), 12, UiTheme.TextPrimary));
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
                    Text = SubmarineActionLabel(act), SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    TooltipText = act switch
                    {
                        SubmarineBattleAction.Attack => Loc.T("submarines.tip.attack",
                            "Fire a torpedo spread at transports and escorts."),
                        SubmarineBattleAction.Evade => Loc.T("submarines.tip.evade",
                            "Go deep and try to slip away from the escorts."),
                        _ => Loc.T("submarines.tip.withdraw", "Break off the attack and withdraw."),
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
                opsBox.AddChild(Ui.Label(boats.Count == 0
                    ? Loc.T("submarines.needBoat", "Order a submarine first.")
                    : Loc.T("submarines.needWar", "Submarine actions need a war with another nation."),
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
                var launch = new Button { Text = Loc.T("submarines.launch", "Launch submarine attack"), Disabled = !boundary };
                launch.Pressed += () =>
                {
                    var enemy = _sim.Nation(_submarineBattleEnemy);
                    if (enemy is null) return;
                    _submarineBattleMessage = _sim.TryStartSubmarineBattle(human, _submarineBattleSub!, enemy, out string? problem)
                        ? Loc.T("submarines.launched",
                            "Submarine attack underway: choose Attack, Evade or Withdraw each round.")
                        : problem ?? Loc.T("submarines.cannotStart", "Cannot start submarine action.");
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
            opsBox.AddChild(Ui.Label(Loc.T("submarines.historyTitle", "Recent submarine actions:"), 12, UiTheme.TextSecondary));
            foreach (var battle in history)
                opsBox.AddChild(Ui.Label(Loc.Format("submarines.historyRow",
                    "Turn {0}: {1} vs {2} - {3} - {4} transports sunk, {5} war score",
                    battle.StartedTurn, battle.SubmarineName,
                    _sim.Nation(battle.DefenderNationId)?.DisplayName ?? battle.DefenderNationId,
                    SubmarinePlotGeometry.LocalizedPosture(battle), battle.TransportsSunk,
                    $"{battle.VictoryPointsGained:F1}"), 11, UiTheme.TextSecondary));
        }
        list.AddChild(opsCard);

        // Other navies.
        var (otherCard, otherBox) = Ui.Panel(Loc.T("submarines.otherTitle", "Other navies"));
        var table = new SimpleTable(
            Loc.T("submarines.col.nation", "Nation"), Loc.T("submarines.col.boats", "Boats"),
            Loc.T("submarines.col.building", "Building"), Loc.T("submarines.col.active", "Active"));
        foreach (var nation in _sim.Nations.Where(n => n.Id != human.Id && (n.Submarines.Count > 0 || n.SubmarineOrders.Count > 0))
            .OrderByDescending(n => n.Submarines.Count).ThenBy(n => n.DisplayName, StringComparer.Ordinal))
        {
            table.AddRow(nation.DisplayName, $"{nation.Submarines.Count}", $"{nation.SubmarineOrders.Count}",
                $"{nation.Submarines.Count(s => !s.Mothballed && s.Condition > 0f)}");
        }
        if (_sim.Nations.All(n => n.Id == human.Id || (n.Submarines.Count == 0 && n.SubmarineOrders.Count == 0)))
            otherBox.AddChild(Ui.Label(Loc.T("submarines.noOthers", "No other navy has submarines yet."),
                12, UiTheme.TextSecondary));
        else otherBox.AddChild(table);
        otherBox.AddChild(Ui.Label(Loc.T("submarines.footnote",
            "Submarines raid enemy shipping each month (cutting transport capacity and scoring war score); " +
            "Defend boats guard home waters, Restricted/Unrestricted boats raid, and minelaying boats lay fields at sea."),
            11, UiTheme.TextSecondary));
        list.AddChild(otherCard);
    }
}
