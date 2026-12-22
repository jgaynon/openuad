using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Core;
using OpenUad.Core.Battle;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private VBoxContainer _deploymentPanel = null!;
    private VBoxContainer _deploymentShips = null!;
    private Label _deploymentHeading = null!;
    private Label _deploymentInstructions = null!;
    private Button _declareWarButton = null!;
    private ConfirmationDialog _confirmWar = null!;
    private Button _peaceOfferButton = null!;
    private ConfirmationDialog _peaceDialog = null!;
    private Button _delayEncounterButton = null!;
    private Button _withdrawEncounterButton = null!;
    private Label _encounterMissionLabel = null!;
    private DiplomaticRelation? _displayedPeaceOffer;
    private WartimeEncounter? _shownEncounter;
    private readonly List<(FleetShip Ship, CheckBox Choice)> _shipChoices = new();

    private void BuildEncounterControls(VBoxContainer parent)
    {
        _declareWarButton = new Button { Visible = false };
        _declareWarButton.Pressed += () =>
        {
            if (PeacefulRival() is null) return;
            _confirmWar.DialogText = _sim.FleetTheatre is { } theatre && theatre.StationFor(_enemyNation!.Id) is { } station
                ? $"Declare war on {_enemyNation.DisplayName}? Its fleet can patrol {theatre.Map.FindPlace(station.PatrolAreaId!)!.Name} or pursue a nearby hostile patrol."
                : $"Declare war on {_enemyNation!.DisplayName}? Ready fleets can meet on the next turn.";
            _confirmWar.PopupCentered();
        };
        parent.AddChild(_declareWarButton);
        _confirmWar = new ConfirmationDialog { Title = "Declare war", OkButtonText = "Declare war" };
        _confirmWar.Confirmed += () =>
        {
            if (PeacefulRival() is not { } relation || !_sim.TryDeclareWar(relation)) return;
            _battleLog.Text = $"War declared on {_enemyNation!.DisplayName}.";
            AppendMapLog($"{_sim.CurrentDate:MMMM yyyy} — War declared on {_enemyNation!.DisplayName}.");
            RefreshAllViews();
        };
        AddChild(_confirmWar);
        BuildPeaceControls(parent);

        _deploymentPanel = new VBoxContainer { Visible = false };
        parent.AddChild(_deploymentPanel);
        _deploymentHeading = new Label();
        _deploymentPanel.AddChild(_deploymentHeading);
        _deploymentInstructions = new Label();
        _deploymentPanel.AddChild(_deploymentInstructions);
        _encounterMissionLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _deploymentPanel.AddChild(_encounterMissionLabel);
        var choiceRow = new HBoxContainer();
        choiceRow.AddThemeConstantOverride("separation", 6);
        _delayEncounterButton = new Button { Text = "Delay", TooltipText = "Postpone this battle; the enemy may reinforce." };
        _delayEncounterButton.Pressed += () =>
        {
            if (_sim.PendingWartimeEncounter is null) return;
            string message = _sim.DelayPendingEncounter();
            _battleLog.Text = message;
            AppendMapLog($"{_sim.CurrentDate:MMMM yyyy} - {message}");
            if (_sim.PendingWartimeEncounter is null) RefreshTurnProgress(_sim.ResumeInteractiveTurn());
            else RefreshAllViews();
        };
        _withdrawEncounterButton = new Button { Text = "Withdraw", TooltipText = "Avoid battle; the fleet returns home and loses war score." };
        _withdrawEncounterButton.Pressed += () =>
        {
            if (_sim.PendingWartimeEncounter is null) return;
            string message = _sim.WithdrawPendingEncounter();
            _battleLog.Text = message;
            AppendMapLog($"{_sim.CurrentDate:MMMM yyyy} - {message}");
            RefreshTurnProgress(_sim.ResumeInteractiveTurn());
        };
        choiceRow.AddChild(_delayEncounterButton);
        choiceRow.AddChild(_withdrawEncounterButton);
        _deploymentPanel.AddChild(choiceRow);
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, 128),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        _deploymentPanel.AddChild(scroll);
        _deploymentShips = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(_deploymentShips);
    }

    private void BuildPeaceControls(VBoxContainer parent)
    {
        _peaceOfferButton = new Button { Text = "Review peace offer", Visible = false };
        parent.AddChild(_peaceOfferButton);
        _peaceDialog = new ConfirmationDialog { Title = "Peace offer", OkButtonText = "Accept peace", CancelButtonText = "Decide later" };
        _peaceDialog.AddButton("Decline offer", false, "decline");
        _peaceDialog.AddButton("Accept with reparations", false, "reparations");
        _peaceDialog.Confirmed += () => ResolvePeace(accept: true);
        _peaceDialog.CustomAction += action =>
        {
            if (action == "decline") ResolvePeace(accept: false);
            else if (action == "reparations") ResolvePeace(accept: true, demandReparations: true);
        };
        _peaceDialog.Canceled += () => _displayedPeaceOffer = null;
        AddChild(_peaceDialog);
        _peaceOfferButton.Pressed += () =>
        {
            var relation = FindPeaceOffer();
            if (relation is null) return;
            _displayedPeaceOffer = relation;
            string reason = _sim.GetPeaceOffer(relation) switch
            {
                PeaceTriggerReason.DecisiveVictory => "One side has a decisive lead in war points.",
                PeaceTriggerReason.ProlongedWar => "Both sides have accumulated enough war points to seek peace.",
                _ => "One side has lost its fleet.",
            };
            bool reparations = _sim.CanDemandReparations(relation, out _);
            _peaceDialog.DialogText = $"{reason}\nEnd the war with {PeaceCounterpart(relation)}? Both sides will lift their blockades." +
                (reparations ? "\nYour war score allows you to demand reparations (a share of cash and a province)." : "");
            _peaceDialog.PopupCentered();
        };
    }

    private DiplomaticRelation? FindPeaceOffer() =>
        _sim.IsAtTurnBoundary ? _sim.Relations.Find(relation => _sim.GetPeaceOffer(relation) != PeaceTriggerReason.None) : null;

    private string PeaceCounterpart(DiplomaticRelation relation)
    {
        var first = _sim.Nations.Find(nation => nation.Id == relation.NationA)!;
        return first.IsHuman ? _sim.Nations.Find(nation => nation.Id == relation.NationB)!.DisplayName : first.DisplayName;
    }

    private void ResolvePeace(bool accept, bool demandReparations = false)
    {
        var relation = _displayedPeaceOffer;
        _displayedPeaceOffer = null;
        _peaceDialog.Hide();
        if (relation is null || !_sim.TryResolvePeaceOffer(relation, accept, out int cooldown, demandReparations)) return;
        string opponent = PeaceCounterpart(relation);
        _battleLog.Text = accept
            ? (demandReparations ? $"Peace agreed with {opponent}; reparations received." : $"Peace agreed with {opponent}.")
            : $"Peace offer from {opponent} declined. Cooldown - {TravelTime(cooldown)}.";
        AppendMapLog($"{_sim.CurrentDate:MMMM yyyy} - {_battleLog.Text}");
        RefreshAllViews();
    }

    private DiplomaticRelation? PeacefulRival()
    {
        if (!_sim.IsAtTurnBoundary || _enemyNation is null ||
            _sim.Nations.FirstOrDefault(n => n.IsHuman) is not { } player) return null;
        return _sim.Relations.Find(r => !r.AtWar &&
            ((r.NationA == player.Id && r.NationB == _enemyNation.Id) ||
             (r.NationB == player.Id && r.NationA == _enemyNation.Id)));
    }

    /// <summary>
    /// <c>--campaign-battle SECONDS</c> declares war on the rival, sends the fleet on patrol, plays turns until the fleets meet, deploys every ready
    /// ship and opens the tactical battle at that battle time. With <c>--campaign-battle-finish</c> it then resolves the
    /// battle and returns to the fleet tab, so the result written back to the campaign can be captured.
    /// </summary>
    private void StartCampaignBattleFromCli()
    {
        if (CliValue("--campaign-battle") is not { } value || _battle is null) return;
        float seconds = float.TryParse(value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float s) && float.IsFinite(s) ? s : 0f;
        // --battle-type ID draws only that campaign battle type, such as a convoy, so its battle can be captured.
        if (CliValue("--battle-type") is { } typeId && _sim.BattleTypes is { } types)
            _sim.BattleTypes = types.Where(t => t.Id == typeId).ToArray();
        if (PeacefulRival() is { } relation) _sim.TryDeclareWar(relation);
        for (int turn = 0; turn < 24 && _sim.PendingWartimeEncounter is null && _sim.IsAtTurnBoundary; turn++)
        {
            // Send the fleet out on patrol whenever it can go, as the player would with the Patrol button.
            SetFleetOrder(FleetOrder.Patrol);
            RefreshTurnProgress(_sim.BeginInteractiveTurn());
        }
        if (_sim.PendingWartimeEncounter is not { } offer)
        {
            GD.PushWarning("--campaign-battle: the fleets did not meet within two years.");
            return;
        }
        GD.Print($"[OpenUAD] Campaign battle on turn {_sim.CurrentTurn}: {offer.AvailableShips.Count} ships against " +
            $"{offer.OpposingShips.Count} of {offer.Opponent.DisplayName}");
        RefreshEncounterControls();
        OnTacticalBattlePressed();
        // --lay-smoke orders the player's smoke screen as the battle opens.
        if (OS.GetCmdlineUserArgs().Contains("--lay-smoke")) _battle.OrderSmoke();
        // --line-formation puts the player's divisions in line abreast as the battle opens.
        if (OS.GetCmdlineUserArgs().Contains("--line-formation")) _battle.OrderLineFormation();
        // --split-off splits the commanded ship off into a division of its own as the battle opens.
        if (OS.GetCmdlineUserArgs().Contains("--split-off")) _battle.OrderSplitOff();
        // --retreat orders the commanded ship's division to retreat as the battle opens.
        if (OS.GetCmdlineUserArgs().Contains("--retreat")) _battle.OrderRetreat();
        _battle.AdvanceFleetBattle(seconds);
        if (!OS.GetCmdlineUserArgs().Contains("--campaign-battle-finish")) return;
        _battle.FinishFleetBattle();
        GD.Print($"[OpenUAD] {_battleLog.Text.Replace('\n', ' ')}");
    }

    private void RefreshEncounterControls()
    {
        var offer = _sim.PendingWartimeEncounter;
        if (!ReferenceEquals(offer, _shownEncounter))
        {
            _shownEncounter = offer;
            foreach (var (_, choice) in _shipChoices)
            {
                _deploymentShips.RemoveChild(choice);
                choice.QueueFree();
            }
            _shipChoices.Clear();
            if (offer is not null)
            {
                _deploymentHeading.Text = $"Wartime encounter with {offer.Opponent.DisplayName}";
                if (_sim.FleetTheatre is { } theatre && theatre.StationFor(offer.Player.Id)?.LocationId is { } location)
                    _deploymentHeading.Text += $" · {theatre.Map.FindPlace(location)!.Name}";
                int opposingCount = offer.OpposingShips.Count;
                string shipCount = opposingCount == 1 ? "1 opposing ship" : $"{opposingCount} opposing ships";
                _deploymentInstructions.Text = $"{shipCount}. Select ships to deploy.";
                if (offer.MissionTitle.Length > 0)
                    _deploymentHeading.Text = offer.MissionTitle + " - " + offer.Opponent.DisplayName;
                _encounterMissionLabel.Text = offer.MissionText;
                _encounterMissionLabel.Visible = offer.MissionText.Length > 0;
                foreach (var ship in offer.AvailableShips)
                {
                    var choice = new CheckBox { Text = $"{ship.Name} · {ship.Condition:P0} ready", ButtonPressed = true };
                    choice.Toggled += _ => RefreshBattleButtons();
                    _deploymentShips.AddChild(choice);
                    _shipChoices.Add((ship, choice));
                }
            }
        }
        _deploymentPanel.Visible = offer is not null;
        if (_delayEncounterButton is not null)
        {
            _delayEncounterButton.Visible = offer is not null;
            _withdrawEncounterButton.Visible = offer is not null;
            _delayEncounterButton.Disabled = offer is null || !offer.CanDelay;
            _withdrawEncounterButton.Disabled = offer is null || !offer.CanWithdraw;
            _delayEncounterButton.TooltipText = offer is { CanDelay: false } && offer.BattleType is not null
                ? "The enemy battle type allows no delay." : "Postpone this battle; the enemy may reinforce.";
            _withdrawEncounterButton.TooltipText = offer is { CanWithdraw: false } && offer.BattleType is not null
                ? "The enemy battle type allows no withdrawal." : "Avoid battle; the fleet returns home and loses war score.";
        }
        if (offer is null && _encounterMissionLabel is not null) _encounterMissionLabel.Visible = false;
        _declareWarButton.Visible = PeacefulRival() is not null && _battleRules is not null;
        if (_declareWarButton.Visible) _declareWarButton.Text = $"Declare war on {_enemyNation!.DisplayName}";
        _peaceOfferButton.Visible = FindPeaceOffer() is not null;
        RefreshBattleButtons();
    }

    private FleetShip[] SelectedDeployment() =>
        _shipChoices.Where(entry => entry.Choice.ButtonPressed).Select(entry => entry.Ship).ToArray();

    private void RefreshBattleButtons()
    {
        static bool HasReadyShip(NationState? nation) => nation?.Fleet.Any(s => !s.IsSunk && s.Condition > 0f) == true;
        bool hasEncounter = _sim.PendingWartimeEncounter is not null;
        bool canFight = hasEncounter
            ? !_sim.HasPendingFleetBattle && _shipChoices.Any(entry => entry.Choice.ButtonPressed)
            : _sim.IsAtTurnBoundary && _battleRules is not null && HasReadyShip(_enemyNation) &&
                HasReadyShip(_sim.Nations.FirstOrDefault(n => n.IsHuman));
        _fightButton.Disabled = !canFight;
        _tacticalButton.Disabled = !canFight || _battle is null;
        _fightButton.Visible = hasEncounter || _sim.FleetTheatre is null;
        _tacticalButton.Visible = !_demoCampaign && _fightButton.Visible;
    }

    private void FinishWartimeEncounter(WartimeEncounter offer, FleetBattleResult result)
    {
        ShowFleetResult(result, offer.Player, offer.Opponent);
        RefreshTurnProgress(_sim.ResumeInteractiveTurn());
    }

    private void AppendTurnSummaryEvents(TurnSummary summary)
    {
        string period = new DateTime(summary.Year, summary.Month, 1).ToString("MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var (nationA, nationB, reason) in summary.PeaceTriggers)
            AppendMapLog("Diplomacy", period, $"Peace between {NationName(nationA)} and {NationName(nationB)} ({reason}).", true);
        foreach (var (attacker, defender, result) in summary.Battles)
        {
            string winner = result.Winner < 0 ? "draw" : result.Winner == 0 ? NationName(attacker) : NationName(defender);
            int sunk = result.Sunk.Count();
            AppendMapLog("Battle", period,
                $"{NationName(attacker)} vs {NationName(defender)}: {winner}{(result.Winner < 0 ? "" : " wins")}, {sunk} ship(s) sunk ({result.Duration / 60f:F0} min).", true);
        }
        foreach (string report in summary.Reports)
            AppendMapLog($"{period} - {report}");
        var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        var snapshot = human is null ? null : summary.Nations.FirstOrDefault(n => n.NationId == human.Id);
        if (snapshot is null) return;
        if (_lastPlayerSnapshot is { } previous)
        {
            double delta = snapshot.Cash - previous.Cash;
            AppendMapLog("Economy", period,
                $"Treasury ${snapshot.Cash:N0} ({delta:+#,##0;-#,##0;0} this turn), net {snapshot.NetIncome:+#,##0;-#,##0;0}/mo.");
        }
        else
        {
            AppendMapLog("Economy", period, $"Treasury ${snapshot.Cash:N0}, net {snapshot.NetIncome:+#,##0;-#,##0;0}/mo.");
        }
        foreach (string tech in snapshot.CompletedTechs)
        {
            string name = "";
            if (_gameData?.GetTable("technologies") is { } table && table.Rows.TryGetValue(tech, out var row))
                name = row.GetValueOrDefault("nameUi", "").Trim();
            if (name.StartsWith("$")) name = "";
            AppendMapLog("Research", period, $"Research completed: {(name.Length > 0 ? name : tech)}.", true);
        }
        _lastPlayerSnapshot = snapshot;
    }

    private void RefreshTurnProgress(TurnSummary? summary)
    {
        if (summary is not null) AppendTurnSummaryEvents(summary);
        RefreshAllViews(summary);
        if (_sim.PendingWartimeEncounter is not null || FindPeaceOffer() is not null)
            _tabs.CurrentTab = _tabs.GetChildren().OfType<Control>().First(c => c.Name == "Fleet & Battles").GetIndex();
        // Autosave after each finished turn in interactive play, so Continue picks up where the player left off.
        if (_autoSaveEnabled && _sim.IsAtTurnBoundary && _sim.PendingWartimeEncounter is null && TryAutosave())
            SetCampaignFileStatus($"Autosaved · Turn {_sim.CurrentTurn}");
        if (_sim.Outcome is { } outcome)
        {
            SetCampaignFileStatus($"Campaign ended: {outcome.Message}");
            SelectTab("Campaign Overview");
        }
    }
}
