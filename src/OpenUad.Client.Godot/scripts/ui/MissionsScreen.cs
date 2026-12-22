using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenUad.Core;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Client.Godot;

/// <summary>Scripted mission list (from missions.csv) plus saved middle-of-battle resumes.</summary>
public partial class MissionsScreen : Control
{
    public event Action<MissionSpec, int>? MissionChosen;
    /// <summary>Raised with the player's pre-battle shipbuilding selection (null means the mission's default fleet).</summary>
    public event Action<MissionSpec, int, IReadOnlyList<MissionShipChoice>?>? MissionLoadoutChosen;
    public event Action<string>? BattleChosen;
    public event Action? BackPressed;
    /// <summary>Difficulty chosen for the mission card; Easy/Normal apply the table's enemy limits and +money bonus.</summary>
    public CampaignDifficulty SelectedDifficulty { get; private set; } = CampaignDifficulty.Normal;

    private readonly IReadOnlyList<MissionSpec> _missions;
    private readonly HashSet<string> _wins;
    private readonly int _winsRequired;
    private readonly LoadedGameData? _data;
    private readonly ShipCatalog? _catalog;
    private MissionSpec? _selected;
    private int _choice;
    private List<MissionShipChoice>? _choices;
    private Label? _detailTitle, _detailBody, _detailChoices, _loadoutStatus;
    private HBoxContainer? _choiceRow;
    private VBoxContainer? _loadoutBox;
    private Button? _startButton;

    public MissionsScreen(IReadOnlyList<MissionSpec> missions, IEnumerable<string> completed, int winsRequired,
        LoadedGameData? data = null, ShipCatalog? catalog = null)
    {
        Name = "MissionsScreen";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        _missions = missions;
        _wins = new HashSet<string>(completed, StringComparer.Ordinal);
        _winsRequired = winsRequired;
        _data = data;
        _catalog = catalog;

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
        var title = Ui.Label(Loc.T("missions.title", "Missions & saved battles"), UiTheme.FontSizeTitle);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(title);
        header.AddChild(Ui.Label($"{_wins.Count} won / {_missions.Count} missions", 13, UiTheme.TextSecondary));
        var back = new Button { Text = Loc.T("options.back", "Back") };
        back.Pressed += () => BackPressed?.Invoke();
        header.AddChild(back);

        var split = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        split.AddThemeConstantOverride("separation", 16);
        root.AddChild(split);

        // Mission list.
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(460, 0), SizeFlagsVertical = SizeFlags.ExpandFill };
        left.AddThemeConstantOverride("separation", 6);
        split.AddChild(left);
        left.AddChild(Ui.Label(Loc.T("missions.scripted", "Scripted missions"), 17, UiTheme.Accent));
        var (listScroll, list) = Ui.Scroll();
        listScroll.SizeFlagsVertical = SizeFlags.ExpandFill;
        left.AddChild(listScroll);
        var playable = _missions.Where(m => m.Playable).OrderBy(m => m.PlayerYear).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
        if (playable.Count == 0)
            list.AddChild(Ui.Label(Loc.T("missions.noMissions", "No playable mission rows were found in the game data."), 13, UiTheme.TextSecondary));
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
                _choices = null;
                RefreshDetail();
            };
            list.AddChild(button);
        }

        // Detail panel.
        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        right.AddThemeConstantOverride("separation", 8);
        split.AddChild(right);
        var (detailCard, detailBox) = Ui.Panel(Loc.T("missions.detail", "Mission detail"));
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
        _startButton = new Button { Text = Loc.T("missions.start", "Start mission"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _startButton.Pressed += RaiseMissionChosen;
        choiceRow.AddChild(_startButton);
        detailBox.AddChild(Ui.Label($"Winning {_winsRequired} missions unlocks New Game in the original. " +
            "Mission choices pick a branch from the table; money branches add to the mission reward.", 11, UiTheme.TextSecondary));

        // Pre-battle shipbuilding panel: allowed hulls with availability, cost/money and ship-count limits.
        var (loadoutCard, loadoutPanel) = Ui.Panel(Loc.T("missions.prebattle", "Pre-battle shipbuilding"));
        loadoutCard.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        right.AddChild(loadoutCard);
        _loadoutStatus = Ui.Label(Loc.T("missions.selectMission", "Select a mission to build its fleet."), 12, UiTheme.TextSecondary);
        _loadoutStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        loadoutPanel.AddChild(_loadoutStatus);
        var loadoutButtons = new HBoxContainer();
        loadoutButtons.AddThemeConstantOverride("separation", 6);
        var rebuild = new Button { Text = Loc.T("missions.rebuildDefault", "Rebuild default fleet"), TooltipText = "Reset the force to the mission's own default ships within the money limit." };
        rebuild.Pressed += () =>
        {
            _choices = null;
            RefreshLoadout();
        };
        loadoutButtons.AddChild(rebuild);
        var clear = new Button { Text = Loc.T("missions.clearFleet", "Clear fleet") };
        clear.Pressed += () =>
        {
            _choices = new List<MissionShipChoice>();
            RefreshLoadout();
        };
        loadoutButtons.AddChild(clear);
        loadoutPanel.AddChild(loadoutButtons);
        var loadoutScroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 150), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _loadoutBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        loadoutScroll.AddChild(_loadoutBox);
        loadoutPanel.AddChild(loadoutScroll);

        // Saved battles.
        var (battlesCard, battlesBox) = Ui.Panel(Loc.T("missions.savedBattles", "Saved battles"));
        battlesCard.SizeFlagsVertical = SizeFlags.ExpandFill;
        right.AddChild(battlesCard);
        var saved = BattleSaveStore.List();
        if (saved.Count == 0)
            battlesBox.AddChild(Ui.Label("No mid-battle saves yet. Use \"Save battle\" on the battle clock card.", 13, UiTheme.TextSecondary));
        foreach (string path in saved.Take(20))
        {
            string file = path;
            string label = BattleSaveStore.Describe(file);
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

    private static ulong MissionSeed(MissionSpec mission)
    {
        ulong seed = 1900UL;
        foreach (char c in mission.Id) seed = seed * 131UL + c;
        return seed;
    }

    private void RaiseMissionChosen()
    {
        if (_selected is not { } mission) return;
        IReadOnlyList<MissionShipChoice>? choices = _choices is { Count: > 0 } ? _choices.ToArray() : null;
        MissionChosen?.Invoke(mission, _choice);
        MissionLoadoutChosen?.Invoke(mission, _choice, choices);
    }

    private void RefreshDetail()
    {
        if (_selected is not { } mission || _detailTitle is null || _detailBody is null || _detailChoices is null) return;
        _detailTitle.Text = mission.Name + (_wins.Contains(mission.Id) ? "  [won]" : "");
        string goal = string.IsNullOrWhiteSpace(mission.Briefing) ? mission.VictoryCondition : mission.Briefing;
        string desc = string.IsNullOrWhiteSpace(mission.DetailedBriefing) ? "" : "\n" + mission.DetailedBriefing;
        var limitParts = new List<string>();
        if (mission.EasyCaliberInches > 0) limitParts.Add($"calibre <= {mission.EasyCaliberInches:0.#} in");
        if (mission.EasyArmorMm > 0) limitParts.Add($"belt armour <= {mission.EasyArmorMm:0.#} mm");
        if (mission.EasySpeedKnots > 0) limitParts.Add($"speed <= {mission.EasySpeedKnots:0.#} kn");
        if (mission.EasyMoney > 0) limitParts.Add($"+${mission.EasyMoney:N0} shipbuilding");
        string easyLimits = limitParts.Count > 0 ? $"Easy/Normal limits: {string.Join(", ", limitParts)}\n" : "";
        var hardParts = new List<string>();
        if (mission.HardCaliberInches > 0) hardParts.Add($"calibre <= {mission.HardCaliberInches:0.#} in");
        if (mission.HardArmorMm > 0) hardParts.Add($"belt armour <= {mission.HardArmorMm:0.#} mm");
        if (mission.HardSpeedKnots > 0) hardParts.Add($"speed <= {mission.HardSpeedKnots:0.#} kn");
        if (mission.HardMoney > 0) hardParts.Add($"+${mission.HardMoney:N0} shipbuilding");
        if (mission.LegendaryCaliberInches > 0) hardParts.Add($"Legendary calibre <= {mission.LegendaryCaliberInches:0.#} in");
        if (mission.LegendaryArmorMm > 0) hardParts.Add($"Legendary belt armour <= {mission.LegendaryArmorMm:0.#} mm");
        if (mission.LegendarySpeedKnots > 0) hardParts.Add($"Legendary speed <= {mission.LegendarySpeedKnots:0.#} kn");
        if (mission.LegendaryMoney > 0) hardParts.Add($"Legendary +${mission.LegendaryMoney:N0}");
        string hardLimits = hardParts.Count > 0 ? $"Hard/Legendary limits: {string.Join(", ", hardParts)}\n" : "";
        string? playerFlag = MissionBuilder.PlayerFlagFor(mission);
        string? enemyFlag = MissionBuilder.EnemyFlagFor(mission);
        string flags = playerFlag is not null || enemyFlag is not null
            ? $"Flags: player {(playerFlag ?? "default")}, enemy {(enemyFlag ?? "default")}\n" : "";
        _detailBody.Text = $"Goal: {goal}{desc}\n" +
            $"Hulls: {(mission.AllowedHulls.Length > 0 ? mission.AllowedHulls : "any")} (player year {mission.PlayerYear})\n" +
            $"Enemy: {(string.IsNullOrWhiteSpace(mission.EnemyHulls) ? "none" : mission.EnemyHulls)} (year {mission.EnemyYear})\n" +
            $"Money limit: {(mission.MoneyLimit > 0 ? $"${mission.MoneyLimit:N0}" : "none")}, ship limit: {(mission.ShipLimit > 0 ? mission.ShipLimit : "none")}\n" +
            $"{easyLimits}{hardLimits}{flags}" +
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
                _choices = null;
                RefreshDetail();
            };
            _choiceRow.AddChild(cycle);
        }
        var difficulty = new Button { Text = Loc.Format("missions.difficulty", $"Difficulty: {SelectedDifficulty}", SelectedDifficulty) };
        difficulty.Pressed += () =>
        {
            SelectedDifficulty = SelectedDifficulty switch
            {
                CampaignDifficulty.Easy => CampaignDifficulty.Normal,
                CampaignDifficulty.Normal => CampaignDifficulty.Hard,
                CampaignDifficulty.Hard => CampaignDifficulty.Legendary,
                _ => CampaignDifficulty.Easy,
            };
            _choices = null;
            RefreshDetail();
        };
        _choiceRow.AddChild(difficulty);
        var start = new Button { Text = Loc.T("missions.start", "Start mission"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        start.Pressed += RaiseMissionChosen;
        _choiceRow.AddChild(start);
        RefreshLoadout();
    }

    private void RefreshLoadout()
    {
        if (_loadoutBox is null || _loadoutStatus is null) return;
        foreach (Node child in _loadoutBox.GetChildren()) child.QueueFree();
        if (_selected is not { } mission)
        {
            _loadoutStatus.Text = Loc.T("missions.selectMission", "Select a mission to build its fleet.");
            return;
        }
        if (_data is null || _catalog is null)
        {
            _loadoutStatus.Text = Loc.T("missions.noData", "Game data is not loaded; the mission uses its default fleet.");
            return;
        }
        string nation = MissionBuilder.PlayerNationFor(mission);
        int year = mission.PlayerYear > 0 ? mission.PlayerYear : 1900;
        ulong seed = MissionSeed(mission);
        var options = MissionBuilder.PlayerShipOptions(_data, _catalog, mission, nation, year, _choice, seed);
        if (options.Count == 0)
        {
            _loadoutStatus.Text = Loc.T("missions.noShipbuilding", "This mission allows no player shipbuilding; its default fleet is used.");
            return;
        }
        var difficulty = SelectedDifficulty;
        var auto = MissionBuilder.AutoPlayerChoices(_data, _catalog, mission, nation, year, _choice, seed, difficulty);
        var chosen = (_choices ?? auto.ToList()).ToList();
        bool valid = MissionBuilder.ValidatePlayerSelection(_data, _catalog, mission, chosen, out double cost, out string? problem,
            nation, year, _choice, seed, difficulty);
        double moneyLimit = MissionBuilder.EffectiveMoneyLimit(mission, difficulty);
        string limit = moneyLimit > 0 ? $" / ${moneyLimit:N0}" : "";
        string count = mission.ShipLimit > 0 ? $"{chosen.Count}/{mission.ShipLimit}" : chosen.Count.ToString();
        _loadoutStatus.Text = valid
            ? $"Fleet: {count} ships, ${cost:N0}{limit} - {(_choices is null ? "default fleet" : "custom fleet")}"
            : $"Fleet: {count} ships, ${cost:N0}{limit} - {problem}";

        // Chosen ships with a remove button each.
        for (int i = 0; i < chosen.Count; i++)
        {
            int index = i;
            var option = options.FirstOrDefault(o => string.Equals(o.HullToken, chosen[index].HullToken, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(o.HullPartName, chosen[index].HullToken, StringComparison.OrdinalIgnoreCase));
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 6);
            string label = option is null ? chosen[index].HullToken : $"{option.DisplayName} ({option.ShipClass.ToUpperInvariant()}, ${option.Cost:N0})";
            var name = Ui.Label(label, 12, UiTheme.TextPrimary);
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(name);
            var remove = new Button { Text = Loc.T("missions.remove", "Remove") };
            remove.Pressed += () =>
            {
                _choices = chosen.ToList();
                _choices.RemoveAt(index);
                RefreshLoadout();
            };
            row.AddChild(remove);
            _loadoutBox.AddChild(row);
        }
        if (chosen.Count == 0)
            _loadoutBox.AddChild(Ui.Label("No ships chosen. Add allowed hulls below or rebuild the default fleet.", 12, UiTheme.TextSecondary));
        _loadoutBox.AddChild(new HSeparator());
        _loadoutBox.AddChild(Ui.Label("Allowed hulls", 13, UiTheme.Accent));
        foreach (var option in options)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 6);
            string detail = option.Available
                ? $"{option.DisplayName} ({option.ShipClass.ToUpperInvariant()}) - ${option.Cost:N0}, {option.Tonnage:N0} t"
                : $"{option.DisplayName} ({option.ShipClass.ToUpperInvariant()}) - {option.Reason}";
            var label = Ui.Label(detail, 12, option.Available ? UiTheme.TextPrimary : UiTheme.TextSecondary);
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(label);
            bool overLimit = mission.ShipLimit > 0 && chosen.Count >= mission.ShipLimit;
            bool overMoney = moneyLimit > 0 && valid && cost + option.Cost > moneyLimit + 0.01;
            var add = new Button { Text = Loc.T("missions.add", "Add"), Disabled = !option.Available || overLimit || overMoney };
            if (overLimit) add.TooltipText = "Ship limit reached.";
            else if (overMoney) add.TooltipText = "Money limit would be exceeded.";
            else if (!option.Available) add.TooltipText = option.Reason;
            add.Pressed += () =>
            {
                _choices = chosen.ToList();
                _choices.Add(new MissionShipChoice(option.HullToken));
                RefreshLoadout();
            };
            row.AddChild(add);
            _loadoutBox.AddChild(row);
        }
    }
}
