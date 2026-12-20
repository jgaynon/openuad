using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

/// <summary>Geographic chart. Projection and viewport never affect route timing.</summary>
public partial class CampaignChart : Control
{
    // A pale paper chart, as the original's campaign map: grey-green sea, muted earth-toned nations, thin dark borders.
    private static readonly Color Water = new("#c3cfcb");
    private static readonly Color Grid = new("#b3c0bc");
    private static readonly Color Land = new("#c9c2a8");
    private static readonly Color Coast = new("#5d5a4f");
    private static readonly Color RouteColor = new("#7d8c90");
    private static readonly Color SelectedRoute = new("#1f8f80");
    private static readonly Color Port = new("#9a6a1f");
    private static readonly Color Rival = new("#b4493a");
    private static readonly Color Ink = new("#2d2b26");
    private static readonly Color Border = new(0.22f, 0.2f, 0.16f, 0.6f);
    // Nation colours are toned down toward the paper so the chart reads like the original's.
    private static readonly Color Paper = new("#cfc6a8");
    private static readonly Lazy<Vector2[][]> Coastline = new(ReadLand);
    private readonly List<Vector2[]> _visibleLand = new();
    private readonly List<(Vector2[] Shape, Color Color)> _visibleTerritory = new();
    private IReadOnlyList<Territory> _territories = Array.Empty<Territory>();
    private CampaignMap? _map;
    private FleetTheatre? _theatre;
    private string? _playerId;
    private IReadOnlySet<string>? _nationsWithShips;
    private string? _selected;
    private SeaRoute? _route;
    private bool _world;
    private bool _landDirty = true;
    private Rect2 _geography;
    private Rect2 _chart;

    public event Action<string>? PlaceSelected;

    /// <summary>A province's position and the colour of the nation that holds it.</summary>
    public readonly record struct Territory(float Longitude, float Latitude, Color Color);

    /// <summary>Shades the land by the nearest province's holder. Redraws only when something changed.</summary>
    public void SetTerritories(IReadOnlyList<Territory> territories)
    {
        if (territories.SequenceEqual(_territories)) return;
        _territories = territories;
        _landDirty = true;
        QueueRedraw();
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        Resized += () => { _landDirty = true; QueueRedraw(); };
    }

    public void SetState(FleetTheatre? theatre, string? playerId, string? selected, SeaRoute? route, bool world,
        IReadOnlySet<string>? nationsWithShips = null)
    {
        if (!ReferenceEquals(_map, theatre?.Map) || _world != world || (!world && _selected != selected))
            _landDirty = true;
        _theatre = theatre;
        _map = theatre?.Map;
        _playerId = playerId;
        _nationsWithShips = nationsWithShips;
        _selected = selected;
        _route = route;
        _world = world;
        QueueRedraw();
    }

    public override void _GuiInput(InputEvent input)
    {
        if (_map is null || input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click ||
            !_chart.HasPoint(click.Position))
            return;
        const float hitRadius = 24;
        var place = _map.Places.Where(p => _chart.HasPoint(Project(p)))
            .MinBy(p => Project(p).DistanceSquaredTo(click.Position));
        if (place is not null && Project(place).DistanceSquaredTo(click.Position) <= hitRadius * hitRadius)
        {
            PlaceSelected?.Invoke(place.Id);
            AcceptEvent();
        }
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), Water);
        if (_landDirty) PrepareChart();
        if (_chart.Size.X <= 0 || _chart.Size.Y <= 0) return;
        DrawGrid();
        foreach (var land in _visibleLand) DrawColoredPolygon(land, Land);
        foreach (var (shape, color) in _visibleTerritory)
        {
            DrawColoredPolygon(shape, color.Lerp(Paper, 0.45f));
            DrawPolyline(shape.Append(shape[0]).ToArray(), Border, 0.8f, true);
        }
        foreach (var land in _visibleLand) DrawPolyline(land.Append(land[0]).ToArray(), Coast, 1f, true);
        if (_map is { } map)
        {
            foreach (var link in map.Passages)
                DrawPassage(map, link, RouteColor, 1.3f);
            if (_route is not null)
                foreach (var leg in _route.Legs)
                    DrawPassage(map, leg, SelectedRoute, 3f);
            foreach (var place in map.Places) DrawPlace(place);
            DrawFleets(map);
        }
        DrawRect(_chart, Grid, false, 1f);
    }

    private void PrepareChart()
    {
        _landDirty = false;
        _visibleLand.Clear();
        _geography = _world || _map is null ? new Rect2(-180, -73, 360, 157) : RegionalBounds(_map, _selected);
        var available = Size - new Vector2(24, 24);
        if (available.X < 1 || available.Y < 1)
        {
            _chart = new Rect2();
            return;
        }
        float scaleLongitude = MathF.Cos(Mathf.DegToRad(_geography.GetCenter().Y));
        var proportion = new Vector2(_geography.Size.X * scaleLongitude, _geography.Size.Y);
        var size = proportion * MathF.Min(available.X / proportion.X, available.Y / proportion.Y);
        _chart = new Rect2((Size - size) * 0.5f, size);
        Vector2[] clip = { _chart.Position, new(_chart.End.X, _chart.Position.Y), _chart.End, new(_chart.Position.X, _chart.End.Y) };
        foreach (var polygon in Coastline.Value)
        {
            var bounds = Bounds(polygon);
            for (int copy = -1; copy <= 1; copy++)
            {
                var shift = new Vector2(copy * 360, 0);
                if (!new Rect2(bounds.Position + shift, bounds.Size).Intersects(_geography)) continue;
                var projected = polygon.Select(p => Project(p + shift)).ToArray();
                foreach (var clipped in Geometry2D.IntersectPolygons(projected, clip))
                    if (clipped.Length >= 3) _visibleLand.Add(clipped);
            }
        }
        PrepareTerritory();
    }

    /// <summary>Splits the visible land into each province's nearest-point cell, tinted by its holder.</summary>
    private void PrepareTerritory()
    {
        _visibleTerritory.Clear();
        if (_territories.Count == 0 || _visibleLand.Count == 0) return;
        // Every province takes part, with copies a world to either side, so the nearest holder always wins,
        // even across the edge of the view or the antimeridian.
        var points = new List<System.Numerics.Vector2>();
        var colors = new List<Color>();
        foreach (var territory in _territories)
        {
            float longitude = LongitudeNear(territory.Longitude, _geography.GetCenter().X);
            for (int copy = -1; copy <= 1; copy++)
            {
                var projected = Project(new Vector2(longitude + copy * 360f, territory.Latitude));
                points.Add(new System.Numerics.Vector2(projected.X, projected.Y));
                colors.Add(territory.Color);
            }
        }
        var cells = CampaignTerritory.VoronoiCells(points, new System.Numerics.Vector2(_chart.Position.X, _chart.Position.Y),
            new System.Numerics.Vector2(_chart.End.X, _chart.End.Y));
        var landBounds = _visibleLand.Select(land => Bounds(land)).ToArray();
        for (int i = 0; i < cells.Count; i++)
        {
            if (cells[i].Length < 3) continue;
            var cell = cells[i].Select(v => new Vector2(v.X, v.Y)).ToArray();
            var cellBounds = Bounds(cell);
            var tint = Land.Lerp(colors[i], 0.6f);
            for (int k = 0; k < _visibleLand.Count; k++)
            {
                if (!landBounds[k].Intersects(cellBounds)) continue;
                foreach (var piece in Geometry2D.IntersectPolygons(_visibleLand[k], cell))
                    if (piece.Length >= 3) _visibleTerritory.Add((piece, tint));
            }
        }
    }

    private static Rect2 RegionalBounds(CampaignMap map, string? selected)
    {
        var region = Bounds(map.Places.Select(p => new Vector2((float)p.Longitude, (float)p.Latitude)));
        var center = region.GetCenter();
        var extent = new Vector2(Math.Clamp(region.Size.X + 7, 12, 42), Math.Clamp(region.Size.Y + 7, 9, 30));
        if ((region.Size.X >= extent.X || region.Size.Y >= extent.Y) &&
            selected is not null && map.FindPlace(selected) is { } focus)
            center = new Vector2((float)focus.Longitude, (float)focus.Latitude);
        return new Rect2(center.X - extent.X * 0.5f,
            Mathf.Clamp(center.Y - extent.Y * 0.5f, -90, 90 - extent.Y), extent.X, extent.Y);
    }

    private static Rect2 Bounds(IEnumerable<Vector2> coordinates)
    {
        using var enumerator = coordinates.GetEnumerator();
        enumerator.MoveNext();
        var bounds = new Rect2(enumerator.Current, Vector2.Zero);
        while (enumerator.MoveNext()) bounds = bounds.Expand(enumerator.Current);
        return bounds;
    }

    private Vector2 Project(CampaignPlace place) => Project(new Vector2(
        LongitudeNear((float)place.Longitude, _geography.GetCenter().X), (float)place.Latitude));

    private static float LongitudeNear(float longitude, float reference) =>
        reference + Mathf.Wrap(longitude - reference, -180f, 180f);

    private Vector2 Project(Vector2 point) => _chart.Position + _chart.Size * new Vector2(
        (point.X - _geography.Position.X) / _geography.Size.X, (_geography.End.Y - point.Y) / _geography.Size.Y);

    private Vector2[] ProjectPassage(CampaignMap map, SeaPassage passage)
    {
        var from = map.FindPlace(passage.FromId)!;
        var to = map.FindPlace(passage.ToId)!;
        float start = LongitudeNear((float)from.Longitude, _geography.GetCenter().X);
        var projectedStart = Project(new Vector2(start, (float)from.Latitude));
        if (passage.Bend is not { } bend)
            return new[] { projectedStart, Project(new Vector2(LongitudeNear((float)to.Longitude, start), (float)to.Latitude)) };
        float middle = LongitudeNear((float)bend.Longitude, start);
        return new[] { projectedStart, Project(new Vector2(middle, (float)bend.Latitude)),
            Project(new Vector2(LongitudeNear((float)to.Longitude, middle), (float)to.Latitude)) };
    }

    private float WorldWidth => _chart.Size.X * 360 / _geography.Size.X;

    private void DrawPassage(CampaignMap map, SeaPassage passage, Color color, float width)
    {
        var line = ProjectPassage(map, passage);
        var corners = new[] { _chart.Position, new Vector2(_chart.End.X, _chart.Position.Y),
            _chart.End, new Vector2(_chart.Position.X, _chart.End.Y) };
        for (int i = 1; i < line.Length; i++)
            for (int copy = -1; copy <= 1; copy++)
            {
                var shift = new Vector2(copy * WorldWidth, 0);
                DrawClippedSegment(line[i - 1] + shift, line[i] + shift, corners, color, width);
            }
    }

    private void DrawClippedSegment(Vector2 start, Vector2 end, Vector2[] corners, Color color, float width)
    {
        if (MathF.Max(start.X, end.X) < _chart.Position.X || MathF.Min(start.X, end.X) > _chart.End.X ||
            MathF.Max(start.Y, end.Y) < _chart.Position.Y || MathF.Min(start.Y, end.Y) > _chart.End.Y)
            return;
        var points = new List<Vector2>(2);
        if (_chart.HasPoint(start)) points.Add(start);
        if (_chart.HasPoint(end)) points.Add(end);
        for (int edge = 0; edge < corners.Length && points.Count < 2; edge++)
        {
            var hit = Geometry2D.SegmentIntersectsSegment(start, end, corners[edge], corners[(edge + 1) % corners.Length]);
            if (hit.VariantType != Variant.Type.Nil && !points.Contains(hit.AsVector2()))
                points.Add(hit.AsVector2());
        }
        if (points.Count == 2) DrawLine(points[0], points[1], color, width, true);
    }

    private void DrawGrid()
    {
        int interval = _world ? 30 : 2;
        for (float x = MathF.Ceiling(_geography.Position.X / interval) * interval; x < _geography.End.X; x += interval)
            DrawLine(Project(new Vector2(x, _geography.Position.Y)), Project(new Vector2(x, _geography.End.Y)), Grid);
        for (float y = MathF.Ceiling(_geography.Position.Y / interval) * interval; y < _geography.End.Y; y += interval)
            DrawLine(Project(new Vector2(_geography.Position.X, y)), Project(new Vector2(_geography.End.X, y)), Grid);
    }

    private void DrawPlace(CampaignPlace place)
    {
        var point = Project(place);
        if (!_chart.HasPoint(point)) return;
        var color = place.Kind == CampaignPlaceKind.Port ? Port : Ink;
        if (place.Id == _selected) DrawArc(point, 12, 0, Mathf.Tau, 28, SelectedRoute, 2, true);
        if (place.Kind == CampaignPlaceKind.Port)
            DrawRect(new Rect2(point - new Vector2(4, 4), new Vector2(8, 8)), color);
        else
            DrawCircle(point, 5, color);
        if (!_world || place.Id == _selected)
        {
            const int fontSize = 15;
            var font = GetThemeDefaultFont();
            bool nearPort = place.Kind == CampaignPlaceKind.SeaArea && _map!.Places.Any(other =>
                other.Kind == CampaignPlaceKind.Port && Project(other).DistanceSquaredTo(point) < 24 * 24);
            float width = font.GetStringSize(place.Name, fontSize: fontSize).X;
            float offset = nearPort ? -10 - width : 10;
            float minX = _chart.Position.X + 2;
            float x = Math.Clamp(point.X + offset, minX, MathF.Max(minX, _chart.End.X - width - 2));
            float minY = _chart.Position.Y + font.GetAscent(fontSize) + 2;
            float y = Math.Clamp(point.Y - 10, minY, MathF.Max(minY, _chart.End.Y - font.GetDescent(fontSize) - 2));
            DrawString(font, new Vector2(x, y), place.Name, fontSize: fontSize, modulate: color);
        }
    }

    private void DrawFleets(CampaignMap map)
    {
        if (_theatre is null) return;
        var offsets = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var station in _theatre.Stations)
        {
            if (_nationsWithShips is not null && !_nationsWithShips.Contains(station.NationId)) continue;
            var home = Project(map.FindPlace(station.LocationId!)!);
            if (station.Route?.NextLocationId is { } next)
            {
                var crossing = map.FindPassage(station.LocationId!, next)!;
                var line = ProjectPassage(map, crossing);
                float fraction = 1 - (float)station.Route.RemainingLegMonths / crossing.Months;
                if (line.Length == 2) home = line[0].Lerp(line[1], fraction);
                else
                {
                    float first = line[0].DistanceTo(line[1]);
                    float second = line[1].DistanceTo(line[2]);
                    float travelled = fraction * (first + second);
                    if (travelled < first) home = line[0].Lerp(line[1], travelled / first);
                    else home = second > 0 ? line[1].Lerp(line[2], (travelled - first) / second) : line[2];
                }
                float left = _chart.GetCenter().X - WorldWidth * 0.5f;
                home.X = Mathf.Wrap(home.X, left, left + WorldWidth);
            }
            int index = offsets.GetValueOrDefault(station.LocationId!);
            offsets[station.LocationId!] = index + 1;
            if (!_chart.HasPoint(home)) continue;
            var token = home + new Vector2(1 + index * 15, 13);
            var inset = _chart.Grow(-MathF.Min(7, MathF.Min(_chart.Size.X, _chart.Size.Y) * 0.5f));
            token = token.Clamp(inset.Position, inset.End);
            DrawCircle(token, 7, Water);
            DrawCircle(token, 5, station.NationId == _playerId ? SelectedRoute : Rival);
        }
    }

    private static Vector2[][] ReadLand()
    {
        using var stream = typeof(CampaignChart).Assembly.GetManifestResourceStream("OpenUad.NaturalEarth.Land")!;
        using var document = JsonDocument.Parse(stream);
        var land = new List<Vector2[]>();
        foreach (var feature in document.RootElement.GetProperty("features").EnumerateArray())
        {
            var geometry = feature.GetProperty("geometry");
            var coordinates = geometry.GetProperty("coordinates");
            if (geometry.GetProperty("type").GetString() == "Polygon") land.Add(OuterRing(coordinates));
            else
                foreach (var polygon in coordinates.EnumerateArray()) land.Add(OuterRing(polygon));
        }
        return land.ToArray();
    }

    private static Vector2[] OuterRing(JsonElement polygon) =>
        polygon[0].EnumerateArray().Select(p => new Vector2(p[0].GetSingle(), p[1].GetSingle())).ToArray();
}
