using Godot;

namespace OpenUad.Client.Godot;

/// <summary>
/// A single, code-built Godot <see cref="Theme"/> modelled on the original's HUD: translucent near-black panels
/// with thin muted-gold borders, warm off-white text and gold accents. Built in code (no .tres/.tscn), so nothing
/// binary is committed and the styles stay versioned.
/// </summary>
public static class UiTheme
{
    // Vanilla-like palette: near-black translucent panels, warm off-white text, muted gold borders/accents.
    public static readonly Color Background = new(0.055f, 0.062f, 0.071f);
    public static readonly Color Surface = new(0.065f, 0.070f, 0.078f, 0.84f);
    public static readonly Color SurfaceAlt = new(0.115f, 0.120f, 0.127f, 0.92f);
    public static readonly Color Border = new(0.720f, 0.620f, 0.430f, 0.55f);
    public static readonly Color BorderSoft = new(0.720f, 0.620f, 0.430f, 0.28f);
    public static readonly Color TextPrimary = new(0.933f, 0.902f, 0.835f);
    public static readonly Color TextSecondary = new(0.718f, 0.678f, 0.580f);
    public static readonly Color Accent = new(0.855f, 0.727f, 0.455f);
    public static readonly Color AccentHover = new(0.930f, 0.812f, 0.545f);
    public static readonly Color AccentText = new(0.090f, 0.078f, 0.058f);
    public static readonly Color Danger = new(0.820f, 0.365f, 0.300f);
    public static readonly Color Good = new(0.480f, 0.760f, 0.480f);

    // Metrics.
    public const int FontSize = 16;
    public const int FontSizeSmall = 13;
    public const int FontSizeTitle = 40;
    public const int FontSizeHeading = 20;
    public const int Spacing = 8;
    public const int SpacingLarge = 16;
    public const int Radius = 3;

    private static StyleBoxFlat Box(Color bg, Color border, int padV, int padH, int borderWidth = 1) => new()
    {
        BgColor = bg,
        BorderColor = border,
        BorderWidthLeft = borderWidth, BorderWidthRight = borderWidth, BorderWidthTop = borderWidth, BorderWidthBottom = borderWidth,
        CornerRadiusTopLeft = Radius, CornerRadiusTopRight = Radius,
        CornerRadiusBottomLeft = Radius, CornerRadiusBottomRight = Radius,
        ContentMarginLeft = padH, ContentMarginRight = padH, ContentMarginTop = padV, ContentMarginBottom = padV,
    };

    /// <summary>A translucent dark card with a thin muted-gold border.</summary>
    public static StyleBoxFlat PanelBox() => Box(Surface, Border, 10, 12);

    /// <summary>The top navigation strip's background.</summary>
    public static StyleBoxFlat TopBarBox() => Box(new Color(0.040f, 0.046f, 0.054f, 0.94f), BorderSoft, 6, 8);

    /// <summary>A gold-bordered category button: gold fill with dark text when active, dark card otherwise.</summary>
    public static StyleBoxFlat CategoryBox(bool active, bool hover = false) =>
        Box(active ? Accent : hover ? new Color(0.205f, 0.180f, 0.125f, 0.94f) : new Color(0.070f, 0.076f, 0.084f, 0.88f),
            active ? AccentHover : hover ? Accent : Border, 7, 13);

    /// <summary>A small dark badge with a gold rim for battle hotkey numbers.</summary>
    public static StyleBoxFlat BadgeBox() =>
        Box(new Color(0.075f, 0.080f, 0.080f, 0.98f), Accent, 1, 4);

    /// <summary>Styles a button as the gold call-to-action (as the original's Next Turn).</summary>
    public static void MakePrimary(Button button)
    {
        button.AddThemeStyleboxOverride("normal", Box(Accent, AccentHover, 8, 16));
        button.AddThemeStyleboxOverride("hover", Box(AccentHover, AccentHover, 8, 16));
        button.AddThemeStyleboxOverride("pressed", Box(new Color(0.70f, 0.58f, 0.34f), Accent, 8, 16));
        button.AddThemeStyleboxOverride("focus", Box(AccentHover, AccentHover, 8, 16));
        button.AddThemeStyleboxOverride("disabled", Box(new Color(0.14f, 0.13f, 0.11f, 0.75f), BorderSoft, 8, 16));
        button.AddThemeColorOverride("font_color", AccentText);
        button.AddThemeColorOverride("font_hover_color", AccentText);
        button.AddThemeColorOverride("font_pressed_color", AccentText);
        button.AddThemeColorOverride("font_focus_color", AccentText);
        button.AddThemeColorOverride("font_disabled_color", new Color(0.45f, 0.42f, 0.36f));
    }

    public static Theme Build()
    {
        var theme = new Theme { DefaultFontSize = FontSize };

        theme.SetStylebox("normal", "Button", Box(SurfaceAlt, BorderSoft, 7, 14));
        theme.SetStylebox("hover", "Button", Box(new Color(0.205f, 0.180f, 0.125f, 0.95f), Accent, 7, 14));
        theme.SetStylebox("pressed", "Button", Box(new Color(0.240f, 0.210f, 0.150f, 0.98f), AccentHover, 7, 14));
        theme.SetStylebox("focus", "Button", Box(new Color(0.160f, 0.150f, 0.120f, 0.92f), Accent, 7, 14));
        theme.SetStylebox("disabled", "Button", Box(new Color(0.070f, 0.075f, 0.080f, 0.60f), BorderSoft, 7, 14));
        theme.SetColor("font_color", "Button", TextPrimary);
        theme.SetColor("font_hover_color", "Button", AccentHover);
        theme.SetColor("font_pressed_color", "Button", TextPrimary);
        theme.SetColor("font_focus_color", "Button", TextPrimary);
        theme.SetColor("font_disabled_color", "Button", new Color(0.45f, 0.42f, 0.36f));

        var panel = Box(Surface, Border, 10, 12);
        theme.SetStylebox("panel", "PanelContainer", panel);
        theme.SetStylebox("panel", "Panel", panel);
        theme.SetStylebox("separator", "HSeparator", new StyleBoxLine { Color = Border, Thickness = 1 });
        theme.SetStylebox("separator", "VSeparator", new StyleBoxLine { Color = BorderSoft, Thickness = 1, Vertical = true });

        theme.SetColor("font_color", "Label", TextPrimary);
        theme.SetColor("default_color", "RichTextLabel", TextPrimary);

        // Sliders: dark groove with a gold filled portion.
        var track = new StyleBoxFlat
        {
            BgColor = new Color(0.040f, 0.046f, 0.054f, 0.90f),
            ContentMarginTop = 3, ContentMarginBottom = 3,
            CornerRadiusTopLeft = 2, CornerRadiusBottomLeft = 2, CornerRadiusTopRight = 2, CornerRadiusBottomRight = 2,
        };
        var fill = new StyleBoxFlat
        {
            BgColor = Accent,
            ContentMarginTop = 3, ContentMarginBottom = 3,
            CornerRadiusTopLeft = 2, CornerRadiusBottomLeft = 2, CornerRadiusTopRight = 2, CornerRadiusBottomRight = 2,
        };
        theme.SetStylebox("slider", "HSlider", track);
        theme.SetStylebox("grabber_area", "HSlider", fill);
        theme.SetStylebox("grabber_area_highlight", "HSlider", fill);

        return theme;
    }
}
