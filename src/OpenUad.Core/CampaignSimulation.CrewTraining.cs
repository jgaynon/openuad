using System;
using OpenUad.Core.Battle;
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
    internal static float TrainedCrew(float current, float budget, bool atSea, float roll, ParamStore parameters)
    {
        float least = parameters.GetFloat("min_training_points", -5f);
        float most = parameters.GetFloat("max_training_points", 5f) * (atSea ? 1.15f : 1f);
        float gain = (least + (most - least) * Math.Clamp(budget, 0f, 1f)) * roll;
        // Technology raises the ceiling; OpenUAD applies no technology effects to it yet, so it stays at the base.
        float ceiling = parameters.GetFloat("base_max_crew_training", 25f);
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

    // Its own stream per nation and month, so training never shifts the campaign's replayed draws.
    internal static BattleRandom CrewRandom(string nationId, int turn, int seed) =>
        new(AiPersonality.Mix(nationId + "/crew/" + turn, seed));

    private void TrainCrews(NationState nation)
    {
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
            float trained = TrainedCrew(current, budget, atSea, roll, Params);
            if (trained != current) nation.Fleet[i] = WithCrewTraining(ship, trained);
        }
    }
}
