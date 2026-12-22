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
    bool HistoricalAi = true,
    // Share saved designs through a local design pool and add the pool to new campaigns when enabled.
    bool SharedDesigns = false,
    // Import persisted local saved designs into a new campaign when enabled.
    bool SavedDesigns = false);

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
    /// <summary>The nation that held or claims the province, for revolts and rebellions.</summary>
    public string? Claimant { get; set; }
    public string? PreviousOwner { get; set; }
    public bool HasPort { get; set; }
    /// <summary>Yearly province contribution counted into the owner's state budget.</summary>
    public double AnnualIncome { get; set; }
    /// <summary>Chance per turn (0 to 1) that an ungarrisoned claim revolts.</summary>
    public float RevoltChance { get; set; }
    /// <summary>Months before a newly conquered province can revolt.</summary>
    public int RevoltCooldown { get; set; }

    public ProvinceState(string id, string controllerId, double population, float development = 1f, float oilPerCapita = 0f)
    {
        Id = id;
        ControllerId = controllerId;
        Population = Math.Max(0.0, population);
        Development = Math.Max(0f, development);
        OilPerCapita = Math.Max(0f, oilPerCapita);
    }
}

/// <summary>A medium/minor nation simulated alongside the majors: its yearly province income, port access and monthly
/// progression (income growth, simple research, fleet construction and dissolution).</summary>
public sealed record MinorNation(string Id, string DisplayName, double ProvinceIncome, bool HasPorts)
{
    /// <summary>Home provinces still held by the minor; zero dissolves it.</summary>
    public int ProvinceCount { get; init; }
    /// <summary>Research level reached through the minor's own monthly research.</summary>
    public int ResearchLevel { get; init; }
    /// <summary>Progress (0 to 1) toward the next research level.</summary>
    public float ResearchProgress { get; init; }
    /// <summary>Warships built by the minor's naval budget.</summary>
    public int Ships { get; init; }
    /// <summary>Estimated fleet power contributed to its major ally's blockade strength.</summary>
    public float FleetPower { get; init; }
    /// <summary>Progress (0 to 1) toward the next ship.</summary>
    public float FleetBuildProgress { get; init; }
    /// <summary>Unrest 0 to 100; full unrest helps dissolve a minor.</summary>
    public float Unrest { get; init; }
    /// <summary>True when the minor has lost all home provinces and is disabled.</summary>
    public bool IsDissolved { get; init; }
    /// <summary>Last campaign turn on which monthly progression ran.</summary>
    public int LastProgressTurn { get; init; }
    /// <summary>True when the minor's provinces are real <see cref="ProvinceState"/> entries in the campaign.</summary>
    public bool HasProvinceObjects { get; init; }
    /// <summary>The nation or minor this minor has chosen as its diplomatic rival.</summary>
    public string? RivalId { get; init; }
    /// <summary>Tension (0 to 100) between the minor and its rival.</summary>
    public float Tension { get; init; }
    /// <summary>The nation or minor this minor is independently at war with, if any.</summary>
    public string? WarTargetId { get; init; }
    /// <summary>Campaign turn on which the current minor war began.</summary>
    public int WarStartTurn { get; init; }
    /// <summary>Abstract task-force battles fought by this minor.</summary>
    public int BattlesFought { get; init; }
    /// <summary>Ships lost in those battles.</summary>
    public int ShipsLost { get; init; }
}

/// <summary>A major's alliance with a minor nation and the yearly income it added to the major's state budget.</summary>
public sealed record MinorAllianceState(string Major, string Minor, int FormedTurn, double BudgetShare);

/// <summary>A treaty between two medium/minor nations: defensive pact, non-aggression pact or trade agreement.</summary>
public sealed record MinorPactState(string First, string Second, int FormedTurn)
{
    public const string DefensiveKind = "defensive";
    public const string NonAggressionKind = "non_aggression";
    public const string TradeKind = "trade";
    /// <summary>Treaty tier kind; older saves without a kind load as defensive pacts.</summary>
    public string Kind { get; init; } = DefensiveKind;
}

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
    /// <summary>Accumulated convoy-loss income penalty; applied while transport capacity is below full.</summary>
    public float TransportIncomeLoss { get; set; }
    /// <summary>Accumulated convoy-loss GDP penalty; reduces wealth growth while transport capacity is below full.</summary>
    public float TransportGdpLoss { get; set; }
    /// <summary>Merchant transports sunk in convoy battles and random convoy loss events during this campaign.</summary>
    public int TransportsLost { get; set; }
    /// <summary>Number of random convoy/transport loss events that struck this nation.</summary>
    public int ConvoyLossEvents { get; set; }
    /// <summary>Merchant transports lost specifically to random convoy loss events.</summary>
    public int ConvoyEventTransportsLost { get; set; }
    /// <summary>Turn of the most recent random convoy loss event (-1 none).</summary>
    public int LastConvoyLossTurn { get; set; } = -1;
    /// <summary>The transport investment slider, -1 to 1; 0 is neutral.</summary>
    public float TransportCapacityBudget { get; set; }
    public float Unrest { get; set; }
    public float Reputation { get; set; }
    public float Respect { get; set; }
    /// <summary>The AI admiral's name for this nation (empty for the player), shown in reports and the overview.</summary>
    public string AdmiralName { get; set; } = "";
    public int Government { get; set; }
    public int MainParty { get; set; }
    public float[] PartyShares { get; set; } = new float[5];
    public int LastElectionsTurn { get; set; }
    public float GovernmentChangePenalty { get; set; }
    public bool InRevolution { get; set; }
    public bool IsDisabled { get; set; }
    public int ShipsBuilt { get; set; }
    public int ShipsLost { get; set; }
    /// <summary>The nation's shipyard size in tons (the saved or developed value).</summary>
    public float ShipyardTons { get; set; }
    public int ShipyardExpansionMonthsLeft { get; set; }
    public int ShipyardExpansionTotalMonths { get; set; }
    public float ShipyardExpansionAmount { get; set; }
    /// <summary>Designs the player saved in this campaign.</summary>
    public List<OpenUad.Core.ShipDesign.ShipBlueprint> Designs { get; } = new();
    /// <summary>Names of saved designs marked obsolete so shipyards and the AI avoid new orders for them.</summary>
    public List<string> ObsoleteDesigns { get; } = new();
    /// <summary>The nation's submarines afloat.</summary>
    public List<SubmarineState> Submarines { get; } = new();
    /// <summary>Unfinished submarine orders, in construction order.</summary>
    internal List<SubmarineOrder> SubmarineQueue { get; } = new();
    public IReadOnlyList<SubmarineOrder> SubmarineOrders => SubmarineQueue;
    /// <summary>Random events this nation has already seen, so each fires once per campaign.</summary>
    public List<string> UsedEvents { get; } = new();
    /// <summary>Set each month while the nation's trade is under an enemy blockade; not saved.</summary>
    public bool IsBlockaded { get; set; }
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
    public bool IsAlliance { get; set; }
    public int WarMonths { get; set; }
    public float VictoryPointsA { get; set; }
    public float VictoryPointsB { get; set; }
    public bool ABlockadesB { get; set; }
    public bool BBlockadesA { get; set; }
    public int PeaceOfferCooldownTurns { get; set; }
    /// <summary>Turns left before each <see cref="DiplomacyAction"/> may be taken again on this pair.</summary>
    public int[] ActionCooldowns { get; set; } = new int[6];
    /// <summary>The turn a player last took an action on this pair, so only one action is made per turn.</summary>
    public int LastActionTurn { get; set; } = -1;

    public DiplomaticRelation(string nationA, string nationB)
    {
        NationA = nationA;
        NationB = nationB;
    }
}

/// <summary>A diplomatic action a player or AI can take with another nation.</summary>
public enum DiplomacyAction
{
    ImproveRelations = 0,
    IncreaseTension = 1,
    CancelAlliance = 2,
    PeaceTreaty = 3,
    NavalInvasion = 4,
    ProposeAlliance = 5,
}

/// <summary>Why a campaign ended.</summary>
public enum CampaignEndReason
{
    Retirement = 0,
    Victory = 1,
    PeaceSigned = 2,
    TotalDefeat = 3,
    TotalBankrupt = 4,
    HighUnrest = 5,
}

/// <summary>The campaign's final outcome, once decided.</summary>
public sealed record CampaignOutcome(CampaignEndReason Reason, bool PlayerWon, string Message, int Turn);

/// <summary>A pending call to arms: an ally is at war and the player must decide whether to join.</summary>
public sealed record AllianceCallToArms(string AllyId, string EnemyId, int Turn);

/// <summary>An active naval invasion or conquest: the attacker must keep enough tonnage in the province's sea for its duration.</summary>
public sealed class ConquestEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string AttackerId { get; set; } = "";
    public string DefenderId { get; set; } = "";
    public string ProvinceId { get; set; } = "";
    public string? PortId { get; set; }
    public float RequiredTonnage { get; set; }
    public float CurrentTonnage { get; set; }
    public int DurationCurrent { get; set; }
    public int DurationTotal { get; set; } = 6;
    public int StartedTurn { get; set; }
    /// <summary>True when this is a rebellion rather than a cross-border invasion.</summary>
    public bool IsRebellion { get; set; }
    public bool Active { get; set; } = true;
}

/// <summary>An ongoing land battle over one province, resolved over several turns.</summary>
public sealed class ProvinceBattle
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ProvinceId { get; set; } = "";
    public string AttackerId { get; set; } = "";
    public string DefenderId { get; set; } = "";
    public float AttackerAdvance { get; set; }
    public int AttackerLosses { get; set; }
    public int DefenderLosses { get; set; }
    public int StartedTurn { get; set; }
    public float AttackerStrength { get; set; } = 1f;
    public float DefenderStrength { get; set; } = 1f;
    public bool Active { get; set; } = true;
    /// <summary>True when this battle is an internal rebellion rather than a cross-border offensive.</summary>
    public bool IsRebellion { get; set; }
    /// <summary>Attacker supply level 0.25 to 1, decaying over a long offensive.</summary>
    public float AttackerSupply { get; set; } = 1f;
    /// <summary>Defender entrenchment 0 to 1, growing while the attacker stalls.</summary>
    public float DefenderEntrenchment { get; set; }
    /// <summary>Short summary of the latest month or final outcome for reports and the overview.</summary>
    public string LastReport { get; set; } = "";
}
