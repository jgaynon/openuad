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

    /// <summary>Gives every boat a map location/home port/patrol area from its nation's main task force when absent.</summary>
    public void EnsureSubmarineLocations()
    {
        foreach (var nation in Nations)
        {
            if (nation.Submarines.Count == 0) continue;
            EnsureTaskForce(nation.Id);
            var main = TaskForces.FirstOrDefault(t => t.NationId == nation.Id && t.IsMain)
                ?? TaskForces.FirstOrDefault(t => t.NationId == nation.Id);
            string home = main?.HomePortId ?? PrimaryLocation(nation);
            string? patrol = main?.PatrolAreaId ?? FleetTheatre?.Map.Places.FirstOrDefault(p => p.Kind == CampaignPlaceKind.SeaArea)?.Id;
            for (int i = 0; i < nation.Submarines.Count; i++)
            {
                var sub = nation.Submarines[i];
                if (!string.IsNullOrEmpty(sub.LocationId) && !string.IsNullOrEmpty(sub.HomePortId)) continue;
                nation.Submarines[i] = sub with
                {
                    LocationId = string.IsNullOrEmpty(sub.LocationId) ? home : sub.LocationId,
                    HomePortId = string.IsNullOrEmpty(sub.HomePortId) ? home : sub.HomePortId,
                    PatrolAreaId = sub.PatrolAreaId ?? patrol,
                };
            }
        }
    }

    /// <summary>Orders a submarine to sail to and patrol a sea area on the campaign map.</summary>
    public bool TryOrderSubmarinePatrol(NationState nation, string submarineName, string areaId, out string? problem)
    {
        problem = null;
        EnsureSubmarineLocations();
        if (!Nations.Contains(nation)) { problem = "Unknown nation."; return false; }
        int index = nation.Submarines.FindIndex(s => s.Name == submarineName);
        if (index < 0) { problem = "Unknown submarine."; return false; }
        var sub = nation.Submarines[index];
        if (FleetTheatre is not { } theatre) { problem = "This campaign has no map to sail on."; return false; }
        if (theatre.Map.FindPlace(areaId) is not { Kind: CampaignPlaceKind.SeaArea }) { problem = "Choose a sea area."; return false; }
        string origin = sub.LocationId ?? sub.HomePortId ?? PrimaryLocation(nation);
        if (origin == areaId)
        {
            nation.Submarines[index] = sub with { PatrolAreaId = areaId, Route = Array.Empty<string>(), LegMonthsRemaining = 0, InTransit = false };
            return true;
        }
        var route = FindPassableRoute(nation.Id, origin, areaId);
        if (route is null || route.Count == 0) { problem = "No passable route to that sea area."; return false; }
        nation.Submarines[index] = sub with
        {
            LocationId = origin, HomePortId = sub.HomePortId ?? origin, PatrolAreaId = areaId,
            Route = route, LegMonthsRemaining = theatre.Map.FindPassage(origin, route[0])?.Months ?? 1, InTransit = true,
        };
        Report("Submarines", $"{nation.DisplayName}'s {sub.Name} sails for {theatre.Map.FindPlace(areaId)!.Name}.");
        return true;
    }

    /// <summary>Orders a submarine back to its home port.</summary>
    public bool TryReturnSubmarine(NationState nation, string submarineName, out string? problem)
    {
        problem = null;
        EnsureSubmarineLocations();
        int index = nation.Submarines.FindIndex(s => s.Name == submarineName);
        if (index < 0) { problem = "Unknown submarine."; return false; }
        var sub = nation.Submarines[index];
        string home = sub.HomePortId ?? sub.LocationId ?? "";
        if (FleetTheatre is not { } theatre || string.IsNullOrEmpty(home)) { problem = "This campaign has no home port for the boat."; return false; }
        if (sub.LocationId == home && (sub.Route is null || sub.Route.Count == 0)) return true;
        var route = FindPassableRoute(nation.Id, sub.LocationId ?? home, home);
        if (route is null) { problem = "No passable route home."; return false; }
        nation.Submarines[index] = sub with
        {
            Route = route, LegMonthsRemaining = theatre.Map.FindPassage(sub.LocationId ?? home, route[0])?.Months ?? 1,
            InTransit = true, PatrolAreaId = null,
        };
        return true;
    }

    /// <summary>Advances submarine patrol routes one leg per month and updates their map locations.</summary>
    private void AdvanceSubmarineRoutes()
    {
        EnsureSubmarineLocations();
        if (FleetTheatre is not { } theatre) return;
        foreach (var nation in Nations)
        {
            for (int i = 0; i < nation.Submarines.Count; i++)
            {
                var sub = nation.Submarines[i];
                if (sub.Route is not { Count: > 0 }) continue;
                if (sub.LegMonthsRemaining > 1)
                {
                    nation.Submarines[i] = sub with { LegMonthsRemaining = sub.LegMonthsRemaining - 1, InTransit = true };
                    continue;
                }
                string next = sub.Route[0];
                var remaining = sub.Route.Skip(1).ToArray();
                bool atSea = theatre.Map.FindPlace(next)?.Kind == CampaignPlaceKind.SeaArea;
                nation.Submarines[i] = sub with
                {
                    LocationId = next,
                    Route = remaining,
                    LegMonthsRemaining = remaining.Length > 0 ? theatre.Map.FindPassage(next, remaining[0])?.Months ?? 1 : 0,
                    InTransit = remaining.Length > 0,
                    PatrolAreaId = atSea ? next : sub.PatrolAreaId,
                };
            }
        }
    }

    /// <summary>Raiding power of a nation's active boats in one sea area (or at a port), for area summaries.</summary>
    public float SubmarineAreaRaidingPower(string nationId, string locationId)
    {
        var nation = Nation(nationId);
        if (nation is null) return 0f;
        return nation.Submarines.Where(s => !s.Mothballed && s.Condition > 0f && s.LocationId == locationId)
            .Sum(s => (SubmarineClass(s.ClassId)?.RaidingPower ?? 0f) / 1_000_000f);
    }

    private CampaignBattleType? PickSubmarineBattleType(NationState attacker, NationState enemy, SubmarineState sub)
    {
        var types = BattleTypes?.Where(t => t.IsSubmarine && t.Weight > 0).ToArray();
        if (types is null || types.Length == 0) return null;
        var allowed = types.Where(t => t.Allows(true, "ss")).ToArray();
        if (allowed.Length == 0) allowed = types;
        var random = new BattleRandom(AiPersonality.Mix($"subtype/{attacker.Id}/{enemy.Id}/{sub.Name}/{CurrentTurn}", RandomSeed));
        int total = allowed.Sum(t => Math.Max(0, t.Weight));
        if (total <= 0) return null;
        int roll = random.Index(total);
        foreach (var type in allowed)
        {
            if (roll < type.Weight) return type;
            roll -= type.Weight;
        }
        return allowed[0];
    }

    private string SubmarineBattleTitle(CampaignBattleType type, bool fallback)
    {
        string title = PrettifyBattleKey(type.AttackerTitle);
        if (string.IsNullOrWhiteSpace(title)) title = $"{PrettifyBattle(type.Kind.ToString())}: {PrettifyBattle(type.Id)}";
        return title;
    }

    private string SubmarineBattleText(CampaignBattleType type)
    {
        string text = PrettifyBattleKey(type.AttackerText);
        return string.IsNullOrWhiteSpace(text) ? $"{PrettifyBattle(type.Kind.ToString())}: {PrettifyBattle(type.Id)}" : text;
    }

    /// <summary>
    /// Starts an interactive submarine action: the chosen boat attacks enemy transports while enemy escorts try to
    /// detect and depth-charge it. Each round the player picks Attack, Evade or Withdraw.
    /// </summary>
    public bool TryStartSubmarineBattle(NationState attacker, string submarineName, NationState enemy, out string? problem)
    {
        problem = null;
        EnsureSubmarineLocations();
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
        var battleType = PickSubmarineBattleType(attacker, enemy, sub);
        int maxEscorts = battleType is not null && battleType.MaxDefenders > 0 ? Math.Clamp(battleType.MaxDefenders, 1, 5) : 5;
        var escorts = enemy.Fleet.Where(IsDeployable)
            .OrderBy(s => s.ShipClass is "dd" or "tb" ? 0 : 1)
            .ThenByDescending(s => s.Spec.Tonnage)
            .Take(maxEscorts).ToArray();
        int transports = 4 + Math.Min(6, (int)MathF.Round(spec.Attack));
        if (battleType is not null && battleType.AttackerTransports.Max > 0)
        {
            var rnd = new BattleRandom(AiPersonality.Mix($"subcount/{attacker.Id}/{enemy.Id}/{sub.Name}/{CurrentTurn}", RandomSeed));
            transports = battleType.AttackerTransports.Min + rnd.Index(battleType.AttackerTransports.Max - battleType.AttackerTransports.Min + 1);
        }
        var state = new SubmarineBattleState
        {
            AttackerNationId = attacker.Id, DefenderNationId = enemy.Id,
            SubmarineName = sub.Name, SubmarineClassId = sub.ClassId,
            EscortNames = escorts.Select(s => s.Name).ToList(),
            LocationId = sub.LocationId ?? PrimaryLocation(enemy), StartedTurn = CurrentTurn,
            SubmarineHull = MathF.Max(10f, spec.HullStrength * 10f),
            EscortHull = escorts.Sum(s => 12f + s.Spec.Tonnage / 4000f),
            Transports = Math.Max(1, transports),
            BattleTypeId = battleType?.Id,
            MissionTitle = battleType is null ? "Submarine raid" : SubmarineBattleTitle(battleType, true),
            MissionText = battleType is null ? "A boat attacks enemy shipping." : SubmarineBattleText(battleType),
        };
        state.Log.Add($"{attacker.DisplayName} boat {sub.Name} closes on {enemy.DisplayName} shipping near {state.LocationId} " +
            $"({state.EscortNames.Count} escorts, {state.Transports} transports{(battleType is null ? "" : $", {battleType.Id}")}).");
        if (!string.IsNullOrWhiteSpace(state.MissionText)) state.Log.Add(state.MissionText);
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
        state.LastAction = action.ToString();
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
            state.TorpedoHits += kills;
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
                state.EscortHits++;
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
            state.DepthChargesMissed++;
            state.Log.Add($"Round {state.Round}: depth charges miss {sub.Name}.");
            return;
        }
        float damage = 6f + state.EscortNames.Count * 3f;
        state.DepthChargeHits++;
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
    private void RunAiSubmarineConstruction(IReadOnlySet<string>? skipNations = null)
    {
        if (_submarineClasses.Count == 0) return;
        foreach (var nation in Nations)
        {
            if (nation.IsHuman || nation.IsDisabled || !nation.IsMajorPower || nation.ImportedEconomy is not null ||
                skipNations?.Contains(nation.Id) == true) continue;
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
