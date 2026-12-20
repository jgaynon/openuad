using System;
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
        if (_ship is null)
        {
            DrawString(font, new Vector2(4, fontSize + 2), "No ship selected", HorizontalAlignment.Left, -1, fontSize, Colors.Gray);
            return;
        }
        float structure = 1f - _ship.StructureRatio, floating = 1f - _ship.FloodingRatio;
        DrawString(font, new Vector2(4, fontSize + 2),
            // The ship's name is in the follow list above; the original's panel shows these two figures.
            _ship.IsSunk ? "Sunk" : $"Structure {structure:P0}, float {floating:P0}", HorizontalAlignment.Left, Size.X - 8, fontSize,
            _ship.IsSunk ? Colors.Gray : Colors.White);
        float top = fontSize + 8, width = Size.X - 8, height = Size.Y - top - 4;
        if (height <= 0f || width <= 0f) return;
        // Side view above (upper and lower side rows, split at the waterline), top view below (the deck row).
        float sideH = height * 0.5f, deckH = height * 0.42f, gap = height * 0.08f;
        float waterline = top + sideH * 0.45f, keel = top + sideH;
        float deckMid = top + sideH + gap + deckH / 2f;
        foreach (var section in _ship.Sections)
        {
            int column = section.Index % 10;
            float x0 = column / 10f, x1 = (column + 1) / 10f;
            float left = 4 + x0 * width, right = 4 + x1 * width - 1f;
            Vector2[] cell = section.Row switch
            {
                3 => new[]
                {
                    new Vector2(left, deckMid - HalfBeam(x0) * deckH / 2f), new Vector2(right, deckMid - HalfBeam(x1) * deckH / 2f),
                    new Vector2(right, deckMid + HalfBeam(x1) * deckH / 2f), new Vector2(left, deckMid + HalfBeam(x0) * deckH / 2f),
                },
                2 => new[] { new Vector2(left, top), new Vector2(right, top), new Vector2(right, waterline - 1f), new Vector2(left, waterline - 1f) },
                _ => new[]
                {
                    new Vector2(left, waterline), new Vector2(right, waterline),
                    new Vector2(right, waterline + (keel - waterline) * KeelDepth(x1)), new Vector2(left, waterline + (keel - waterline) * KeelDepth(x0)),
                },
            };
            DrawColoredPolygon(cell, Intact.Lerp(Wrecked, Math.Clamp(section.DamageRatio, 0f, 1f)));
            float water = Math.Clamp(section.Water / 100f, 0f, 1f);
            if (water > 0f)
            {
                // Water rises from the bottom edge of the cell.
                var filled = new[]
                {
                    cell[3].Lerp(cell[0], water), cell[2].Lerp(cell[1], water), cell[2], cell[3],
                };
                DrawColoredPolygon(filled, Water);
            }
            if (section.OnFire)
            {
                var centre = (cell[0] + cell[1] + cell[2] + cell[3]) / 4f;
                DrawCircle(centre, MathF.Min(right - left, cell[3].Y - cell[0].Y) * 0.3f, Fire);
            }
        }
        // The waterline across the side view.
        DrawLine(new Vector2(4, waterline - 0.5f), new Vector2(4 + width, waterline - 0.5f), new Color(0.3f, 0.6f, 0.9f), 1f);
    }
}
