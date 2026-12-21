using System;
using Godot;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

/// <summary>Small world overview in the map corner (vanilla world map) with the current viewport outlined.</summary>
public partial class MapMinimap : Control
{
    private static readonly Color Back = new("#111715");
    private static readonly Color Frame = new("#b89c5c");
    private static readonly Color Viewport = new("#d9b877");
    private static readonly Color Dim = new(0.04f, 0.07f, 0.06f, 0.55f);
    private static readonly double WorldTop = WorldMapProjection.MercatorY(WorldMapProjection.TopLatitude);
    private static readonly double WorldBottom = WorldMapProjection.MercatorY(WorldMapProjection.BottomLatitude);
    private Func<VanillaWorldMap?>? _loader;
    private VanillaWorldMap? _map;
    private bool _tried;
    private Rect2 _view;
    private bool _hasView;

    public Func<VanillaWorldMap?>? WorldMapLoader
    {
        get => _loader;
        set
        {
            _loader = value;
            _tried = false;
            _map = null;
            QueueRedraw();
        }
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        CustomMinimumSize = new Vector2(204, 156);
    }

    public void SetView(Rect2 geography)
    {
        if (_hasView && _view.IsEqualApprox(geography)) return;
        _view = geography;
        _hasView = true;
        QueueRedraw();
    }

    public override void _Draw()
    {
        var bounds = new Rect2(Vector2.Zero, Size);
        DrawRect(bounds, Back);
        if (!_tried)
        {
            _tried = true;
            try
            {
                _map = _loader?.Invoke();
            }
            catch (Exception ex)
            {
                GD.PushWarning($"[OpenUAD] Map minimap unavailable: {ex.Message}");
            }
        }
        if (_map?.Texture is { } texture)
        {
            var picture = bounds.Grow(-2f);
            DrawTextureRect(texture, picture, false, new Color(0.94f, 0.97f, 0.95f));
            DrawRect(picture, Dim);
        }
        if (_hasView)
        {
            double top = WorldMapProjection.MercatorY(_view.End.Y), bottom = WorldMapProjection.MercatorY(_view.Position.Y);
            double u0 = WorldMapProjection.LongitudeFraction(_view.Position.X);
            double uSpan = Math.Clamp(_view.Size.X / 360.0, 0.0, 1.0);
            double v0 = Math.Clamp((WorldTop - top) / (WorldTop - WorldBottom), 0.0, 1.0);
            double vSpan = Math.Clamp((top - bottom) / (WorldTop - WorldBottom), 0.0, 1.0 - v0);
            if (uSpan >= 0.999 && vSpan >= 0.999)
            {
                DrawRect(bounds.Grow(-2f), Viewport, false, 2f);
            }
            else if (u0 + uSpan <= 1.0 + 1e-6)
            {
                DrawViewportRect(bounds, u0, v0, uSpan, vSpan);
            }
            else
            {
                double first = 1.0 - u0;
                DrawViewportRect(bounds, u0, v0, first, vSpan);
                DrawViewportRect(bounds, 0, v0, uSpan - first, vSpan);
            }
        }
        DrawRect(bounds, Frame, false, 1.5f);
    }

    private void DrawViewportRect(Rect2 bounds, double u, double v, double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        var rect = new Rect2(
            bounds.Position.X + (float)(u * bounds.Size.X),
            bounds.Position.Y + (float)(v * bounds.Size.Y),
            MathF.Max(2f, (float)(width * bounds.Size.X)),
            MathF.Max(2f, (float)(height * bounds.Size.Y)));
        var clipped = rect.Intersection(bounds.Grow(-1f));
        if (clipped.Size.X > 0 && clipped.Size.Y > 0) DrawRect(clipped, Viewport, false, 1.8f);
    }
}
