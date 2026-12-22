using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>The outcome of a diplomatic action, with the line shown to the player.</summary>
public readonly record struct DiplomaticActionResult(bool Success, string Message);

public sealed partial class CampaignSimulation
{
    /// <summary>Finds the relation between two nations, in either order, or null when they have none.</summary>
    public DiplomaticRelation? FindRelation(string firstId, string secondId) =>
        Relations.FirstOrDefault(r => (r.NationA == firstId && r.NationB == secondId) ||
                                     (r.NationA == secondId && r.NationB == firstId));

    public NationState? Nation(string? id) => id is null ? null : Nations.FirstOrDefault(n => n.Id == id);

    /// <summary>Looks up a simulated medium/minor nation by id.</summary>
    public MinorNation? MinorNationById(string? id) =>
        id is null ? null : MinorNations.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal));

    /// <summary>Display name of any campaign owner, major or minor.</summary>
    public string OwnerDisplayName(string? id) =>
        Nation(id)?.DisplayName ?? MinorNationById(id)?.DisplayName ?? id ?? "";

    /// <summary>Real province objects currently controlled by a simulated medium/minor nation.</summary>
    public IReadOnlyList<ProvinceState> MinorProvinces(string minorId) =>
        Provinces.Where(p => string.Equals(p.ControllerId, minorId, StringComparison.Ordinal)).ToArray();

    public bool AreAllied(string firstId, string secondId) => FindRelation(firstId, secondId)?.IsAlliance == true;

    private BattleRandom DiplomacyRandom(string key, int turn) =>
        new(AiPersonality.Mix($"diplomacy/{key}/{turn}", RandomSeed));

    /// <summary>Sets a relation's tension and declares war when it reaches the war threshold.</summary>
    private void SetTension(DiplomaticRelation relation, float value, NationState? by = null)
    {
        relation.Tension = Math.Clamp(value, -100f, 100f);
        if (!relation.AtWar && relation.Tension <= -100f)
            DeclareWar(relation, by?.Id, "Tension reached breaking point");
    }

    private DiplomaticRelation? RelationOrAdd(string firstId, string secondId)
    {
        var relation = FindRelation(firstId, secondId);
        if (relation is not null || firstId == secondId) return relation;
        relation = new DiplomaticRelation(firstId, secondId) { Tension = 0f };
        Relations.Add(relation);
        return relation;
    }

    /// <summary>Declares war on a relation and calls the allies of both sides to arms.</summary>
    private bool DeclareWar(DiplomaticRelation relation, string? aggressorId, string reason)
    {
        if (relation.AtWar) return false;
        relation.AtWar = true;
        relation.IsAlliance = false;
        relation.WarMonths = 0;
        relation.VictoryPointsA = relation.VictoryPointsB = 0f;
        relation.ABlockadesB = relation.BBlockadesA = false;
        relation.PeaceOfferCooldownTurns = 0;
        relation.ActionCooldowns = new int[6];
        relation.Tension = -100f;
        var first = Nation(relation.NationA);
        var second = Nation(relation.NationB);
        if (first is not null && second is not null)
            Report("Diplomacy", $"{first.DisplayName} declared war on {second.DisplayName} ({reason}).");
        CallAlliesToWar(first?.Id, second?.Id);
        CallAlliesToWar(second?.Id, first?.Id);
        return true;
    }

    private void CallAlliesToWar(string? allyOfId, string? enemyId)
    {
        if (allyOfId is null || enemyId is null) return;
        foreach (var relation in Relations.Where(r => r.IsAlliance && !r.AtWar &&
                     (r.NationA == allyOfId || r.NationB == allyOfId)).ToArray())
        {
            string allyId = relation.NationA == allyOfId ? relation.NationB : relation.NationA;
            if (allyId == enemyId) continue;
            var ally = Nation(allyId);
            var existing = FindRelation(allyId, enemyId);
            if (ally is null || existing is { AtWar: true }) continue;
            if (ally.IsHuman)
            {
                if (!CallToArms.Any(c => c.AllyId == allyOfId && c.EnemyId == enemyId))
                {
                    CallToArms.Add(new AllianceCallToArms(allyOfId, enemyId, CurrentTurn));
                    Report("Diplomacy", $"{Nation(allyOfId)?.DisplayName ?? allyOfId} asks you to join its war against {Nation(enemyId)?.DisplayName ?? enemyId}.");
                }
                continue;
            }
            if (ally.IsDisabled) continue;
            existing ??= RelationOrAdd(allyId, enemyId);
            if (existing is null) continue;
            // AI allies answer the call, without cascading through their own allies again this turn.
            existing.AtWar = true;
            existing.WarMonths = 0;
            existing.VictoryPointsA = existing.VictoryPointsB = 0f;
            existing.Tension = -100f;
            existing.IsAlliance = false;
            existing.ActionCooldowns = new int[6];
            Report("Diplomacy", $"{ally.DisplayName} joined the war alongside its ally.");
        }
    }

    /// <summary>Answers a pending call to arms: accepting joins the war, declining breaks the alliance.</summary>
    public bool ResolveCallToArms(AllianceCallToArms call, bool accept, out string message)
    {
        message = "";
        if (!CallToArms.Remove(call)) return false;
        var ally = Nation(call.AllyId);
        var enemy = Nation(call.EnemyId);
        var human = Nations.FirstOrDefault(n => n.IsHuman);
        if (ally is null || enemy is null || human is null) return false;
        if (accept)
        {
            var relation = RelationOrAdd(human.Id, enemy.Id);
            if (relation is null) return false;
            if (!relation.AtWar) DeclareWar(relation, human.Id, "Alliance call to arms");
            else DeclareWar(RelationOrAdd(ally.Id, enemy.Id) ?? new DiplomaticRelation(ally.Id, enemy.Id), ally.Id, "Alliance");
            message = $"You joined {ally.DisplayName}'s war against {enemy.DisplayName}.";
        }
        else
        {
            var alliance = FindRelation(human.Id, ally.Id);
            if (alliance is not null && alliance.IsAlliance)
            {
                alliance.IsAlliance = false;
                alliance.Tension = Math.Min(alliance.Tension, -20f);
            }
            human.Reputation -= 10f;
            message = $"You declined {ally.DisplayName}'s call to arms; the alliance is ended.";
        }
        Report("Diplomacy", message);
        return true;
    }

    /// <summary>Whether a diplomatic action is currently available to the player.</summary>
    public bool CanTakeDiplomaticAction(DiplomaticRelation relation, DiplomacyAction action, out string? problem)
    {
        problem = null;
        var human = Nations.FirstOrDefault(n => n.IsHuman);
        if (human is null || human.IsDisabled) { problem = "No player nation."; return false; }
        if (!Relations.Contains(relation)) { problem = "Unknown relation."; return false; }
        if (relation.NationA != human.Id && relation.NationB != human.Id) { problem = "You can only act with your own nation."; return false; }
        if (!IsAtTurnBoundary || HasPendingFleetBattle || PendingWartimeEncounter is not null) { problem = "Finish the turn first."; return false; }
        int actionIndex = (int)action;
        if (actionIndex < 0 || actionIndex >= relation.ActionCooldowns.Length) { problem = "Unknown action."; return false; }
        if (relation.ActionCooldowns[actionIndex] > 0) { problem = $"Available again in {relation.ActionCooldowns[actionIndex]} months."; return false; }
        if (relation.LastActionTurn == CurrentTurn) { problem = "One diplomatic action per nation per month."; return false; }
        switch (action)
        {
            case DiplomacyAction.ImproveRelations:
            case DiplomacyAction.IncreaseTension:
                if (relation.AtWar) { problem = "Not available during a war."; return false; }
                if (relation.IsAlliance) { problem = "Not available with an ally."; return false; }
                break;
            case DiplomacyAction.CancelAlliance:
                if (!relation.IsAlliance) { problem = "Not allied."; return false; }
                break;
            case DiplomacyAction.PeaceTreaty:
                if (!relation.AtWar) { problem = "Not at war."; return false; }
                if (relation.WarMonths < 1) { problem = "A peace offer needs a month of war first."; return false; }
                if (relation.PeaceOfferCooldownTurns > 0) { problem = $"Peace offer cooldown: {relation.PeaceOfferCooldownTurns} months."; return false; }
                break;
            case DiplomacyAction.NavalInvasion:
                if (!relation.AtWar) { problem = "A naval invasion needs a war."; return false; }
                break;
            case DiplomacyAction.ProposeAlliance:
                if (relation.AtWar) { problem = "Not available during a war."; return false; }
                if (relation.IsAlliance) { problem = "Already allied."; return false; }
                break;
            default:
                problem = "Unknown action.";
                return false;
        }
        return true;
    }

    /// <summary>Resolves a player diplomatic action immediately with the original's success chances and reputation costs.</summary>
    public DiplomaticActionResult TakeDiplomaticAction(DiplomaticRelation relation, DiplomacyAction action)
    {
        if (!CanTakeDiplomaticAction(relation, action, out string? problem))
            return new DiplomaticActionResult(false, problem ?? "That action is not available.");
        var human = Nations.First(n => n.IsHuman);
        var other = Nation(relation.NationA == human.Id ? relation.NationB : relation.NationA);
        if (other is null) return new DiplomaticActionResult(false, "Unknown nation.");
        int idx = (int)action;
        var random = DiplomacyRandom($"{relation.NationA}/{relation.NationB}/{idx}", CurrentTurn);
        float roll = random.NextFloat();
        relation.LastActionTurn = CurrentTurn;
        string message;
        bool success = false;
        switch (action)
        {
            case DiplomacyAction.ImproveRelations:
            {
                float chance = Math.Clamp(Params.GetFloat("improve_relations_chance", 0.5f), 0f, 1f);
                relation.ActionCooldowns[idx] = 3;
                if (roll < chance)
                {
                    int delta = 5 + random.Index(11);
                    SetTension(relation, relation.Tension + delta, human);
                    human.Reputation += 5f;
                    success = true;
                    message = $"Relations with {other.DisplayName} improved (+{delta}); reputation +5.";
                }
                else
                {
                    human.Reputation -= 2f;
                    message = $"Attempt to improve relations with {other.DisplayName} failed; reputation -2.";
                }
                break;
            }
            case DiplomacyAction.IncreaseTension:
            {
                float chance = Math.Clamp(Params.GetFloat("increase_tension_chance", 0.5f), 0f, 1f);
                relation.ActionCooldowns[idx] = 3;
                if (roll < chance)
                {
                    int delta = 5 + random.Index(11);
                    float before = relation.Tension;
                    SetTension(relation, relation.Tension - delta, human);
                    human.Reputation -= 2f;
                    human.Unrest = Math.Max(0f, human.Unrest + 1f);
                    success = true;
                    message = relation.AtWar && before > -100f
                        ? $"Tension with {other.DisplayName} reached breaking point; war declared!"
                        : $"Tension with {other.DisplayName} increased (-{delta}); reputation -2.";
                }
                else
                {
                    human.Reputation -= 5f;
                    message = $"Attempt to increase tension with {other.DisplayName} failed; reputation -5.";
                }
                break;
            }
            case DiplomacyAction.CancelAlliance:
            {
                float chance = Math.Clamp(Params.GetFloat("cancel_alliance_chance", 0.5f), 0f, 1f);
                relation.ActionCooldowns[idx] = 6;
                if (roll < chance)
                {
                    relation.IsAlliance = false;
                    relation.Tension = Math.Clamp(Math.Min(relation.Tension, 0f) - 20f, -100f, 100f);
                    human.Reputation -= 5f;
                    human.Unrest += 2f;
                    success = true;
                    message = $"Alliance with {other.DisplayName} cancelled; reputation -5, unrest +2.";
                }
                else
                {
                    human.Reputation -= 5f;
                    message = $"Attempt to cancel the alliance with {other.DisplayName} failed; reputation -5.";
                }
                break;
            }
            case DiplomacyAction.PeaceTreaty:
            {
                float chance = Math.Clamp(Params.GetFloat("peace_treaty_chance", 0.5f), 0f, 1f);
                if (roll < chance)
                {
                    EndWar(relation);
                    human.Reputation += 5f;
                    success = true;
                    message = $"Peace signed with {other.DisplayName}; reputation +5.";
                }
                else
                {
                    human.Reputation -= 5f;
                    int max = Math.Max(2, Params.GetInt("peace_event_cooldown_turns_rnd_max", 12));
                    int cooldown = Ruleset.FixPeaceCooldownMinOne ? 1 + random.Index(max) : random.Index(max + 1);
                    relation.PeaceOfferCooldownTurns = cooldown;
                    relation.ActionCooldowns[idx] = cooldown;
                    message = $"{other.DisplayName} rejected peace; reputation -5, next offer in {cooldown} months.";
                }
                break;
            }
            case DiplomacyAction.ProposeAlliance:
            {
                relation.ActionCooldowns[idx] = 6;
                if (relation.Tension >= 40f)
                {
                    relation.IsAlliance = true;
                    relation.Tension = Math.Max(relation.Tension, 50f);
                    success = true;
                    message = $"Alliance formed with {other.DisplayName}.";
                }
                else
                {
                    message = $"{other.DisplayName} declined an alliance (relations too cool).";
                }
                break;
            }
            default:
                message = "That action is not available here.";
                break;
        }
        Report("Diplomacy", message);
        return new DiplomaticActionResult(success, message);
    }

    private void EndWar(DiplomaticRelation relation)
    {
        relation.AtWar = false;
        relation.ABlockadesB = relation.BBlockadesA = false;
        relation.PeaceOfferCooldownTurns = 0;
        relation.ActionCooldowns = new int[6];
        relation.Tension = Math.Max(relation.Tension, -50f);
        RemoveBlockadesForPair(relation);
        var first = relation.NationA; var second = relation.NationB;
        CallToArms.RemoveAll(c => (c.AllyId == first && c.EnemyId == second) || (c.AllyId == second && c.EnemyId == first));
    }

    /// <summary>Whether the player can demand reparations in the current peace deal.</summary>
    public bool CanDemandReparations(DiplomaticRelation relation, out string? loserId)
    {
        loserId = null;
        var human = Nations.FirstOrDefault(n => n.IsHuman);
        if (human is null || !relation.AtWar) return false;
        if (relation.NationA != human.Id && relation.NationB != human.Id) return false;
        string otherId = relation.NationA == human.Id ? relation.NationB : relation.NationA;
        var other = Nation(otherId);
        if (other is null) return false;
        bool sameOrder = relation.NationA == human.Id;
        float playerVp = sameOrder ? relation.VictoryPointsA : relation.VictoryPointsB;
        float enemyVp = sameOrder ? relation.VictoryPointsB : relation.VictoryPointsA;
        if (playerVp <= enemyVp || playerVp - enemyVp < Params.GetFloat("peace_min_vp_difference", 10000f) * 0.5f) return false;
        loserId = otherId;
        return true;
    }

    /// <summary>Transfers war reparations: a share of the loser's cash and its richest province to the winner.</summary>
    internal void ApplyReparations(NationState winner, NationState loser)
    {
        double share = Params.GetFloat("reparations_cash_share", 0.1f);
        double cash = Math.Max(0d, loser.Cash) * Math.Clamp(share, 0d, 1d);
        if (cash > 0d)
        {
            loser.Cash -= cash;
            winner.Cash += cash;
        }
        var province = Provinces.Where(p => p.ControllerId == loser.Id)
            .OrderByDescending(p => p.AnnualIncome).ThenBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
        string extra = "";
        if (province is not null)
        {
            TransferProvince(province, winner, loser, "war reparations");
            extra = $", province {province.Id}";
        }
        Report("Diplomacy", $"{winner.DisplayName} received reparations from {loser.DisplayName}: ${cash:N0}{extra}.");
    }

    /// <summary>Per-turn AI diplomacy: relation drift, tension actions, war declarations and alliances.</summary>
    private void ProcessAiDiplomacy()
    {
        foreach (var relation in Relations)
        {
            if (relation.ActionCooldowns is null) relation.ActionCooldowns = new int[6];
            for (int i = 0; i < relation.ActionCooldowns.Length; i++)
                if (relation.ActionCooldowns[i] > 0) relation.ActionCooldowns[i]--;
        }
        var majors = Nations.Where(n => n.IsMajorPower && !n.IsDisabled).ToList();
        if (majors.Count < 2) return;
        foreach (var relation in Relations.ToArray())
        {
            var first = Nation(relation.NationA);
            var second = Nation(relation.NationB);
            if (first is null || second is null || first.IsDisabled || second.IsDisabled) continue;
            if (first.Personality is null && second.Personality is null) continue; // synthetic data does not drift
            var actor = !first.IsHuman && first.Personality is not null ? first :
                !second.IsHuman && second.Personality is not null ? second : null;
            if (actor is null) continue;
            var target = actor == first ? second : first;
            var random = DiplomacyRandom($"{relation.NationA}/{relation.NationB}/ai", CurrentTurn);
            float activity = Math.Clamp(actor.Personality!.Action, 0f, 5f);
            float chance = Math.Clamp(0.02f * activity, 0f, 0.2f);
            if (random.NextFloat() >= chance) continue;
            if (relation.AtWar)
            {
                // The AI may offer peace when it is eligible; AI-AI wars settle in the end-of-month loop.
                continue;
            }
            if (relation.IsAlliance) continue;
            if (relation.Tension <= -40f)
            {
                float aggression = Math.Clamp(actor.Personality.Offense, 0.2f, 3f);
                if (random.NextFloat() < Math.Clamp(0.25f * aggression, 0f, 0.8f))
                {
                    int delta = 5 + random.Index(11);
                    float before = relation.Tension;
                    SetTension(relation, relation.Tension - delta * aggression, actor);
                    if (relation.AtWar && before > -100f) continue;
                    Report("Diplomacy", $"{actor.DisplayName} raised tension with {target.DisplayName}.");
                }
            }
            else if (relation.Tension >= 30f)
            {
                int delta = 5 + random.Index(11);
                SetTension(relation, relation.Tension + delta, actor);
                if (relation.Tension >= 65f && random.NextFloat() < 0.25f)
                {
                    relation.IsAlliance = true;
                    Report("Diplomacy", $"{actor.DisplayName} and {target.DisplayName} formed an alliance.");
                }
            }
        }
    }
}
