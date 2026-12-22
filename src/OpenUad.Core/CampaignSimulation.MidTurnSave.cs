using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;

namespace OpenUad.Core;

/// <summary>State of an in-progress campaign turn needed to resume from inside a pending battle or encounter.</summary>
public sealed class CampaignMidTurnSave
{
    public CampaignTurnSave Turn { get; set; } = new();
    public CampaignEncounterSave? Encounter { get; set; }
    public BattleSaveState? PendingBattle { get; set; }
    public string? PendingBattleFirstId { get; set; }
    public string? PendingBattleSecondId { get; set; }
}

public sealed class CampaignTurnSave
{
    public bool Interactive { get; set; }
    public int NextRelation { get; set; }
    public NationTurnSnapshot[] Snapshots { get; set; } = Array.Empty<NationTurnSnapshot>();
    public CampaignBattleRecord[] Battles { get; set; } = Array.Empty<CampaignBattleRecord>();
    public string[] Reports { get; set; } = Array.Empty<string>();
}

public sealed record CampaignBattleRecord(string AttackerId, string DefenderId, FleetBattleResult Result);

public sealed class CampaignEncounterSave
{
    public string PlayerId { get; set; } = "";
    public string OpponentId { get; set; } = "";
    public string[] AvailableShipNames { get; set; } = Array.Empty<string>();
    public string[] OpposingShipNames { get; set; } = Array.Empty<string>();
    public string? AttackerId { get; set; }
    public float Range { get; set; }
    public ulong Seed { get; set; }
    public string MissionTitle { get; set; } = "";
    public string MissionText { get; set; } = "";
    public bool CanDelay { get; set; } = true;
    public bool CanWithdraw { get; set; } = true;
    public float EscalationChance { get; set; }
    public float WithdrawChance { get; set; }
    public int DelayedCount { get; set; }
    public bool Escalated { get; set; }
    public CampaignBattleType? BattleType { get; set; }
}

public sealed partial class CampaignSimulation
{
    /// <summary>The tactical battle awaiting completion, if one was started; null otherwise.</summary>
    public FleetEngagement? PendingBattleEngagement => _pendingBattle?.Engagement;

    /// <summary>Captures the in-progress turn, pending encounter and tactical battle for mid-battle saves.</summary>
    internal CampaignMidTurnSave? CaptureMidTurnState()
    {
        if (_turn is null && _encounter is null && _pendingBattle is null) return null;
        var save = new CampaignMidTurnSave();
        if (_turn is { } turn)
        {
            save.Turn = new CampaignTurnSave
            {
                Interactive = turn.Interactive, NextRelation = turn.NextRelation,
                Snapshots = turn.Snapshots.ToArray(),
                Battles = turn.Battles.Select(b => new CampaignBattleRecord(b.Item1, b.Item2, b.Item3)).ToArray(),
                Reports = (_reports ?? new List<string>()).ToArray(),
            };
        }
        if (_encounter is { } encounter)
        {
            var offer = encounter.Offer;
            save.Encounter = new CampaignEncounterSave
            {
                PlayerId = offer.Player.Id, OpponentId = offer.Opponent.Id,
                AvailableShipNames = offer.AvailableShips.Select(s => s.Name).ToArray(),
                OpposingShipNames = offer.OpposingShips.Select(s => s.Name).ToArray(),
                AttackerId = encounter.AttackerId, Range = encounter.Range, Seed = encounter.Seed,
                MissionTitle = offer.MissionTitle, MissionText = offer.MissionText,
                CanDelay = offer.CanDelay, CanWithdraw = offer.CanWithdraw,
                EscalationChance = offer.EscalationChance, WithdrawChance = offer.WithdrawChance,
                DelayedCount = offer.DelayedCount, Escalated = offer.Escalated, BattleType = encounter.Type,
            };
        }
        if (_pendingBattle is { } pending)
        {
            save.PendingBattle = pending.Engagement.ExportSave();
            save.PendingBattleFirstId = pending.First.Id;
            save.PendingBattleSecondId = pending.Second.Id;
        }
        return save;
    }

    /// <summary>Restores an in-progress turn, pending encounter and pending battle after loading a mid-battle save.</summary>
    internal void RestoreMidTurnState(CampaignMidTurnSave save)
    {
        var byId = Nations.ToDictionary(n => n.Id, StringComparer.Ordinal);
        bool interactive = save.Turn.Interactive;
        var snapshots = save.Turn.Snapshots.ToList();
        var turn = new TurnProgress(interactive, byId, snapshots) { NextRelation = save.Turn.NextRelation };
        foreach (var battle in save.Turn.Battles)
            turn.Battles.Add((battle.AttackerId, battle.DefenderId, battle.Result));
        _turn = turn;
        _reports = save.Turn.Reports.ToList();

        if (save.Encounter is { } e && BattleRules is { } rules &&
            byId.TryGetValue(e.PlayerId, out var player) && byId.TryGetValue(e.OpponentId, out var opponent))
        {
            var available = ResolveEncounterShips(player, e.AvailableShipNames);
            var opposing = ResolveEncounterShips(opponent, e.OpposingShipNames);
            var offer = new WartimeEncounter(player, opponent, Array.AsReadOnly(available), Array.AsReadOnly(opposing))
            {
                BattleType = e.BattleType, AttackerId = e.AttackerId, MissionTitle = e.MissionTitle,
                MissionText = e.MissionText, CanDelay = e.CanDelay, CanWithdraw = e.CanWithdraw,
                EscalationChance = e.EscalationChance, WithdrawChance = e.WithdrawChance,
                DelayedCount = e.DelayedCount, Escalated = e.Escalated,
            };
            _encounter = (offer, rules, e.Range, e.Seed, e.BattleType, e.AttackerId);
        }
        if (save.PendingBattle is { } battleState && BattleRules is { } battleRules)
        {
            var fleetOverride = new List<FleetShip>();
            foreach (var savedShip in battleState.Ships)
            {
                var live = Nations.SelectMany(n => n.Fleet)
                    .FirstOrDefault(s => string.Equals(s.Name, savedShip.Ship.Name, StringComparison.Ordinal));
                fleetOverride.Add(live ?? savedShip.Ship);
            }
            var engagement = FleetEngagement.Restore(battleRules, battleState, fleetOverride);
            var first = save.PendingBattleFirstId is { } firstId && byId.TryGetValue(firstId, out var firstNation) ? firstNation : null;
            var second = save.PendingBattleSecondId is { } secondId && byId.TryGetValue(secondId, out var secondNation) ? secondNation : null;
            if (first is not null && second is not null)
                _pendingBattle = (engagement, first, second);
        }
    }

    private static FleetShip[] ResolveEncounterShips(NationState nation, IReadOnlyList<string> names)
    {
        var result = new List<FleetShip>();
        foreach (string name in names)
        {
            if (nation.Fleet.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal)) is { } ship)
                result.Add(ship);
        }
        return result.ToArray();
    }
}
