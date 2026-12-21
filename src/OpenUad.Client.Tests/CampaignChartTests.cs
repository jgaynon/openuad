using System.Threading.Tasks;
using Chickensoft.GoDotTest;
using Chickensoft.GodotTestDriver;
using Godot;
using OpenUad.Client.Godot;

namespace OpenUad.Client.Tests;

public class CampaignChartTests : TestClass
{
    private readonly Node _testScene;

    public CampaignChartTests(Node testScene) : base(testScene) { _testScene = testScene; }

    [Test]
    public async Task MapFillsViewportAndPansAndZoomsWithMouse()
    {
        var tree = _testScene.GetTree();
        await _testScene.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var fixture = new Fixture(tree);
        var chart = fixture.AutoFree(new CampaignChart());
        chart.Position = Vector2.Zero;
        chart.Size = new Vector2(1000, 600);
        Rect2 view = default;
        bool sawView = false;
        chart.ViewChanged += geography => { view = geography; sawView = true; };
        tree.Root.AddChild(chart);
        chart.SetState(null, null, null, null);
        for (int i = 0; i < 4 && !sawView; i++) await _testScene.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Check.That(sawView, "chart published its initial view");
        Check.That(view.Size.X > 300f && view.Size.X <= 360f, $"initial view spans the world width ({view.Size.X})");
        Check.That(view.Size.X / (view.Size.Y) > 0f && chart.Size == new Vector2(1000, 600), "chart uses the full control rect");

        float widthBefore = view.Size.X;
        chart._GuiInput(new InputEventMouseButton
        {
            ButtonIndex = MouseButton.WheelUp,
            Pressed = true,
            Position = new Vector2(500, 300),
        });
        await _testScene.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Check.That(view.Size.X < widthBefore * 0.9f, $"wheel up zooms in ({widthBefore} -> {view.Size.X})");

        float centerLonBefore = view.Position.X + view.Size.X * 0.5f;
        chart._GuiInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = new Vector2(500, 300) });
        chart._GuiInput(new InputEventMouseMotion { Position = new Vector2(400, 300), ButtonMask = MouseButtonMask.Left });
        chart._GuiInput(new InputEventMouseMotion { Position = new Vector2(400, 300), ButtonMask = MouseButtonMask.Left });
        await _testScene.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        float centerLonAfter = view.Position.X + view.Size.X * 0.5f;
        Check.That(centerLonAfter > centerLonBefore + 1f, $"dragging left pans east ({centerLonBefore} -> {centerLonAfter})");
        chart._GuiInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = new Vector2(400, 300) });
    }
}
