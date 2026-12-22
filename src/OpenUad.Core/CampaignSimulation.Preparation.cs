using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>What a pre-game preparation run changed before turn 0.</summary>
public sealed record PreparationSummary(
    int Months,
    int ShipsOrdered,
    int ShipsCommissioned,
    int SubmarinesOrdered,
    int TechnologiesCompleted,
    int EventsResolved,
    int MinorAlliancesFormed,
    int MinorWarsDeclared,
    IReadOnlyList<string> Reports);

public sealed partial class CampaignSimulation
{
    /// <summary>
    /// Simulates the selected pre-game preparation period month by month before turn 0: major-nation economy,
    /// research, shipyard work, transport recovery, crew progression, AI shipbuilding/fleet strategy, submarine
    /// construction, minor-nation progression/diplomacy, and auto-resolved random events. No battles or player
    /// decisions occur during preparation, and <see cref="CurrentTurn"/> is restored to 0 afterwards.
    /// </summary>
    public PreparationSummary SimulatePreparationMonths(
        LoadedGameData data,
        ShipCatalog catalog,
        int months,
        int maxShipsPerNation = 24,
        int maxConcurrentBuilds = 3,
        IReadOnlySet<string>? skipFleetNations = null,
        IReadOnlySet<string>? skipNations = null)
    {
        if (!IsAtTurnBoundary || Outcome is not null)
            throw new InvalidOperationException("Preparation months can only run on a fresh campaign before turn 0.");
        if (CurrentTurn != 0)
            throw new InvalidOperationException("Preparation months must start at turn 0.");
        if (months <= 0)
            return new PreparationSummary(0, 0, 0, 0, 0, 0, 0, 0, Array.Empty<string>());
        ConfigureAiShipbuilding(data, catalog, maxShipsPerNation, maxConcurrentBuilds, skipFleetNations);
        int originalTurn = CurrentTurn;
        var previousReports = _reports;
        var reports = new List<string>();
        _reports = reports;
        int shipsBefore = Nations.Sum(n => n.Fleet.Count);
        int subsBefore = Nations.Sum(n => n.Submarines.Count + n.SubmarineQueue.Count);
        int techBefore = Nations.Sum(n => n.Technologies.Count(t => t.IsResearched));
        int alliancesBefore = MinorAlliances.Count;
        int minorWarsBefore = MinorNations.Count(m => !m.IsDissolved && m.WarTargetId is { Length: > 0 });
        int ordered = 0, events = 0;
        var diffMult = EconomyEngine.ReadDifficultyMultipliers(Difficulty, Params);
        try
        {
            for (int step = months; step >= 1; step--)
            {
                CurrentTurn = -step;
                AdvanceCanals();
                RefreshHistoricalAdmiralNames();
                float popGrowthMod = Params.GetFloat("population_growth_modifier", 0.1f);
                double monthlyPopFactor = 1.0 + (popGrowthMod * 0.01 / 12.0);
                foreach (var province in Provinces)
                {
                    if (province.RevoltCooldown > 0) province.RevoltCooldown--;
                    province.Population *= monthlyPopFactor;
                }
                UpdateImportedPortFullness();
                UpdateOwnFleetsAtSea();
                double maxMajorBudget = Nations.Where(n => n.IsMajorPower)
                    .Select(n => n.StateBudget).DefaultIfEmpty().Max();
                foreach (var nation in Nations)
                {
                    if (!nation.IsMajorPower || nation.IsDisabled || skipNations?.Contains(nation.Id) == true) continue;
                    var econ = EconomyEngine.ApplyMonthlyTick(nation, Params, diffMult.AiIncome);
                    AdvanceImportedShipyard(nation);
                    AdvanceShipyardDevelopment(nation);
                    ResearchEngine.AdvanceOneMonth(nation, StartYear, CurrentTurn, maxMajorBudget, Params, Ruleset, diffMult.AiResearch);
                    ApplyImportedAiBudgets(nation, econ);
                    AdvanceTransportCapacity(nation);
                    DissipateTransportLosses(nation);
                    AdvanceSubmarineOrders(nation);
                    AdvanceShipsInService(nation);
                    ReplenishCrews(nation);
                    TrainCrews(nation);
                }
                AdvanceMinorNations();
                AdvanceMinorDiplomacy();
                RunAiSubmarineConstruction(skipNations);
                foreach (var nation in Nations.Where(n => n.IsMajorPower && !n.IsDisabled &&
                             skipNations?.Contains(n.Id) != true).ToArray())
                {
                    bool prepareFleet = !nation.IsHuman && skipFleetNations?.Contains(nation.Id) != true;
                    if (prepareFleet)
                    {
                        int slots = maxConcurrentBuilds - nation.Shipyard.Count;
                        if (slots > 0 && nation.Cash > 0d && nation.Personality is not null)
                        {
                            int year = CurrentDate.Year;
                            var random = new BattleRandom(AiPersonality.Mix($"{nation.Id}:ai_build:{CurrentTurn}", RandomSeed));
                            ordered += AiManageFleet(nation, data, catalog, year, prewarming: false,
                                maxOrders: Math.Min(2, slots), random, maxShipsPerNation);
                        }
                    }
                    AdvanceShipyard(nation);
                    if (prepareFleet) RunAiFleetStrategy(nation);
                }
                events += RollEventsForTurn(interactive: false, skipNations);
            }
        }
        finally
        {
            CurrentTurn = originalTurn;
            _reports = previousReports;
        }
        int commissioned = Nations.Sum(n => n.Fleet.Count) - shipsBefore;
        int subsAdded = Nations.Sum(n => n.Submarines.Count + n.SubmarineQueue.Count) - subsBefore;
        int techCompleted = Nations.Sum(n => n.Technologies.Count(t => t.IsResearched)) - techBefore;
        int alliancesAdded = MinorAlliances.Count - alliancesBefore;
        int minorWarsAdded = MinorNations.Count(m => !m.IsDissolved && m.WarTargetId is { Length: > 0 }) - minorWarsBefore;
        return new PreparationSummary(months, ordered, Math.Max(0, commissioned), Math.Max(0, subsAdded),
            Math.Max(0, techCompleted), events, Math.Max(0, alliancesAdded), Math.Max(0, minorWarsAdded), reports.ToArray());
    }
}
