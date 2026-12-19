using System;
using Godot;
using OpenUad.Core.Battle;

namespace OpenUad.Client.Godot;

/// <summary>
/// A side view of one ship's thirty hull sections, as in the original's damage panel: deck on top, upper side, then lower
/// side, stern on the left. Damage reddens a section, water fills it blue from below and fire marks it orange.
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

    public SectionMap() => CustomMinimumSize = new Vector2(0, 92);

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
        float top = fontSize + 8, height = Size.Y - top - 2, width = Size.X - 8;
        if (height <= 0f || width <= 0f) return;
        float cellW = width / 10f, cellH = height / 3f;
        foreach (var section in _ship.Sections)
        {
            int column = section.Index % 10, row = 3 - section.Row; // deck row on top
            var rect = new Rect2(4 + column * cellW, top + row * cellH, cellW - 1f, cellH - 1f);
            DrawRect(rect, Intact.Lerp(Wrecked, Math.Clamp(section.DamageRatio, 0f, 1f)));
            float water = Math.Clamp(section.Water / 100f, 0f, 1f);
            if (water > 0f)
                DrawRect(new Rect2(rect.Position.X, rect.End.Y - rect.Size.Y * water, rect.Size.X, rect.Size.Y * water), Water);
            if (section.OnFire)
                DrawRect(rect.Grow(-rect.Size.Y * 0.3f), Fire);
        }
    }
}
