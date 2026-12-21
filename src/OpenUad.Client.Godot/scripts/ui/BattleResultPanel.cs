using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>One ship's line in a <see cref="BattleReport"/>.</summary>
public sealed record BattleReportShip(
    string Name, bool IsPlayer, bool Sunk, string? SinkReason,
    int? Hits = null, int? Shots = null, int? TorpedoHits = null, float? DamageDealt = null, float? DamageShare = null);

/// <summary>A decided battle, structured for display: verdict, context and each ship's fate and gunnery.</summary>
public sealed record BattleReport(
    string Title, string Subtitle, bool IsVictory, string? CargoLine, IReadOnlyList<BattleReportShip> Ships);

/// <summary>
/// A polished after-action card: a colour-coded verdict, context lines, and one table per fleet.
/// Usable as a full-rect overlay (battle view) or inline in a column (campaign fleet tab).
/// The ship tables scroll and the dismiss button stays pinned in the card footer so large
/// fleets never push the button off-screen.
/// </summary>
public partial class BattleResultPanel : CenterContainer
{
    public event Action? Dismissed;

    private readonly PanelContainer _card;
    private readonly VBoxContainer _header;
    private readonly ScrollContainer _scroll;
    private readonly VBoxContainer _tables;
    private readonly HBoxContainer _footer;

    public BattleReport? Report { get; private set; }

    public BattleResultPanel()
    {
        MouseFilter = MouseFilterEnum.Stop;
        _card = new PanelContainer { CustomMinimumSize = new Vector2(660, 0) };
        AddChild(_card);
        var layout = new VBoxContainer();
        layout.AddThemeConstantOverride("separation", UiTheme.Spacing);
        _card.AddChild(layout);

        _header = new VBoxContainer();
        _header.AddThemeConstantOverride("separation", UiTheme.Spacing);
        layout.AddChild(_header);

        _scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            CustomMinimumSize = new Vector2(0, 140),
        };
        layout.AddChild(_scroll);
        _tables = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _tables.AddThemeConstantOverride("separation", UiTheme.Spacing);
        _scroll.AddChild(_tables);

        _footer = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        layout.AddChild(_footer);
    }

    /// <summary>Builds and shows the card for <paramref name="report"/>, with a dismiss button.</summary>
    public void Show(BattleReport report, string buttonText = "Continue")
    {
        Report = report;
        GD.Print($"[OpenUAD] Battle result: {report.Title} — {report.Subtitle}");
        Ui.ClearChildren(_header);
        Ui.ClearChildren(_tables);
        Ui.ClearChildren(_footer);

        var verdictColor = report.IsVictory ? UiTheme.Good : report.Title == "Draw" ? UiTheme.TextPrimary : UiTheme.Danger;
        var title = Ui.Label(report.Title, 30, verdictColor);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        _header.AddChild(title);

        var subtitle = Ui.Label(report.Subtitle, 0, UiTheme.TextSecondary);
        subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        subtitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _header.AddChild(subtitle);

        if (!string.IsNullOrEmpty(report.CargoLine))
        {
            var cargo = Ui.Label(report.CargoLine, 0, UiTheme.TextPrimary);
            cargo.HorizontalAlignment = HorizontalAlignment.Center;
            cargo.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _header.AddChild(cargo);
        }
        _header.AddChild(new HSeparator());

        AddFleetTable(report.Ships.Where(s => s.IsPlayer).ToList(), "Your ships", UiTheme.Good);
        AddFleetTable(report.Ships.Where(s => !s.IsPlayer).ToList(), "Enemy ships", UiTheme.Danger);
        // Grow with the list (and the two fleet headings) up to a bounded scroll area so the card stays on screen.
        float rows = report.Ships.Count + (report.Ships.Any(s => s.IsPlayer) ? 1 : 0) + (report.Ships.Any(s => !s.IsPlayer) ? 1 : 0);
        _scroll.CustomMinimumSize = new Vector2(0, Mathf.Clamp(rows * 25f + 18f, 110f, 320f));

        var dismiss = Ui.PrimaryButton(buttonText);
        dismiss.Pressed += () =>
        {
            UiSfx.Click(this);
            Dismissed?.Invoke();
        };
        _footer.AddChild(dismiss);
        Visible = true;
    }

    private void AddFleetTable(List<BattleReportShip> ships, string heading, Color nameColor)
    {
        if (ships.Count == 0) return;
        _tables.AddChild(Ui.Label(heading, 0, UiTheme.TextSecondary));
        var table = new SimpleTable(13, "Ship", "Fate", "Hits", "Accuracy", "Damage");
        foreach (var ship in ships)
        {
            string fate = ship.Sunk
                ? (string.IsNullOrEmpty(ship.SinkReason) ? "Sunk" : $"Sunk · {ship.SinkReason}")
                : ship.DamageShare is { } share ? $"Afloat · {share * 100f:F0}% damaged" : "Afloat";
            string hits = ship.Hits is { } scored
                ? (ship.TorpedoHits is > 0 ? $"{scored} (+{ship.TorpedoHits} torp)" : scored.ToString())
                : "—";
            string accuracy = ship.Hits is { } h && ship.Shots is > 0
                ? $"{(float)h / ship.Shots.Value * 100f:F1}%"
                : "—";
            string damage = ship.DamageDealt is { } dealt ? $"{dealt:N0}" : "—";
            table.AddRow(ship.Sunk ? UiTheme.Danger : nameColor, ship.Name, fate, hits, accuracy, damage);
        }
        _tables.AddChild(table);
    }
}
