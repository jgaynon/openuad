using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Chickensoft.GoDotTest;
using Godot;
using OpenUad.Client.Godot;

namespace OpenUad.Client.Tests;

public class FeedbackTests : TestClass
{
    private readonly Node _testScene;

    public FeedbackTests(Node testScene) : base(testScene) { _testScene = testScene; }

    [Test]
    public void StoreWritesTimestampedJsonAndAvoidsCollisions()
    {
        string dir = Path.Combine(Path.GetTempPath(), "openuad-feedback-" + Guid.NewGuid().ToString("N"));
        var now = new DateTime(2026, 12, 21, 10, 30, 15, DateTimeKind.Utc);
        try
        {
            string first = FeedbackStore.Save("First note", "tester@example.com", "Britain · turn 3", now, dir);
            string second = FeedbackStore.Save("Second note", null, null, now, dir);
            Check.That(File.Exists(first) && File.Exists(second), "both notes are written");
            Check.That(first != second && second.EndsWith("-2.json", StringComparison.Ordinal),
                "a same-second note gets a suffix instead of overwriting");
            using var doc = JsonDocument.Parse(File.ReadAllText(first));
            var root = doc.RootElement;
            Check.That(root.GetProperty("message").GetString() == "First note", "message is stored");
            Check.That(root.GetProperty("contact").GetString() == "tester@example.com", "contact is stored");
            Check.That(root.GetProperty("campaign").GetString() == "Britain · turn 3", "campaign context is stored");
            Check.That(root.GetProperty("client").GetString() == "OpenUAD", "client is tagged");
            using var secondDoc = JsonDocument.Parse(File.ReadAllText(second));
            Check.That(secondDoc.RootElement.GetProperty("contact").ValueKind == JsonValueKind.Null, "absent contact is null");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public void FeedbackDialogExposesItsFields()
    {
        var dialog = new FeedbackDialog("Britain · turn 3");
        Check.That(dialog.Title == "Send feedback" && dialog.OkButtonText == "Save feedback", "dialog labels are set");
        Check.That(dialog.Message == "" && dialog.Contact == "", "fields start empty");
        dialog.Free();
    }

    [Test]
    public async Task FeedbackDialogFitsItsRequestedSize()
    {
        var dialog = new FeedbackDialog("Britain · turn 3");
        _testScene.AddChild(dialog);
        dialog.PopupCentered(new Vector2I(560, 420));
        await _testScene.ToSignal(_testScene.GetTree(), SceneTree.SignalName.ProcessFrame);
        await _testScene.ToSignal(_testScene.GetTree(), SceneTree.SignalName.ProcessFrame);
        Check.That(dialog.Size.X <= 640 && dialog.Size.Y <= 600,
            $"dialog size {dialog.Size} stays close to the 560x420 request instead of growing off-screen");
        Check.That(dialog.Size.Y >= 300, $"dialog size {dialog.Size} keeps room for its content");
        dialog.QueueFree();
    }

    [Test]
    public void MenuOffersFeedback()
    {
        var menu = new MainMenu("test source");
        bool fired = false;
        menu.FeedbackPressed += () => fired = true;
        var button = Descendants(menu).OfType<Button>().FirstOrDefault(b => b.Text == "Send Feedback");
        Check.That(button is not null, "menu has a Send Feedback button");
        button!.EmitSignal(BaseButton.SignalName.Pressed);
        Check.That(fired, "pressing it raises FeedbackPressed");
        menu.Free();
    }

    [Test]
    public void EmptyLoadScreenExplainsItself()
    {
        string dir = Path.Combine(Path.GetTempPath(), "openuad-load-" + Guid.NewGuid().ToString("N"));
        var screen = new LoadGameScreen(dir);
        var texts = Descendants(screen).OfType<Label>().Select(l => l.Text).ToList();
        Check.That(texts.Any(t => t.Contains("No saved campaigns yet")), "an empty campaign folder gets a helpful message");
        screen.Free();
    }

    private static IEnumerable<Node> Descendants(Node node)
    {
        foreach (Node child in node.GetChildren())
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }
}
