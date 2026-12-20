using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Core.Battle;

namespace OpenUad.Client.Godot;

/// <summary>
/// One card per gun group and one for the torpedo tubes of the commanded ship, as in the original's battle panel: a
/// mount icon, the calibre, the mounts, the rounds left and a mark for each mount, filled once it is loaded, crossed
/// out once it is knocked out. Main guns come first, then by calibre.
/// </summary>
public partial class GunCards : Control
{
    private const float CardWidth = 74f, CardHeight = 104f, Gap = 4f;
    private static readonly Color CardColor = new(0.22f, 0.25f, 0.28f, 0.95f);
    private static readonly Color IconColor = new(0.68f, 0.72f, 0.75f);
    private static readonly Color Calibre = new(0.45f, 0.7f, 1f);
    private static readonly Color LoadedColor = new(0.35f, 0.85f, 0.4f);
    private static readonly Color Loading = new(0.85f, 0.75f, 0.3f);
    private static readonly Color Lost = new(0.85f, 0.2f, 0.15f);

    private BattleShip? _ship;

    /// <summary>The ship whose guns are shown, or null for none.</summary>
    public BattleShip? Ship
    {
        get => _ship;
        set
        {
            _ship = value;
            UpdateMinimumSize();
            QueueRedraw();
        }
    }

    private sealed record Card(string Calibre, string Mounts, string Kind, int Ammo, IReadOnlyList<(bool Lost, bool Loaded)> Marks, int Barrels, bool Torpedo);

    private IReadOnlyList<Card> Cards()
    {
        if (_ship is null) return Array.Empty<Card>();
        var cards = _ship.Guns
            .GroupBy(g => (g.Spec.Gun.CaliberInch, g.Spec.Barrels, g.Spec.IsMain))
            .OrderByDescending(g => g.Key.IsMain).ThenByDescending(g => g.Key.CaliberInch)
            .Select(g => new Card($"{g.Key.CaliberInch:0.#}\"", $"{g.Count()}x{g.Key.Barrels}", g.Key.IsMain ? "Main" : "Sec",
                g.Where(x => !x.IsDestroyed).Sum(x => x.Ammo),
                g.Select(x => (x.IsDestroyed, !x.IsDestroyed && x.ReloadLeft <= 0f && x.Ammo > 0)).ToList(), g.Key.Barrels, false))
            .ToList();
        if (_ship.Torpedoes.Count > 0)
            cards.Add(new Card("Torp", $"{_ship.Torpedoes.Count}x{_ship.Torpedoes.Max(t => t.Spec.Tubes)}", "Tubes",
                _ship.Torpedoes.Sum(t => t.Ammo), _ship.Torpedoes.Select(t => (false, t.ReloadLeft <= 0f && t.Ammo > 0)).ToList(),
                1, true));
        return cards;
    }

    private int PerRow => Math.Max(1, (int)((Math.Max(Size.X, CardWidth) + Gap) / (CardWidth + Gap)));

    public override Vector2 _GetMinimumSize()
    {
        int count = Cards().Count;
        if (count == 0) return Vector2.Zero;
        int rows = (count + PerRow - 1) / PerRow;
        return new Vector2(0, rows * (CardHeight + Gap));
    }

    public override void _Notification(int what)
    {
        if (what == NotificationResized) UpdateMinimumSize();
    }

    public override void _Draw()
    {
        var font = GetThemeDefaultFont();
        int size = GetThemeDefaultFontSize();
        int small = Math.Max(10, size - 3);
        var cards = Cards();
        for (int i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            var origin = new Vector2(i % PerRow * (CardWidth + Gap), i / PerRow * (CardHeight + Gap));
            DrawRect(new Rect2(origin, new Vector2(CardWidth, CardHeight)), CardColor);
            var centre = origin + new Vector2(CardWidth / 2f, 18f);
            DrawMountIcon(centre, card);
            DrawString(font, origin + new Vector2(0, 46f), card.Calibre, HorizontalAlignment.Center, CardWidth, size, Calibre);
            DrawString(font, origin + new Vector2(0, 46f + small + 2f), $"{card.Mounts} {card.Kind}", HorizontalAlignment.Center,
                CardWidth, small, Colors.LightGray);
            bool empty = card.Ammo <= 0;
            DrawString(font, origin + new Vector2(0, 46f + 2f * (small + 2f)), empty ? "No ammo" : $"{card.Ammo:N0} rds",
                HorizontalAlignment.Center, CardWidth, small, empty ? Lost : Colors.White);
            DrawMarks(origin + new Vector2(0, CardHeight - 9f), card.Marks);
        }
    }

    // A turret seen from above, its barrels pointing ahead; torpedo tubes are a long thin tube.
    private void DrawMountIcon(Vector2 centre, Card card)
    {
        if (card.Torpedo)
        {
            DrawRect(new Rect2(centre - new Vector2(16f, 3f), new Vector2(32f, 6f)), IconColor);
            DrawCircle(centre + new Vector2(16f, 0f), 3f, IconColor);
            return;
        }
        float spacing = 5f, start = -(card.Barrels - 1) * spacing / 2f;
        for (int b = 0; b < card.Barrels; b++)
            DrawLine(centre + new Vector2(start + b * spacing, 0f), centre + new Vector2(start + b * spacing, -16f), IconColor, 2f);
        DrawCircle(centre, 10f, IconColor);
        DrawCircle(centre, 10f, CardColor.Darkened(0.4f), false, 1.5f);
    }

    // A dot per mount: green when loaded, amber while loading, a red cross when knocked out.
    private void DrawMarks(Vector2 rowStart, IReadOnlyList<(bool Lost, bool Loaded)> marks)
    {
        if (marks.Count == 0) return;
        float spacing = Math.Min(10f, (CardWidth - 8f) / marks.Count);
        float x = rowStart.X + (CardWidth - spacing * (marks.Count - 1)) / 2f;
        foreach (var (lost, loaded) in marks)
        {
            var at = new Vector2(x, rowStart.Y);
            if (lost)
            {
                DrawLine(at - new Vector2(3f, 3f), at + new Vector2(3f, 3f), Lost, 1.5f);
                DrawLine(at + new Vector2(-3f, 3f), at + new Vector2(3f, -3f), Lost, 1.5f);
            }
            else DrawCircle(at, 3.5f, loaded ? LoadedColor : Loading, loaded, loaded ? -1f : 1.5f);
            x += spacing;
        }
    }
}
