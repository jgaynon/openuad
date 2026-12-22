using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Data;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    public List<SubmarineBattleState> SubmarineBattles { get; } = new();

    public SubmarineBattleState? ActiveSubmarineBattle(NationState? nation = null) =>
        SubmarineBattles.LastOrDefault(b => b.Active && (nation is null || b.AttackerNationId == nation.Id || b.DefenderNationId == nation.Id));

    /// <summary>
    /// Starts an interactive submarine action: the chosen boat attacks enemy transports while enemy escorts try to
    /// detect and depth-charge it. Each round the player picks Attack, Evade or Withdraw.
    /// </summary>
    public bool TryStartSubmarineBattle(NationState attacker, string submarineName, NationState enemy, out string? problem)
    {
        problem = null;
        if (!IsAtTurnBoundary || HasPendingFleetBattle || PendingWartimeEncounter is not null)
        {
            problem = "Finish the turn first.";
            return false;
        }
        if (!Nations.Contains(attacker) || !Nations.Contains(enemy) || attacker.Id == enemy.Id)
        {
            problem = "Choose two nations.";
            return false;
        }
        var sub = attacker.Submarines.FirstOrDefault(s => string.Equals(s.Name, submarineName, StringComparison.Ordinal));
        if (sub is null || sub.Mothballed || sub.Condition <= 0f)
        {
            problem = "Choose an active submarine.";
            return false;
        }
        var spec = SubmarineClass(sub.ClassId);
        if (spec is null) { problem = "Unknown submarine class."; return false; }
        if (FindRelation(attacker.Id, enemy.Id) is not { AtWar: true })
        {
            problem = "Submarine actions need a war with that nation.";
            return false;
        }
        if (SubmarineBattles.Any(b => b.Active && b.AttackerNationId == attacker.Id && b.SubmarineName == sub.Name))
        {
            problem = "That submarine is already engaged.";
            return false;
        }
        var escorts = enemy.Fleet.Where(IsDeployable)
            .OrderBy(s => s.ShipClass is "dd" or "tb" ? 0 : 1)
            .ThenByDescending(s => s.Spec.Tonnage)
            .Take(5).ToArray();
        var state = new SubmarineBattleState
        {
            AttackerNationId = attacker.Id, DefenderNationId = enemy.Id,
            SubmarineName = sub.Name, SubmarineClassId = sub.ClassId,
            EscortNames = escorts.Select(s => s.Name).ToList(),
            LocationId = PrimaryLocation(enemy), StartedTurn = CurrentTurn,
            SubmarineHull = MathF.Max(10f, spec.HullStrength * 10f),
            EscortHull = escorts.Sum(s => 12f + s.Spec.Tonnage / 4000f),
            Transports = 4 + Math.Min(6, (int)MathF.Round(spec.Attack)),
        };
        state.Log.Add($"{attacker.DisplayName} boat {sub.Name} closes on {enemy.DisplayName} shipping near {state.LocationId} " +
            $"({state.EscortNames.Count} escorts, {state.Transports} transports).");
        SubmarineBattles.Add(state);
        if (SubmarineBattles.Count > 100) SubmarineBattles.RemoveAt(0);
        Report("Submarines", $"{attacker.DisplayName}'s submarine {sub.Name} began a torpedo attack on {enemy.DisplayName} shipping.");
        return true;
    }

    /// <summary>Resolves one tactical submarine round: Attack, Evade or Withdraw.</summary>
    public string ResolveSubmarineBattleAction(Guid id, SubmarineBattleAction action)
    {
        var state = SubmarineBattles.FirstOrDefault(b => b.Id == id && b.Active);
        if (state is null) return "No submarine action is waiting.";
        var attacker = Nation(state.AttackerNationId);
        var enemy = Nation(state.DefenderNationId);
        var sub = attacker?.Submarines.FirstOrDefault(s => s.Name == state.SubmarineName);
        var spec = SubmarineClass(state.SubmarineClassId);
        if (attacker is null || enemy is null || sub is null || spec is null)
        {
            state.Active = false;
            state.Result = "Defeat";
            state.Log.Add("The boat is no longer available.");
            return "The boat is no longer available.";
        }
        var random = new BattleRandom(AiPersonality.Mix($"subbattle/{state.Id}/{state.Round}", RandomSeed));
        state.Round++;
        switch (action)
        {
            case SubmarineBattleAction.Withdraw:
                state.Active = false;
                state.Result = "Withdrawn";
                state.Log.Add($"Round {state.Round}: {sub.Name} withdraws from the action.");
                return state.Log[^1];
            case SubmarineBattleAction.Attack:
                ResolveSubmarineAttack(state, attacker, enemy, sub, spec, random);
                break;
            case SubmarineBattleAction.Evade:
                float escape = Math.Clamp(0.45f + spec.Stealth * 0.07f - state.EscortNames.Count * 0.05f, 0.15f, 0.9f);
                if (random.NextFloat() < escape)
                {
                    state.Active = false;
                    state.Result = "Withdrawn";
                    state.Log.Add($"Round {state.Round}: {sub.Name} slips away from the escorts.");
                    return state.Log[^1];
                }
                state.Log.Add($"Round {state.Round}: {sub.Name} tries to evade but the escorts press the hunt.");
                break;
        }
        if (state.Active)
            ResolveSubmarineCounterAttack(state, attacker, enemy, sub, spec, random);
        if (state.Active && state.Transports <= 0 && state.EscortHull <= 0f)
        {
            state.Active = false;
            state.Result = "Victory";
            state.Log.Add("The attack is finished: the convoy is destroyed.");
        }
        if (state.Active && state.Round >= 12)
        {
            state.Active = false;
            state.Result = "Withdrawn";
            state.Log.Add("The escorts drive the boat off after a long hunt.");
        }
        return state.Log.Count > 0 ? state.Log[^1] : "No action taken.";
    }

    private void ResolveSubmarineAttack(SubmarineBattleState state, NationState attacker, NationState enemy,
        SubmarineState sub, SubmarineClassSpec spec, BattleRandom random)
    {
        float multiplier = sub.SubRole == SubmarineRole.Unrestricted
            ? Params.GetFloat("sub_unrestricted_raidingPower_multiplier", 2f)
            : sub.SubRole == SubmarineRole.Defend ? Params.GetFloat("sub_defend_raidingPower_multiplier", 0.75f) : 1.25f;
        if (state.Transports > 0)
        {
            int kills = Math.Clamp(1 + (int)MathF.Floor(spec.Attack * 0.5f * multiplier), 1, state.Transports);
            state.Transports -= kills;
            state.TransportsSunk += kills;
            float capacity = kills * 1.5f * multiplier;
            state.TransportDamage += capacity;
            enemy.TransportCapacity = MathF.Max(0f, enemy.TransportCapacity - capacity);
            float vp = kills * 1.5f * multiplier + spec.RaidingPower / 20_000_000f;
            state.VictoryPointsGained += vp;
            if (FindRelation(attacker.Id, enemy.Id) is { AtWar: true } relation)
            {
                if (relation.NationA == attacker.Id) relation.VictoryPointsA += vp; else relation.VictoryPointsB += vp;
            }
            state.Log.Add($"Round {state.Round}: {sub.Name} sinks {kills} transport{(kills == 1 ? "" : "s")} " +
                $"(-{capacity:F1}% enemy shipping, +{vp:F1} war score).");
        }
        if (state.EscortHull > 0f && state.EscortNames.Count > 0)
        {
            float hitChance = Math.Clamp(0.25f + spec.Attack * 0.05f - state.EscortNames.Count * 0.02f, 0.05f, 0.8f);
            if (random.NextFloat() < hitChance)
            {
                float damage = 10f + spec.Attack * 2f;
                state.EscortHull -= damage;
                string targetName = state.EscortNames[random.Index(state.EscortNames.Count)];
                var escort = enemy.Fleet.FirstOrDefault(s => s.Name == targetName && !s.IsSunk);
                if (escort is not null)
                {
                    int index = enemy.Fleet.FindIndex(s => ReferenceEquals(s, escort));
                    float condition = MathF.Max(0f, escort.Condition - Math.Clamp(spec.Attack * 0.04f, 0.03f, 0.25f));
                    if (index >= 0) enemy.Fleet[index] = escort with { Condition = condition, IsSunk = condition <= 0f };
                    if (condition <= 0f) { enemy.ShipsLost++; state.Log.Add($"Round {state.Round}: {escort.Name} is sunk by a torpedo."); }
                    else state.Log.Add($"Round {state.Round}: a torpedo damages {escort.Name} (condition {condition:P0}).");
                }
                else state.Log.Add($"Round {state.Round}: a torpedo hits an escort.");
            }
        }
    }

    private void ResolveSubmarineCounterAttack(SubmarineBattleState state, NationState attacker, NationState enemy,
        SubmarineState sub, SubmarineClassSpec spec, BattleRandom random)
    {
        if (state.EscortHull <= 0f || state.EscortNames.Count == 0)
        {
            state.Log.Add($"Round {state.Round}: no escorts remain to counter-attack.");
            return;
        }
        float chance = Math.Clamp(0.12f + state.EscortNames.Count * 0.05f - spec.Stealth * 0.025f, 0.05f, 0.65f);
        if (random.NextFloat() >= chance)
        {
            state.Log.Add($"Round {state.Round}: depth charges miss {sub.Name}.");
            return;
        }
        float damage = 6f + state.EscortNames.Count * 3f;
        state.SubmarineHull -= damage;
        state.Log.Add($"Round {state.Round}: depth charges hit {sub.Name} (-{damage:F0} hull).");
        if (state.SubmarineHull > 0f) return;
        state.Active = false;
        state.Result = "Defeat";
        int index = attacker.Submarines.FindIndex(s => s.Name == sub.Name);
        if (index >= 0) attacker.Submarines.RemoveAt(index);
        attacker.ShipsLost++;
        state.Log.Add($"The escorts sink {sub.Name}.");
        Report("Submarines", $"{enemy.DisplayName}'s escorts sank {attacker.DisplayName}'s submarine {sub.Name}.");
    }

    /// <summary>Lets the computer navies research-gated submarines build slowly during normal campaigns.</summary>
    private void RunAiSubmarineConstruction()
    {
        if (_submarineClasses.Count == 0) return;
        foreach (var nation in Nations)
        {
            if (nation.IsHuman || nation.IsDisabled || !nation.IsMajorPower || nation.ImportedEconomy is not null) continue;
            if (nation.Submarines.Count + nation.SubmarineQueue.Count >= 6) continue;
            var available = AvailableSubmarineClasses(nation);
            if (available.Count == 0) continue;
            var spec = available.Where(c => nation.Cash > c.Cost * 3.0).OrderByDescending(c => c.Cost).FirstOrDefault();
            if (spec is null) continue;
            bool atWar = Relations.Any(r => r.AtWar && (r.NationA == nation.Id || r.NationB == nation.Id));
            var random = new BattleRandom(AiPersonality.Mix($"aisub/{nation.Id}/{CurrentTurn}", RandomSeed));
            float chance = atWar ? 0.22f : 0.04f;
            if (random.NextFloat() >= chance) continue;
            TryOrderSubmarineFor(nation, spec.Id, out _);
        }
    }
}
