using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenUad.Data;

public sealed record ModLayerSpec(string Name, string DirectoryPath);

public sealed class LoadedGameData
{
    public IReadOnlyDictionary<string, CsvTable> Tables { get; }
    public ParamStore Params { get; }
    public IReadOnlyList<string> AppliedModOrder { get; }
    public IReadOnlyList<DataDiagnostic> Diagnostics { get; }

    public LoadedGameData(
        IReadOnlyDictionary<string, CsvTable> tables,
        ParamStore @params,
        IReadOnlyList<string> appliedModOrder,
        IReadOnlyList<DataDiagnostic> diagnostics)
    {
        Tables = tables;
        Params = @params;
        AppliedModOrder = appliedModOrder;
        Diagnostics = diagnostics;
    }

    public CsvTable? GetTable(string name) => Tables.TryGetValue(name, out var t) ? t : null;
}

/// <summary>
/// Deterministic, read-only table overlay loader: starts from a vanilla baseline directory
/// and applies an ordered list of mod folders (whole-table <c>&lt;table&gt;.csv</c> replacements,
/// <c>&lt;table&gt;_override.csv</c> row overrides, and TAF tables).
/// </summary>
public static class ModOverlayLoader
{
    private static readonly HashSet<string> VanillaSet = new(UadCsvParser.KnownVanillaTables, StringComparer.Ordinal);

    public static LoadedGameData Load(string? baselineDirectory, IReadOnlyList<ModLayerSpec> mods)
    {
        var tables = new Dictionary<string, CsvTable>(StringComparer.Ordinal);
        var diagnostics = new List<DataDiagnostic>();
        var applied = new List<string>();

        if (!string.IsNullOrWhiteSpace(baselineDirectory) && Directory.Exists(baselineDirectory))
        {
            foreach (string file in Directory.EnumerateFiles(baselineDirectory, "*.csv", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.Ordinal))
            {
                string stem = Path.GetFileNameWithoutExtension(file);
                if (!VanillaSet.Contains(stem) && !UadCsvParser.TafTables.ContainsKey(stem))
                {
                    continue;
                }
                var parsed = UadCsvParser.ParseFile(stem, file);
                tables[stem] = parsed;
                diagnostics.AddRange(parsed.Diagnostics);
            }
        }

        foreach (var mod in mods)
        {
            if (string.IsNullOrWhiteSpace(mod.DirectoryPath) || !Directory.Exists(mod.DirectoryPath))
            {
                diagnostics.Add(new DataDiagnostic(
                    DiagnosticSeverity.Error,
                    "missing-mod-dir",
                    mod.Name,
                    null,
                    null,
                    $"Mod directory '{mod.DirectoryPath}' does not exist."));
                continue;
            }

            applied.Add(mod.Name);
            var files = Directory.EnumerateFiles(mod.DirectoryPath, "*.csv", SearchOption.TopDirectoryOnly)
                .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal)
                .ToList();

            // Pass 1: whole-table replacements (vanilla + TAF)
            foreach (string file in files)
            {
                string stem = Path.GetFileNameWithoutExtension(file);
                if (VanillaSet.Contains(stem) || UadCsvParser.TafTables.ContainsKey(stem))
                {
                    var parsed = UadCsvParser.ParseFile(stem, file);
                    tables[stem] = parsed;
                    diagnostics.AddRange(parsed.Diagnostics);
                }
            }

            // Pass 2: sparse *_override.csv files onto existing/replaced vanilla tables
            foreach (string file in files)
            {
                string stem = Path.GetFileNameWithoutExtension(file);
                if (!stem.EndsWith("_override", StringComparison.Ordinal))
                {
                    continue;
                }
                string target = stem[..^"_override".Length];
                if (!VanillaSet.Contains(target))
                {
                    diagnostics.Add(new DataDiagnostic(
                        DiagnosticSeverity.Warning,
                        "unknown-override",
                        Path.GetFileName(file),
                        null,
                        null,
                        $"Mod '{mod.Name}': '{Path.GetFileName(file)}' does not target a known vanilla table."));
                    continue;
                }

                var ov = UadCsvParser.ParseVanilla(target, File.ReadAllBytes(file), Path.GetFileName(file));
                diagnostics.AddRange(ov.Diagnostics);
                tables[target] = tables.TryGetValue(target, out var baseTable)
                    ? ApplyRowOverride(baseTable, ov)
                    : ov;
            }
        }

        var paramStore = tables.TryGetValue("params", out var pt)
            ? ParamStore.FromTable(pt)
            : new ParamStore(new Dictionary<string, string>(StringComparer.Ordinal));

        return new LoadedGameData(tables, paramStore, applied, diagnostics);
    }

    public static CsvTable ApplyRowOverride(CsvTable baseTable, CsvTable overrideTable)
    {
        var columns = new List<string>(baseTable.Columns);
        foreach (string c in overrideTable.Columns)
        {
            if (!columns.Contains(c)) columns.Add(c);
        }

        var rows = new Dictionary<string, IReadOnlyDictionary<string, string>>(baseTable.Rows, StringComparer.Ordinal);
        var order = new List<string>(baseTable.Order);
        var lines = new Dictionary<string, int>(baseTable.LineNumbers, StringComparer.Ordinal);
        var diags = new List<DataDiagnostic>(baseTable.Diagnostics);
        diags.AddRange(overrideTable.Diagnostics);

        foreach (string key in overrideTable.Order)
        {
            var ovRow = overrideTable.Rows[key];
            if (rows.TryGetValue(key, out var existing))
            {
                var merged = new Dictionary<string, string>(columns.Count, StringComparer.Ordinal);
                foreach (string c in columns)
                {
                    string ovVal = ovRow.TryGetValue(c, out var v) ? v : "";
                    string exVal = existing.TryGetValue(c, out var ev) ? ev : "";
                    merged[c] = ovVal.Length > 0 ? ovVal : exVal;
                }
                rows[key] = merged;
            }
            else
            {
                var added = new Dictionary<string, string>(columns.Count, StringComparer.Ordinal);
                foreach (string c in columns)
                {
                    added[c] = ovRow.TryGetValue(c, out var v) ? v : "";
                }
                rows[key] = added;
                order.Add(key);
            }
            lines[key] = overrideTable.LineNumbers[key];
        }

        return new CsvTable(baseTable.Name, baseTable.IsTafTable, columns, order, rows, lines, diags);
    }
}
