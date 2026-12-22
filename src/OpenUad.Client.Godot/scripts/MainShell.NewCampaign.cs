using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Assets;
using OpenUad.Core;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private Button? _newCampaignButton;
    private ConfirmationDialog? _newCampaignDialog;

    // --new-campaign 1910:japan[:hard][:random-ai] starts a campaign other than the default 1900 Britain one.
    private (int Year, string Nation, CampaignDifficulty Difficulty, bool HistoricalAi, bool SharedDesigns, bool SavedDesigns, bool CreateOwnFleet) NewCampaignFromCli(LoadedGameData data)
    {
        var args = OS.GetCmdlineUserArgs();
        var start = (Year: 1900, Nation: "britain", Difficulty: CampaignDifficulty.Normal,
            HistoricalAi: !args.Contains("--random-ai"),
            SharedDesigns: args.Contains("--shared-designs"),
            SavedDesigns: args.Contains("--saved-designs"),
            CreateOwnFleet: args.Contains("--create-own-fleet"));
        if (CliValue("--new-campaign") is not { } value) return start;
        foreach (string part in value.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, out int year)) start.Year = year;
            else if (part.Equals("random-ai", StringComparison.OrdinalIgnoreCase)) start.HistoricalAi = false;
            else if (part.Equals("shared-designs", StringComparison.OrdinalIgnoreCase)) start.SharedDesigns = true;
            else if (part.Equals("saved-designs", StringComparison.OrdinalIgnoreCase)) start.SavedDesigns = true;
            else if (part.Equals("own-fleet", StringComparison.OrdinalIgnoreCase) || part.Equals("create-own-fleet", StringComparison.OrdinalIgnoreCase)) start.CreateOwnFleet = true;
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

    private static OpenUadRuleset NewCampaignRuleset(bool historicalAi, bool sharedDesigns = false, bool savedDesigns = false) =>
        new(FleetPositionBlockades: true, HistoricalAi: historicalAi, SharedDesigns: sharedDesigns, SavedDesigns: savedDesigns);

    /// <summary>Imports local shared or saved designs into a new campaign's human nation.</summary>
    private void ImportStartupDesigns(CampaignSimulation campaign, bool sharedDesigns, bool savedDesigns)
    {
        var human = campaign.Nations.FirstOrDefault(n => n.IsHuman);
        if (human is null) return;
        if (sharedDesigns)
            foreach (var design in DesignPoolStore.Load(SharedDesignPoolPath))
                campaign.SavePlayerDesign(human, design);
        if (savedDesigns)
            foreach (var design in DesignPoolStore.Load(SavedDesignsPath))
                campaign.SavePlayerDesign(human, design);
    }

    /// <summary>A "New campaign" button that asks for the start year, nation, difficulty and AI, then starts it.</summary>
    private void BuildNewCampaignControls(HBoxContainer row)
    {
        if (_demoCampaign || _gameData is null) return;
        var nations = CampaignFactory.PlayableNations(_gameData);
        if (nations.Count == 0) return;
        var button = _newCampaignButton = new Button { Text = Loc.T("top.newCampaign", "New campaign") };
        row.AddChild(button);

        var dialog = _newCampaignDialog = new ConfirmationDialog { Title = Loc.T("newcampaign.title", "New campaign"), OkButtonText = Loc.T("newcampaign.start", "Start") };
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
        grid.AddChild(new Label { Text = Loc.T("newcampaign.dataSource", "Data source") });
        grid.AddChild(Ui.Label(_dataSourceLabel, 0, UiTheme.TextSecondary));
        var years = CampaignFactory.StartYears;
        var year = Picker(Loc.T("newcampaign.startYear", "Start year"), years.Select(y => y.ToString()), years.ToList().IndexOf(_sim.StartYear));
        string current = _sim.Nations.FirstOrDefault(n => n.IsHuman)?.Id ?? "britain";
        var nation = Picker(Loc.T("newcampaign.nation", "Nation"), nations.Select(n => n.Name), nations.Select(n => n.Id).ToList().IndexOf(current));
        var difficulties = Enum.GetValues<CampaignDifficulty>();
        var difficulty = Picker(Loc.T("newcampaign.difficulty", "Difficulty"), difficulties.Select(d => d.ToString()), Array.IndexOf(difficulties, _sim.Difficulty));
        var prepYears = new[] { 0, 2, 5, 8 };
        var prepPicker = Picker(Loc.T("newcampaign.prepYears", "Preparation years"), prepYears.Select(y => y == 0 ? Loc.T("newcampaign.yearsNone", "0 (none)") : Loc.Format("newcampaign.years", $"{y} years", y)), 2);
        grid.AddChild(new Label { Text = Loc.T("newcampaign.historical", "Historical AI") });
        var historical = new CheckBox { ButtonPressed = _sim.Ruleset.HistoricalAi,
            TooltipText = Loc.T("newcampaign.historicalTip", "On: computer nations take their historical personalities. Off: each takes a random one.") };
        grid.AddChild(historical);
        grid.AddChild(new Label { Text = Loc.T("newcampaign.shared", "Shared designs") });
        var shared = new CheckBox { ButtonPressed = _sim.Ruleset.SharedDesigns,
            TooltipText = Loc.T("newcampaign.sharedTip", "Import designs from the local shared design pool into the new campaign's Designs list.") };
        grid.AddChild(shared);
        grid.AddChild(new Label { Text = Loc.T("newcampaign.saved", "Saved designs") });
        var saved = new CheckBox { ButtonPressed = _sim.Ruleset.SavedDesigns,
            TooltipText = Loc.T("newcampaign.savedTip", "Import designs from the local saved-design library (user://saved-designs.json) into this campaign.") };
        grid.AddChild(saved);
        grid.AddChild(new Label { Text = Loc.T("newcampaign.ownFleet", "Create own fleet") });
        var ownFleet = new CheckBox { ButtonPressed = false,
            TooltipText = Loc.T("newcampaign.ownFleetTip", "Open a starting-fleet setup stage after creating the campaign to choose your own ships.") };
        grid.AddChild(ownFleet);
        AddChild(dialog);
        button.Pressed += OpenNewCampaignDialog;
        dialog.Confirmed += () => StartNewCampaign(years[year.Selected], nations[nation.Selected].Id,
            difficulties[difficulty.Selected], historical.ButtonPressed, shared.ButtonPressed, saved.ButtonPressed, ownFleet.ButtonPressed,
            prepYears[Math.Clamp(prepPicker.Selected, 0, prepYears.Length - 1)]);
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
                Title = Loc.T("newcampaign.title", "New campaign"),
                DialogText = Loc.T("newcampaign.noData", "Starting a new campaign needs the game's data files (a local Steam install of Ultimate Admiral: Dreadnoughts)."),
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

    private FleetCreationScreen? _fleetCreationScreen;

    private void StartNewCampaign(int year, string nation, CampaignDifficulty difficulty, bool historicalAi,
        bool sharedDesigns = false, bool savedDesigns = false, bool createOwnFleet = false, int preparationYears = 5)
    {
        if (_gameData is null || !_sim.IsAtTurnBoundary) return;
        if (CampaignFactory.NewCampaignProblem(_gameData, year, nation) is { } problem)
        {
            SetCampaignFileStatus($"New campaign failed. {problem}");
            return;
        }
        try
        {
            _sim = CampaignFactory.CreateFromData(_gameData, year, nation, difficulty,
                NewCampaignRuleset(historicalAi, sharedDesigns, savedDesigns));
            ImportStartupDesigns(_sim, sharedDesigns, savedDesigns);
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
        PrepareFleets(skipHumanFleet: createOwnFleet, preparationYears: preparationYears);
        var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (createOwnFleet && human is not null && _gameData is not null && _shipCatalog is not null && _hulls.Count > 0)
        {
            var startupDesigns = human.Designs
                .Concat(DesignPoolStore.Load(SharedDesignPoolPath))
                .Concat(DesignPoolStore.Load(SavedDesignsPath))
                .GroupBy(d => d.Name, StringComparer.Ordinal).Select(g => g.First()).ToList();
            _fleetCreationScreen = new FleetCreationScreen(_gameData, _shipCatalog, _hulls, human.Id, human.DisplayName, year, startupDesigns);
            AddChild(_fleetCreationScreen);
            _fleetCreationScreen.FleetChosen += choices => { ApplyStartingFleet(human, choices); FinishNewCampaign(year, nation, difficulty); };
            _fleetCreationScreen.DefaultChosen += () => { ApplyDefaultStartingFleet(human); FinishNewCampaign(year, nation, difficulty); };
            return;
        }
        FinishNewCampaign(year, nation, difficulty);
    }

    private void ApplyStartingFleet(NationState human, IReadOnlyList<FleetChoice> choices)
    {
        var standardHulls = new List<PartSpec>();
        int added = 0;
        var allDesigns = human.Designs
            .Concat(DesignPoolStore.Load(SharedDesignPoolPath))
            .Concat(DesignPoolStore.Load(SavedDesignsPath)).ToList();
        foreach (var choice in choices)
        {
            var hull = _hulls.FirstOrDefault(h => string.Equals(h.Name, choice.HullName, StringComparison.Ordinal));
            if (hull is null) continue;
            int count = Math.Clamp(choice.Count, 0, 12);
            var design = choice.DesignName is { Length: > 0 } designName
                ? allDesigns.FirstOrDefault(d => string.Equals(d.Name, designName, StringComparison.Ordinal)) : null;
            for (int i = 0; i < count; i++)
            {
                if (design is not null && TryAddStartingShipFromDesign(human, hull, design))
                {
                    added++;
                    continue;
                }
                standardHulls.Add(hull);
            }
        }
        if (standardHulls.Count > 0)
        {
            AddFleetShips(human, standardHulls, 0, standardHulls.Count, 0);
            added += standardHulls.Count;
        }
        if (added == 0)
        {
            var hulls = StartingSquadron(human.Id, 0);
            AddFleetShips(human, hulls, 0, hulls.Count, 0);
        }
    }

    private bool TryAddStartingShipFromDesign(NationState nation, PartSpec hull, ShipBlueprint design)
    {
        if (_outfitter is null || _gameData is null || _shipCatalog is null) return false;
        try
        {
            float tonnage = design.TargetDisplacementTons > 0f ? design.TargetDisplacementTons : (hull.TonnageMin + hull.TonnageMax) * 0.5f;
            if (hull.TonnageMax > 0f) tonnage = Math.Clamp(tonnage, Math.Max(100f, hull.TonnageMin), hull.TonnageMax);
            var baseOutfit = _outfitter.Outfit(hull, tonnage);
            if (baseOutfit is null) return false;
            var outfit = _outfitter.ApplyBlueprint(baseOutfit, design, nation.Id);
            if (outfit is null || outfit.Fittings.Count == 0) return false;
            int year = OutfittedDesign.YearOf(hull);
            string name = NextShipName(nation, $"{nation.DisplayName} {design.Name}");
            var blueprint = design with { Name = name };
            var evaluation = ShipDesignEvaluator.Evaluate(blueprint, _shipCatalog, _sim.Params);
            var spec = OutfittedDesign.ToBattleSpec(outfit, blueprint, _shipCatalog, TorpedoTech.ForYear(_gameData, year), 0, name, _shipStats)
                with { TotalCrew = evaluation.TotalCrew };
            nation.Fleet.Add(new FleetShip(name, hull.Params.ShipType, spec)
            {
                Blueprint = blueprint, HullPartName = hull.Name, IsStartingShip = true,
                RangeKm = CampaignFleet.DesignRangeKm(blueprint, _shipCatalog),
                DesignCost = evaluation.TotalCost is > 0f and var price ? price : null,
            });
            _fleetOutfits.Add(spec, outfit);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException or InvalidOperationException)
        {
            GD.PushWarning($"Cannot build starting design {design.Name}: {ex.Message}");
            return false;
        }
    }

    private void ApplyDefaultStartingFleet(NationState human)
    {
        var hulls = StartingSquadron(human.Id, 0);
        AddFleetShips(human, hulls, 0, hulls.Count, 0);
    }

    private void FinishNewCampaign(int year, string nation, CampaignDifficulty difficulty)
    {
        if (_fleetCreationScreen is not null)
        {
            _fleetCreationScreen.QueueFree();
            _fleetCreationScreen = null;
        }
        RefreshAllViews();
        string prep = _preparationSummary is { Months: > 0 } summary
            ? $" Preparation {summary.Months} mo: {summary.ShipsOrdered} ships ordered, {summary.ShipsCommissioned} commissioned, " +
              $"{summary.SubmarinesOrdered} submarines, {summary.TechnologiesCompleted} technologies, {summary.EventsResolved} events."
            : "";
        ResetMapLog($"{_sim.CurrentDate:MMMM yyyy} - New campaign: {_sim.Nations.FirstOrDefault(n => n.IsHuman)?.DisplayName ?? nation} ({difficulty}).{prep}");
        SetCampaignFileStatus($"New campaign: {year}, {_sim.Nations.FirstOrDefault(n => n.IsHuman)?.DisplayName ?? nation}, {difficulty}");
        HideMainMenu();
        ShowCampaignMap();
    }
}
