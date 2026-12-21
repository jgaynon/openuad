using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenUad.Assets;
using OpenUad.Core;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Scoreboard;

/// <summary>
/// Headless scoreboard: loads a recorded vanilla campaign save, rebuilds the same campaign in OpenUAD
/// with <see cref="CampaignFactory.FromSave"/>, and reports how the two states differ by area.
/// Read-only by design: the save file is only ever opened, never written.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        string install = @"E:\dev\uadrecomp\work\iso-base\game";
        string saveDir = @"E:\dev\uadrecomp\work\iso-base";
        string outPath = null!;
        bool verbose = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--install":
                    install = args[++i];
                    break;
                case "--save-dir":
                    saveDir = args[++i];
                    break;
                case "--out":
                    outPath = args[++i];
                    break;
                case "--verbose":
                    verbose = true;
                    break;
                default:
                    Console.Error.WriteLine($"unknown argument: {args[i]}");
                    return 2;
            }
        }

        if (outPath is null)
        {
            Console.Error.WriteLine("usage: OpenUad.Scoreboard --install <dir> --save-dir <dir> --out <file.json> [--verbose]");
            return 2;
        }

        var data = VanillaAssetsDataLoader.LoadFromInstall(install);
        var catalog = ShipCatalog.FromGameData(data);

        var saves = Directory.GetFiles(saveDir, "*.bin").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        if (saves.Length == 0)
        {
            Console.Error.WriteLine($"no .bin saves found in {saveDir}");
            return 2;
        }

        var results = new List<SaveScoreboardResult>();
        foreach (string savePath in saves)
        {
            try
            {
                var summary = UadSaveReader.ReadFile(savePath);
                var saved = CampaignSave.Read(summary);
                var sim = CampaignFactory.FromSave(saved, data, catalog,
                    humanPlayerId: saved.HumanPlayerId ?? saved.Nations.FirstOrDefault()?.Name ?? "britain",
                    difficulty: null,
                    ruleset: null);

                var board = Scoreboard.Compare(saved, sim, savePath);
                results.Add(board);
                if (verbose)
                    Console.WriteLine($"{Path.GetFileName(savePath)}: turn {saved.Turn}, {board.AreaCount} areas differ");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"failed to score {savePath}: {ex.Message}");
                results.Add(new SaveScoreboardResult
                {
                    SaveFile = Path.GetFileName(savePath),
                    Error = ex.Message,
                });
            }
        }

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outPath!) ?? ".");
        File.WriteAllText(outPath, JsonSerializer.Serialize(new ScoreboardReport { Saves = results }, options));
        Console.WriteLine($"wrote {results.Count} save results to {outPath}");
        return results.Any(r => r.Error is not null) ? 1 : 0;
    }
}

/// <summary>The whole scoreboard run: one entry per save file.</summary>
public sealed record ScoreboardReport
{
    public List<SaveScoreboardResult> Saves { get; init; } = new();
}

/// <summary>Per-save scoreboard: the areas that differ between the decoded vanilla save and OpenUAD's rebuild.</summary>
public sealed record SaveScoreboardResult
{
    public string SaveFile { get; init; } = "";
    public int? Turn { get; init; }
    public int StartYear { get; init; }
    public string? HumanPlayerId { get; init; }
    public string? Error { get; init; }
    public int AreaCount => Areas.Count(a => a.DifferenceCount > 0);
    public List<AreaDiff> Areas { get; init; } = new();
}

/// <summary>One scored area with its per-nation differences.</summary>
public sealed record AreaDiff
{
    public string Area { get; init; } = "";
    public int NationCount { get; init; }
    public int DifferenceCount { get; init; }
    public List<NationDiff> Nations { get; init; } = new();
}

/// <summary>What differs for one nation inside one area.</summary>
public sealed record NationDiff
{
    public string Nation { get; init; } = "";
    public string Field { get; init; } = "";
    public string VanillaValue { get; init; } = "";
    public string OpenUadValue { get; init; } = "";
    public double Delta { get; init; }
}

/// <summary>
/// Compares a decoded vanilla save against an OpenUAD campaign rebuilt from it, area by area.
/// </summary>
public static class Scoreboard
{
    private static readonly string[] Areas =
    {
        "cash", "budget", "research", "construction", "upkeep", "fuel", "crews", "fleet", "diplomacy",
    };

    public static SaveScoreboardResult Compare(SavedCampaign saved, CampaignSimulation sim, string savePath)
    {
        var result = new SaveScoreboardResult
        {
            SaveFile = Path.GetFileName(savePath),
            Turn = saved.Turn,
            StartYear = saved.StartYear,
            HumanPlayerId = saved.HumanPlayerId,
        };

        var vanillaByName = saved.Nations.ToDictionary(n => n.Name, StringComparer.OrdinalIgnoreCase);
        var simByName = sim.Nations.ToDictionary(n => n.Id, StringComparer.OrdinalIgnoreCase);

        foreach (string area in Areas)
        {
            var diffs = new List<NationDiff>();
            foreach (SavedNation vanillaNation in saved.Nations)
            {
                if (!simByName.TryGetValue(vanillaNation.Name, out NationState? simNation))
                {
                    diffs.Add(new NationDiff
                    {
                        Nation = vanillaNation.Name,
                        Field = "nation",
                        VanillaValue = "present",
                        OpenUadValue = "missing",
                        Delta = double.NaN,
                    });
                    continue;
                }

                switch (area)
                {
                    case "cash":
                        AddMoney(diffs, vanillaNation.Name, "cash", vanillaNation.Cash, simNation.Cash);
                        break;
                    case "budget":
                        AddMoney(diffs, vanillaNation.Name, "budget_base", vanillaNation.BudgetBase, simNation.StateBudget);
                        AddFloat(diffs, vanillaNation.Name, "research_budget_percent", vanillaNation.ResearchBudgetPercent ?? 10f, simNation.TechBudgetPercent);
                        AddFloat(diffs, vanillaNation.Name, "intel_budget_percent", 2f, simNation.IntelBudgetPercent);
                        AddFloat(diffs, vanillaNation.Name, "training_budget_percent", 5f, simNation.TrainingBudgetPercent);
                        AddFloat(diffs, vanillaNation.Name, "shipyard_budget_percent", 5f, simNation.ShipyardBudgetPercent);
                        break;
                    case "research":
                        AddResearch(diffs, vanillaNation, simNation);
                        break;
                    case "construction":
                        AddMoney(diffs, vanillaNation.Name, "ship_building_expense", 0, simNation.ShipBuildingExpense);
                        break;
                    case "upkeep":
                        AddMoney(diffs, vanillaNation.Name, "ship_maintenance_expense", 0, simNation.ShipMaintenanceExpense);
                        AddMoney(diffs, vanillaNation.Name, "ship_repair_expense", 0, simNation.ShipRepairExpense);
                        AddMoney(diffs, vanillaNation.Name, "ship_commissioning_expense", 0, simNation.ShipCommissioningExpense);
                        AddMoney(diffs, vanillaNation.Name, "ship_refit_expense", 0, simNation.ShipRefitExpense);
                        AddMoney(diffs, vanillaNation.Name, "ammunition_expense", 0, simNation.AmmunitionExpense);
                        break;
                    case "fuel":
                        AddMoney(diffs, vanillaNation.Name, "fuel_expense", 0, simNation.FuelExpense);
                        break;
                    case "crews":
                        AddCrews(diffs, vanillaNation, simNation, saved.Ships);
                        break;
                    case "fleet":
                        AddFleetMovement(diffs, vanillaNation, simNation, saved.Ships);
                        break;
                    case "diplomacy":
                        // Scored once per campaign after the nation loop, not per nation.
                        break;
                }
            }

            if (area == "diplomacy")
                AddDiplomacy(diffs, saved, sim);

            // Nations that exist in OpenUAD but not in the save are worth reporting too.
            if (area is "cash" or "budget" or "crews" or "fleet")
            {
                foreach (NationState simNation in sim.Nations)
                {
                    if (!vanillaByName.ContainsKey(simNation.Id))
                    {
                        diffs.Add(new NationDiff
                        {
                            Nation = simNation.Id,
                            Field = "nation",
                            VanillaValue = "missing",
                            OpenUadValue = "present",
                            Delta = double.NaN,
                        });
                    }
                }
            }

            result.Areas.Add(new AreaDiff
            {
                Area = area,
                NationCount = saved.Nations.Count,
                DifferenceCount = diffs.Count,
                Nations = diffs,
            });
        }

        return result;
    }

    private static void AddMoney(List<NationDiff> diffs, string nation, string field, double vanilla, double openUad)
    {
        if (Math.Abs(vanilla - openUad) < 0.01)
            return;
        diffs.Add(new NationDiff
        {
            Nation = nation,
            Field = field,
            VanillaValue = vanilla.ToString("F2", CultureInfo.InvariantCulture),
            OpenUadValue = openUad.ToString("F2", CultureInfo.InvariantCulture),
            Delta = openUad - vanilla,
        });
    }

    private static void AddFloat(List<NationDiff> diffs, string nation, string field, float vanilla, float openUad)
    {
        if (Math.Abs(vanilla - openUad) < 0.01f)
            return;
        diffs.Add(new NationDiff
        {
            Nation = nation,
            Field = field,
            VanillaValue = vanilla.ToString("F2", CultureInfo.InvariantCulture),
            OpenUadValue = openUad.ToString("F2", CultureInfo.InvariantCulture),
            Delta = openUad - vanilla,
        });
    }

    private static void AddResearch(List<NationDiff> diffs, SavedNation vanillaNation, NationState simNation)
    {
        var vanillaProgress = vanillaNation.ResearchProgress ?? new Dictionary<string, float>();
        var simById = simNation.Technologies.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        foreach ((string techId, float progress) in vanillaProgress)
        {
            if (!simById.TryGetValue(techId, out TechState? simTech))
            {
                diffs.Add(new NationDiff
                {
                    Nation = vanillaNation.Name,
                    Field = $"research:{techId}",
                    VanillaValue = progress.ToString("F2", CultureInfo.InvariantCulture),
                    OpenUadValue = "missing",
                    Delta = -progress,
                });
                continue;
            }

            if (Math.Abs(progress - simTech.Progress) < 0.01f)
                continue;
            diffs.Add(new NationDiff
            {
                Nation = vanillaNation.Name,
                Field = $"research:{techId}",
                VanillaValue = progress.ToString("F2", CultureInfo.InvariantCulture),
                OpenUadValue = simTech.Progress.ToString("F2", CultureInfo.InvariantCulture),
                Delta = simTech.Progress - progress,
            });
        }

        foreach (TechState simTech in simNation.Technologies)
        {
            if (vanillaProgress.ContainsKey(simTech.Id))
                continue;
            if (simTech.Progress <= 0f)
                continue;
            diffs.Add(new NationDiff
            {
                Nation = vanillaNation.Name,
                Field = $"research:{simTech.Id}",
                VanillaValue = "missing",
                OpenUadValue = simTech.Progress.ToString("F2", CultureInfo.InvariantCulture),
                Delta = simTech.Progress,
            });
        }
    }

    /// <summary>
    /// Crews: vanilla stores no per-ship crew count, so the comparison is ship count plus the average
    /// crew percentage the save records for each nation's ships.
    /// </summary>
    private static void AddCrews(List<NationDiff> diffs, SavedNation vanillaNation, NationState simNation,
        IReadOnlyList<SavedShip> vanillaShips)
    {
        var vanillaShipsOfNation = vanillaShips
            .Where(s => string.Equals(s.Nation, vanillaNation.Name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        AddInt(diffs, vanillaNation.Name, "ship_count", vanillaShipsOfNation.Count, simNation.Fleet.Count);

        static float? AverageCrewPercent(IReadOnlyList<float?> values)
        {
            var present = values.Where(v => v is float percent && float.IsFinite(percent)).Select(v => v!.Value).ToList();
            return present.Count == 0 ? null : present.Average();
        }

        var vanillaCrewPercent = AverageCrewPercent(vanillaShipsOfNation.Select(s => s.VesselState?.CrewPercent).ToList());
        var simCrewPercent = AverageCrewPercent(simNation.Fleet.Select(s => s.ImportedState?.CrewPercent).ToList());
        if (vanillaCrewPercent is float vanillaAvg && simCrewPercent is float simAvg && Math.Abs(vanillaAvg - simAvg) >= 0.5f)
            diffs.Add(new NationDiff
            {
                Nation = vanillaNation.Name,
                Field = "crew_percent_avg",
                VanillaValue = vanillaAvg.ToString("F2", CultureInfo.InvariantCulture),
                OpenUadValue = simAvg.ToString("F2", CultureInfo.InvariantCulture),
                Delta = simAvg - vanillaAvg,
            });
    }

    private static void AddInt(List<NationDiff> diffs, string nation, string field, int vanilla, int openUad)
    {
        if (vanilla == openUad)
            return;
        diffs.Add(new NationDiff
        {
            Nation = nation,
            Field = field,
            VanillaValue = vanilla.ToString(CultureInfo.InvariantCulture),
            OpenUadValue = openUad.ToString(CultureInfo.InvariantCulture),
            Delta = openUad - vanilla,
        });
    }

    /// <summary>
    /// Fleet movement: how many of the nation's ships the save has at sea (and attached to a task
    /// force) versus how many OpenUAD's rebuild carries in the same states.
    /// </summary>
    private static void AddFleetMovement(
        List<NationDiff> diffs,
        SavedNation vanillaNation,
        NationState simNation,
        IReadOnlyList<SavedShip> vanillaShips)
    {
        var vanillaShipsOfNation = vanillaShips
            .Where(s => string.Equals(s.Nation, vanillaNation.Name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var vanillaAtSea = vanillaShipsOfNation.Count(s => s.VesselState?.Status == SavedVesselStatus.AtSea);
        var simAtSea = simNation.Fleet.Count(s => s.ImportedState?.Status == SavedVesselStatus.AtSea);
        AddInt(diffs, vanillaNation.Name, "ships_at_sea", vanillaAtSea, simAtSea);

        var vanillaInTaskForce = vanillaShipsOfNation.Count(s => s.VesselState?.TaskForceId is not null);
        var simInTaskForce = simNation.Fleet.Count(s => s.ImportedState?.TaskForceId is not null);
        AddInt(diffs, vanillaNation.Name, "ships_in_task_force", vanillaInTaskForce, simInTaskForce);
    }

    private static void AddDiplomacy(List<NationDiff> diffs, SavedCampaign saved, CampaignSimulation sim)
    {
        foreach (SavedRelation relation in saved.Relations)
        {
            var match = sim.Relations.FirstOrDefault(r =>
                (string.Equals(r.NationA, relation.NationA, StringComparison.OrdinalIgnoreCase) && string.Equals(r.NationB, relation.NationB, StringComparison.OrdinalIgnoreCase)) ||
                (string.Equals(r.NationA, relation.NationB, StringComparison.OrdinalIgnoreCase) && string.Equals(r.NationB, relation.NationA, StringComparison.OrdinalIgnoreCase)));

            if (match is null)
                continue;

            if (relation.AtWar != match.AtWar)
            {
                diffs.Add(new NationDiff
                {
                    Nation = $"{relation.NationA}/{relation.NationB}",
                    Field = "at_war",
                    VanillaValue = relation.AtWar ? "war" : "peace",
                    OpenUadValue = match.AtWar ? "war" : "peace",
                    Delta = double.NaN,
                });
            }

            if (Math.Abs(relation.Score - match.Tension) >= 0.5f)
            {
                diffs.Add(new NationDiff
                {
                    Nation = $"{relation.NationA}/{relation.NationB}",
                    Field = "relation_score",
                    VanillaValue = relation.Score.ToString("F2", CultureInfo.InvariantCulture),
                    OpenUadValue = match.Tension.ToString("F2", CultureInfo.InvariantCulture),
                    Delta = match.Tension - relation.Score,
                });
            }
        }
    }
}
