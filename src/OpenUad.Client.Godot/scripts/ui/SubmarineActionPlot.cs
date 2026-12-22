using System;
using Godot;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

/// <summary>
/// Schematic tactical plot for an active submarine action: sea surface, boat depth/hull, escorts, remaining
/// transports and recent torpedo/depth-charge markers. Drawn in code (no game-derived assets).
/// </summary>
public partial class SubmarineActionPlot : Control
{
    private readonly SubmarineBattleState? _battle;
    private readonly SubmarineClassSpec? _spec;
    private readonly string _attacker;
    private readonly string _defender;

    public SubmarineActionPlot(SubmarineBattleState? battle, SubmarineClassSpec? spec, string attacker, string defender)
    {
        _battle = battle;
        _spec = spec;
        _attacker = attacker;
        _defender = defender;
        CustomMinimumSize = new Vector2(0, 196);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        MouseFilter = MouseFilterEnum.Ignore;
        ClipContents = true;
    }

    public override void _Draw()
    {
        var size = Size;
        if (size.X < 20f || size.Y < 20f) return;
        DrawRect(new Rect2(Vector2.Zero, size), new Color("#07151f"));
        for (int i = 1; i < 6; i++)
        {
            float x = size.X * i / 6f;
            DrawLine(new Vector2(x, 0), new Vector2(x, size.Y), new Color(0.22f, 0.38f, 0.48f, 0.18f), 1f);
        }
        for (int i = 1; i < 4; i++)
        {
            float y = size.Y * i / 4f;
            DrawLine(new Vector2(0, y), new Vector2(size.X, y), new Color(0.22f, 0.38f, 0.48f, 0.18f), 1f);
        }
        var font = ThemeDB.FallbackFont;
        if (_battle is null)
        {
            if (font is not null)
                DrawString(font, new Vector2(16, size.Y * 0.5f), "No active submarine action. Launch an attack to open the tactical plot.",
                    HorizontalAlignment.Left, size.X - 32f, 14, new Color("#9fb7c2"));
            return;
        }
        float surface = size.Y * 0.27f;
        DrawLine(new Vector2(0, surface), new Vector2(size.X, surface), new Color("#4b8ca8"), 2f);
        // Sky/sea labels and mission header.
        string title = string.IsNullOrWhiteSpace(_battle.MissionTitle) ? "Submarine action" : _battle.MissionTitle;
        if (font is not null)
        {
            DrawString(font, new Vector2(12, 20), $"{title}  -  {_attacker} {_battle.SubmarineName} vs {_defender}",
                HorizontalAlignment.Left, size.X - 200f, 14, new Color("#e6f1f5"));
            DrawString(font, new Vector2(size.X - 142f, 20), $"Round {Math.Max(1, _battle.Round)}  {_battle.LastAction}",
                HorizontalAlignment.Left, 138f, 12, new Color("#9bd8f0"));
            DrawString(font, new Vector2(12, surface - 8f), "SURFACE", HorizontalAlignment.Left, 120f, 10, new Color("#7fb2c8"));
        }
        // Transports as small hulls left of centre.
        int shownTransports = Math.Clamp(_battle.Transports, 0, 12);
        for (int i = 0; i < shownTransports; i++)
        {
            int row = i % 3;
            int col = i / 3;
            float x = 26f + col * 44f;
            float y = surface + 20f + row * 30f;
            var hull = new[]
            {
                new Vector2(x, y), new Vector2(x + 28f, y), new Vector2(x + 33f, y + 5f),
                new Vector2(x + 27f, y + 10f), new Vector2(x + 2f, y + 10f),
            };
            DrawColoredPolygon(hull, new Color("#6e8490"));
            DrawRect(new Rect2(x + 11f, y - 6f, 8f, 6f), new Color("#8ea4af"));
            if (_battle.LastAction == "Attack" && _battle.TorpedoHits > 0 && i < Math.Min(3, _battle.TorpedoHits))
            {
                DrawLine(new Vector2(x + 3f, y + 12f), new Vector2(x + 10f, y - 14f), new Color("#ffb44c"), 2f);
                DrawLine(new Vector2(x + 10f, y - 14f), new Vector2(x + 3f, y - 14f), new Color("#ffb44c"), 2f);
            }
        }
        if (font is not null)
            DrawString(font, new Vector2(12, size.Y - 10), $"Transports left {_battle.Transports}  sunk {_battle.TransportsSunk}",
                HorizontalAlignment.Left, 280f, 12, new Color("#d7e6ec"));

        // Escorts spread on the surface.
        int escorts = Math.Clamp(_battle.EscortNames.Count, 0, 8);
        for (int i = 0; i < escorts; i++)
        {
            float x = size.X * 0.56f + i * Math.Max(34f, size.X * 0.05f);
            float y = surface - 8f;
            float hullShare = escorts == 0 ? 0f : Math.Clamp(_battle.EscortHull / Math.Max(1f, 12f * escorts), 0f, 1f);
            var color = hullShare > 0.3f ? new Color("#cfdfe6") : new Color("#6d767b");
            DrawColoredPolygon(new[]
            {
                new Vector2(x, y), new Vector2(x + 26f, y), new Vector2(x + 31f, y + 6f),
                new Vector2(x + 24f, y + 11f), new Vector2(x + 3f, y + 11f),
            }, color);
            DrawRect(new Rect2(x + 10f, y - 7f, 8f, 7f), new Color("#9bb0bb"));
            if (i == 0 && _battle.DepthChargeHits + _battle.DepthChargesMissed > 0 && _battle.LastAction != "Withdraw")
            {
                float radius = 14f + 6f * ((_battle.Round % 3));
                DrawArc(new Vector2(x + 14f, y + 30f), radius, 0f, MathF.Tau, 24, new Color(1f, 0.55f, 0.35f, 0.6f), 1.5f);
            }
        }
        if (font is not null)
            DrawString(font, new Vector2(size.X - 260f, size.Y - 10),
                $"Escorts {_battle.EscortNames.Count}  DC hits {_battle.DepthChargeHits}/{_battle.DepthChargeHits + _battle.DepthChargesMissed}",
                HorizontalAlignment.Left, 252f, 12, new Color("#d7e6ec"));

        // Submarine silhouette below the surface, deeper as the hunt goes on.
        float depth = Math.Clamp(0.48f + (_battle.Round % 4) * 0.07f, 0.45f, 0.8f);
        float sx = size.X * 0.47f;
        float sy = size.Y * depth;
        float hullWidth = 116f, hullHeight = 22f;
        var boat = new[]
        {
            new Vector2(sx - hullWidth * 0.5f, sy), new Vector2(sx - hullWidth * 0.30f, sy - hullHeight * 0.55f),
            new Vector2(sx + hullWidth * 0.34f, sy - hullHeight * 0.50f), new Vector2(sx + hullWidth * 0.5f, sy),
            new Vector2(sx + hullWidth * 0.32f, sy + hullHeight * 0.5f), new Vector2(sx - hullWidth * 0.34f, sy + hullHeight * 0.5f),
        };
        var subColor = _battle.Active ? new Color("#77b8c9") : new Color("#66747b");
        DrawColoredPolygon(boat, subColor);
        DrawRect(new Rect2(sx - 5f, sy - 18f, 10f, 12f), subColor);
        DrawLine(new Vector2(sx, sy - 18f), new Vector2(sx, sy - 34f), subColor, 2f);
        // Submarine hull bar and escort hull bar along the bottom.
        float maxHull = Math.Max(1f, _spec?.HullStrength * 10f ?? Math.Max(_battle.SubmarineHull, 10f));
        float subShare = Math.Clamp(_battle.SubmarineHull / maxHull, 0f, 1f);
        DrawRect(new Rect2(12f, size.Y - 34f, 190f, 10f), new Color(0.15f, 0.22f, 0.27f));
        DrawRect(new Rect2(12f, size.Y - 34f, 190f * subShare, 10f), subShare > 0.4f ? new Color("#53d38a") : new Color("#ff8b5c"));
        float escShare = Math.Clamp(_battle.EscortHull / Math.Max(1f, _battle.EscortHull + 30f), 0f, 1f);
        DrawRect(new Rect2(size.X - 202f, size.Y - 34f, 190f, 10f), new Color(0.15f, 0.22f, 0.27f));
        DrawRect(new Rect2(size.X - 202f, size.Y - 34f, 190f * escShare, 10f), new Color("#e2b45c"));
        if (font is not null)
        {
            DrawString(font, new Vector2(12, size.Y - 38f), $"Boat hull {_battle.SubmarineHull:F0}", HorizontalAlignment.Left, 190f, 10, new Color("#b9d6df"));
            DrawString(font, new Vector2(size.X - 202f, size.Y - 38f), $"Escort hull {_battle.EscortHull:F0}", HorizontalAlignment.Left, 190f, 10, new Color("#b9d6df"));
        }
        if (!_battle.Active && font is not null)
            DrawString(font, new Vector2(size.X * 0.34f, size.Y * 0.48f), _battle.Result,
                HorizontalAlignment.Center, size.X * 0.32f, 20, new Color("#ffd27a"));
    }
}
