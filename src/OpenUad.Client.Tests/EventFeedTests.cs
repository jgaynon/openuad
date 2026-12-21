using Chickensoft.GoDotTest;
using Godot;
using OpenUad.Client.Godot;

namespace OpenUad.Client.Tests;

public class EventFeedTests : TestClass
{
    public EventFeedTests(Node testScene) : base(testScene) { }

    [Test]
    public void SplitsPeriodAndInfersCategories()
    {
        var feed = new EventFeed();
        feed.AddLine("March 1900 - Battle vs Germany: Britain wins.");
        feed.Add("March 1900", "Research", "Research completed: Oil firing.", true);
        feed.AddLine("Research completed: something [marked]");
        Check.That(feed.Entries.Count == 3, "three feed entries");
        Check.That(feed.Entries[0].Period == "March 1900" && feed.Entries[0].Category == "Battle",
            $"battle parse: {feed.Entries[0]}");
        Check.That(feed.Entries[1].Important && feed.Entries[1].Category == "Research", "explicit entry kept");
        Check.That(feed.Entries[2].Period == "" && feed.Entries[2].Category == "Research", "unperiodised line classified");
        string bbcode = feed.ToBbcode();
        Check.That(bbcode.Contains("March 1900") && bbcode.Contains("BATTLE") && bbcode.Contains("[lb]marked]"),
            $"bbcode renders period/category and escapes brackets: {bbcode}");
    }
}
