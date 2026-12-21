namespace OpenUad.Core.Tests;

internal static class WorldMapProjectionTests
{
    internal static IEnumerable<(string, Action)> All()
    {
        yield return ("WorldMapProjection maps the vanilla texture seam, Mercator rows and round-trips", MapsVanillaTexture);
    }

    private static void MapsVanillaTexture()
    {
        var (u0, v0) = WorldMapProjection.ToTextureUv(WorldMapProjection.SeamLongitude, WorldMapProjection.TopLatitude);
        Check(Near(u0, 0) && Near(v0, 0), $"seam/top maps to texture origin ({u0}, {v0})");
        var (u1, v1) = WorldMapProjection.ToTextureUv(WorldMapProjection.SeamLongitude + 180, WorldMapProjection.TopLatitude);
        Check(Near(u1, 0.5) && Near(v1, 0), $"antimeridian maps to horizontal centre ({u1}, {v1})");
        var (_, vBottom) = WorldMapProjection.ToTextureUv(WorldMapProjection.SeamLongitude, WorldMapProjection.BottomLatitude);
        Check(Near(vBottom, 1), $"bottom latitude maps to texture bottom ({vBottom})");
        Check(Near(WorldMapProjection.ToTextureUv(WorldMapProjection.SeamLongitude - 0.001, 0).U, 1.0 - 0.001 / 360.0, 1e-9),
            "a longitude just west of the seam wraps to the right edge");

        foreach (var (lon, lat) in new[] { (0.0, 51.5), (139.7, 35.7), (-74.0, 40.7), (174.0, -41.0), (-58.0, -34.6) })
        {
            var (u, v) = WorldMapProjection.ToTextureUv(lon, lat);
            Check(u >= 0 && u < 1 && v > 0 && v < 1, $"texture coordinate in range for ({lon}, {lat}): ({u}, {v})");
            var (backLon, backLat) = WorldMapProjection.FromTextureUv(u, v);
            double lonDiff = Math.IEEERemainder(backLon - lon, 360.0);
            Check(Math.Abs(lonDiff) < 1e-9 && Math.Abs(backLat - lat) < 1e-9,
                $"round trip ({lon}, {lat}) -> ({u}, {v}) -> ({backLon}, {backLat})");
        }

        // Higher latitudes are stretched vertically in Mercator, so texture v advances faster there.
        double v50 = WorldMapProjection.ToTextureUv(0, 50).V, v60 = WorldMapProjection.ToTextureUv(0, 60).V;
        double v70 = WorldMapProjection.ToTextureUv(0, 70).V;
        Check(v50 - v60 > 0 && v60 - v70 > v50 - v60, "Mercator row spacing increases toward the pole");
    }

    private static bool Near(double a, double b, double tolerance = 1e-9) => Math.Abs(a - b) < tolerance;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
