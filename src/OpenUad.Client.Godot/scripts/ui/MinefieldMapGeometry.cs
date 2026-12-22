using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

/// <summary>Deterministic lon/lat polygon approximation for circular minefield overlays on the campaign chart.</summary>
public static class MinefieldMapGeometry
{
    public static IReadOnlyList<ChartCoordinate> Circle(double longitude, double latitude, double radiusKm, int segments = 28)
    {
        int count = Math.Clamp(segments, 8, 64);
        double safeRadius = Math.Max(0.01, radiusKm);
        double latRadius = safeRadius / 111.0;
        double lonRadius = safeRadius / Math.Max(1e-6, 111.0 * Math.Cos(latitude * Math.PI / 180.0));
        var points = new List<ChartCoordinate>(count);
        for (int i = 0; i < count; i++)
        {
            double angle = Math.Tau * i / count;
            points.Add(new ChartCoordinate(longitude + lonRadius * Math.Cos(angle), latitude + latRadius * Math.Sin(angle)));
        }
        return points;
    }
}
