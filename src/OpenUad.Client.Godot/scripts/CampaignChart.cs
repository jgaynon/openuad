using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Assets;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

/// <summary>Geographic chart. Projection and viewport never affect route timing.</summary>
public partial class CampaignChart : Control
{
    // Vanilla's world_map_16k terrain is the map surface; tint territories and markers over it.
    private static readonly Color Water = new("#c3cfcb");
    private static readonly Color Grid = new("#b3c0bc");
    private static readonly Color RouteColor = new("#7d8c90");
    private static readonly Color SelectedRoute = new("#1f8f80");
    private static readonly Color Port = new("#9a6a1f");
    private static readonly Color Rival = new("#b4493a");
    private static readonly Color Ink = new("#2d2b26");
    private static readonly Color Border = new(0.22f, 0.2f, 0.16f, 0.6f);
    // Nation colours are toned down toward the paper so the chart reads like the original's.
    private static readonly Color Paper = new("#cfc6a8");
    private static readonly float WorldSeamLongitude = (float)WorldMapProjection.SeamLongitude;
    private static readonly float WorldTopLatitude = (float)WorldMapProjection.TopLatitude;
    private static readonly float WorldBottomLatitude = (float)WorldMapProjection.BottomLatitude;
    private static readonly float WorldMercatorTop = MercatorY(WorldTopLatitude);
    private static readonly float WorldMercatorBottom = MercatorY(WorldBottomLatitude);
    private const float TerritoryTintAlpha = 0.42f;
    private IReadOnlyList<CampaignProvinceRegion> _provinces = Array.Empty<CampaignProvinceRegion>();
    private readonly List<(Vector2[] Shape, Color Color)> _visibleTerritory = new();
    private readonly Dictionary<string, Color> _ownerColors = new(StringComparer.Ordinal);
    private readonly List<Rect2> _placeLabelRects = new();
    private IReadOnlyList<Rect2> _overlayObstacles = Array.Empty<Rect2>();

    /// <summary>Returns map-local rectangles covered by floating HUD cards; labels under them are skipped.</summary>
    public Func<IReadOnlyList<Rect2>>? OverlayObstacles { get; set; }

    /// <summary>Number of place/province labels skipped during the last draw because a HUD card covered them.</summary>
    public int HiddenLabelsUnderOverlays { get; private set; }

    private VanillaWorldMap? _worldMap;
    private bool _worldMapResolved;
    private Func<VanillaWorldMap?>? _worldMapLoader;
    private IReadOnlyList<Territory> _territories = Array.Empty<Territory>();
    private CampaignMap? _map;
    private FleetTheatre? _theatre;
    private string? _playerId;
    private IReadOnlySet<string>? _nationsWithShips;
    private string? _selected;
    private SeaRoute? _route;
    private const float MinViewWidthDegrees = 2f, MaxViewWidthDegrees = 360f;
    private float _viewCenterLon;
    private float _viewCenterMerc;
    private float _viewWidthDegrees = 360f;
    private bool _viewInitialized;
    private bool _viewPending;
    private Rect2 _pendingDefaultBounds;
    private bool _startWorldView;
    private bool _dragging;
    private Vector2 _dragLast;
    private Vector2 _dragMoved;
    private bool _panButtonDown;
    private bool _landDirty = true;
    private Rect2 _geography;
    private Rect2 _chart;
    private IReadOnlyList<ImportedPlace> _importedPlaces = Array.Empty<ImportedPlace>();
    private IReadOnlyList<ImportedTaskForce> _importedTaskForces = Array.Empty<ImportedTaskForce>();
    private IReadOnlyList<ImportedTaskForce> _taskForceMarkers = Array.Empty<ImportedTaskForce>();
    private IReadOnlyList<MinefieldState> _minefields = Array.Empty<MinefieldState>();
    private IReadOnlyList<string> _flagDirectories = Array.Empty<string>();
    private IReadOnlyDictionary<string, string> _flagGovernments = new Dictionary<string, string>();
    private readonly Dictionary<string, Texture2D?> _flagTextures = new(StringComparer.OrdinalIgnoreCase);
    private string? _selectedTaskForce;
    private string? _selectedProvince;

    public event Action<string>? PlaceSelected;
    public event Action<string>? TaskForceSelected;
    public event Action<string>? ProvinceSelected;
    /// <summary>Raised after layout when the visible geographic rectangle (longitude/latitude) changes.</summary>
    public event Action<Rect2>? ViewChanged;

    /// <summary>Starts the first map view zoomed out to the whole world (used by --world-map screenshots).</summary>
    public bool StartWorldView
    {
        get => _startWorldView;
        set => _startWorldView = value;
    }

    /// <summary>Supplies read-only vanilla flag folders for port/task-force flags; missing files keep code-drawn colours.</summary>
    public void SetFlagDirectories(IReadOnlyList<string>? directories)
    {
        _flagDirectories = directories is null ? Array.Empty<string>() : directories.ToArray();
        _flagTextures.Clear();
        QueueRedraw();
    }

    /// <summary>Supplies per-nation government flag tags (Monarchy/Fascists/Communists/Democracy) for texture lookup.</summary>
    public void SetFlagGovernments(IReadOnlyDictionary<string, string>? governments)
    {
        var next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (governments is not null)
            foreach (var (id, tag) in governments) next[id] = tag;
        bool changed = next.Count != _flagGovernments.Count ||
            next.Any(pair => !_flagGovernments.TryGetValue(pair.Key, out var existing) ||
                !string.Equals(existing, pair.Value, StringComparison.OrdinalIgnoreCase));
        if (!changed) return;
        _flagGovernments = next;
        QueueRedraw();
    }

    /// <summary>Resolves and caches a nation's runtime flag texture; null leaves the code-drawn flag fallback.</summary>
    public Texture2D? ResolveOwnerFlagTexture(string? ownerId)
    {
        if (string.IsNullOrWhiteSpace(ownerId) || _flagDirectories.Count == 0) return null;
        string key = ownerId.Trim();
        _flagGovernments.TryGetValue(key, out string? government);
        string cacheKey = key + "|" + (government ?? "");
        if (_flagTextures.TryGetValue(cacheKey, out var cached)) return cached;
        var texture = MissionFlags.TryLoadTexture(key, _flagDirectories, government);
        _flagTextures[cacheKey] = texture;
        return texture;
    }

    /// <summary>Supplies the vanilla world map the first time the chart draws (null or unavailable falls back to a plain chart).</summary>
    public Func<VanillaWorldMap?>? WorldMapLoader
    {
        get => _worldMapLoader;
        set
        {
            _worldMapLoader = value;
            _worldMapResolved = false;
            _worldMap = null;
            _provinces = Array.Empty<CampaignProvinceRegion>();
            _landDirty = true;
            QueueRedraw();
        }
    }

    /// <summary>A province's id, display name, position and the colour of the nation that holds it.</summary>
    public readonly record struct Territory(string Id, string Name, float Longitude, float Latitude, Color Color);

    /// <summary>A port or sea area from an imported vanilla campaign save.</summary>
    public readonly record struct ImportedPlace(string Id, string Name, CampaignPlaceKind Kind, double Longitude, double Latitude, string? OwnerId = null);

    /// <summary>A task force marker from an imported vanilla campaign save; origin/destination are chart positions of
    /// its route places so a moving force can be drawn partway along its route.</summary>
    public readonly record struct ImportedTaskForce(string Id, string NationId, string Name, double Longitude, double Latitude,
        bool IsPlayer, int ShipCount,
        double? OriginLongitude = null, double? OriginLatitude = null,
        double? DestinationLongitude = null, double? DestinationLatitude = null);

    /// <summary>Nation colours from the game's players table, used for port flags and task-force markers.</summary>
    public void SetOwnerColors(IReadOnlyDictionary<string, Color>? colors)
    {
        _ownerColors.Clear();
        if (colors is not null)
            foreach (var (id, color) in colors) _ownerColors[id] = color;
        QueueRedraw();
    }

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
        TextureFilter = TextureFilterEnum.LinearWithMipmapsAnisotropic;
        TextureRepeat = TextureRepeatEnum.Disabled;
        Resized += () => { _landDirty = true; QueueRedraw(); };
    }

    public void SetState(FleetTheatre? theatre, string? playerId, string? selected, SeaRoute? route,
        IReadOnlySet<string>? nationsWithShips = null, IReadOnlyList<ImportedTaskForce>? taskForceMarkers = null)
    {
        bool wasImported = _importedPlaces.Count > 0;
        _taskForceMarkers = taskForceMarkers ?? Array.Empty<ImportedTaskForce>();
        bool mapChanged = !ReferenceEquals(_map, theatre?.Map);
        bool selectedChanged = _selected != selected;
        _importedPlaces = Array.Empty<ImportedPlace>();
        _importedTaskForces = Array.Empty<ImportedTaskForce>();
        _selectedTaskForce = null;
        _theatre = theatre;
        _map = theatre?.Map;
        _playerId = playerId;
        _nationsWithShips = nationsWithShips;
        _selected = selected;
        _route = route;
        if (mapChanged || wasImported || !_viewInitialized) ResetViewToDefault();
        else if (!_viewPending && selectedChanged && selected is not null && _map?.FindPlace(selected) is { } focus)
            EnsureVisible(focus.Longitude, focus.Latitude);
        if (mapChanged || wasImported) _landDirty = true;
        QueueRedraw();
    }

    public void SetImportedState(IReadOnlyList<ImportedPlace> places, IReadOnlyList<ImportedTaskForce> taskForces,
        string? selectedPlace, string? selectedTaskForce)
    {
        bool samePlaces = _importedPlaces.Count == places.Count;
        for (int i = 0; samePlaces && i < places.Count; i++)
            samePlaces = _importedPlaces[i].Id == places[i].Id;
        bool sourceChanged = _map is not null || !_viewInitialized || !samePlaces;
        bool selectedChanged = _selected != selectedPlace || _selectedTaskForce != selectedTaskForce;
        _map = null;
        _theatre = null;
        _route = null;
        _importedPlaces = places;
        _importedTaskForces = taskForces;
        _taskForceMarkers = Array.Empty<ImportedTaskForce>();
        _selected = selectedPlace;
        _selectedTaskForce = selectedTaskForce;
        if (sourceChanged) ResetViewToDefault();
        else if (!_viewPending && selectedChanged && selectedTaskForce is not null &&
                 taskForces.FirstOrDefault(tf => tf.Id == selectedTaskForce) is { Id: not null } focusTf)
            EnsureVisible(focusTf.Longitude, focusTf.Latitude);
        if (sourceChanged) _landDirty = true;
        QueueRedraw();
    }

    /// <summary>Active minefields drawn as owner-tinted circular or polygon areas on the chart.</summary>
    public void SetMinefields(IReadOnlyList<MinefieldState>? minefields)
    {
        _minefields = minefields ?? Array.Empty<MinefieldState>();
        QueueRedraw();
    }

    /// <summary>Highlights the given province on the chart (or clears the highlight with null).</summary>
    public void SetSelectedProvince(string? id)
    {
        if (_selectedProvince == id) return;
        _selectedProvince = id;
        QueueRedraw();
    }

    public override void _GuiInput(InputEvent input)
    {
        switch (input)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp } wheelUp:
                ZoomAt(wheelUp.Position, 0.8f);
                AcceptEvent();
                return;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown } wheelDown:
                ZoomAt(wheelDown.Position, 1.25f);
                AcceptEvent();
                return;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } left:
                if (left.Pressed)
                {
                    _dragging = true;
                    _dragLast = left.Position;
                    _dragMoved = Vector2.Zero;
                }
                else if (_dragging)
                {
                    _dragging = false;
                    if (_dragMoved.LengthSquared() <= 16f) HandleMapClick(left.Position);
                }
                AcceptEvent();
                return;
            case InputEventMouseButton { ButtonIndex: MouseButton.Right or MouseButton.Middle } button:
                _panButtonDown = button.Pressed;
                _dragLast = button.Position;
                AcceptEvent();
                return;
            case InputEventMouseMotion motion:
                if (_dragging && (motion.ButtonMask & MouseButtonMask.Left) != 0)
                {
                    var delta = motion.Position - _dragLast;
                    _dragLast = motion.Position;
                    _dragMoved += delta;
                    if (_dragMoved.LengthSquared() > 9f) PanPixels(delta);
                    AcceptEvent();
                }
                else if (_panButtonDown && (motion.ButtonMask & (MouseButtonMask.Right | MouseButtonMask.Middle)) != 0)
                {
                    var delta = motion.Position - _dragLast;
                    _dragLast = motion.Position;
                    PanPixels(delta);
                    AcceptEvent();
                }
                else if (_dragging || _panButtonDown)
                {
                    _dragging = false;
                    _panButtonDown = false;
                }
                return;
        }
    }

    private void HandleMapClick(Vector2 position)
    {
        if (!_chart.HasPoint(position)) return;
        const float hitRadius = 24;

        // Task forces (imported) take priority over places and provinces.
        if (_map is null && _importedTaskForces.Count > 0)
        {
            var hitTf = _importedTaskForces.Where(tf => _chart.HasPoint(ProjectCoord(tf.Longitude, tf.Latitude)))
                .Select(tf => (ImportedTaskForce?)tf)
                .MinBy(tf => ProjectCoord(tf!.Value.Longitude, tf.Value.Latitude).DistanceSquaredTo(position));
            if (hitTf is { } matchedTf && ProjectCoord(matchedTf.Longitude, matchedTf.Latitude).DistanceSquaredTo(position) <= 18 * 18)
            {
                TaskForceSelected?.Invoke(matchedTf.Id);
                return;
            }
        }

        // Ports and sea areas next.
        if (_map is null)
        {
            if (_importedPlaces.Count > 0)
            {
                var hitPlace = _importedPlaces.Where(p => _chart.HasPoint(ProjectCoord(p.Longitude, p.Latitude)))
                    .Select(p => (ImportedPlace?)p)
                    .MinBy(p => ProjectCoord(p!.Value.Longitude, p.Value.Latitude).DistanceSquaredTo(position));
                if (hitPlace is { } matchedPlace && ProjectCoord(matchedPlace.Longitude, matchedPlace.Latitude).DistanceSquaredTo(position) <= hitRadius * hitRadius)
                {
                    PlaceSelected?.Invoke(matchedPlace.Id);
                    return;
                }
            }
        }
        else
        {
            var place = _map.Places.Where(p => _chart.HasPoint(Project(p)))
                .MinBy(p => Project(p).DistanceSquaredTo(position));
            if (place is not null && Project(place).DistanceSquaredTo(position) <= hitRadius * hitRadius)
            {
                PlaceSelected?.Invoke(place.Id);
                return;
            }
        }

        // Land provinces as a fallback: the nearest province centroid within a generous radius.
        TrySelectProvince(position);
    }

    private void ZoomAt(Vector2 position, float factor)
    {
        if (!_viewInitialized || _viewPending || _chart.Size.X <= 0 || _chart.Size.Y <= 0) return;
        float aspect = _chart.Size.X / _chart.Size.Y;
        float nx = Mathf.Clamp((position.X - _chart.Position.X) / _chart.Size.X, 0f, 1f);
        float ny = Mathf.Clamp((position.Y - _chart.Position.Y) / _chart.Size.Y, 0f, 1f);
        float lonUnder = _geography.Position.X + nx * _geography.Size.X;
        float mercBottom = MercatorDegrees(_geography.Position.Y), mercTop = MercatorDegrees(_geography.End.Y);
        float mercUnder = mercBottom + (1f - ny) * (mercTop - mercBottom);
        float newWidth = Mathf.Clamp(_geography.Size.X * factor, MinViewWidthDegrees, MaxViewWidthDegrees);
        float worldSpan = MercatorDegrees(WorldTopLatitude) - MercatorDegrees(WorldBottomLatitude);
        float newSpan = newWidth / aspect;
        if (newSpan > worldSpan)
        {
            newSpan = worldSpan;
            newWidth = newSpan * aspect;
        }
        _viewWidthDegrees = newWidth;
        _viewCenterLon = Mathf.Wrap(lonUnder - (nx - 0.5f) * newWidth, -180f, 180f);
        _viewCenterMerc = mercUnder - (0.5f - ny) * newSpan;
        _landDirty = true;
        QueueRedraw();
    }

    private void PanPixels(Vector2 delta)
    {
        if (!_viewInitialized || _viewPending || _chart.Size.X <= 0 || _chart.Size.Y <= 0) return;
        float lonSpan = _geography.Size.X;
        float mercSpan = MercatorDegrees(_geography.End.Y) - MercatorDegrees(_geography.Position.Y);
        _viewCenterLon = Mathf.Wrap(_viewCenterLon - delta.X / _chart.Size.X * lonSpan, -180f, 180f);
        _viewCenterMerc += delta.Y / _chart.Size.Y * mercSpan;
        _landDirty = true;
        QueueRedraw();
    }

    private void EnsureVisible(double longitude, double latitude)
    {
        if (!_viewInitialized || _viewPending || _chart.Size.X <= 0 || _chart.Size.Y <= 0) return;
        var point = Project(new Vector2(LongitudeNear((float)longitude, _geography.GetCenter().X), (float)latitude));
        var inner = _chart.Grow(-MathF.Min(60f, MathF.Min(_chart.Size.X, _chart.Size.Y) * 0.25f));
        if (inner.HasPoint(point)) return;
        _viewCenterLon = Mathf.Wrap((float)longitude, -180f, 180f);
        _viewCenterMerc = MercatorDegrees((float)latitude);
        _landDirty = true;
        QueueRedraw();
    }

    private bool TrySelectProvince(Vector2 position)
    {
        if (_territories.Count == 0) return false;
        Territory? best = null;
        float bestDist = 30f * 30f;
        foreach (var t in _territories)
        {
            float lon = LongitudeNear(t.Longitude, _geography.GetCenter().X);
            var p = Project(new Vector2(lon, t.Latitude));
            if (!_chart.HasPoint(p)) continue;
            float d = p.DistanceSquaredTo(position);
            if (d < bestDist) { bestDist = d; best = t; }
        }
        if (best is not { } territory) return false;
        ProvinceSelected?.Invoke(territory.Id);
        return true;
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), Water);
        _placeLabelRects.Clear();
        HiddenLabelsUnderOverlays = 0;
        _overlayObstacles = OverlayObstacles?.Invoke() ?? Array.Empty<Rect2>();
        EnsureWorldMap();
        if (_landDirty) PrepareChart();
        if (_chart.Size.X <= 0 || _chart.Size.Y <= 0) return;
        if (_worldMap?.Texture is { } mapTexture)
            DrawWorldMap(mapTexture);
        else
            DrawGrid();
        foreach (var (shape, color) in _visibleTerritory)
        {
            if (shape.Length >= 3) DrawColoredPolygon(shape, color);
            DrawPolyline(shape.Append(shape[0]).ToArray(), Border, 0.8f, true);
        }
        DrawProvinceLabels();
        if (_selectedProvince is not null)
        {
            foreach (var t in _territories)
            {
                if (t.Id != _selectedProvince) continue;
                float lon = LongitudeNear(t.Longitude, _geography.GetCenter().X);
                var p = Project(new Vector2(lon, t.Latitude));
                if (_chart.HasPoint(p)) DrawArc(p, 12, 0, Mathf.Tau, 28, SelectedRoute, 2, true);
                break;
            }
        }
        if (_map is { } map)
        {
            foreach (var link in map.Passages)
                DrawPassage(map, link, RouteColor, 1.3f);
            if (_route is not null)
                foreach (var leg in _route.Legs)
                    DrawPassage(map, leg, SelectedRoute, 3f);
            DrawMinefields(map);
            foreach (var place in map.Places) DrawPlace(place);
            DrawFleets(map);
            DrawTaskForceMarkers();
        }
        else if (_importedPlaces.Count > 0 || _importedTaskForces.Count > 0)
        {
            DrawImportedMap();
        }
        DrawRect(_chart, Grid, false, 1f);
    }

    private void DrawMinefields(CampaignMap map)
    {
        if (_minefields.Count == 0) return;
        var font = GetThemeDefaultFont();
        float alpha = _geography.Size.X > 140f ? 0.55f : 1f;
        foreach (var field in _minefields)
        {
            if (!field.Active || field.Strength <= 0f) continue;
            var color = OwnerColor(field.OwnerId, Rival);
            if (field.Polygon.Count >= 3)
            {
                var points = field.Polygon.Select(p => ProjectCoord(p.Longitude, p.Latitude)).ToArray();
                if (!OverlapsChart(points)) continue;
                DrawColoredPolygon(points, new Color(color.R, color.G, color.B, 0.2f * alpha));
                DrawPolyline(points.Append(points[0]).ToArray(), new Color(color.R, color.G, color.B, 0.75f * alpha), 1.4f, true);
                var center = points.Aggregate(Vector2.Zero, (sum, p) => sum + p) / points.Length;
                DrawMinefieldMarker(font, center, field, color, alpha);
                continue;
            }
            if (map.FindPlace(field.LocationId) is not { } place) continue;
            var centerPoint = ProjectCoord(place.Longitude, place.Latitude);
            if (field.RadiusKm > 0f)
            {
                var points = MinefieldMapGeometry.Circle(place.Longitude, place.Latitude, field.RadiusKm)
                    .Select(p => ProjectCoord(p.Longitude, p.Latitude)).ToArray();
                if (!OverlapsChart(points) && !_chart.HasPoint(centerPoint)) continue;
                DrawColoredPolygon(points, new Color(color.R, color.G, color.B, 0.16f * alpha));
                DrawPolyline(points.Append(points[0]).ToArray(), new Color(color.R, color.G, color.B, 0.7f * alpha), 1.3f, true);
            }
            else if (!_chart.HasPoint(centerPoint)) continue;
            DrawMinefieldMarker(font, centerPoint, field, color, alpha);
        }
    }

    private bool OverlapsChart(Vector2[] points)
    {
        var bounds = new Rect2(points[0], Vector2.Zero);
        foreach (var point in points.Skip(1)) bounds = bounds.Expand(point);
        return bounds.Intersects(_chart);
    }

    private void DrawMinefieldMarker(Font? font, Vector2 center, MinefieldState field, Color color, float alpha)
    {
        if (!_chart.Grow(8f).HasPoint(center)) return;
        float pulse = 1f + MathF.Min(0.8f, field.Strength / 5000f);
        var marker = color.Lightened(0.25f);
        for (int i = 0; i < 4; i++)
        {
            float angle = i * MathF.PI * 0.5f + MathF.PI * 0.25f;
            var offset = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * (5f * pulse);
            DrawCircle(center + offset, 2.1f, new Color(0.06f, 0.08f, 0.08f, 0.65f * alpha));
            DrawCircle(center + offset, 1.3f, new Color(marker.R, marker.G, marker.B, 0.9f * alpha));
        }
        if (font is not null && alpha > 0.8f)
            DrawString(font, center + new Vector2(8f, 4f),
                Loc.Format("map.minefieldLabel", "{0} mines", $"{field.Strength:F0}"),
                HorizontalAlignment.Left, 120f, 10, new Color(marker.R, marker.G, marker.B, 0.95f));
    }

    private void DrawImportedMap()
    {
        var font = GetThemeDefaultFont();
        bool worldScale = _geography.Size.X > 140f;
        foreach (var place in _importedPlaces)
        {
            var point = ProjectCoord(place.Longitude, place.Latitude);
            if (!_chart.HasPoint(point)) continue;
            bool selected = place.Id == _selected;
            var color = place.Kind == CampaignPlaceKind.Port ? OwnerColor(place.OwnerId, Port) : Ink;
            if (selected) DrawArc(point, 12, 0, Mathf.Tau, 28, SelectedRoute, 2, true);
            if (place.Kind == CampaignPlaceKind.Port) DrawPortFlag(point, color, place.OwnerId);
            else DrawSeaMarker(point);
            if (selected || (!worldScale && place.Kind == CampaignPlaceKind.SeaArea) ||
                (!worldScale && place.Kind == CampaignPlaceKind.Port && _geography.Size.X <= 50f))
                DrawPlaceLabel(font, point, place.Name, place.Kind, color, selected || !worldScale);
        }
        // The selected task force's ordered route, from its origin place to its destination place.
        foreach (var tf in _importedTaskForces)
        {
            if (tf.Id != _selectedTaskForce || tf.DestinationLongitude is not { } destLon || tf.DestinationLatitude is not { } destLat) continue;
            var from = ProjectCoord(tf.OriginLongitude ?? tf.Longitude, tf.OriginLatitude ?? tf.Latitude);
            var to = ProjectCoord(destLon, destLat);
            var corners = new[] { _chart.Position, new Vector2(_chart.End.X, _chart.Position.Y), _chart.End, new Vector2(_chart.Position.X, _chart.End.Y) };
            DrawClippedSegment(from, to, corners, SelectedRoute, 2f);
        }
        var grouped = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var tf in _importedTaskForces)
        {
            var home = ProjectCoord(tf.Longitude, tf.Latitude);
            if (!_chart.HasPoint(home)) continue;
            string bucket = $"{(int)(tf.Longitude * 2)}:{(int)(tf.Latitude * 2)}";
            int index = grouped.GetValueOrDefault(bucket);
            grouped[bucket] = index + 1;
            var token = home + new Vector2(index % 3 * 10f, 8f + index / 3 * 10f);
            var inset = _chart.Grow(-MathF.Min(7, MathF.Min(_chart.Size.X, _chart.Size.Y) * 0.5f));
            token = token.Clamp(inset.Position, inset.End);
            bool selected = tf.Id == _selectedTaskForce;
            var ownerColor = OwnerColor(tf.NationId, tf.IsPlayer ? SelectedRoute : Rival);
            DrawShipToken(token, ownerColor, selected, 0.95f, tf.NationId);
            if (selected || (!worldScale && tf.ShipCount > 0))
            {
                const int fontSize = 12;
                string label = selected ? $"{tf.Name} ({tf.ShipCount})" : tf.ShipCount.ToString();
                DrawMapLabel(font, token + new Vector2(8, 4), label, fontSize, ownerColor, true);
            }
        }
    }

    private void EnsureWorldMap()
    {
        if (_worldMapResolved) return;
        _worldMapResolved = true;
        try
        {
            _worldMap = _worldMapLoader?.Invoke();
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[OpenUAD] Vanilla world map unavailable: {ex.Message}");
            _worldMap = null;
        }
        _provinces = _worldMap?.Provinces ?? Array.Empty<CampaignProvinceRegion>();
        if (_worldMap is not null)
            TextureFilter = _worldMap.HasMipmaps ? TextureFilterEnum.LinearWithMipmapsAnisotropic : TextureFilterEnum.Linear;
        _landDirty = true;
    }

    /// <summary>Draws the north-up vanilla world map cropped to the visible geography, wrapping at its seam.</summary>
    private void DrawWorldMap(Texture2D texture)
    {
        float top = MercatorY(_geography.End.Y), bottom = MercatorY(_geography.Position.Y);
        float worldSpan = WorldMercatorTop - WorldMercatorBottom;
        if (worldSpan <= 0 || top - bottom <= 0) return;
        float u0 = Frac((_geography.Position.X - WorldSeamLongitude) / 360f);
        float uSpan = _geography.Size.X / 360f;
        float v0 = Mathf.Clamp((WorldMercatorTop - top) / worldSpan, 0f, 1f);
        float vSpan = Mathf.Min((top - bottom) / worldSpan, 1f - v0);
        int textureWidth = texture.GetWidth(), textureHeight = texture.GetHeight();
        float sourceY = v0 * textureHeight, sourceHeight = vSpan * textureHeight;
        float totalWidth = uSpan * textureWidth;
        if (totalWidth <= 0.01f || sourceHeight <= 0.01f) return;
        // Tile horizontally when the fitted view is wider than one world (tall viewports), wrapping at the seam.
        float x = Frac(u0) * textureWidth;
        float remaining = totalWidth;
        float destX = _chart.Position.X;
        for (int guard = 0; remaining > 0.01f && guard < 128; guard++)
        {
            if (x >= textureWidth - 0.01f) x = 0f;
            float chunk = MathF.Min(remaining, textureWidth - x);
            float fraction = chunk / totalWidth;
            var destination = new Rect2(destX, _chart.Position.Y, _chart.Size.X * fraction, _chart.Size.Y);
            DrawTextureRectRegion(texture, destination, new Rect2(x, sourceY, chunk, sourceHeight), Colors.White);
            remaining -= chunk;
            destX += destination.Size.X;
            x += chunk;
        }
    }

    private static float Frac(float value) => value - MathF.Floor(value);

    private void ResetViewToDefault()
    {
        bool useWorld = _startWorldView;
        if (useWorld && (_map is not null || _importedPlaces.Count > 0)) _startWorldView = false;
        _pendingDefaultBounds = useWorld ? WorldBounds()
            : _map is not null ? RegionalBounds(_map, _selected)
            : ImportedRegionalBounds();
        _viewPending = true;
        _viewInitialized = true;
        _landDirty = true;
    }

    private void ApplyPendingView()
    {
        if (!_viewPending || _chart.Size.X <= 0 || _chart.Size.Y <= 0) return;
        _viewPending = false;
        var fitted = FitGeographyToViewport(_pendingDefaultBounds, _chart.Size.X / _chart.Size.Y);
        _viewCenterLon = Mathf.Wrap(fitted.Position.X + fitted.Size.X * 0.5f, -180f, 180f);
        _viewCenterMerc = (MercatorDegrees(fitted.End.Y) + MercatorDegrees(fitted.Position.Y)) * 0.5f;
        _viewWidthDegrees = fitted.Size.X;
    }

    private Rect2 BuildGeography()
    {
        float aspect = _chart.Size.X / MathF.Max(1f, _chart.Size.Y);
        float worldTop = MercatorDegrees(WorldTopLatitude), worldBottom = MercatorDegrees(WorldBottomLatitude);
        float worldSpan = worldTop - worldBottom;
        float width = Mathf.Clamp(_viewWidthDegrees, MinViewWidthDegrees, MaxViewWidthDegrees);
        float span = MathF.Min(width / aspect, worldSpan);
        width = span * aspect;
        float half = span * 0.5f;
        _viewCenterMerc = Mathf.Clamp(_viewCenterMerc, worldBottom + half, worldTop - half);
        _viewWidthDegrees = width;
        float top = LatitudeFromMercatorDeg(_viewCenterMerc + half);
        float bottom = LatitudeFromMercatorDeg(_viewCenterMerc - half);
        return new Rect2(_viewCenterLon - width * 0.5f, bottom, width, top - bottom);
    }

    private void PrepareChart()
    {
        _landDirty = false;
        if (Size.X < 1 || Size.Y < 1)
        {
            _chart = new Rect2();
            return;
        }
        _chart = new Rect2(Vector2.Zero, Size);
        if (!_viewInitialized) ResetViewToDefault();
        ApplyPendingView();
        _geography = BuildGeography();
        Vector2[] clip = { _chart.Position, new(_chart.End.X, _chart.Position.Y), _chart.End, new(_chart.Position.X, _chart.End.Y) };
        PrepareTerritory(clip);
        ViewChanged?.Invoke(_geography);
    }

    private static Rect2 WorldBounds() => new(WorldSeamLongitude, WorldBottomLatitude, 360f, WorldTopLatitude - WorldBottomLatitude);

    /// <summary>
    /// Expands the requested geography (never shrinks it) to the viewport aspect ratio so the map fills
    /// the whole chart like the original's camera does, keeping Mercator scale true in both axes.
    /// </summary>
    private static Rect2 FitGeographyToViewport(Rect2 bounds, float aspect)
    {
        float worldTop = MercatorDegrees(WorldTopLatitude), worldBottom = MercatorDegrees(WorldBottomLatitude);
        float mercTop = MercatorDegrees(bounds.End.Y), mercBottom = MercatorDegrees(bounds.Position.Y);
        float centerLon = bounds.Position.X + bounds.Size.X * 0.5f;
        if (bounds.Size.X >= 359.9f)
        {
            float worldWidth = 360f;
            float worldSpan = worldTop - worldBottom;
            float neededSpan = worldWidth / aspect;
            if (neededSpan <= worldSpan)
            {
                float center = (worldTop + worldBottom) * 0.5f;
                float top = LatitudeFromMercatorDeg(center + neededSpan * 0.5f);
                float bottom = LatitudeFromMercatorDeg(center - neededSpan * 0.5f);
                return new Rect2(WorldSeamLongitude, bottom, worldWidth, top - bottom);
            }
            // Taller than the world: keep all latitudes and repeat the world horizontally.
            float expanded = worldSpan * aspect;
            return new Rect2(centerLon - expanded * 0.5f, WorldBottomLatitude, expanded, WorldTopLatitude - WorldBottomLatitude);
        }
        float width0 = bounds.Size.X;
        float span0 = MathF.Max(0.001f, mercTop - mercBottom);
        float span, width;
        if (width0 / span0 < aspect)
        {
            span = span0;
            width = span * aspect;
        }
        else
        {
            width = width0;
            span = width / aspect;
        }
        float centerMerc = (mercTop + mercBottom) * 0.5f;
        float topMerc = centerMerc + span * 0.5f;
        float bottomMerc = centerMerc - span * 0.5f;
        if (topMerc > worldTop || bottomMerc < worldBottom)
        {
            float maxSpan = worldTop - worldBottom;
            if (span > maxSpan)
            {
                topMerc = worldTop;
                bottomMerc = worldBottom;
            }
            else
            {
                if (topMerc > worldTop) { bottomMerc -= topMerc - worldTop; topMerc = worldTop; }
                if (bottomMerc < worldBottom) { topMerc += worldBottom - bottomMerc; bottomMerc = worldBottom; }
            }
            width = (topMerc - bottomMerc) * aspect;
        }
        float topLat = LatitudeFromMercatorDeg(topMerc), bottomLat = LatitudeFromMercatorDeg(bottomMerc);
        return new Rect2(centerLon - width * 0.5f, bottomLat, width, topLat - bottomLat);
    }

    private static float MercatorDegrees(float latitude) => MercatorY(latitude) * Mathf.RadToDeg(1f);

    private static float LatitudeFromMercatorDeg(float mercatorDegrees) =>
        (float)WorldMapProjection.LatitudeFromMercatorY(mercatorDegrees * MathF.PI / 180f);

    /// <summary>Draws each vanilla province polygon (clipped to the view) tinted by its holder.</summary>
    private void PrepareTerritory(Vector2[] clip)
    {
        _visibleTerritory.Clear();
        if (_territories.Count == 0 || _provinces.Count == 0) return;
        var colors = new Dictionary<string, Color>(_territories.Count, StringComparer.Ordinal);
        foreach (var territory in _territories) colors[territory.Id] = territory.Color;
        var neutral = new Color("#c9c2a8");
        foreach (var region in _provinces)
        {
            var color = colors.GetValueOrDefault(region.ProvinceId, neutral);
            var tint = color.Lerp(Paper, 0.15f);
            tint.A = TerritoryTintAlpha;
            foreach (var polygon in region.Polygons)
            {
                if (polygon.Length < 3) continue;
                var bounds = Bounds(polygon.Select(p => new Vector2(p.X, p.Y)));
                for (int copy = -1; copy <= 1; copy++)
                {
                    var shift = new Vector2(copy * 360, 0);
                    if (!new Rect2(bounds.Position + shift, bounds.Size).Intersects(_geography)) continue;
                    var projected = polygon.Select(p => Project(new Vector2(p.X + copy * 360f, p.Y))).ToArray();
                    foreach (var piece in Geometry2D.IntersectPolygons(projected, clip))
                        if (piece.Length >= 3 && Geometry2D.TriangulatePolygon(piece).Length > 0)
                            _visibleTerritory.Add((piece, tint));
                }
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
            Mathf.Clamp(center.Y - extent.Y * 0.5f, WorldBottomLatitude, WorldTopLatitude - extent.Y), extent.X, extent.Y);
    }

    private static Rect2 Bounds(IEnumerable<Vector2> coordinates)
    {
        using var enumerator = coordinates.GetEnumerator();
        enumerator.MoveNext();
        var bounds = new Rect2(enumerator.Current, Vector2.Zero);
        while (enumerator.MoveNext()) bounds = bounds.Expand(enumerator.Current);
        return bounds;
    }

    private Rect2 ImportedRegionalBounds()
    {
        if (_selectedTaskForce is not null && _importedTaskForces.FirstOrDefault(tf => tf.Id == _selectedTaskForce) is { Id: not null } focusTf)
            return FocusBounds((float)focusTf.Longitude, (float)focusTf.Latitude, 44f, 28f);
        if (_selected is not null && _importedPlaces.FirstOrDefault(p => p.Id == _selected) is { Id: not null } focusPlace)
            return FocusBounds((float)focusPlace.Longitude, (float)focusPlace.Latitude, 44f, 28f);
        if (_importedTaskForces.FirstOrDefault(tf => tf.IsPlayer) is { Id: not null } playerTf)
            return FocusBounds((float)playerTf.Longitude, (float)playerTf.Latitude, 52f, 34f);
        return WorldBounds();
    }

    private static Rect2 FocusBounds(float lon, float lat, float width, float height) =>
        new(lon - width * 0.5f, Mathf.Clamp(lat - height * 0.5f, WorldBottomLatitude, WorldTopLatitude - height), width, height);

    private Vector2 ProjectCoord(double longitude, double latitude) => Project(new Vector2(
        LongitudeNear((float)longitude, _geography.GetCenter().X), (float)latitude));

    private Vector2 Project(CampaignPlace place) => ProjectCoord(place.Longitude, place.Latitude);

    private static float LongitudeNear(float longitude, float reference) =>
        reference + Mathf.Wrap(longitude - reference, -180f, 180f);

    private Vector2 Project(Vector2 point)
    {
        float mercatorTop = MercatorY(_geography.End.Y), mercatorBottom = MercatorY(_geography.Position.Y);
        float mercatorSpan = MathF.Max(1e-5f, mercatorTop - mercatorBottom);
        float x = (point.X - _geography.Position.X) / _geography.Size.X;
        float y = (mercatorTop - MercatorY(point.Y)) / mercatorSpan;
        return _chart.Position + new Vector2(x * _chart.Size.X, y * _chart.Size.Y);
    }

    private static float MercatorY(float latitude) => (float)WorldMapProjection.MercatorY(latitude);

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
        int interval = _geography.Size.X > 140f ? 30 : 2;
        for (float x = MathF.Ceiling(_geography.Position.X / interval) * interval; x < _geography.End.X; x += interval)
            DrawLine(Project(new Vector2(x, _geography.Position.Y)), Project(new Vector2(x, _geography.End.Y)), Grid);
        for (float y = MathF.Ceiling(_geography.Position.Y / interval) * interval; y < _geography.End.Y; y += interval)
            DrawLine(Project(new Vector2(_geography.Position.X, y)), Project(new Vector2(_geography.End.X, y)), Grid);
    }

    private void DrawPlace(CampaignPlace place)
    {
        var point = Project(place);
        if (!_chart.HasPoint(point)) return;
        string? ownerId = _theatre?.PortOwner(place);
        var color = place.Kind == CampaignPlaceKind.Port ? OwnerColor(ownerId, Port) : Ink;
        if (place.Id == _selected) DrawArc(point, 12, 0, Mathf.Tau, 28, SelectedRoute, 2, true);
        if (place.Kind == CampaignPlaceKind.Port) DrawPortFlag(point, color, ownerId);
        else DrawSeaMarker(point);
        if (_geography.Size.X <= 140f || place.Id == _selected)
        {
            var font = GetThemeDefaultFont();
            DrawPlaceLabel(font, point, place.Name, place.Kind, color, place.Id == _selected);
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
            var ownerColor = OwnerColor(station.NationId, station.NationId == _playerId ? SelectedRoute : Rival);
            DrawShipToken(token, ownerColor, station.NationId == _playerId, 0.95f, station.NationId);
        }
    }

    /// <summary>Draws non-station task forces as separate tokens over the campaign chart, with a route line to destination.</summary>
    private void DrawTaskForceMarkers()
    {
        if (_taskForceMarkers.Count == 0) return;
        var font = GetThemeDefaultFont();
        bool worldScale = _geography.Size.X > 140f;
        foreach (var tf in _taskForceMarkers)
        {
            var point = ProjectCoord(tf.Longitude, tf.Latitude);
            if (!_chart.HasPoint(point)) continue;
            if (tf.DestinationLongitude is { } destLon && tf.DestinationLatitude is { } destLat)
            {
                var to = ProjectCoord(destLon, destLat);
                if (tf.IsPlayer)
                {
                    var corners = new[] { _chart.Position, new Vector2(_chart.End.X, _chart.Position.Y), _chart.End, new Vector2(_chart.Position.X, _chart.End.Y) };
                    DrawClippedSegment(point, to, corners, SelectedRoute, 2f);
                }
            }
            var inset = _chart.Grow(-MathF.Min(7, MathF.Min(_chart.Size.X, _chart.Size.Y) * 0.5f));
            var token = point.Clamp(inset.Position, inset.End);
            var ownerColor = OwnerColor(tf.NationId, tf.IsPlayer ? SelectedRoute : Rival);
            DrawShipToken(token, ownerColor, tf.IsPlayer, 0.9f, tf.NationId);
            if (!worldScale && (tf.IsPlayer || tf.ShipCount > 0))
                DrawMapLabel(font, token + new Vector2(8, -4), $"{tf.Name} ({tf.ShipCount})", 11, ownerColor, true);
        }
    }

    private Color OwnerColor(string? id, Color fallback) =>
        id is { Length: > 0 } key && _ownerColors.TryGetValue(key, out var color) ? color : fallback;

    /// <summary>A small cream ship silhouette with a nation-coloured flag, like the original's task-force tokens.</summary>
    private void DrawShipToken(Vector2 center, Color owner, bool selected, float scale = 1f, string? ownerId = null)
    {
        if (selected) DrawArc(center, 12 * scale, 0, Mathf.Tau, 24, SelectedRoute, 2, true);
        Vector2 P(float x, float y) => center + new Vector2(x, y) * scale;
        var shadow = new[] { P(-8, 2.5f), P(-4, 5.5f), P(4.5f, 5.5f), P(8.5f, 2.5f), P(4.5f, 0), P(-4, 0) };
        DrawColoredPolygon(shadow, new Color(0.06f, 0.08f, 0.07f, 0.42f));
        var hull = new[] { P(-8, 1), P(-4, 4), P(4.5f, 4), P(8.5f, 1), P(4.5f, -1.5f), P(-4, -1.5f) };
        DrawColoredPolygon(hull, new Color("#f5f0e2"));
        DrawPolyline(hull.Append(hull[0]).ToArray(), new Color("#20231f"), 1.2f, true);
        DrawRect(new Rect2(P(-3f, -4.5f), new Vector2(6, 3.5f) * scale), new Color("#e0d8c2"));
        DrawRect(new Rect2(P(-3f, -4.5f), new Vector2(6, 3.5f) * scale), new Color("#20231f"), false, 0.9f);
        // Owner flag at the stern, outlined so dark navy colours stay readable on water.
        var flag = new Rect2(P(-8.5f, -4.8f), new Vector2(4.2f, 3.2f) * scale);
        if (ResolveOwnerFlagTexture(ownerId) is { } texture) DrawTextureRect(texture, flag, false);
        else DrawRect(flag, owner);
        DrawRect(flag, new Color("#f5f0e2"), false, 0.9f);
        DrawRect(flag, new Color("#20231f"), false, 1.2f);
    }

    private void DrawPortFlag(Vector2 point, Color owner, string? ownerId = null)
    {
        var pole = new Color("#22241f");
        var flag = new Rect2(point + new Vector2(-1.5f, -13f), new Vector2(11f, 6.5f));
        DrawLine(point + new Vector2(-2.5f, 2f), point + new Vector2(-2.5f, -12.5f), new Color(0.06f, 0.08f, 0.07f, 0.45f), 2.2f, true);
        DrawLine(point + new Vector2(-2.5f, 2f), point + new Vector2(-2.5f, -12.5f), pole, 1.4f, true);
        DrawRect(new Rect2(flag.Position + new Vector2(1.2f, 1.4f), flag.Size), new Color(0.05f, 0.07f, 0.06f, 0.42f));
        if (ResolveOwnerFlagTexture(ownerId) is { } texture) DrawTextureRect(texture, flag, false);
        else DrawRect(flag, owner);
        DrawRect(flag, new Color("#f5f0e2"), false, 0.9f);
        DrawRect(flag, pole, false, 1.2f);
        DrawCircle(point, 2.3f, new Color("#f5f0e2"));
        DrawCircle(point, 1.3f, pole);
    }

    private void DrawSeaMarker(Vector2 point)
    {
        DrawCircle(point + new Vector2(1, 1.2f), 4.5f, new Color(0.05f, 0.07f, 0.06f, 0.35f));
        DrawCircle(point, 4.2f, new Color("#f5f0e2"));
        DrawCircle(point, 3.1f, new Color("#31403b"));
    }

    private void DrawMapLabel(Font font, Vector2 at, string text, int fontSize, Color color, bool darkShadow)
    {
        var shadow = darkShadow
            ? new Color(0.06f, 0.08f, 0.07f, MathF.Min(1f, color.A) * 0.72f)
            : new Color(0.96f, 0.94f, 0.87f, MathF.Min(1f, color.A) * 0.55f);
        DrawString(font, at + new Vector2(1f, 1f), text, fontSize: fontSize, modulate: shadow);
        DrawString(font, at, text, fontSize: fontSize, modulate: color);
    }

    private void DrawPlaceLabel(Font font, Vector2 point, string name, CampaignPlaceKind kind, Color color, bool reserve)
    {
        int fontSize = kind == CampaignPlaceKind.SeaArea ? 15 : 12;
        float width = font.GetStringSize(name, fontSize: fontSize).X;
        float minX = _chart.Position.X + 2;
        float x, y;
        if (kind == CampaignPlaceKind.Port)
        {
            x = point.X + 12f;
            y = point.Y + 4f;
        }
        else
        {
            // Prefer the label just above-right of the sea dot; nudge aside if it collides with a port label.
            x = point.X + 9f;
            y = point.Y - 7f;
            var candidate = new Rect2(x, y - font.GetAscent(fontSize), width, font.GetHeight(fontSize));
            if (!_chart.Encloses(candidate) || _placeLabelRects.Any(other => other.Intersects(candidate.Grow(3f))))
            {
                x = point.X + 9f;
                y = point.Y + 20f;
            }
        }
        float minY = _chart.Position.Y + font.GetAscent(fontSize) + 2;
        x = Math.Clamp(x, minX, MathF.Max(minX, _chart.End.X - width - 2));
        y = Math.Clamp(y, minY, MathF.Max(minY, _chart.End.Y - font.GetDescent(fontSize) - 2));
        var rect = new Rect2(x, y - font.GetAscent(fontSize), width, font.GetHeight(fontSize));
        if (ObstructedByOverlay(rect)) return;
        if (!reserve && _placeLabelRects.Any(other => other.Intersects(rect.Grow(3f)))) return;
        _placeLabelRects.Add(rect.Grow(3f));
        var labelColor = kind == CampaignPlaceKind.SeaArea ? new Color("#2c3d37", 0.92f) : new Color(color.R, color.G, color.B, 0.98f).Darkened(0.18f);
        DrawMapLabel(font, new Vector2(x, y), name, fontSize, labelColor, false);
    }

    /// <summary>Faint province names on regional views, decluttered around ports and sea labels.</summary>
    private void DrawProvinceLabels()
    {
        if (_territories.Count == 0 || _geography.Size.X > 140f) return;
        const int fontSize = 11;
        var font = GetThemeDefaultFont();
        var occupied = new List<Rect2>();
        var placePoints = new List<Vector2>();
        if (_map is not null)
        {
            foreach (var place in _map.Places)
                if (_chart.HasPoint(Project(place))) placePoints.Add(Project(place));
        }
        else
        {
            foreach (var imported in _importedPlaces)
                if (_chart.HasPoint(ProjectCoord(imported.Longitude, imported.Latitude))) placePoints.Add(ProjectCoord(imported.Longitude, imported.Latitude));
        }
        var color = new Color("#f4ecd6", 0.68f);
        foreach (var territory in _territories)
        {
            float longitude = LongitudeNear(territory.Longitude, _geography.GetCenter().X);
            var point = Project(new Vector2(longitude, territory.Latitude));
            if (!_chart.HasPoint(point)) continue;
            if (placePoints.Any(p => p.DistanceSquaredTo(point) < 30f * 30f)) continue;
            string name = territory.Name;
            if (string.IsNullOrWhiteSpace(name)) continue;
            var size = font.GetStringSize(name, fontSize: fontSize);
            var at = new Vector2(point.X - size.X * 0.5f, point.Y - size.Y * 0.5f);
            var label = new Rect2(at, size);
            if (!_chart.Encloses(label)) continue;
            if (ObstructedByOverlay(label)) continue;
            var padded = label.Grow(4f);
            if (occupied.Any(other => other.Intersects(padded))) continue;
            occupied.Add(padded);
            DrawMapLabel(font, at + new Vector2(0, font.GetAscent(fontSize)), name, fontSize, color, true);
        }
    }

    private bool ObstructedByOverlay(Rect2 label)
    {
        if (_overlayObstacles.Count == 0) return false;
        foreach (var obstacle in _overlayObstacles)
            if (obstacle.Intersects(label)) { HiddenLabelsUnderOverlays++; return true; }
        return false;
    }

}
