using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using OpenUad.Assets;
using OpenUad.Core;
using OpenUad.Core.Battle;
using OpenUad.Data;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private string CampaignDirectory => _demoCampaign ? "user://demo-campaigns" : "user://campaigns";
    private Button _saveCampaignButton = null!;
    private Button _loadCampaignButton = null!;
    private Label _campaignFileStatus = null!;
    private FileDialog _campaignFiles = null!;
    private string? _lastLoadDirectory;
    private bool _vanillaTrial;

    private void BuildCampaignFileControls(HBoxContainer bar)
    {
        _saveCampaignButton = new Button { Text = Loc.T("top.save", "Save"), TooltipText = Loc.T("top.saveTip", "Save the campaign as an .openuad file.") };
        _loadCampaignButton = new Button { Text = Loc.T("top.load", "Load"), TooltipText = Loc.T("top.loadTip", "Open a saved campaign or a vanilla save.") };
        bar.AddChild(_saveCampaignButton);
        bar.AddChild(_loadCampaignButton);
        if (_demoCampaign) BuildDemoScenarioMenu(bar);
        BuildNewCampaignControls(bar);

        _campaignFiles = new FileDialog { Access = FileDialog.AccessEnum.Filesystem };
        AddChild(_campaignFiles);
        _saveCampaignButton.Pressed += () => OpenCampaignDialog(save: true);
        _loadCampaignButton.Pressed += () => OpenCampaignDialog(save: false);
        _campaignFiles.FileSelected += path =>
        {
            if (_campaignFiles.FileMode == FileDialog.FileModeEnum.SaveFile) SaveCampaign(path);
            else LoadCampaign(path);
        };

        var inspect = new Button { Text = Loc.T("top.inspect", "Inspect"), TooltipText = Loc.T("top.inspectTip", "Inspect a vanilla campaign save (.bin) read-only.") };
        bar.AddChild(inspect);
        var convert = new Button { Text = Loc.T("top.convert", "Convert"), TooltipText = Loc.T("top.convertTip", "Convert a legacy .openuad JSON save to the current version without changing the source.") };
        bar.AddChild(convert);
        convert.Pressed += OpenConvertSaveDialog;
        var feedback = new Button
        {
            Text = Loc.T("top.feedback", "Feedback"),
            TooltipText = Loc.T("top.feedbackTip", "Report a problem or idea. Saved locally under user://feedback/."),
        };
        bar.AddChild(feedback);
        feedback.Pressed += OpenFeedbackDialog;
        var mainMenu = new Button
        {
            Text = Loc.T("top.menu", "Menu"),
            TooltipText = Loc.T("top.menuTip", "Autosave the campaign and return to the main menu."),
        };
        bar.AddChild(mainMenu);
        mainMenu.Pressed += ReturnToMainMenu;
        var vanillaFiles = new FileDialog { Access = FileDialog.AccessEnum.Filesystem,
            FileMode = FileDialog.FileModeEnum.OpenFile, Title = "Open a vanilla save for inspection" };
        vanillaFiles.AddFilter("*.bin", "Vanilla campaign saves");
        AddChild(vanillaFiles);
        inspect.Pressed += () =>
        {
            if (_lastLoadDirectory is not null && Directory.Exists(_lastLoadDirectory))
                vanillaFiles.CurrentDir = _lastLoadDirectory;
            vanillaFiles.PopupCenteredRatio(0.7f);
        };
        vanillaFiles.FileSelected += InspectVanillaSave;
    }

    private FileDialog? _convertSourceFileDialog, _convertTargetFileDialog;
    private string? _convertSourcePath;

    private void OpenConvertSaveDialog()
    {
        _convertSourceFileDialog ??= new FileDialog
        {
            Access = FileDialog.AccessEnum.Filesystem, FileMode = FileDialog.FileModeEnum.OpenFile,
            Title = "Choose a legacy OpenUAD save to convert",
        };
        if (_convertSourceFileDialog.GetParent() is null)
        {
            _convertSourceFileDialog.AddFilter("*.openuad", "OpenUAD campaign saves");
            AddChild(_convertSourceFileDialog);
            _convertSourceFileDialog.FileSelected += path =>
            {
                _convertSourcePath = path;
                _convertTargetFileDialog ??= new FileDialog
                {
                    Access = FileDialog.AccessEnum.Filesystem, FileMode = FileDialog.FileModeEnum.SaveFile,
                    Title = "Save converted campaign as",
                };
                if (_convertTargetFileDialog.GetParent() is null)
                {
                    _convertTargetFileDialog.AddFilter("*.openuad", "OpenUAD campaign saves");
                    AddChild(_convertTargetFileDialog);
                    _convertTargetFileDialog.FileSelected += target =>
                    {
                        if (_convertSourcePath is null) return;
                        try
                        {
                            OpenUadCampaignSave.ResaveCurrent(_convertSourcePath, target, _sim.Params, _battleRules);
                            SetCampaignFileStatus($"Converted {Path.GetFileName(_convertSourcePath)} to {Path.GetFileName(target)}.");
                        }
                        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
                        {
                            SetCampaignFileStatus($"Conversion failed: {ex.Message}");
                        }
                    };
                }
                _convertTargetFileDialog.CurrentPath = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
                _convertTargetFileDialog.CurrentFile = Path.GetFileNameWithoutExtension(path) + "-converted.openuad";
                _convertTargetFileDialog.PopupCenteredRatio(0.7f);
            };
        }
        _convertSourceFileDialog.PopupCenteredRatio(0.7f);
    }

    private void InspectVanillaSave(string path)
    {
        string fullPath = ProjectSettings.GlobalizePath(path);
        _lastLoadDirectory = Path.GetDirectoryName(fullPath);
        try
        {
            var save = ReadVanillaSave(fullPath);
            var text = new System.Text.StringBuilder();
            text.AppendLine($"Start year {save.StartYear}  ·  Turn {save.Turn}  ·  {save.Difficulty?.ToString() ?? "Unknown difficulty"}");
            text.AppendLine($"Player: {save.HumanPlayerId ?? "Unknown"}");
            text.AppendLine($"{save.Provinces.Count:N0} provinces  ·  {save.Ships.Count:N0} ship records  ·  {save.TaskForces.Count:N0} task forces");
            text.AppendLine($"{save.Ports.Count:N0} ports  ·  {save.Ports.Count(port => port.CapacityDamage > 0):N0} with capacity damage");
            text.AppendLine();
            var statuses = new List<string>();
            foreach (var status in save.Ships.GroupBy(ship => ship.VesselState?.Status).OrderBy(group => group.Key))
            {
                string label = status.Key switch
                {
                    SavedVesselStatus.InPort => "In port",
                    SavedVesselStatus.AtSea => "At sea",
                    SavedVesselStatus.LowCrew => "Low crew",
                    null => "Unknown status",
                    _ => status.Key.ToString()!
                };
                statuses.Add($"{label}: {status.Count():N0}");
            }
            foreach (var line in statuses.Chunk(3)) text.AppendLine(string.Join("  ·  ", line));
            if (save.Nations.FirstOrDefault(nation => nation.Name == save.HumanPlayerId) is { } player)
            {
                text.AppendLine();
                text.AppendLine($"Player cash: {player.Cash:N0}");
                text.AppendLine($"Player research in progress: {player.ResearchProgress?.Values.Count(value => value is > 0f and < 100f) ?? 0}");
            }
            text.AppendLine();
            bool canLoad = CanLoadVanillaSave(save);
            text.Append(canLoad
                ? "Load replaces the current session with this campaign. The original .bin save is read-only; saving writes a new .openuad file. Turn outcomes can still differ from vanilla."
                : "Read-only preview. The current campaign is still active.");
            var dialog = new AcceptDialog { Title = $"Vanilla save · {Path.GetFileName(fullPath)}", DialogText = text.ToString() };
            AddChild(dialog);
            if (canLoad)
            {
                dialog.AddButton("Load campaign", false, "load");
                dialog.CustomAction += action =>
                {
                    if (action != "load") return;
                    dialog.QueueFree();
                    LoadVanillaTrial(save, fullPath);
                };
            }
            dialog.Confirmed += dialog.QueueFree;
            dialog.Canceled += dialog.QueueFree;
            dialog.PopupCentered(new Vector2I(560, 460));
        }
        catch (Exception ex) when (IsCampaignFileError(ex) || ex is OverflowException)
        {
            SetCampaignFileStatus($"Vanilla preview failed. {ex.Message}");
        }
    }

    private static SavedCampaign ReadVanillaSave(string fullPath)
    {
        var decoded = UadSaveReader.ReadFile(fullPath);
        if (decoded.CampaignVersion != 53 || decoded.StartYear is null || decoded.CurrentTurn is null)
            throw new InvalidDataException("This loader supports vanilla campaign save schema 53.");
        return CampaignSave.Read(decoded);
    }

    private bool CanLoadVanillaSave(SavedCampaign save) =>
        _gameData is not null && _sim.IsAtTurnBoundary &&
        save.HumanPlayerId is not null && save.Difficulty.HasValue && save.Turn >= 0 &&
        save.CreateOwnFleet == false && save.CampaignCompleted == false;

    private void LoadVanillaSaveFromCli()
    {
        if (CliValue("--load-vanilla-save") is not { } rawPath || _gameData is null) return;
        string fullPath = ProjectSettings.GlobalizePath(rawPath);
        try
        {
            var save = ReadVanillaSave(fullPath);
            if (!CanLoadVanillaSave(save))
                throw new InvalidDataException("This vanilla save cannot be loaded as an active campaign.");
            LoadVanillaTrial(save, fullPath);
            GD.Print($"[OpenUAD] Loaded vanilla save read-only: {fullPath} (turn {_sim.CurrentTurn}, {_sim.Nations.Count} nations)");
            if (OS.GetCmdlineUserArgs().Contains("--vanilla-map"))
            {
                for (int i = 0; i < _tabs.GetTabCount(); i++)
                    if (_tabs.GetChild(i).Name == "Campaign Map") { _tabs.CurrentTab = i; break; }
                if (OS.GetCmdlineUserArgs().Contains("--vanilla-map-battle") && _battle is not null && _battleRules is not null)
                {
                    RefreshImportedCampaignMap();
                    LaunchImportedBattle();
                    _battle.AdvanceFleetBattle(15f);
                    GD.Print($"[OpenUAD] Launched imported tactical battle from Campaign Map ({_enemyNation?.DisplayName ?? "?"})");
                }
                // --vanilla-order DESTINATION orders the selected imported task force there, for capturing the ordered route.
                if (CliValue("--vanilla-order") is { } destination && _sim.ImportedTaskForces.Count > 0)
                {
                    var force = _sim.ImportedTaskForces[0];
                    _selectedImportedTf = force.Id;
                    if (_sim.OrderImportedTaskForce(force.Id, destination) is { } problem)
                        GD.PushWarning($"--vanilla-order {destination}: {problem}");
                    else
                        GD.Print($"[OpenUAD] Ordered imported task force {force.Id} to {destination}");
                    RefreshAllViews();
                }
            }
            else if (OS.GetCmdlineUserArgs().Contains("--vanilla-battle") && _battle is not null && _battleRules is not null)
            {
                static bool CanSail(FleetShip s) =>
                    !s.IsSunk && s.Condition > 0f &&
                    s.ImportedState is null or { Status: SavedVesselStatus.InPort or SavedVesselStatus.AtSea };
                var human = _sim.Nations.FirstOrDefault(n => n.IsHuman && n.Fleet.Any(CanSail));
                var rival = _sim.Nations.FirstOrDefault(n => !n.IsHuman && n.IsMajorPower && n.Fleet.Any(CanSail));
                if (human is not null && rival is not null)
                {
                    // Cap the CLI preview battle to 3 ships per side so all 200+ saved vessels aren't loaded at once.
                    var keepH = human.Fleet.ToList();
                    var keepR = rival.Fleet.ToList();
                    var sampleH = keepH.Where(CanSail).Take(3).ToList();
                    var sampleR = keepR.Where(CanSail).Take(3).ToList();
                    human.Fleet.Clear(); human.Fleet.AddRange(sampleH);
                    rival.Fleet.Clear(); rival.Fleet.AddRange(sampleR);
                    var encounter = _sim.BeginFleetBattle(human, rival, _battleRules, 6000f, 42UL);
                    human.Fleet.Clear(); human.Fleet.AddRange(keepH);
                    rival.Fleet.Clear(); rival.Fleet.AddRange(keepR);
                    if (encounter is not null)
                    {
                        _battle.BattleKind = "campaign";
        _battle.StandaloneEngagement = false;
        _battle.CanSaveBattle = false;
        _battle.StartFleetBattle(encounter, _fleetOutfits);
                        _tabs.CurrentTab = _battle.GetIndex();
                        _battle.AdvanceFleetBattle(30f);
                        GD.Print($"[OpenUAD] Vanilla battle opened: {human.DisplayName} vs {rival.DisplayName} ({encounter.Fleet.Count} ships)");
                    }
                }
            }
        }
        catch (Exception ex) when (IsCampaignFileError(ex) || ex is OverflowException)
        {
            GD.PushWarning($"--load-vanilla-save {rawPath}: {ex.Message}");
            SetCampaignFileStatus($"Vanilla import failed. {ex.Message}");
        }
    }

    private void LoadVanillaTrial(SavedCampaign save, string sourcePath)
    {
        if (!_sim.IsAtTurnBoundary || _gameData is null) return;
        try
        {
            var loaded = CampaignFactory.FromSave(save, _gameData, _shipCatalog);
            if (loaded.Nations.Count(nation => nation.IsHuman) != 1)
                throw new InvalidDataException("The saved player is missing from the local game data.");
            _battleRules ??= new BattleRules(_gameData.Params, PenetrationTable.FromGameData(_gameData))
            {
                CrewLevels = CrewTrainingLevel.FromGameData(_gameData),
            };
            loaded.BattleRules = _battleRules;
            _sim = loaded;
            ConfigureBattleWeather(_sim);
            _vanillaTrial = true;
            _fleetOutfits.Clear();
            _enemyNation = null;
            _battleLog.Text = "";
            _fleetResultPanel?.Hide();
            _selectedPlace = null;
            _selectedImportedTf = null;
            _selectedProvince = null;
            _importedTaskForceCount = -1;
            _importedTurn = -1;
            _campaignChart.StartWorldView = false;
            RefreshAllViews();
            ResetMapLog($"{_sim.CurrentDate:MMMM yyyy} — Imported vanilla save {Path.GetFileName(sourcePath)} (turn {_sim.CurrentTurn}, read-only).");
            SetCampaignFileStatus($"Loaded vanilla save {Path.GetFileName(sourcePath)} (read-only) · Save creates a new {OpenUadCampaignSave.Extension}");
            HideMainMenu();
            HideLoadGameScreen();
            ShowCampaignMap();
        }
        catch (Exception ex) when (IsCampaignFileError(ex))
        {
            SetCampaignFileStatus($"Vanilla import failed. {ex.Message}");
        }
    }

    private void OpenCampaignDialog(bool save)
    {
        if (!_sim.IsAtTurnBoundary) return;
        try
        {
            string campaignsDir = ProjectSettings.GlobalizePath(CampaignDirectory);
            Directory.CreateDirectory(campaignsDir);
            _campaignFiles.ClearFilters();
            if (save)
            {
                _campaignFiles.Access = FileDialog.AccessEnum.Userdata;
                _campaignFiles.AddFilter($"*{OpenUadCampaignSave.Extension}", "OpenUAD campaigns");
                _campaignFiles.FileMode = FileDialog.FileModeEnum.SaveFile;
                _campaignFiles.Title = "Save campaign";
                _campaignFiles.CurrentDir = CampaignDirectory;
                string prefix = _demoCampaign ? CurrentDemoScenario()?.Name ?? "Demo campaign" : "Campaign";
                _campaignFiles.CurrentFile = $"{prefix} {_sim.StartYear}{OpenUadCampaignSave.Extension}";
            }
            else
            {
                _campaignFiles.Access = FileDialog.AccessEnum.Filesystem;
                if (!_demoCampaign && _gameData is not null)
                {
                    _campaignFiles.AddFilter($"*{OpenUadCampaignSave.Extension},*.bin", "OpenUAD and vanilla saves");
                    _campaignFiles.AddFilter($"*{OpenUadCampaignSave.Extension}", "OpenUAD campaigns");
                    _campaignFiles.AddFilter("*.bin", "Vanilla campaign saves");
                }
                else
                {
                    _campaignFiles.AddFilter($"*{OpenUadCampaignSave.Extension}", "OpenUAD campaigns");
                }
                _campaignFiles.FileMode = FileDialog.FileModeEnum.OpenFile;
                _campaignFiles.Title = "Load campaign";
                _campaignFiles.CurrentDir = _lastLoadDirectory is not null && Directory.Exists(_lastLoadDirectory)
                    ? _lastLoadDirectory
                    : campaignsDir;
                _campaignFiles.CurrentFile = "";
            }
            _campaignFiles.PopupCenteredRatio(0.7f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetCampaignFileStatus($"Cannot open the campaigns folder. {ex.Message}");
        }
    }

    private void SaveCampaign(string path)
    {
        if (!_sim.IsAtTurnBoundary) return;
        try
        {
            OpenUadCampaignSave.Write(ProjectSettings.GlobalizePath(path), _sim);
            SetCampaignFileStatus($"Saved {Path.GetFileName(path)}");
        }
        catch (Exception ex) when (IsCampaignFileError(ex))
        {
            SetCampaignFileStatus($"Save failed. {ex.Message}");
        }
    }

    private void LoadCampaign(string path)
    {
        if (!_sim.IsAtTurnBoundary) return;
        string fullPath = ProjectSettings.GlobalizePath(path);
        _lastLoadDirectory = Path.GetDirectoryName(fullPath);
        if (Path.GetExtension(fullPath).Equals(".bin", StringComparison.OrdinalIgnoreCase))
        {
            if (_demoCampaign || _gameData is null)
            {
                SetCampaignFileStatus("Vanilla saves require local game data.");
                return;
            }
            InspectVanillaSave(fullPath);
            return;
        }
        CampaignSimulation loaded;
        Dictionary<BattleShipSpec, OutfittedShip> outfits;
        try
        {
            loaded = OpenUadCampaignSave.Read(fullPath, _sim.Params, _battleRules);
            outfits = _demoCampaign ? new() : RestoreFleetOutfits(loaded);
            bool isImportedVanilla = IsImportedVanillaCampaign(loaded);
            if (!isImportedVanilla)
            {
                ConfigureDefaultFleetTheatre(loaded);
                ApplyTheatrePortCapacities(loaded);
            }
        }
        catch (Exception ex) when (IsCampaignFileError(ex))
        {
            SetCampaignFileStatus($"Load failed. {ex.Message}");
            return;
        }

        _sim = loaded;
        ConfigureBattleWeather(_sim);
        _vanillaTrial = IsImportedVanillaCampaign(loaded);
        _fleetOutfits.Clear();
        foreach (var (spec, outfit) in outfits) _fleetOutfits.Add(spec, outfit);
        _enemyNation = _vanillaTrial ? null : FindFleetRival(_sim);
        _battleLog.Text = "";
        _fleetResultPanel?.Hide();
        _selectedProvince = null;
        RefreshAllViews();
        ResetMapLog($"{_sim.CurrentDate:MMMM yyyy} — Loaded {Path.GetFileName(path)} (turn {_sim.CurrentTurn}).");
        SetCampaignFileStatus($"Loaded {Path.GetFileName(path)}");
        HideMainMenu();
        HideLoadGameScreen();
        ShowCampaignMap();
    }

    /// <summary>Autosaves the campaign at a turn boundary to <c>autosave.openuad</c> in the campaign folder.</summary>
    private bool TryAutosave()
    {
        if (!_sim.IsAtTurnBoundary || _sim.HasPendingFleetBattle || _sim.PendingWartimeEncounter is not null) return false;
        try
        {
            string dir = ProjectSettings.GlobalizePath(CampaignDirectory);
            Directory.CreateDirectory(dir);
            OpenUadCampaignSave.Write(Path.Combine(dir, "autosave" + OpenUadCampaignSave.Extension), _sim);
            return true;
        }
        catch (Exception ex) when (IsCampaignFileError(ex))
        {
            GD.PushWarning($"Autosave failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Autosaves the campaign and shows the main menu over the shell.</summary>
    private void ReturnToMainMenu()
    {
        if (!_sim.IsAtTurnBoundary || _sim.HasPendingFleetBattle)
        {
            SetCampaignFileStatus("Finish the turn or battle before returning to the menu.");
            return;
        }
        if (TryAutosave()) SetCampaignFileStatus($"Autosaved · Turn {_sim.CurrentTurn}");
        HideLoadGameScreen();
        BuildMainMenu();
    }

    private static bool IsImportedVanillaCampaign(CampaignSimulation campaign) =>
        campaign.ImportedTaskForces.Count > 0 || campaign.ImportedSeaAreas.Count > 0 ||
        campaign.Nations.Any(n => n.ImportedEconomy is not null || n.Fleet.Any(s => s.ImportedState is not null));

    private Dictionary<BattleShipSpec, OutfittedShip> RestoreFleetOutfits(CampaignSimulation campaign)
    {
        var outfits = new Dictionary<BattleShipSpec, OutfittedShip>(ReferenceEqualityComparer.Instance);
        foreach (var (nation, saved) in campaign.Nations.SelectMany(n => n.Fleet.Concat(n.Shipyard.Select(order => order.Ship))
            .Where(s => !s.IsSunk).Select(s => (n, s))).ToArray())
        {
            var ship = saved;
            // Imported vanilla ships and headless AI-built ships carry no prefab Blueprint.
            if (ship.Blueprint is null) continue;
            if (ship.Blueprint is not { } design || _outfitter is null ||
                !_shipCatalog.Parts.TryGetValue(design.HullPartName, out var hull) || hull.Type != "hull" ||
                _outfitter.Outfit(hull, design.TargetDisplacementTons) is not { } outfit ||
                !outfit.Fittings.Select(f => (f.MountKey, f.Part.Name))
                    .SequenceEqual(design.PlacedParts.Select(p => (p.MountKey, p.PartName))))
                throw new InvalidDataException($"Cannot rebuild the tactical outfit for {ship.Name} with the current game assets.");
            // Detection follows from the parts and technology, so it is worked out again on load. Designs saved before
            // they recorded technology stat percentages take their design year's.
            if (_shipStats is not null)
            {
                var detected = design.Tech.StatPercents.Count == 0 && _gameData is not null
                    ? design with { Tech = design.Tech with { StatPercents = TechFor(hull).StatPercents } }
                    : design;
                var spec = OutfittedDesign.WithDetection(ship.Spec, outfit, detected, _shipStats);
                // The spec is derived from the saved one, so record equality catches any field the rules now set
                // (detection, cruising, turning, acceleration).
                if (spec != ship.Spec && campaign.ReplaceShipSpec(nation, ship, spec) is { } updated)
                    ship = updated;
            }
            outfits.Add(ship.Spec, outfit);
        }
        return outfits;
    }

    private static NationState? FindFleetRival(CampaignSimulation campaign) =>
        campaign.Nations.FirstOrDefault(n => !n.IsHuman && n.Id == "germany")
        ?? campaign.Nations.FirstOrDefault(n => !n.IsHuman);

    private static bool IsCampaignFileError(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException;

    private void SetCampaignFileStatus(string message)
    {
        _campaignFileStatus.Text = message;
        _campaignFileStatus.TooltipText = message;
    }
}
