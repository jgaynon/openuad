using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>One nation as stored in a campaign save.</summary>
/// <param name="BudgetBase">The saved budget adjustment, applied to the naval share.</param>
/// <param name="ResearchedTechs">Technologies at 100% progress, including the special <c>start</c> row.</param>
public sealed record SavedNation(string Name, double Cash, double BudgetBase, double Reputation, float Respect, int Government, int MainParty,
    IReadOnlyList<string> ResearchedTechs)
{
    public IReadOnlyDictionary<string, float>? ResearchProgress { get; init; }
    public float? ResearchBudgetPercent { get; init; }
    public bool? IsMajorPower { get; init; }
    public IReadOnlyList<string> ResearchPriorities { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, float> ResearchModifiers { get; init; } = new Dictionary<string, float>();
    public SavedEconomyInputs? EconomyInputs { get; init; }
}

public sealed record SavedEconomyInputs(int Government, int MainParty, float Wealth, float WealthGrowth,
    float Inflation, float TransportCapacityRatio, float TransportIncomeLoss, float GovernmentChangePenalty,
    bool InRevolution, float NationalIncomeGrowth = 0f, float TransportInvestment = 0f,
    float ShipyardCapacity = 0f, int ShipyardExpansionTotalMonths = 0, float ShipyardExpansionAmount = 0f,
    float TransportGdpLoss = 0f, int WarStarted = -1, int WarEnded = -1,
    float ConscriptionRetention = 0f, float ConscriptionBudgetPercent = 100f, bool IsDisabled = false,
    float? TrainingBudgetFraction = null, int? CrewPool = null, int? BaseCrewPool = null,
    float? AverageCrewPoolTraining = null, float ShipbuildingCapacityFactor = 1f, int ShipyardExpansionMonthsLeft = 0);

/// <summary>One province as stored in a campaign save.</summary>
/// <param name="Owner">The nation that controls the province.</param>
public sealed record SavedProvince(string Name, string Owner)
{
    public float? PopulationGrowth { get; init; }
    public float? PopulationLosses { get; init; }
    public float IncomeGrowth { get; init; }
    public string? Claimant { get; init; }
}

/// <summary>One diplomatic relation as stored in a campaign save.</summary>
/// <param name="Score">The relation score (positive friendly, negative hostile), the same value as in <c>relationMatrix.csv</c>.</param>
public sealed record SavedRelation(string NationA, string NationB, float Score, bool AtWar)
{
    public bool IsAlliance { get; init; }
    public float VictoryPointsA { get; init; }
    public float VictoryPointsB { get; init; }
}

/// <summary>One mounted part of a saved ship, in ship-local metres and degrees.</summary>
public sealed record SavedShipPart(string Name, float X, float Y, float Z, float Yaw);

public sealed record SavedShipDesignInputs(
    IReadOnlyDictionary<string, string> Components,
    IReadOnlyList<string> Technologies,
    float? BeamAdjustment,
    float? DraughtAdjustment,
    float? SpeedMetersPerSecond,
    int? OperatingRange,
    int? Survivability,
    int? CrewQuarters)
{
    /// <summary>Each gun calibre's chosen bore change, in millimetres, and barrel length, as the designer saved them.</summary>
    public IReadOnlyList<SavedTurretCaliber> TurretCalibers { get; init; } = Array.Empty<SavedTurretCaliber>();
    /// <summary>Each gun calibre's own armour, in millimetres, as the designer saved it.</summary>
    public IReadOnlyList<SavedTurretArmor> TurretArmors { get; init; } = Array.Empty<SavedTurretArmor>();
}

/// <summary>One gun calibre's saved armour in millimetres, set on the named turret part.</summary>
public sealed record SavedTurretArmor(string PartName, float TopMm, float SideMm, float BarbetteMm, bool Casemate);

/// <summary>One gun calibre's saved design choice: the turret part it was set on, its bore change and its length step.</summary>
public sealed record SavedTurretCaliber(string PartName, float DiameterMm, int Length, bool Casemate);

public enum SavedVesselStatus
{
    Inactive, InPort, Building, AtSea, Repairing, Sunk, Scrapped, Removed,
    Mothballed, LowCrew, Refitting, Commissioning
}

public sealed record SavedVesselState(SavedVesselStatus Status, string? TaskForceId, string? Location,
    string? Destination, string? Port, float? BuildProgress, float? RepairProgress)
{
    public string? VesselId { get; init; }
    public bool? BuildPaused { get; init; }
    public bool? RepairPaused { get; init; }
    public float? RefitProgress { get; init; }
    public bool? RefitPaused { get; init; }
    public string? BuildPort { get; init; }
    public float? CrewTraining { get; init; }
    public float? CrewPercent { get; init; }
    public float? Fuel { get; init; }
    public float? FuelReplenished { get; init; }
    /// <summary>The design's fuel technology factor: 1 less a hundredth of its fuel technology effects.</summary>
    public float? FuelTechFactor { get; init; }
    /// <summary>The ship's range in km for fuel use, from its type, fuel efficiency and size.</summary>
    public int? RangeKm { get; init; }
    /// <summary>How over-full the ship's port is, 0 to 1, as of the start of the turn.</summary>
    public float? PortFullness { get; init; }
    public float? AmmunitionReplenished { get; init; }
    public float? ConstructionDisplacement { get; init; }
    public float ConstructionFlawPercent { get; init; }
    public float? ConstructionTechnologyFactor { get; init; }
    public int? CommissioningCrewRequired { get; init; }
    /// <summary>The campaign role the ship was given (0 in being, 1 sea control, 2 limited, 3 invade, 4 protect, 5 defend).</summary>
    public int? Role { get; init; }
    /// <summary>Estimated price of the ship's design, from which its upkeep and monthly build cost follow.</summary>
    public float? DesignCost { get; init; }
    /// <summary>Upkeep left after the maintenance reductions of the design's technologies.</summary>
    public float? MaintenanceTechFactor { get; init; }
}

public sealed record CampaignWorldPoint(float X, float Y, float Z);

public sealed record SavedSeaArea(string Id, CampaignWorldPoint? VirtualCenter, IReadOnlyList<string> ProvinceIds);

public sealed record SavedPort(string Id, string? ProvinceId, int VesselCount, int SubmarineCount,
    float CapacityGrowth, int RepairPriority, bool IsFavorite, int CapacityDamage)
{
    public int? EffectiveCapacity { get; init; }
    public string? SeaAreaId { get; init; }
}

public sealed record SavedTaskForce(string Id, string Nation, IReadOnlyList<string> VesselIds,
    string? Origin, string? Destination, string? OriginPort, int PathIndex,
    CampaignWorldPoint? Position, IReadOnlyList<CampaignWorldPoint> Path, IReadOnlyList<CampaignWorldPoint> FullPath)
{
    public int PendingBattleTurn { get; init; }
    public bool PathInvalid { get; init; }
    /// <summary>Task-force repair priority (0 low to 3 very high); saved for new imported order edits.</summary>
    public int RepairPriority { get; init; } = 1;
}

/// <summary>One warship as stored in a campaign save.</summary>
/// <param name="Length">Hull length in metres (the stored hull size along Z).</param>
/// <param name="Armor">Armour by zone name, in millimetres.</param>
public sealed record SavedShip(string Name, string ShipClass, string Nation, string HullDesign, float Tonnage, int YearBuilt,
    float Length, float Beam, IReadOnlyDictionary<string, float> Armor, IReadOnlyList<SavedShipPart> Parts)
{
    public SavedVesselState? VesselState { get; init; }
    public SavedShipDesignInputs? DesignInputs { get; init; }
}

/// <summary>The parts of a decoded campaign save that OpenUAD can read so far.</summary>
public sealed record SavedCampaign(int StartYear, int Turn, IReadOnlyList<SavedNation> Nations, IReadOnlyList<SavedProvince> Provinces,
    IReadOnlyList<SavedRelation> Relations, IReadOnlyList<SavedShip> Ships)
{
    public string? HumanPlayerId { get; init; }
    public CampaignDifficulty? Difficulty { get; init; }
    public bool? CreateOwnFleet { get; init; }
    public bool? CampaignCompleted { get; init; }
    public IReadOnlyList<SavedTaskForce> TaskForces { get; init; } = Array.Empty<SavedTaskForce>();
    public IReadOnlyList<SavedPort> Ports { get; init; } = Array.Empty<SavedPort>();
    public IReadOnlyList<SavedSeaArea> SeaAreas { get; init; } = Array.Empty<SavedSeaArea>();
    public IReadOnlyDictionary<string, int> TechnologyYearOffsets { get; init; } = new Dictionary<string, int>();
    /// <summary>Alliances between a major power and a minor nation, as (major, minor) pairs.</summary>
    public IReadOnlyList<(string Major, string Minor)> MinorAlliances { get; init; } = Array.Empty<(string, string)>();
}

/// <summary>
/// Reads a decoded UAD campaign save (<see cref="UadSaveReader"/>) into campaign state, following the game's
/// save field order. Read-only: it never writes a save.
/// </summary>
public static class CampaignSave
{
    // The player record writes a nil, the name, four values, budgetBase, cash, reputation, respect,
    // government and main party before the rest of the record.
    private const int NameIndex = 1, BudgetBaseIndex = 6, CashIndex = 7, ReputationIndex = 8, RespectIndex = 9, GovernmentIndex = 10, MainPartyIndex = 11;
    private const int TechnologiesIndex = 37;

    /// <summary>The players and provinces arrays in the campaign store.</summary>
    private const int PlayersIndex = 6, ProvincesIndex = 9, ShipsIndex = 13, RelationsIndex = 15, MinorAlliancesIndex = 16;

    private static IReadOnlyList<(string Major, string Minor)> ReadMinorAlliances(IReadOnlyList<object?> root)
    {
        var alliances = new List<(string, string)>();
        if (root.Count > MinorAlliancesIndex && root[MinorAlliancesIndex] is List<object?> rows)
        {
            foreach (var entry in rows)
            {
                if (entry is List<object?> row && At(row, 1) is string major && At(row, 2) is string minor &&
                    major.Length > 0 && minor.Length > 0)
                    alliances.Add((major, minor));
            }
        }
        return alliances;
    }

    public static SavedCampaign Read(CampaignSaveSummary summary)
    {
        if (summary.RawArray.Count <= PlayersIndex || summary.RawArray[PlayersIndex] is not List<object?> players)
            throw new InvalidOperationException("The save has no players array.");
        var nations = new List<SavedNation>();
        var humanPlayers = new List<string>();
        foreach (var entry in players)
        {
            if (entry is not List<object?> row) continue;
            string? name = At(row, NameIndex) as string;
            if (string.IsNullOrEmpty(name)) continue;
            if (At(row, 2) is true && At(row, 3) is false) humanPlayers.Add(name);
            var researched = new List<string>();
            Dictionary<string, float>? progress = null;
            if (At(row, TechnologiesIndex) is List<object?> techRows)
            {
                progress = new(StringComparer.Ordinal);
                foreach (var tech in techRows)
                {
                    if (tech is not List<object?> record || record.Count < 2 || record[0] is not string techName ||
                        record[1] is not (int or long or ulong or float or double)) continue;
                    float value = (float)Number(record, 1);
                    if (!float.IsFinite(value) || value < 0f || value > 100f) continue;
                    progress[techName] = value;
                    if (value == 100f) researched.Add(techName);
                }
            }
            nations.Add(new SavedNation(
                name,
                Number(row, CashIndex),
                Number(row, BudgetBaseIndex),
                Number(row, ReputationIndex),
                (float)Number(row, RespectIndex),
                (int)Number(row, GovernmentIndex),
                (int)Number(row, MainPartyIndex),
                researched)
            {
                ResearchProgress = progress,
                ResearchBudgetPercent = At(row, 24) is float budget && float.IsFinite(budget) ? budget : null,
                IsMajorPower = At(row, 4) as bool?,
                ResearchPriorities = At(row, 39) is List<object?> priorities
                    ? priorities.OfType<string>().ToArray() : Array.Empty<string>(),
                ResearchModifiers = ReadPercentEffects(At(row, 38)),
                EconomyInputs = row.Count > 49 ? new SavedEconomyInputs(
                    (int)Number(row, GovernmentIndex), (int)Number(row, MainPartyIndex),
                    (float)Number(row, 14), (float)Number(row, 15), (float)Number(row, 17),
                    (float)Number(row, 31), (float)Number(row, 27), (float)Number(row, 29),
                    At(row, 49) is true, (float)Number(row, 52), (float)Number(row, 30),
                    (float)Number(row, 20), (int)Number(row, 22), (float)Number(row, 23),
                    (float)Number(row, 28), Integer(At(row, 53)) ?? -1, Integer(At(row, 54)) ?? -1,
                    (float)Number(row, 55), At(row, 59) as float? ?? 100f, At(row, 50) is true,
                    At(row, 26) as float?, Integer(At(row, 32)), Integer(At(row, 33)), At(row, 51) as float?,
                    At(row, 56) is float capacityFactor && capacityFactor != 0f ? capacityFactor : 1f,
                    Integer(At(row, 21)) ?? 0) : null
            });
        }
        var provinces = new List<SavedProvince>();
        if (summary.RawArray.Count > ProvincesIndex && summary.RawArray[ProvincesIndex] is List<object?> provinceRows)
        {
            foreach (var entry in provinceRows)
            {
                if (entry is not List<object?> row) continue;
                string? name = At(row, 1) as string;
                string? owner = At(row, 2) as string;
                if (!string.IsNullOrEmpty(name))
                {
                    provinces.Add(new SavedProvince(name, owner ?? "")
                    {
                        IncomeGrowth = (float)Number(row, 5),
                        Claimant = At(row, 3) as string,
                        PopulationGrowth = At(row, 6) is float growth && float.IsFinite(growth) ? growth : null,
                        PopulationLosses = At(row, 7) is float losses && float.IsFinite(losses) ? losses : null
                    });
                }
            }
        }
        var relations = new List<SavedRelation>();
        if (summary.RawArray.Count > RelationsIndex && summary.RawArray[RelationsIndex] is List<object?> relationRows)
        {
            foreach (var entry in relationRows)
            {
                if (entry is not List<object?> row) continue;
                string? a = At(row, 1) as string, b = At(row, 2) as string;
                if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) continue;
                float score = (float)Number(row, 3);
                relations.Add(new SavedRelation(a, b, score, score == -100f)
                {
                    IsAlliance = At(row, 4) is true,
                    VictoryPointsA = (float)Number(row, 6),
                    VictoryPointsB = (float)Number(row, 7)
                });
            }
        }
        var ships = new List<SavedShip>();
        if (summary.RawArray.Count > ShipsIndex && summary.RawArray[ShipsIndex] is List<object?> shipRows)
        {
            foreach (var entry in shipRows)
            {
                if (entry is not List<object?> row) continue;
                string? name = At(row, 60) as string, cls = At(row, 3) as string, nation = At(row, 62) as String;
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(cls)) continue;
                var armor = new Dictionary<string, float>(StringComparer.Ordinal);
                if (At(row, 31) is List<object?> armorRows)
                {
                    foreach (var a in armorRows)
                    {
                        if (a is List<object?> pair && pair.Count >= 2 && Integer(pair[0]) is int zone)
                            armor[ArmorZone(zone)] = (float)Number(pair, 1);
                    }
                }
                var parts = new List<SavedShipPart>();
                if (At(row, 34) is List<object?> partRows)
                {
                    foreach (var part in partRows)
                    {
                        if (part is not List<object?> record || record.Count < 5) continue;
                        if (record[1] is not string partName || record[3] is not List<object?> position || position.Count < 3)
                            continue;
                        var rotation = record[4] as List<object?>; // x, y, z, w
                        // Unity yaw of the part: the direction of its forward axis (quaternion x, y, z, w).
                        float yaw = rotation is { Count: >= 4 }
                            ? MathF.Atan2(2f * (Quat(rotation, 0) * Quat(rotation, 2) + Quat(rotation, 3) * Quat(rotation, 1)),
                                1f - 2f * (Quat(rotation, 0) * Quat(rotation, 0) + Quat(rotation, 1) * Quat(rotation, 1))) * 180f / MathF.PI
                            : 0f;
                        parts.Add(new SavedShipPart(partName, (float)Number(position, 0), (float)Number(position, 1),
                            (float)Number(position, 2), yaw));
                    }
                }
                ships.Add(new SavedShip(name, cls, nation ?? "", At(row, 10) as string ?? "",
                    (float)Number(row, 15), (int)Number(row, 88),
                    (float)Number(row, 11), (float)Number(row, 12), armor, parts)
                {
                    DesignInputs = new SavedShipDesignInputs(
                        ReadComponentSelections(At(row, 4)),
                        At(row, 5) is List<object?> technologies ? technologies.OfType<string>().ToArray() : Array.Empty<string>(),
                        At(row, 16) as float?, At(row, 17) as float?, At(row, 75) as float?,
                        Integer(At(row, 76)), Integer(At(row, 28)), Integer(At(row, 30)))
                    {
                        TurretCalibers = At(row, 33) is List<object?> calibers
                            ? calibers.OfType<List<object?>>()
                                .Where(c => c.Count >= 4 && c[2] is string && Integer(c[1]) is not null && c[3] is bool && IsNumber(c[0]))
                                .Select(c => new SavedTurretCaliber((string)c[2]!, (float)Number(c, 0), Integer(c[1])!.Value, (bool)c[3]!)).ToArray()
                            : Array.Empty<SavedTurretCaliber>(),
                        TurretArmors = At(row, 32) is List<object?> turretArmors
                            ? turretArmors.OfType<List<object?>>()
                                .Where(c => c.Count >= 6 && c[4] is string && c[5] is bool && IsNumber(c[1]) && IsNumber(c[2]) && IsNumber(c[3]))
                                .Select(c => new SavedTurretArmor((string)c[4]!, (float)Number(c, 1), (float)Number(c, 2), (float)Number(c, 3), (bool)c[5]!)).ToArray()
                            : Array.Empty<SavedTurretArmor>(),
                    },
                    VesselState = Integer(At(row, 66)) is int status
                        ? new SavedVesselState((SavedVesselStatus)status, At(row, 61) as string,
                            At(row, 71) as string, At(row, 72) as string, At(row, 74) as string,
                            At(row, 67) as float?, At(row, 69) as float?)
                        {
                            VesselId = At(row, 1) as string,
                            BuildPaused = At(row, 68) as bool?,
                            RepairPaused = At(row, 70) as bool?,
                            RefitProgress = At(row, 6) as float?,
                            RefitPaused = At(row, 7) as bool?,
                            BuildPort = At(row, 81) as string,
                            CrewTraining = At(row, 77) as float?,
                            CrewPercent = At(row, 85) as float?,
                            Fuel = At(row, 78) as float?,
                            FuelReplenished = At(row, 79) as float?,
                            AmmunitionReplenished = At(row, 37) as float?,
                            Role = Integer(At(row, 41)),
                            ConstructionFlawPercent = ReadPercentEffects(At(row, 27)).GetValueOrDefault("build"),
                        }
                        : null
                });
            }
        }
        var seaAreas = ReadSeaAreas(summary.RawArray);
        return new SavedCampaign(summary.StartYear ?? 0, summary.CurrentTurn ?? 0, nations, provinces, relations, ships)
        {
            HumanPlayerId = humanPlayers.Count == 1 ? humanPlayers[0] : null,
            Difficulty = summary.Difficulty is int difficulty && Enum.IsDefined((CampaignDifficulty)difficulty)
                ? (CampaignDifficulty)difficulty : null,
            CreateOwnFleet = summary.CreateOwnFleet,
            CampaignCompleted = summary.CampaignCompleted,
            TaskForces = ReadTaskForces(summary.RawArray),
            Ports = ReadPorts(summary.RawArray, seaAreas),
            SeaAreas = seaAreas,
            TechnologyYearOffsets = ReadTechnologyYearOffsets(summary.RawArray),
            MinorAlliances = ReadMinorAlliances(summary.RawArray)
        };
    }

    private static IReadOnlyDictionary<string, string> ReadComponentSelections(object? value)
    {
        var components = new Dictionary<string, string>(StringComparer.Ordinal);
        if (value is List<object?> rows)
            foreach (var entry in rows)
                if (entry is List<object?> row && At(row, 0) is string category && At(row, 1) is string component)
                    components[category] = component;
        return components;
    }

    private static IReadOnlyDictionary<string, float> ReadPercentEffects(object? value)
    {
        var modifiers = new Dictionary<string, float>(StringComparer.Ordinal);
        if (value is List<object?> rows)
            foreach (var entry in rows)
                if (entry is List<object?> row && At(row, 0) is string type &&
                    At(row, 1) is float modifier && float.IsFinite(modifier))
                    modifiers[type] = modifier;
        return modifiers;
    }

    private static IReadOnlyList<SavedSeaArea> ReadSeaAreas(IReadOnlyList<object?> root)
    {
        var areas = new List<SavedSeaArea>();
        if (At(root, 8) is not List<object?> rows) return areas;
        foreach (var entry in rows)
            if (entry is List<object?> row && At(row, 0) is string { Length: > 0 } id &&
                At(row, 2) is List<object?> provinces)
                areas.Add(new SavedSeaArea(id, ReadPoint(At(row, 1)), provinces.OfType<string>().ToArray()));
        return areas;
    }

    private static IReadOnlyList<SavedPort> ReadPorts(IReadOnlyList<object?> root, IReadOnlyList<SavedSeaArea> areas)
    {
        var ports = new List<SavedPort>();
        if (At(root, 12) is not List<object?> rows) return ports;
        var byProvince = areas.SelectMany(area => area.ProvinceIds.Select(province => (province, area.Id)))
            .ToLookup(member => member.province, member => member.Id, StringComparer.Ordinal);
        foreach (var entry in rows)
        {
            if (entry is not List<object?> row || At(row, 1) is not string id || id.Length == 0) continue;
            string? province = At(row, 4) as string;
            var candidates = byProvince[province ?? ""].Distinct(StringComparer.Ordinal).Take(2).ToArray();
            ports.Add(new SavedPort(id, province, (int)Number(row, 2), (int)Number(row, 3),
                (float)Number(row, 5), (int)Number(row, 6), At(row, 7) is true, (int)Number(row, 8))
            {
                SeaAreaId = candidates.Length == 1 ? candidates[0] : null,
            });
        }
        return ports;
    }

    private static IReadOnlyDictionary<string, int> ReadTechnologyYearOffsets(IReadOnlyList<object?> root)
    {
        var offsets = new Dictionary<string, int>(StringComparer.Ordinal);
        if (At(root, 7) is List<object?> rows)
            foreach (var entry in rows)
                if (entry is List<object?> row && At(row, 0) is string id && Integer(At(row, 1)) is int offset)
                    offsets[id] = offset;
        return offsets;
    }

    private static IReadOnlyList<SavedTaskForce> ReadTaskForces(IReadOnlyList<object?> root)
    {
        var result = new List<SavedTaskForce>();
        if (At(root, 22) is not List<object?> rows) return result;
        foreach (var entry in rows)
        {
            if (entry is not List<object?> row || At(row, 2) is not string id ||
                At(row, 15) is not string nation || At(row, 1) is not List<object?> members) continue;
            result.Add(new SavedTaskForce(id, nation, members.OfType<string>().ToArray(),
                At(row, 5) as string, At(row, 6) as string, At(row, 7) as string,
                (int)Number(row, 18), ReadPoint(At(row, 26)), ReadPath(At(row, 12)), ReadPath(At(row, 13)))
            {
                PendingBattleTurn = (int)Number(row, 24),
                PathInvalid = At(row, 25) is true,
            });
        }
        return result;
    }

    private static CampaignWorldPoint[] ReadPath(object? value) => value is List<object?> points
        ? points.Select(ReadPoint).OfType<CampaignWorldPoint>().ToArray()
        : Array.Empty<CampaignWorldPoint>();

    private static CampaignWorldPoint? ReadPoint(object? value) => value is List<object?> { Count: 3 } point
        ? new CampaignWorldPoint((float)Number(point, 0), (float)Number(point, 1), (float)Number(point, 2))
        : null;

    /// <summary>The armour-zone names, by index.</summary>
    private static readonly string[] ArmorZones =
    {
        "Invalid", "None", "Belt", "BeltBow", "BeltStern", "Deck", "DeckBow", "DeckStern", "ConningTower",
        "Superstructure", "TurretTop", "TurretSide", "Barbette", "InnerBelt_1st", "InnerBelt_2nd", "InnerBelt_3rd",
        "InnerDeck_1st", "InnerDeck_2nd", "InnerDeck_3rd",
    };

    public static string ArmorZone(int zone) => zone >= 0 && zone < ArmorZones.Length ? ArmorZones[zone] : $"Zone{zone}";

    private static float Quat(IReadOnlyList<object?> q, int index) => (float)Number(q, index);

    private static object? At(IReadOnlyList<object?> row, int index) => index < row.Count ? row[index] : null;
    private static bool IsNumber(object? value) =>
        value is float or double or int or long or uint or ulong or short or ushort or byte or sbyte && float.IsFinite((float)Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>A saved integer, which the save packs in the narrowest width that holds it.</summary>
    internal static int? Integer(object? value) => value switch
    {
        int i => i,
        long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
        ulong u when u <= int.MaxValue => (int)u,
        _ => null,
    };

    private static double Number(IReadOnlyList<object?> row, int index) => At(row, index) switch
    {
        int i => i,
        long l => l,
        ulong u => u,
        float f => f,
        double d => d,
        _ => 0.0,
    };
}
