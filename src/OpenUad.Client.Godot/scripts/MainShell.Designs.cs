using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Core;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private GridContainer? _designList;
    private bool _cliDesignLoaded;
    private bool _persistentDesignsLoaded;
    private readonly List<ShipBlueprint> _savedDesigns = new();

    private static string SavedDesignsPath => ProjectSettings.GlobalizePath("user://saved-designs.json");

    /// <summary>The Designs card over the left of the constructor's view: a thumbnail grid as in the original.</summary>
    private Control BuildDesignsPanel()
    {
        var (panel, box) = Ui.Panel("Designs");
        panel.MouseFilter = MouseFilterEnum.Stop;
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, 96),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        box.AddChild(scroll);
        _designList = new GridContainer { Columns = 3, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _designList.AddThemeConstantOverride("h_separation", 5);
        _designList.AddThemeConstantOverride("v_separation", 5);
        scroll.AddChild(_designList);
        var obsoleteButton = new Button { Text = "Mark/restore design obsolete",
            TooltipText = "Mark the saved version of the current design obsolete (blocks new orders) or restore it." };
        obsoleteButton.Pressed += ToggleObsoleteCurrentDesign;
        box.AddChild(obsoleteButton);
        return panel;
    }

    private Button DesignTileButton(string shipClass, string title, float tons, bool newDesign, Action pressed, string? tooltip = null)
    {
        var tile = new Button
        {
            CustomMinimumSize = new Vector2(106, 82),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipText = true,
            TooltipText = tooltip ?? title,
            FocusMode = FocusModeEnum.None,
        };
        tile.Pressed += pressed;
        var thumb = new DesignThumbnail
        {
            ShipClass = shipClass,
            Title = title,
            Tons = tons,
            NewDesign = newDesign,
        };
        tile.AddChild(thumb);
        thumb.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        return tile;
    }

    /// <summary>Lists the player's designs as thumbnail tiles; choosing one loads its hull, tonnage, speed and armour.</summary>
    private void RefreshDesignList()
    {
        if (_designList is null) return;
        EnsurePersistentDesignsLoaded();
        foreach (var child in _designList.GetChildren()) child.QueueFree();
        var player = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        var designs = new List<(string ShipClass, ShipBlueprint Design, int Ships, bool Obsolete)>();
        if (player is not null)
        {
            foreach (var entry in DesignLibrary.Designs(player))
                designs.Add((entry.ShipClass, entry.Design, entry.Ships, entry.Obsolete));
            foreach (var saved in player.Designs)
            {
                var hull = _hulls.FirstOrDefault(h => h.Name == saved.HullPartName);
                designs.Insert(0, (hull?.Params.ShipType ?? "ship", saved, 0,
                    _sim.IsDesignObsolete(player, saved.Name)));
            }
        }
        foreach (var saved in _savedDesigns)
        {
            if (player is not null && player.Designs.Any(d => string.Equals(d.Name, saved.Name, StringComparison.Ordinal))) continue;
            var hull = _hulls.FirstOrDefault(h => h.Name == saved.HullPartName);
            designs.Insert(0, (hull?.Params.ShipType ?? "ship", saved, 0,
                player is not null && _sim.IsDesignObsolete(player, saved.Name)));
        }
        if (designs.Count == 0 && player is not null)
            _designList.AddChild(new Label { Text = "No designs yet", Modulate = new Color(1f, 1f, 1f, 0.6f) });
        foreach (var (shipClass, design, ships, obsolete) in designs.Take(12))
        {
            var hull = _hulls.FirstOrDefault(h => h.Name == design.HullPartName);
            string className = shipClass.ToUpperInvariant();
            string name = design.Name + (ships > 1 ? $" x{ships}" : "") + (obsolete ? " [obsolete]" : "");
            var button = DesignTileButton(className, name, design.TargetDisplacementTons, false, () => LoadDesign(design),
                hull is null ? "This design's hull is not in the game files." : $"Load {name}");
            button.Disabled = hull is null;
            _designList.AddChild(button);
        }
        var newTile = DesignTileButton("NEW", "New Design", 0f, true, StartNewDesign, "Start a new design from the default hull");
        _designList.AddChild(newTile);
        if (designs.Count > 12) _designList.AddChild(new Label { Text = $"and {designs.Count - 12} more" });
        // --load-design N loads the player's Nth design (from 1) once, to check the list in screenshots.
        if (!_cliDesignLoaded && int.TryParse(CliValue("--load-design"), out int pick) && pick >= 1 && pick <= designs.Count)
        {
            _cliDesignLoaded = true;
            LoadDesign(designs[pick - 1].Design);
        }
    }

    private void StartNewDesign()
    {
        if (_hulls.Count == 0) return;
        int at = _hulls.FindIndex(h => h.Name.Equals("bc_5_britain", StringComparison.OrdinalIgnoreCase));
        if (at < 0) at = 0;
        SelectHullPartIndex(at);
        _selectedComponents.Clear();
        _customParts.Clear();
        _beamPercent = _draughtPercent = 0f;
        OnHullSelected();
        RefreshComponentsPanel();
        RefreshArmourAndPartsPanel();
    }

    private void SaveCurrentDesign()
    {
        if (_ship is null)
        {
            _fleetAdditionStatus.Text = "Select a hull before saving a design.";
            return;
        }
        var blueprint = ConstructorBlueprint(_ship);
        blueprint = blueprint with { Name = blueprint.Name + " (Custom)" };
        // Keep the session list the playtest harness inspects, and save the design with the campaign when possible.
        _savedDesigns.Insert(0, blueprint);
        if (_savedDesigns.Count > 12) _savedDesigns.RemoveAt(_savedDesigns.Count - 1);
        var player = _sim?.Nations.FirstOrDefault(n => n.IsHuman);
        if (player is not null) _sim!.SavePlayerDesign(player, blueprint);
        PersistSavedDesigns();
        RefreshDesignList();
        _fleetAdditionStatus.Text = $"Saved design: {blueprint.Name}.";
    }

    private void EnsurePersistentDesignsLoaded()
    {
        if (_persistentDesignsLoaded) return;
        _persistentDesignsLoaded = true;
        foreach (var design in DesignPoolStore.Load(SavedDesignsPath))
        {
            if (_savedDesigns.Any(d => string.Equals(d.Name, design.Name, StringComparison.Ordinal))) continue;
            _savedDesigns.Add(design);
        }
        if (_savedDesigns.Count > 12) _savedDesigns.RemoveRange(12, _savedDesigns.Count - 12);
    }

    private void PersistSavedDesigns()
    {
        DesignPoolStore.Save(SavedDesignsPath, _savedDesigns, out string? error, maximum: 12);
        if (error is not null && _poolStatus is not null) _poolStatus.Text = $"Cannot save design library: {error}";
    }

    private void ToggleObsoleteCurrentDesign()
    {
        if (_ship is null || _sim is null) return;
        var player = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (player is null) return;
        string name = ConstructorBlueprint(_ship).Name + " (Custom)";
        if (!player.Designs.Any(d => string.Equals(d.Name, name, StringComparison.Ordinal)))
        {
            _fleetAdditionStatus.Text = "Save the design before marking it obsolete.";
            return;
        }
        bool obsolete = _sim.IsDesignObsolete(player, name);
        _sim.SetDesignObsolete(player, name, !obsolete);
        RefreshDesignList();
        _fleetAdditionStatus.Text = obsolete ? $"Restored design: {name}." : $"Marked design obsolete: {name}.";
    }

    private void LoadDesign(ShipBlueprint design)
    {
        int at = _hulls.FindIndex(h => h.Name == design.HullPartName);
        if (at < 0) return;
        SelectHullPartIndex(at);
        ApplyHullLimits();
        _displacementSlider.SetValueNoSignal(design.TargetDisplacementTons);
        _selectedComponents.Clear();
        foreach (string component in design.ComponentNames) _selectedComponents.Add(component);
        _customParts.Clear();
        foreach (var placed in design.PlacedParts) _customParts[placed.MountKey] = placed;
        _armorScheme = design.Armor;
        _beamPercent = design.BeamPercent;
        _draughtPercent = design.DraughtPercent;
        RefreshArmourAndPartsPanel();
        _beltSlider.SetValueNoSignal(design.Armor.BeltInches);
        SetArmorSchemeFromDesign(design);
        Rebuild3DShipPreview();
        _speedSlider.SetValueNoSignal(design.DesignSpeedKnots);
        _rangeSlider.SetValueNoSignal(design.OperatingRange);
        _bulkheadsSlider.SetValueNoSignal(design.Survivability);
        _quartersSlider.SetValueNoSignal(design.Quarters);
        RefreshComponentsPanel();
        RefreshDesignerStats();
        CommitDesignerState();
    }
}
