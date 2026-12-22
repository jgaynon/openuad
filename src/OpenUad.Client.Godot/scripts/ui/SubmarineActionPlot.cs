using System;
using System.Collections.Generic;
using Godot;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

/// <summary>
/// Tactical plot for an active submarine action: depth bands and ruler, sea surface, convoy transports and
/// escorts with wakes, sonar/depth-charge rings, torpedo tracks, boat depth/posture and hull/score readouts.
/// Drawn entirely in code (no game-derived assets).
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
        CustomMinimumSize = new Vector2(0, 236);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        MouseFilter = MouseFilterEnum.Ignore;
        ClipContents = true;
    }

    public override void _Draw()
    {
        var size = Size;
        if (size.X < 20f || size.Y < 20f) return;
        var font = ThemeDB.FallbackFont;
        var drawer = new CanvasItemDrawer(this);
        drawer.FillRect(new Rect2(Vector2.Zero, size), new Color("#07151f"));
        if (_battle is null)
        {
            DrawDepthBands(drawer, size, showRuler: false);
            if (font is not null)
                DrawString(font, new Vector2(16, size.Y * 0.5f),
                    Loc.T("submarines.plot.noAction", "No active submarine action. Launch an attack to open the tactical plot."),
                    HorizontalAlignment.Left, size.X - 32f, 14, new Color("#9fb7c2"));
            return;
        }
        float surface = size.Y * SubmarinePlotGeometry.SurfaceFraction;
        DrawDepthBands(drawer, size, showRuler: true);

        // Header, round/action badge and depth posture.
        string title = string.IsNullOrWhiteSpace(_battle.MissionTitle)
            ? Loc.T("submarines.plot.title", "Submarine action") : _battle.MissionTitle;
        string posture = SubmarinePlotGeometry.LocalizedPosture(_battle);
        if (font is not null)
        {
            DrawString(font, new Vector2(12, 20),
                $"{title}  -  {_attacker} {_battle.SubmarineName} vs {_defender}",
                HorizontalAlignment.Left, Math.Max(140f, size.X - 250f), 14, new Color("#e6f1f5"));
            DrawString(font, new Vector2(size.X - 224f, 20),
                Loc.Format("submarines.plot.round", "Round {0}", Math.Max(1, _battle.Round)),
                HorizontalAlignment.Left, 90f, 12, new Color("#9bd8f0"));
            DrawString(font, new Vector2(size.X - 142f, 20), _battle.LastAction.Length > 0 ? _battle.LastAction : posture,
                HorizontalAlignment.Left, 136f, 12, new Color("#ffd27a"));
            DrawString(font, new Vector2(12, surface - 8f), Loc.T("submarines.plot.surface", "SURFACE"),
                HorizontalAlignment.Left, 120f, 10, new Color("#7fb2c8"));
            DrawString(font, new Vector2(12, surface + 14f), Loc.T("submarines.plot.periscope", "PERISCOPE DEPTH"),
                HorizontalAlignment.Left, 150f, 9, new Color(0.55f, 0.72f, 0.8f, 0.65f));
            DrawString(font, new Vector2(12, size.Y - 62f), Loc.T("submarines.plot.deep", "DEEP WATER"),
                HorizontalAlignment.Left, 120f, 9, new Color(0.42f, 0.58f, 0.68f, 0.55f));
        }
        drawer.Line(new Vector2(0, surface), new Vector2(size.X, surface), new Color("#4b8ca8"), 2f);

        // Convoy transports and their wakes.
        int shownTransports = SubmarinePlotGeometry.VisibleTransports(_battle);
        for (int i = 0; i < shownTransports; i++)
        {
            Vector2 p = SubmarinePlotGeometry.TransportPoint(i, surface, _battle.Round);
            drawer.Line(new Vector2(p.X - 18f, p.Y + 4f), new Vector2(p.X - 2f, p.Y + 4f), new Color(1f, 1f, 1f, 0.12f), 1.5f);
            var hull = new[]
            {
                p, p + new Vector2(28f, 0f), p + new Vector2(33f, 5f),
                p + new Vector2(27f, 10f), p + new Vector2(2f, 10f),
            };
            drawer.Polygon(hull, new Color("#6e8490"));
            drawer.Rect(new Rect2(p.X + 11f, p.Y - 6f, 8f, 6f), new Color("#8ea4af"));
            drawer.Rect(new Rect2(p.X + 6f, p.Y + 2f, 4f, 3f), new Color("#b9cbd3"));
            drawer.Rect(new Rect2(p.X + 19f, p.Y + 2f, 4f, 3f), new Color("#b9cbd3"));
            // Torpedo hit markers for the first transports in an attack round.
            if (_battle.LastAction == "Attack" && _battle.TorpedoHits > 0 && i < Math.Min(3, _battle.TorpedoHits))
            {
                drawer.Line(new Vector2(p.X + 6f, p.Y + 13f), new Vector2(p.X + 14f, p.Y - 15f), new Color("#ffb44c"), 2f);
                drawer.Line(new Vector2(p.X + 14f, p.Y - 15f), new Vector2(p.X + 6f, p.Y - 15f), new Color("#ffb44c"), 2f);
                drawer.Circle(new Vector2(p.X + 13f, p.Y + 2f), 8f + (_battle.Round % 3) * 2f, new Color(1f, 0.55f, 0.25f, 0.35f));
            }
        }
        // Sunk transports stay on the plot as crosses/derelict marks.
        int sunkShown = Math.Clamp(_battle.TransportsSunk, 0, 8);
        for (int i = 0; i < sunkShown; i++)
        {
            float x = 26f + (i % 4) * 44f;
            float y = surface + 112f + (i / 4) * 16f;
            drawer.Line(new Vector2(x, y), new Vector2(x + 12f, y + 12f), new Color("#c46258"), 2f);
            drawer.Line(new Vector2(x + 12f, y), new Vector2(x, y + 12f), new Color("#c46258"), 2f);
        }
        if (font is not null)
            DrawString(font, new Vector2(12, size.Y - 46),
                Loc.Format("submarines.plot.transports", "Transports left {0}  sunk {1}  damage {2}",
                    _battle.Transports, _battle.TransportsSunk, $"{_battle.TransportDamage:P0}"),
                HorizontalAlignment.Left, 320f, 11, new Color("#d7e6ec"));

        // Escorts on the surface: hulls, wakes, sonar sweeps and depth-charge rings.
        int escorts = Math.Clamp(_battle.EscortNames.Count, 0, 8);
        for (int i = 0; i < escorts; i++)
        {
            Vector2 p = SubmarinePlotGeometry.EscortPoint(i, escorts, size.X, surface, _battle.Round);
            float hullShare = escorts == 0 ? 0f : Math.Clamp(_battle.EscortHull / Math.Max(1f, 12f * escorts), 0f, 1f);
            var color = hullShare > 0.3f ? new Color("#cfdfe6") : new Color("#6d767b");
            drawer.Line(new Vector2(p.X - 22f, p.Y + 4f), new Vector2(p.X + 2f, p.Y + 4f), new Color(0.75f, 0.9f, 0.98f, 0.22f), 1.5f);
            drawer.Polygon(new[]
            {
                p, p + new Vector2(26f, 0f), p + new Vector2(31f, 6f),
                p + new Vector2(24f, 11f), p + new Vector2(3f, 11f),
            }, color);
            drawer.Rect(new Rect2(p.X + 10f, p.Y - 7f, 8f, 7f), new Color("#9bb0bb"));
            drawer.Rect(new Rect2(p.X + 13f, p.Y - 13f, 2f, 6f), new Color("#b6c8d0"));
            // Sonar sweep arcs from each escort.
            float sweepStart = ((-_battle.Round * 0.55f) + i * 0.4f) % MathF.Tau;
            drawer.Arc(new Vector2(p.X + 14f, p.Y + 10f), 18f + (_battle.Round % 3) * 4f, sweepStart, sweepStart + 1.1f,
                new Color(0.55f, 0.85f, 1f, 0.35f), 1.2f);
            if (i == 0 && _battle.DepthChargeHits + _battle.DepthChargesMissed > 0 && _battle.LastAction != "Withdraw")
            {
                float radius = 16f + 6f * (_battle.Round % 3);
                drawer.Arc(new Vector2(p.X + 14f, surface + 38f), radius, 0f, MathF.Tau,
                    new Color(1f, 0.55f, 0.35f, 0.65f), 1.5f);
                drawer.Circle(new Vector2(p.X + 14f, surface + 38f), 3.5f, new Color(1f, 0.68f, 0.4f, 0.65f));
            }
        }
        if (font is not null)
            DrawString(font, new Vector2(size.X - 284f, size.Y - 46),
                Loc.Format("submarines.plot.escorts", "Escorts {0}  DC hits {1}/{2}",
                    _battle.EscortNames.Count, _battle.DepthChargeHits,
                    _battle.DepthChargeHits + _battle.DepthChargesMissed),
                HorizontalAlignment.Left, 276f, 11, new Color("#d7e6ec"));

        // Torpedo tracks when attacking or after successful hits.
        float depthFraction = SubmarinePlotGeometry.DepthFraction(_battle);
        Vector2 subPoint = SubmarinePlotGeometry.SubmarinePoint(size.X, size.Y, depthFraction);
        if (_battle.Active && (_battle.LastAction == "Attack" || _battle.TorpedoHits > 0))
        {
            int tracks = Math.Min(3, Math.Max(1, Math.Max(_battle.TorpedoHits, 1)));
            for (int t = 0; t < tracks; t++)
            {
                Vector2 target = shownTransports > 0
                    ? SubmarinePlotGeometry.TransportPoint(Math.Min(t, shownTransports - 1), surface, _battle.Round) + new Vector2(14f, 4f)
                    : new Vector2(size.X * 0.30f + t * 26f, surface + 28f);
                for (int seg = 0; seg < 4; seg++)
                {
                    float a = seg / 4f;
                    float b = Math.Min(1f, (seg + 0.7f) / 4f);
                    Vector2 from = subPoint.Lerp(target, a);
                    Vector2 to = subPoint.Lerp(target, b);
                    drawer.Line(from, to, new Color(1f, 0.72f, 0.3f, 0.8f), 2f);
                    if (seg % 2 == 0) drawer.Circle(from, 1.8f, new Color(1f, 0.88f, 0.62f, 0.65f));
                }
            }
        }
        else if (_battle.Active && _battle.LastAction == "Evade")
        {
            drawer.Arc(subPoint, 34f + (_battle.Round % 2) * 8f, 0f, MathF.Tau, new Color(0.5f, 0.85f, 1f, 0.35f), 1.4f);
        }

        // Submarine silhouette below the surface, with depth line, hull/class label and periscope at shallow depth.
        var subColor = _battle.Active ? new Color("#77b8c9") : new Color("#66747b");
        float hullWidth = 116f, hullHeight = 22f;
        drawer.Line(new Vector2(subPoint.X, surface), new Vector2(subPoint.X, subPoint.Y), new Color(0.55f, 0.78f, 0.9f, 0.25f), 1f);
        var boat = new[]
        {
            new Vector2(subPoint.X - hullWidth * 0.5f, subPoint.Y),
            new Vector2(subPoint.X - hullWidth * 0.30f, subPoint.Y - hullHeight * 0.55f),
            new Vector2(subPoint.X + hullWidth * 0.34f, subPoint.Y - hullHeight * 0.50f),
            new Vector2(subPoint.X + hullWidth * 0.5f, subPoint.Y),
            new Vector2(subPoint.X + hullWidth * 0.32f, subPoint.Y + hullHeight * 0.5f),
            new Vector2(subPoint.X - hullWidth * 0.34f, subPoint.Y + hullHeight * 0.5f),
        };
        drawer.Polygon(boat, subColor);
        drawer.Rect(new Rect2(subPoint.X - 5f, subPoint.Y - 18f, 10f, 12f), subColor);
        if (depthFraction <= 0.58f)
            drawer.Line(new Vector2(subPoint.X, subPoint.Y - 18f), new Vector2(subPoint.X, subPoint.Y - 34f), subColor, 2f);
        drawer.Line(new Vector2(subPoint.X - hullWidth * 0.5f, subPoint.Y + 4f),
            new Vector2(subPoint.X - hullWidth * 0.68f, subPoint.Y + 8f), new Color(0.55f, 0.8f, 0.9f, 0.5f), 2f);
        if (font is not null)
            DrawString(font, new Vector2(subPoint.X - 90f, subPoint.Y + 34f),
                $"{_battle.SubmarineName}  " +
                Loc.Format("submarines.plot.depth", "{0} m", $"{SubmarinePlotGeometry.DepthMeters(_battle):F0}") + $"  {posture}",
                HorizontalAlignment.Center, 180f, 10, new Color("#bfe4ef"));

        // Bottom hull bars and tactical readout.
        float maxHull = Math.Max(1f, _spec?.HullStrength * 10f ?? Math.Max(_battle.SubmarineHull, 10f));
        float subShare = SubmarinePlotGeometry.BarFraction(_battle.SubmarineHull, maxHull);
        drawer.Rect(new Rect2(12f, size.Y - 34f, 190f, 10f), new Color(0.15f, 0.22f, 0.27f));
        drawer.Rect(new Rect2(12f, size.Y - 34f, 190f * subShare, 10f),
            subShare > 0.4f ? new Color("#53d38a") : new Color("#ff8b5c"));
        float escShare = SubmarinePlotGeometry.BarFraction(_battle.EscortHull, _battle.EscortHull + 30f);
        drawer.Rect(new Rect2(size.X - 202f, size.Y - 34f, 190f, 10f), new Color(0.15f, 0.22f, 0.27f));
        drawer.Rect(new Rect2(size.X - 202f, size.Y - 34f, 190f * escShare, 10f), new Color("#e2b45c"));
        if (font is not null)
        {
            DrawString(font, new Vector2(12, size.Y - 38f),
                Loc.Format("submarines.plot.boatHull", "Boat hull {0} / {1}",
                    $"{_battle.SubmarineHull:F0}", $"{maxHull:F0}"),
                HorizontalAlignment.Left, 190f, 10, new Color("#b9d6df"));
            DrawString(font, new Vector2(size.X - 202f, size.Y - 38f),
                Loc.Format("submarines.plot.escortHull", "Escort hull {0}", $"{_battle.EscortHull:F0}"),
                HorizontalAlignment.Left, 190f, 10, new Color("#b9d6df"));
            DrawString(font, new Vector2(size.X - 480f, size.Y - 10f),
                Loc.Format("submarines.plot.posture", "Posture: {0}  War score {1}",
                    posture, $"{_battle.VictoryPointsGained:F1}"),
                HorizontalAlignment.Right, 468f, 11, new Color("#9bd8f0"));
        }
        if (!_battle.Active)
        {
            drawer.Rect(new Rect2(size.X * 0.28f, size.Y * 0.40f, size.X * 0.44f, 44f), new Color(0.02f, 0.07f, 0.1f, 0.82f));
            if (font is not null)
            {
                DrawString(font, new Vector2(size.X * 0.30f, size.Y * 0.40f + 20f), _battle.Result,
                    HorizontalAlignment.Center, size.X * 0.40f, 17, new Color("#ffd27a"));
                DrawString(font, new Vector2(size.X * 0.30f, size.Y * 0.40f + 37f),
                    Loc.Format("submarines.plot.resultSummary", "{0} transport(s) sunk, {1} war score",
                        _battle.TransportsSunk, $"{_battle.VictoryPointsGained:F1}"),
                    HorizontalAlignment.Center, size.X * 0.40f, 10, new Color("#cfe3ea"));
            }
        }
    }

    private static void DrawDepthBands(CanvasItemDrawer drawer, Vector2 size, bool showRuler)
    {
        float surface = size.Y * SubmarinePlotGeometry.SurfaceFraction;
        float deep = size.Y * SubmarinePlotGeometry.DeepsFraction;
        drawer.FillRect(new Rect2(0, 0, size.X, surface), new Color("#0b2231"));
        drawer.FillRect(new Rect2(0, surface, size.X, deep - surface), new Color("#081a27"));
        drawer.FillRect(new Rect2(0, deep, size.X, size.Y - deep), new Color("#04101a"));
        for (int i = 1; i < 6; i++)
        {
            float x = size.X * i / 6f;
            drawer.Line(new Vector2(x, 0), new Vector2(x, size.Y), new Color(0.22f, 0.38f, 0.48f, 0.14f), 1f);
        }
        for (int i = 1; i < 8; i++)
        {
            float y = size.Y * i / 8f;
            drawer.Line(new Vector2(0, y), new Vector2(size.X, y), new Color(0.22f, 0.38f, 0.48f, 0.11f), 1f);
        }
        if (!showRuler) return;
        float rulerX = size.X - 34f;
        drawer.Line(new Vector2(rulerX, surface), new Vector2(rulerX, size.Y - 20f), new Color(0.5f, 0.7f, 0.8f, 0.35f), 1f);
        for (int i = 0; i <= 4; i++)
        {
            float y = surface + (size.Y - 28f - surface) * i / 4f;
            drawer.Line(new Vector2(rulerX - 4f, y), new Vector2(rulerX, y), new Color(0.6f, 0.8f, 0.9f, 0.55f), 1f);
        }
    }

    /// <summary>Tiny drawing wrapper keeps the plot's coordinate calls compact.</summary>
    private sealed class CanvasItemDrawer
    {
        private readonly CanvasItem _canvas;
        public CanvasItemDrawer(CanvasItem canvas) => _canvas = canvas;
        public void FillRect(Rect2 rect, Color color) => _canvas.DrawRect(rect, color);
        public void Rect(Rect2 rect, Color color) => _canvas.DrawRect(rect, color);
        public void Line(Vector2 from, Vector2 to, Color color, float width) => _canvas.DrawLine(from, to, color, width);
        public void Polygon(Vector2[] points, Color color) => _canvas.DrawColoredPolygon(points, color);
        public void Circle(Vector2 center, float radius, Color color) => _canvas.DrawCircle(center, radius, color);
        public void Arc(Vector2 center, float radius, float start, float end, Color color, float width) =>
            _canvas.DrawArc(center, radius, start, end, 28, color, width, true);
    }
}
