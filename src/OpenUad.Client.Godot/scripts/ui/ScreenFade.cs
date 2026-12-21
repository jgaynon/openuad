using Godot;

namespace OpenUad.Client.Godot;

/// <summary>A short fade-in when a full-screen panel (main menu, load screen) appears.</summary>
public static class ScreenFade
{
    /// <summary>Disabled for automated screenshot runs so captures are never caught mid-fade.</summary>
    public static bool Enabled { get; set; } = true;

    public static void FadeIn(Control control, float seconds = 0.18f)
    {
        if (!Enabled || control is null || !control.IsInsideTree()) return;
        control.Modulate = new Color(1f, 1f, 1f, 0f);
        var tween = control.CreateTween();
        tween.TweenProperty(control, "modulate:a", 1f, seconds);
    }
}
