using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

/// <summary>Scripted mission list (from missions.csv) plus saved middle-of-battle resumes.</summary>
public partial class MissionsScreen : Control
{
    public event Action<MissionSpec, int>? MissionChosen;
    public event Action<string>? BattleChosen;
    public event Action? BackPressed;

    private readonly IReadOnlyList<MissionSpec> _missions;
    private readonly HashSet<string> _wins;
    private readonly int _winsRequired;
    private MissionSpec? _selected;
    private int _choice;
    private Label? _detailTitle, _detailBody, _detailChoices;
    private HBoxContainer? _choiceRow;
    private Button? _startButton;

    public MissionsScreen(IReadOnlyList<MissionSpec> missions, IEnumerable<string> completed, int winsRequired)
    {
        Name = "MissionsScreen";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        _missions = missions;
        _wins = new HashSet<string>(completed, StringComparer.Ordinal);
        _winsRequired = winsRequired;

        var backdrop = new ColorRect { Color = UiTheme.Background, MouseFilter = MouseFilterEnum.Ignore };
        backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(backdrop);

        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach (string edge in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride($"margin_{edge}", 24);
        AddChild(margin);
        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 10);
        margin.AddChild(root);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 12);
        root.AddChild(header);
        var title = Ui.Label("Missions & saved battles", UiTheme.FontSizeTitle);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(title);
        header.AddChild(Ui.Label($"{_wins.Count} won / {_missions.Count} missions", 13, UiTheme.TextSecondary));
        var back = new Button { Text = "Back" };
        back.Pressed += () => BackPressed?.Invoke();
        header.AddChild(back);

        var split = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        split.AddThemeConstantOverride("separation", 16);
        root.AddChild(split);

        // Mission list.
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(460, 0), SizeFlagsVertical = SizeFlags.ExpandFill };
        left.AddThemeConstantOverride("separation", 6);
        split.AddChild(left);
        left.AddChild(Ui.Label("Scripted missions", 17, UiTheme.Accent));
        var (listScroll, list) = Ui.Scroll();
        listScroll.SizeFlagsVertical = SizeFlags.ExpandFill;
        left.AddChild(listScroll);
        var playable = _missions.Where(m => m.Playable).OrderBy(m => m.PlayerYear).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
        if (playable.Count == 0)
            list.AddChild(Ui.Label("No playable mission rows were found in the game data.", 13, UiTheme.TextSecondary));
        foreach (var mission in playable)
        {
            var item = mission;
            bool won = _wins.Contains(item.Id);
            var button = new Button
            {
                Text = $"{(won ? "[Won] " : "")}{item.Name}  ({(item.EnemyYear > 0 ? item.EnemyYear : item.PlayerYear)})",
                Alignment = HorizontalAlignment.Left, ClipText = true,
                TooltipText = $"{item.Id} - {item.Briefing}",
            };
            button.Pressed += () =>
            {
                _selected = item;
                _choice = 0;
                RefreshDetail();
            };
            list.AddChild(button);
        }

        // Detail panel.
        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        right.AddThemeConstantOverride("separation", 8);
        split.AddChild(right);
        var (detailCard, detailBox) = Ui.Panel("Mission detail");
        detailCard.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        right.AddChild(detailCard);
        _detailTitle = Ui.Label("Select a mission", 18, UiTheme.Accent);
        _detailTitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detailBox.AddChild(_detailTitle);
        _detailBody = Ui.Label("", 13, UiTheme.TextPrimary);
        _detailBody.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detailBox.AddChild(_detailBody);
        _detailChoices = Ui.Label("", 12, UiTheme.TextSecondary);
        _detailChoices.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detailBox.AddChild(_detailChoices);
        var choiceRow = new HBoxContainer();
        choiceRow.AddThemeConstantOverride("separation", 6);
        detailBox.AddChild(choiceRow);
        _choiceRow = choiceRow;
        _startButton = new Button { Text = "Start mission", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _startButton.Pressed += () =>
        {
            if (_selected is { } mission) MissionChosen?.Invoke(mission, _choice);
        };
        choiceRow.AddChild(_startButton);
        detailBox.AddChild(Ui.Label($"Winning {_winsRequired} missions unlocks New Game in the original. " +
            "Mission choices pick a branch from the table; money branches add to the mission reward.", 11, UiTheme.TextSecondary));

        // Saved battles.
        var (battlesCard, battlesBox) = Ui.Panel("Saved battles");
        battlesCard.SizeFlagsVertical = SizeFlags.ExpandFill;
        right.AddChild(battlesCard);
        var saved = BattleSaveStore.List();
        if (saved.Count == 0)
            battlesBox.AddChild(Ui.Label("No mid-battle saves yet. Use \"Save battle\" on the battle clock card.", 13, UiTheme.TextSecondary));
        foreach (string path in saved.Take(20))
        {
            string file = path;
            var state = BattleSaveStore.Load(file);
            string label = state is null ? Path.GetFileName(file) :
                $"{state.Title} - {state.Kind} - {TimeSpan.FromSeconds(state.Tick * 0.25f):h\\:mm\\:ss} - {state.Ships.Length} ships";
            var button = new Button { Text = label, Alignment = HorizontalAlignment.Left, ClipText = true, TooltipText = file };
            button.Pressed += () => BattleChosen?.Invoke(file);
            battlesBox.AddChild(button);
        }
        if (playable.Count > 0)
        {
            _selected = playable[0];
            RefreshDetail();
        }
    }

    private void RefreshDetail()
    {
        if (_selected is not { } mission || _detailTitle is null || _detailBody is null || _detailChoices is null) return;
        _detailTitle.Text = mission.Name + (_wins.Contains(mission.Id) ? "  [won]" : "");
        string goal = string.IsNullOrWhiteSpace(mission.Briefing) ? mission.VictoryCondition : mission.Briefing;
        string desc = string.IsNullOrWhiteSpace(mission.DetailedBriefing) ? "" : "\n" + mission.DetailedBriefing;
        _detailBody.Text = $"Goal: {goal}{desc}\n" +
            $"Hulls: {(mission.AllowedHulls.Length > 0 ? mission.AllowedHulls : "any")} (player year {mission.PlayerYear})\n" +
            $"Enemy: {(string.IsNullOrWhiteSpace(mission.EnemyHulls) ? "none" : mission.EnemyHulls)} (year {mission.EnemyYear})\n" +
            $"Distance {mission.Distance:N0} m, spread {mission.Spread:N0} m, time limit {mission.TimeLimitMinutes:N0} min\n" +
            $"Custom rules: {(string.IsNullOrWhiteSpace(mission.CustomParams) ? "none" : mission.CustomParams)}";
        string choices = mission.Choices.Count == 0 ? "" :
            "Choices:\n" + string.Join("\n", mission.Choices.Select((c, i) => $"{(i == _choice ? "[x]" : "[ ]")} {i + 1}. {c}"));
        _detailChoices.Text = choices;
        if (_choiceRow is null) return;
        foreach (Node child in _choiceRow.GetChildren()) child.QueueFree();
        if (mission.Choices.Count > 1)
        {
            var cycle = new Button { Text = "Next choice branch" };
            cycle.Pressed += () =>
            {
                _choice = (_choice + 1) % mission.Choices.Count;
                RefreshDetail();
            };
            _choiceRow.AddChild(cycle);
        }
        var start = new Button { Text = "Start mission", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        start.Pressed += () => { if (_selected is { } m) MissionChosen?.Invoke(m, _choice); };
        _choiceRow.AddChild(start);
    }
}
