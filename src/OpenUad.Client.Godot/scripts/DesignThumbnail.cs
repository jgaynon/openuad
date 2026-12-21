using System;
using System.Linq;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>A small procedural ship silhouette for a constructor design tile (no committed art).</summary>
public partial class DesignThumbnail : Control
{
    public string ShipClass { get; set; } = "";
    public string Title { get; set; } = "";
    public float Tons { get; set; }
    public bool NewDesign { get; set; }

    public override void _Ready() => MouseFilter = MouseFilterEnum.Ignore;

    public override void _Draw()
    {
        if (Size.X < 8 || Size.Y < 8) return;
        var font = GetThemeDefaultFont();
        var gold = UiTheme.Accent;
        if (NewDesign)
        {
            var center = new Vector2(Size.X * 0.5f, Size.Y * 0.40f);
            DrawLine(center + new Vector2(-11, 0), center + new Vector2(11, 0), gold, 2.4f, true);
            DrawLine(center + new Vector2(0, -11), center + new Vector2(0, 11), gold, 2.4f, true);
            DrawString(font, new Vector2(0, Size.Y - 10), "New Design", HorizontalAlignment.Center, Size.X, 11, UiTheme.TextSecondary);
            return;
        }

        float left = 8f, right = Size.X - 8f;
        float length = right - left;
        float midY = Size.Y * 0.43f;
        string cls = ShipClass.ToLowerInvariant();
        float hullH = cls is "bb" or "bc" ? 15f : cls is "ca" or "cl" ? 12f : 9f;
        var hullColor = new Color("#d7c79e");
        var line = new Color(0.10f, 0.12f, 0.11f, 0.95f);
        var hull = new[]
        {
            new Vector2(left + length * 0.03f, midY - hullH * 0.18f),
            new Vector2(left + length * 0.12f, midY + hullH * 0.5f),
            new Vector2(left + length * 0.88f, midY + hullH * 0.5f),
            new Vector2(right, midY + hullH * 0.12f),
            new Vector2(left + length * 0.88f, midY - hullH * 0.5f),
            new Vector2(left + length * 0.12f, midY - hullH * 0.5f),
        };
        DrawColoredPolygon(hull, hullColor);
        DrawPolyline(hull.Append(hull[0]).ToArray(), line, 1.1f, true);

        int blocks = cls switch { "bb" or "bc" => 4, "ca" or "cl" => 3, _ => 2 };
        for (int i = 0; i < blocks; i++)
        {
            float t = blocks == 1 ? 0.5f : (0.28f + 0.44f * i / (blocks - 1));
            float w = length * (0.12f + 0.05f * (blocks - 1 - Math.Abs(i - blocks / 2f)));
            float h = hullH * (i == blocks / 2 ? 1.45f : 1.0f);
            var box = new Rect2(left + length * t - w * 0.5f, midY - hullH * 0.5f - h + 2.5f, w, h);
            DrawRect(box, new Color("#bfb495"));
            DrawRect(box, line, false, 0.9f);
        }
        // Funnels and turret dots give each class a distinct silhouette.
        int funnels = cls switch { "bb" or "bc" => 2, "ca" or "cl" => 2, _ => 1 };
        for (int i = 0; i < funnels; i++)
        {
            float x = left + length * (0.46f + 0.10f * i);
            var funnel = new Rect2(x, midY - hullH * 1.15f, 4f, hullH * 0.95f);
            DrawRect(funnel, new Color("#8c8267"));
            DrawRect(funnel, line, false, 0.8f);
        }
        int turrets = cls switch { "bb" or "bc" => 4, "ca" or "cl" => 3, _ => 2 };
        for (int i = 0; i < turrets; i++)
        {
            float t = (i + 0.75f) / (turrets + 1.5f);
            float x = left + length * Math.Clamp(0.12f + t * 0.76f, 0.12f, 0.88f);
            float y = i % 2 == 0 ? midY - hullH * 0.55f : midY + hullH * 0.25f;
            DrawCircle(new Vector2(x, y), 2.2f, new Color("#8c8267"));
            DrawArc(new Vector2(x, y), 2.2f, 0, Mathf.Tau, 12, line, 0.8f, true);
        }

        DrawString(font, new Vector2(6, 14), ShipClass.ToUpperInvariant(), fontSize: 11, modulate: gold);
        string title = Fit(font, Title, Size.X - 12, 11);
        DrawString(font, new Vector2(6, Size.Y - 22), title, fontSize: 11, modulate: UiTheme.TextPrimary);
        DrawString(font, new Vector2(6, Size.Y - 8), $"{Tons:N0} t", fontSize: 10, modulate: UiTheme.TextSecondary);
    }

    private static string Fit(Font font, string text, float width, int fontSize)
    {
        if (font.GetStringSize(text, fontSize: fontSize).X <= width) return text;
        for (int length = text.Length - 1; length > 3; length--)
        {
            string candidate = text[..length].TrimEnd() + "…";
            if (font.GetStringSize(candidate, fontSize: fontSize).X <= width) return candidate;
        }
        return "…";
    }
}
