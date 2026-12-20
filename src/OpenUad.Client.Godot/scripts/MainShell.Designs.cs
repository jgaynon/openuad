using System;
using System.Linq;
using Godot;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private VBoxContainer? _designList;
    private bool _cliDesignLoaded;

    /// <summary>The Designs panel over the top left of the constructor's view, as in the original.</summary>
    private Control BuildDesignsPanel()
    {
        var panel = new PanelContainer { OffsetLeft = 8f, OffsetTop = 8f, CustomMinimumSize = new Vector2(250, 0) };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.09f, 0.11f, 0.13f, 0.82f), ContentMarginLeft = 8, ContentMarginRight = 8,
            ContentMarginTop = 6, ContentMarginBottom = 8, CornerRadiusTopLeft = 4, CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4, CornerRadiusBottomRight = 4,
        });
        var box = new VBoxContainer();
        var title = new Label { Text = "Designs" };
        title.AddThemeFontSizeOverride("font_size", 18);
        box.AddChild(title);
        box.AddChild(new HSeparator());
        _designList = new VBoxContainer();
        box.AddChild(_designList);
        panel.AddChild(box);
        return panel;
    }

    /// <summary>Lists the player's designs; choosing one loads its hull, tonnage, speed, armour and characteristics.</summary>
    private void RefreshDesignList()
    {
        if (_designList is null) return;
        foreach (var child in _designList.GetChildren()) child.QueueFree();
        var player = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        var designs = player is null ? Array.Empty<NationDesign>() : DesignLibrary.Designs(player).ToArray();
        if (designs.Length == 0)
        {
            _designList.AddChild(new Label { Text = "No designs yet", Modulate = new Color(1f, 1f, 1f, 0.6f) });
            return;
        }
        foreach (var entry in designs.Take(10))
        {
            var hull = _hulls.FirstOrDefault(h => h.Name == entry.Design.HullPartName);
            string name = hull?.DisplayName ?? entry.Design.HullPartName;
            var button = new Button
            {
                Text = $"{entry.ShipClass.ToUpperInvariant()} {name} · {entry.Design.TargetDisplacementTons:N0} t" + (entry.Ships > 1 ? $" ×{entry.Ships}" : ""),
                Alignment = HorizontalAlignment.Left,
                Disabled = hull is null,
                TooltipText = hull is null ? "This design's hull is not in the game files." : "Load this design",
            };
            var design = entry.Design;
            button.Pressed += () => LoadDesign(design);
            _designList.AddChild(button);
        }
        if (designs.Length > 10) _designList.AddChild(new Label { Text = $"and {designs.Length - 10} more" });
        // --load-design N loads the player's Nth design (from 1) once, to check the list in screenshots.
        if (!_cliDesignLoaded && int.TryParse(CliValue("--load-design"), out int pick) && pick >= 1 && pick <= designs.Length)
        {
            _cliDesignLoaded = true;
            LoadDesign(designs[pick - 1].Design);
        }
    }

    private void LoadDesign(ShipBlueprint design)
    {
        int at = _hulls.FindIndex(h => h.Name == design.HullPartName);
        if (at < 0) return;
        _hullMeshSelector.Selected = at + 1;
        ApplyHullLimits();
        _displacementSlider.SetValueNoSignal(design.TargetDisplacementTons);
        Rebuild3DShipPreview();
        _speedSlider.SetValueNoSignal(design.DesignSpeedKnots);
        _beltSlider.SetValueNoSignal(design.Armor.BeltInches);
        _rangeSlider.SetValueNoSignal(design.OperatingRange);
        _bulkheadsSlider.SetValueNoSignal(design.Survivability);
        _quartersSlider.SetValueNoSignal(design.Quarters);
        RefreshDesignerStats();
    }
}
