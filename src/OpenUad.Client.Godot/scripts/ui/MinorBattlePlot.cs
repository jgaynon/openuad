using System;
using System.Collections.Generic;
using Godot;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

/// <summary>
/// Code-drawn tactical summary for a resolved minor-nation surface action: opposing squadron blocks with ship
/// silhouettes, power balance bar, loss markers, damaged-ship note, outcome banner and the last log lines.
/// </summary>
public partial class MinorBattlePlot : Control
{
    private readonly MinorBattleState _battle;
    private readonly string _attacker;
    private readonly string _defender;
    private readonly string _location;

    public MinorBattlePlot(MinorBattleState battle, string attacker, string defender, string location)
    {
        _battle = battle;
        _attacker = attacker;
        _defender = defender;
        _location = location;
        CustomMinimumSize = new Vector2(0, 176);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        MouseFilter = MouseFilterEnum.Ignore;
        ClipContents = true;
    }

    public override void _Draw()
    {
        var size = Size;
        if (size.X < 20f || size.Y < 20f) return;
        var font = ThemeDB.FallbackFont;
        DrawRect(new Rect2(Vector2.Zero, size), new Color("#07151f"));
        for (int i = 1; i < 5; i++)
        {
            float x = size.X * i / 5f;
            DrawLine(new Vector2(x, 0), new Vector2(x, size.Y), new Color(0.25f, 0.4f, 0.5f, 0.12f), 1f);
        }
        string outcome = MinorBattlePlotGeometry.LocalizedOutcome(_battle.Result);
        var outcomeColor = MinorBattlePlotGeometry.OutcomeColor(_battle.Result);
        if (font is not null)
        {
            DrawString(font, new Vector2(12, 20), Loc.T("minorBattle.title", "Minor naval action"),
                HorizontalAlignment.Left, 150f, 14, new Color("#e6f1f5"));
            DrawString(font, new Vector2(150, 20),
                Loc.Format("minorBattle.turnLocation", "Turn {0} at {1}", _battle.StartedTurn, _location),
                HorizontalAlignment.Left, Math.Max(80f, size.X - 300f), 11, new Color("#9fb7c2"));
            DrawString(font, new Vector2(size.X - 180f, 20), outcome,
                HorizontalAlignment.Right, 168f, 13, outcomeColor);
        }
        // Centre power balance bar.
        float share = MinorBattlePlotGeometry.PowerShare(_battle.AttackerPower, _battle.DefenderPower);
        float barX = 12f, barY = 30f, barW = Math.Max(40f, size.X - 24f);
        DrawRect(new Rect2(barX, barY, barW, 10f), new Color(0.35f, 0.18f, 0.18f));
        DrawRect(new Rect2(barX, barY, barW * share, 10f), new Color("#4b8fb0"));
        DrawLine(new Vector2(barX + barW * 0.5f, barY - 3f), new Vector2(barX + barW * 0.5f, barY + 13f),
            new Color(1f, 1f, 1f, 0.35f), 1f);

        // Attacker left, defender right.
        DrawSide(font, _attacker, _battle.AttackerPower, _battle.AttackerShipsBefore, _battle.AttackerLosses,
            12f, 58f, size, attackerSide: true);
        DrawSide(font, _defender, _battle.DefenderPower, _battle.DefenderShipsBefore, _battle.DefenderLosses,
            size.X * 0.52f, 58f, size, attackerSide: false);

        // Damage note and log excerpt.
        string damageLine = _battle.DamagedShipName is { Length: > 0 }
            ? Loc.Format("minorBattle.damaged", "Damaged ship: {0} (-{1} condition)",
                _battle.DamagedShipName, $"{_battle.DefenderShipDamage:P0}")
            : _battle.MinorVsMinor ? "" : Loc.T("minorBattle.noDamage", "No defending ship damaged.");
        if (font is not null && damageLine.Length > 0)
            DrawString(font, new Vector2(12, size.Y - 44), damageLine,
                HorizontalAlignment.Left, size.X - 24f, 11, new Color("#e2c07a"));
        if (font is not null)
        {
            int logStart = Math.Max(0, _battle.Log.Count - 2);
            float y = size.Y - 26f;
            for (int i = logStart; i < _battle.Log.Count; i++)
            {
                DrawString(font, new Vector2(12, y), _battle.Log[i],
                    HorizontalAlignment.Left, size.X - 24f, 10, new Color("#9bb5c2"));
                y += 14f;
            }
        }
    }

    private void DrawSide(Font? font, string name, float power, int shipsBefore, int losses,
        float x, float y, Vector2 size, bool attackerSide)
    {
        var sideColor = attackerSide ? new Color("#74b9d4") : new Color("#e08b70");
        float width = Math.Max(40f, size.X * 0.44f);
        var slots = MinorBattlePlotGeometry.ShipSlots(shipsBefore, x + 4f, y + 24f, 27f, max: 8);
        for (int i = 0; i < slots.Count; i++)
        {
            Vector2 p = slots[i];
            bool lost = i >= slots.Count - losses;
            var hullColor = lost ? new Color(0.35f, 0.38f, 0.42f, 0.55f) : sideColor;
            DrawColoredPolygon(new[]
            {
                p, p + new Vector2(19f, 0f), p + new Vector2(22f, 5f),
                p + new Vector2(17f, 9f), p + new Vector2(2f, 9f),
            }, hullColor);
            DrawRect(new Rect2(p.X + 8f, p.Y - 5f, 6f, 5f), hullColor.Lightened(0.2f));
            if (lost)
            {
                DrawLine(p + new Vector2(1f, -2f), p + new Vector2(18f, 11f), new Color("#e07062"), 1.6f);
                DrawLine(p + new Vector2(18f, -2f), p + new Vector2(1f, 11f), new Color("#e07062"), 1.6f);
            }
        }
        if (font is not null)
        {
            DrawString(font, new Vector2(x, y), name, HorizontalAlignment.Left, width, 13, sideColor);
            DrawString(font, new Vector2(x, y + 56f), Loc.Format("minorBattle.sidePower", "{0} power", $"{power:F0}"),
                HorizontalAlignment.Left, width, 10, new Color("#b9d6df"));
            DrawString(font, new Vector2(x, y + 72f), Loc.Format("minorBattle.losses", "Losses {0} / {1}",
                losses, shipsBefore), HorizontalAlignment.Left, width, 10, new Color("#d7e6ec"));
        }
    }
}
