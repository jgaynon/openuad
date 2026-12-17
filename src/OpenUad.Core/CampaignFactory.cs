using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>
/// Bootstraps a playable headless <see cref="CampaignSimulation"/> directly from
/// <see cref="LoadedGameData"/> (<c>players.csv</c>, <c>provinces.csv</c>,
/// <c>technologies.csv</c>, <c>relationMatrix.csv</c>, and <c>params.csv</c>).
/// </summary>
public static class CampaignFactory
{
    private static readonly int[] DecadeBuckets = { 1890, 1900, 1910, 1920, 1930, 1940 };

    public static CampaignSimulation CreateFromData(
        LoadedGameData data,
        int startYear,
        string humanPlayerId,
        CampaignDifficulty difficulty = CampaignDifficulty.Normal,
        OpenUadRuleset? ruleset = null,
        int seed = 1900,
        bool majorNationsOnly = true)
    {
        var sim = new CampaignSimulation(startYear, difficulty, data.Params, ruleset, seed);
        int decadeIndex = SelectDecadeIndex(startYear);
        string controllerCol = $"controller_{DecadeBuckets[decadeIndex]}";

        // 1. Load players
        var playersTable = data.GetTable("players");
        var nationMap = new Dictionary<string, NationState>(StringComparer.Ordinal);
        if (playersTable is not null)
        {
            foreach (string id in playersTable.Order)
            {
                if (id is "default" or "start") continue;
                var row = playersTable.Rows[id];
                string enabled = row.GetValueOrDefault("enabled", "").Trim();
                if (enabled is "0" or "-1") continue;
                string ptype = row.GetValueOrDefault("type", "major").Trim();
                if (majorNationsOnly && !ptype.Equals("major", StringComparison.OrdinalIgnoreCase) && id != humanPlayerId)
                {
                    continue;
                }

                string display = row.GetValueOrDefault("nameUi", id);
                if (string.IsNullOrWhiteSpace(display)) display = id;
                double baseIncome = ParseDouble(row.GetValueOrDefault("nation_base_income", ""), 1_000_000.0);
                var nation = new NationState(id, display, id == humanPlayerId, initialCash: 0.0, stateBudget: Math.Max(10_000.0, baseIncome));
                sim.Nations.Add(nation);
                nationMap[id] = nation;
            }
        }

        // 2. Load provinces and aggregate province income into nation StateBudget
        var provTable = data.GetTable("provinces");
        float provIncomeScalar = data.Params.GetFloat("province_income", 1_000_000.0f);
        if (provTable is not null)
        {
            var budgetByNation = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (string pid in provTable.Order)
            {
                if (pid is "default" or "start") continue;
                var row = provTable.Rows[pid];
                string controller = row.GetValueOrDefault(controllerCol, "").Trim();
                if (string.IsNullOrEmpty(controller))
                {
                    controller = row.GetValueOrDefault("controller", "").Trim();
                }
                if (string.IsNullOrEmpty(controller) || !nationMap.ContainsKey(controller))
                {
                    continue;
                }

                double pop = ParseDouble(row.GetValueOrDefault("population", ""), 100_000.0);
                float dev = (float)ParseDouble(row.GetValueOrDefault("development", ""), 1.0);
                sim.Provinces.Add(new ProvinceState(pid, controller, pop, dev));

                double contrib = Math.Max(1.0, dev) * Math.Sqrt(Math.Max(1.0, pop)) * (provIncomeScalar * 0.001);
                budgetByNation[controller] = budgetByNation.GetValueOrDefault(controller) + contrib;
            }

            foreach (var nation in sim.Nations)
            {
                if (budgetByNation.TryGetValue(nation.Id, out double provBudget) && provBudget > 0.0)
                {
                    nation.StateBudget = Math.Max(nation.StateBudget, provBudget);
                }
            }
        }

        float cashStart = data.Params.GetFloat("cash_start_part", 0.25f);
        foreach (var nation in sim.Nations)
        {
            nation.Cash = nation.StateBudget * Math.Max(0.05f, cashStart);
        }

        // 3. Load technologies for each nation (pre-startYear techs start researched)
        var techTable = data.GetTable("technologies");
        if (techTable is not null)
        {
            var levelByType = new Dictionary<string, int>(StringComparer.Ordinal);
            var templateTechs = new List<(string Id, string Type, int Year, int Level, float Cost)>();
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
                templateTechs.Add((tid, ttype, year, level, cost));
            }

            foreach (var nation in sim.Nations)
            {
                foreach (var t in templateTechs)
                {
                    float initialProgress = t.Year <= startYear ? 100f : 0f;
                    nation.Technologies.Add(new TechState(t.Id, t.Type, t.Year, t.Level, t.Cost, progress: initialProgress));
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

        return sim;
    }

    /// <summary>
    /// Continues a real campaign from a decoded save: the shipped tables give the structure, then the save's
    /// cash, province owners, relations, research and turn override it. With a ship catalog the fleets are
    /// built from the saved ships too.
    /// </summary>
    public static CampaignSimulation FromSave(SavedCampaign save, LoadedGameData data, ShipCatalog? catalog = null,
        string humanPlayerId = "britain", CampaignDifficulty difficulty = CampaignDifficulty.Normal,
        OpenUadRuleset? ruleset = null, int seed = 1900)
    {
        var sim = CreateFromData(data, save.StartYear, humanPlayerId, difficulty, ruleset, seed, majorNationsOnly: false);
        var nations = sim.Nations.ToDictionary(n => n.Id, StringComparer.Ordinal);
        foreach (var saved in save.Nations)
        {
            if (nations.TryGetValue(saved.Name, out var nation)) nation.Cash = saved.Cash;
        }
        var provinces = sim.Provinces.ToDictionary(p => p.Id, StringComparer.Ordinal);
        foreach (var saved in save.Provinces)
        {
            if (provinces.TryGetValue(saved.Name, out var province) && saved.Owner.Length > 0)
                province.ControllerId = saved.Owner;
        }
        foreach (var saved in save.Relations)
        {
            var relation = sim.Relations.FirstOrDefault(r =>
                (r.NationA == saved.NationA && r.NationB == saved.NationB) ||
                (r.NationA == saved.NationB && r.NationB == saved.NationA));
            if (relation is null) continue;
            relation.Tension = saved.Score;
            relation.AtWar = saved.AtWar;
        }
        foreach (var saved in save.Nations)
        {
            if (!nations.TryGetValue(saved.Name, out var nation) || saved.ResearchedTechs.Count == 0) continue;
            var researched = new HashSet<string>(saved.ResearchedTechs, StringComparer.Ordinal);
            foreach (var tech in nation.Technologies)
                tech.Progress = researched.Contains(tech.Id) ? 100f : 0f;
        }
        if (catalog is not null)
        {
            var torpedo = TorpedoTech.ForYear(data, save.StartYear);
            foreach (var nation in sim.Nations)
                nation.Fleet.AddRange(CampaignFleet.FleetOf(save, nation.Id, catalog, torpedo));
        }
        sim.RestoreTurn(save.Turn);
        return sim;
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

    private static double ParseDouble(string raw, double fallback)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
            double.IsFinite(v))
        {
            return v;
        }
        return fallback;
    }
}
