using System.Numerics;

namespace OpenUad.Core.Tests;

internal static class CampaignTerritoryTests
{
    internal static IEnumerable<(string, Action)> All()
    {
        yield return ("Voronoi cells split a chart between provinces by nearest point", Cells);
    }

    private static void Cells()
    {
        var min = new Vector2(0, 0);
        var max = new Vector2(10, 10);
        var cells = CampaignTerritory.VoronoiCells(new[] { new Vector2(2, 5), new Vector2(8, 5) }, min, max);
        Check(Near(CampaignTerritory.Area(cells[0]), 50f) && Near(CampaignTerritory.Area(cells[1]), 50f), "two points halve the chart");
        Check(cells[0].All(v => v.X <= 5f + 1e-4f) && cells[1].All(v => v.X >= 5f - 1e-4f), "the border is the perpendicular bisector");

        var three = CampaignTerritory.VoronoiCells(new[] { new Vector2(2, 2), new Vector2(8, 2), new Vector2(5, 9), new Vector2(5, 9) }, min, max);
        float total = three.Sum(c => CampaignTerritory.Area(c));
        Check(Near(total, 100f), $"cells tile the chart ({total})");
        Check(three[3].Length == 0 && three[2].Length >= 3, "a repeated point gives its cell to the first");
        Check(three.Take(3).All(c => CampaignTerritory.Area(c) > 0f), "cells are counter-clockwise");

        var far = CampaignTerritory.VoronoiCells(new[] { new Vector2(5, 5), new Vector2(50, 5) }, min, max);
        Check(Near(CampaignTerritory.Area(far[0]), 100f) && far[1].Length == 0, "a far point owns nothing in the chart");
        var near = CampaignTerritory.VoronoiCells(new[] { new Vector2(5, 5), new Vector2(11, 5) }, min, max);
        Check(Near(CampaignTerritory.Area(near[0]), 80f) && Near(CampaignTerritory.Area(near[1]), 20f),
            "a point just outside the chart still owns the edge nearest it");

        // Many points: the cells still tile the chart exactly.
        var random = new Random(5);
        var scatter = Enumerable.Range(0, 300).Select(_ => new Vector2(random.NextSingle() * 14 - 2, random.NextSingle() * 14 - 2)).ToArray();
        float tiled = CampaignTerritory.VoronoiCells(scatter, min, max).Sum(c => c.Length == 0 ? 0f : CampaignTerritory.Area(c));
        Check(MathF.Abs(tiled - 100f) < 1e-2f, $"many cells tile the chart ({tiled})");
        Check(CampaignTerritory.VoronoiCells(Array.Empty<Vector2>(), min, max).Count == 0, "no points, no cells");
    }

    private static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-3f;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
