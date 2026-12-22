using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Core;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private string? _diplomacyNationId;
    private string _diplomacyMessage = "";
    private bool _rebuildingOverview;

    private static readonly string[] GovernmentNames = { "Absolute Monarchy", "Constitutional Monarchy", "Democracy" };
    private static readonly string[] PartyNames = { "Nationalists", "Right Wing", "Centre", "Left Wing", "Communists" };

    public static string GovernmentName(int government) => government switch
    {
        0 => Loc.T("overview.gov.absolute", GovernmentNames[0]),
        1 => Loc.T("overview.gov.constitutional", GovernmentNames[1]),
        2 => Loc.T("overview.gov.democracy", GovernmentNames[2]),
        _ => Loc.T("overview.unknown", "Unknown"),
    };

    public static string PartyName(int party) => party switch
    {
        0 => Loc.T("overview.party.nationalists", PartyNames[0]),
        1 => Loc.T("overview.party.right", PartyNames[1]),
        2 => Loc.T("overview.party.centre", PartyNames[2]),
        3 => Loc.T("overview.party.left", PartyNames[3]),
        4 => Loc.T("overview.party.communists", PartyNames[4]),
        _ => Loc.T("overview.unknown", "Unknown"),
    };

    /// <summary>Interactive politics, diplomacy, calls to arms and the campaign outcome card.</summary>
    private void BuildPoliticsSection(VBoxContainer list)
    {
        var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (human is null) return;

        if (_sim.Outcome is { } outcome)
        {
            var (resultCard, resultBox) = Ui.Panel(Loc.T("politics.campaignEnded", "Campaign ended"));
            resultBox.AddChild(Ui.Label(outcome.Message, 16, outcome.PlayerWon ? UiTheme.Accent : UiTheme.Danger));
            resultBox.AddChild(Ui.Label($"Turn {outcome.Turn} — {_sim.CurrentDate:MMMM yyyy}", 13, UiTheme.TextSecondary));
            resultBox.AddChild(Ui.KeyValueRow(Loc.T("politics.reason", "Reason"), outcome.Reason.ToString()));
            resultBox.AddChild(Ui.KeyValueRow(Loc.T("politics.duration", "Duration"), _sim.FormatDuration()));
            resultBox.AddChild(Ui.KeyValueRow(Loc.T("politics.cash", "Cash"), $"${Ui.Money(human.Cash)}"));
            resultBox.AddChild(Ui.KeyValueRow(Loc.T("politics.reputation", "Reputation"), $"{human.Reputation:F1}"));
            resultBox.AddChild(Ui.KeyValueRow(Loc.T("politics.shipsBuilt", "Ships built"), $"{human.ShipsBuilt}"));
            resultBox.AddChild(Ui.KeyValueRow(Loc.T("politics.shipsLost", "Ships lost"), $"{human.ShipsLost}"));
            var menu = new Button { Text = Loc.T("politics.returnMenu", "Return to main menu") };
            menu.Pressed += ReturnToMainMenu;
            resultBox.AddChild(menu);
            list.AddChild(resultCard);
        }

        foreach (var call in _sim.CallToArms.ToArray())
        {
            var ally = _sim.Nation(call.AllyId);
            var enemy = _sim.Nation(call.EnemyId);
            if (ally is null || enemy is null) continue;
            var (callCard, callBox) = Ui.Panel(Loc.T("politics.callToArms", "Call to arms"));
            callBox.AddChild(Ui.Label($"Your ally {ally.DisplayName} is at war with {enemy.DisplayName}. Join the war?",
                13, UiTheme.TextPrimary));
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 6);
            var join = new Button { Text = Loc.T("politics.joinWar", "Join war"), Disabled = !_sim.IsAtTurnBoundary };
            join.Pressed += () =>
            {
                _sim.ResolveCallToArms(call, true, out string message);
                _diplomacyMessage = message;
                RefreshAllViews();
            };
            var decline = new Button { Text = Loc.T("politics.decline", "Decline"), Disabled = !_sim.IsAtTurnBoundary };
            decline.Pressed += () =>
            {
                _sim.ResolveCallToArms(call, false, out string message);
                _diplomacyMessage = message;
                RefreshAllViews();
            };
            row.AddChild(join);
            row.AddChild(decline);
            callBox.AddChild(row);
            list.AddChild(callCard);
        }

        BuildEventDialog(list);

        var (card, content) = Ui.Panel(Loc.T("politics.diplomacy", "Diplomacy"));
        content.AddChild(Ui.KeyValueRow(Loc.T("politics.reputation", "Reputation"), $"{human.Reputation:F1}"));
        content.AddChild(Ui.KeyValueRow(Loc.T("politics.government", "Government"), GovernmentName(human.Government)));
        content.AddChild(Ui.KeyValueRow(Loc.T("politics.party", "Governing party"), PartyName(human.MainParty)));
        if (human.PartyShares.Length == PartyNames.Length)
            content.AddChild(Ui.Label(Loc.T("politics.parties", "Parties: ") + string.Join(", ", PartyNames.Select((name, i) => $"{name} {human.PartyShares[i]:P0}")),
                12, UiTheme.TextSecondary));

        var rivals = _sim.Nations.Where(n => n.Id != human.Id && n.IsMajorPower && !n.IsDisabled)
            .OrderBy(n => n.DisplayName, StringComparer.Ordinal).ToList();
        if (rivals.Count > 0)
        {
            if (_diplomacyNationId is null || rivals.All(n => n.Id != _diplomacyNationId))
                _diplomacyNationId = rivals[0].Id;
            var picker = new OptionButton { FitToLongestItem = false, ClipText = true };
            foreach (var rival in rivals)
            {
                picker.AddItem(rival.DisplayName);
                picker.SetItemMetadata(picker.ItemCount - 1, rival.Id);
                if (rival.Id == _diplomacyNationId) picker.Selected = picker.ItemCount - 1;
            }
            picker.ItemSelected += index =>
            {
                if (_rebuildingOverview) return;
                _diplomacyNationId = picker.GetItemMetadata((int)index).AsString();
                _diplomacyMessage = "";
                RebuildOverview(null);
            };
            content.AddChild(picker);
            var relation = _diplomacyNationId is { } otherId ? _sim.FindRelation(human.Id, otherId) : null;
            if (relation is null)
            {
                content.AddChild(Ui.Label(Loc.T("politics.noRelation", "No diplomatic relation."), 12, UiTheme.TextSecondary));
            }
            else
            {
                var other = _sim.Nation(_diplomacyNationId);
                bool sameOrder = relation.NationA == human.Id;
                float vp = sameOrder ? relation.VictoryPointsA : relation.VictoryPointsB;
                float enemyVp = sameOrder ? relation.VictoryPointsB : relation.VictoryPointsA;
                string status = relation.AtWar ? $"At war ({relation.WarMonths} mo)" : relation.IsAlliance ? "Allied" : "Peace";
                content.AddChild(Ui.Label($"{other?.DisplayName}: {status} — tension {relation.Tension:F0}" +
                    (relation.AtWar ? $", war score {vp:F0} vs {enemyVp:F0}" : "") +
                    (relation.PeaceOfferCooldownTurns > 0 ? $", peace cooldown {relation.PeaceOfferCooldownTurns} mo" : ""),
                    13, relation.AtWar ? UiTheme.Danger : relation.IsAlliance ? UiTheme.Accent : UiTheme.TextPrimary));

                var grid = new GridContainer { Columns = 2 };
                grid.AddThemeConstantOverride("h_separation", 6);
                grid.AddThemeConstantOverride("v_separation", 4);
                Button AddAction(string label, DiplomacyAction action)
                {
                    var button = new Button { Text = label, SizeFlagsHorizontal = SizeFlags.ExpandFill };
                    bool can = _sim.CanTakeDiplomaticAction(relation, action, out string? problem);
                    button.Disabled = !can;
                    button.TooltipText = can ? label : problem ?? "";
                    button.Pressed += () =>
                    {
                        var result = _sim.TakeDiplomaticAction(relation, action);
                        _diplomacyMessage = result.Message;
                        RefreshAllViews();
                    };
                    grid.AddChild(button);
                    return button;
                }
                AddAction(Loc.T("politics.improve", "Improve relations"), DiplomacyAction.ImproveRelations);
                AddAction(Loc.T("politics.increaseTension", "Increase tension"), DiplomacyAction.IncreaseTension);
                AddAction(Loc.T("politics.proposeAlliance", "Propose alliance"), DiplomacyAction.ProposeAlliance);
                AddAction(Loc.T("politics.cancelAlliance", "Cancel alliance"), DiplomacyAction.CancelAlliance);
                AddAction(Loc.T("politics.proposePeace", "Propose peace"), DiplomacyAction.PeaceTreaty);
                var warButton = new Button
                {
                    Text = Loc.T("politics.declareWar", "Declare war"),
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    Disabled = relation.AtWar || !_sim.IsAtTurnBoundary || human.IsDisabled,
                };
                warButton.Pressed += () =>
                {
                    _diplomacyMessage = _sim.TryDeclareWar(relation)
                        ? $"War declared on {other?.DisplayName}." : "War cannot be declared now.";
                    RefreshAllViews();
                };
                grid.AddChild(warButton);
                content.AddChild(grid);

                if (relation.AtWar && other is not null)
                {
                    BuildInvasionControls(content, human, other.Id);
                }
            }
        }
        if (_diplomacyMessage.Length > 0)
            content.AddChild(Ui.Label(_diplomacyMessage, 12, UiTheme.Accent));
        list.AddChild(card);

        var minorPowers = _sim.MinorNations.Where(m => !m.IsDissolved && m.ProvinceCount > 0 &&
                (m.HasPorts || m.WarTargetId is { Length: > 0 } ||
                 _sim.MinorAlliances.Any(a => a.Minor == m.Id && a.Major == human.Id)))
            .OrderByDescending(m => m.ProvinceCount).ThenByDescending(m => m.ProvinceIncome)
            .ThenBy(m => m.DisplayName, StringComparer.Ordinal).Take(6).ToList();
        foreach (var minor in minorPowers)
        {
            bool allied = _sim.MinorAlliances.Any(a => a.Minor == minor.Id && a.Major == human.Id);
            bool directWar = _sim.IsMinorAtWarWith(minor.Id, human.Id);
            bool hostile = _sim.IsMinorHostileTo(minor.Id, human.Id);
            var (minorCard, minorBox) = Ui.Panel(Loc.Format("politics.minorDiplomacy", $"Minor diplomacy: {minor.DisplayName}", minor.DisplayName));
            string status = allied ? Loc.T("politics.minorAlly", "Allied sphere")
                : directWar ? Loc.T("politics.minorWarStatus", "At war")
                : hostile ? Loc.T("politics.minorHostileStatus", "Hostile via its ally's war")
                : Loc.T("politics.minorPeaceStatus", "Peace");
            minorBox.AddChild(Ui.Label($"{minor.DisplayName}: {status}", 12,
                hostile ? UiTheme.Danger : allied ? UiTheme.Accent : UiTheme.TextPrimary));
            var pactPartners = _sim.MinorPactPartners(minor.Id)
                .Select(id => _sim.MinorNationById(id)?.DisplayName ?? id).Where(name => name.Length > 0).ToList();
            if (pactPartners.Count > 0)
                minorBox.AddChild(Ui.Label(Loc.Format("politics.minorPacts", "Defensive pacts: {0}",
                    string.Join(", ", pactPartners)), 11, UiTheme.TextPrimary));
            var napPartners = _sim.MinorNonAggressionPartners(minor.Id)
                .Select(id => _sim.MinorNationById(id)?.DisplayName ?? id).Where(name => name.Length > 0).ToList();
            if (napPartners.Count > 0)
                minorBox.AddChild(Ui.Label(Loc.Format("politics.minorNonAggression", "Non-aggression: {0}",
                    string.Join(", ", napPartners)), 11, UiTheme.TextPrimary));
            var tradePartners = _sim.MinorTradePartners(minor.Id)
                .Select(id => _sim.MinorNationById(id)?.DisplayName ?? id).Where(name => name.Length > 0).ToList();
            if (tradePartners.Count > 0)
                minorBox.AddChild(Ui.Label(Loc.Format("politics.minorTrade", "Trade agreement: {0}",
                    string.Join(", ", tradePartners)), 11, UiTheme.TextSecondary));
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 6);
            Button MinorButton(string label)
            {
                var button = new Button { Text = label, SizeFlagsHorizontal = SizeFlags.ExpandFill, Disabled = !_sim.IsAtTurnBoundary };
                row.AddChild(button);
                return button;
            }
            if (allied)
            {
                var cancel = MinorButton(Loc.T("politics.cancelMinorAlliance", "Cancel alliance"));
                cancel.Pressed += () =>
                {
                    _diplomacyMessage = _sim.TryCancelMinorAlliance(human, minor.Id, out string? problem)
                        ? $"Alliance with {minor.DisplayName} cancelled." : problem ?? "Cannot cancel the alliance.";
                    RefreshAllViews();
                };
            }
            else if (directWar)
            {
                var peace = MinorButton(Loc.T("politics.offerMinorPeace", "Offer peace"));
                peace.Pressed += () =>
                {
                    _diplomacyMessage = _sim.TryOfferMinorPeace(human, minor.Id, out string? problem)
                        ? $"Peace made with {minor.DisplayName}." : problem ?? "Peace cannot be made now.";
                    RefreshAllViews();
                };
            }
            else if (!hostile)
            {
                var propose = MinorButton(Loc.T("politics.proposeMinorAlliance", "Propose alliance"));
                propose.Pressed += () =>
                {
                    _diplomacyMessage = _sim.TryProposeMinorAlliance(human, minor.Id, out string? problem)
                        ? $"{minor.DisplayName} joined your sphere of influence." : problem ?? "Alliance declined.";
                    RefreshAllViews();
                };
                var declare = MinorButton(Loc.T("politics.declareWarMinor", "Declare war"));
                declare.Pressed += () =>
                {
                    _diplomacyMessage = _sim.TryDeclareWarOnMinor(human, minor.Id, out string? problem)
                        ? $"War declared on {minor.DisplayName}." : problem ?? "War cannot be declared now.";
                    RefreshAllViews();
                };
            }
            if (row.GetChildCount() > 0) minorBox.AddChild(row);
            if (hostile) BuildInvasionControls(minorBox, human, minor.Id);
            list.AddChild(minorCard);
        }
    }

    private void BuildInvasionControls(VBoxContainer content, NationState human, string enemyId)
    {
        var targets = _sim.Provinces.Where(p => p.ControllerId == enemyId).ToList();
        if (targets.Count == 0)
        {
            content.AddChild(Ui.Label(Loc.T("politics.noEnemyProvinces", "No enemy provinces to invade."), 12, UiTheme.TextSecondary));
            return;
        }
        content.AddChild(new HSeparator());
        content.AddChild(Ui.Label(Loc.T("politics.invasionSection", "Naval invasion / land offensive"), 13, UiTheme.TextPrimary));
        var picker = new OptionButton { FitToLongestItem = false, ClipText = true };
        foreach (var province in targets)
        {
            string port = province.HasPort ? ", port" : ", inland";
            picker.AddItem($"{province.Id} ({_sim.OwnerDisplayName(province.ControllerId)}){port}");
            picker.SetItemMetadata(picker.ItemCount - 1, province.Id);
        }
        content.AddChild(picker);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        var invade = new Button { Text = Loc.T("politics.startInvasion", "Start naval invasion"), SizeFlagsHorizontal = SizeFlags.ExpandFill, Disabled = !_sim.IsAtTurnBoundary };
        invade.Pressed += () =>
        {
            string provinceId = picker.GetItemMetadata(picker.Selected).AsString();
            _diplomacyMessage = _sim.TryStartNavalInvasion(human, enemyId, provinceId, out string? problem)
                ? $"Naval invasion of {provinceId} started." : problem ?? "Naval invasion cannot start.";
            RefreshAllViews();
        };
        var offensive = new Button { Text = Loc.T("politics.startOffensive", "Launch land offensive"), SizeFlagsHorizontal = SizeFlags.ExpandFill, Disabled = !_sim.IsAtTurnBoundary };
        offensive.Pressed += () =>
        {
            string provinceId = picker.GetItemMetadata(picker.Selected).AsString();
            _diplomacyMessage = _sim.TryStartProvinceBattle(human, enemyId, provinceId, out string? problem)
                ? $"Offensive into {provinceId} started." : problem ?? "An offensive cannot start.";
            RefreshAllViews();
        };
        row.AddChild(invade);
        row.AddChild(offensive);
        content.AddChild(row);
    }

    private void BuildEventDialog(VBoxContainer list)
    {
        var pending = _sim.PendingPlayerEvent;
        if (pending is null) return;
        var (card, content) = Ui.Panel(Loc.T("politics.event", "Event"));
        content.AddChild(Ui.Label(pending.Title, 15, UiTheme.Accent));
        var text = Ui.Label(pending.Text, 13, UiTheme.TextPrimary);
        text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        content.AddChild(text);
        foreach (var answer in pending.Answers)
        {
            var button = new Button { Text = answer.Text, SizeFlagsHorizontal = SizeFlags.ExpandFill, Disabled = !_sim.IsAtTurnBoundary };
            var chosen = answer;
            button.Pressed += () =>
            {
                _sim.AnswerEvent(pending.Id, chosen.Id, out string message);
                _diplomacyMessage = message;
                RefreshAllViews();
            };
            content.AddChild(button);
        }
        list.AddChild(card);
    }
}
