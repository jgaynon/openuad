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
            if (PeacefulRival() is not { } relation) return;
            relation.AtWar = true;
            _battleLog.Text = $"War declared on {_enemyNation!.DisplayName}.";
            RefreshAllViews();
        };
        AddChild(_confirmWar);

        _deploymentPanel = new VBoxContainer { Visible = false };
        parent.AddChild(_deploymentPanel);
        _deploymentHeading = new Label();
        _deploymentPanel.AddChild(_deploymentHeading);
        _deploymentInstructions = new Label();
        _deploymentPanel.AddChild(_deploymentInstructions);
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, 128),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        _deploymentPanel.AddChild(scroll);
        _deploymentShips = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(_deploymentShips);
    }

    private DiplomaticRelation? PeacefulRival()
    {
        if (!_sim.IsAtTurnBoundary || _enemyNation is null ||
            _sim.Nations.FirstOrDefault(n => n.IsHuman) is not { } player) return null;
        return _sim.Relations.Find(r => !r.AtWar &&
            ((r.NationA == player.Id && r.NationB == _enemyNation.Id) ||
             (r.NationB == player.Id && r.NationA == _enemyNation.Id)));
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
        _declareWarButton.Visible = PeacefulRival() is not null && _battleRules is not null;
        if (_declareWarButton.Visible) _declareWarButton.Text = $"Declare war on {_enemyNation!.DisplayName}";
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

    private void RefreshTurnProgress(TurnSummary? summary)
    {
        RefreshAllViews(summary);
        if (_sim.PendingWartimeEncounter is not null)
            _tabs.CurrentTab = _tabs.GetChildren().OfType<Control>().First(c => c.Name == "Fleet & Battles").GetIndex();
    }
}
