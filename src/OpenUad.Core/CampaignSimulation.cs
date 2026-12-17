using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Data;
using UadCalendar;

namespace OpenUad.Core;

public sealed record NationTurnSnapshot(
    string NationId,
    double Cash,
    double MonthlyBudget,
    double TotalExpenses,
    double NetIncome,
    IReadOnlyList<string> CompletedTechs);

public sealed record TurnSummary(
    int Turn,
    int Year,
    int Month,
    string FormattedDuration,
    IReadOnlyList<NationTurnSnapshot> Nations,
    IReadOnlyList<(string NationA, string NationB, PeaceTriggerReason Reason)> PeaceTriggers)
{
    /// <summary>Fleet battles fought this turn, if the campaign has fleets and battle rules.</summary>
    public IReadOnlyList<(string Attacker, string Defender, FleetBattleResult Result)> Battles { get; init; }
        = Array.Empty<(string, string, FleetBattleResult)>();
}

/// <summary>
/// Deterministic, pure-.NET headless campaign simulation loop (Milestone 1).
/// Combines <see cref="UadCalendar"/> date math, <see cref="EconomyEngine"/>,
/// <see cref="ResearchEngine"/>, <see cref="DiplomacyEngine"/>, and province population ticks.
/// </summary>
public sealed class CampaignSimulation
{
    public int StartYear { get; }
    public int CurrentTurn { get; private set; }
    public CampaignDifficulty Difficulty { get; }
    public ParamStore Params { get; }
    public OpenUadRuleset Ruleset { get; }
    public List<NationState> Nations { get; } = new();
    public List<ProvinceState> Provinces { get; } = new();
    public List<DiplomaticRelation> Relations { get; } = new();

    private readonly Random _rng;
    // Random exposes no state. Replay its original calls, including their bounds, when loading.
    // Zero represents the parameterless battle seed draw. Positive values are exclusive peace cooldown bounds.
    private readonly List<int> _randomDraws = new();
    internal int RandomSeed { get; }
    internal IReadOnlyList<int> RandomDraws => _randomDraws;
    private (FleetEngagement Engagement, NationState First, NationState Second)? _pendingBattle;

    public bool HasPendingFleetBattle => _pendingBattle is not null;

    /// <summary>The battle rules (parameters and penetration table) used to fight fleet battles. Without them, no battles.</summary>
    public BattleRules? BattleRules { get; set; }

    /// <summary>How far apart fleets start, in metres.</summary>
    public float BattleRangeMeters { get; set; } = 8000f;

    public CampaignSimulation(
        int startYear,
        CampaignDifficulty difficulty,
        ParamStore parameters,
        OpenUadRuleset? ruleset = null,
        int seed = 1900)
    {
        if (startYear < 1 || startYear > 9999)
        {
            throw new ArgumentOutOfRangeException(nameof(startYear), "StartYear must be between 1 and 9999.");
        }
        StartYear = startYear;
        Difficulty = difficulty;
        Params = parameters;
        Ruleset = ruleset ?? new OpenUadRuleset();
        RandomSeed = seed;
        _rng = new Random(seed);
    }

    public DateTime CurrentDate => new DateTime(StartYear, 1, 1).AddMonths(CurrentTurn);

    internal void ReplayRandomDraws(IEnumerable<int> draws)
    {
        foreach (int bound in draws)
        {
            if (bound == 0) _rng.NextInt64();
            else _rng.Next(0, bound);
            _randomDraws.Add(bound);
        }
    }

    /// <summary>Sets the turn counter when continuing from a loaded save.</summary>
    public void RestoreTurn(int turn)
    {
        if (turn < 0) throw new ArgumentOutOfRangeException(nameof(turn));
        CurrentTurn = turn;
    }

    public string FormatDuration()
    {
        var dur = Ruleset.FixCampaignDurationTurn12
            ? CampaignDuration.ComputeOptionalFix(CurrentTurn)
            : CampaignDuration.ComputeVanilla(CurrentTurn);
        return $"{dur.Years} years, {dur.Months} months";
    }

    public TurnSummary NextTurn()
    {
        if (HasPendingFleetBattle) throw new InvalidOperationException("Finish the fleet battle before advancing the campaign.");
        CurrentTurn++;
        var diffMult = EconomyEngine.ReadDifficultyMultipliers(Difficulty, Params);
        double maxMajorBudget = Nations.Count > 0 ? Nations.Max(n => n.StateBudget) : 0.0;

        // 1. Province population growth tick
        float popGrowthMod = Params.GetFloat("population_growth_modifier", 0.1f);
        double monthlyPopFactor = 1.0 + (popGrowthMod * 0.01 / 12.0);
        foreach (var prov in Provinces)
        {
            prov.Population *= monthlyPopFactor;
        }

        // 2. Economy & Research ticks per nation
        var nationSnapshots = new List<NationTurnSnapshot>(Nations.Count);
        var byId = Nations.ToDictionary(n => n.Id, StringComparer.Ordinal);
        foreach (var nation in Nations)
        {
            var econ = EconomyEngine.ApplyMonthlyTick(nation, Params, diffMult.AiIncome);
            var completed = ResearchEngine.AdvanceOneMonth(
                nation, StartYear, CurrentTurn, maxMajorBudget, Params, Ruleset, diffMult.AiResearch);
            nationSnapshots.Add(new NationTurnSnapshot(
                nation.Id,
                nation.Cash,
                econ.MonthlyBudget,
                econ.TotalExpenses,
                econ.NetMonthlyIncome,
                completed));
        }

        // 3. Diplomacy, blockades, and peace eligibility checks
        var peaceTriggers = new List<(string, string, PeaceTriggerReason)>();
        var battles = new List<(string, string, FleetBattleResult)>();
        foreach (var rel in Relations)
        {
            if (byId.TryGetValue(rel.NationA, out var na) && byId.TryGetValue(rel.NationB, out var nb))
            {
                DiplomacyEngine.TickWarAndBlockades(rel, na, nb, Params);
                var reason = DiplomacyEngine.EvaluatePeaceEligibility(rel, Params);
                if (reason != PeaceTriggerReason.None)
                {
                    peaceTriggers.Add((rel.NationA, rel.NationB, reason));
                }
                if (rel.AtWar && BattleRules is { } rules &&
                    ResolveFleetBattle(na, nb, rules, BattleRangeMeters, NextBattleSeed()) is { } battle)
                {
                    battles.Add((na.Id, nb.Id, battle));
                }
            }
        }

        // 4. Repairs: survivors recover readiness while they are not fighting.
        foreach (var nation in Nations)
        {
            for (int i = 0; i < nation.Fleet.Count; i++)
            {
                var ship = nation.Fleet[i];
                if (!ship.IsSunk && ship.Condition < 1f)
                    nation.Fleet[i] = ship with { Condition = MathF.Min(1f, ship.Condition + RepairPerTurn) };
            }
        }

        var dt = CurrentDate;
        return new TurnSummary(CurrentTurn, dt.Year, dt.Month, FormatDuration(), nationSnapshots, peaceTriggers) { Battles = battles };
    }

    /// <summary>
    /// Fights two nations' fleets, applies the losses to their fleets and returns the result.
    /// Sunk ships leave the fleet; survivors lose condition in proportion to the damage they took.
    /// </summary>
    public FleetBattleResult? ResolveFleetBattle(NationState first, NationState second, BattleRules rules, float rangeMeters, ulong seed)
    {
        var engagement = BeginFleetBattle(first, second, rules, rangeMeters, seed);
        if (engagement is null) return null;
        try
        {
            engagement.Resolve();
        }
        catch
        {
            _pendingBattle = null;
            throw;
        }
        return CompleteFleetBattle(engagement);
    }

    public FleetEngagement? BeginFleetBattle(NationState first, NationState second, BattleRules rules, float rangeMeters,
        ulong seed, float maxSeconds = BattleResolver.DefaultMaxSeconds)
    {
        if (HasPendingFleetBattle || ReferenceEquals(first, second)) return null;
        var a = first.Fleet.Where(s => !s.IsSunk && s.Condition > 0f).ToList();
        var b = second.Fleet.Where(s => !s.IsSunk && s.Condition > 0f).ToList();
        if (a.Count == 0 || b.Count == 0) return null;
        var engagement = BattleResolver.Start(rules, a, b, rangeMeters, seed, maxSeconds);
        _pendingBattle = (engagement, first, second);
        return engagement;
    }

    /// <summary>Releases an encounter whose tactical view could not open.</summary>
    public void CancelUnstartedFleetBattle(FleetEngagement engagement)
    {
        if (ReferenceEquals(_pendingBattle?.Engagement, engagement) && engagement.Simulation.Time == 0f)
            _pendingBattle = null;
    }

    /// <summary>Applies the finished pending encounter once and unlocks the campaign.</summary>
    public FleetBattleResult? CompleteFleetBattle(FleetEngagement engagement)
    {
        if (_pendingBattle is not { } pending || !ReferenceEquals(pending.Engagement, engagement) ||
            engagement.Result is not { } result) return null;

        for (int i = 0; i < result.Ships.Count; i++)
        {
            var outcome = result.Ships[i];
            var fleet = (outcome.Side == 0 ? pending.First : pending.Second).Fleet;
            var original = engagement.Fleet[i];
            int index = fleet.FindIndex(ship => ReferenceEquals(ship, original));
            if (index < 0) continue;
            if (outcome.Sunk) fleet.RemoveAt(index);
            else fleet[index] = original with { Condition = Math.Clamp(original.Condition * (1f - outcome.DamageShare), 0f, 1f) };
        }

        var war = Relations.Find(r => r.AtWar &&
            ((r.NationA == pending.First.Id && r.NationB == pending.Second.Id) ||
             (r.NationA == pending.Second.Id && r.NationB == pending.First.Id)));
        if (war is not null && result.Winner >= 0)
        {
            string winner = result.Winner == 0 ? pending.First.Id : pending.Second.Id;
            war.VictoryPointsA += winner == war.NationA ? 10f : -5f;
            war.VictoryPointsB += winner == war.NationB ? 10f : -5f;
        }
        _pendingBattle = null;
        return result;
    }

    private const float RepairPerTurn = 0.05f;

    private ulong NextBattleSeed()
    {
        _randomDraws.Add(0);
        return (ulong)_rng.NextInt64();
    }

    private int NextPeaceCooldown(int max)
    {
        _randomDraws.Add(max);
        return _rng.Next(0, max);
    }

    public int DeclinePeaceOffer(DiplomaticRelation relation)
    {
        int cd = DiplomacyEngine.RollDeclinedPeaceCooldown(NextPeaceCooldown, Params, Ruleset);
        relation.PeaceOfferCooldownTurns = cd;
        return cd;
    }
}
