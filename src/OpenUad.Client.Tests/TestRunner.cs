using System.Reflection;
using Godot;
using Chickensoft.GoDotTest;

namespace OpenUad.Client.Tests;

/// <summary>Main scene: runs every GoDotTest suite in this assembly, then quits (--quit-on-finish).</summary>
public partial class TestRunner : Node
{
    public override void _Ready()
        => _ = GoTest.RunTests(Assembly.GetExecutingAssembly(), this);
}
