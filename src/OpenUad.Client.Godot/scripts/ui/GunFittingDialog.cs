using System;
using Godot;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Client.Godot;

/// <summary>Modal fitting dialog for one mounted gun: calibre override, barrel count, bore and barrel length.</summary>
public partial class GunFittingDialog : ConfirmationDialog
{
    private readonly SpinBox _caliber;
    private readonly SpinBox _barrels;
    private readonly SpinBox _bore;
    private readonly SpinBox _length;

    /// <summary>Raised with the edited fitting values when the player confirms the dialog.</summary>
    public event Action<float, int, float, float>? Applied;

    public GunFittingDialog(PlacedPart placed, PartSpec? spec)
    {
        Title = Loc.Format("constructor.gunDialogTitle", "Gun fitting - {0}", placed.PartName);
        OkButtonText = Loc.T("constructor.gunApply", "Apply fitting");
        var body = new VBoxContainer { CustomMinimumSize = new Vector2(360, 0) };
        body.AddThemeConstantOverride("separation", UiTheme.Spacing);
        body.AddChild(Ui.Label(Loc.T("constructor.gunDialogHint",
            "Set calibre override, barrel count, bore adjustment and barrel length step for this mounted gun."),
            UiTheme.FontSizeSmall, UiTheme.TextSecondary));
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 8);
        grid.AddThemeConstantOverride("v_separation", 4);
        body.AddChild(grid);
        _caliber = AddSpin(grid, Loc.T("constructor.gunCaliber", "Calibre (in)"), 0f, 24f, 0.25f,
            placed.CaliberOverride ?? 0f, "0 uses the part's own calibre.");
        _barrels = AddSpin(grid, Loc.T("constructor.gunBarrels", "Barrels"), 0f, 6f, 1f,
            placed.BarrelsOverride ?? spec?.Barrels ?? 0, "0 uses the part's own barrel count.");
        _bore = AddSpin(grid, Loc.T("constructor.gunBore", "Bore (in)"), -1f, 1f, 0.1f,
            placed.BoreInches, "Bore widening/narrowing toward the next/previous calibre.");
        _length = AddSpin(grid, Loc.T("constructor.gunLength", "Length step"), -20f, 20f, 1f,
            placed.Length ?? 0f, "Barrel length step (0 standard, positive longer, negative shorter).");
        AddChild(body);
        Confirmed += () => Applied?.Invoke((float)_caliber.Value, (int)_barrels.Value,
            (float)_bore.Value, (float)_length.Value);
    }

    private static SpinBox AddSpin(GridContainer grid, string label, float min, float max, float step, float value, string tooltip)
    {
        grid.AddChild(Ui.Label(label, UiTheme.FontSizeSmall, UiTheme.TextSecondary));
        var spin = new SpinBox
        {
            MinValue = min, MaxValue = max, Step = step, Value = value,
            CustomMinimumSize = new Vector2(140, 0), TooltipText = tooltip,
        };
        grid.AddChild(spin);
        return spin;
    }

    public float Caliber { get => (float)_caliber.Value; set => _caliber.Value = value; }
    public int Barrels { get => (int)_barrels.Value; set => _barrels.Value = value; }
    public float Bore { get => (float)_bore.Value; set => _bore.Value = value; }
    public float Length { get => (float)_length.Value; set => _length.Value = value; }
}
