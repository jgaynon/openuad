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
    private bool _vanillaTrial;

    private void BuildCampaignFileControls(VBoxContainer root)
    {
        var row = new HBoxContainer();
        root.AddChild(row);
        _saveCampaignButton = new Button { Text = "Save campaign" };
        _loadCampaignButton = new Button { Text = "Load campaign" };
        _campaignFileStatus = new Label
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        row.AddChild(_saveCampaignButton);
        row.AddChild(_loadCampaignButton);
        if (_demoCampaign) BuildDemoScenarioMenu(row);
        BuildNewCampaignControls(row);
        row.AddChild(_campaignFileStatus);

        _campaignFiles = new FileDialog { Access = FileDialog.AccessEnum.Userdata };
        _campaignFiles.AddFilter($"*{OpenUadCampaignSave.Extension}", "OpenUAD campaigns");
        AddChild(_campaignFiles);
        _saveCampaignButton.Pressed += () => OpenCampaignDialog(save: true);
        _loadCampaignButton.Pressed += () => OpenCampaignDialog(save: false);
        _campaignFiles.FileSelected += path =>
        {
            if (_campaignFiles.FileMode == FileDialog.FileModeEnum.SaveFile) SaveCampaign(path);
            else LoadCampaign(path);
        };

        var inspect = new Button { Text = "Inspect vanilla save" };
        row.AddChild(inspect);
        row.MoveChild(inspect, _campaignFileStatus.GetIndex());
        var vanillaFiles = new FileDialog { Access = FileDialog.AccessEnum.Filesystem,
            FileMode = FileDialog.FileModeEnum.OpenFile, Title = "Open a vanilla save for inspection" };
        vanillaFiles.AddFilter("*.bin", "Vanilla campaign saves");
        AddChild(vanillaFiles);
        inspect.Pressed += () => vanillaFiles.PopupCenteredRatio(0.7f);
        vanillaFiles.FileSelected += InspectVanillaSave;
    }

    private void InspectVanillaSave(string path)
    {
        try
        {
            var decoded = UadSaveReader.ReadFile(ProjectSettings.GlobalizePath(path));
            if (decoded.CampaignVersion != 53 || decoded.StartYear is null || decoded.CurrentTurn is null)
                throw new InvalidDataException("This preview supports vanilla campaign save schema 53.");
            var save = CampaignSave.Read(decoded);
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
            bool canLoad = _gameData is not null && _sim.IsAtTurnBoundary &&
                save.HumanPlayerId is not null && save.Difficulty.HasValue && save.Turn >= 0 &&
                save.CreateOwnFleet == false && save.CampaignCompleted == false;
            text.Append(canLoad
                ? "Load replaces the current session with a test import. The original save is read-only. Turn outcomes can differ from vanilla."
                : "Read-only preview. The current campaign is still active.");
            var dialog = new AcceptDialog { Title = $"Vanilla save · {Path.GetFileName(path)}", DialogText = text.ToString() };
            AddChild(dialog);
            if (canLoad)
            {
                dialog.AddButton("Load test campaign", false, "load");
                dialog.CustomAction += action =>
                {
                    if (action != "load") return;
                    dialog.QueueFree();
                    LoadVanillaTrial(save);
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

    private void LoadVanillaTrial(SavedCampaign save)
    {
        if (!_sim.IsAtTurnBoundary || _gameData is null) return;
        try
        {
            var loaded = CampaignFactory.FromSave(save, _gameData, _shipCatalog);
            if (loaded.Nations.Count(nation => nation.IsHuman) != 1)
                throw new InvalidDataException("The saved player is missing from the local game data.");
            _sim = loaded;
            ConfigureBattleWeather(_sim);
            _vanillaTrial = true;
            _fleetOutfits.Clear();
            _enemyNation = null;
            _battleLog.Text = "";
            RefreshAllViews();
            SetCampaignFileStatus("Vanilla test import · Experimental turn outcomes");
        }
        catch (Exception ex) when (IsCampaignFileError(ex))
        {
            SetCampaignFileStatus($"Vanilla import failed. {ex.Message}");
        }
    }

    private void OpenCampaignDialog(bool save)
    {
        if (!_sim.IsAtTurnBoundary || (save && _vanillaTrial)) return;
        try
        {
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(CampaignDirectory));
            _campaignFiles.FileMode = save ? FileDialog.FileModeEnum.SaveFile : FileDialog.FileModeEnum.OpenFile;
            _campaignFiles.Title = save ? "Save campaign" : "Load campaign";
            _campaignFiles.CurrentDir = CampaignDirectory;
            string prefix = _demoCampaign ? CurrentDemoScenario()?.Name ?? "Demo campaign" : "Campaign";
            _campaignFiles.CurrentFile = save ? $"{prefix} {_sim.StartYear}{OpenUadCampaignSave.Extension}" : "";
            _campaignFiles.PopupCenteredRatio(0.7f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetCampaignFileStatus($"Cannot open the campaigns folder. {ex.Message}");
        }
    }

    private void SaveCampaign(string path)
    {
        if (!_sim.IsAtTurnBoundary || _vanillaTrial) return;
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
        CampaignSimulation loaded;
        Dictionary<BattleShipSpec, OutfittedShip> outfits;
        try
        {
            loaded = OpenUadCampaignSave.Read(ProjectSettings.GlobalizePath(path), _sim.Params, _battleRules);
            outfits = _demoCampaign ? new() : RestoreFleetOutfits(loaded);
            ConfigureDefaultFleetTheatre(loaded);
            ApplyTheatrePortCapacities(loaded);
        }
        catch (Exception ex) when (IsCampaignFileError(ex))
        {
            SetCampaignFileStatus($"Load failed. {ex.Message}");
            return;
        }

        _sim = loaded;
        ConfigureBattleWeather(_sim);
        _vanillaTrial = false;
        _fleetOutfits.Clear();
        foreach (var (spec, outfit) in outfits) _fleetOutfits.Add(spec, outfit);
        _enemyNation = FindFleetRival(_sim);
        _battleLog.Text = "";
        RefreshAllViews();
        SetCampaignFileStatus($"Loaded {Path.GetFileName(path)}");
    }

    private Dictionary<BattleShipSpec, OutfittedShip> RestoreFleetOutfits(CampaignSimulation campaign)
    {
        var outfits = new Dictionary<BattleShipSpec, OutfittedShip>(ReferenceEqualityComparer.Instance);
        foreach (var (nation, saved) in campaign.Nations.SelectMany(n => n.Fleet.Concat(n.Shipyard.Select(order => order.Ship))
            .Where(s => !s.IsSunk).Select(s => (n, s))).ToArray())
        {
            var ship = saved;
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
