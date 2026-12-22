using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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

    [Test]
    public void RuntimeFlagTexturesResolveForMapPortsAndTokens()
    {
        string folder = Directory.CreateTempSubdirectory("openuad-chart-flags-").FullName;
        try
        {
            string flagsDir = Path.Combine(folder, "Flags");
            Directory.CreateDirectory(flagsDir);
            File.WriteAllText(Path.Combine(folder, "flags.csv"),
                "@name,civilFlag,navalFlag,civilGovFlags,navalGovFlags\n" +
                "netherlands,dutch.png,dutchNaval.png,\"Monarchy(dutch.png), Fascists(dutchFascist.png), Communists(dutchCommunist.png), Democracy(dutch.png)\"," +
                "\"Monarchy(dutchNaval.png), Fascists(dutchFascistNaval.png), Communists(dutchNaval.png), Democracy(dutchNaval.png)\"\n");
            var normal = Image.CreateEmpty(2, 1, false, Image.Format.Rgba8);
            normal.Fill(Colors.Red);
            normal.SavePng(Path.Combine(flagsDir, "dutchNaval.png"));
            var fascist = Image.CreateEmpty(3, 1, false, Image.Format.Rgba8);
            fascist.Fill(Colors.Blue);
            fascist.SavePng(Path.Combine(flagsDir, "dutchFascistNaval.png"));
            var chart = new CampaignChart();
            chart.SetFlagDirectories(MissionFlags.DefaultDirectories(folder));
            var defaultTexture = chart.ResolveOwnerFlagTexture("netherlands");
            chart.SetFlagGovernments(new Dictionary<string, string> { ["netherlands"] = "Fascists" });
            var fascistTexture = chart.ResolveOwnerFlagTexture("netherlands");
            var missing = chart.ResolveOwnerFlagTexture("unknown");
            Check.That(defaultTexture is not null && defaultTexture.GetWidth() == 2 &&
                fascistTexture is not null && fascistTexture.GetWidth() == 3 &&
                !ReferenceEquals(defaultTexture, fascistTexture) && missing is null,
                "campaign chart resolves and caches alias/government flag textures with safe fallback");
            chart.SetFlagDirectories(new[] { Path.Combine(folder, "missing") });
            Check.That(chart.ResolveOwnerFlagTexture("netherlands") is null,
                "changing flag folders clears cached chart textures and falls back");
            chart.Free();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public void LabelsUnderOverlayCardsAreCulled()
    {
        var chart = new CampaignChart();
        var obstaclesField = typeof(CampaignChart).GetField("_overlayObstacles", BindingFlags.Instance | BindingFlags.NonPublic)!;
        obstaclesField.SetValue(chart, (IReadOnlyList<Rect2>)new List<Rect2> { new Rect2(10, 10, 100, 40) });
        var obstructed = typeof(CampaignChart).GetMethod("ObstructedByOverlay", BindingFlags.Instance | BindingFlags.NonPublic)!;
        bool covered = (bool)obstructed.Invoke(chart, new object[] { new Rect2(20, 20, 80, 20) })!;
        Check.That(covered && chart.HiddenLabelsUnderOverlays == 1, "a label inside a HUD card is culled and counted");
        bool clear = (bool)obstructed.Invoke(chart, new object[] { new Rect2(300, 300, 80, 20) })!;
        Check.That(!clear && chart.HiddenLabelsUnderOverlays == 1, "a label outside the cards is not culled");
        chart.Free();
    }
}
