using System.Collections.Generic;
using System.Linq;
using Chickensoft.GoDotTest;
using Godot;
using OpenUad.Client.Godot;

namespace OpenUad.Client.Tests;

public class BattleResultPanelTests : TestClass
{
    public BattleResultPanelTests(Node testScene) : base(testScene) { }

    private static BattleReport Sample(string title = "Victory", bool victory = true) => new(
        title, "Fleet battle · 0:30:00", victory, "Convoy cargo: 1,000 of 2,000 t saved (1,000 t lost).",
        new[]
        {
            new BattleReportShip("HMS Test", true, false, null, 12, 40, 1, 3456f, 0.25f),
            new BattleReportShip("SMS Sunk", true, true, "flooding", 4, 30, null, 900f, 1f),
            new BattleReportShip("SMS Foe", false, false, null, 3, 20, null, 900f, 0.6f),
        });

    [Test]
    public void ShowBuildsVerdictFleetTablesAndCargo()
    {
        var panel = new BattleResultPanel();
        panel.Show(Sample(), "Return to fleet");
        Check.That(panel.Visible, "panel becomes visible after Show");
        var texts = Labels(panel).Select(l => l.Text).ToList();
        Check.That(texts.Contains("Victory"), "verdict title is shown");
        Check.That(texts.Contains("Fleet battle · 0:30:00"), "subtitle is shown");
        Check.That(texts.Contains("Convoy cargo: 1,000 of 2,000 t saved (1,000 t lost)."), "convoy cargo line is shown");
        Check.That(texts.Contains("Your ships") && texts.Contains("Enemy ships"), "both fleet tables have headings");
        Check.That(texts.Contains("HMS Test") && texts.Contains("SMS Foe"), "ship names are listed");
        Check.That(texts.Contains("Sunk · flooding"), "sunk fate carries its reason");
        Check.That(texts.Contains("Afloat · 25% damaged"), "afloat fate shows damage share");
        Check.That(texts.Contains("12 (+1 torp)"), "torpedo hits are shown beside gun hits");
        Check.That(texts.Contains("30.0%"), "accuracy is computed from hits and shots");
        panel.Free();
    }

    [Test]
    public void TitleTakesTheOutcomeColour()
    {
        var panel = new BattleResultPanel();
        panel.Show(Sample("Victory", true));
        var title = Labels(panel).First(l => l.Text == "Victory");
        Check.That(title.GetThemeColor("font_color") == UiTheme.Good, "victory is tinted good");
        panel.Show(Sample("Defeat", false));
        title = Labels(panel).First(l => l.Text == "Defeat");
        Check.That(title.GetThemeColor("font_color") == UiTheme.Danger, "defeat is tinted danger");
        panel.Free();
    }

    [Test]
    public void LargeReportScrollsTablesAndKeepsDismissOutsideTheScroll()
    {
        var ships = Enumerable.Range(0, 44).Select(i => new BattleReportShip(
            $"Ship {i}", i < 22, i % 5 == 0, i % 5 == 0 ? "flooding" : null, i, 40, null, 1000f + i, 0.2f)).ToList();
        var report = new BattleReport("Victory", "Fleet battle · 3:00:00", true, null, ships);
        var panel = new BattleResultPanel();
        panel.Show(report, "Dismiss");
        var scroll = Descendants(panel).OfType<ScrollContainer>().Single();
        var dismiss = Buttons(panel).Single(b => b.Text == "Dismiss");
        Check.That(!IsDescendantOf(dismiss, scroll), "dismiss button is pinned outside the scrolling tables");
        Check.That(scroll.CustomMinimumSize.Y <= 400, "scroll area is bounded so the card stays on screen");
        Check.That(Descendants(scroll).OfType<SimpleTable>().Count() == 2, "both fleet tables live in the scroll area");
        panel.Free();
    }

    [Test]
    public void DismissButtonRaisesDismissed()
    {
        var panel = new BattleResultPanel();
        bool dismissed = false;
        panel.Dismissed += () => dismissed = true;
        panel.Show(Sample(), "Return to fleet");
        var button = Buttons(panel).FirstOrDefault(b => b.Text == "Return to fleet");
        Check.That(button is not null, "dismiss button uses the requested label");
        button!.EmitSignal(BaseButton.SignalName.Pressed);
        Check.That(dismissed, "pressing the dismiss button raises Dismissed");
        panel.Free();
    }

    [Test]
    public void UiSfxIsSilentOutsideTheTree()
    {
        var node = new Node();
        UiSfx.Click(node);
        UiSfx.Result(node, true);
        UiSfx.Result(node, false);
        Check.That(node.GetChildCount() == 0, "no audio player is added when the node is not in the tree");
        node.Free();
    }

    [Test]
    public void ScreenFadeDisabledLeavesControlUntouched()
    {
        var label = Ui.Label("x");
        bool was = ScreenFade.Enabled;
        ScreenFade.Enabled = false;
        try { ScreenFade.FadeIn(label); }
        finally { ScreenFade.Enabled = was; }
        Check.That(label.Modulate.A == 1f, "disabled fade leaves the control's modulate untouched");
        label.Free();
    }

    private static bool IsDescendantOf(Node node, Node ancestor)
    {
        for (Node? n = node.GetParent(); n is not null; n = n.GetParent())
            if (n == ancestor) return true;
        return false;
    }

    private static IEnumerable<Node> Descendants(Node node)
    {
        foreach (Node child in node.GetChildren())
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    private static IEnumerable<Label> Labels(Node root) => Descendants(root).OfType<Label>();
    private static IEnumerable<Button> Buttons(Node root) => Descendants(root).OfType<Button>();
}
