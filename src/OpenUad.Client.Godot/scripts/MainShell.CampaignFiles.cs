using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using OpenUad.Assets;
using OpenUad.Core;
using OpenUad.Core.Battle;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private string CampaignDirectory => _demoCampaign ? "user://demo-campaigns" : "user://campaigns";
    private Button _saveCampaignButton = null!;
    private Button _loadCampaignButton = null!;
    private Label _campaignFileStatus = null!;
    private FileDialog _campaignFiles = null!;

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
    }

    private void OpenCampaignDialog(bool save)
    {
        if (!_sim.IsAtTurnBoundary) return;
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
        CampaignSimulation loaded;
        Dictionary<BattleShipSpec, OutfittedShip> outfits;
        try
        {
            loaded = OpenUadCampaignSave.Read(ProjectSettings.GlobalizePath(path), _sim.Params, _battleRules);
            outfits = _demoCampaign ? new() : RestoreFleetOutfits(loaded);
            ConfigureDefaultFleetTheatre(loaded);
        }
        catch (Exception ex) when (IsCampaignFileError(ex))
        {
            SetCampaignFileStatus($"Load failed. {ex.Message}");
            return;
        }

        _sim = loaded;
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
        foreach (var ship in campaign.Nations.SelectMany(n => n.Fleet.Concat(n.Shipyard.Select(order => order.Ship))).Where(s => !s.IsSunk))
        {
            if (ship.Blueprint is not { } design || _outfitter is null ||
                !_shipCatalog.Parts.TryGetValue(design.HullPartName, out var hull) || hull.Type != "hull" ||
                _outfitter.Outfit(hull, design.TargetDisplacementTons) is not { } outfit ||
                !outfit.Fittings.Select(f => (f.MountKey, f.Part.Name))
                    .SequenceEqual(design.PlacedParts.Select(p => (p.MountKey, p.PartName))))
                throw new InvalidDataException($"Cannot rebuild the tactical outfit for {ship.Name} with the current game assets.");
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
