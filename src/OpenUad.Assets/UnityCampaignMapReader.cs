using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OpenUad.Assets;

/// <summary>
/// The campaign map plane settings serialized on the game's <c>CampaignMap</c> component
/// (map width/height, longitude span, bottom latitude and offset), converted to/from map coordinates.
/// </summary>
public readonly record struct CampaignMapSettings(
    double MapWidth,
    double MapHeight,
    double LongitudeLeft,
    double LongitudeRight,
    double BottomLatitude,
    double OffsetX,
    double OffsetY,
    double OffsetZ)
{
    public double UnitsPerDegree => MapWidth / (LongitudeRight - LongitudeLeft);

    public static double MercatorDegrees(double latitude) =>
        Math.Log(Math.Tan(Math.PI / 4.0 + latitude * Math.PI / 360.0)) * 180.0 / Math.PI;

    public static double LatitudeFromMercatorDegrees(double mercatorDegrees) =>
        2.0 * Math.Atan(Math.Exp(mercatorDegrees * Math.PI / 180.0)) * 180.0 / Math.PI - 90.0;

    public (double Longitude, double Latitude) ToLongitudeLatitude(double x, double z)
    {
        double scale = UnitsPerDegree;
        double longitude = LongitudeLeft - (x + OffsetX) / scale;
        double mercator = MercatorDegrees(BottomLatitude) + (MapHeight - OffsetZ - z) / scale;
        return (longitude, LatitudeFromMercatorDegrees(mercator));
    }

    public (double X, double Z) ToWorld(double longitude, double latitude)
    {
        double scale = UnitsPerDegree;
        double x = (LongitudeLeft - longitude) * scale - OffsetX;
        double z = MapHeight - (MercatorDegrees(latitude) - MercatorDegrees(BottomLatitude)) * scale - OffsetZ;
        return (x, z);
    }
}

/// <summary>
/// One of the game's map regions from <c>CampaignBordersManager.Countries</c>: its owning country name,
/// province id, unique id and one or more polygons (longitude/latitude) matching the vanilla map.
/// </summary>
public sealed record CampaignProvinceRegion(
    string Name,
    string ProvinceId,
    string Iso,
    IReadOnlyList<Vec2[]> Polygons);

public sealed record CampaignMapGeometry(
    CampaignMapSettings Settings,
    IReadOnlyList<CampaignProvinceRegion> Regions);

/// <summary>
/// Reads the vanilla campaign map's own province boundary polygons and map projection settings
/// directly from the player's <c>resources.assets</c>, so OpenUAD draws the same province shapes as
/// the game instead of synthesising Voronoi cells from province label points.
/// </summary>
public static class UnityCampaignMapReader
{
    private const int MonoBehaviourClassId = 114;
    private const int FieldsStart = 32; // MonoBehaviour header (28) + empty m_Name

    public static CampaignMapGeometry? TryRead(UnityAssetsReader reader)
    {
        foreach (var entry in reader.SceneObjects.Values)
        {
            if (entry.ClassId != MonoBehaviourClassId || entry.Size < 200_000 || entry.Size > 8_000_000) continue;
            byte[] buffer;
            try
            {
                buffer = reader.ReadSceneObject(entry);
            }
            catch (Exception)
            {
                continue;
            }
            try
            {
                if (TryParseBordersManager(buffer, out long mapPathId, out var rawRegions))
                {
                    if (!reader.SceneObjects.TryGetValue(mapPathId, out var mapEntry)) continue;
                    byte[] mapBuffer = reader.ReadSceneObject(mapEntry);
                    if (!TryParseMapSettings(mapBuffer, out var settings)) continue;
                    var regions = ConvertRegions(rawRegions, settings);
                    if (regions.Count > 0) return new CampaignMapGeometry(settings, regions);
                }
            }
            catch (Exception)
            {
                // Not the borders manager object; keep looking.
            }
        }
        return null;
    }

    private sealed record RawRegion(string Name, string ProvinceId, string Iso, List<Vec2[]> Polygons);

    /// <summary>
    /// Parses the <c>CampaignBordersManager</c> MonoBehaviour fields (countries array, each with
    /// name/province/code, center, polygon list, neighbours and highlight refs) in serialized order.
    /// </summary>
    private static bool TryParseBordersManager(byte[] buffer, out long mapPathId, out List<RawRegion> regions)
    {
        mapPathId = 0;
        regions = new List<RawRegion>();
        var cursor = new Cursor(buffer);
        try
        {
            cursor.Position = FieldsStart;
            int details = cursor.ReadInt();
            if (details < 0 || details > 3) return false;
            _ = cursor.ReadPPtrPath(); // HighlightMaterial
            cursor.ReadInt(); // RegionIdx
            cursor.ReadInt(); // CountryIdx
            _ = cursor.ReadPPtrPath(); // BordersMaterial
            mapPathId = cursor.ReadPPtrPath();
            int count = cursor.ReadInt();
            if (count < 50 || count > 2000) return false;
            for (int i = 0; i < count; i++)
            {
                string name = cursor.ReadString(256);
                string provinceId = cursor.ReadString(256);
                string iso = cursor.ReadString(64);
                cursor.Skip(12); // Center Vector3
                int coordinateCount = cursor.ReadInt();
                if (coordinateCount < 0 || coordinateCount > 10_000) return false;
                var polygons = new List<Vec2[]>(coordinateCount);
                for (int k = 0; k < coordinateCount; k++)
                {
                    int points = cursor.ReadInt();
                    if (points < 0 || points > 200_000) return false;
                    var polygon = new Vec2[points];
                    for (int p = 0; p < points; p++)
                    {
                        float x = cursor.ReadFloat();
                        _ = cursor.ReadFloat(); // Unity world height, always 0 on the map plane
                        float z = cursor.ReadFloat();
                        polygon[p] = new Vec2(x, z);
                    }
                    cursor.Skip(8); // Center Vector2
                    cursor.Skip(16); // rect
                    cursor.Skip(4); // Area
                    cursor.SkipBool(); // Highlight
                    polygons.Add(polygon);
                }
                int neighbourCount = cursor.ReadInt();
                if (neighbourCount < 0 || neighbourCount > 1000) return false;
                for (int k = 0; k < neighbourCount; k++) cursor.ReadString(64);
                cursor.Skip(16); // CountryArea rect
                cursor.ReadInt(); // MainRegionIndex
                _ = cursor.ReadPPtrPath(); // HighlightMesh
                int meshCount = cursor.ReadInt();
                if (meshCount < 0 || meshCount > 50_000) return false;
                cursor.Skip(meshCount * 12); // List<MeshRenderer> PPtrs
                cursor.SkipBool(); // Show
                regions.Add(new RawRegion(name, provinceId, iso, polygons));
            }
            return mapPathId > 0 && regions.Count == count;
        }
        catch (InvalidDataException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool TryParseMapSettings(byte[] buffer, out CampaignMapSettings settings)
    {
        settings = default;
        // CampaignMap ends with inline CampaignMapSettings (8 floats), LayerMask (int) and lastMousePosition (Vector3).
        if (buffer.Length < 64) return false;
        int at = buffer.Length - 48;
        float width = BitConverter.ToSingle(buffer, at);
        float height = BitConverter.ToSingle(buffer, at + 4);
        float left = BitConverter.ToSingle(buffer, at + 8);
        float right = BitConverter.ToSingle(buffer, at + 12);
        float bottom = BitConverter.ToSingle(buffer, at + 16);
        float ox = BitConverter.ToSingle(buffer, at + 20);
        float oy = BitConverter.ToSingle(buffer, at + 24);
        float oz = BitConverter.ToSingle(buffer, at + 28);
        if (!float.IsFinite(width) || !float.IsFinite(height) || !float.IsFinite(left) || !float.IsFinite(right) ||
            !float.IsFinite(bottom) || !float.IsFinite(ox) || !float.IsFinite(oy) || !float.IsFinite(oz)) return false;
        if (width <= 1f || width > 100_000f || height <= 1f || height > 100_000f || right <= left ||
            bottom < -89f || bottom > 89f || MathF.Abs(ox) > 100_000f || MathF.Abs(oy) > 100_000f || MathF.Abs(oz) > 100_000f)
            return false;
        settings = new CampaignMapSettings(width, height, left, right, bottom, ox, oy, oz);
        return true;
    }

    private static List<CampaignProvinceRegion> ConvertRegions(List<RawRegion> raw, CampaignMapSettings settings)
    {
        var result = new List<CampaignProvinceRegion>(raw.Count);
        foreach (var region in raw)
        {
            var polygons = new List<Vec2[]>(region.Polygons.Count);
            foreach (var worldPolygon in region.Polygons)
            {
                var geographic = new Vec2[worldPolygon.Length];
                for (int i = 0; i < worldPolygon.Length; i++)
                {
                    var (longitude, latitude) = settings.ToLongitudeLatitude(worldPolygon[i].X, worldPolygon[i].Y);
                    geographic[i] = new Vec2((float)longitude, (float)latitude);
                }
                polygons.Add(geographic);
            }
            result.Add(new CampaignProvinceRegion(region.Name, region.ProvinceId, region.Iso, polygons));
        }
        return result;
    }

    private sealed class Cursor
    {
        private readonly byte[] _buffer;
        private int _position;

        public Cursor(byte[] buffer) => _buffer = buffer;

        public int Position
        {
            get => _position;
            set => _position = value;
        }

        public int ReadInt()
        {
            Need(4);
            int value = BitConverter.ToInt32(_buffer, _position);
            _position += 4;
            return value;
        }

        public float ReadFloat()
        {
            Need(4);
            float value = BitConverter.ToSingle(_buffer, _position);
            _position += 4;
            return value;
        }

        public string ReadString(int maxLength)
        {
            int length = ReadInt();
            if (length < 0 || length > maxLength) throw new InvalidDataException($"Bad string length {length}.");
            Need(length);
            string value = Encoding.UTF8.GetString(_buffer, _position, length);
            _position += (length + 3) & ~3;
            return value;
        }

        public long ReadPPtrPath()
        {
            _ = ReadInt();
            Need(8);
            long path = BitConverter.ToInt64(_buffer, _position);
            _position += 8;
            return path;
        }

        public void Skip(int bytes)
        {
            if (bytes < 0) throw new InvalidDataException("Negative skip.");
            Need(bytes);
            _position += bytes;
        }

        public void SkipBool()
        {
            Need(1);
            _position += 1;
            _position = (_position + 3) & ~3;
        }

        private void Need(int count)
        {
            if (count < 0 || _position < 0 || _position > _buffer.Length - count)
                throw new InvalidDataException("Truncated campaign map data.");
        }
    }
}
