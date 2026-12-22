using System.Security.Cryptography;
using System.Text.Json;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>Versioned persistence for OpenUAD campaigns at turn boundaries.</summary>
public static class OpenUadCampaignSave
{
    public const string Extension = ".openuad";
    /// <summary>The current OpenUAD campaign snapshot version written by <see cref="Write"/>.</summary>
    public const int SaveVersion = Version;
    private const string Format = "OpenUAD.Campaign";
    private const int Version = 11;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static void Write(string path, CampaignSimulation campaign)
    {
        if (!campaign.IsAtTurnBoundary)
            throw new InvalidOperationException("Finish the current turn or fleet battle before saving the campaign.");
        WriteSnapshot(path, campaign, midTurn: null);
    }

    /// <summary>
    /// Writes a campaign snapshot that includes an in-progress pending encounter or tactical battle. This is used by
    /// the Battle tab's Save battle action so a campaign fight can be resumed mid-battle.
    /// </summary>
    public static void WriteBattle(string path, CampaignSimulation campaign)
    {
        if (!campaign.HasPendingFleetBattle && campaign.PendingWartimeEncounter is null && campaign.IsAtTurnBoundary)
            throw new InvalidOperationException("There is no pending campaign battle or encounter to save.");
        var midTurn = campaign.CaptureMidTurnState() ??
            throw new InvalidOperationException("There is no in-progress campaign state to save.");
        WriteSnapshot(path, campaign, midTurn);
    }

    /// <summary>Reads the schema version of an OpenUAD campaign save without loading the campaign.</summary>
    public static int ReadVersion(string path)
    {
        using var stream = File.OpenRead(SavePath(path));
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) ||
            format.ValueKind != JsonValueKind.String || format.GetString() != Format ||
            !root.TryGetProperty("version", out var version) || !version.TryGetInt32(out int number))
            throw new InvalidDataException("This file is not an OpenUAD campaign.");
        return number;
    }

    /// <summary>
    /// Converts any supported OpenUAD save version (1 through the current schema) into a fresh current-version JSON
    /// save. The source file is never modified; this is the legacy-save migration/export path.
    /// </summary>
    public static void ResaveCurrent(string sourcePath, string destinationPath, ParamStore parameters, BattleRules? battleRules)
    {
        if (string.Equals(Path.GetFullPath(SavePath(sourcePath)), Path.GetFullPath(SavePath(destinationPath)), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a different destination path so the legacy source save is kept intact.", nameof(destinationPath));
        var campaign = Read(sourcePath, parameters, battleRules);
        if (campaign.IsAtTurnBoundary) Write(destinationPath, campaign);
        else WriteBattle(destinationPath, campaign);
    }

    private static void WriteSnapshot(string path, CampaignSimulation campaign, CampaignMidTurnSave? midTurn)
    {
        path = SavePath(path);
        var snapshot = CreateSnapshot(campaign, midTurn);
        Validate(snapshot);
        string temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        bool ownsTemp = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemp = true;
                JsonSerializer.Serialize(stream, snapshot, Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (ownsTemp) File.Delete(temp);
        }
    }

    private static Snapshot CreateSnapshot(CampaignSimulation campaign, CampaignMidTurnSave? midTurn) => new()
    {
        Format = Format, Version = Version, StartYear = campaign.StartYear, Turn = campaign.CurrentTurn,
        Difficulty = campaign.Difficulty, Ruleset = campaign.Ruleset,
        ParameterFingerprint = campaign.Params.ContentFingerprint(),
        BattleFingerprint = BattleFingerprint(campaign.BattleRules), BattleRangeMeters = campaign.BattleRangeMeters,
        RandomSeed = campaign.RandomSeed, RandomDraws = campaign.RandomDraws.ToArray(),
        Nations = campaign.Nations.Select(NationSnapshot.Capture).ToArray(),
        ImportedTaskForces = campaign.ImportedTaskForces.Count > 0 ? campaign.ImportedTaskForces.ToArray() : null,
        ImportedPorts = campaign.ImportedPorts.Count > 0 ? campaign.ImportedPorts.ToArray() : null,
        ImportedSeaAreas = campaign.ImportedSeaAreas.Count > 0 ? campaign.ImportedSeaAreas.ToArray() : null,
        Provinces = campaign.Provinces.ToArray(), Relations = campaign.Relations.ToArray(),
        MinorNations = campaign.MinorNations.Count > 0 ? campaign.MinorNations.ToArray() : null,
        MinorAlliances = campaign.MinorAlliances.Count > 0 ? campaign.MinorAlliances.ToArray() : null,
        MinorPacts = campaign.MinorPacts.Count > 0 ? campaign.MinorPacts.ToArray() : null,
        MinorBattles = campaign.MinorBattles.Count > 0 ? campaign.MinorBattles.ToArray() : null,
        CallToArms = campaign.CallToArms.Count > 0 ? campaign.CallToArms.ToArray() : null,
        ConquestEvents = campaign.ConquestEvents.Count > 0 ? campaign.ConquestEvents.ToArray() : null,
        ProvinceBattles = campaign.ProvinceBattles.Count > 0 ? campaign.ProvinceBattles.ToArray() : null,
        PendingEvents = campaign.PendingEvents.Count > 0 ? campaign.PendingEvents.ToArray() : null,
        Minefields = campaign.Minefields.Count > 0 ? campaign.Minefields.ToArray() : null,
        Blockades = campaign.Blockades.Count > 0 ? campaign.Blockades.ToArray() : null,
        Canals = campaign.Canals.Count > 0 ? campaign.Canals.ToArray() : null,
        TaskForces = campaign.TaskForces.Count > 0 ? campaign.TaskForces.ToArray() : null,
        SubmarineBattles = campaign.SubmarineBattles.Count > 0 ? campaign.SubmarineBattles.ToArray() : null,
        MidTurn = midTurn,
        Outcome = campaign.Outcome,
        FleetMovement = campaign.FleetTheatre is { } theatre
            ? new FleetMovementSnapshot(null, theatre.Stations.ToArray(),
                new CampaignMapSnapshot(theatre.Map.Places.ToArray(), theatre.Map.Passages.ToArray())) : null,
    };

    /// <summary>Restores state against the same external campaign and combat data used to save it.</summary>
    public static CampaignSimulation Read(string path, ParamStore parameters, BattleRules? battleRules)
    {
        using var stream = File.OpenRead(SavePath(path));
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) ||
            format.ValueKind != JsonValueKind.String || format.GetString() != Format)
            throw new InvalidDataException("This file is not an OpenUAD campaign.");
        if (!root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out int number) || number is < 1 or > Version)
            throw new InvalidDataException("This OpenUAD campaign save version is unsupported.");
        if (number >= 2 && !root.TryGetProperty("fleetMovement", out _))
            throw new InvalidDataException("The campaign is missing its fleet movement state.");

        var snapshot = root.Deserialize<Snapshot>(Json)!;
        Validate(snapshot);
        if (snapshot.ParameterFingerprint != parameters.ContentFingerprint() ||
            snapshot.BattleFingerprint != BattleFingerprint(battleRules))
            throw new InvalidDataException("This campaign requires the same campaign parameters and battle data it was saved with.");

        var campaign = new CampaignSimulation(snapshot.StartYear, snapshot.Difficulty, parameters,
            snapshot.Ruleset, snapshot.RandomSeed)
        {
            BattleRules = battleRules,
            BattleRangeMeters = snapshot.BattleRangeMeters,
        };
        campaign.RestoreTurn(snapshot.Turn);
        campaign.ImportedTaskForces = snapshot.ImportedTaskForces ?? Array.Empty<SavedTaskForce>();
        campaign.ImportedPorts = snapshot.ImportedPorts ?? Array.Empty<SavedPort>();
        campaign.ImportedSeaAreas = snapshot.ImportedSeaAreas ?? Array.Empty<SavedSeaArea>();
        campaign.ReplayRandomDraws(snapshot.RandomDraws);
        campaign.Nations.AddRange(snapshot.Nations.Select(nation => nation.Restore()));
        campaign.Provinces.AddRange(snapshot.Provinces);
        campaign.Relations.AddRange(snapshot.Relations);
        if (snapshot.MinorNations is not null) campaign.MinorNations.AddRange(snapshot.MinorNations);
        if (snapshot.MinorAlliances is not null) campaign.MinorAlliances.AddRange(snapshot.MinorAlliances);
        if (snapshot.MinorPacts is not null) campaign.MinorPacts.AddRange(snapshot.MinorPacts);
        if (snapshot.MinorBattles is not null) campaign.MinorBattles.AddRange(snapshot.MinorBattles);
        if (snapshot.CallToArms is not null) campaign.CallToArms.AddRange(snapshot.CallToArms);
        if (snapshot.ConquestEvents is not null) campaign.ConquestEvents.AddRange(snapshot.ConquestEvents);
        if (snapshot.ProvinceBattles is not null) campaign.ProvinceBattles.AddRange(snapshot.ProvinceBattles);
        if (snapshot.PendingEvents is not null) campaign.RestorePendingEvents(snapshot.PendingEvents);
        if (snapshot.Minefields is not null) campaign.Minefields.AddRange(snapshot.Minefields);
        if (snapshot.Blockades is not null) campaign.Blockades.AddRange(snapshot.Blockades);
        if (snapshot.Canals is not null) campaign.Canals.AddRange(snapshot.Canals);
        if (snapshot.TaskForces is not null) campaign.TaskForces.AddRange(snapshot.TaskForces);
        if (snapshot.SubmarineBattles is not null) campaign.SubmarineBattles.AddRange(snapshot.SubmarineBattles);
        campaign.RefreshBlockadeIncomeFlags();
        campaign.Outcome = snapshot.Outcome;
        if (number >= 2 && snapshot.FleetMovement is { } movement)
        {
            try
            {
                if (number == 2)
                    campaign.ConfigureFleetTheatre(movement.PatrolArea!, movement.Stations);
                else if (movement.Map is { } map)
                {
                    var routeMap = new CampaignMap(map.Places, map.Passages);
                    campaign.ConfigureFleetTheatre(NorthSeaCampaignMap.Upgrade(routeMap, number),
                        movement.Stations);
                }
                else
                    throw new InvalidDataException("The campaign is missing its route map.");
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("The campaign's fleet movement state is invalid.", ex);
            }
        }
        if (snapshot.MidTurn is { } midTurn)
        {
            if ((midTurn.PendingBattle is not null || midTurn.Encounter is not null) && battleRules is null)
                throw new InvalidDataException("This mid-battle campaign save needs the battle rules it was saved with.");
            try
            {
                campaign.RestoreMidTurnState(midTurn);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
            {
                throw new InvalidDataException("The campaign's in-progress battle state is invalid.", ex);
            }
        }
        return campaign;
    }

    /// <summary>Reads just the header fields needed to list a save (nation, year, turn, provenance) without restoring it.</summary>
    public static OpenUadSaveInfo ReadSummary(string path)
    {
        path = SavePath(path);
        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) ||
            format.ValueKind != JsonValueKind.String || format.GetString() != Format)
            throw new InvalidDataException("This file is not an OpenUAD campaign.");
        if (!root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out int number) || number is < 1 or > Version)
            throw new InvalidDataException("This OpenUAD campaign save version is unsupported.");

        int startYear = root.TryGetProperty("startYear", out var sy) && sy.ValueKind == JsonValueKind.Number &&
            sy.TryGetInt32(out int y) ? y : 0;
        int turn = root.TryGetProperty("turn", out var t) && t.ValueKind == JsonValueKind.Number &&
            t.TryGetInt32(out int tn) ? tn : 0;
        string? nation = null;
        if (root.TryGetProperty("nations", out var nations) && nations.ValueKind == JsonValueKind.Array)
        {
            foreach (var n in nations.EnumerateArray())
            {
                if (n.ValueKind != JsonValueKind.Object || !n.TryGetProperty("isHuman", out var human) ||
                    human.ValueKind != JsonValueKind.True || !human.GetBoolean())
                    continue;
                nation = n.TryGetProperty("displayName", out var dn) && dn.ValueKind == JsonValueKind.String
                    ? dn.GetString() : null;
                break;
            }
        }
        bool imported = HasEntries(root, "importedTaskForces") || HasEntries(root, "importedPorts") || HasEntries(root, "importedSeaAreas");
        return new OpenUadSaveInfo(path, Path.GetFileName(path), startYear, turn, nation, imported, File.GetLastWriteTimeUtc(path));
    }

    private static bool HasEntries(JsonElement root, string property) =>
        root.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.Array && element.GetArrayLength() > 0;

    private static string SavePath(string path)
    {
        if (!string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Use the {Extension} extension for OpenUAD campaigns.", nameof(path));
        return Path.GetFullPath(path);
    }

    // Crew levels count only when set, so saves made with rules that have none keep their fingerprint.
    private static string? BattleFingerprint(BattleRules? rules) => rules is null ? null :
        Convert.ToHexString(SHA256.HashData(rules.CrewLevels.Count == 0
            ? JsonSerializer.SerializeToUtf8Bytes(new { Parameters = rules.ParameterFingerprint, rules.PenetrationTable.Rows }, Json)
            : JsonSerializer.SerializeToUtf8Bytes(new { Parameters = rules.ParameterFingerprint, rules.PenetrationTable.Rows, rules.CrewLevels }, Json)));

    private static void Validate(Snapshot snapshot)
    {
        if (snapshot.StartYear is < 1 or > 9999 || snapshot.Turn < 0 ||
            snapshot.Turn > (10000 - snapshot.StartYear) * 12 - 1 ||
            !Enum.IsDefined(snapshot.Difficulty) || snapshot.Ruleset is null ||
            !float.IsFinite(snapshot.BattleRangeMeters) || snapshot.BattleRangeMeters <= 0f ||
            snapshot.RandomDraws is null || snapshot.RandomDraws.Any(bound => bound < 0) ||
            snapshot.Nations is null || snapshot.Provinces is null || snapshot.Relations is null)
            throw new InvalidDataException("The campaign date, rules, or state is invalid.");

        var nationIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var nation in snapshot.Nations)
        {
            if (nation is null || string.IsNullOrWhiteSpace(nation.Id) || !nationIds.Add(nation.Id) ||
                nation.DisplayName is null || nation.PriorityTechTypes is null || nation.TechModifiers is null ||
                nation.Technologies is null || nation.Technologies.Any(tech => tech?.Id is null || tech.TechType is null) ||
                nation.Fleet is null || nation.Fleet.Any(ship => !ValidShip(ship)) ||
                (snapshot.Version >= 8 && nation.Shipyard is null) || !ValidShipyard(nation))
                throw new InvalidDataException("A campaign nation or its fleet is invalid.");
        }
        if (snapshot.Provinces.Any(p => p?.Id is null || p.ControllerId is null) ||
            snapshot.Relations.Any(r => r?.NationA is null || r.NationB is null))
            throw new InvalidDataException("A campaign province or relation is invalid.");

        var minorIds = new HashSet<string>(StringComparer.Ordinal);
        if (snapshot.MinorNations?.Any(m => m is null || string.IsNullOrWhiteSpace(m.Id) || m.DisplayName is null ||
                !double.IsFinite(m.ProvinceIncome) || m.ProvinceIncome < 0 || nationIds.Contains(m.Id) || !minorIds.Add(m.Id)) == true ||
            snapshot.MinorAlliances?.Any(a => a is null || a.Major is null ||
                snapshot.Nations.FirstOrDefault(n => n.Id == a.Major) is not { IsMajorPower: true } ||
                a.Minor is null || snapshot.MinorNations?.FirstOrDefault(m => m.Id == a.Minor) is not { HasPorts: true } || a.FormedTurn < 0 || a.FormedTurn > snapshot.Turn ||
                !double.IsFinite(a.BudgetShare) || a.BudgetShare < 0) == true ||
            snapshot.MinorAlliances?.GroupBy(a => a.Minor).Any(g => g.Count() > 1) == true)
            throw new InvalidDataException("A campaign minor nation or minor alliance is invalid.");
        if (snapshot.MinorPacts is { Length: > 0 })
        {
            bool invalidPact = snapshot.MinorPacts.Any(p => p is null || p.First is null || p.Second is null ||
                string.IsNullOrWhiteSpace(p.Kind) ||
                p.Kind is not ("defensive" or "non_aggression" or "trade") ||
                string.Equals(p.First, p.Second, StringComparison.Ordinal) ||
                minorIds.Contains(p.First) == false || minorIds.Contains(p.Second) == false ||
                p.FormedTurn < 0 || p.FormedTurn > snapshot.Turn);
            int distinctPairs = snapshot.MinorPacts
                .Select(p => (string.CompareOrdinal(p.First, p.Second) < 0 ? $"{p.First}|{p.Second}" : $"{p.Second}|{p.First}") + "|" + p.Kind)
                .Distinct(StringComparer.Ordinal).Count();
            if (invalidPact || distinctPairs != snapshot.MinorPacts.Length)
                throw new InvalidDataException("A campaign minor treaty is invalid.");
        }
        if (snapshot.MinorBattles?.Any(b => b is null || string.IsNullOrWhiteSpace(b.AttackerId) ||
                string.IsNullOrWhiteSpace(b.DefenderId) || string.IsNullOrWhiteSpace(b.LocationId) ||
                string.IsNullOrWhiteSpace(b.Result) || b.Log is null || b.Log.Any(entry => entry is null) ||
                b.AttackerLosses < 0 || b.DefenderLosses < 0 || b.StartedTurn < 0 || b.StartedTurn > snapshot.Turn) == true)
            throw new InvalidDataException("A campaign minor battle record is invalid.");
        if (snapshot.Nations.Any(n => n.LikedNations?.Any(name => name is null) == true ||
                n.Submarines?.Any(sub => sub is null || sub.Id is null || sub.Name is null || sub.ClassId is null) == true ||
                n.SubmarineOrders?.Any(order => order is null || order.ClassId is null || order.Name is null || order.PaidCost < 0 || order.MonthsRemaining < 0) == true))
            throw new InvalidDataException("A campaign nation or its fleet is invalid.");
        if (snapshot.Minefields?.Any(m => m is null || m.OwnerId is null || m.LocationId is null) == true ||
            snapshot.Blockades?.Any(b => b is null || b.BlockaderId is null || b.BlockedId is null || b.BlockaderAllies is null || b.BlockedAllies is null) == true ||
            snapshot.Canals?.Any(c => c is null || c.Id is null || c.Name is null || c.ProvinceId is null) == true ||
            snapshot.TaskForces?.Any(t => t is null || t.NationId is null || t.Name is null || t.ShipNames is null ||
                t.Route is null || t.ShipNames.Any(n => n is null) || t.Route.Any(r => r is null)) == true ||
            snapshot.SubmarineBattles?.Any(b => b is null || b.AttackerNationId is null || b.DefenderNationId is null ||
                b.SubmarineName is null || b.EscortNames is null || b.Log is null) == true)
            throw new InvalidDataException("A campaign naval state is invalid.");
    }

    private static bool ValidShipyard(NationSnapshot nation)
    {
        if (nation.Shipyard is null) return true;
        var names = nation.Fleet.Select(ship => ship.Name).ToHashSet(StringComparer.Ordinal);
        bool hasUnfinishedOrder = false;
        foreach (var order in nation.Shipyard)
        {
            if (order is null || !ValidShip(order.Ship) || !double.IsFinite(order.PaidCost) || order.PaidCost <= 0d ||
                order.Ship.Name != order.Ship.Spec.Name || string.IsNullOrWhiteSpace(order.Ship.Name) ||
                order.Ship.IsSunk || order.Ship.IsStartingShip || order.Ship.Condition != 1f || !names.Add(order.Ship.Name))
                return false;
            int duration = CampaignSimulation.ConstructionMonths(order.Ship.Spec.Tonnage);
            if (duration == 0 || order.MonthsRemaining < 0 || order.MonthsRemaining > duration ||
                (hasUnfinishedOrder && order.MonthsRemaining != duration))
                return false;
            hasUnfinishedOrder |= order.MonthsRemaining > 0;
        }
        return true;
    }

    private static bool ValidShip(FleetShip? ship) =>
        ship is { Name: not null, ShipClass: not null, Condition: >= 0f and <= 1f, Fuel: >= 0f and <= 100f } &&
        ship.RangeKm is null or >= 0 && ship.DesignCost is null or (>= 0f and <= float.MaxValue) &&
        ship.Spec is { Name: not null, Type: { Name: not null }, Armor: not null, Guns: not null, Torpedoes: not null } spec &&
        spec.Guns.All(g => g?.Gun is { Marks: not null } gun && gun.Marks.All(mark => mark is not null)) &&
        spec.Torpedoes.All(t => t is not null) &&
        (ship.Blueprint is null || ship.Blueprint is
        {
            Name: not null, HullPartName: not null, Armor: not null, ComponentNames: not null, PlacedParts: not null,
            Tech: not null, TargetDisplacementTons: > 0f,
        } design && design.PlacedParts.All(p => p is { MountKey: not null, PartName: not null }));

    private sealed class Snapshot
    {
        public required string Format { get; init; }
        public required int Version { get; init; }
        public required int StartYear { get; init; }
        public required int Turn { get; init; }
        public required CampaignDifficulty Difficulty { get; init; }
        public required OpenUadRuleset Ruleset { get; init; }
        public required string ParameterFingerprint { get; init; }
        public required string? BattleFingerprint { get; init; }
        public required float BattleRangeMeters { get; init; }
        public required int RandomSeed { get; init; }
        public required int[] RandomDraws { get; init; }
        public required NationSnapshot[] Nations { get; init; }
        public required ProvinceState[] Provinces { get; init; }
        public required DiplomaticRelation[] Relations { get; init; }
        public FleetMovementSnapshot? FleetMovement { get; init; }
        public AllianceCallToArms[]? CallToArms { get; init; }
        public ConquestEvent[]? ConquestEvents { get; init; }
        public ProvinceBattle[]? ProvinceBattles { get; init; }
        public ActiveEvent[]? PendingEvents { get; init; }
        public MinefieldState[]? Minefields { get; init; }
        public BlockadeState[]? Blockades { get; init; }
        public CanalState[]? Canals { get; init; }
        public TaskForceState[]? TaskForces { get; init; }
        public SubmarineBattleState[]? SubmarineBattles { get; init; }
        public CampaignMidTurnSave? MidTurn { get; init; }
        public CampaignOutcome? Outcome { get; init; }
        public SavedTaskForce[]? ImportedTaskForces { get; init; }
        public SavedPort[]? ImportedPorts { get; init; }
        public SavedSeaArea[]? ImportedSeaAreas { get; init; }
        public MinorNation[]? MinorNations { get; init; }
        public MinorAllianceState[]? MinorAlliances { get; init; }
        public MinorPactState[]? MinorPacts { get; init; }
        public MinorBattleState[]? MinorBattles { get; init; }
    }

    private sealed record FleetMovementSnapshot(string? PatrolArea, FleetStation[] Stations, CampaignMapSnapshot? Map);
    private sealed record CampaignMapSnapshot(CampaignPlace[] Places, SeaPassage[] Passages);

    private sealed record NationSnapshot(
        string Id, string DisplayName, bool IsHuman, double Cash, double StateBudget,
        float TechBudgetPercent, float IntelBudgetPercent, float TrainingBudgetPercent, float ShipyardBudgetPercent,
        float TransportCapacity, float Unrest,
        double ShipMaintenanceExpense, double ShipBuildingExpense, double ShipRepairExpense,
        double ShipCommissioningExpense, double ShipRefitExpense, double AmmunitionExpense, double FuelExpense,
        string[] PriorityTechTypes, Dictionary<string, float> TechModifiers, TechState[] Technologies, FleetShip[] Fleet,
        ShipyardOrder[]? Shipyard = null, bool IsMajorPower = true, int ResearchTypeCount = 0,
        SavedEconomyInputs? ImportedEconomy = null, double? ImportedAnnualIncomeEstimate = null,
        double? ImportedNavalShareEstimate = null, bool UsesSavedResearchQueue = false,
        double ImportedAnnualArmyBudget = 0, float? ImportedConstructionCapacity = null, double? WealthGrowthForecast = null,
        string[]? LikedNations = null,
        float Reputation = 0, float Respect = 0, int Government = 0, int MainParty = 0, float[]? PartyShares = null,
        int LastElectionsTurn = 0, float GovernmentChangePenalty = 0, bool InRevolution = false, bool IsDisabled = false,
        float TransportCapacityBudget = 0, float ShipyardTons = 0, int ShipyardExpansionMonthsLeft = 0,
        int ShipyardExpansionTotalMonths = 0, float ShipyardExpansionAmount = 0, ShipBlueprint[]? Designs = null,
        string[]? UsedEvents = null, int ShipsBuilt = 0, int ShipsLost = 0,
        SubmarineState[]? Submarines = null, SubmarineOrder[]? SubmarineOrders = null,
        float TransportIncomeLoss = 0, float TransportGdpLoss = 0, int TransportsLost = 0,
        string[]? ObsoleteDesigns = null, string AdmiralName = "",
        int ConvoyLossEvents = 0, int ConvoyEventTransportsLost = 0, int LastConvoyLossTurn = -1)
    {
        internal static NationSnapshot Capture(NationState nation) => new(nation.Id, nation.DisplayName, nation.IsHuman,
            nation.Cash, nation.StateBudget, nation.TechBudgetPercent, nation.IntelBudgetPercent,
            nation.TrainingBudgetPercent, nation.ShipyardBudgetPercent, nation.TransportCapacity, nation.Unrest,
            nation.ShipMaintenanceExpense, nation.ShipBuildingExpense, nation.ShipRepairExpense,
            nation.ShipCommissioningExpense, nation.ShipRefitExpense, nation.AmmunitionExpense, nation.FuelExpense,
            nation.PriorityTechTypes.ToArray(), nation.TechModifiers, nation.Technologies.ToArray(), nation.Fleet.ToArray(),
            nation.Shipyard.ToArray(), nation.IsMajorPower, nation.ResearchTypeCount, nation.ImportedEconomy,
            nation.ImportedAnnualIncomeEstimate, nation.ImportedNavalShareEstimate, nation.UsesSavedResearchQueue,
            nation.ImportedAnnualArmyBudget, nation.ImportedConstructionCapacity, nation.WealthGrowthForecast,
            nation.LikedNations.Count > 0 ? nation.LikedNations.ToArray() : null,
            nation.Reputation, nation.Respect, nation.Government, nation.MainParty,
            nation.PartyShares.Length == 5 ? nation.PartyShares.ToArray() : null,
            nation.LastElectionsTurn, nation.GovernmentChangePenalty, nation.InRevolution, nation.IsDisabled,
            nation.TransportCapacityBudget, nation.ShipyardTons, nation.ShipyardExpansionMonthsLeft,
            nation.ShipyardExpansionTotalMonths, nation.ShipyardExpansionAmount,
            nation.Designs.Count > 0 ? nation.Designs.ToArray() : null,
            nation.UsedEvents.Count > 0 ? nation.UsedEvents.ToArray() : null, nation.ShipsBuilt, nation.ShipsLost,
            nation.Submarines.Count > 0 ? nation.Submarines.ToArray() : null,
            nation.SubmarineQueue.Count > 0 ? nation.SubmarineQueue.ToArray() : null,
            nation.TransportIncomeLoss, nation.TransportGdpLoss, nation.TransportsLost,
            nation.ObsoleteDesigns.Count > 0 ? nation.ObsoleteDesigns.ToArray() : null, nation.AdmiralName ?? "",
            nation.ConvoyLossEvents, nation.ConvoyEventTransportsLost, nation.LastConvoyLossTurn);

        internal NationState Restore()
        {
            var nation = new NationState(Id, DisplayName, IsHuman, Cash, StateBudget)
            {
                TechBudgetPercent = TechBudgetPercent, IntelBudgetPercent = IntelBudgetPercent,
                IsMajorPower = IsMajorPower, ResearchTypeCount = ResearchTypeCount,
                UsesSavedResearchQueue = UsesSavedResearchQueue,
                ImportedEconomy = ImportedEconomy,
                ImportedAnnualIncomeEstimate = ImportedAnnualIncomeEstimate,
                ImportedNavalShareEstimate = ImportedNavalShareEstimate,
                ImportedAnnualArmyBudget = ImportedAnnualArmyBudget,
                ImportedConstructionCapacity = ImportedConstructionCapacity,
                WealthGrowthForecast = WealthGrowthForecast,
                LikedNations = LikedNations ?? Array.Empty<string>(),
                TrainingBudgetPercent = TrainingBudgetPercent, ShipyardBudgetPercent = ShipyardBudgetPercent,
                TransportCapacity = TransportCapacity, Unrest = Unrest,
                TransportIncomeLoss = TransportIncomeLoss != 0f ? TransportIncomeLoss : ImportedEconomy?.TransportIncomeLoss ?? 0f,
                TransportGdpLoss = TransportGdpLoss != 0f ? TransportGdpLoss : ImportedEconomy?.TransportGdpLoss ?? 0f,
                TransportsLost = TransportsLost, ConvoyLossEvents = ConvoyLossEvents,
                ConvoyEventTransportsLost = ConvoyEventTransportsLost, LastConvoyLossTurn = LastConvoyLossTurn,
                ShipMaintenanceExpense = ShipMaintenanceExpense, ShipBuildingExpense = ShipBuildingExpense,
                ShipRepairExpense = ShipRepairExpense, ShipCommissioningExpense = ShipCommissioningExpense,
                ShipRefitExpense = ShipRefitExpense, AmmunitionExpense = AmmunitionExpense, FuelExpense = FuelExpense,
                Reputation = Reputation, Respect = Respect, AdmiralName = AdmiralName ?? "",
                Government = Government, MainParty = MainParty,
                PartyShares = PartyShares is { Length: 5 } shares ? shares.ToArray() : new float[5],
                LastElectionsTurn = LastElectionsTurn, GovernmentChangePenalty = GovernmentChangePenalty,
                InRevolution = InRevolution, IsDisabled = IsDisabled, TransportCapacityBudget = TransportCapacityBudget,
                ShipyardTons = ShipyardTons, ShipyardExpansionMonthsLeft = ShipyardExpansionMonthsLeft,
                ShipyardExpansionTotalMonths = ShipyardExpansionTotalMonths, ShipyardExpansionAmount = ShipyardExpansionAmount,
                ShipsBuilt = ShipsBuilt, ShipsLost = ShipsLost,
            };
            nation.PriorityTechTypes.UnionWith(PriorityTechTypes);
            foreach (var (type, modifier) in TechModifiers) nation.TechModifiers.Add(type, modifier);
            nation.Technologies.AddRange(Technologies);
            nation.Fleet.AddRange(Fleet);
            if (Shipyard is not null) nation.ShipyardQueue.AddRange(Shipyard);
            if (Designs is not null) nation.Designs.AddRange(Designs);
            if (ObsoleteDesigns is not null) nation.ObsoleteDesigns.AddRange(ObsoleteDesigns);
            if (UsedEvents is not null) nation.UsedEvents.AddRange(UsedEvents);
            if (Submarines is not null) nation.Submarines.AddRange(Submarines);
            if (SubmarineOrders is not null) nation.SubmarineQueue.AddRange(SubmarineOrders);
            return nation;
        }
    }
}

/// <summary>Header fields for listing an OpenUAD campaign save without loading it.</summary>
public sealed record OpenUadSaveInfo(
    string Path, string FileName, int StartYear, int Turn, string? Nation, bool IsImportedVanilla, DateTime LastWrittenUtc);
