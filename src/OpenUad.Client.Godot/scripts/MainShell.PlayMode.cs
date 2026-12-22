using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;
using OpenUad.Assets;
using OpenUad.Core;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private MissionsScreen? _missionsScreen;
    private MissionSpec? _activeMission;

    private static string MissionProgressPath => ProjectSettings.GlobalizePath("user://missions.json");

    private void ShowMissionsScreen()
    {
        HideMainMenu();
        HideLoadGameScreen();
        if (_missionsScreen is not null)
        {
            _missionsScreen.QueueFree();
            _missionsScreen = null;
        }
        var missions = P1Catalogs.Missions(_gameData);
        var wins = MissionProgressStore.Load(MissionProgressPath);
        int required = _gameData?.Params.GetInt("new_game_missions_won", 3) ?? 3;
        _missionsScreen = new MissionsScreen(missions, wins, required, _gameData, _shipCatalog);
        AddChild(_missionsScreen);
        ScreenFade.FadeIn(_missionsScreen);
        _missionsScreen.MissionLoadoutChosen += (mission, choice, choices) => StartMission(mission, choice, choices);
        _missionsScreen.BattleChosen += ResumeBattle;
        _missionsScreen.BackPressed += () =>
        {
            HideMissionsScreen();
            BuildMainMenu();
        };
    }

    private void HideMissionsScreen()
    {
        if (_missionsScreen is null) return;
        _missionsScreen.QueueFree();
        _missionsScreen = null;
    }

    private static string MissionDisplayName(MissionSpec mission) => mission.Name;

    /// <summary>Starts a scripted mission battle from missions.csv.</summary>
    private void StartMission(MissionSpec mission, int choice, IReadOnlyList<MissionShipChoice>? playerChoices = null)
    {
        if (_battle is null || _gameData is null || _shipCatalog is null || _battleRules is null)
        {
            GD.PushWarning("Missions need the game's data files and a built battle view.");
            return;
        }
        try
        {
            ulong seed = 1900UL;
            foreach (char c in mission.Id) seed = seed * 131UL + c;
            var difficulty = _missionsScreen?.SelectedDifficulty ?? CampaignDifficulty.Normal;
            MissionSetup? setup;
            if (playerChoices is { Count: > 0 })
            {
                setup = MissionBuilder.BuildWithPlayerChoices(_gameData, _shipCatalog, mission, playerChoices,
                    out double playerCost, out string? loadoutProblem, choice, seed: seed, difficulty: difficulty);
                if (setup is null)
                {
                    GD.PushWarning($"Mission '{mission.Id}' cannot start: {loadoutProblem ?? "no stageable enemy hulls"}");
                    return;
                }
                GD.Print($"[OpenUAD] Mission {mission.Id} fleet cost ${playerCost:N0}");
            }
            else
            {
                setup = MissionBuilder.Build(_gameData, _shipCatalog, mission, choice, seed: seed, difficulty: difficulty);
                if (setup is null)
                {
                    GD.PushWarning($"Mission '{mission.Id}' has no stageable enemy hulls.");
                    return;
                }
            }
            var conditions = MissionConditions(setup);
            float missionSpread = mission.Spread > 0f ? Math.Clamp(mission.Spread / 500f, 0.5f, 2f) : 1f;
            var engagement = BattleResolver.Start(_battleRules, setup.PlayerFleet, setup.EnemyFleet,
                setup.DistanceMeters, seed, BattleResolver.DefaultMaxSeconds, conditions, setup.Objectives,
                400f * missionSpread, 400f * missionSpread);
            ConfigureMissionBattle(engagement, setup);
            HideMissionsScreen();
            _activeMission = mission;
            _battle.BattleKind = "mission";
            _battle.BattleTitle = MissionDisplayName(mission);
            _battle.BattleMissionId = mission.Id;
            _battle.StandaloneEngagement = false;
            _battle.CanSaveBattle = true;
            _battle.CampaignSaveCallback = null;
            _battle.StartFleetBattle(engagement, new Dictionary<BattleShipSpec, OutfittedShip>(),
                setup.PlayerFlag, setup.EnemyFlag,
                FlagGovernmentForToken(setup.PlayerFlag, setup.PlayerNation),
                FlagGovernmentForToken(setup.EnemyFlag, setup.EnemyNation));
            EnterBattleTab();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            GD.PushWarning($"Cannot start mission '{mission.Id}': {ex.Message}");
        }
    }

    /// <summary>Resolves the campaign nation's government tag for a mission flag token when it matches a nation.</summary>
    private string? FlagGovernmentForToken(string? token, string? fallbackNationId = null)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        string key = token.Trim();
        var nation = _sim?.Nations.FirstOrDefault(n =>
            string.Equals(n.Id, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(n.DisplayName, key, StringComparison.OrdinalIgnoreCase));
        if (nation is null && !string.IsNullOrWhiteSpace(fallbackNationId))
            nation = _sim?.Nations.FirstOrDefault(n =>
                string.Equals(n.Id, fallbackNationId, StringComparison.OrdinalIgnoreCase));
        return nation is null ? null : MissionFlags.GovernmentTag(nation.Government, nation.MainParty);
    }

    private BattleConditions? MissionConditions(MissionSetup setup) =>
        MissionBuilder.Conditions(setup, _gameData);

    private static void ConfigureMissionBattle(FleetEngagement engagement, MissionSetup setup)
    {
        var sim = engagement.Simulation;
        MissionBuilder.ApplyDeployment(engagement, setup);
        if (setup.EnemyHoldsPosition || setup.PlayerHoldsPosition)
        {
            foreach (var ship in sim.Ships)
            {
                int side = ship.Spec.Side;
                if ((side == 1 && setup.EnemyHoldsPosition) || (side == 0 && setup.PlayerHoldsPosition))
                {
                    ship.OrderedSpeedKnots = 0f;
                    ship.ManualHelm = true;
                }
            }
        }
        if (setup.NoRetreat) sim.GeneralRetreatAllowed = false;
        if (setup.EnemyRunsAway)
            foreach (var division in sim.Divisions.Where(d => d.Side == 1)) sim.Retreat(division, true);
        bool Applies(string? side, int shipSide) => side == "both" || (shipSide == 0 && side == "player") || (shipSide == 1 && side == "enemy");
        foreach (var ship in sim.Ships)
        {
            if (Applies(setup.DontShoot, ship.Spec.Side) || Applies(setup.DontShootGuns, ship.Spec.Side)) ship.HoldFire = true;
            if (Applies(setup.DontShoot, ship.Spec.Side) || Applies(setup.DontShootTorpedoes, ship.Spec.Side)) ship.HoldTorpedoes = true;
        }
    }

    private void EnterBattleTab()
    {
        if (_battle is null) return;
        _tabs.CurrentTab = _battle.GetIndex();
        for (int i = 0; i < _tabs.GetTabCount(); i++)
            if (i != _battle.GetIndex()) _tabs.SetTabDisabled(i, true);
        RefreshChrome();
    }

    private void LeaveBattleTab()
    {
        for (int i = 0; i < _tabs.GetTabCount(); i++) _tabs.SetTabDisabled(i, false);
        RefreshChrome();
    }

    /// <summary>Saves the in-progress campaign battle (pending encounter, turn and tactical state) into user://battle-saves/.</summary>
    private string? SaveCampaignBattle()
    {
        if (!_sim.HasPendingFleetBattle) return null;
        try
        {
            string dir = BattleSaveStore.DirectoryPath;
            System.IO.Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string path = Path.Combine(dir, $"campaign-turn{_sim.CurrentTurn}-{stamp}{OpenUadCampaignSave.Extension}");
            for (int n = 2; File.Exists(path); n++)
                path = Path.Combine(dir, $"campaign-turn{_sim.CurrentTurn}-{stamp}-{n}{OpenUadCampaignSave.Extension}");
            OpenUadCampaignSave.WriteBattle(path, _sim);
            return path;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            GD.PushWarning($"Cannot save campaign battle: {ex.Message}");
            return null;
        }
    }

    private void ResumeCampaignBattle(string path)
    {
        if (_battle is null || _battleRules is null || _gameData is null) return;
        CampaignSimulation loaded;
        Dictionary<BattleShipSpec, OutfittedShip> outfits;
        try
        {
            loaded = OpenUadCampaignSave.Read(path, _sim.Params, _battleRules);
            outfits = _demoCampaign ? new() : RestoreFleetOutfits(loaded);
            if (!IsImportedVanillaCampaign(loaded))
            {
                ConfigureDefaultFleetTheatre(loaded);
                ApplyTheatrePortCapacities(loaded);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException)
        {
            GD.PushWarning($"Cannot resume campaign battle '{path}': {ex.Message}");
            return;
        }
        if (!loaded.HasPendingFleetBattle || loaded.PendingBattleEngagement is not { } engagement)
        {
            GD.PushWarning($"Campaign battle save '{path}' has no pending tactical battle.");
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
        HideMissionsScreen();
        _activeMission = null;
        _battle.BattleKind = "campaign";
        _battle.BattleTitle = "";
        _battle.BattleMissionId = null;
        _battle.StandaloneEngagement = false;
        _battle.CanSaveBattle = true;
        _battle.CampaignSaveCallback = SaveCampaignBattle;
        _battle.StartFleetBattle(engagement, new Dictionary<BattleShipSpec, OutfittedShip>(outfits, ReferenceEqualityComparer.Instance));
        EnterBattleTab();
    }

    /// <summary>Resumes a saved middle-of-battle state from user://battle-saves/.</summary>
    private void ResumeBattle(string path)
    {
        if (Path.GetExtension(path).Equals(OpenUadCampaignSave.Extension, StringComparison.OrdinalIgnoreCase))
        {
            ResumeCampaignBattle(path);
            return;
        }
        if (_battle is null || _battleRules is null) return;
        var state = BattleSaveStore.Load(path);
        if (state is null)
        {
            GD.PushWarning($"Saved battle '{path}' could not be loaded.");
            return;
        }
        try
        {
            var engagement = FleetEngagement.Restore(_battleRules, state);
            HideMissionsScreen();
            if (state.Kind == "mission" && state.MissionId is { Length: > 0 } id)
                _activeMission = P1Catalogs.Missions(_gameData).FirstOrDefault(m => m.Id == id);
            else _activeMission = null;
            _battle.BattleKind = state.Kind;
            _battle.BattleTitle = state.Title;
            _battle.BattleMissionId = state.MissionId;
            _battle.StandaloneEngagement = state.Kind == "skirmish";
            _battle.CanSaveBattle = true;
            _battle.CampaignSaveCallback = null;
            string? savedPlayerFlag = _activeMission is { } savedMission ? MissionBuilder.PlayerFlagFor(savedMission) : null;
            string? savedEnemyFlag = _activeMission is { } savedEnemyMission ? MissionBuilder.EnemyFlagFor(savedEnemyMission) : null;
            _battle.StartFleetBattle(engagement, new Dictionary<BattleShipSpec, OutfittedShip>(),
                savedPlayerFlag, savedEnemyFlag,
                FlagGovernmentForToken(savedPlayerFlag), FlagGovernmentForToken(savedEnemyFlag));
            EnterBattleTab();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or InvalidOperationException)
        {
            GD.PushWarning($"Cannot resume saved battle '{path}': {ex.Message}");
        }
    }

    private void FinishMissionBattle(FleetEngagement engagement)
    {
        var mission = _activeMission;
        _activeMission = null;
        bool won = engagement.Result?.Winner == 0;
        if (_battle is not null) _battle.LeaveFleetBattle();
        LeaveBattleTab();
        if (mission is not null)
        {
            if (won)
            {
                bool first = MissionProgressStore.RecordWin(MissionProgressPath, mission.Id);
                AppendMapLog($"{_sim.CurrentDate:MMMM yyyy} - Mission '{mission.Name}' won" + (first ? "." : " again."));
            }
            else AppendMapLog($"{_sim.CurrentDate:MMMM yyyy} - Mission '{mission.Name}' ended in defeat.");
        }
        ShowMissionsScreen();
    }
}
