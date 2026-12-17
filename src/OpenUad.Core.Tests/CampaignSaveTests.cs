using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenUad.Core;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

/// <summary>
/// Decodes a real campaign save (a local copy supplied out-of-tree, in the working tree's <c>testdata/</c>
/// parity directory) and checks it against the campaign built from the shipped tables. Skips when no save
/// copy or tables are present.
/// </summary>
internal static class CampaignSaveTests
{
    public static IEnumerable<(string Name, Action Body)> All()
    {
        yield return ("A real campaign save decodes into campaign state and ranks like ours", RealSave);
    }

    private static void RealSave()
    {
        string? savePath = FindSave();
        if (savePath is null) return; // Local copies only.
        var summary = UadSaveReader.ReadFile(savePath);
        var saved = CampaignSave.Read(summary);
        Assert(saved.StartYear == 1900, $"start year {saved.StartYear}");
        Assert(saved.Nations.Count >= 8, $"expected the major nations, got {saved.Nations.Count}");
        Assert(saved.Nations.Any(n => n.Name == "china"), "the Chinese Empire save has china");
        Assert(saved.Nations.All(n => double.IsFinite(n.Cash)), "cash must be finite");
        Assert(saved.Nations.First(n => n.Name == "britain").Cash > 1_000_000_000, "Britain is the richest in the save");

        var tables = LoadVanillaTables();
        if (tables is null) return;

        // The save's province owners must match the shipped table's controller column for the same decade.
        if (tables.GetTable("provinces") is { } provincesTable && DecadeColumn(saved.StartYear) is { } column)
        {
            int matched = 0, mismatched = 0;
            foreach (var province in saved.Provinces)
            {
                if (!provincesTable.Rows.TryGetValue(province.Name, out var row)) continue;
                string expected = row.GetValueOrDefault(column, "").Trim();
                if (expected.Length == 0) continue;
                if (province.Owner == expected) matched++;
                else mismatched++;
            }
            Console.WriteLine($"  province owners: {matched} match the save, {mismatched} differ");
            Assert(mismatched == 0, $"{mismatched} provinces disagree with controller column {column}");
            // Most provinces are unowned in the table; every province that names a controller must agree.
            Assert(matched >= 100, $"expected the owned provinces, matched only {matched}");
        }
        var sim = CampaignFactory.CreateFromData(tables, saved.StartYear, "china", CampaignDifficulty.Normal);
        var paired = saved.Nations
            .Where(n => n.Cash > 0)
            .Select(n => (Saved: n.Cash, Ours: sim.Nations.FirstOrDefault(m => m.Id == n.Name)?.Cash))
            .Where(p => p.Ours is not null)
            .Select(p => (p.Saved, Ours: p.Ours!.Value))
            .OrderByDescending(p => p.Saved)
            .ToList();
        foreach (var (savedCash, ourCash) in paired.Take(10))
            Console.WriteLine($"  save={savedCash,15:N0}  ours={ourCash,15:N0}");

        // Ships: every nation owns warships, and the records carry class, tonnage and armour.
        Assert(saved.Ships.Count >= 1000, $"expected the whole fleet, got {saved.Ships.Count}");
        var byNation = saved.Ships.GroupBy(s => s.Nation).ToDictionary(g => g.Key, g => g.Count());
        Console.WriteLine($"  ships: {saved.Ships.Count} total, britain {byNation.GetValueOrDefault("britain")}, china {byNation.GetValueOrDefault("china")}");
        Assert(byNation.GetValueOrDefault("britain") > 100 && byNation.GetValueOrDefault("china") > 50, "major nations own fleets");
        Assert(saved.Ships.All(s => s.Tonnage >= 0f), "tonnage must be readable");
        var battleship = saved.Ships.First(s => s.ShipClass == "bb" && s.Armor.Count > 0);
        Assert(battleship.Armor.Values.Any(mm => mm > 100f), $"{battleship.Name} should have thick armour");

        // Fleets: saved ships become battle-ready ships through the catalog.
        var catalog = ShipCatalog.FromGameData(tables);
        var torpedo = TorpedoTech.ForYear(tables, saved.StartYear);
        var chinese = CampaignFleet.FleetOf(saved, "china", catalog, torpedo);
        var british = CampaignFleet.FleetOf(saved, "britain", catalog, torpedo);
        Console.WriteLine($"  battle-ready fleets: china {chinese.Count} of {byNation.GetValueOrDefault("china")}, britain {british.Count} of {byNation.GetValueOrDefault("britain")}");
        Assert(chinese.Count >= 20 && british.Count >= 20, "most saved ships should become fleet ships");
        var savedBattleship = chinese.First(s => s.ShipClass == "bb");
        Console.WriteLine($"  {savedBattleship.Name}: {savedBattleship.Spec.Tonnage:N0} t, {savedBattleship.Spec.Length:F0} m, " +
            $"{savedBattleship.Spec.Guns.Count} guns, belt {savedBattleship.Spec.Armor.BeltInches:F1} in");
        Assert(savedBattleship.Spec.Guns.Count >= 4, $"{savedBattleship.Name} should carry several guns");
        Assert(savedBattleship.Spec.Armor.BeltInches > 1f, $"{savedBattleship.Name} should have belt armour");

        var rules = new BattleRules(tables.Params, PenetrationTable.FromGameData(tables));
        var result = BattleResolver.Resolve(rules, chinese.Where(s => s.ShipClass == "bb").Take(1).ToList(),
            british.Where(s => s.ShipClass == "bb").Take(1).ToList(), 6000f, 11, maxSeconds: 1800f);
        Console.WriteLine($"  save fleet battle: winner={result.Winner} after {result.Duration:F0}s, sunk {result.Sunk.Count()}, " +
            $"damage {string.Join("/", result.Ships.Select(s => s.DamageTaken.ToString("F0")))}");
        Assert(result.Ships.Count == 2, "both saved ships must fight");
        Assert(result.Ships.All(s => s.DamageTaken > 0f), "both saved ships must take damage");

        // Continuing the real campaign: the save's state overrides the table baseline.
        var continued = CampaignFactory.FromSave(saved, tables, catalog, humanPlayerId: "china");
        Assert(continued.StartYear == saved.StartYear && continued.CurrentTurn == saved.Turn, "the saved date must be restored");
        var china = continued.Nations.First(n => n.Id == "china");
        Assert(Math.Abs(china.Cash - saved.Nations.First(n => n.Name == "china").Cash) < 1.0, "the saved cash must be restored");
        Assert(china.Fleet.Count == chinese.Count, $"the saved fleet must load, {china.Fleet.Count} of {chinese.Count}");
        var savedRelation = saved.Relations.First(r => (r.NationA == "japan" && r.NationB == "russia") || (r.NationA == "russia" && r.NationB == "japan"));
        var ourRelation = continued.Relations.First(r => (r.NationA == "japan" && r.NationB == "russia") || (r.NationA == "russia" && r.NationB == "japan"));
        Assert(Math.Abs(ourRelation.Tension - savedRelation.Score) < 1e-3f && ourRelation.AtWar == savedRelation.AtWar, "the saved relation must be restored");
        var continuedSummary = continued.NextTurn();
        Console.WriteLine($"  continued campaign: turn {continued.CurrentTurn}, {continuedSummary.Nations.Count} nations, cash {continued.Nations.First(n => n.Id == "china").Cash:N0}");
        Assert(double.IsFinite(continued.Nations.First(n => n.Id == "china").Cash), "cash must stay finite after a turn");

        // Relations: the save stores the relationMatrix score for the start decade with its sign.
        int compared = 0;
        foreach (var relation in saved.Relations)
        {
            string a = string.CompareOrdinal(relation.NationA, relation.NationB) < 0 ? relation.NationA : relation.NationB;
            string b = a == relation.NationA ? relation.NationB : relation.NationA;
            var mine = sim.Relations.FirstOrDefault(r => r.NationA == a && r.NationB == b);
            if (mine is null) continue;
            compared++;
            Assert(Math.Abs(mine.Tension - relation.Score) < 1e-3f,
                $"{a}-{b}: our relation {mine.Tension} differs from the save's {relation.Score}");
            Assert(mine.AtWar == relation.AtWar, $"{a}-{b}: war flag differs");
        }
        Console.WriteLine($"  relations compared: {compared}");
        Assert(compared >= 40, $"expected the save's major-nation relations, compared {compared}");

        // Research: the save's completed technologies must be exactly the ones our year rule completes,
        // apart from the special "start" row that has no year.
        var savedChina = saved.Nations.First(n => n.Name == "china");
        var ourChina = sim.Nations.First(n => n.Id == "china");
        var ourResearched = ourChina.Technologies.Where(t => t.IsResearched).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var savedResearched = savedChina.ResearchedTechs.Where(t => t != "start").ToHashSet(StringComparer.Ordinal);
        Console.WriteLine($"  researched: save={savedResearched.Count} ours={ourResearched.Count} " +
            $"onlySave={savedResearched.Except(ourResearched).Count()} onlyOurs={ourResearched.Except(savedResearched).Count()}");
        Assert(savedResearched.SetEquals(ourResearched), "the initial researched technologies must match the save exactly");

        Assert(paired.Count >= 6, $"expected several major nations in both, got {paired.Count}");
        double rho = Spearman(paired.Select(p => p.Saved).ToList(), paired.Select(p => p.Ours).ToList());
        Console.WriteLine($"  Spearman rank correlation of starting cash: {rho:F3}");
        // The economy's exact scale is open, but the relative order of the major nations should hold.
        Assert(rho >= 0.7, $"our starting-cash ranking correlates {rho:F2} with the save, expected at least 0.7");
        // Nation cash is in the same broad range (within an order of magnitude).
        foreach (var (savedCash, ourCash) in paired)
            Assert(ourCash > savedCash / 10 && ourCash < savedCash * 10,
                $"our cash {ourCash:N0} is not within an order of magnitude of the saved {savedCash:N0}");
    }

    private static string? DecadeColumn(int year) => year switch
    {
        < 1895 => "controller_1890",
        < 1905 => "controller_1900",
        < 1915 => "controller_1910",
        < 1925 => "controller_1920",
        < 1935 => "controller_1930",
        _ => "controller_1940",
    };

    /// <summary>Rank correlation with average ranks for ties.</summary>
    private static double Spearman(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        static double[] Ranks(IReadOnlyList<double> values)
        {
            var order = Enumerable.Range(0, values.Count).OrderByDescending(i => values[i]).ToArray();
            var ranks = new double[values.Count];
            for (int i = 0; i < order.Length;)
            {
                int j = i;
                while (j + 1 < order.Length && values[order[j + 1]] == values[order[i]]) j++;
                double rank = (i + j) / 2.0;
                for (int k = i; k <= j; k++) ranks[order[k]] = rank;
                i = j + 1;
            }
            return ranks;
        }
        var ra = Ranks(a);
        var rb = Ranks(b);
        int n = a.Count;
        double d2 = Enumerable.Range(0, n).Sum(i => (ra[i] - rb[i]) * (ra[i] - rb[i]));
        return 1.0 - 6.0 * d2 / (n * (n * n - 1));
    }

    private static string? FindSave()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 10 && dir is not null; i++)
        {
            string backups = Path.Combine(dir, "testdata", "iso-base", "save-backups");
            if (Directory.Exists(backups))
            {
                var save = Directory.EnumerateFiles(backups, "save_*.bin", SearchOption.AllDirectories)
                    .OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault(f => new FileInfo(f).Length > 100_000);
                if (save is not null) return save;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        return null;
    }

    private static LoadedGameData? LoadVanillaTables()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            foreach (string rel in new[]
            {
                Path.Combine("testdata", "iso-base", "unused", "Default_Files", "UAD_Files"),
                Path.Combine("testdata", "iso-taf", "unused", "Default_Files", "UAD_Files"),
            })
            {
                string cand = Path.Combine(dir, rel);
                if (File.Exists(Path.Combine(cand, "players.csv")))
                    return ModOverlayLoader.Load(cand, Array.Empty<ModLayerSpec>());
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        return null;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
