using Chickensoft.GoDotTest;
using Godot;
using OpenUad.Client.Godot;

namespace OpenUad.Client.Tests;

public class UiTests : TestClass
{
    public UiTests(Node testScene) : base(testScene) { }

    [Test]
    public void LabelBuildsWithText()
    {
        var label = Ui.Label("Hello");
        Check.That(label.Text == "Hello", "Label keeps its text");
    }

    [Test]
    public void PanelAddsTitleAndContentBox()
    {
        var (panel, content) = Ui.Panel("Section");
        Check.That(panel.GetChildCount() == 1, "panel has one content box");
        var box = panel.GetChild(0) as VBoxContainer;
        Check.That(box is not null, "content is a VBoxContainer");
        Check.That(box!.GetChildCount() == 2, "panel has a title heading and a separator");
        Check.That(box.GetChild(0) is Label heading && heading.Text == "Section", "panel title heading text");
        Check.That(box.GetChild(1) is HSeparator, "panel title is followed by a separator");
    }

    [Test]
    public void KeyValueRowHasTwoCells()
    {
        var row = Ui.KeyValueRow("Cash", "123");
        Check.That(row is HBoxContainer, "key-value row is an HBoxContainer");
        Check.That(row.GetChildCount() == 2, "key-value row has key and value cells");
    }

    [Test]
    public void SimpleTableLaysOutHeaderAndRows()
    {
        var table = new SimpleTable("A", "B", "C");
        Check.That(table.Columns == 3, "table has three columns");
        Check.That(table.GetChildCount() == 3, "header row fills three cells");
        Check.That(table.GetThemeConstant("h_separation") >= 12, "columns have readable separation");
        table.AddRow("1", "2", "3");
        Check.That(table.GetChildCount() == 6, "a row adds three more cells");
        table.AddRow("x", "y");
        Check.That(table.GetChildCount() == 9, "a short row is padded to the column count");
    }
}
