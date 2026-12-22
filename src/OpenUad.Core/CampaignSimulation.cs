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
    /// <summary>Human-readable campaign events of the month (politics, diplomacy, shipyards, invasions, battles).</summary>
    public IReadOnlyList<string> Reports { get; init; } = Array.Empty<string>();
    /// <summary>The campaign's outcome, set when this turn ended the campaign.</summary>
    public CampaignOutcome? Outcome { get; init; }
}

/// <summary>A player decision during a campaign turn, with both fleets in deployment order.</summary>
public sealed record WartimeEncounter(
    NationState Player,
    NationState Opponent,
    IReadOnlyList<FleetShip> AvailableShips,
    IReadOnlyList<FleetShip> OpposingShips)
{
    /// <summary>The battle type drawn for this encounter, when the campaign has battle types.</summary>
    public CampaignBattleType? BattleType { get; init; }
    /// <summary>The id of the attacking nation in the battle type's terms, when a type was drawn.</summary>
    public string? AttackerId { get; init; }
    public string MissionTitle { get; init; } = "";
    public string MissionText { get; init; } = "";
    public bool CanDelay { get; init; } = true;
    public bool CanWithdraw { get; init; } = true;
    public float EscalationChance { get; init; }
    public float WithdrawChance { get; init; }
    public int DelayedCount { get; init; }
    public bool Escalated { get; init; }
}

/// <summary>
/// Deterministic, pure-.NET headless campaign simulation loop (Milestone 1).
/// Combines <see cref="UadCalendar"/> date math, <see cref="EconomyEngine"/>,
/// <see cref="ResearchEngine"/>, <see cref="DiplomacyEngine"/>, and province population ticks.
/// </summary>
public sealed partial class CampaignSimulation
{
    public int StartYear { get; }
    public int CurrentTurn { get; private set; }
    public CampaignDifficulty Difficulty { get; }
    public ParamStore Params { get; }
    public OpenUadRuleset Ruleset { get; }
    public List<NationState> Nations { get; } = new();
    public List<ProvinceState> Provinces { get; } = new();
    public List<DiplomaticRelation> Relations { get; } = new();
    /// <summary>Medium nations kept for minor alliances (table-built campaigns only).</summary>
    public List<MinorNation> MinorNations { get; } = new();
    public List<MinorAllianceState> MinorAlliances { get; } = new();
    /// <summary>Defensive pacts between simulated minor nations.</summary>
    public List<MinorPactState> MinorPacts { get; } = new();
    /// <summary>Recent resolved minor-nation surface actions (abstract tactical records).</summary>
    public List<MinorBattleState> MinorBattles { get; } = new();
    /// <summary>Calls to arms waiting for the player's answer.</summary>
    public List<AllianceCallToArms> CallToArms { get; } = new();
    /// <summary>Active naval invasions and conquest events.</summary>
    public List<ConquestEvent> ConquestEvents { get; } = new();
    /// <summary>Ongoing land battles over provinces.</summary>
    public List<ProvinceBattle> ProvinceBattles { get; } = new();

    private readonly Random _rng;
    // Random exposes no state. Replay its original calls, including their bounds, when loading.
    // Zero represents the parameterless battle seed draw. Positive values are exclusive peace cooldown bounds.
    private readonly List<int> _randomDraws = new();
    internal int RandomSeed { get; }
    internal IReadOnlyList<int> RandomDraws => _randomDraws;
    private (FleetEngagement Engagement, NationState First, NationState Second)? _pendingBattle;
    private (WartimeEncounter Offer, BattleRules Rules, float Range, ulong Seed, CampaignBattleType? Type, string? AttackerId)? _encounter;
    private TurnProgress? _turn;
    private List<string>? _reports;
    internal List<string>? LastReports => _reports;

    public bool HasPendingFleetBattle => _pendingBattle is not null;
    public bool IsAtTurnBoundary => _turn is null && !HasPendingFleetBattle;
    public WartimeEncounter? PendingWartimeEncounter => _encounter?.Offer;
    /// <summary>The campaign's outcome once it has ended; null while the campaign is still running.</summary>
    public CampaignOutcome? Outcome { get; internal set; }

    private sealed class TurnProgress(
        bool interactive, Dictionary<string, NationState> nations, List<NationTurnSnapshot> snapshots)
    {
        public bool Interactive { get; } = interactive;
        public Dictionary<string, NationState> Nations { get; } = nations;
        public List<NationTurnSnapshot> Snapshots { get; } = snapshots;
        public int NextRelation { get; set; }
        public List<(string, string, FleetBattleResult)> Battles { get; } = new();
    }

    /// <summary>The battle rules (parameters and penetration table) used to fight fleet battles. Without them, no battles.</summary>
    public BattleRules? BattleRules { get; set; }

    /// <summary>
    /// The battle conditions table. When set, every fleet battle rolls its daytime, weather, wind and sea from its seed;
    /// otherwise battles are fought on a calm, clear day.
    /// </summary>
    public BattleConditionOptions? BattleConditionTable { get; set; }

    /// <summary>
    /// The campaign battle types. When set, each wartime meeting draws one, which decides the ships each side brings
    /// and the starting range; a meeting no type fits (or any meeting, when the list is empty) is not fought.
    /// </summary>
    public IReadOnlyList<CampaignBattleType>? BattleTypes { get; set; }

    /// <summary>
    /// Builds a transport for a nation's side of a convoy battle (the nation and the transport's number in the battle).
    /// 'random' is a seeded per-transport draw — the vanilla lottery on hull tonnage — which the factory should use so
    /// replays match everywhere. Returning null skips the slot. Transports exist only for the battle; without a
    /// factory, battle types that need transports are not drawn.
    /// </summary>
    public Func<NationState, int, BattleRandom, FleetShip?>? TransportFactory { get; set; }

    /// <summary>Gives the computer nations their personalities by the ruleset's historical AI choice.</summary>
    public void AssignPersonalities(LoadedGameData data)
    {
        AiPersonality.Assign(Nations, data, Ruleset.HistoricalAi, RandomSeed);
        AssignAdmiralNames(data);
    }

    /// <summary>How far apart fleets start, in metres, when no battle type decides it.</summary>
    public float BattleRangeMeters { get; set; } = 8000f;
    public IReadOnlyList<SavedTaskForce> ImportedTaskForces { get; internal set; } = Array.Empty<SavedTaskForce>();
    public IReadOnlyList<SavedPort> ImportedPorts { get; internal set; } = Array.Empty<SavedPort>();
    public IReadOnlyList<SavedSeaArea> ImportedSeaAreas { get; internal set; } = Array.Empty<SavedSeaArea>();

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

    public TurnSummary NextTurn() => StartTurn(interactive: false)!;

    /// <summary>Advances a month until an eligible player fleet must deploy or the turn finishes.</summary>
    public TurnSummary? BeginInteractiveTurn() => StartTurn(interactive: true);

    private TurnSummary? StartTurn(bool interactive)
    {
        if (!IsAtTurnBoundary) throw new InvalidOperationException("Finish the current turn or battle before advancing the campaign.");
        var byId = Nations.ToDictionary(n => n.Id, StringComparer.Ordinal);
        CurrentTurn++;
        _reports = new List<string>();
        AdvanceCanals();
        RefreshHistoricalAdmiralNames();
        RefreshBlockadeIncomeFlags();
        var diffMult = EconomyEngine.ReadDifficultyMultipliers(Difficulty, Params);
        double maxMajorBudget = Nations.Where(n => n.IsMajorPower).Select(n => n.StateBudget).DefaultIfEmpty().Max();

        // 1. Province population growth tick
        float popGrowthMod = Params.GetFloat("population_growth_modifier", 0.1f);
        double monthlyPopFactor = 1.0 + (popGrowthMod * 0.01 / 12.0);
        foreach (var prov in Provinces)
        {
            if (prov.RevoltCooldown > 0) prov.RevoltCooldown--;
            prov.Population *= monthlyPopFactor;
        }

        // 2. Economy & Research ticks per nation
        UpdateImportedPortFullness();
        UpdateOwnFleetsAtSea();
        var nationSnapshots = new List<NationTurnSnapshot>(Nations.Count);
        foreach (var nation in Nations)
        {
            if (!nation.IsMajorPower || nation.IsDisabled) continue;
            var econ = EconomyEngine.ApplyMonthlyTick(nation, Params, diffMult.AiIncome);
            AdvanceImportedShipyard(nation);
            AdvanceShipyardDevelopment(nation);
            var completed = ResearchEngine.AdvanceOneMonth(
                nation, StartYear, CurrentTurn, maxMajorBudget, Params, Ruleset, diffMult.AiResearch);
            // The original resolves research with the budget carried into the turn, then runs the AI budget
            // passes for the budget the next turn's save carries (and next month's expenses/research use).
            ApplyImportedAiBudgets(nation, econ);
            AdvanceTransportCapacity(nation);
            DissipateTransportLosses(nation);
            nationSnapshots.Add(new NationTurnSnapshot(
                nation.Id,
                nation.Cash,
                econ.MonthlyBudget,
                econ.TotalExpenses,
                econ.NetMonthlyIncome,
                completed));
        }

        UpdateMinorAlliances(byId);
        AdvanceMinorNations();
        AdvanceMinorDiplomacy();
        AdvanceMinorTaskForces();
        RunAiSubmarineConstruction();
        ProcessAiDiplomacy();
        RollEventsForTurn(interactive);
        ReplenishImportedFuelInPorts();
        AdvanceImportedTaskForcePaths();
        AdvanceFleetOrders(byId);
        AdvanceTaskForces(byId);
        ResolveMinorTaskForceBattles();
        AdvanceSubmarineRoutes();
        AdvanceMineWarfare();
        _turn = new TurnProgress(interactive, byId, nationSnapshots);
        try
        {
            return ResumeInteractiveTurn();
        }
        finally
        {
            // The headless API has no caller-driven resume. Release it even if resolution throws.
            if (!interactive) _turn = null;
        }
    }

    /// <summary>Continues after collecting a battle result. Null means another deployment decision awaits.</summary>
    public TurnSummary? ResumeInteractiveTurn()
    {
        if (_turn is not { } turn || _encounter is not null || HasPendingFleetBattle)
            throw new InvalidOperationException("A turn can resume only after its pending encounter has been resolved.");

        // Diplomacy and engagements share relation order. Later encounters see earlier losses.
        while (turn.NextRelation < Relations.Count)
        {
            var rel = Relations[turn.NextRelation++];
            if (!turn.Nations.TryGetValue(rel.NationA, out var na) ||
                !turn.Nations.TryGetValue(rel.NationB, out var nb)) continue;
            if (na.IsDisabled || nb.IsDisabled) continue;
            if (!Ruleset.FleetPositionBlockades || FleetTheatre is null)
                DiplomacyEngine.TickWarAndBlockades(rel, na, nb, Params);
            if (!rel.AtWar || BattleRules is not { } rules) continue;
            (FleetShip[] First, FleetShip[] Second)? taskForceMeeting = null;
            if (FleetTheatre is { } theatre)
            {
                bool stationMeeting = theatre.CanMeet(na.Id, nb.Id);
                if (!stationMeeting) taskForceMeeting = FindTaskForceMeeting(na, nb);
                if (!stationMeeting && taskForceMeeting is null) continue;
            }

            ulong seed = NextBattleSeed();
            if (ReferenceEquals(na, nb)) continue;
            var a = taskForceMeeting?.First ?? ReadyShips(na);
            var b = taskForceMeeting?.Second ?? ReadyShips(nb);
            if (a.Length == 0 || b.Length == 0) continue;
            float range = BattleRangeMeters;
            CampaignBattleType? battleType = null;
            string? attackerId = null;
            if (BattleTypes is { } types)
            {
                var stageable = types.Where(t => !t.IsSubmarine && (TransportFactory is not null || !t.NeedsTransports)).ToArray();
                if (CampaignBattleType.Plan(stageable, a, b, seed) is not { } plan) continue;
                bool firstAttacks = !plan.Swapped;
                a = WithReinforcements(na, plan.First, firstAttacks ? plan.Type.AttackerReinforcements : plan.Type.DefenderReinforcements,
                    firstAttacks, seed, 1);
                b = WithReinforcements(nb, plan.Second, firstAttacks ? plan.Type.DefenderReinforcements : plan.Type.AttackerReinforcements,
                    !firstAttacks, seed, 2);
                range = plan.RangeMeters;
                battleType = plan.Type;
                attackerId = plan.Swapped ? nb.Id : na.Id;
            }
            if (turn.Interactive && (na.IsHuman || nb.IsHuman))
            {
                // The tactical view always puts the player on side zero.
                var offer = na.IsHuman
                    ? new WartimeEncounter(na, nb, Array.AsReadOnly(a), Array.AsReadOnly(b)) { BattleType = battleType, AttackerId = attackerId }
                    : new WartimeEncounter(nb, na, Array.AsReadOnly(b), Array.AsReadOnly(a)) { BattleType = battleType, AttackerId = attackerId };
                offer = EnrichEncounter(offer, battleType, attackerId, 0, false);
                _encounter = (offer, rules, range, seed, battleType, attackerId);
                return null;
            }

            var engagement = StartBattle(na, nb, a, b, rules, range, seed, BattleResolver.DefaultMaxSeconds, battleType, attackerId);
            turn.Battles.Add((na.Id, nb.Id, ResolveBattle(engagement)));
        }

        // 4. Repairs, crew, shipyard work and maintenance at the end of the month.
        foreach (var nation in Nations)
        {
            if (nation.IsDisabled) continue;
            ReplenishCrews(nation);
            TrainCrews(nation);
            RunAiShipbuilding(nation);
            RunAiFleetStrategy(nation);
            AdvanceShipyard(nation);
            AdvanceSubmarineOrders(nation);
            AdvanceShipsInService(nation);
        }
        AdvanceProvinceChanges();
        AdvanceInternalPolitics();
        AdvanceSubmarineWarfare();
        AdvanceRandomConvoyEvents();

        var dt = CurrentDate;
        var peace = new List<(string, string, PeaceTriggerReason)>();
        foreach (var relation in Relations)
        {
            if (!turn.Nations.TryGetValue(relation.NationA, out var first) ||
                !turn.Nations.TryGetValue(relation.NationB, out var second)) continue;
            if (first.IsDisabled || second.IsDisabled) continue;
            AdvanceBlockadePhaseForRelation(relation, first, second, turn.Nations);
            var reason = EvaluatePeace(relation, first, second);
            if (reason != PeaceTriggerReason.None)
            {
                peace.Add((first.Id, second.Id, reason));
                // AI nations at war with each other settle when peace is due; a human keeps the choice.
                if (!first.IsHuman && !second.IsHuman && relation.AtWar && relation.PeaceOfferCooldownTurns <= 0)
                {
                    relation.AtWar = false;
                    relation.ABlockadesB = relation.BBlockadesA = false;
                    relation.PeaceOfferCooldownTurns = 0;
                    RemoveBlockadesForPair(relation);
                    Report("Diplomacy", $"Peace between {first.DisplayName} and {second.DisplayName}.");
                }
            }
        }
        ApplyBlockadeFlags();
        CheckCampaignEnd();
        var reports = _reports?.ToArray() ?? Array.Empty<string>();
        _turn = null;
        _reports = null;
        return new TurnSummary(CurrentTurn, dt.Year, dt.Month, FormatDuration(), turn.Snapshots, peace)
        {
            Battles = turn.Battles,
            Reports = reports,
            Outcome = Outcome,
        };
    }

    /// <summary>Commits the selected ready ships in fleet order using the turn's reserved battle seed.</summary>
    public FleetEngagement BeginWartimeBattle(IEnumerable<FleetShip> selected, float maxSeconds = BattleResolver.DefaultMaxSeconds)
    {
        if (_encounter is not { } pending || HasPendingFleetBattle)
            throw new InvalidOperationException("No wartime deployment is awaiting a decision.");
        var offer = pending.Offer;
        var requested = selected.ToArray();
        var chosen = new HashSet<FleetShip>(requested, ReferenceEqualityComparer.Instance);
        var deployment = offer.AvailableShips.Where(chosen.Contains).ToArray();
        if (deployment.Length == 0 || deployment.Length != requested.Length)
            throw new ArgumentException("Select at least one available ship and select each ship only once.", nameof(selected));
        return StartBattle(offer.Player, offer.Opponent, deployment, offer.OpposingShips,
            pending.Rules, pending.Range, pending.Seed, maxSeconds, pending.Type, pending.AttackerId);
    }

    public FleetBattleResult AutoResolveWartimeBattle(IEnumerable<FleetShip> selected) =>
        ResolveBattle(BeginWartimeBattle(selected));

    /// <summary>
    /// Fights two nations' fleets, applies the losses to their fleets and returns the result.
    /// Sunk ships leave the fleet; survivors lose condition in proportion to the damage they took.
    /// </summary>
    public FleetBattleResult? ResolveFleetBattle(NationState first, NationState second, BattleRules rules, float rangeMeters, ulong seed)
    {
        var engagement = BeginFleetBattle(first, second, rules, rangeMeters, seed);
        return engagement is null ? null : ResolveBattle(engagement);
    }

    private FleetBattleResult ResolveBattle(FleetEngagement engagement)
    {
        try
        {
            engagement.Resolve();
        }
        catch
        {
            _pendingBattle = null;
            throw;
        }
        return CompleteFleetBattle(engagement)!;
    }

    /// <summary>Applies hostile polygon/radius minefields at the meeting station to ships before the tactical fight.</summary>
    private void ApplyBattleMinefields(NationState first, NationState second, FleetEngagement engagement, ulong seed)
    {
        if (FleetTheatre is not { } theatre || engagement.Fleet.Count == 0) return;
        string? location = theatre.StationFor(first.Id)?.LocationId ?? theatre.StationFor(second.Id)?.LocationId;
        if (string.IsNullOrEmpty(location)) return;
        if (theatre.Map.FindPlace(location)?.Kind != CampaignPlaceKind.SeaArea) return;
        float spenting = Params.GetFloat("minefield_hit_spenting", 0.02f);
        float tacticalModifier = Params.GetFloat("minefield_tactical_hit_modifier", 0.5f);
        float damageFactor = Params.GetFloat("minefield_dmg_factor_ships", 0.06f) * Params.GetFloat("minefield_tactical_damage_factor", 1f);
        float floodingChance = Math.Clamp(Params.GetFloat("minefield_tactical_flood_chance", 0.35f), 0f, 1f);
        for (int i = 0; i < engagement.Fleet.Count && i < engagement.Simulation.Ships.Count; i++)
        {
            var owner = engagement.Fleet[i].Spec.Side == 0 ? first : second;
            var hostile = HostileMinefieldsAt(owner, location);
            if (hostile.Count == 0) continue;
            float strength = hostile.Sum(f => f.Strength);
            float chance = Math.Clamp(strength * spenting / 100f * tacticalModifier, 0f, 0.85f);
            if (chance <= 0f) continue;
            var random = new BattleRandom(AiPersonality.Mix($"battle-mine/{owner.Id}/{engagement.Fleet[i].Name}/{CurrentTurn}/{seed}", RandomSeed));
            if (random.NextFloat() >= chance) continue;
            float fraction = Math.Clamp(damageFactor, 0.01f, 0.35f);
            engagement.Simulation.ApplyMinePreBattleDamage(engagement.Simulation.Ships[i], fraction, floodingChance);
            Report("Mines", $"{owner.DisplayName}'s {engagement.Fleet[i].Name} struck a mine entering battle at {location}.");
        }
    }

    public FleetEngagement? BeginFleetBattle(NationState first, NationState second, BattleRules rules, float rangeMeters,
        ulong seed, float maxSeconds = BattleResolver.DefaultMaxSeconds)
    {
        if (!IsAtTurnBoundary || ReferenceEquals(first, second)) return null;
        var a = ReadyShips(first);
        var b = ReadyShips(second);
        return a.Length == 0 || b.Length == 0 ? null : StartBattle(first, second, a, b, rules, rangeMeters, seed, maxSeconds);
    }

    private FleetShip[] ReadyShips(NationState nation) =>
        nation.Fleet.Where(IsDeployable).ToArray();

    private FleetEngagement StartBattle(NationState first, NationState second, IReadOnlyList<FleetShip> a,
        IReadOnlyList<FleetShip> b, BattleRules rules, float rangeMeters, ulong seed, float maxSeconds, CampaignBattleType? battleType = null,
        string? attackerId = null)
    {
        var weather = BattleConditionTable?.Roll(seed);
        BattleObjectiveSet? objectives = null;
        if (battleType is not null)
        {
            // The original checks the player's objectives; when no player fights, OpenUAD checks the attacker's.
            int attackerSide = attackerId == second.Id && attackerId != first.Id ? 1 : 0;
            int mainSide = first.IsHuman ? 0 : second.IsHuman ? 1 : attackerSide;
            objectives = new BattleObjectiveSet(attackerSide, mainSide, battleType.AttackerObjectives,
                battleType.DefenderObjectives, battleType.DurationSeconds);
            // Each side brings its transports, a number drawn from the type's range for that side.
            if (TransportFactory is { } factory)
            {
                a = a.Concat(Transports(factory, first, attackerSide == 0 ? battleType.AttackerTransports : battleType.DefenderTransports, seed, 0)).ToArray();
                b = b.Concat(Transports(factory, second, attackerSide == 1 ? battleType.AttackerTransports : battleType.DefenderTransports, seed, 1)).ToArray();
            }
        }
        var engagement = BattleResolver.Start(rules, a, b, rangeMeters, seed, maxSeconds, weather?.Conditions, objectives);
        ApplyBattleMinefields(first, second, engagement, seed);
        // Transports make away from the enemy from the start.
        for (int i = 0; i < engagement.Fleet.Count; i++)
            if (engagement.Fleet[i].IsBattleTransport && !engagement.Simulation.Ships[i].Division.Retreating)
                engagement.Simulation.Retreat(engagement.Simulation.Ships[i].Division);
        engagement.Weather = weather;
        engagement.BattleType = battleType;
        // Campaign battles let the computer call a general retreat, as the original's do; custom battles never do.
        engagement.Simulation.GeneralRetreatAllowed = true;
        foreach (var (nation, side) in new[] { (first, 0), (second, 1) })
            if (nation.Personality is { } personality) engagement.Simulation.SetPersonality(side, personality.Offense, personality.Defense);
        _pendingBattle = (engagement, first, second);
        return engagement;
    }

    private static IEnumerable<FleetShip> Transports(Func<NationState, int, BattleRandom, FleetShip?> factory, NationState nation,
        (int Min, int Max) range, ulong seed, int side)
    {
        if (range.Max <= 0) yield break;
        // A deterministic draw from the battle's seed, separate for each side.
        ulong mixed = (seed ^ (0x9E3779B97F4A7C15UL * (ulong)(side + 1))) * 0xBF58476D1CE4E5B9UL;
        int count = range.Min + (int)((mixed >> 33) % (ulong)(range.Max - range.Min + 1));
        for (int i = 0; i < count; i++)
        {
            // Each transport gets its own seeded draw, so the factory's tonnage lottery replays identically.
            ulong slot = (mixed ^ ((ulong)i * 0xD1B54A32D192ED03UL)) * 0x94D049BB133111EBUL;
            if (factory(nation, i, new BattleRandom(slot)) is { } transport)
                yield return transport with { IsBattleTransport = true, ShipClass = CampaignBattleType.TransportClass };
        }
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

        var transportLosses = new List<TransportLossReport>();
        for (int i = 0; i < result.Ships.Count; i++)
        {
            var outcome = result.Ships[i];
            var ownerNation = outcome.Side == 0 ? pending.First : pending.Second;
            var otherNation = outcome.Side == 0 ? pending.Second : pending.First;
            var original = engagement.Fleet[i];
            // Battle-only transports never join a fleet, but their loss damages the nation's merchant capacity and income.
            if (outcome.Sunk && original.IsBattleTransport)
            {
                float displacement = original.Spec.Tonnage > 0f ? original.Spec.Tonnage
                    : original.CargoTons > 0f ? original.CargoTons : 15000f;
                transportLosses.Add(ApplyTransportShipLoss(ownerNation, otherNation, displacement));
                continue;
            }
            var fleet = ownerNation.Fleet;
            int index = fleet.FindIndex(ship => ReferenceEquals(ship, original));
            if (index < 0) continue;
            if (outcome.Sunk)
            {
                fleet.RemoveAt(index);
                ownerNation.ShipsLost++;
            }
            else
            {
                var after = original with { Condition = Math.Clamp(original.Condition * (1f - outcome.DamageShare), 0f, 1f) };
                // Ships burn fuel in battle as they do under way: imported ships from their saved state, OpenUAD's own
                // from their design's range.
                if (original.ImportedState is { Fuel: float fuel, RangeKm: int range } state && range > 0)
                    after = after with { ImportedState = state with { Fuel = ShipBattleResult.FuelAfter(fuel, outcome.FuelBurned, range) } };
                else if (original.ImportedState is null && original.RangeKm is int own && own > 0)
                    after = after with { Fuel = ShipBattleResult.FuelAfter(original.Fuel, outcome.FuelBurned, own) };
                // An imported ship keeps the crew it has left.
                if (after.ImportedState is { } crewState && outcome.CrewShareAfter is float share)
                    after = after with { ImportedState = crewState.Status == SavedVesselStatus.AtSea
                        ? crewState with { CrewPercent = share }
                        : CheckLowCrew(crewState with { CrewPercent = share }, Params) };
                fleet[index] = AfterBattleTraining(after, outcome);
            }
        }
        // Losses can empty room in a port.
        UpdateOwnFleetsAtSea();

        var war = Relations.Find(r => r.AtWar &&
            ((r.NationA == pending.First.Id && r.NationB == pending.Second.Id) ||
             (r.NationA == pending.Second.Id && r.NationB == pending.First.Id)));
        if (war is not null && result.Winner >= 0)
        {
            string winner = result.Winner == 0 ? pending.First.Id : pending.Second.Id;
            war.VictoryPointsA += winner == war.NationA ? 10f : -5f;
            war.VictoryPointsB += winner == war.NationB ? 10f : -5f;
        }
        var applied = transportLosses.Count == 0 ? result : result with { TransportLosses = transportLosses.AsReadOnly() };
        if (transportLosses.Count > 0)
        {
            var grouped = transportLosses.GroupBy(l => l.NationId)
                .Select(g => $"{g.First().NationName}: {g.Sum(x => x.TransportsLost)} transport(s) sunk, -{g.Sum(x => x.CapacityLost):F1}% transport capacity");
            Report("Battle", $"{pending.First.DisplayName} vs {pending.Second.DisplayName} convoy losses - {string.Join("; ", grouped)}.");
        }
        _pendingBattle = null;
        if (_encounter is not null)
        {
            _turn!.Battles.Add((pending.First.Id, pending.Second.Id, applied));
            _encounter = null;
        }
        return applied;
    }

    /// <summary>
    /// Applies one lost merchant transport to a nation, following the game's transport-loss model:
    /// capacity falls by <c>tr_loss_factor</c> scaled by annual income, and while below full the loss adds
    /// income and GDP penalties (<c>tr_loss_income_modifier</c>/<c>tr_loss_gdp_modifier</c>) and awards the enemy
    /// <c>avoid_per_tr_vp</c> war score.
    /// </summary>
    public TransportLossReport ApplyTransportShipLoss(NationState owner, NationState? enemy, float displacement = -1f)
    {
        if (displacement <= 0f) displacement = 15000f;
        float ratio = TransportRatio(owner);
        float income = owner.ImportedAnnualIncomeEstimate is double importedIncome && importedIncome > 0
            ? (float)importedIncome : (float)Math.Max(1d, owner.StateBudget);
        float scale = 1f + 59f * Math.Clamp(income * 2e-12f, 0f, 1f);
        float decrement = Params.GetFloat("tr_loss_factor", 1f) / MathF.Max(1e-9f, income * 1e-6f) * scale;
        float before = ratio;
        ratio = Math.Clamp(ratio - decrement, 0f, 2f);
        owner.TransportCapacity = ratio * 100f;
        owner.TransportsLost++;
        float incomePenalty = 0f, gdpPenalty = 0f, vp = 0f;
        if (ratio < 1f)
        {
            incomePenalty = Params.GetFloat("tr_loss_income_modifier", 1e-7f) * displacement;
            gdpPenalty = Params.GetFloat("tr_loss_gdp_modifier", 2e-7f) * displacement;
            owner.TransportIncomeLoss += incomePenalty;
            owner.TransportGdpLoss += gdpPenalty;
            if (enemy is not null)
            {
                var relation = Relations.FirstOrDefault(r =>
                    (r.NationA == owner.Id && r.NationB == enemy.Id) || (r.NationA == enemy.Id && r.NationB == owner.Id));
                if (relation is not null)
                {
                    vp = Params.GetFloat("avoid_per_tr_vp", 25f);
                    if (relation.NationA == enemy.Id) relation.VictoryPointsA += vp; else relation.VictoryPointsB += vp;
                }
            }
        }
        SyncImportedTransportState(owner, ratio);
        return new TransportLossReport(owner.Id, owner.DisplayName, 1, displacement, (before - ratio) * 100f,
            incomePenalty, gdpPenalty, vp);
    }

    /// <summary>Transport capacity as a 0-2 ratio (1 is full), using an imported campaign's saved economy when present.</summary>
    public float TransportRatio(NationState nation) =>
        nation.ImportedEconomy is { } economy ? Math.Clamp(economy.TransportCapacityRatio, 0f, 2f)
            : Math.Clamp(nation.TransportCapacity / 100f, 0f, 2f);

    private void SyncImportedTransportState(NationState nation, float ratio)
    {
        if (nation.ImportedEconomy is not { } economy) return;
        nation.ImportedEconomy = economy with
        {
            TransportCapacityRatio = ratio,
            TransportIncomeLoss = nation.TransportIncomeLoss,
            TransportGdpLoss = nation.TransportGdpLoss,
        };
    }

    /// <summary>Convoy-loss penalties dissipate monthly and damaged capacity recovers toward full.</summary>
    private void DissipateTransportLosses(NationState nation)
    {
        float step = Params.GetFloat("trLossesDissipateStep", 0.05f);
        if (step <= 0f) return;
        // Only recover capacity that convoy losses (or imported saved transport loss) damaged; a campaign's
        // manually set transport capacity is left alone.
        bool hadConvoyLoss = nation.TransportsLost > 0 || nation.TransportIncomeLoss > 0f || nation.TransportGdpLoss > 0f;
        bool changed = false;
        if (nation.TransportIncomeLoss > 0f)
        {
            nation.TransportIncomeLoss = MathF.Max(0f, nation.TransportIncomeLoss - step);
            changed = true;
        }
        if (nation.TransportGdpLoss > 0f)
        {
            nation.TransportGdpLoss = MathF.Max(0f, nation.TransportGdpLoss - step);
            changed = true;
        }
        float ratio = TransportRatio(nation);
        if (hadConvoyLoss && ratio < 1f)
        {
            ratio = MathF.Min(1f, ratio + step);
            nation.TransportCapacity = ratio * 100f;
            changed = true;
        }
        if (changed) SyncImportedTransportState(nation, ratio);
    }

    private const float RepairPerTurn = 0.05f;

    private ulong NextBattleSeed()
    {
        _randomDraws.Add(0);
        return (ulong)_rng.NextInt64();
    }

    private int NextCampaignInt(int max)
    {
        _randomDraws.Add(max);
        return _rng.Next(0, max);
    }

    public int DeclinePeaceOffer(DiplomaticRelation relation)
    {
        int cd = DiplomacyEngine.RollDeclinedPeaceCooldown(NextCampaignInt, Params, Ruleset);
        relation.PeaceOfferCooldownTurns = cd;
        return cd;
    }

    private bool CanChangeRelations(DiplomaticRelation relation, out NationState first, out NationState second)
    {
        first = null!;
        second = null!;
        if (!IsAtTurnBoundary || relation.NationA == relation.NationB || !Relations.Contains(relation) ||
            Nations.Find(nation => nation.Id == relation.NationA) is not { } a ||
            Nations.Find(nation => nation.Id == relation.NationB) is not { } b) return false;
        first = a;
        second = b;
        return first.IsHuman || second.IsHuman;
    }

    public bool TryDeclareWar(DiplomaticRelation relation)
    {
        if (relation.AtWar || !CanChangeRelations(relation, out _, out _)) return false;
        return DeclareWar(relation, Nations.FirstOrDefault(n => n.IsHuman)?.Id, "Declaration of war");
    }

    public PeaceTriggerReason GetPeaceOffer(DiplomaticRelation relation) =>
        CanChangeRelations(relation, out var first, out var second)
            ? EvaluatePeace(relation, first, second) : PeaceTriggerReason.None;

    private PeaceTriggerReason EvaluatePeace(DiplomaticRelation relation, NationState first, NationState second)
    {
        var reason = DiplomacyEngine.EvaluatePeaceEligibility(relation, Params);
        if (reason != PeaceTriggerReason.None || !Ruleset.PeaceAfterFleetDefeat || !relation.AtWar ||
            relation.PeaceOfferCooldownTurns > 0) return reason;
        // A small standalone scenario can end when one fleet has been destroyed.
        bool firstVictory = relation.VictoryPointsA > 0f && HasReadyShips(first) && second.Fleet.Count == 0;
        bool secondVictory = relation.VictoryPointsB > 0f && HasReadyShips(second) && first.Fleet.Count == 0;
        return firstVictory || secondVictory ? PeaceTriggerReason.FleetDefeated : PeaceTriggerReason.None;
    }

    public bool TryResolvePeaceOffer(DiplomaticRelation relation, bool accept, out int cooldown, bool demandReparations = false)
    {
        cooldown = 0;
        if (GetPeaceOffer(relation) == PeaceTriggerReason.None) return false;
        if (!accept)
        {
            cooldown = DeclinePeaceOffer(relation);
            return true;
        }
        if (demandReparations && CanDemandReparations(relation, out string? loserId) && Nation(loserId) is { } loser)
        {
            var human = Nations.FirstOrDefault(n => n.IsHuman);
            if (human is not null) ApplyReparations(human, loser);
        }
        relation.AtWar = false;
        relation.ABlockadesB = relation.BBlockadesA = false;
        relation.PeaceOfferCooldownTurns = 0;
        relation.ActionCooldowns = new int[6];
        relation.Tension = Math.Max(relation.Tension, -50f);
        CallToArms.RemoveAll(c => c.EnemyId == relation.NationA || c.EnemyId == relation.NationB);
        return true;
    }
}
