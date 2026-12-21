using System.Threading.Tasks;
using Chickensoft.GoDotTest;
using Godot;
using Chickensoft.GodotTestDriver;
using OpenUad.Client.Godot;

namespace OpenUad.Client.Tests;

/// <summary>Proves the GodotTestDriver package loads and its <see cref="Fixture"/> works in this project.</summary>
public class DriverSmokeTests : TestClass
{
    private readonly Node _testScene;

    public DriverSmokeTests(Node testScene) : base(testScene) { _testScene = testScene; }

    [Test]
    public async Task FixtureAddsAndTracksANode()
    {
        var tree = _testScene.GetTree();
        // Tests run during the first frame's node setup, so wait for a frame before mutating the tree.
        await _testScene.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

        var fixture = new Fixture(tree);
        var menu = fixture.AutoFree(new MainMenu("test"));
        tree.Root.AddChild(menu);
        Check.That(menu.IsInsideTree(), "Fixture-managed node is added to the scene tree");
    }
}
