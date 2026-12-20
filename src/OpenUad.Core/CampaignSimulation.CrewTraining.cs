using System;
using System.Collections.Generic;
using System.Globalization;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    /// <summary>A ship's crew training, 0 to 100: the saved value for an imported ship, otherwise its own.</summary>
    public static float CrewTrainingOf(FleetShip ship) =>
        ship.ImportedState?.CrewTraining is float saved && float.IsFinite(saved) ? saved
        : ship.CrewTraining is float own && float.IsFinite(own) ? own
        : float.IsFinite(ship.Spec.CrewTrainingAmount) ? ship.Spec.CrewTrainingAmount : 0f;

    internal static FleetShip WithCrewTraining(FleetShip ship, float training) =>
        ship.ImportedState is { CrewTraining: float saved } state && float.IsFinite(saved)
            ? ship with { ImportedState = state with { CrewTraining = training } }
            : ship with { CrewTraining = training };

    /// <summary>
    /// The month's training for a crew. Funds move it between the lowest and highest monthly change, a ship at sea
    /// gains more, and the change is scaled by a random amount. Training can only rise to the ceiling, and a crew
    /// already above it keeps what it has.
    /// </summary>
    internal static float TrainedCrew(float current, float budget, bool atSea, float roll, ParamStore parameters,
        float efficiency = 1f, float ceilingMod = 1f)
    {
        float least = parameters.GetFloat("min_training_points", -5f);
        // Technology's training efficiency raises the most a month can teach, and its crew training raises the ceiling.
        float most = parameters.GetFloat("max_training_points", 5f) * efficiency * (atSea ? 1.15f : 1f);
        float gain = (least + (most - least) * Math.Clamp(budget, 0f, 1f)) * roll;
        float ceiling = ceilingMod * parameters.GetFloat("base_max_crew_training", 25f);
        if (!float.IsFinite(current)) current = 0f;
        if (current + gain <= ceiling || gain < 0f) return Math.Clamp(current + gain, 0f, 100f);
        return ceiling <= current ? current : ceiling;
    }

    /// <summary>
    /// What a battle teaches a crew: damage done to the enemy adds training, while damage taken and crew lost take it
    /// away, within the battle limits. A ship held back in the limited role learns half as much.
    /// </summary>
    internal static float BattleExperience(float dealt, float taken, float crewLost, bool limited, ParamStore parameters)
    {
        float gain = parameters.GetFloat("ship_enemy_damage_training_modifier", 0.00125f) * dealt -
            (parameters.GetFloat("ship_own_damage_training_modifier", 0.00125f) * taken +
             parameters.GetFloat("ship_crew_loses_training_modifier", 0.1f) * crewLost);
        if (!float.IsFinite(gain)) return 0f;
        gain = Math.Clamp(gain, parameters.GetFloat("battle_training_points_min", -10f), parameters.GetFloat("battle_training_points_max", 10f));
        return limited ? gain * parameters.GetFloat("limited_training_modifier", 0.5f) : gain;
    }

    // The game's limited campaign role.
    private const int LimitedRole = 2;

    internal FleetShip AfterBattleTraining(FleetShip ship, ShipBattleResult outcome)
    {
        float gain = BattleExperience(outcome.DamageDealt, outcome.DamageTaken, outcome.CrewLost,
            ship.ImportedState?.Role == LimitedRole, Params);
        return gain == 0f ? ship : WithCrewTraining(ship, Math.Clamp(CrewTrainingOf(ship) + gain, 0f, 100f));
    }

    /// <summary>
    /// The game's crew check: a ship with less than <c>min_crew_threshold</c> of its crew aboard is laid up short of
    /// crew, unless it is sunk, scrapped or mothballed. A ship that was short of crew and has enough again returns to
    /// port, or to repairs if those are unfinished; a mothballed ship that has its crew starts commissioning.
    /// </summary>
    internal static SavedVesselState CheckLowCrew(SavedVesselState state, ParamStore parameters)
    {
        float share = state.CrewPercent is float aboard && float.IsFinite(aboard) ? aboard : 1f;
        if (share < parameters.GetFloat("min_crew_threshold", 0.3f))
            return state.Status is SavedVesselStatus.Sunk or SavedVesselStatus.Scrapped or SavedVesselStatus.Mothballed
                ? state : state with { Status = SavedVesselStatus.LowCrew };
        return state.Status switch
        {
            SavedVesselStatus.LowCrew => state with
                { Status = state.RepairProgress == 100f ? SavedVesselStatus.InPort : SavedVesselStatus.Repairing },
            SavedVesselStatus.Mothballed => state with { Status = SavedVesselStatus.Commissioning, RepairProgress = 0f },
            _ => state,
        };
    }

    /// <summary>
    /// A ship can be sent into battle when it is available and has at least <c>min_crew_threshold</c> of its crew
    /// aboard. A ship at sea keeps its status until it docks, so its crew is checked here instead.
    /// </summary>
    internal bool IsDeployable(FleetShip ship) => ship.IsAvailable &&
        !(ship.ImportedState is { CrewPercent: float share } && float.IsFinite(share) &&
          share < Params.GetFloat("min_crew_threshold", 0.3f));

    /// <summary>
    /// Each month crews short of men are filled from the nation's crew pool: a ship laid up short of crew takes a full
    /// complement, and one in port or under repair takes what it is missing. New men bring the pool's training with
    /// them. A pool no larger than the need gives nothing. Only ships in port, under repair or laid up short of crew are
    /// touched: ships at sea wait until they dock, and ships building, mothballed or gone are left alone.
    /// </summary>
    private void ReplenishCrews(NationState nation)
    {
        for (int i = 0; i < nation.Fleet.Count; i++)
        {
            var ship = nation.Fleet[i];
            if (ship.IsSunk || ship.ImportedState is not { CrewPercent: float share } original || !float.IsFinite(share) ||
                ship.Spec.TotalCrew <= 0f ||
                original.Status is not (SavedVesselStatus.InPort or SavedVesselStatus.Repairing or SavedVesselStatus.LowCrew))
                continue;
            float total = ship.Spec.TotalCrew;
            var state = CheckLowCrew(original, Params);
            if (state.Status == SavedVesselStatus.LowCrew)
            {
                if (TakeCrew(nation, (int)total) is float poolTraining)
                    state = CheckLowCrew(state with { CrewPercent = 1f, CrewTraining = poolTraining }, Params);
            }
            else if (share < 1f && state.Status is SavedVesselStatus.InPort or SavedVesselStatus.Repairing)
            {
                int amount = Math.Max((int)((1f - share) * (int)total + 0.5f), 1);
                if (TakeCrew(nation, amount) is float poolTraining)
                {
                    float current = CrewTrainingOf(ship);
                    float blend = Math.Clamp(amount / total, 0f, 1f);
                    state = CheckLowCrew(state with
                    {
                        // As in the game, the rounded count can leave a sliver short, topped up by one man next month.
                        CrewPercent = Math.Clamp((share * total + amount) / total, 0f, 1f),
                        CrewTraining = current + (poolTraining - current) * blend,
                    }, Params);
                }
            }
            if (state != original) nation.Fleet[i] = ship with { ImportedState = state };
        }
    }

    // Takes men from the nation's crew pool when it has more than needed; returns the pool's training, or null.
    private static float? TakeCrew(NationState nation, int amount)
    {
        if (nation.ImportedEconomy is not { CrewPool: int pool } economy || amount >= pool) return null;
        nation.ImportedEconomy = economy with { CrewPool = pool - amount };
        return economy.AverageCrewPoolTraining is float training && float.IsFinite(training) ? training : 0f;
    }

    // Its own stream per nation and month, so training never shifts the campaign's replayed draws.
    internal static BattleRandom CrewRandom(string nationId, int turn, int seed) =>
        new(AiPersonality.Mix(nationId + "/crew/" + turn, seed));

    /// <summary>
    /// The one-value effects of each technology, by technology id, for effects researched technologies grant to a whole
    /// nation (such as crew training). Null applies none.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, float>>? TechnologyEffects { get; set; }

    /// <summary>Each technology's summed one-value effects from the <c>technologies</c> table.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, float>> TechnologyEffectsFromGameData(LoadedGameData data)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, float>>(StringComparer.Ordinal);
        if (data.GetTable("technologies") is not { } table) return result;
        foreach (string id in table.Order)
        {
            var effects = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var (name, args) in PartParams.Parse(table.Rows[id].GetValueOrDefault("effect", "")).AllCalls)
                if (args.Length == 1 && float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float value) &&
                    float.IsFinite(value))
                    effects[name] = effects.GetValueOrDefault(name) + value;
            if (effects.Count > 0) result[id] = effects;
        }
        return result;
    }

    /// <summary>A nation's "add" multiplier for a technology effect: one plus a hundredth of what its research grants, never below zero.</summary>
    internal float NationTechAdd(NationState nation, string effect)
    {
        if (TechnologyEffects is not { Count: > 0 } table) return 1f;
        float sum = 0f;
        foreach (var tech in nation.Technologies)
            if (tech.IsResearched && table.TryGetValue(tech.Id, out var effects) && effects.TryGetValue(effect, out float value))
                sum += value;
        return Math.Max(0f, 1f + 0.01f * sum);
    }

    private void TrainCrews(NationState nation)
    {
        float efficiency = NationTechAdd(nation, "training_efficiency"), ceilingMod = NationTechAdd(nation, "max_crew_training");
        float budget = nation.ImportedEconomy?.TrainingBudgetFraction is float fraction && float.IsFinite(fraction)
            ? fraction : Params.GetFloat("training_budget_start", 0.25f);
        bool fleetAtSea = FleetTheatre?.StationFor(nation.Id) is { Position: not FleetPosition.HomePort };
        var random = CrewRandom(nation.Id, CurrentTurn, RandomSeed);
        for (int i = 0; i < nation.Fleet.Count; i++)
        {
            var ship = nation.Fleet[i];
            // Ships still building, laid up, short of crew or gone have no crew in service to train.
            if (ship.IsSunk || ship.ImportedState?.Status is SavedVesselStatus.Building or SavedVesselStatus.Sunk or
                SavedVesselStatus.Scrapped or SavedVesselStatus.Removed or SavedVesselStatus.Mothballed or
                SavedVesselStatus.LowCrew or SavedVesselStatus.Inactive) continue;
            float roll = random.NextFloat();
            float current = CrewTrainingOf(ship);
            // An imported ship knows where it is; OpenUAD's own ships are where their fleet is.
            bool atSea = ship.ImportedState is { } saved ? saved.Status == SavedVesselStatus.AtSea : fleetAtSea;
            float trained = TrainedCrew(current, budget, atSea, roll, Params, efficiency, ceilingMod);
            if (trained != current) nation.Fleet[i] = WithCrewTraining(ship, trained);
        }
    }
}
