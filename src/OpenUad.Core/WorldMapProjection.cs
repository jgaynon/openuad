namespace OpenUad.Core;

/// <summary>
/// Calibration of vanilla UAD's <c>world_map_16k</c> texture (north-up after flipping Unity's bottom-up rows)
/// to geographic coordinates: Mercator latitude over the full texture, longitude wrapped at the texture seam.
/// The bounds are derived from the serialized CampaignMap settings (width 200, height 152.24, longitude
/// 0..360, bottom latitude -81.075, offset 7.9/0/54.5) and verified against the texture's land mask.
/// </summary>
public static class WorldMapProjection
{
    /// <summary>Longitude at the left/right edge of the north-up texture, degrees east.</summary>
    public const double SeamLongitude = 165.78;
    public const double TopLatitude = 83.7729104757709;
    public const double BottomLatitude = -72.4986903470299;
    public const double WorldLongitudeSpan = 360.0;

    public static double MercatorY(double latitude)
    {
        double clamped = Math.Clamp(latitude, -85.05112878, 85.05112878);
        return Math.Log(Math.Tan(Math.PI / 4.0 + clamped * Math.PI / 360.0));
    }

    public static double LatitudeFromMercatorY(double y) =>
        2.0 * Math.Atan(Math.Exp(y)) * 180.0 / Math.PI - 90.0;

    /// <summary>Horizontal texture fraction for a longitude, wrapped into [0, 1).</summary>
    public static double LongitudeFraction(double longitude)
    {
        double u = ((longitude - SeamLongitude) / WorldLongitudeSpan) % 1.0;
        return u < 0 ? u + 1.0 : u;
    }

    /// <summary>Maps longitude/latitude to north-up texture coordinates (u right, v down).</summary>
    public static (double U, double V) ToTextureUv(double longitude, double latitude)
    {
        double top = MercatorY(TopLatitude), bottom = MercatorY(BottomLatitude);
        return (LongitudeFraction(longitude), (top - MercatorY(latitude)) / (top - bottom));
    }

    /// <summary>Maps north-up texture coordinates back to longitude (unwrapped from the seam) and latitude.</summary>
    public static (double Longitude, double Latitude) FromTextureUv(double u, double v)
    {
        double top = MercatorY(TopLatitude), bottom = MercatorY(BottomLatitude);
        double longitude = SeamLongitude + u * WorldLongitudeSpan;
        double latitude = LatitudeFromMercatorY(top - v * (top - bottom));
        return (longitude, latitude);
    }
}
