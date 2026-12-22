using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenUad.Core.Battle;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    private WartimeEncounter EnrichEncounter(WartimeEncounter offer, CampaignBattleType? type, string? attackerId, int delayed, bool escalated)
    {
        bool playerAttacks = type is null || attackerId == offer.Player.Id;
        bool canDelay = type is null || (playerAttacks ? type.CanDelayAttacker : type.CanDelayDefender);
        bool canWithdraw = type is null || (playerAttacks ? type.CanWithdrawAttacker : type.CanWithdrawDefender);
        float escalation = type is null ? 0f : (playerAttacks ? type.EscalationChanceAttacker : type.EscalationChanceDefender);
        float withdraw = type is null ? 0f : (playerAttacks ? type.WithdrawChanceAttacker : type.WithdrawChanceDefender);
        string title = "Fleet encounter";
        string text = "A meeting of fleets.";
        if (type is not null)
        {
            title = $"{PrettifyBattle(type.Kind.ToString())}: {PrettifyBattle(type.Id)}";
            var parts = new List<string>
            {
                $"{offer.AvailableShips.Count} ships against {offer.OpposingShips.Count}",
                $"range {type.EngageMin:N0}-{type.EngageMax:N0} m",
            };
            if (type.DurationSeconds > 0f) parts.Add($"time limit {TimeSpan.FromSeconds(type.DurationSeconds):mm\\:ss}");
            if (type.AttackerObjectives.Count > 0) parts.Add("attacker: " + DescribeObjectives(type.AttackerObjectives));
            if (type.DefenderObjectives.Count > 0) parts.Add("defender: " + DescribeObjectives(type.DefenderObjectives));
            if (canDelay || canWithdraw)
                parts.Add($"{(canDelay ? "may delay" : "cannot delay")}, {(canWithdraw ? "may withdraw" : "cannot withdraw")}");
            string flavour = playerAttacks ? type.AttackerText : type.DefenderText;
            if (!string.IsNullOrWhiteSpace(flavour)) text = PrettifyBattleKey(flavour);
            else text = string.Join("; ", parts) + ".";
        }
        return offer with
        {
            MissionTitle = title, MissionText = text, CanDelay = canDelay, CanWithdraw = canWithdraw,
            EscalationChance = escalation, WithdrawChance = withdraw, DelayedCount = delayed, Escalated = escalated,
        };
    }

    private static string PrettifyBattle(string id)
    {
        string s = id.Replace('_', ' ').Trim();
        if (s.Length == 0) return "";
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    private static string PrettifyBattleKey(string raw)
    {
        string s = raw.TrimStart('$');
        foreach (string prefix in new[] { "BattleType_AttackerText_", "BattleType_DefenderText_", "BattleType_AttackerTitle_",
                     "BattleType_DefenderTitle_", "Ui_World_" })
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) s = s[prefix.Length..];
        return PrettifyBattle(s);
    }

    private static string DescribeObjectives(IReadOnlyList<BattleObjective> objectives) =>
        string.Join(", ", objectives.Select(o => o.Kind switch
        {
            BattleObjectiveKind.Sink => "sink the enemy",
            BattleObjectiveKind.Kill => $"destroy {o.Percent:F0}%" + (string.IsNullOrEmpty(o.ShipClass) ? "" : $" ({o.ShipClass})"),
            BattleObjectiveKind.Protect => $"protect {o.Percent:F0}%" + (string.IsNullOrEmpty(o.ShipClass) ? "" : $" ({o.ShipClass})"),
            BattleObjectiveKind.SinkTonnage => $"sink {o.Percent:F0}% tonnage",
            _ => o.Kind.ToString(),
        }));

    /// <summary>Additional ships a side brings from its fleet when a battle type names reinforcements.</summary>
    private FleetShip[] WithReinforcements(NationState nation, IReadOnlyList<FleetShip> picked,
        IReadOnlyList<ClassCount> groups, bool attacker, ulong seed, int sideTag)
    {
        if (groups.Count == 0) return picked.ToArray();
        var list = picked.ToList();
        var random = new BattleRandom(seed * 0x9E3779B97F4A7C15UL + (ulong)sideTag * 0xBF58476D1CE4E5B9UL + 0x94D049BB133111EBUL);
        foreach (var group in groups)
        {
            int wanted = group.Max < group.Min ? group.Min : group.Min + random.Index(group.Max - group.Min + 1);
            if (wanted <= 0) continue;
            var pool = nation.Fleet.Where(s => IsDeployable(s) && !list.Contains(s) &&
                s.ShipClass.Equals(group.ShipClass, StringComparison.OrdinalIgnoreCase)).ToList();
            for (int i = 0; i < wanted && pool.Count > 0; i++)
            {
                int at = random.Index(pool.Count);
                list.Add(pool[at]);
                pool.RemoveAt(at);
            }
        }
        return list.ToArray();
    }

    public bool CanDelayPendingEncounter => _encounter is { Offer.CanDelay: true };
    public bool CanWithdrawPendingEncounter => _encounter is { Offer.CanWithdraw: true };

    /// <summary>
    /// Delays the offered battle. A roll against the type's escalation chance may reinforce the enemy and keep the
    /// encounter open; otherwise the encounter lapses for this month and the fleets stay where they are.
    /// </summary>
    public string DelayPendingEncounter()
    {
        if (_encounter is not { } pending) return "No encounter is waiting.";
        var offer = pending.Offer;
        if (!offer.CanDelay) return "This battle cannot be delayed.";
        var random = new BattleRandom(AiPersonality.Mix($"delay/{offer.Player.Id}/{offer.Opponent.Id}/{CurrentTurn}/{offer.DelayedCount}", RandomSeed));
        bool escalates = !offer.Escalated && random.NextFloat() < offer.EscalationChance;
        if (escalates)
        {
            var reinforced = offer with
            {
                Escalated = true, DelayedCount = offer.DelayedCount + 1, CanDelay = false,
                MissionText = offer.MissionText + " The enemy has been reinforced and will not be delayed again.",
            };
            _encounter = (reinforced, pending.Rules, pending.Range, pending.Seed, pending.Type, pending.AttackerId);
            Report("Battle", $"Delay failed: {offer.Opponent.DisplayName} reinforced its fleet.");
            return "The enemy reinforced and the battle continues.";
        }
        _encounter = null;
        Report("Battle", $"{offer.Player.DisplayName} delayed the encounter with {offer.Opponent.DisplayName}.");
        return "Battle delayed; the fleets did not engage this month.";
    }

    /// <summary>Withdraws from the offered battle, conceding war points and returning the fleet to its home port.</summary>
    public string WithdrawPendingEncounter()
    {
        if (_encounter is not { } pending) return "No encounter is waiting.";
        var offer = pending.Offer;
        if (!offer.CanWithdraw) return "This battle cannot be withdrawn from.";
        _encounter = null;
        var relation = FindRelation(offer.Player.Id, offer.Opponent.Id);
        float penalty = Params.GetFloat("skip_battle_vp_penalty", 50f);
        if (relation is { AtWar: true })
        {
            bool playerIsA = relation.NationA == offer.Player.Id;
            if (playerIsA) { relation.VictoryPointsA -= penalty; relation.VictoryPointsB += penalty; }
            else { relation.VictoryPointsB -= penalty; relation.VictoryPointsA += penalty; }
        }
        if (FleetTheatre is { } theatre && theatre.StationFor(offer.Player.Id) is { } station && station.HomePortId is not null)
        {
            theatre.Update(station with
            {
                Position = FleetPosition.HomePort, LocationId = station.HomePortId, Route = null, PendingOrder = null,
            });
            UpdateOwnFleetsAtSea();
        }
        Report("Battle", $"{offer.Player.DisplayName} withdrew from {offer.Opponent.DisplayName} (-{penalty:F0} war score).");
        return $"Withdrew from battle (-{penalty:F0} war score).";
    }
}
