using System;
using System.Collections.Generic;
using System.Linq;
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
        _missionsScreen = new MissionsScreen(missions, wins, required);
        AddChild(_missionsScreen);
        ScreenFade.FadeIn(_missionsScreen);
        _missionsScreen.MissionChosen += (mission, choice) => StartMission(mission, choice);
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
    private void StartMission(MissionSpec mission, int choice)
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
            var setup = MissionBuilder.Build(_gameData, _shipCatalog, mission, choice, seed: seed);
            if (setup is null)
            {
                GD.PushWarning($"Mission '{mission.Id}' has no stageable enemy hulls.");
                return;
            }
            var conditions = MissionConditions(setup);
            var engagement = BattleResolver.Start(_battleRules, setup.PlayerFleet, setup.EnemyFleet,
                setup.DistanceMeters, seed, BattleResolver.DefaultMaxSeconds, conditions, setup.Objectives);
            ConfigureMissionBattle(engagement, setup);
            HideMissionsScreen();
            _activeMission = mission;
            _battle.BattleKind = "mission";
            _battle.BattleTitle = MissionDisplayName(mission);
            _battle.BattleMissionId = mission.Id;
            _battle.StandaloneEngagement = false;
            _battle.CanSaveBattle = true;
            _battle.StartFleetBattle(engagement, new Dictionary<BattleShipSpec, OutfittedShip>());
            EnterBattleTab();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            GD.PushWarning($"Cannot start mission '{mission.Id}': {ex.Message}");
        }
    }

    private BattleConditions? MissionConditions(MissionSetup setup)
    {
        if (_gameData is null) return null;
        var options = BattleConditionOptions.FromGameData(_gameData);
        var daytime = setup.RequiredDaytime is { Length: > 0 } day ? options.Find(BattleConditionOptions.Daytime, day) : null;
        var weather = setup.RequiredWeather is { Length: > 0 } w ? options.Find(BattleConditionOptions.Weather, w) : null;
        if (daytime is null && weather is null) return null;
        return BattleConditionOptions.Conditions(daytime, weather, null, null);
    }

    private static void ConfigureMissionBattle(FleetEngagement engagement, MissionSetup setup)
    {
        var sim = engagement.Simulation;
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

    /// <summary>Resumes a saved middle-of-battle state from user://battle-saves/.</summary>
    private void ResumeBattle(string path)
    {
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
            _battle.StartFleetBattle(engagement, new Dictionary<BattleShipSpec, OutfittedShip>());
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
