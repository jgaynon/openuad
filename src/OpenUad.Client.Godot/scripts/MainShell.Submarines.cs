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
            row.AddChild(Ui.Label($"{sub.Name}  {(spec?.Name ?? sub.ClassId)} - {CampaignSimulation.SubmarineRoleName(sub.Role)}" +
                (sub.Mothballed ? " (mothballed)" : "") + $" - condition {sub.Condition:P0}", 13, UiTheme.TextPrimary));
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
            fleetBox.AddChild(row);
        }
        list.AddChild(fleetCard);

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
