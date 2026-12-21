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
/// Headless scoreboard: loads recorded vanilla campaign saves, rebuilds the same campaign state
/// in OpenUAD with <see cref="CampaignFactory.FromSave"/>, and reports truthful snapshot diffs
/// by area. Areas whose vanilla values are absent from the save format or copied verbatim by
/// <see cref="CampaignFactory.FromSave"/> are labeled explicitly rather than reported as exact
/// simulation parity. Read-only by design: save files are only ever opened, never written.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        string? install = null;
        string? saveDir = null;
        string? outPath = null;
        bool verbose = false;
        bool stepTurns = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--install":
                    if (i + 1 >= args.Length) return UsageError("missing value for --install");
                    install = args[++i];
                    break;
                case "--save-dir":
                    if (i + 1 >= args.Length) return UsageError("missing value for --save-dir");
                    saveDir = args[++i];
                    break;
                case "--out":
                    if (i + 1 >= args.Length) return UsageError("missing value for --out");
                    outPath = args[++i];
                    break;
                case "--step-turns":
                    stepTurns = true;
                    break;
                case "--verbose":
                    verbose = true;
                    break;
                default:
                    return UsageError($"unknown argument: {args[i]}");
            }
        }

        if (string.IsNullOrWhiteSpace(install) || string.IsNullOrWhiteSpace(saveDir) || string.IsNullOrWhiteSpace(outPath))
        {
            return UsageError("all of --install, --save-dir, and --out are required");
        }

        if (!Directory.Exists(install))
        {
            Console.Error.WriteLine($"install directory not found: {install}");
            return 2;
        }
        if (!Directory.Exists(saveDir))
        {
            Console.Error.WriteLine($"save directory not found: {saveDir}");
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

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        string? outDir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        if (stepTurns)
        {
            var decodedSaves = new List<(string Path, SavedCampaign Save)>();
            int loadErrors = 0;
            foreach (string savePath in saves)
            {
                try
                {
                    var summary = UadSaveReader.ReadFile(savePath);
                    var saved = CampaignSave.Read(summary);
                    decodedSaves.Add((savePath, saved));
                }
                catch (Exception ex)
                {
                    loadErrors++;
                    Console.Error.WriteLine($"failed to read {savePath}: {ex.Message}");
                }
            }

            var transitions = new List<TurnTransitionResult>();
            var groups = decodedSaves
                .GroupBy(entry => (entry.Save.StartYear, Player: (entry.Save.HumanPlayerId ?? "").ToLowerInvariant()))
                .OrderBy(g => g.Key.StartYear)
                .ThenBy(g => g.Key.Player, StringComparer.Ordinal);

            foreach (var group in groups)
            {
                var ordered = group.OrderBy(entry => entry.Save.Turn).ToList();
                for (int i = 0; i + 1 < ordered.Count; i++)
                {
                    var (prevPath, prev) = ordered[i];
                    var (nextPath, next) = ordered[i + 1];
                    if (next.Turn != prev.Turn + 1) continue;

                    try
                    {
                        var sim = CampaignFactory.FromSave(prev, data, catalog,
                            humanPlayerId: prev.HumanPlayerId ?? prev.Nations.FirstOrDefault()?.Name ?? "britain",
                            difficulty: null,
                            ruleset: null);
                        sim.NextTurn();
                        var transition = Scoreboard.CompareStep(prev, next, sim, prevPath, nextPath);
                        transitions.Add(transition);
                        if (verbose)
                            Console.WriteLine($"{Path.GetFileName(prevPath)} -> {Path.GetFileName(nextPath)} ({group.Key.Player} t{prev.Turn}->t{next.Turn}): {transition.AreaCount} areas differ");
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"failed to step {prevPath} -> {nextPath}: {ex.Message}");
                        transitions.Add(new TurnTransitionResult
                        {
                            FromSave = Path.GetFileName(prevPath),
                            ToSave = Path.GetFileName(nextPath),
                            FromTurn = prev.Turn,
                            ToTurn = next.Turn,
                            StartYear = prev.StartYear,
                            HumanPlayerId = prev.HumanPlayerId,
                            Error = ex.Message,
                        });
                    }
                }
            }

            var stepReport = Scoreboard.BuildStepReport(transitions);
            File.WriteAllText(outPath, JsonSerializer.Serialize(stepReport, options));
            Console.WriteLine($"wrote {transitions.Count} turn transition results to {outPath}");
            return loadErrors > 0 || transitions.Any(t => t.Error is not null) ? 1 : 0;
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

        File.WriteAllText(outPath, JsonSerializer.Serialize(new ScoreboardReport { Saves = results }, options));
        Console.WriteLine($"wrote {results.Count} save results to {outPath}");
        return results.Any(r => r.Error is not null) ? 1 : 0;
    }

    private static int UsageError(string message)
    {
        Console.Error.WriteLine($"error: {message}");
        Console.Error.WriteLine("usage: OpenUad.Scoreboard --install <dir> --save-dir <dir> --out <file.json> [--step-turns] [--verbose]");
        return 2;
    }
}

/// <summary>The whole scoreboard run: one entry per save file.</summary>
public sealed record ScoreboardReport
{
    public List<SaveScoreboardResult> Saves { get; init; } = new();
}

/// <summary>Turn-stepped scoreboard run: compares OpenUAD stepped 1 turn from t(N) against actual t(N+1).</summary>
public sealed record ScoreboardStepReport
{
    public int TransitionCount { get; init; }
    public Dictionary<string, AreaStepSummary> SummaryByArea { get; init; } = new();
    public List<TurnTransitionResult> Transitions { get; init; } = new();
}

public sealed record AreaStepSummary
{
    public int TotalDifferences { get; init; }
    public int TotalSkippedNations { get; init; }
    public int TransitionsWithDiffs { get; init; }
    public double? MedianAbsDelta { get; init; }
    public double? MeanAbsDelta { get; init; }
    public double? MaxAbsDelta { get; init; }
    public Dictionary<string, int> FieldsByCount { get; init; } = new();
}

public sealed record TurnTransitionResult
{
    public string FromSave { get; init; } = "";
    public string ToSave { get; init; } = "";
    public int FromTurn { get; init; }
    public int ToTurn { get; init; }
    public int StartYear { get; init; }
    public string? HumanPlayerId { get; init; }
    public string? Error { get; init; }
    public int AreaCount => Areas.Count(a => a.DifferenceCount > 0);
    public List<AreaDiff> Areas { get; init; } = new();
}

/// <summary>Per-save scoreboard: the areas compared between the decoded vanilla save and OpenUAD's rebuild.</summary>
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

/// <summary>
/// One scored area with its per-nation/per-relation differences.
/// <see cref="Status"/> is one of:
/// <list type="bullet">
/// <item><description><c>compared</c>: meaningfully compared against decoded save fields.</description></item>
/// <item><description><c>copy-roundtrip</c>: FromSave copies these values directly from the save (checks round-trip fidelity, not turn simulation parity).</description></item>
/// <item><description><c>not-in-save</c>: vanilla save snapshot does not store comparable values for these fields.</description></item>
/// </list>
/// </summary>
public sealed record AreaDiff
{
    public string Area { get; init; } = "";
    public string Status { get; init; } = "compared";
    public string? Note { get; init; }
    public int NationCount { get; init; }
    public int SkippedNationCount { get; init; }
    public int DifferenceCount { get; init; }
    public List<NationDiff> Nations { get; init; } = new();
}

/// <summary>What differs for one nation (or relation pair) inside one area.</summary>
public sealed record NationDiff
{
    public string Nation { get; init; } = "";
    public string Field { get; init; } = "";
    public string VanillaValue { get; init; } = "";
    public string OpenUadValue { get; init; } = "";
    public double? Delta { get; init; }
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
            int skippedNations = 0;
            string status = area switch
            {
                "construction" or "upkeep" or "fuel" => "not-in-save",
                "cash" or "crews" or "fleet" or "diplomacy" => "copy-roundtrip",
                _ => "compared",
            };
            string? note = area switch
            {
                "construction" or "upkeep" or "fuel" =>
                    "Vanilla save snapshots do not store these monthly expense totals; compare t(N)->t(N+1) deltas instead.",
                "cash" or "crews" or "fleet" or "diplomacy" =>
                    "CampaignFactory.FromSave copies these fields directly from the save; 0 diffs confirms round-trip fidelity, not turn simulation parity.",
                "budget" =>
                    "Compares saved research_budget_percent only. SavedNation.BudgetBase is the naval-share adjustment integer (not StateBudget/GDP), and intel/training/shipyard percents are not yet decoded in SavedNation.",
                _ => null,
            };

            if (status != "not-in-save")
            {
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
                            Delta = null,
                        });
                        continue;
                    }

                    switch (area)
                    {
                        case "cash":
                            AddMoney(diffs, vanillaNation.Name, "cash", vanillaNation.Cash, simNation.Cash);
                            break;
                        case "budget":
                            if (vanillaNation.ResearchBudgetPercent is float savedResearchPct)
                                AddFloat(diffs, vanillaNation.Name, "research_budget_percent", savedResearchPct, simNation.TechBudgetPercent);
                            else
                                skippedNations++;
                            break;
                        case "research":
                            if (!HasSavedResearch(vanillaNation))
                            {
                                skippedNations++;
                                break;
                            }
                            AddResearch(diffs, vanillaNation, simNation);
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
            }

            if (area == "research" && skippedNations > 0)
            {
                note = $"Skipped {skippedNations} nation(s) with no saved research record (vanilla saves only emit research records for major powers; FromSave intentionally leaves minor nations at CreateFromData defaults). Ignored special sentinel marker 'start' (CampaignFactory excludes type=special rows).";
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
                            Delta = null,
                        });
                    }
                }
            }

            result.Areas.Add(new AreaDiff
            {
                Area = area,
                Status = status,
                Note = note,
                NationCount = saved.Nations.Count,
                SkippedNationCount = skippedNations,
                DifferenceCount = diffs.Count,
                Nations = diffs,
            });
        }

        return result;
    }

    public static TurnTransitionResult CompareStep(
        SavedCampaign prev,
        SavedCampaign next,
        CampaignSimulation stepped,
        string prevPath,
        string nextPath)
    {
        var result = new TurnTransitionResult
        {
            FromSave = Path.GetFileName(prevPath),
            ToSave = Path.GetFileName(nextPath),
            FromTurn = prev.Turn,
            ToTurn = next.Turn,
            StartYear = prev.StartYear,
            HumanPlayerId = prev.HumanPlayerId,
        };

        var prevByName = prev.Nations.ToDictionary(n => n.Name, StringComparer.OrdinalIgnoreCase);
        var simByName = stepped.Nations.ToDictionary(n => n.Id, StringComparer.OrdinalIgnoreCase);
        string[] stepAreas = { "cash", "research", "crews", "fleet", "diplomacy" };

        foreach (string area in stepAreas)
        {
            var diffs = new List<NationDiff>();
            int skippedNations = 0;
            string? note = area switch
            {
                "cash" => "Compares end-of-turn cash and monthly cash delta (t(N+1) - t(N)) after one NextTurn() step.",
                "research" => "Compares research progress after one NextTurn() step; ignores minor nations with no saved record and special sentinel marker 'start'.",
                "crews" => "Compares ship count and average crew percent after one NextTurn() step.",
                "fleet" => "Compares ships_at_sea and ships_in_task_force after one NextTurn() step.",
                "diplomacy" => "Compares bilateral war flags and relation scores after one NextTurn() step.",
                _ => null,
            };

            foreach (SavedNation nextNation in next.Nations)
            {
                if (!simByName.TryGetValue(nextNation.Name, out NationState? simNation))
                {
                    diffs.Add(new NationDiff
                    {
                        Nation = nextNation.Name,
                        Field = "nation",
                        VanillaValue = "present",
                        OpenUadValue = "missing",
                        Delta = null,
                    });
                    continue;
                }

                switch (area)
                {
                    case "cash":
                        AddMoney(diffs, nextNation.Name, "cash", nextNation.Cash, simNation.Cash);
                        if (prevByName.TryGetValue(nextNation.Name, out var prevNation))
                        {
                            double vanillaDelta = nextNation.Cash - prevNation.Cash;
                            double simDelta = simNation.Cash - prevNation.Cash;
                            AddMoney(diffs, nextNation.Name, "cash_delta", vanillaDelta, simDelta);
                        }
                        break;
                    case "research":
                        if (!HasSavedResearch(nextNation))
                        {
                            skippedNations++;
                            break;
                        }
                        AddResearch(diffs, nextNation, simNation);
                        break;
                    case "crews":
                        AddCrews(diffs, nextNation, simNation, next.Ships);
                        break;
                    case "fleet":
                        AddFleetMovement(diffs, nextNation, simNation, next.Ships);
                        break;
                    case "diplomacy":
                        break;
                }
            }

            if (area == "diplomacy")
                AddDiplomacy(diffs, next, stepped);

            result.Areas.Add(new AreaDiff
            {
                Area = area,
                Status = "step-compared",
                Note = note,
                NationCount = next.Nations.Count,
                SkippedNationCount = skippedNations,
                DifferenceCount = diffs.Count,
                Nations = diffs,
            });
        }

        return result;
    }

    public static ScoreboardStepReport BuildStepReport(List<TurnTransitionResult> transitions)
    {
        var summary = new Dictionary<string, AreaStepSummary>(StringComparer.Ordinal);
        string[] stepAreas = { "cash", "research", "crews", "fleet", "diplomacy" };
        foreach (string area in stepAreas)
        {
            int totalDiffs = 0, totalSkipped = 0, withDiffs = 0;
            var fields = new Dictionary<string, int>(StringComparer.Ordinal);
            var absDeltas = new List<double>();
            foreach (var tr in transitions)
            {
                var ad = tr.Areas.FirstOrDefault(a => a.Area == area);
                if (ad is null) continue;
                totalDiffs += ad.DifferenceCount;
                totalSkipped += ad.SkippedNationCount;
                if (ad.DifferenceCount > 0) withDiffs++;
                foreach (var n in ad.Nations)
                {
                    fields[n.Field] = fields.GetValueOrDefault(n.Field) + 1;
                    if (n.Delta is double d && double.IsFinite(d)) absDeltas.Add(Math.Abs(d));
                }
            }
            absDeltas.Sort();
            double? median = absDeltas.Count == 0 ? null : absDeltas[absDeltas.Count / 2];
            double? mean = absDeltas.Count == 0 ? null : absDeltas.Average();
            double? max = absDeltas.Count == 0 ? null : absDeltas[^1];
            summary[area] = new AreaStepSummary
            {
                TotalDifferences = totalDiffs,
                TotalSkippedNations = totalSkipped,
                TransitionsWithDiffs = withDiffs,
                MedianAbsDelta = median,
                MeanAbsDelta = mean,
                MaxAbsDelta = max,
                FieldsByCount = fields.OrderByDescending(kv => kv.Value).ToDictionary(kv => kv.Key, kv => kv.Value),
            };
        }

        return new ScoreboardStepReport
        {
            TransitionCount = transitions.Count,
            SummaryByArea = summary,
            Transitions = transitions,
        };
    }

    private static bool HasSavedResearch(SavedNation nation) =>
        nation.ResearchProgress is { Count: > 0 } || nation.ResearchedTechs.Count > 0;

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
            // 'start' is a special sentinel row (type=special, no year/cost/effect) intentionally excluded by CampaignFactory.
            if (techId.Equals("start", StringComparison.OrdinalIgnoreCase))
                continue;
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

    private static (string A, string B) PairKey(string a, string b)
    {
        string la = a.ToLowerInvariant();
        string lb = b.ToLowerInvariant();
        return string.CompareOrdinal(la, lb) <= 0 ? (la, lb) : (lb, la);
    }

    private static void AddDiplomacy(List<NationDiff> diffs, SavedCampaign saved, CampaignSimulation sim)
    {
        var simByPair = new Dictionary<(string, string), DiplomaticRelation>();
        foreach (var rel in sim.Relations)
        {
            simByPair.TryAdd(PairKey(rel.NationA, rel.NationB), rel);
        }

        var savedPairs = new HashSet<(string, string)>();
        foreach (SavedRelation relation in saved.Relations)
        {
            var key = PairKey(relation.NationA, relation.NationB);
            savedPairs.Add(key);
            if (!simByPair.TryGetValue(key, out var match))
            {
                diffs.Add(new NationDiff
                {
                    Nation = $"{relation.NationA}/{relation.NationB}",
                    Field = "relation",
                    VanillaValue = "present",
                    OpenUadValue = "missing",
                    Delta = null,
                });
                continue;
            }

            if (relation.AtWar != match.AtWar)
            {
                diffs.Add(new NationDiff
                {
                    Nation = $"{relation.NationA}/{relation.NationB}",
                    Field = "at_war",
                    VanillaValue = relation.AtWar ? "war" : "peace",
                    OpenUadValue = match.AtWar ? "war" : "peace",
                    Delta = null,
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

        foreach (var rel in sim.Relations)
        {
            if (!savedPairs.Contains(PairKey(rel.NationA, rel.NationB)))
            {
                diffs.Add(new NationDiff
                {
                    Nation = $"{rel.NationA}/{rel.NationB}",
                    Field = "relation",
                    VanillaValue = "missing",
                    OpenUadValue = "present",
                    Delta = null,
                });
            }
        }
    }
}
