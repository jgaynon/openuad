using Godot;

namespace OpenUad.Client.Godot;

/// <summary>
/// Small, reusable UI builders so screens share one look without repeating layout code.
/// The higher-value replacements for the campaign's raw text dumps (tables, stat rows, panels)
/// land here so the later phases compose from these instead of hand-rolling controls.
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
        if (!string.IsNullOrEmpty(title))
        {
            content.AddChild(Heading(title));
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
}

/// <summary>A header + rows table built on <see cref="GridContainer"/>, for lists and readouts.</summary>
public partial class SimpleTable : GridContainer
{
    public SimpleTable(params string[] columns)
    {
        Columns = Math.Max(1, columns.Length);
        foreach (var column in columns) AddChild(Ui.Label(column, 0, UiTheme.TextSecondary));
    }

    public void AddRow(params string[] cells)
    {
        foreach (var cell in cells) AddChild(Ui.Label(cell));
    }
}
