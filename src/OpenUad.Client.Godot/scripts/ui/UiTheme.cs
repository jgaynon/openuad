using Godot;

namespace OpenUad.Client.Godot;

/// <summary>
/// A single, code-built Godot <see cref="Theme"/> for the OpenUAD client: a dark naval palette
/// and consistent sizing applied once at the root so every screen inherits it. Built in code
/// (no .tres/.tscn), so nothing binary is committed and the styles stay versioned.
/// </summary>
public static class UiTheme
{
    // Palette (dark navy-slate).
    public static readonly Color Background = new(0.110f, 0.133f, 0.169f);
    public static readonly Color Surface = new(0.137f, 0.169f, 0.212f);
    public static readonly Color SurfaceAlt = new(0.169f, 0.208f, 0.259f);
    public static readonly Color Border = new(0.227f, 0.275f, 0.337f);
    public static readonly Color TextPrimary = new(0.910f, 0.929f, 0.953f);
    public static readonly Color TextSecondary = new(0.624f, 0.690f, 0.761f);
    public static readonly Color Accent = new(0.290f, 0.565f, 0.851f);
    public static readonly Color AccentHover = new(0.365f, 0.627f, 0.902f);
    public static readonly Color Danger = new(0.753f, 0.333f, 0.290f);
    public static readonly Color Good = new(0.459f, 0.784f, 0.545f);

    // Metrics.
    public const int FontSize = 15;
    public const int FontSizeSmall = 12;
    public const int FontSizeTitle = 34;
    public const int FontSizeHeading = 20;
    public const int Spacing = 8;
    public const int SpacingLarge = 16;
    public const int Radius = 5;

    public static Theme Build()
    {
        var theme = new Theme { DefaultFontSize = FontSize };

        StyleBoxFlat ButtonBox(Color bg, Color border) => new()
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            CornerRadiusTopLeft = Radius, CornerRadiusTopRight = Radius,
            CornerRadiusBottomLeft = Radius, CornerRadiusBottomRight = Radius,
            ContentMarginLeft = 14, ContentMarginRight = 14, ContentMarginTop = 7, ContentMarginBottom = 7,
        };

        theme.SetStylebox("normal", "Button", ButtonBox(Surface, Border));
        theme.SetStylebox("hover", "Button", ButtonBox(SurfaceAlt, Accent));
        theme.SetStylebox("pressed", "Button", ButtonBox(Background, Accent));
        theme.SetStylebox("focus", "Button", ButtonBox(SurfaceAlt, Accent));
        theme.SetStylebox("disabled", "Button", ButtonBox(new Color(0.110f, 0.133f, 0.169f, 0.6f), Border));
        theme.SetColor("font_color", "Button", TextPrimary);
        theme.SetColor("font_hover_color", "Button", TextPrimary);
        theme.SetColor("font_pressed_color", "Button", TextPrimary);
        theme.SetColor("font_focus_color", "Button", TextPrimary);
        theme.SetColor("font_disabled_color", "Button", TextSecondary);

        var panel = new StyleBoxFlat
        {
            BgColor = Surface,
            BorderColor = Border,
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            CornerRadiusTopLeft = Radius, CornerRadiusTopRight = Radius,
            CornerRadiusBottomLeft = Radius, CornerRadiusBottomRight = Radius,
            ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 10, ContentMarginBottom = 10,
        };
        theme.SetStylebox("panel", "PanelContainer", panel);
        theme.SetStylebox("panel", "Panel", panel);

        theme.SetColor("font_color", "Label", TextPrimary);
        theme.SetColor("font_color", "RichTextLabel", TextPrimary);

        return theme;
    }
}
