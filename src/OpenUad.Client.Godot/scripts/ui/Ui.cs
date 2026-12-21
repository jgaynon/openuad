using System;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>
/// Small, reusable UI builders so screens share one look without repeating layout code.
/// The higher-value replacements for the campaign's raw text dumps (tables, stat rows, panels)
/// land here so screens compose from these instead of hand-rolling controls.
/// </summary>
public static class Ui
{
    public static Label Label(string text, int fontSize = 0, Color? color = null)
    {
        var label = new Label { Text = text };
        if (fontSize > 0) label.AddThemeFontSizeOverride("font_size", fontSize);
        if (color is { } c) label.AddThemeColorOverride("font_color", c);
        return label;
    }

    public static Label Heading(string text) => Label(text, UiTheme.FontSizeHeading, UiTheme.TextPrimary);

    public static Label SectionHeader(string text) => Label(text, 15, UiTheme.Accent);

    public static Button PrimaryButton(string text) => new()
    {
        Text = text,
        CustomMinimumSize = new Vector2(280, 0),
    };

    public static Button SecondaryButton(string text) => new()
    {
        Text = text,
        CustomMinimumSize = new Vector2(200, 0),
    };

    /// <summary>A bordered panel with an optional title bar and a content box, ready to fill.</summary>
    public static (PanelContainer Panel, VBoxContainer Content) Panel(string? title = null)
    {
        var panel = new PanelContainer();
        var content = new VBoxContainer();
        content.AddThemeConstantOverride("separation", 6);
        if (!string.IsNullOrEmpty(title))
        {
            content.AddChild(Label(title, 17, UiTheme.TextPrimary));
            content.AddChild(new HSeparator());
        }
        panel.AddChild(content);
        return (panel, content);
    }

    /// <summary>A "key: value" row: the key dimmed on the left, the value bright and right-aligned.</summary>
    public static Control KeyValueRow(string key, string value)
    {
        var row = new HBoxContainer();
        row.AddChild(Label(key, 0, UiTheme.TextSecondary));
        var valueLabel = Label(value, 0, UiTheme.TextPrimary);
        valueLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        valueLabel.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(valueLabel);
        return row;
    }

    /// <summary>A vertical scroll region whose content box has comfortable margins and spacing.</summary>
    public static (ScrollContainer Scroll, VBoxContainer Content) Scroll()
    {
        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", UiTheme.SpacingLarge);
        margin.AddThemeConstantOverride("margin_right", UiTheme.SpacingLarge);
        margin.AddThemeConstantOverride("margin_top", UiTheme.Spacing);
        margin.AddThemeConstantOverride("margin_bottom", UiTheme.Spacing);
        var content = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        content.AddThemeConstantOverride("separation", UiTheme.Spacing);
        margin.AddChild(content);
        scroll.AddChild(margin);
        return (scroll, content);
    }

    /// <summary>Removes every child immediately and frees them, so a panel can be rebuilt in place.</summary>
    public static void ClearChildren(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    public static ProgressBar ProgressBar(float percent)
    {
        var bar = new ProgressBar
        {
            MinValue = 0,
            MaxValue = 100,
            Value = Math.Clamp(percent, 0f, 100f),
            ShowPercentage = false,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(120, 0),
        };
        bar.AddThemeStyleboxOverride("background", new StyleBoxFlat
        {
            BgColor = new Color(0.040f, 0.046f, 0.054f, 0.90f),
            ContentMarginTop = 3, ContentMarginBottom = 3,
        });
        bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat
        {
            BgColor = UiTheme.Accent,
            ContentMarginTop = 3, ContentMarginBottom = 3,
        });
        return bar;
    }

    public static string Money(double value) => value.ToString("N0");

    public static string Signed(double value) => value.ToString("+#,##0;-#,##0;0");
}

/// <summary>A header + rows table built on <see cref="GridContainer"/>, for lists and readouts.</summary>
public partial class SimpleTable : GridContainer
{
    private readonly int _columnCount;
    private readonly int _fontSize;

    public SimpleTable(params string[] columns) : this(0, columns) { }

    /// <summary>Creates a table with an optional smaller cell font for compact cards.</summary>
    public SimpleTable(int fontSize, params string[] columns)
    {
        _columnCount = Math.Max(1, columns.Length);
        _fontSize = fontSize;
        Columns = _columnCount;
        AddThemeConstantOverride("h_separation", 14);
        AddThemeConstantOverride("v_separation", 4);
        foreach (string column in columns) AddChild(Cell(Ui.Label(column, 0, UiTheme.TextSecondary)));
    }

    public void AddRow(params string[] cells) => AddRowCells(null, cells);

    public void AddRow(Color color, params string[] cells) => AddRowCells(color, cells);

    private Label Cell(Label label)
    {
        if (_fontSize > 0) label.AddThemeFontSizeOverride("font_size", _fontSize);
        return label;
    }

    private void AddRowCells(Color? color, string[] cells)
    {
        for (int i = 0; i < _columnCount; i++)
        {
            if (i < cells.Length)
            {
                var label = Cell(Ui.Label(cells[i]));
                if (color is { } c) label.AddThemeColorOverride("font_color", c);
                AddChild(label);
            }
            else
            {
                AddChild(new Control());
            }
        }
    }
}
