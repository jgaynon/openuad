using System.Collections.Generic;
using System.Linq;
using Chickensoft.GoDotTest;
using Godot;
using OpenUad.Client.Godot;

namespace OpenUad.Client.Tests;

public class MainMenuTests : TestClass
{
    public MainMenuTests(Node testScene) : base(testScene) { }

    [Test]
    public void MenuOffersNewContinueLoadGameAndQuit()
    {
        var menu = new MainMenu("test source");
        var texts = Buttons(menu).Select(b => b.Text).ToArray();
        Check.That(texts.Contains("New Campaign"), "menu has New Campaign");
        Check.That(texts.Contains("Continue"), "menu has Continue");
        Check.That(texts.Contains("Load Game"), "menu has Load Game");
        Check.That(texts.Contains("Quit"), "menu has Quit");
    }

    [Test]
    public void QuitButtonRaisesQuitPressed()
    {
        var menu = new MainMenu("test source");
        bool fired = false;
        menu.QuitPressed += () => fired = true;
        var quit = Buttons(menu).FirstOrDefault(b => b.Text == "Quit");
        Check.That(quit is not null, "menu has a Quit button");
        quit!.EmitSignal(BaseButton.SignalName.Pressed);
        Check.That(fired, "pressing Quit fires QuitPressed");
    }

    [Test]
    public void LoadGameButtonRaisesLoadGamePressed()
    {
        var menu = new MainMenu("test source");
        bool fired = false;
        menu.LoadGamePressed += () => fired = true;
        var load = Buttons(menu).FirstOrDefault(b => b.Text == "Load Game");
        Check.That(load is not null, "menu has a Load Game button");
        load!.EmitSignal(BaseButton.SignalName.Pressed);
        Check.That(fired, "pressing Load Game fires LoadGamePressed");
    }

    private static IEnumerable<Button> Buttons(Node root) => root
        .GetChildren()
        .SelectMany(Descendants)
        .OfType<Button>();

    private static IEnumerable<Node> Descendants(Node node)
    {
        foreach (Node child in node.GetChildren())
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }
}
