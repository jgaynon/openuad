using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Core;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Client.Godot;

/// <summary>One class row chosen in the own-fleet setup stage, optionally using a saved/shared design.</summary>
public sealed record FleetChoice(string HullName, int Count, string? DesignName = null);

/// <summary>New-campaign opening stage where the player chooses starting hulls/designs by class for their own fleet.</summary>
public partial class FleetCreationScreen : Control
{
    public event Action<IReadOnlyList<FleetChoice>>? FleetChosen;
    public event Action? DefaultChosen;

    private readonly LoadedGameData _data;
    private readonly ShipCatalog _catalog;
    private readonly IReadOnlyList<PartSpec> _hulls;
    private readonly string _nationId;
    private readonly string _nationName;
    private readonly int _year;
    private readonly IReadOnlyList<ShipBlueprint> _designs;
    private readonly Dictionary<string, OptionButton> _hullPickers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OptionButton> _designPickers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SpinBox> _counts = new(StringComparer.Ordinal);
    private Label? _summary;
    private Button? _buildButton;

    public FleetCreationScreen(LoadedGameData data, ShipCatalog catalog, IReadOnlyList<PartSpec> hulls,
        string nationId, string nationName, int year, IReadOnlyList<ShipBlueprint>? designs = null)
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
        _designs = (designs ?? Array.Empty<ShipBlueprint>()).Where(d => d is { Name.Length: > 0, PlacedParts.Count: > 0 })
            .GroupBy(d => d.Name, StringComparer.Ordinal).Select(g => g.First()).ToList();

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

        root.AddChild(Ui.Label(Loc.Format("fleet.createTitle", $"Create your own fleet - {_nationName}, {year}", _nationName, year), UiTheme.FontSizeTitle, UiTheme.Accent));
        var intro = Ui.Label(Loc.T("fleet.intro", "Choose the starting ships of your navy. Hulls are limited to those your nation can build in the start year; up to 12 ships in total. Saved/shared designs matching a class can equip its starting ships."),
            13, UiTheme.TextPrimary);
        intro.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        root.AddChild(intro);

        var (card, box) = Ui.Panel(Loc.T("fleet.title", "Starting fleet"));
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
            var designPicker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            designPicker.AddItem(Loc.T("fleet.standardOutfit", "Standard outfit"));
            designPicker.SetItemMetadata(0, "");
            var matchingDesigns = _designs.Where(d => catalog.Parts.TryGetValue(d.HullPartName, out var dh) &&
                dh.Params.ShipType.Equals(cls, StringComparison.OrdinalIgnoreCase) &&
                MissionBuilder.IsHullAvailable(data, catalog, dh, nationId, year)).ToList();
            foreach (var design in matchingDesigns)
            {
                designPicker.AddItem(design.Name);
                designPicker.SetItemMetadata(designPicker.ItemCount - 1, design.Name);
            }
            designPicker.Select(0);
            designPicker.Disabled = matchingDesigns.Count == 0;
            designPicker.TooltipText = matchingDesigns.Count == 0
                ? Loc.T("fleet.noDesignTip", "No saved/shared design matching this class and year.")
                : Loc.T("fleet.designTip", "Start ships of this class from a saved/shared design or the standard outfit.");
            designPicker.ItemSelected += _ => UpdateSummary();
            row.AddChild(designPicker);
            _designPickers[cls] = designPicker;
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
        var defaultButton = new Button { Text = Loc.T("fleet.default", "Use default fleet"), SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = Loc.T("fleet.defaultTip", "Keep the game's standard mixed starting squadron.") };
        defaultButton.Pressed += () => DefaultChosen?.Invoke();
        actions.AddChild(defaultButton);
        _buildButton = new Button { Text = Loc.T("fleet.build", "Build my fleet"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _buildButton.Pressed += () =>
        {
            var choices = CurrentChoices();
            FleetChosen?.Invoke(choices);
        };
        actions.AddChild(_buildButton);
        root.AddChild(actions);
        UpdateSummary();
    }

    private List<FleetChoice> CurrentChoices()
    {
        var list = new List<FleetChoice>();
        foreach (var (cls, picker) in _hullPickers)
        {
            int count = (int)(_counts.TryGetValue(cls, out var box) ? box.Value : 0);
            if (count <= 0 || picker.ItemCount == 0) continue;
            string? design = null;
            if (_designPickers.TryGetValue(cls, out var designPicker) && !designPicker.Disabled && designPicker.ItemCount > 0)
            {
                string value = designPicker.GetItemMetadata(designPicker.Selected).AsString();
                if (value.Length > 0) design = value;
            }
            list.Add(new FleetChoice(picker.GetItemMetadata(picker.Selected).AsString(), count, design));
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
        int designed = choices.Count(c => c.DesignName is not null);
        _summary.Text = $"Selected: {total} / 12 ships, about {tons:N0} t, {designed} class{(designed == 1 ? "" : "es")} using saved/shared designs. " +
            $"Hulls unavailable to {_nationName} in {_year} are hidden.";
        _buildButton.Disabled = total < 1 || total > 12;
    }
}
