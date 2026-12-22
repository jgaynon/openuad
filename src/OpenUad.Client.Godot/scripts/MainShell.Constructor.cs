using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Assets;
using OpenUad.Core;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private readonly Dictionary<string, PlacedPart> _customParts = new(StringComparer.Ordinal);
    private ArmorScheme _armorScheme = new(BeltInches: 11f, BeltExtendedInches: 3.85f, DeckInches: 2.75f,
        DeckExtendedInches: 1.1f, ConningTowerInches: 11f, SuperstructureInches: 0.55f, TurretInches: 11f,
        TurretTopInches: 3.85f, BarbetteInches: 9.9f, SecondaryTurretInches: 2.2f);
    private float _beamPercent, _draughtPercent;
    private HSlider? _beamSlider, _draughtSlider;
    private Label? _beamLabel, _draughtLabel;
    private readonly Dictionary<string, (HSlider Slider, Label Label)> _armorSliders = new(StringComparer.Ordinal);
    private OptionButton? _mountPicker, _partPicker;
    private Label? _partsStatus, _partsList;
    private Button? _addPartButton, _removePartButton;
    private SpinBox? _partOffsetX, _partOffsetY, _partOffsetZ, _partYaw;
    private SpinBox? _partCaliber, _partBarrels, _partBore, _partLength;
    private Label? _poolStatus;
    private bool _updatingPartTransform;
    private bool _updatingGunFields;
    private GunFittingDialog? _gunFittingDialog;
    private string? _selectedMountKey;

    private static readonly (string Key, string Label)[] ArmorZoneList =
    {
        ("Belt", "Main belt"), ("BeltExtended", "Extended belt"), ("Deck", "Main deck"),
        ("DeckExtended", "Extended deck"), ("ConningTower", "Conning tower"),
        ("Superstructure", "Superstructure"), ("Turret", "Turret side"), ("TurretTop", "Turret top"),
        ("Barbette", "Barbette"), ("SecondaryTurret", "Secondary turret"),
        ("InnerBelt1", "Inner belt 1st"), ("InnerBelt2", "Inner belt 2nd"), ("InnerBelt3", "Inner belt 3rd"),
        ("InnerDeck1", "Inner deck 1st"), ("InnerDeck2", "Inner deck 2nd"), ("InnerDeck3", "Inner deck 3rd"),
        ("BeltBow", "Belt bow"), ("BeltStern", "Belt stern"), ("DeckBow", "Deck bow"), ("DeckStern", "Deck stern"),
    };

    public static float ArmorValue(ArmorScheme a, string key) => key switch
    {
        "Belt" => a.BeltInches, "BeltExtended" => a.BeltExtendedInches, "Deck" => a.DeckInches,
        "DeckExtended" => a.DeckExtendedInches, "ConningTower" => a.ConningTowerInches,
        "Superstructure" => a.SuperstructureInches, "Turret" => a.TurretInches, "TurretTop" => a.TurretTopInches,
        "Barbette" => a.BarbetteInches, "SecondaryTurret" => a.SecondaryTurretInches,
        "InnerBelt1" => a.InnerBelt.FirstInches, "InnerBelt2" => a.InnerBelt.SecondInches, "InnerBelt3" => a.InnerBelt.ThirdInches,
        "InnerDeck1" => a.InnerDeck.FirstInches, "InnerDeck2" => a.InnerDeck.SecondInches, "InnerDeck3" => a.InnerDeck.ThirdInches,
        "BeltBow" => a.BeltBowInches ?? a.BeltExtendedInches, "BeltStern" => a.BeltSternInches ?? a.BeltExtendedInches,
        "DeckBow" => a.DeckBowInches ?? a.DeckExtendedInches, "DeckStern" => a.DeckSternInches ?? a.DeckExtendedInches,
        _ => 0f,
    };

    public static ArmorScheme SetArmorValue(ArmorScheme a, string key, float v) => key switch
    {
        "Belt" => a with { BeltInches = v }, "BeltExtended" => a with { BeltExtendedInches = v },
        "Deck" => a with { DeckInches = v }, "DeckExtended" => a with { DeckExtendedInches = v },
        "ConningTower" => a with { ConningTowerInches = v }, "Superstructure" => a with { SuperstructureInches = v },
        "Turret" => a with { TurretInches = v }, "TurretTop" => a with { TurretTopInches = v },
        "Barbette" => a with { BarbetteInches = v }, "SecondaryTurret" => a with { SecondaryTurretInches = v },
        "InnerBelt1" => a with { InnerBelt = a.InnerBelt with { FirstInches = v } },
        "InnerBelt2" => a with { InnerBelt = a.InnerBelt with { SecondInches = v } },
        "InnerBelt3" => a with { InnerBelt = a.InnerBelt with { ThirdInches = v } },
        "InnerDeck1" => a with { InnerDeck = a.InnerDeck with { FirstInches = v } },
        "InnerDeck2" => a with { InnerDeck = a.InnerDeck with { SecondInches = v } },
        "InnerDeck3" => a with { InnerDeck = a.InnerDeck with { ThirdInches = v } },
        "BeltBow" => a with { BeltBowInches = v }, "BeltStern" => a with { BeltSternInches = v },
        "DeckBow" => a with { DeckBowInches = v }, "DeckStern" => a with { DeckSternInches = v },
        _ => a,
    };

    private Control BuildArmourAndPartsPanel()
    {
        var (card, box) = Ui.Panel("Armour & Parts");
        card.MouseFilter = MouseFilterEnum.Stop;
        box.AddThemeConstantOverride("separation", 4);

        _beamLabel = Ui.Label("Beam: 0%", 12, UiTheme.TextSecondary);
        box.AddChild(_beamLabel);
        _beamSlider = new HSlider { MinValue = -20, MaxValue = 20, Step = 1, Value = 0, FocusMode = FocusModeEnum.None,
            TooltipText = "Hull beam slider in percent; wider beams carry more weight and change ship handling." };
        _beamSlider.ValueChanged += v =>
        {
            _beamPercent = (float)v;
            if (_beamLabel is not null) _beamLabel.Text = $"Beam: {_beamPercent:+0;-0;0}%";
            RefreshDesignerStats();
            CommitDesignerState();
        };
        box.AddChild(_beamSlider);

        _draughtLabel = Ui.Label("Draught: 0%", 12, UiTheme.TextSecondary);
        box.AddChild(_draughtLabel);
        _draughtSlider = new HSlider { MinValue = -20, MaxValue = 20, Step = 1, Value = 0, FocusMode = FocusModeEnum.None,
            TooltipText = "Hull draught slider in percent; more draught carries more weight." };
        _draughtSlider.ValueChanged += v =>
        {
            _draughtPercent = (float)v;
            if (_draughtLabel is not null) _draughtLabel.Text = $"Draught: {_draughtPercent:+0;-0;0}%";
            RefreshDesignerStats();
            CommitDesignerState();
        };
        box.AddChild(_draughtSlider);

        box.AddChild(new HSeparator());
        var armourScroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, 180),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        box.AddChild(armourScroll);
        var armourList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        armourList.AddThemeConstantOverride("separation", 2);
        armourScroll.AddChild(armourList);
        foreach (var (key, label) in ArmorZoneList)
        {
            string zone = key;
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 4);
            var name = Ui.Label(label, 11, UiTheme.TextSecondary);
            name.CustomMinimumSize = new Vector2(118, 0);
            row.AddChild(name);
            var slider = new HSlider { MinValue = 0, MaxValue = 24, Step = 0.25, Value = ArmorValue(_armorScheme, key), FocusMode = FocusModeEnum.None,
                SizeFlagsHorizontal = SizeFlags.ExpandFill };
            var value = Ui.Label($"{ArmorValue(_armorScheme, key):F1}\"", 11, UiTheme.TextPrimary);
            value.CustomMinimumSize = new Vector2(42, 0);
            slider.SetValueNoSignal(ArmorValue(_armorScheme, key));
            slider.ValueChanged += v =>
            {
                _armorScheme = SetArmorValue(_armorScheme, zone, (float)v);
                if (zone == "Belt") _beltSlider?.SetValueNoSignal((float)v);
                value.Text = $"{(float)v:F1}\"";
                RefreshDesignerStats();
                CommitDesignerState();
            };
            row.AddChild(slider);
            row.AddChild(value);
            armourList.AddChild(row);
            _armorSliders[zone] = (slider, value);
        }

        box.AddChild(new HSeparator());
        box.AddChild(Ui.Label("Part layout: choose a mount and a part compatible with it.", 11, UiTheme.TextSecondary));
        _mountPicker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _mountPicker.ItemSelected += _ => RefreshPartChoices();
        box.AddChild(_mountPicker);
        _partPicker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        box.AddChild(_partPicker);
        var partButtons = new HBoxContainer();
        partButtons.AddThemeConstantOverride("separation", 6);
        _addPartButton = new Button { Text = "Add / replace part", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _addPartButton.Pressed += AddSelectedPart;
        _removePartButton = new Button { Text = "Remove part", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _removePartButton.Pressed += RemoveSelectedPart;
        partButtons.AddChild(_addPartButton);
        partButtons.AddChild(_removePartButton);
        box.AddChild(partButtons);
        _partsStatus = Ui.Label("", 11, UiTheme.TextSecondary);
        _partsStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(_partsStatus);
        _partsList = Ui.Label("", 11, UiTheme.TextSecondary);
        _partsList.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(_partsList);
        // Free placement: nudge and rotate the mounted part around its hull mount point.
        var transformGrid = new GridContainer { Columns = 4 };
        transformGrid.AddThemeConstantOverride("h_separation", 4);
        transformGrid.AddThemeConstantOverride("v_separation", 2);
        box.AddChild(transformGrid);
        SpinBox OffsetBox(string title, float min, float max, float step)
        {
            transformGrid.AddChild(Ui.Label(title, 11, UiTheme.TextSecondary));
            var spin = new SpinBox { MinValue = min, MaxValue = max, Step = step, Value = 0, CustomMinimumSize = new Vector2(66, 0),
                TooltipText = $"{title} offset from the hull mount (metres or degrees)." };
            spin.ValueChanged += _ => ApplyPartTransformFromControls();
            transformGrid.AddChild(spin);
            return spin;
        }
        _partOffsetX = OffsetBox("X", -60f, 60f, 0.25f);
        _partOffsetY = OffsetBox("Y", -30f, 30f, 0.25f);
        _partOffsetZ = OffsetBox("Z", -180f, 180f, 0.25f);
        _partYaw = OffsetBox("Yaw", -180f, 180f, 5f);

        // Per-gun fitting: calibre override, barrel count, bore widening and barrel-length step.
        box.AddChild(Ui.Label("Gun fitting (selected mount)", 11, UiTheme.TextSecondary));
        var gunGrid = new GridContainer { Columns = 4 };
        gunGrid.AddThemeConstantOverride("h_separation", 4);
        gunGrid.AddThemeConstantOverride("v_separation", 2);
        box.AddChild(gunGrid);
        SpinBox GunBox(string title, float min, float max, float step, string tooltip)
        {
            gunGrid.AddChild(Ui.Label(title, 11, UiTheme.TextSecondary));
            var spin = new SpinBox { MinValue = min, MaxValue = max, Step = step, Value = 0, CustomMinimumSize = new Vector2(66, 0),
                TooltipText = tooltip };
            spin.ValueChanged += _ => ApplyGunFieldsFromControls();
            gunGrid.AddChild(spin);
            return spin;
        }
        _partCaliber = GunBox("Cal", 0f, 24f, 0.25f, "Calibre override in inches (0 uses the part's own calibre).");
        _partBarrels = GunBox("Barrels", 0f, 6f, 1f, "Barrel count override (0 uses the part's own barrel count).");
        _partBore = GunBox("Bore", -1f, 1f, 0.1f, "Bore widening/narrowing in inches toward the next/previous calibre.");
        _partLength = GunBox("Length", -20f, 20f, 1f, "Barrel length step (0 standard, positive longer, negative shorter).");
        var constructorTools = new HBoxContainer();
        constructorTools.AddThemeConstantOverride("separation", 4);
        box.AddChild(constructorTools);
        var resetPlacement = new Button
        {
            Text = Loc.T("constructor.resetPlacement", "Reset placement"),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = "Move the selected part back to its hull mount with zero rotation.",
        };
        resetPlacement.Pressed += ResetSelectedPartPlacement;
        constructorTools.AddChild(resetPlacement);
        var resetGun = new Button
        {
            Text = Loc.T("constructor.resetGun", "Reset gun"),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = "Clear the selected gun's calibre, barrel, bore and length overrides.",
        };
        resetGun.Pressed += ResetSelectedGunFitting;
        constructorTools.AddChild(resetGun);
        var applyGun = new Button
        {
            Text = Loc.T("constructor.applyGun", "Apply gun to same type"),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = "Copy the selected gun's fitting overrides to all mounted parts using the same part type.",
        };
        applyGun.Pressed += ApplySelectedGunFittingToSameType;
        constructorTools.AddChild(applyGun);
        var gunDialogButton = new Button
        {
            Text = Loc.T("constructor.gunDialog", "Gun fitting..."),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = Loc.T("constructor.gunDialogTip",
                "Open a dialog to edit calibre, barrels, bore and barrel length for the selected gun."),
        };
        gunDialogButton.Pressed += OpenSelectedGunFittingDialog;
        constructorTools.AddChild(gunDialogButton);
        var poolRow = new HBoxContainer();
        poolRow.AddThemeConstantOverride("separation", 6);
        box.AddChild(poolRow);
        var shareButton = new Button { Text = "Share design", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = "Add the current design to the local shared design pool (user://shared-designs.json)." };
        shareButton.Pressed += ShareCurrentDesign;
        poolRow.AddChild(shareButton);
        var importButton = new Button { Text = "Import shared", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = "Add every design from the local shared design pool to this campaign." };
        importButton.Pressed += ImportSharedDesigns;
        poolRow.AddChild(importButton);
        _poolStatus = Ui.Label("", 11, UiTheme.TextSecondary);
        _poolStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(_poolStatus);

        // Connect the new sliders to the constructor's undo system.
        foreach (var slider in new[] { _beamSlider, _draughtSlider })
            if (slider is not null)
            {
                slider.DragStarted += () => _designerDragging = true;
                slider.DragEnded += _ => { _designerDragging = false; CommitDesignerState(); };
            }
        foreach (var (slider, _) in _armorSliders.Values)
        {
            slider.DragStarted += () => _designerDragging = true;
            slider.DragEnded += _ => { _designerDragging = false; CommitDesignerState(); };
        }
        RefreshArmourAndPartsPanel();
        return card;
    }

    private void RefreshArmourAndPartsPanel()
    {
        var hull = SelectedHull;
        if (_beamSlider is not null)
        {
            float min = hull is not null && hull.BeamMax > hull.BeamMin ? hull.BeamMin : -20f;
            float max = hull is not null && hull.BeamMax > hull.BeamMin ? hull.BeamMax : 20f;
            _beamSlider.MinValue = min; _beamSlider.MaxValue = max;
            _beamSlider.Editable = max > min;
            _beamSlider.SetValueNoSignal(Math.Clamp(_beamPercent, min, max));
        }
        if (_draughtSlider is not null)
        {
            float min = hull is not null && hull.DraughtMax > hull.DraughtMin ? hull.DraughtMin : -20f;
            float max = hull is not null && hull.DraughtMax > hull.DraughtMin ? hull.DraughtMax : 20f;
            _draughtSlider.MinValue = min; _draughtSlider.MaxValue = max;
            _draughtSlider.Editable = max > min;
            _draughtSlider.SetValueNoSignal(Math.Clamp(_draughtPercent, min, max));
        }
        if (_beamLabel is not null) _beamLabel.Text = $"Beam: {_beamPercent:+0;-0;0}%";
        if (_draughtLabel is not null) _draughtLabel.Text = $"Draught: {_draughtPercent:+0;-0;0}%";
        foreach (var (key, (slider, label)) in _armorSliders)
        {
            float value = ArmorValue(_armorScheme, key);
            slider.SetValueNoSignal(Math.Clamp(value, (float)slider.MinValue, (float)slider.MaxValue));
            label.Text = $"{value:F1}\"";
        }
        RefreshPartMounts();
        RefreshPartsStatus();
    }

    private void SyncArmourSlidersFromScheme()
    {
        foreach (var (key, (slider, label)) in _armorSliders)
        {
            float value = ArmorValue(_armorScheme, key);
            slider.SetValueNoSignal(Math.Clamp(value, (float)slider.MinValue, (float)slider.MaxValue));
            label.Text = $"{value:F1}\"";
        }
    }

    private void RefreshPartMounts()
    {
        if (_mountPicker is null) return;
        string? previous = _selectedMountKey;
        _mountPicker.Clear();
        if (SelectedHull is not { } hull || !_shipCatalog.MountsByParent.TryGetValue(hull.Name, out var mounts) || mounts.Count == 0)
        {
            _selectedMountKey = null;
            RefreshPartChoices();
            return;
        }
        foreach (var mount in mounts.Where(m => m.Enabled).OrderByDescending(m => m.PosZ).ThenBy(m => m.Index))
        {
            _mountPicker.AddItem($"{mount.Key}  [{string.Join("/", mount.Accepts)}]");
            _mountPicker.SetItemMetadata(_mountPicker.ItemCount - 1, mount.Key);
            if (mount.Key == previous) _mountPicker.Selected = _mountPicker.ItemCount - 1;
        }
        if (_mountPicker.ItemCount > 0 && _mountPicker.Selected < 0) _mountPicker.Selected = 0;
        _selectedMountKey = _mountPicker.ItemCount > 0 ? _mountPicker.GetItemMetadata(_mountPicker.Selected).AsString() : null;
        RefreshPartChoices();
    }

    private void RefreshPartChoices()
    {
        if (_partPicker is null) return;
        _partPicker.Clear();
        if (_mountPicker is null || _mountPicker.ItemCount == 0 || SelectedHull is not { } hull)
        {
            RefreshPartsStatus();
            return;
        }
        _selectedMountKey = _mountPicker.GetItemMetadata(_mountPicker.Selected).AsString();
        if (!_shipCatalog.Mounts.TryGetValue(_selectedMountKey, out var mount)) return;
        var player = _sim?.Nations.FirstOrDefault(n => n.IsHuman);
        foreach (var part in DesignRules.PartsForMount(_shipCatalog, mount, hull, player, _sim?.DesignUnlocks))
        {
            string name = part.DisplayName.Length > 0 ? part.DisplayName : part.Name;
            _partPicker.AddItem($"{name}  [{part.Name}]");
            _partPicker.SetItemMetadata(_partPicker.ItemCount - 1, part.Name);
        }
        if (_partPicker.ItemCount > 0) _partPicker.Selected = 0;
        RefreshPartsStatus();
    }

    private void EnsureCustomPartsSeeded()
    {
        if (_customParts.Count > 0 || _ship is null) return;
        var bp = ConstructorBlueprint(_ship);
        foreach (var placed in bp.PlacedParts) _customParts[placed.MountKey] = placed;
    }

    private void AddSelectedPart()
    {
        if (_ship is null || _mountPicker is null || _partPicker is null || _mountPicker.ItemCount == 0 || _partPicker.ItemCount == 0) return;
        EnsureCustomPartsSeeded();
        string mount = _mountPicker.GetItemMetadata(_mountPicker.Selected).AsString();
        string part = _partPicker.GetItemMetadata(_partPicker.Selected).AsString();
        if (!_shipCatalog.Parts.TryGetValue(part, out var spec)) return;
        if (_sim?.DesignUnlocks is { HasPartUnlocks: true } unlocks && _sim.Nations.FirstOrDefault(n => n.IsHuman) is { } player &&
            !unlocks.IsPartUnlocked(player, part))
        {
            if (_partsStatus is not null) _partsStatus.Text = $"{part} has not been researched.";
            return;
        }
        _customParts[mount] = new PlacedPart(mount, part) { Grade = Math.Clamp(SelectedHull?.Params.Generation ?? 1, 1, 5) };
        Rebuild3DShipPreview();
        RefreshDesignerStats();
        RefreshPartsStatus();
        CommitDesignerState();
    }

    private void RemoveSelectedPart()
    {
        if (_ship is null || _mountPicker is null || _mountPicker.ItemCount == 0) return;
        EnsureCustomPartsSeeded();
        string mount = _mountPicker.GetItemMetadata(_mountPicker.Selected).AsString();
        if (_customParts.Remove(mount))
        {
            Rebuild3DShipPreview();
            RefreshDesignerStats();
            RefreshPartsStatus();
            CommitDesignerState();
        }
    }

    private void RefreshPartsStatus()
    {
        if (_partsStatus is null) return;
        if (_mountPicker is null || _mountPicker.ItemCount == 0)
        {
            _partsStatus.Text = "No mount points on this hull.";
            if (_partsList is not null) _partsList.Text = "";
            return;
        }
        string? mount = _mountPicker.GetItemMetadata(_mountPicker.Selected).AsString();
        string? current = _customParts.TryGetValue(mount ?? "", out var placed) ? placed.PartName : null;
        _partsStatus.Text = current is not null ? $"Mounted on {mount}: {current}" : $"Empty mount: {mount}";
        PlacedPart? selectedPlaced = mount is not null && _customParts.TryGetValue(mount, out var placedOnMount) ? placedOnMount : null;
        SyncPartTransformFields(selectedPlaced);
        SyncGunFields(mount, selectedPlaced);
        if (_partsList is not null)
        {
            var summary = _customParts.Count > 0
                ? _customParts.Values.GroupBy(p => p.PartName).Select(g => $"{g.Key} x{g.Count()}")
                : (_ship?.Fittings.GroupBy(f => f.Part.Name).Select(g => $"{g.Key} x{g.Count()}") ?? Enumerable.Empty<string>());
            _partsList.Text = "Parts: " + string.Join(", ", summary.Take(14)) + (summary.Count() > 14 ? " ..." : "");
        }
    }

    private void SyncPartTransformFields(PlacedPart? placed)
    {
        if (_partOffsetX is null || _partOffsetY is null || _partOffsetZ is null || _partYaw is null) return;
        _updatingPartTransform = true;
        try
        {
            _partOffsetX.SetValueNoSignal(placed?.OffsetX ?? 0f);
            _partOffsetY.SetValueNoSignal(placed?.OffsetY ?? 0f);
            _partOffsetZ.SetValueNoSignal(placed?.OffsetZ ?? 0f);
            _partYaw.SetValueNoSignal(placed?.YawOffset ?? 0f);
        }
        finally { _updatingPartTransform = false; }
    }

    private void ApplyPartTransformFromControls()
    {
        if (_updatingPartTransform || _ship is null || _mountPicker is null || _mountPicker.ItemCount == 0 ||
            _partOffsetX is null || _partOffsetY is null || _partOffsetZ is null || _partYaw is null) return;
        string mount = _mountPicker.GetItemMetadata(_mountPicker.Selected).AsString();
        EnsureCustomPartsSeeded();
        if (!_customParts.TryGetValue(mount, out var placed)) return;
        _customParts[mount] = placed with
        {
            OffsetX = (float)_partOffsetX.Value, OffsetY = (float)_partOffsetY.Value,
            OffsetZ = (float)_partOffsetZ.Value, YawOffset = (float)_partYaw.Value,
        };
        Rebuild3DShipPreview();
        RefreshDesignerStats();
        UpdatePartsSummaryOnly();
        CommitDesignerState();
    }

    private string? SelectedMountedPartKey()
    {
        if (_mountPicker is null || _mountPicker.ItemCount == 0) return null;
        string mount = _mountPicker.GetItemMetadata(_mountPicker.Selected).AsString();
        EnsureCustomPartsSeeded();
        return _customParts.ContainsKey(mount) ? mount : null;
    }

    private bool SelectedMountedGun(out string mount, out PlacedPart placed)
    {
        mount = "";
        placed = null!;
        if (SelectedMountedPartKey() is not { } key) return false;
        mount = key;
        placed = _customParts[key];
        return _shipCatalog.Parts.TryGetValue(placed.PartName, out var spec) && spec.Type == "gun";
    }

    private void DragSelectedPart(Vector2 relative)
    {
        if (_ship is null || SelectedMountedPartKey() is not { } mount) return;
        var placed = _customParts[mount];
        PlacedPart moved;
        if (Input.IsKeyPressed(Key.Shift))
        {
            float height = ConstructorPlacementTools.ScreenDragToHeightDelta(relative.Y, _cameraRadius);
            moved = ConstructorPlacementTools.AdjustPart(placed, Vector2.Zero, height);
        }
        else if (Input.IsKeyPressed(Key.Ctrl))
        {
            float yaw = ConstructorPlacementTools.ScreenDragToYawDelta(relative.X);
            moved = ConstructorPlacementTools.AdjustPart(placed, Vector2.Zero, 0f, yaw);
        }
        else
        {
            var delta = ConstructorPlacementTools.ScreenDragToPlacementDelta(
                relative.X, relative.Y, _cameraAngle, _cameraRadius);
            moved = ConstructorPlacementTools.OffsetPart(placed, delta);
        }
        if (moved == placed) return;
        _customParts[mount] = moved;
        _updatingPartTransform = true;
        try
        {
            _partOffsetX?.SetValueNoSignal(moved.OffsetX);
            _partOffsetY?.SetValueNoSignal(moved.OffsetY);
            _partOffsetZ?.SetValueNoSignal(moved.OffsetZ);
            _partYaw?.SetValueNoSignal(moved.YawOffset);
        }
        finally { _updatingPartTransform = false; }
        Rebuild3DShipPreview();
        RefreshDesignerStats();
        UpdatePartsSummaryOnly();
    }

    private void OpenSelectedGunFittingDialog()
    {
        if (!SelectedMountedGun(out string mount, out var placed)) return;
        if (_gunFittingDialog is not null)
        {
            _gunFittingDialog.QueueFree();
            _gunFittingDialog = null;
        }
        _shipCatalog.Parts.TryGetValue(placed.PartName, out var spec);
        var dialog = new GunFittingDialog(placed, spec);
        _gunFittingDialog = dialog;
        dialog.Applied += (caliber, barrels, bore, length) =>
            ApplyGunFittingFromDialog(mount, caliber, barrels, bore, length);
        dialog.Confirmed += () =>
        {
            if (ReferenceEquals(_gunFittingDialog, dialog)) _gunFittingDialog = null;
            dialog.QueueFree();
        };
        dialog.Canceled += () =>
        {
            if (ReferenceEquals(_gunFittingDialog, dialog)) _gunFittingDialog = null;
            dialog.QueueFree();
        };
        AddChild(dialog);
        dialog.PopupCentered();
    }

    private void ApplyGunFittingFromDialog(string mount, float caliber, int barrels, float bore, float length)
    {
        if (_ship is null || !_customParts.TryGetValue(mount, out var placed)) return;
        if (!_shipCatalog.Parts.TryGetValue(placed.PartName, out var spec) || spec.Type != "gun") return;
        _customParts[mount] = placed with
        {
            CaliberOverride = caliber > 0f ? caliber : null,
            BarrelsOverride = barrels > 0 ? barrels : null,
            BoreInches = bore,
            Length = length,
        };
        _updatingGunFields = true;
        try
        {
            _partCaliber?.SetValueNoSignal(caliber);
            _partBarrels?.SetValueNoSignal(barrels);
            _partBore?.SetValueNoSignal(bore);
            _partLength?.SetValueNoSignal(length);
        }
        finally { _updatingGunFields = false; }
        Rebuild3DShipPreview();
        RefreshDesignerStats();
        UpdatePartsSummaryOnly();
        CommitDesignerState();
    }

    private void ResetSelectedPartPlacement()
    {
        if (SelectedMountedPartKey() is not { } mount) return;
        _customParts[mount] = ConstructorPlacementTools.ResetPlacement(_customParts[mount]);
        Rebuild3DShipPreview();
        RefreshDesignerStats();
        RefreshPartsStatus();
        CommitDesignerState();
    }

    private void ResetSelectedGunFitting()
    {
        if (!SelectedMountedGun(out string mount, out var placed)) return;
        _customParts[mount] = ConstructorPlacementTools.ResetGunFitting(placed);
        Rebuild3DShipPreview();
        RefreshDesignerStats();
        RefreshPartsStatus();
        CommitDesignerState();
    }

    private void ApplySelectedGunFittingToSameType()
    {
        if (!SelectedMountedGun(out string mount, out _)) return;
        if (ConstructorPlacementTools.ApplyGunFittingToSameType(_customParts, mount) == 0) return;
        Rebuild3DShipPreview();
        RefreshDesignerStats();
        RefreshPartsStatus();
        CommitDesignerState();
    }

    private void SyncGunFields(string? mount, PlacedPart? placed)
    {
        if (_partCaliber is null || _partBarrels is null || _partBore is null || _partLength is null) return;
        _updatingGunFields = true;
        try
        {
            PartSpec? spec = null;
            if (placed is not null) _shipCatalog.Parts.TryGetValue(placed.PartName, out spec);
            else if (mount is not null && _ship is not null)
                spec = _ship.Fittings.FirstOrDefault(f => string.Equals(f.MountKey, mount, StringComparison.Ordinal))?.Part;
            bool isGun = spec?.Type == "gun";
            foreach (var box in new[] { _partCaliber, _partBarrels, _partBore, _partLength })
            {
                box.Editable = isGun;
                if (!isGun) box.SetValueNoSignal(0);
            }
            if (isGun)
            {
                _partCaliber.SetValueNoSignal(placed?.CaliberOverride ?? 0f);
                _partBarrels.SetValueNoSignal(placed?.BarrelsOverride ?? spec?.Barrels ?? 0);
                _partBore.SetValueNoSignal(placed?.BoreInches ?? 0f);
                _partLength.SetValueNoSignal(placed?.Length ?? 0f);
            }
        }
        finally { _updatingGunFields = false; }
    }

    private void ApplyGunFieldsFromControls()
    {
        if (_updatingGunFields || _ship is null || _mountPicker is null || _mountPicker.ItemCount == 0 ||
            _partCaliber is null || _partBarrels is null || _partBore is null || _partLength is null) return;
        string mount = _mountPicker.GetItemMetadata(_mountPicker.Selected).AsString();
        EnsureCustomPartsSeeded();
        if (!_customParts.TryGetValue(mount, out var placed)) return;
        if (!_shipCatalog.Parts.TryGetValue(placed.PartName, out var spec) || spec.Type != "gun") return;
        _customParts[mount] = placed with
        {
            CaliberOverride = _partCaliber.Value > 0f ? (float)_partCaliber.Value : null,
            BarrelsOverride = _partBarrels.Value > 0f ? (int)_partBarrels.Value : null,
            BoreInches = (float)_partBore.Value,
            Length = (float)_partLength.Value,
        };
        Rebuild3DShipPreview();
        RefreshDesignerStats();
        UpdatePartsSummaryOnly();
        CommitDesignerState();
    }

    private void UpdatePartsSummaryOnly()
    {
        if (_partsList is null || _ship is null) return;
        var summary = _customParts.Count > 0
            ? _customParts.Values.GroupBy(p => p.PartName).Select(g => $"{g.Key} x{g.Count()}")
            : _ship.Fittings.GroupBy(f => f.Part.Name).Select(g => $"{g.Key} x{g.Count()}");
        _partsList.Text = "Parts: " + string.Join(", ", summary.Take(14)) + (summary.Count() > 14 ? " ..." : "");
    }

    private static string SharedDesignPoolPath => ProjectSettings.GlobalizePath("user://shared-designs.json");

    private void ShareCurrentDesign()
    {
        if (_ship is null)
        {
            if (_poolStatus is not null) _poolStatus.Text = "Select a hull first.";
            return;
        }
        var blueprint = ConstructorBlueprint(_ship) with { Name = ConstructorBlueprint(_ship).Name + " (Custom)" };
        if (DesignPoolStore.Share(SharedDesignPoolPath, blueprint, out string? error))
        {
            if (_poolStatus is not null) _poolStatus.Text = $"Shared {blueprint.Name} to the design pool.";
        }
        else if (_poolStatus is not null) _poolStatus.Text = $"Cannot share design: {error}";
    }

    private void ImportSharedDesigns()
    {
        var pool = DesignPoolStore.Load(SharedDesignPoolPath);
        var player = _sim?.Nations.FirstOrDefault(n => n.IsHuman);
        int added = 0;
        foreach (var design in pool)
        {
            if (player is not null && _sim!.SavePlayerDesign(player, design)) added++;
            _savedDesigns.RemoveAll(d => string.Equals(d.Name, design.Name, StringComparison.Ordinal));
            _savedDesigns.Insert(0, design);
            added++;
        }
        if (_savedDesigns.Count > 12) _savedDesigns.RemoveRange(12, _savedDesigns.Count - 12);
        if (pool.Count > 0) PersistSavedDesigns();
        RefreshDesignList();
        if (_poolStatus is not null) _poolStatus.Text = added == 0 ? "The shared design pool is empty." : $"Imported {added} shared design(s).";
    }

    private OutfittedShip ApplyCustomPartsToOutfit(OutfittedShip ship)
    {
        if (_customParts.Count == 0 || _outfitter is null) return ship;
        var bp = ConstructorBlueprint(ship);
        var player = _sim?.Nations.FirstOrDefault(n => n.IsHuman);
        return _outfitter.ApplyBlueprint(ship, bp, player?.Id ?? "") ?? ship;
    }

    private string ArmorStateString() => string.Join(";", ArmorZoneList.Select(z => $"{z.Key}={ArmorValue(_armorScheme, z.Key):F2}"));
    private string PartsStateString() => string.Join(";", _customParts.Values.OrderBy(p => p.MountKey, StringComparer.Ordinal)
        .Select(p => $"{p.MountKey}={p.PartName}|{p.OffsetX:F2},{p.OffsetY:F2},{p.OffsetZ:F2},{p.YawOffset:F1}" +
            $"|{p.CaliberOverride?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) ?? ""}," +
            $"{p.BarrelsOverride?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""}," +
            $"{p.BoreInches:F1},{p.Length?.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) ?? ""}"));
    private string ComponentsStateString() => string.Join(",", _selectedComponents.OrderBy(c => c, StringComparer.Ordinal));

    private void RestoreArmorStateString(string raw)
    {
        var scheme = OutfittedDesign.ArmorFor((float)_beltSlider.Value);
        foreach (string entry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = entry.IndexOf('=');
            if (eq <= 0) continue;
            if (float.TryParse(entry[(eq + 1)..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v))
                scheme = SetArmorValue(scheme, entry[..eq], v);
        }
        _armorScheme = scheme;
        SyncArmourSlidersFromScheme();
    }

    private void RestorePartsStateString(string raw)
    {
        _customParts.Clear();
        foreach (string entry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = entry.IndexOf('=');
            if (eq <= 0) continue;
            string body = entry[(eq + 1)..];
            string part = body;
            float ox = 0, oy = 0, oz = 0, yaw = 0;
            var segments = body.Split('|');
            if (segments.Length >= 2)
            {
                part = segments[0];
                var numbers = segments[1].Split(',');
                if (numbers.Length >= 4 &&
                    float.TryParse(numbers[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out ox) &&
                    float.TryParse(numbers[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out oy) &&
                    float.TryParse(numbers[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out oz) &&
                    float.TryParse(numbers[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out yaw)) { }
            }
            float? caliberOverride = null; int? barrelsOverride = null; float bore = 0f; float? lengthStep = null;
            if (segments.Length >= 3)
            {
                var gunParts = segments[2].Split(',');
                var invariant = System.Globalization.CultureInfo.InvariantCulture;
                if (gunParts.Length >= 1 && float.TryParse(gunParts[0], System.Globalization.NumberStyles.Float, invariant, out float cal)) caliberOverride = cal;
                if (gunParts.Length >= 2 && int.TryParse(gunParts[1], System.Globalization.NumberStyles.Integer, invariant, out int barrels)) barrelsOverride = barrels;
                if (gunParts.Length >= 3 && float.TryParse(gunParts[2], System.Globalization.NumberStyles.Float, invariant, out float boreValue)) bore = boreValue;
                if (gunParts.Length >= 4 && float.TryParse(gunParts[3], System.Globalization.NumberStyles.Float, invariant, out float len)) lengthStep = len;
            }
            _customParts[entry[..eq]] = new PlacedPart(entry[..eq], part)
            {
                OffsetX = ox, OffsetY = oy, OffsetZ = oz, YawOffset = yaw,
                CaliberOverride = caliberOverride, BarrelsOverride = barrelsOverride, BoreInches = bore, Length = lengthStep,
            };
        }
        RefreshPartsStatus();
    }

    private void RestoreComponentsStateString(string raw)
    {
        _selectedComponents.Clear();
        foreach (string id in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            _selectedComponents.Add(id);
        RefreshComponentsPanel();
    }

    private void SetArmorSchemeFromDesign(ShipBlueprint design)
    {
        _armorScheme = design.Armor;
        _beamPercent = design.BeamPercent;
        _draughtPercent = design.DraughtPercent;
        _beamSlider?.SetValueNoSignal(Math.Clamp(_beamPercent, (float)(_beamSlider?.MinValue ?? -20), (float)(_beamSlider?.MaxValue ?? 20)));
        _draughtSlider?.SetValueNoSignal(Math.Clamp(_draughtPercent, (float)(_draughtSlider?.MinValue ?? -20), (float)(_draughtSlider?.MaxValue ?? 20)));
        SyncArmourSlidersFromScheme();
    }

    private void DeleteCurrentDesign()
    {
        if (_ship is null) return;
        string name = ConstructorBlueprint(_ship).Name + " (Custom)";
        var player = _sim?.Nations.FirstOrDefault(n => n.IsHuman);
        if (player is not null) _sim!.DeletePlayerDesign(player, name);
        int removed = _savedDesigns.RemoveAll(d => string.Equals(d.Name, name, StringComparison.Ordinal));
        _savedDesigns.RemoveAll(d => string.Equals(d.Name, name, StringComparison.Ordinal));
        DesignPoolStore.Remove(SavedDesignsPath, name, out _);
        RefreshDesignList();
        _fleetAdditionStatus.Text = removed > 0 || player is not null ? $"Deleted design: {name}." : $"No saved design named {name}.";
    }
}
