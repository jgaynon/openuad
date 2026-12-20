using System;
using System.Collections.Generic;

namespace OpenUad.Core;

public enum CampaignDifficulty
{
    Normal = 0,
    Hard = 1,
    Legendary = 2,
    Easy = 3,
}

public sealed record OpenUadRuleset(
    bool FixCampaignDurationTurn12 = true,
    bool FixTechPrereqNumericMax = true,
    bool FixPeaceCooldownMinOne = true,
    bool PeaceAfterFleetDefeat = false,
    bool FleetPositionBlockades = false,
    // The original's historical AI option: computer nations take the personality the players table names; without
    // it, each takes a random one among those marked random.
    bool HistoricalAi = true);

public sealed class TechState
{
    public string Id { get; }
    public string TechType { get; }
    public int Year { get; }
    public int YearOffset { get; set; }
    public int Level { get; }
    public string? PrerequisiteType { get; }
    public int PrerequisiteLevel { get; }
    public string? PrerequisiteCredit { get; init; }
    public bool CampaignEnabled { get; init; } = true;
    public bool IsInResearchRecord { get; set; } = true;
    public float Cost { get; }
    public float Progress { get; set; }

    public bool IsResearched => Progress >= 100f;

    public TechState(
        string id,
        string techType,
        int year,
        int level,
        float cost = 1f,
        string? prerequisiteType = null,
        int prerequisiteLevel = 0,
        float progress = 0f)
    {
        Id = id;
        TechType = techType;
        Year = year;
        Level = level;
        Cost = cost > 0f ? cost : 1f;
        PrerequisiteType = prerequisiteType;
        PrerequisiteLevel = prerequisiteLevel;
        Progress = Math.Clamp(progress, 0f, 100f);
    }
}

public sealed class ProvinceState
{
    public string Id { get; }
    public string ControllerId { get; set; }
    public double Population { get; set; }
    public float Development { get; set; }
    public float OilPerCapita { get; set; }

    public ProvinceState(string id, string controllerId, double population, float development = 1f, float oilPerCapita = 0f)
    {
        Id = id;
        ControllerId = controllerId;
        Population = Math.Max(0.0, population);
        Development = Math.Max(0f, development);
        OilPerCapita = Math.Max(0f, oilPerCapita);
    }
}

/// <summary>A medium nation that is not simulated, kept for minor alliances: its starting yearly province income and
/// whether any port lies in its provinces.</summary>
public sealed record MinorNation(string Id, string DisplayName, double ProvinceIncome, bool HasPorts);

/// <summary>A major's alliance with a minor nation and the yearly income it added to the major's state budget.</summary>
public sealed record MinorAllianceState(string Major, string Minor, int FormedTurn, double BudgetShare);

public sealed class NationState
{
    public string Id { get; }
    public string DisplayName { get; }
    public bool IsHuman { get; }
    public bool IsMajorPower { get; set; } = true;
    /// <summary>The nations named in the nation's own "liked" list; a minor it likes is likelier to join it.</summary>
    public IReadOnlyList<string> LikedNations { get; set; } = Array.Empty<string>();
    /// <summary>The computer's temperament for this nation; none for the player's nation or when the data names none.</summary>
    public AiPersonality? Personality { get; set; }
    public int ResearchTypeCount { get; set; }
    public bool UsesSavedResearchQueue { get; set; }
    public SavedEconomyInputs? ImportedEconomy { get; set; }
    public double? ImportedAnnualIncomeEstimate { get; set; }
    public double? ImportedNavalShareEstimate { get; set; }
    /// <summary>A new campaign's monthly wealth growth, applied as a year of growth to the state budget.</summary>
    public double? WealthGrowthForecast { get; set; }
    public double ImportedAnnualArmyBudget { get; set; }
    public float? ImportedConstructionCapacity { get; set; }

    /// <summary>The displacement of imported surface ships actively using construction capacity.</summary>
    public float? ImportedSurfaceShipyardLoad
    {
        get
        {
            if (ImportedEconomy is null) return null;
            float total = 0;
            foreach (var ship in Fleet)
            {
                if (ship.ImportedState is not { } state) continue;
                bool? paused = state.Status switch
                {
                    SavedVesselStatus.Building => state.BuildPaused,
                    SavedVesselStatus.Repairing => state.RepairPaused,
                    SavedVesselStatus.Refitting => state.RefitPaused,
                    _ => true,
                };
                if (paused == true) continue;
                if (paused is null || state.ConstructionDisplacement is not float displacement) return null;
                total += displacement;
            }
            return total;
        }
    }
    public double Cash { get; set; }
    public double StateBudget { get; set; }
    public float TechBudgetPercent { get; set; } = 10f;
    public float IntelBudgetPercent { get; set; } = 2f;
    public float TrainingBudgetPercent { get; set; } = 5f;
    public float ShipyardBudgetPercent { get; set; } = 5f;
    public float TransportCapacity { get; set; } = 100f;
    public float Unrest { get; set; }
    public double ShipMaintenanceExpense { get; set; }
    /// <summary>
    /// Whether the nation's own (theatre) fleet is away from port. Kept current by the simulation from the fleet's
    /// station and not saved.
    /// </summary>
    public bool OwnFleetAtSea { get; set; }
    /// <summary>How over-full the port the nation's own fleet lies in is, 0 to 1. Kept current by the simulation; not saved.</summary>
    public float OwnPortFullness { get; set; }
    public double ShipBuildingExpense { get; set; }
    public double ShipRepairExpense { get; set; }
    public double ShipCommissioningExpense { get; set; }
    public double ShipRefitExpense { get; set; }
    public double AmmunitionExpense { get; set; }
    public double FuelExpense { get; set; }
    public HashSet<string> PriorityTechTypes { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, float> TechModifiers { get; } = new(StringComparer.Ordinal);
    public List<TechState> Technologies { get; } = new();
    /// <summary>The nation's warships, in battle order.</summary>
    public List<OpenUad.Core.Battle.FleetShip> Fleet { get; } = new();
    internal List<ShipyardOrder> ShipyardQueue { get; } = new();
    public IReadOnlyList<ShipyardOrder> Shipyard => ShipyardQueue;

    /// <summary>
    /// Replaces a ship afloat or under construction with a copy carrying <paramref name="spec"/>, in the same place.
    /// Returns the replacement, or null when the ship is in neither list.
    /// </summary>
    internal OpenUad.Core.Battle.FleetShip? ReplaceShipSpec(OpenUad.Core.Battle.FleetShip ship, OpenUad.Core.Battle.BattleShipSpec spec)
    {
        var replacement = ship with { Spec = spec };
        int afloat = Fleet.FindIndex(s => ReferenceEquals(s, ship));
        if (afloat >= 0)
        {
            Fleet[afloat] = replacement;
            return replacement;
        }
        int building = ShipyardQueue.FindIndex(order => ReferenceEquals(order.Ship, ship));
        if (building < 0) return null;
        ShipyardQueue[building] = ShipyardQueue[building] with { Ship = replacement };
        return replacement;
    }

    public NationState(string id, string displayName, bool isHuman, double initialCash, double stateBudget)
    {
        Id = id;
        DisplayName = displayName;
        IsHuman = isHuman;
        Cash = initialCash;
        StateBudget = stateBudget;
    }
}

public sealed class DiplomaticRelation
{
    public string NationA { get; }
    public string NationB { get; }
    /// <summary>The relation score from <c>relationMatrix</c>: positive is friendly, negative hostile.</summary>
    public float Tension { get; set; }
    public bool AtWar { get; set; }
    public int WarMonths { get; set; }
    public float VictoryPointsA { get; set; }
    public float VictoryPointsB { get; set; }
    public bool ABlockadesB { get; set; }
    public bool BBlockadesA { get; set; }
    public int PeaceOfferCooldownTurns { get; set; }

    public DiplomaticRelation(string nationA, string nationB)
    {
        NationA = nationA;
        NationB = nationB;
    }
}
