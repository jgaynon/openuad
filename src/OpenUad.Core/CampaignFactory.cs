using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;
using UadCalendar;

namespace OpenUad.Core;

/// <summary>
/// Bootstraps a playable headless <see cref="CampaignSimulation"/> directly from
/// <see cref="LoadedGameData"/> (<c>players.csv</c>, <c>provinces.csv</c>,
/// <c>technologies.csv</c>, <c>relationMatrix.csv</c>, and <c>params.csv</c>).
/// </summary>
public static class CampaignFactory
{
    private static readonly int[] DecadeBuckets = { 1890, 1900, 1910, 1920, 1930, 1940 };

    /// <summary>The years a new campaign may start in: one per decade of the players table's controller columns.</summary>
    public static IReadOnlyList<int> StartYears => DecadeBuckets;

    /// <summary>Why a new campaign cannot start in <paramref name="year"/> as <paramref name="nation"/>, or null when it can.</summary>
    public static string? NewCampaignProblem(LoadedGameData data, int year, string nation)
    {
        if (!DecadeBuckets.Contains(year)) return $"A campaign starts in one of {string.Join(", ", DecadeBuckets)}, not {year}.";
        return PlayableNations(data).Any(n => n.Id == nation) ? null : $"'{nation}' is not an enabled major power.";
    }

    /// <summary>The nations a new campaign may be played as: the enabled major powers, in table order, with their names.</summary>
    public static IReadOnlyList<(string Id, string Name)> PlayableNations(LoadedGameData data)
    {
        var result = new List<(string, string)>();
        if (data.GetTable("players") is not { } players) return result;
        foreach (string id in players.Order)
        {
            if (id is "default" or "start" || !players.Rows.TryGetValue(id, out var row)) continue;
            if (row.GetValueOrDefault("enabled", "").Trim() is "0" or "-1") continue;
            if (!row.GetValueOrDefault("type", "major").Trim().Equals("major", StringComparison.OrdinalIgnoreCase)) continue;
            string name = row.GetValueOrDefault("nameUi", "").Trim();
            result.Add((id, name.Length > 0 ? name : id));
        }
        return result;
    }

    private static readonly string[] Parties = { "NationalistsParty", "RightWingParty", "CentreParty", "LeftWingParty", "CommunistsParty" };
    private static readonly string[] Governments = { "AbsoluteMonarchy", "ConstitutionalMonarchy", "Democracy" };

    /// <summary>
    /// The government table's multiplier for a column: an absolute monarchy's own row, a party's row for a democracy, and
    /// their mean for a constitutional monarchy. Null for a democracy without a known main party.
    /// </summary>
    private static Func<string, double>? GovernmentModifiers(CsvTable governments, int government, int mainParty)
    {
        string monarchyRow = government == 0 ? "AbsoluteMonarchy" : "ConstitutionalMonarchy";
        string? party = mainParty >= 0 && mainParty < Parties.Length ? Parties[mainParty] : null;
        if (government == 2 && party is null) return null;
        return column =>
        {
            double monarchy = ParseDouble(governments.GetCell(monarchyRow, column) ?? "", 1);
            double partyValue = party is null ? monarchy : ParseDouble(governments.GetCell(party, column) ?? "", 1);
            return government switch { 1 => (monarchy + partyValue) / 2, 2 => partyValue, _ => monarchy };
        };
    }

    private static string[] NameList(string cell) =>
        cell.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The five party shares in party order (nationalists first), normalised to sum 1; equal shares when unreadable.</summary>
    internal static float[] PartyShares(IReadOnlyDictionary<string, string> row)
    {
        var raw = row.GetValueOrDefault("percentParty", "").Split(',', StringSplitOptions.TrimEntries);
        var shares = new float[Parties.Length];
        double sum = 0;
        if (raw.Length == Parties.Length)
        {
            for (int i = 0; i < Parties.Length; i++)
            {
                double value = Math.Max(0, ParseDouble(raw[i], 0));
                shares[Parties.Length - 1 - i] = (float)value;
                sum += value;
            }
        }
        if (sum <= 0)
        {
            for (int i = 0; i < shares.Length; i++) shares[i] = 1f / shares.Length;
            return shares;
        }
        for (int i = 0; i < shares.Length; i++) shares[i] = (float)(shares[i] / sum);
        return shares;
    }

    private static string ProvinceController(IReadOnlyDictionary<string, string> row, string controllerColumn)
    {
        string controller = row.GetValueOrDefault(controllerColumn, "").Trim();
        return string.IsNullOrEmpty(controller) ? row.GetValueOrDefault("controller", "").Trim() : controller;
    }

    /// <summary>
    /// Keeps each enabled medium nation that is not simulated as a minor for alliances: its yearly province income
    /// (development times the province income, its government's development modifier and the start-year scale) and
    /// whether an enabled port lies in one of its provinces.
    /// </summary>
    private static void AddMinorNations(CampaignSimulation sim, LoadedGameData data, CsvTable players, CsvTable provinces,
        string controllerColumn, IReadOnlyDictionary<string, NationState> simulated, int startYear, CsvTable? governments,
        double incomePerDevelopment)
    {
        var controllerByProvince = new Dictionary<string, string>(StringComparer.Ordinal);
        var development = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        foreach (string pid in provinces.Order)
        {
            if (pid is "default" or "start") continue;
            var row = provinces.Rows[pid];
            string controller = ProvinceController(row, controllerColumn);
            if (controller.Length == 0) continue;
            controllerByProvince[pid] = controller;
            if (!development.TryGetValue(controller, out var list)) development[controller] = list = new List<double>();
            list.Add(ParseDouble(row.GetValueOrDefault("development", ""), 1.0));
        }
        var withPorts = new HashSet<string>(StringComparer.Ordinal);
        if (data.GetTable("ports") is { } ports)
        {
            foreach (string id in ports.Order)
            {
                if (id is "default" or "start") continue;
                var row = ports.Rows[id];
                if (row.GetValueOrDefault("enabled", "").Trim() is "0" or "-1") continue;
                if (controllerByProvince.TryGetValue(row.GetValueOrDefault("province", "").Trim(), out var owner))
                    withPorts.Add(owner);
            }
        }
        foreach (string id in players.Order)
        {
            if (id is "default" or "start" || simulated.ContainsKey(id)) continue;
            var row = players.Rows[id];
            if (row.GetValueOrDefault("enabled", "").Trim() is "0" or "-1" ||
                !row.GetValueOrDefault("type", "").Trim().Equals("medium", StringComparison.OrdinalIgnoreCase)) continue;
            double modifier = governments is not null && StartingGovernment(row, startYear) is int government &&
                GovernmentModifiers(governments, government, StartingMainParty(row) ?? -1) is { } modifiers
                ? modifiers("RegionDevelopmentMod") : 1;
            string display = row.GetValueOrDefault("nameUi", id);
            int provinceCount = development.TryGetValue(id, out var owned) ? owned.Count : 0;
            double income = owned is not null
                ? owned.Sum(dev => Math.Max(0.01, dev * incomePerDevelopment * modifier)) : 0;
            var ownedStates = sim.Provinces.Where(p => string.Equals(p.ControllerId, id, StringComparison.Ordinal)).ToList();
            if (ownedStates.Count > 0)
            {
                double ownedIncome = 0;
                foreach (var province in ownedStates)
                {
                    double annual = Math.Max(0.01, province.Development * incomePerDevelopment * modifier);
                    province.AnnualIncome = annual;
                    ownedIncome += annual;
                }
                income = ownedIncome;
                provinceCount = ownedStates.Count;
            }
            sim.MinorNations.Add(new MinorNation(id, string.IsNullOrWhiteSpace(display) ? id : display, income,
                withPorts.Contains(id)) { ProvinceCount = provinceCount, HasProvinceObjects = ownedStates.Count > 0 });
        }
    }

    /// <summary>
    /// A nation's government at the start year from the players table: the last listed government whose year has come.
    /// Only the three government kinds are read; anything else gives null.
    /// </summary>
    internal static int? StartingGovernment(IReadOnlyDictionary<string, string> row, int startYear)
    {
        var kinds = row.GetValueOrDefault("governmentTypeOnYear", "").Split(',', StringSplitOptions.TrimEntries);
        var years = row.GetValueOrDefault("yearForGovernmentType", "").Split(',', StringSplitOptions.TrimEntries);
        int? government = null;
        for (int i = 0; i < kinds.Length && i < years.Length; i++)
        {
            if (!int.TryParse(years[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int year) || year > startYear) continue;
            int index = Array.IndexOf(Governments, kinds[i]);
            government = index >= 0 ? index : null;
        }
        return government;
    }

    /// <summary>
    /// The main party at the start: the party with the largest share. The players table lists the shares from the
    /// communists to the nationalists, the reverse of the party order (an observed pattern, not a traced rule).
    /// </summary>
    internal static int? StartingMainParty(IReadOnlyDictionary<string, string> row)
    {
        var shares = row.GetValueOrDefault("percentParty", "").Split(',', StringSplitOptions.TrimEntries)
            .Select(v => ParseDouble(v, double.NaN)).ToArray();
        if (shares.Length != Parties.Length || shares.Any(double.IsNaN)) return null;
        int best = 0;
        for (int i = 1; i < shares.Length; i++) if (shares[i] > shares[best]) best = i;
        return Parties.Length - 1 - best;
    }

    private static readonly SavedEconomyInputs NeutralEconomy = new(0, 0, 0f, 0f, 0f, 1f, 0f, 0f, false);

    /// <summary>
    /// A new campaign's starting cash: the state budget times <c>cash_start_part</c> (fallback 0.05), moved by up to
    /// <c>cash_start_randomness</c> (fallback 0.3) of itself either way. <paramref name="roll"/> runs from -1 to 1.
    /// </summary>
    public static double StartingCash(double stateBudget, ParamStore parameters, double roll = 0) =>
        stateBudget * Math.Max(0f, parameters.GetFloat("cash_start_part", 0.05f)) *
        Math.Max(0, 1 + Math.Clamp(roll, -1, 1) * parameters.GetFloat("cash_start_randomness", 0.3f));

    /// <summary>
    /// A new nation's desired yearly-rate wealth growth per month at the campaign start: <c>wealth_growth</c>
    /// (fallback 0.01) times a random factor of 0.7 to 1.3 (<paramref name="roll"/> from -1 to 1), the government's
    /// GDP modifier and a factor falling linearly from 1 at no budget to 0.4 at a 5e12 state budget, plus the
    /// nation's starting-year growth term for the decade counted from 1890. The economic cycle is at its midpoint
    /// at the start; nobody is at war or in revolution, and oil is not modelled.
    /// </summary>
    public static double StartingWealthGrowth(double stateBudget, double gdpGrowthModifier,
        IReadOnlyList<string> growthByDecade, int startYear, double roll, ParamStore parameters)
    {
        double random = 1 + Math.Clamp(roll, -1, 1) * 0.3;
        double budgetFactor = 1 - 0.6 * Math.Clamp(stateBudget / 5e12, 0, 1);
        double yearTerm = 0;
        if (growthByDecade.Count > 0)
        {
            int decade = Math.Clamp((startYear - 1890) / 10, 0, growthByDecade.Count - 1);
            yearTerm = ParseDouble(growthByDecade[decade], 0);
        }
        return parameters.GetFloat("wealth_growth", 0.01f) * random * gdpGrowthModifier * budgetFactor + yearTerm;
    }

    public static CampaignSimulation CreateFromData(
        LoadedGameData data,
        int startYear,
        string humanPlayerId,
        CampaignDifficulty difficulty = CampaignDifficulty.Normal,
        OpenUadRuleset? ruleset = null,
        int seed = 1900,
        bool majorNationsOnly = true)
        => CreateFromData(data, startYear, humanPlayerId, difficulty, ruleset, seed, majorNationsOnly, newGameEconomy: true);

    // An import builds on this with newGameEconomy off: its nations start from a neutral budget, and the save's own
    // government, budget setting and army then replace it where the save has them.
    private static CampaignSimulation CreateFromData(LoadedGameData data, int startYear, string humanPlayerId,
        CampaignDifficulty difficulty, OpenUadRuleset? ruleset, int seed, bool majorNationsOnly, bool newGameEconomy)
    {
        var sim = new CampaignSimulation(startYear, difficulty, data.Params, ruleset, seed);
        sim.ConfigureDesignUnlocks(data);
        sim.ConfigureGameData(data);
        sim.ConfigureEvents(data);
        int decadeIndex = SelectDecadeIndex(startYear);
        string controllerCol = $"controller_{DecadeBuckets[decadeIndex]}";
        var reputationRandom = new Random(unchecked(seed * 41 + 11));

        // 1. Load players
        var playersTable = data.GetTable("players");
        var researchTypes = data.GetTable("techTypes");
        int researchTypeCount = researchTypes?.Order.Count(id => id != "default") ?? 0;
        var nationMap = new Dictionary<string, NationState>(StringComparer.Ordinal);
        var enabledPlayerIds = new HashSet<string>(StringComparer.Ordinal);
        if (playersTable is not null)
        {
            foreach (string id in playersTable.Order)
            {
                if (id is "default" or "start") continue;
                var row = playersTable.Rows[id];
                string enabled = row.GetValueOrDefault("enabled", "").Trim();
                if (enabled is "0" or "-1") continue;
                enabledPlayerIds.Add(id);
                string ptype = row.GetValueOrDefault("type", "major").Trim();
                if (majorNationsOnly && !ptype.Equals("major", StringComparison.OrdinalIgnoreCase) && id != humanPlayerId)
                {
                    continue;
                }

                string display = row.GetValueOrDefault("nameUi", id);
                if (string.IsNullOrWhiteSpace(display)) display = id;
                double baseIncome = ParseDouble(row.GetValueOrDefault("nation_base_income", ""), 1_000_000.0);
                var nation = new NationState(id, display, id == humanPlayerId, initialCash: 0.0, stateBudget: Math.Max(10_000.0, baseIncome))
                {
                    IsMajorPower = ptype.Equals("major", StringComparison.OrdinalIgnoreCase),
                    ResearchTypeCount = researchTypeCount,
                    LikedNations = NameList(row.GetValueOrDefault("liked", "")),
                    Government = StartingGovernment(row, startYear) ?? 0,
                    MainParty = StartingMainParty(row) ?? 0,
                    PartyShares = PartyShares(row),
                    Reputation = newGameEconomy ? reputationRandom.Next(-3, 4) : 0f,
                };
                sim.Nations.Add(nation);
                nationMap[id] = nation;
            }
        }

        // 2. Load provinces and aggregate province income into nation StateBudget
        var provTable = data.GetTable("provinces");
        float provIncomeScalar = data.Params.GetFloat("province_income", 1_000_000.0f);
        // The original's yearly income: the nation's base income for the start decade plus each province's development
        // times the province income, all scaled up as the start year moves toward the late game. Government, wealth and
        // growth start neutral.
        float yearFraction = Math.Clamp((startYear - CampaignLifecycle.MinStartYear) /
            (float)(CampaignLifecycle.FormulasMaxYear - CampaignLifecycle.MinStartYear), 0f, 1f);
        double yearIncomeScale = 1 + (data.Params.GetFloat("province_income_max_modifier", 4f) - 1) * yearFraction;
        // Each nation's government at the start sets its income, army and naval share modifiers; without the
        // government table or a readable government they stay neutral.
        var governmentTable = newGameEconomy ? data.GetTable("governmentMod") : null;
        var modifiers = new Dictionary<string, Func<string, double>>(StringComparer.Ordinal);
        foreach (var nation in sim.Nations)
        {
            var playerRow = playersTable!.Rows[nation.Id];
            if (governmentTable is not null && StartingGovernment(playerRow, startYear) is int government &&
                GovernmentModifiers(governmentTable, government, StartingMainParty(playerRow) ?? -1) is { } modifier)
                modifiers[nation.Id] = modifier;
        }
        double Modifier(string nation, string column) => modifiers.TryGetValue(nation, out var m) ? m(column) : 1;
        var budgetByNation = new Dictionary<string, double>(StringComparer.Ordinal);
        var provincesWithPorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (data.GetTable("ports") is { } portsTable)
        {
            foreach (string portId in portsTable.Order)
            {
                if (portId is "default" or "start") continue;
                var portRow = portsTable.Rows[portId];
                if (portRow.GetValueOrDefault("enabled", "").Trim() is "0" or "-1") continue;
                string province = portRow.GetValueOrDefault("province", "").Trim();
                if (province.Length > 0) provincesWithPorts.Add(province);
            }
        }
        if (provTable is not null)
        {
            foreach (string pid in provTable.Order)
            {
                if (pid is "default" or "start") continue;
                var row = provTable.Rows[pid];
                string controller = row.GetValueOrDefault(controllerCol, "").Trim();
                if (string.IsNullOrEmpty(controller))
                {
                    controller = row.GetValueOrDefault("controller", "").Trim();
                }
                if (string.IsNullOrEmpty(controller) ||
                    (!nationMap.ContainsKey(controller) && !enabledPlayerIds.Contains(controller)))
                {
                    continue;
                }

                double pop = ParseDouble(row.GetValueOrDefault("population", ""), 100_000.0,
                    NumberStyles.Float | NumberStyles.AllowThousands);
                float dev = (float)ParseDouble(row.GetValueOrDefault("development", ""), 1.0);
                double contrib = Math.Max(0.01, dev * provIncomeScalar * Modifier(controller, "RegionDevelopmentMod") * yearIncomeScale);
                string claimant = row.GetValueOrDefault("claim", "").Trim();
                sim.Provinces.Add(new ProvinceState(pid, controller, pop, dev)
                {
                    Claimant = claimant.Length > 0 ? claimant : null,
                    PreviousOwner = controller,
                    HasPort = provincesWithPorts.Contains(pid),
                    AnnualIncome = contrib,
                });

                if (nationMap.ContainsKey(controller))
                    budgetByNation[controller] = budgetByNation.GetValueOrDefault(controller) + contrib;
            }
        }

        if (newGameEconomy && playersTable is not null && provTable is not null)
            AddMinorNations(sim, data, playersTable, provTable, controllerCol, nationMap, startYear, governmentTable,
                provIncomeScalar * yearIncomeScale);

        var budgetRandom = new Random(seed);
        var growthRandom = new Random(unchecked(seed * 17 + 3));
        foreach (var nation in sim.Nations)
        {
            var row = playersTable!.Rows[nation.Id];
            double baseIncome = ParseDouble(row.GetValueOrDefault("nation_base_income", ""), 0,
                NumberStyles.Float | NumberStyles.AllowThousands);
            var incomeByDecade = row.GetValueOrDefault("startingyear_income_mod", "").Split(',');
            int decade = Math.Clamp((startYear - CampaignLifecycle.MinStartYear) / 10, 0, incomeByDecade.Length - 1);
            nation.StateBudget = Math.Max(0.0, (baseIncome * ParseDouble(incomeByDecade[decade], 1) +
                budgetByNation.GetValueOrDefault(nation.Id)) * yearIncomeScale);
            if (!newGameEconomy) continue;
            // At the start every province a nation holds is its own home province, and nobody is at war.
            double population = sim.Provinces.Where(p => p.ControllerId == nation.Id).Sum(p => p.Population);
            nation.ImportedAnnualArmyBudget = EconomyEngine.EstimateAnnualArmyBudget(nation.StateBudget, population,
                population, highTension: false, atWar: false, Modifier(nation.Id, "MilitaryPowerMod"), turn: 0, NeutralEconomy, data.Params);
            // The navy's share, before events and war. Each nation starts with a random budget setting of -3 to 3.
            int budgetBase = budgetRandom.Next(-3, 4);
            nation.ImportedNavalShareEstimate = Math.Clamp((1 + budgetBase * data.Params.GetFloat("budget_mod_mult", 0.1f)) *
                data.Params.GetFloat("naval_budget_percent", 5f) * Modifier(nation.Id, "NavalBudgetMod"), 0.1, 100) / 100;
            string growthList = row.GetValueOrDefault("startingyear_growth_mod", "");
            nation.WealthGrowthForecast = StartingWealthGrowth(nation.StateBudget, Modifier(nation.Id, "GDPGrowthMod"),
                string.IsNullOrWhiteSpace(growthList) ? Array.Empty<string>() : growthList.Split(','), startYear,
                growthRandom.NextDouble() * 2 - 1, data.Params);
            // Starting shipyard size: the base plus the yearly increase since 1890, scaled by the year's shipyard modifier.
            float shipyardStart = (float)ParseDouble(row.GetValueOrDefault("shipyardStart", ""), data.Params.GetFloat("shipyard_start", 12_500f));
            float yearMult = 1f + (data.Params.GetFloat("shipyard_max_modifier", 5f) - 1f) * yearFraction;
            nation.ShipyardTons = ((startYear - 1890) * data.Params.GetFloat("shipyard_start_increase", 250f) + shipyardStart) * yearMult;
            nation.TransportCapacityBudget = 0f;
        }

        var cashRandom = new Random(unchecked(seed * 31 + 7));
        foreach (var nation in sim.Nations)
        {
            nation.Cash = StartingCash(nation.StateBudget, data.Params, cashRandom.NextDouble() * 2 - 1);
        }

        // 3. Load technologies for each nation (pre-startYear techs start researched)
        var techTable = data.GetTable("technologies");
        if (techTable is not null)
        {
            var levelByType = new Dictionary<string, int>(StringComparer.Ordinal);
            var templateTechs = new List<(string Id, string Type, int Year, int Level, float Cost,
                string? RequiredType, int RequiredLevel, string? Credit, bool Enabled)>();
            foreach (string tid in techTable.Order)
            {
                if (tid is "default" or "start") continue;
                var row = techTable.Rows[tid];
                string ttype = row.GetValueOrDefault("type", "").Trim();
                if (string.IsNullOrEmpty(ttype) || ttype == "special") continue;
                int year = (int)ParseDouble(row.GetValueOrDefault("year", ""), startYear);
                float cost = (float)Math.Max(0.1, ParseDouble(row.GetValueOrDefault("difficulty", ""), 1.0));
                int level = levelByType.GetValueOrDefault(ttype) + 1;
                levelByType[ttype] = level;
                var need = PartParams.Parse(researchTypes?.GetCell(ttype, "param") ?? "").Calls("need").FirstOrDefault();
                int required = need is { Length: >= 2 } && int.TryParse(need[1], NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
                string effects = row.GetValueOrDefault("effect", "");
                templateTechs.Add((tid, ttype, year, level, cost, required > 0 ? need![0] : null, required,
                    PartParams.Parse(effects).FirstArgument,
                    researchTypes?.GetCell(ttype, "campaignEnabled")?.Trim() != "0"));
            }

            foreach (var nation in sim.Nations)
            {
                foreach (var t in templateTechs)
                {
                    float initialProgress = t.Year <= startYear ? 100f : 0f;
                    nation.Technologies.Add(new TechState(t.Id, t.Type, t.Year, t.Level, t.Cost,
                        t.RequiredType, t.RequiredLevel, initialProgress)
                    {
                        CampaignEnabled = t.Enabled,
                        PrerequisiteCredit = t.Credit,
                    });
                }
            }
        }

        // 4. Load bilateral starting relations from relationMatrix.csv
        var relTable = data.GetTable("relationMatrix");
        var seenPairs = new HashSet<(string, string)>();
        if (relTable is not null)
        {
            foreach (string a in relTable.Order)
            {
                if (!nationMap.ContainsKey(a)) continue;
                var row = relTable.Rows[a];
                foreach (string b in relTable.Columns)
                {
                    if (b == "name" || b == a || !nationMap.ContainsKey(b)) continue;
                    var pair = string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);
                    if (!seenPairs.Add(pair)) continue;

                    string rawVal = row.GetValueOrDefault(b, "").Trim();
                    float relationScore = ParseDecadeSeries(rawVal, decadeIndex, 0f);
                    // The relation score is stored as it is in the game: positive is friendly, negative hostile.
                    // A campaign save at turn 0 holds exactly these values.
                    sim.Relations.Add(new DiplomaticRelation(pair.Item1, pair.Item2)
                    {
                        Tension = relationScore,
                        // A save at 1900 has japan-russia at -95 and still at peace, so this is strict.
                        AtWar = relationScore < -95f,
                    });
                }
            }
        }

        sim.AssignPersonalities(data);
        return sim;
    }

    /// <summary>
    /// Continues a real campaign from a decoded save: the shipped tables give the structure, then the save's
    /// cash, province owners, relations, research and turn override it. With a ship catalog the fleets are
    /// built from the saved ships too.
    /// </summary>
    public static CampaignSimulation FromSave(SavedCampaign save, LoadedGameData data, ShipCatalog? catalog = null,
        string? humanPlayerId = null, CampaignDifficulty? difficulty = null,
        OpenUadRuleset? ruleset = null, int seed = 1900)
    {
        var sim = CreateFromData(data, save.StartYear, humanPlayerId ?? save.HumanPlayerId ?? "britain",
            difficulty ?? save.Difficulty ?? CampaignDifficulty.Normal,
            ruleset ?? new OpenUadRuleset(FixTechPrereqNumericMax: false), seed, majorNationsOnly: false, newGameEconomy: false);
        var nations = sim.Nations.ToDictionary(n => n.Id, StringComparer.Ordinal);
        foreach (var nation in sim.Nations)
            foreach (var tech in nation.Technologies)
                tech.YearOffset = save.TechnologyYearOffsets.GetValueOrDefault(tech.Id);
        foreach (var saved in save.Nations)
        {
            if (!nations.TryGetValue(saved.Name, out var nation)) continue;
            nation.Cash = saved.Cash;
            nation.ImportedEconomy = saved.EconomyInputs;
            if (saved.EconomyInputs is { } transportEconomy)
            {
                nation.TransportCapacity = Math.Clamp(transportEconomy.TransportCapacityRatio, 0f, 2f) * 100f;
                nation.TransportIncomeLoss = transportEconomy.TransportIncomeLoss;
                nation.TransportGdpLoss = transportEconomy.TransportGdpLoss;
            }
            nation.Reputation = (float)saved.Reputation;
            nation.Respect = saved.Respect;
            nation.Government = saved.EconomyInputs?.Government ?? saved.Government;
            nation.MainParty = saved.EconomyInputs?.MainParty ?? saved.MainParty;
            if (nation.PartyShares.All(v => v == 0f))
            {
                for (int i = 0; i < nation.PartyShares.Length; i++) nation.PartyShares[i] = 1f / nation.PartyShares.Length;
            }
            if (saved.ResearchBudgetPercent is float researchBudget)
                nation.TechBudgetPercent = researchBudget;
            if (saved.IsMajorPower is bool major)
                nation.IsMajorPower = major;
            nation.PriorityTechTypes.UnionWith(saved.ResearchPriorities);
            foreach (var (type, modifier) in saved.ResearchModifiers)
                nation.TechModifiers[type] = modifier;
        }
        var provinces = sim.Provinces.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var provinceTable = data.GetTable("provinces");
        float yearFraction = Math.Clamp((save.StartYear - CampaignLifecycle.MinStartYear) /
            (float)(CampaignLifecycle.FormulasMaxYear - CampaignLifecycle.MinStartYear), 0f, 1f);
        float populationMultiplier = 1f + (data.Params.GetFloat("population_max_lerp_factor", 5f) - 1f) * yearFraction;
        foreach (var saved in save.Provinces)
        {
            if (!provinces.TryGetValue(saved.Name, out var province)) continue;
            if (saved.Owner.Length > 0) province.ControllerId = saved.Owner;
            if (saved.PopulationGrowth is float growth && saved.PopulationLosses is float losses &&
                float.TryParse(provinceTable?.GetCell(saved.Name, "population"), NumberStyles.Float | NumberStyles.AllowThousands,
                    CultureInfo.InvariantCulture, out float basePopulation) && float.IsFinite(basePopulation))
                province.Population = Math.Clamp(basePopulation * populationMultiplier + growth - losses, 100f, float.MaxValue / 2f);
        }
        foreach (var saved in save.Relations)
        {
            var relation = sim.Relations.FirstOrDefault(r =>
                (r.NationA == saved.NationA && r.NationB == saved.NationB) ||
                (r.NationA == saved.NationB && r.NationB == saved.NationA));
            if (relation is null) continue;
            relation.Tension = saved.Score;
            relation.AtWar = saved.AtWar;
            relation.IsAlliance = saved.IsAlliance;
            bool sameOrder = relation.NationA == saved.NationA;
            relation.VictoryPointsA = sameOrder ? saved.VictoryPointsA : saved.VictoryPointsB;
            relation.VictoryPointsB = sameOrder ? saved.VictoryPointsB : saved.VictoryPointsA;
        }
        InitializeImportedBudgets(sim, save, data, yearFraction);
        foreach (var saved in save.Nations)
        {
            if (!nations.TryGetValue(saved.Name, out var nation)) continue;
            if (saved.ResearchProgress is { Count: > 0 } progress)
            {
                nation.UsesSavedResearchQueue = true;
                foreach (var tech in nation.Technologies)
                {
                    tech.IsInResearchRecord = progress.TryGetValue(tech.Id, out float value);
                    tech.Progress = value;
                }
                continue;
            }
            if (saved.ResearchedTechs.Count == 0) continue; // Vanilla saves omit research records for minor nations; keep CreateFromData defaults.
            var researched = new HashSet<string>(saved.ResearchedTechs, StringComparer.Ordinal);
            foreach (var tech in nation.Technologies)
                tech.Progress = researched.Contains(tech.Id) ? 100f : 0f;
        }
        if (catalog is not null)
        {
            var torpedo = TorpedoTech.ForYear(data, save.StartYear);
            foreach (var nation in sim.Nations)
                nation.Fleet.AddRange(CampaignFleet.FleetOf(save, nation.Id, catalog, torpedo, data));
        }
        sim.RestoreTurn(save.Turn);
        sim.ImportedTaskForces = save.TaskForces;
        sim.ImportedSeaAreas = save.SeaAreas;
        RestoreConstructionCapacity(sim, save, data, yearFraction);
        sim.UpdateImportedPortFullness();
        return sim;
    }

    /// <summary>
    /// Capacities for the theatre map's ports: each port whose name matches a row of the game's ports table (by its
    /// display name, ignoring case), or else names a province with exactly one port, takes that port's capacity, raised
    /// by start year as imported ports are. Other ports get no entry.
    /// </summary>
    public static IReadOnlyDictionary<string, int> TheatrePortCapacities(CampaignMap map, LoadedGameData data, int startYear)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (data.GetTable("ports") is not { } table) return result;
        float yearFraction = Math.Clamp((startYear - CampaignLifecycle.MinStartYear) /
            (float)(CampaignLifecycle.FormulasMaxYear - CampaignLifecycle.MinStartYear), 0f, 1f);
        float multiplier = 1 + (data.Params.GetFloat("port_capacity_max_modifier", 3f) - 1) * yearFraction;
        // Every row counts, whether or not its capacity reads: a name or province whose row has no readable capacity
        // still claims the match, and so gives no capacity rather than letting another row stand in.
        var byName = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
        var byProvince = new Dictionary<string, List<int?>>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in table.Order)
        {
            if (id is "default" or "start") continue;
            string? raw = table.GetCell(id, "portСapacity") ?? table.GetCell(id, "portCapacity");
            int? capacity = raw is not null &&
                int.TryParse(raw, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out int parsed)
                ? parsed : null;
            if (table.GetCell(id, "nameUi")?.Trim() is { Length: > 0 } name) byName.TryAdd(name, capacity);
            if (table.GetCell(id, "province")?.Trim() is { Length: > 0 } province)
            {
                if (!byProvince.TryGetValue(province, out var list)) byProvince[province] = list = new List<int?>();
                list.Add(capacity);
            }
        }
        foreach (var place in map.Places)
        {
            if (place.Kind != CampaignPlaceKind.Port) continue;
            string name = place.Name.Trim();
            int? capacity = byName.TryGetValue(name, out int? named) ? named
                : byProvince.TryGetValue(name.Replace(' ', '_'), out var only) && only.Count == 1 ? only[0] : null;
            if (capacity is int found) result[place.Id] = (int)Math.Clamp(found * multiplier, 0d, int.MaxValue);
        }
        return result;
    }

    private static void RestoreConstructionCapacity(CampaignSimulation sim, SavedCampaign save,
        LoadedGameData data, float yearFraction)
    {
        var portTable = data.GetTable("ports");
        var provinceTable = data.GetTable("provinces");
        var claims = save.Provinces.ToDictionary(p => p.Name, p => p.Claimant, StringComparer.Ordinal);
        string controllerColumn = $"controller_{DecadeBuckets[SelectDecadeIndex(sim.StartYear)]}";
        float capacityMultiplier = 1 + (data.Params.GetFloat("port_capacity_max_modifier", 3f) - 1) * yearFraction;
        sim.ImportedPorts = save.Ports.Select(port =>
        {
            string? rawCapacity = portTable?.GetCell(port.Id, "portСapacity");
            if (rawCapacity is null || !int.TryParse(rawCapacity, NumberStyles.Integer | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture, out int baseCapacity)) return port;
            int capacity = (int)Math.Clamp(baseCapacity * capacityMultiplier + port.CapacityGrowth, 0d, int.MaxValue);
            return port with { EffectiveCapacity = capacity - port.CapacityDamage };
        }).ToArray();

        var portsByProvince = sim.ImportedPorts.ToLookup(port => port.ProvinceId, StringComparer.Ordinal);
        float portRatio = data.Params.GetFloat("shipbuilding_capacity_ratio", 0.3f);
        float tonnageStep = data.Params.GetFloat("tonnage_step", 100f);
        if (portTable is null || provinceTable is null || tonnageStep <= 0f) return;
        foreach (var nation in sim.Nations)
        {
            if (nation.ImportedEconomy is not { } economy) continue;
            var homePorts = sim.Provinces.Where(p => p.ControllerId == nation.Id &&
                IsHomeProvince(provinceTable, p.Id, nation.Id, controllerColumn, claims.GetValueOrDefault(p.Id)))
                .SelectMany(p => portsByProvince[p.Id]).ToArray();
            if (homePorts.Any(port => port.EffectiveCapacity is null)) continue;
            float shipyard = MathF.Round(economy.ShipyardCapacity / tonnageStep) * tonnageStep;
            nation.ImportedConstructionCapacity = shipyard +
                (float)homePorts.Sum(port => (long)port.EffectiveCapacity!.Value) * portRatio * economy.ShipbuildingCapacityFactor;
        }
    }

    private static bool IsHomeProvince(CsvTable? provinces, string province, string nation, string controllerColumn, string? claimant)
    {
        if (provinces?.GetCell(province, "type") != "home") return false;
        string? initial = provinces.GetCell(province, controllerColumn)?.Trim();
        if (string.IsNullOrEmpty(initial)) initial = provinces.GetCell(province, "controller")?.Trim();
        return claimant == nation || initial == nation;
    }

    private static void InitializeImportedBudgets(CampaignSimulation sim, SavedCampaign save,
        LoadedGameData data, float yearFraction)
    {
        if (data.GetTable("governmentMod") is not { } governments || data.GetTable("players") is not { } players)
            return;

        var savedNations = save.Nations.ToDictionary(n => n.Name, StringComparer.Ordinal);
        var growthByProvince = save.Provinces.ToDictionary(p => p.Name, p => p.IncomeGrowth, StringComparer.Ordinal);
        var claims = save.Provinces.ToDictionary(p => p.Name, p => p.Claimant, StringComparer.Ordinal);
        var provinceTable = data.GetTable("provinces");
        string initialControllerColumn = $"controller_{DecadeBuckets[SelectDecadeIndex(sim.StartYear)]}";
        var ownedProvinces = sim.Provinces.ToLookup(p => p.ControllerId, StringComparer.Ordinal);
        double yearIncomeScale = 1 + (data.Params.GetFloat("province_income_max_modifier", 4f) - 1) * yearFraction;
        double incomePerDevelopment = data.Params.GetFloat("province_income", 1_000_000f);
        Func<string, double>? Modifiers(SavedEconomyInputs economy) =>
            GovernmentModifiers(governments, economy.Government, economy.MainParty);

        // Each nation's own province income, including minors, so a major can share its minor allies' income.
        var provinceIncomes = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var nation in sim.Nations)
        {
            if (!savedNations.TryGetValue(nation.Id, out var saved) || saved.EconomyInputs is not { } economy ||
                Modifiers(economy) is not { } modifier) continue;
            double developmentScale = incomePerDevelopment * modifier("RegionDevelopmentMod") * yearIncomeScale;
            provinceIncomes[nation.Id] = ownedProvinces[nation.Id].Sum(p =>
                Math.Max(0.01, p.Development * developmentScale + growthByProvince.GetValueOrDefault(p.Id)));
        }
        double allyShare = data.Params.GetFloat("medium_nation_province_income_percent", 0.1f);

        foreach (var nation in sim.Nations)
        {
            if (!savedNations.TryGetValue(nation.Id, out var saved) || saved.EconomyInputs is not { } economy ||
                !players.Rows.TryGetValue(nation.Id, out var row) || Modifiers(economy) is not { } GovernmentModifier) continue;
            double provinceIncome = provinceIncomes[nation.Id];
            double allyIncome = saved.IsMajorPower == false ? 0 : allyShare * save.MinorAlliances
                .Where(a => a.Major == nation.Id && a.Minor != nation.Id &&
                    savedNations.GetValueOrDefault(a.Minor)?.IsMajorPower != true)
                .Select(a => a.Minor).Distinct(StringComparer.Ordinal)
                .Sum(minor => provinceIncomes.GetValueOrDefault(minor));
            double baseIncome = ParseDouble(row.GetValueOrDefault("nation_base_income", ""), 0,
                NumberStyles.Float | NumberStyles.AllowThousands);
            var incomeByDecade = row.GetValueOrDefault("startingyear_income_mod", "").Split(',');
            int decade = Math.Clamp((sim.StartYear + save.Turn / 12 - CampaignLifecycle.MinStartYear) / 10,
                0, incomeByDecade.Length - 1);
            double annualIncome = (baseIncome * ParseDouble(incomeByDecade[decade], 1) + provinceIncome + allyIncome +
                economy.NationalIncomeGrowth) * yearIncomeScale;
            double transport = economy.TransportCapacityRatio;
            double transportModifier = transport < 1
                ? Math.Clamp(1 - economy.TransportIncomeLoss, 0.5, 1)
                : 1 + (transport - 1) * data.Params.GetFloat("tr_capacity_bonus", 0.1f);
            double revolution = economy.InRevolution ? 1 + data.Params.GetFloat("revol_gdp_multiplier", -0.15f) : 1;
            nation.StateBudget = Math.Max(0, annualIncome * transportModifier *
                (1 - economy.GovernmentChangePenalty * 0.05) * revolution * (1 + Math.Max(0, economy.Wealth)));
            bool atWar = sim.Relations.Any(r => r.AtWar && (r.NationA == nation.Id || r.NationB == nation.Id));
            double wartimeShare = atWar ? data.Params.GetFloat("war_naval_budget_mult", 2f) : 1;
            double navalPercent = (1 + saved.BudgetBase * data.Params.GetFloat("budget_mod_mult", 0.1f)) *
                data.Params.GetFloat("naval_budget_percent", 5f) * GovernmentModifier("NavalBudgetMod") * wartimeShare;
            nation.ImportedAnnualIncomeEstimate = annualIncome;
            nation.ImportedNavalShareEstimate = Math.Clamp(navalPercent, 0.1, 100) / 100;
            nation.ShipyardTons = economy.ShipyardCapacity;
            double totalPopulation = ownedProvinces[nation.Id].Sum(p => p.Population);
            double homePopulation = ownedProvinces[nation.Id].Where(p =>
                IsHomeProvince(provinceTable, p.Id, nation.Id, initialControllerColumn, claims.GetValueOrDefault(p.Id)))
                .Sum(p => p.Population);
            bool highTension = !economy.IsDisabled && sim.Relations.Any(r => !r.AtWar && r.Tension <= -60 &&
                ((r.NationA == nation.Id && savedNations.GetValueOrDefault(r.NationB)?.EconomyInputs?.IsDisabled == false) ||
                 (r.NationB == nation.Id && savedNations.GetValueOrDefault(r.NationA)?.EconomyInputs?.IsDisabled == false)));
            nation.ImportedAnnualArmyBudget = EconomyEngine.EstimateAnnualArmyBudget(nation.StateBudget,
                homePopulation, totalPopulation, highTension, atWar, GovernmentModifier("MilitaryPowerMod"),
                save.Turn, economy, data.Params);
        }
    }

    private static int SelectDecadeIndex(int startYear)
    {
        for (int i = DecadeBuckets.Length - 1; i >= 0; i--)
        {
            if (startYear >= DecadeBuckets[i]) return i;
        }
        return 0;
    }

    private static float ParseDecadeSeries(string raw, int decadeIndex, float fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        string[] parts = raw.Split(';');
        int idx = Math.Clamp(decadeIndex, 0, parts.Length - 1);
        return (float)ParseDouble(parts[idx], fallback);
    }

    private static double ParseDouble(string raw, double fallback, NumberStyles style = NumberStyles.Float)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            double.TryParse(raw.Trim(), style, CultureInfo.InvariantCulture, out double v) &&
            double.IsFinite(v))
        {
            return v;
        }
        return fallback;
    }
}
