using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Core;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Client.Godot;

/// <summary>New-campaign opening stage where the player chooses starting hulls by class for their own fleet.</summary>
public partial class FleetCreationScreen : Control
{
    public event Action<IReadOnlyList<(string HullName, int Count)>>? FleetChosen;
    public event Action? DefaultChosen;

    private readonly LoadedGameData _data;
    private readonly ShipCatalog _catalog;
    private readonly IReadOnlyList<PartSpec> _hulls;
    private readonly string _nationId;
    private readonly string _nationName;
    private readonly int _year;
    private readonly Dictionary<string, OptionButton> _hullPickers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SpinBox> _counts = new(StringComparer.Ordinal);
    private Label? _summary;
    private Button? _buildButton;

    public FleetCreationScreen(LoadedGameData data, ShipCatalog catalog, IReadOnlyList<PartSpec> hulls,
        string nationId, string nationName, int year)
    {
        Name = "FleetCreationScreen";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        _data = data;
        _catalog = catalog;
        _hulls = hulls;
        _nationId = nationId;
        _nationName = nationName;
        _year = year;

        var backdrop = new ColorRect { Color = UiTheme.Background, MouseFilter = MouseFilterEnum.Ignore };
        backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(backdrop);

        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach (string edge in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride($"margin_{edge}", 36);
        AddChild(margin);
        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 10);
        margin.AddChild(root);

        root.AddChild(Ui.Label($"Create your own fleet - {_nationName}, {year}", UiTheme.FontSizeTitle, UiTheme.Accent));
        var intro = Ui.Label("Choose the starting ships of your navy. Hulls are limited to those your nation can build in the " +
            "start year; up to 12 ships in total. Saved/shared designs imported by the previous dialog remain available to refit and build.",
            13, UiTheme.TextPrimary);
        intro.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        root.AddChild(intro);

        var (card, box) = Ui.Panel("Starting fleet");
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(rows);
        box.AddChild(scroll);
        root.AddChild(card);
        card.SizeFlagsVertical = SizeFlags.ExpandFill;

        var defaults = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["bb"] = 2, ["ca"] = 1, ["cl"] = 1, ["dd"] = 2,
        };
        var classNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bb"] = "Battleship", ["bc"] = "Battlecruiser", ["ca"] = "Armoured cruiser",
            ["cl"] = "Light cruiser", ["dd"] = "Destroyer", ["tb"] = "Torpedo boat",
        };
        foreach (string cls in new[] { "bb", "bc", "ca", "cl", "dd", "tb" })
        {
            var candidates = hulls.Where(h => h.Params.ShipType.Equals(cls, StringComparison.OrdinalIgnoreCase) &&
                    MissionBuilder.IsHullAvailable(data, catalog, h, nationId, year))
                .GroupBy(h => h.Name, StringComparer.Ordinal).Select(g => g.First())
                .OrderBy(h => h.DisplayName, StringComparer.Ordinal).ThenBy(h => h.Name, StringComparer.Ordinal).ToList();
            if (candidates.Count == 0) continue;
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 8);
            var name = Ui.Label($"{classNames.GetValueOrDefault(cls, cls.ToUpperInvariant())}", 13, UiTheme.TextPrimary);
            name.CustomMinimumSize = new Vector2(150, 0);
            row.AddChild(name);
            var picker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            foreach (var hull in candidates)
            {
                picker.AddItem($"{hull.DisplayName} ({hull.Name}, {(hull.TonnageMin + hull.TonnageMax) * 0.5f:N0} t)");
                picker.SetItemMetadata(picker.ItemCount - 1, hull.Name);
            }
            picker.Select(0);
            picker.ItemSelected += _ => UpdateSummary();
            row.AddChild(picker);
            _hullPickers[cls] = picker;
            var count = new SpinBox { MinValue = 0, MaxValue = 6, Step = 1, Value = defaults.GetValueOrDefault(cls, 0) };
            count.ValueChanged += _ => UpdateSummary();
            row.AddChild(count);
            _counts[cls] = count;
            rows.AddChild(row);
        }
        _summary = Ui.Label("", 13, UiTheme.TextSecondary);
        root.AddChild(_summary);

        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 10);
        var defaultButton = new Button { Text = "Use default fleet", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = "Keep the game's standard mixed starting squadron." };
        defaultButton.Pressed += () => DefaultChosen?.Invoke();
        actions.AddChild(defaultButton);
        _buildButton = new Button { Text = "Build my fleet", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _buildButton.Pressed += () =>
        {
            var choices = CurrentChoices();
            FleetChosen?.Invoke(choices);
        };
        actions.AddChild(_buildButton);
        root.AddChild(actions);
        UpdateSummary();
    }

    private List<(string HullName, int Count)> CurrentChoices()
    {
        var list = new List<(string, int)>();
        foreach (var (cls, picker) in _hullPickers)
        {
            int count = (int)(_counts.TryGetValue(cls, out var box) ? box.Value : 0);
            if (count <= 0 || picker.ItemCount == 0) continue;
            list.Add((picker.GetItemMetadata(picker.Selected).AsString(), count));
        }
        return list;
    }

    private void UpdateSummary()
    {
        if (_summary is null || _buildButton is null) return;
        var choices = CurrentChoices();
        int total = choices.Sum(c => c.Count);
        float tons = 0f;
        foreach (var (cls, picker) in _hullPickers)
        {
            int count = (int)(_counts.TryGetValue(cls, out var box) ? box.Value : 0);
            if (count <= 0 || picker.ItemCount == 0) continue;
            string name = picker.GetItemMetadata(picker.Selected).AsString();
            var hull = _hulls.FirstOrDefault(h => h.Name == name);
            if (hull is not null) tons += (hull.TonnageMin + hull.TonnageMax) * 0.5f * count;
        }
        _summary.Text = $"Selected: {total} / 12 ships, about {tons:N0} t. Hulls unavailable to {_nationName} in {_year} are hidden.";
        _buildButton.Disabled = total < 1 || total > 12;
    }
}
