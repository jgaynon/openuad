using System;
using System.Linq;
using Godot;
using OpenUad.Core.Battle;

namespace OpenUad.Client.Godot;

/// <summary>
/// One ship's thirty hull sections drawn on its outline, as in the original's damage panel: a side view with the upper
/// side above the waterline and the lower side below it, and a top view of the deck, stern on the left. Damage reddens a
/// section, water fills it blue from below and fire marks it orange.
/// </summary>
public partial class SectionMap : Control
{
    private static readonly Color Intact = new(0.55f, 0.57f, 0.58f);
    private static readonly Color Wrecked = new(0.75f, 0.1f, 0.08f);
    private static readonly Color Water = new(0.15f, 0.45f, 0.85f, 0.85f);
    private static readonly Color Fire = new(1f, 0.55f, 0.1f);

    private BattleShip? _ship;
    private ShipProfile? _profile;
    private bool _design;

    /// <summary>Shows a design's undamaged sections on its outline, for the ship constructor.</summary>
    public void ShowDesign(ShipProfile? profile)
    {
        (_ship, _profile, _design) = (null, profile, true);
        QueueRedraw();
    }

    /// <summary>Shows <paramref name="ship"/> on its measured outline, or a generic one when <paramref name="profile"/> is null.</summary>
    public void Show(BattleShip? ship, ShipProfile? profile)
    {
        (_ship, _profile, _design) = (ship, profile, false);
        QueueRedraw();
    }

    /// <summary>The ship shown, or null for none.</summary>
    public BattleShip? Ship
    {
        get => _ship;
        set { _ship = value; QueueRedraw(); }
    }

    public SectionMap() => CustomMinimumSize = new Vector2(0, 132);

    // Hull outlines, stern at x = 0 and bow at x = 1. The side view's keel rises toward both ends, more at the bow;
    // the top view's half beam narrows to a point at the bow and rounds off at the stern.
    private static float KeelDepth(float x) => x < 0.12f ? 0.55f + 0.45f * x / 0.12f : x > 0.8f ? 1f - 0.75f * (x - 0.8f) / 0.2f : 1f;
    private static float HalfBeam(float x) => x < 0.1f ? 0.6f + 0.4f * MathF.Sqrt(x / 0.1f) : x > 0.65f ? MathF.Sqrt(MathF.Max(0f, 1f - (x - 0.65f) / 0.35f)) : 1f;

    public override void _Draw()
    {
        var font = GetThemeDefaultFont();
        int fontSize = GetThemeDefaultFontSize();
        if (_ship is null && !_design)
        {
            DrawString(font, new Vector2(4, fontSize + 2), "No ship selected", HorizontalAlignment.Left, -1, fontSize, Colors.Gray);
            return;
        }
        if (_ship is { } shown)
        {
            float structure = 1f - shown.StructureRatio, floating = 1f - shown.FloodingRatio;
            DrawString(font, new Vector2(4, fontSize + 2),
                // The ship's name is in the follow list above; the original's panel shows these two figures.
                shown.IsSunk ? "Sunk" : $"Structure {structure:P0}, float {floating:P0}", HorizontalAlignment.Left, Size.X - 8, fontSize,
                shown.IsSunk ? Colors.Gray : Colors.White);
        }
        else DrawString(font, new Vector2(4, fontSize + 2), "Side and deck sections, stern to bow", HorizontalAlignment.Left, Size.X - 8, fontSize, Colors.White);
        float top = fontSize + 8, width = Size.X - 8, height = Size.Y - top - 4;
        if (height <= 0f || width <= 0f) return;
        // Side view above (upper and lower side rows, split at the waterline), top view below (the deck row). With the
        // ship's measured outline the rows follow its own profile; otherwise a generic hull.
        float sideH = height * 0.5f, deckH = height * 0.42f, gap = height * 0.08f;
        float deckMid = top + sideH + gap + deckH / 2f;
        Func<float, float> above, below, beam;
        float waterline;
        if (_profile is { } profile)
        {
            float scale = sideH / (profile.MaxTop + profile.MaxDepth);
            waterline = top + profile.MaxTop * scale;
            float wl = waterline;
            above = x => wl - ShipProfile.At(profile.Top, x) * scale;
            below = x => wl - ShipProfile.At(profile.Bottom, x) * scale;
            beam = x => ShipProfile.At(profile.HalfBeam, x) / profile.MaxHalfBeam * deckH / 2f;
        }
        else
        {
            waterline = top + sideH * 0.45f;
            float wl = waterline, keel = top + sideH, t = top;
            above = _ => t;
            below = x => wl + (keel - wl) * KeelDepth(x);
            beam = x => HalfBeam(x) * deckH / 2f;
        }
        const int Steps = 6;
        for (int index = 0; index < 30; index++)
        {
            // A design has no damage; a battle ship's sections carry theirs. Rows: lower side, upper side, deck.
            var section = _ship?.Sections[index];
            int row = index / 10 + 1, column = index % 10;
            float x0 = column / 10f, x1 = (column + 1) / 10f;
            float left = 4 + x0 * width, right = 4 + x1 * width - 1f;
            float wl = waterline;
            Func<float, float> upper = row switch { 3 => x => deckMid - beam(x), 2 => above, _ => _ => wl };
            Func<float, float> lower = row switch { 3 => x => deckMid + beam(x), 2 => _ => wl - 1f, _ => below };
            var upperEdge = new Vector2[Steps + 1];
            var lowerEdge = new Vector2[Steps + 1];
            for (int k = 0; k <= Steps; k++)
            {
                float x = x0 + (x1 - x0) * k / Steps, px = left + (right - left) * k / Steps;
                float u = upper(x), l = lower(x);
                upperEdge[k] = new Vector2(px, MathF.Min(u, l));
                lowerEdge[k] = new Vector2(px, MathF.Max(u, l));
            }
            Polygon(upperEdge, lowerEdge, Intact.Lerp(Wrecked, Math.Clamp(section?.DamageRatio ?? 0f, 0f, 1f)));
            // Cell borders, so the thirty sections read as separate compartments.
            DrawPolyline(upperEdge.Concat(lowerEdge.Reverse()).Append(upperEdge[0]).ToArray(), new Color(0.2f, 0.21f, 0.22f), 1f);
            if (section is null) continue;
            float water = Math.Clamp(section.Water / 100f, 0f, 1f);
            if (water > 0f)
                // Water rises from the bottom edge of the cell.
                Polygon(upperEdge.Select((p, k) => lowerEdge[k].Lerp(p, water)).ToArray(), lowerEdge, Water);
            if (section.OnFire)
            {
                var centre = (upperEdge[Steps / 2] + lowerEdge[Steps / 2]) / 2f;
                DrawCircle(centre, MathF.Max(1.5f, MathF.Min(right - left, lowerEdge[Steps / 2].Y - upperEdge[Steps / 2].Y) * 0.3f), Fire);
            }
        }
        // The waterline across the side view.
        DrawLine(new Vector2(4, waterline - 0.5f), new Vector2(4 + width, waterline - 0.5f), new Color(0.3f, 0.6f, 0.9f), 1f);
    }

    private void Polygon(Vector2[] upperEdge, Vector2[] lowerEdge, Color color)
    {
        // Strips of quads, so a cell whose outline thins to nothing at one end still draws.
        for (int k = 0; k + 1 < upperEdge.Length; k++)
        {
            var quad = new[] { upperEdge[k], upperEdge[k + 1], lowerEdge[k + 1], lowerEdge[k] };
            if (quad[3].Y - quad[0].Y < 0.05f && quad[2].Y - quad[1].Y < 0.05f) continue;
            DrawColoredPolygon(quad, color);
        }
    }
}
