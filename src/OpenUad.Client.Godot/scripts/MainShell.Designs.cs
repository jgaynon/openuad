using System;
using System.Linq;
using Godot;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private VBoxContainer? _designList;
    private bool _cliDesignLoaded;

    /// <summary>The Designs card over the left of the constructor's view, as in the original.</summary>
    private Control BuildDesignsPanel()
    {
        var (panel, box) = Ui.Panel("Designs");
        panel.MouseFilter = MouseFilterEnum.Stop;
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, 80),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        box.AddChild(scroll);
        _designList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _designList.AddThemeConstantOverride("separation", 4);
        scroll.AddChild(_designList);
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
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                ClipText = true,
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
