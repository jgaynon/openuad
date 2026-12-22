using System;
using System.Linq;
using Godot;
using OpenUad.Core;
using OpenUad.Data;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private Button? _newCampaignButton;
    private ConfirmationDialog? _newCampaignDialog;

    // --new-campaign 1910:japan[:hard][:random-ai] starts a campaign other than the default 1900 Britain one.
    private (int Year, string Nation, CampaignDifficulty Difficulty, bool HistoricalAi, bool SharedDesigns) NewCampaignFromCli(LoadedGameData data)
    {
        var start = (Year: 1900, Nation: "britain", Difficulty: CampaignDifficulty.Normal,
            HistoricalAi: !OS.GetCmdlineUserArgs().Contains("--random-ai"),
            SharedDesigns: OS.GetCmdlineUserArgs().Contains("--shared-designs"));
        if (CliValue("--new-campaign") is not { } value) return start;
        foreach (string part in value.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, out int year)) start.Year = year;
            else if (part.Equals("random-ai", StringComparison.OrdinalIgnoreCase)) start.HistoricalAi = false;
            else if (Enum.TryParse<CampaignDifficulty>(part, ignoreCase: true, out var difficulty)) start.Difficulty = difficulty;
            else start.Nation = part.ToLowerInvariant();
        }
        // A year or nation the game cannot start with falls back to the default start.
        if (CampaignFactory.NewCampaignProblem(data, start.Year, start.Nation) is { } problem)
        {
            GD.PushWarning($"--new-campaign {value}: {problem} Starting 1900 Britain instead.");
            (start.Year, start.Nation) = (1900, "britain");
        }
        return start;
    }

    private static OpenUadRuleset NewCampaignRuleset(bool historicalAi, bool sharedDesigns = false) =>
        new(FleetPositionBlockades: true, HistoricalAi: historicalAi, SharedDesigns: sharedDesigns);

    /// <summary>A "New campaign" button that asks for the start year, nation, difficulty and AI, then starts it.</summary>
    private void BuildNewCampaignControls(HBoxContainer row)
    {
        if (_demoCampaign || _gameData is null) return;
        var nations = CampaignFactory.PlayableNations(_gameData);
        if (nations.Count == 0) return;
        var button = _newCampaignButton = new Button { Text = "New campaign" };
        row.AddChild(button);

        var dialog = _newCampaignDialog = new ConfirmationDialog { Title = "New campaign", OkButtonText = "Start" };
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 6);
        dialog.AddChild(grid);
        OptionButton Picker(string label, System.Collections.Generic.IEnumerable<string> items, int selected)
        {
            grid.AddChild(new Label { Text = label });
            var picker = new OptionButton { CustomMinimumSize = new Vector2(220, 0) };
            foreach (string item in items) picker.AddItem(item);
            picker.Selected = Math.Max(0, selected);
            grid.AddChild(picker);
            return picker;
        }
        // Show the active data source on this screen too, not only behind the dialog on the main menu.
        grid.AddChild(new Label { Text = "Data source" });
        grid.AddChild(Ui.Label(_dataSourceLabel, 0, UiTheme.TextSecondary));
        var years = CampaignFactory.StartYears;
        var year = Picker("Start year", years.Select(y => y.ToString()), years.ToList().IndexOf(_sim.StartYear));
        string current = _sim.Nations.FirstOrDefault(n => n.IsHuman)?.Id ?? "britain";
        var nation = Picker("Nation", nations.Select(n => n.Name), nations.Select(n => n.Id).ToList().IndexOf(current));
        var difficulties = Enum.GetValues<CampaignDifficulty>();
        var difficulty = Picker("Difficulty", difficulties.Select(d => d.ToString()), Array.IndexOf(difficulties, _sim.Difficulty));
        grid.AddChild(new Label { Text = "Historical AI" });
        var historical = new CheckBox { ButtonPressed = _sim.Ruleset.HistoricalAi,
            TooltipText = "On: computer nations take their historical personalities. Off: each takes a random one." };
        grid.AddChild(historical);
        grid.AddChild(new Label { Text = "Shared designs" });
        var shared = new CheckBox { ButtonPressed = _sim.Ruleset.SharedDesigns,
            TooltipText = "Import designs from the local shared design pool into the new campaign's Designs list." };
        grid.AddChild(shared);
        AddChild(dialog);
        button.Pressed += OpenNewCampaignDialog;
        dialog.Confirmed += () => StartNewCampaign(years[year.Selected], nations[nation.Selected].Id,
            difficulties[difficulty.Selected], historical.ButtonPressed, shared.ButtonPressed);
        if (OS.GetCmdlineUserArgs().Contains("--new-campaign-dialog")) dialog.CallDeferred(Window.MethodName.PopupCentered);
    }

    /// <summary>Opens the new-campaign dialog (from the menu or the top bar).</summary>
    private void OpenNewCampaignDialog()
    {
        if (_newCampaignDialog is null)
        {
            // Without the game's data files there is no year/nation list to choose from; explain instead of doing nothing.
            var notice = new AcceptDialog
            {
                Title = "New campaign",
                DialogText = "Starting a new campaign needs the game's data files (a local Steam install of Ultimate Admiral: Dreadnoughts).",
            };
            AddChild(notice);
            notice.Confirmed += notice.QueueFree;
            notice.PopupCentered();
            return;
        }
        if (!_sim.IsAtTurnBoundary)
        {
            SetCampaignFileStatus("Finish the turn or battle before starting a new campaign.");
            return;
        }
        _newCampaignDialog.PopupCentered();
    }

    private void StartNewCampaign(int year, string nation, CampaignDifficulty difficulty, bool historicalAi, bool sharedDesigns = false)
    {
        if (_gameData is null || !_sim.IsAtTurnBoundary) return;
        if (CampaignFactory.NewCampaignProblem(_gameData, year, nation) is { } problem)
        {
            SetCampaignFileStatus($"New campaign failed. {problem}");
            return;
        }
        try
        {
            _sim = CampaignFactory.CreateFromData(_gameData, year, nation, difficulty, NewCampaignRuleset(historicalAi, sharedDesigns));
            if (sharedDesigns && _sim.Nations.FirstOrDefault(n => n.IsHuman) is { } human)
                foreach (var design in DesignPoolStore.Load(SharedDesignPoolPath))
                    _sim.SavePlayerDesign(human, design);
        }
        catch (Exception ex) when (IsCampaignFileError(ex) || ex is ArgumentException)
        {
            SetCampaignFileStatus($"New campaign failed. {ex.Message}");
            return;
        }
        _vanillaTrial = false;
        _fleetOutfits.Clear();
        _enemyNation = null;
        _battleLog.Text = "";
        _fleetResultPanel?.Hide();
        _selectedProvince = null;
        PrepareFleets();
        RefreshAllViews();
        ResetMapLog($"{_sim.CurrentDate:MMMM yyyy} — New campaign: {_sim.Nations.FirstOrDefault(n => n.IsHuman)?.DisplayName ?? nation} ({difficulty}).");
        SetCampaignFileStatus($"New campaign: {year}, {_sim.Nations.FirstOrDefault(n => n.IsHuman)?.DisplayName ?? nation}, {difficulty}");
        HideMainMenu();
        ShowCampaignMap();
    }
}
