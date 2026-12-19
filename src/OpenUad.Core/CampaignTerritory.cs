using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenUad.Core;

/// <summary>Plane geometry for drawing each province's territory on a campaign chart.</summary>
public static class CampaignTerritory
{
    /// <summary>
    /// The Voronoi cell of each point within <paramref name="bounds"/> (min and max corners): the part of the bounds
    /// closer to that point than to any other. A point outside the bounds still owns the part of them nearest to it.
    /// Cells are convex and keep the bounds' winding; a point that repeats an earlier one, or owns nothing inside the
    /// bounds, gets an empty cell.
    /// </summary>
    public static IReadOnlyList<Vector2[]> VoronoiCells(IReadOnlyList<Vector2> points, Vector2 min, Vector2 max)
    {
        int n = points.Count;
        var cells = new Vector2[n][];
        var first = new Dictionary<Vector2, int>();
        var box = new[] { min, new Vector2(max.X, min.Y), max, new Vector2(min.X, max.Y) };
        var others = new int[n];
        var distances = new float[n];
        var cell = new List<Vector2>(16);
        var scratch = new List<Vector2>(16);
        for (int i = 0; i < n; i++)
        {
            var p = points[i];
            if (!first.TryAdd(p, i))
            {
                cells[i] = Array.Empty<Vector2>();
                continue;
            }
            // Nearest competitors first: once one is more than twice as far as the cell's farthest corner, no
            // further point can cut the cell.
            int count = 0;
            for (int j = 0; j < n; j++)
            {
                if (points[j] == p) continue;
                others[count] = j;
                distances[count++] = Vector2.DistanceSquared(points[j], p);
            }
            Array.Sort(distances, others, 0, count);
            cell.Clear();
            cell.AddRange(box);
            float reach = Farthest(cell, p);
            for (int k = 0; k < count && cell.Count > 0; k++)
            {
                if (distances[k] > 4f * reach) break;
                var q = points[others[k]];
                // Keep the side of the perpendicular bisector nearer p: (x - mid) · (q - p) <= 0.
                if (!ClipHalfPlane(cell, scratch, (p + q) * 0.5f, q - p)) continue;
                (cell, scratch) = (scratch, cell);
                reach = Farthest(cell, p);
            }
            cells[i] = cell.Count >= 3 && MathF.Abs(Area(cell)) > 0f ? cell.ToArray() : Array.Empty<Vector2>();
        }
        return cells;
    }

    private static float Farthest(List<Vector2> polygon, Vector2 from)
    {
        float farthest = 0f;
        foreach (var v in polygon) farthest = MathF.Max(farthest, Vector2.DistanceSquared(v, from));
        return farthest;
    }

    /// <summary>Clips <paramref name="polygon"/> into <paramref name="result"/>; false when nothing would be cut.</summary>
    private static bool ClipHalfPlane(List<Vector2> polygon, List<Vector2> result, Vector2 origin, Vector2 normal)
    {
        bool inside = true;
        foreach (var v in polygon)
            if (Vector2.Dot(v - origin, normal) > 0f) { inside = false; break; }
        if (inside) return false;
        result.Clear();
        for (int k = 0; k < polygon.Count; k++)
        {
            var a = polygon[k];
            var b = polygon[(k + 1) % polygon.Count];
            float da = Vector2.Dot(a - origin, normal), db = Vector2.Dot(b - origin, normal);
            if (da <= 0f) result.Add(a);
            if ((da < 0f && db > 0f) || (da > 0f && db < 0f)) result.Add(a + (b - a) * (da / (da - db)));
        }
        return true;
    }

    /// <summary>The area of a simple polygon (positive when counter-clockwise).</summary>
    public static float Area(IReadOnlyList<Vector2> polygon)
    {
        float twice = 0f;
        for (int k = 0; k < polygon.Count; k++)
        {
            var a = polygon[k];
            var b = polygon[(k + 1) % polygon.Count];
            twice += a.X * b.Y - b.X * a.Y;
        }
        return twice * 0.5f;
    }
}
