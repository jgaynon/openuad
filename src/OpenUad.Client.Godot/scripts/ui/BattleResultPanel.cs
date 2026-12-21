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
/// </summary>
public partial class BattleResultPanel : CenterContainer
{
    public event Action? Dismissed;

    private readonly PanelContainer _card;
    private readonly VBoxContainer _content;

    public BattleReport? Report { get; private set; }

    public BattleResultPanel()
    {
        MouseFilter = MouseFilterEnum.Stop;
        _card = new PanelContainer { CustomMinimumSize = new Vector2(660, 0) };
        AddChild(_card);
        _content = new VBoxContainer();
        _content.AddThemeConstantOverride("separation", UiTheme.Spacing);
        _card.AddChild(_content);
    }

    /// <summary>Builds and shows the card for <paramref name="report"/>, with a dismiss button.</summary>
    public void Show(BattleReport report, string buttonText = "Continue")
    {
        Report = report;
        GD.Print($"[OpenUAD] Battle result: {report.Title} — {report.Subtitle}");
        Ui.ClearChildren(_content);

        var verdictColor = report.IsVictory ? UiTheme.Good : report.Title == "Draw" ? UiTheme.TextPrimary : UiTheme.Danger;
        var title = Ui.Label(report.Title, 30, verdictColor);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        _content.AddChild(title);

        var subtitle = Ui.Label(report.Subtitle, 0, UiTheme.TextSecondary);
        subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        subtitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _content.AddChild(subtitle);

        if (!string.IsNullOrEmpty(report.CargoLine))
        {
            var cargo = Ui.Label(report.CargoLine, 0, UiTheme.TextPrimary);
            cargo.HorizontalAlignment = HorizontalAlignment.Center;
            cargo.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _content.AddChild(cargo);
        }
        _content.AddChild(new HSeparator());

        AddFleetTable(report.Ships.Where(s => s.IsPlayer).ToList(), "Your ships", UiTheme.Good);
        AddFleetTable(report.Ships.Where(s => !s.IsPlayer).ToList(), "Enemy ships", UiTheme.Danger);

        var dismiss = Ui.PrimaryButton(buttonText);
        dismiss.Pressed += () =>
        {
            UiSfx.Click(this);
            Dismissed?.Invoke();
        };
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddChild(dismiss);
        _content.AddChild(row);
        Visible = true;
    }

    private void AddFleetTable(List<BattleReportShip> ships, string heading, Color nameColor)
    {
        if (ships.Count == 0) return;
        _content.AddChild(Ui.Label(heading, 0, UiTheme.TextSecondary));
        var table = new SimpleTable("Ship", "Fate", "Hits", "Accuracy", "Damage");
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
        _content.AddChild(table);
    }
}
