using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OpenUad.Data;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

public sealed record DataDiagnostic(
    DiagnosticSeverity Severity,
    string Code,
    string SourceFile,
    int? Line,
    string? Column,
    string Message);

public sealed record TafTableSpec(
    string Name,
    string[] KeyColumns,
    bool HasDefaultRow,
    string RepeatPolicy);

/// <summary>
/// Parsed UAD or TAF table indexed by row key (preserving file order and line provenance).
/// </summary>
public sealed class CsvTable
{
    public string Name { get; }
    public bool IsTafTable { get; }
    public IReadOnlyList<string> Columns { get; }
    public IReadOnlyList<string> Order { get; }
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Rows { get; }
    public IReadOnlyDictionary<string, int> LineNumbers { get; }
    public IReadOnlyList<DataDiagnostic> Diagnostics { get; }

    public CsvTable(
        string name,
        bool isTafTable,
        IReadOnlyList<string> columns,
        IReadOnlyList<string> order,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> rows,
        IReadOnlyDictionary<string, int> lineNumbers,
        IReadOnlyList<DataDiagnostic> diagnostics)
    {
        Name = name;
        IsTafTable = isTafTable;
        Columns = columns;
        Order = order;
        Rows = rows;
        LineNumbers = lineNumbers;
        Diagnostics = diagnostics;
    }

    public string? GetCell(string key, string column)
    {
        if (Rows.TryGetValue(key, out var row) && row.TryGetValue(column, out var val))
        {
            return val;
        }
        return null;
    }
}

/// <summary>
/// Clean-room implementation of the vanilla CSV parser and TAF's CSV reader dialect.
/// </summary>
public static class UadCsvParser
{
    public static readonly IReadOnlyList<string> KnownVanillaTables = new[]
    {
        "loadingScreens", "params", "statEffects", "stats", "shipTypes", "guns",
        "torpedoTubes", "accuracies", "penetration", "players", "partCategories",
        "parts", "submarines", "partModels", "randParts", "randPartsRefit",
        "events", "compTypes", "components", "techGroups", "techTypes",
        "techEffects", "technologies", "battleTypes", "missions", "tooltips",
        "shipNames", "help", "battleTypeEx", "crewTrainingLevels",
        "aiPersonalities", "aiAdmirals", "relationMatrix", "canals",
        "governmentMod",
    };

    /// <summary>
    /// Campaign map tables that ship beside the queued tables in the game's resources and are keyed by name, the
    /// same way the community override loader reads them.
    /// </summary>
    public static readonly IReadOnlyList<string> CampaignMapTables = new[] { "provinces", "ports", "areas" };

    public static readonly IReadOnlyDictionary<string, TafTableSpec> TafTables =
        new Dictionary<string, TafTableSpec>(StringComparer.Ordinal)
        {
            ["accuraciesEx"] = new("accuraciesEx", new[] { "subname", "name" }, true, "last"),
            ["areas"] = new("areas", new[] { "name" }, true, "first"),
            ["flags"] = new("flags", new[] { "name" }, false, "first"),
            ["genarmordata"] = new("genarmordata", new[] { "shipType", "year" }, false, "all"),
            ["hullData"] = new("hullData", new[] { "name" }, true, "fails"),
            ["mounts"] = new("mounts", new[] { "parent", "index" }, true, "last"),
            ["ports"] = new("ports", new[] { "name" }, true, "first"),
            ["predefinedDesignsData"] = new("predefinedDesignsData", new[] { "name" }, false, "all"),
            ["provinces"] = new("provinces", new[] { "name" }, true, "first"),
            ["sprites"] = new("sprites", new[] { "name" }, false, "first"),
        };

    private static readonly HashSet<string> FalseValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "-", "0", "f", "false", "n",
    };

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static CsvTable ParseFile(string tableName, string filePath)
    {
        byte[] raw = File.ReadAllBytes(filePath);
        string label = Path.GetFileName(filePath);
        return TafTables.ContainsKey(tableName)
            ? ParseTaf(tableName, raw, label)
            : ParseVanilla(tableName, raw, label);
    }

    public static CsvTable ParseVanilla(string tableName, byte[] rawBytes, string fileLabel)
    {
        var diags = new List<DataDiagnostic>();
        string text;
        try
        {
            text = StrictUtf8.GetString(rawBytes);
        }
        catch (DecoderFallbackException ex)
        {
            diags.Add(new DataDiagnostic(DiagnosticSeverity.Error, "encoding", fileLabel, null, null, $"Invalid UTF-8: {ex.Message}"));
            return EmptyTable(tableName, isTaf: false, diags);
        }

        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
            diags.Add(new DataDiagnostic(DiagnosticSeverity.Warning, "bom", fileLabel, 1, null, "File begins with a UTF-8 BOM."));
        }

        int lineOffset = 0;
        int atIdx = text.IndexOf('@');
        if (atIdx >= 0)
        {
            for (int i = 0; i < atIdx; i++)
            {
                if (text[i] == '\n') lineOffset++;
            }
            text = text[(atIdx + 1)..];
        }

        var records = ScanRecords(text, lineOffset, fileLabel, diags)
            .Where(r => r.Fields.Count > 0 && r.Fields.Any(f => f.Length > 0) && !r.Fields[0].StartsWith('#'))
            .ToList();

        if (records.Count == 0)
        {
            diags.Add(new DataDiagnostic(DiagnosticSeverity.Error, "no-header", fileLabel, null, null, "No rows remain after comments."));
            return EmptyTable(tableName, isTaf: false, diags);
        }

        var headerRec = records[0];
        var kept = new List<string?>(headerRec.Fields.Count);
        var columns = new List<string>();
        var seenCols = new HashSet<string>(StringComparer.Ordinal);
        foreach (string h in headerRec.Fields)
        {
            if (h.Length == 0 || h.StartsWith('#'))
            {
                kept.Add(null);
                continue;
            }
            if (!seenCols.Add(h))
            {
                kept.Add(null);
                diags.Add(new DataDiagnostic(DiagnosticSeverity.Error, "duplicate-column", fileLabel, headerRec.Line, h, $"Duplicate column '{h}'."));
                continue;
            }
            kept.Add(h);
            columns.Add(h);
        }

        if (!seenCols.Contains("name"))
        {
            diags.Add(new DataDiagnostic(DiagnosticSeverity.Error, "no-name-column", fileLabel, headerRec.Line, null, "Table has no 'name' column."));
            return EmptyTable(tableName, isTaf: false, diags);
        }

        bool hasEnabled = seenCols.Contains("enabled");
        string enabledFallback = fileLabel.EndsWith("_override.csv", StringComparison.Ordinal) ? "1" : "";

        var parsedRows = new List<(int Line, Dictionary<string, string> Row, bool IsEnabled)>();
        for (int r = 1; r < records.Count; r++)
        {
            var rec = records[r];
            if (rec.Fields.Count != headerRec.Fields.Count)
            {
                diags.Add(new DataDiagnostic(
                    DiagnosticSeverity.Error,
                    "row-width",
                    fileLabel,
                    rec.Line,
                    null,
                    $"Row has {rec.Fields.Count} fields, expected {headerRec.Fields.Count}."));
            }

            var row = new Dictionary<string, string>(columns.Count, StringComparer.Ordinal);
            for (int c = 0; c < kept.Count; c++)
            {
                string? col = kept[c];
                if (col is not null)
                {
                    row[col] = c < rec.Fields.Count ? rec.Fields[c] : "";
                }
            }

            bool isEnabled = true;
            if (hasEnabled)
            {
                string nm = row.GetValueOrDefault("name", "");
                if (nm == "default")
                {
                    enabledFallback = row.GetValueOrDefault("enabled", "");
                    isEnabled = true;
                }
                else
                {
                    string eff = row.GetValueOrDefault("enabled", "");
                    if (eff.Length == 0) eff = enabledFallback;
                    isEnabled = !FalseValues.Contains(eff);
                }
            }

            parsedRows.Add((rec.Line, row, isEnabled));
        }

        // First-enabled-wins duplicate picking (the vanilla parser keeps the first enabled row)
        var picked = new Dictionary<string, (int Line, Dictionary<string, string> Row, bool IsEnabled)>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var item in parsedRows)
        {
            string name = item.Row.GetValueOrDefault("name", "");
            if (name.Length == 0) continue;

            if (!picked.TryGetValue(name, out var existing))
            {
                picked[name] = item;
                order.Add(name);
            }
            else if (item.IsEnabled && !existing.IsEnabled)
            {
                picked[name] = item;
                diags.Add(new DataDiagnostic(
                    DiagnosticSeverity.Info,
                    "disabled-duplicate",
                    fileLabel,
                    existing.Line,
                    "name",
                    $"Duplicate '{name}': line {existing.Line} is disabled; using enabled line {item.Line}."));
            }
            else if (item.IsEnabled)
            {
                diags.Add(new DataDiagnostic(
                    DiagnosticSeverity.Warning,
                    "duplicate-name",
                    fileLabel,
                    item.Line,
                    "name",
                    $"Duplicate '{name}': line {item.Line} ignored; kept line {existing.Line}."));
            }
        }

        var finalRows = new Dictionary<string, IReadOnlyDictionary<string, string>>(picked.Count, StringComparer.Ordinal);
        var lines = new Dictionary<string, int>(picked.Count, StringComparer.Ordinal);
        foreach (string key in order)
        {
            var p = picked[key];
            finalRows[key] = p.Row;
            lines[key] = p.Line;
        }

        return new CsvTable(tableName, isTafTable: false, columns, order, finalRows, lines, diags);
    }

    public static CsvTable ParseTaf(string tableName, byte[] rawBytes, string fileLabel)
    {
        if (!TafTables.TryGetValue(tableName, out var spec))
        {
            throw new ArgumentException($"Unknown TAF table '{tableName}'.", nameof(tableName));
        }

        var diags = new List<DataDiagnostic>();
        string text;
        try
        {
            text = StrictUtf8.GetString(rawBytes);
        }
        catch (DecoderFallbackException ex)
        {
            diags.Add(new DataDiagnostic(DiagnosticSeverity.Error, "encoding", fileLabel, null, null, $"Invalid UTF-8: {ex.Message}"));
            return EmptyTable(tableName, isTaf: true, diags);
        }
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];

        var records = ScanRecords(text, 0, fileLabel, diags)
            .Where(r => r.Fields.Any(f => f.Length > 0) && !r.Fields[0].StartsWith('#'))
            .ToList();

        if (records.Count == 0)
        {
            diags.Add(new DataDiagnostic(DiagnosticSeverity.Error, "no-header", fileLabel, null, null, "No header row found."));
            return EmptyTable(tableName, isTaf: true, diags);
        }

        var headerRec = records[0];
        var header = new List<string>(headerRec.Fields);
        for (int i = 0; i < header.Count; i++)
        {
            if (header[i].StartsWith('@'))
            {
                header[i] = header[i][1..];
                break;
            }
        }
        while (header.Count > 0 && (header[^1].Length == 0 || header[^1].StartsWith('#')))
        {
            header.RemoveAt(header.Count - 1);
        }

        var colIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var columns = new List<string>();
        for (int i = 0; i < header.Count; i++)
        {
            string h = header[i];
            if (h.Length == 0 || h.StartsWith('#')) continue;
            if (!colIndex.ContainsKey(h))
            {
                colIndex[h] = i;
                columns.Add(h);
            }
        }

        var missingKeys = spec.KeyColumns.Where(k => !colIndex.ContainsKey(k)).ToList();
        if (missingKeys.Count > 0)
        {
            diags.Add(new DataDiagnostic(
                DiagnosticSeverity.Error,
                "no-key-column",
                fileLabel,
                headerRec.Line,
                null,
                $"{tableName} is missing key column(s): {string.Join(", ", missingKeys)}."));
            return EmptyTable(tableName, isTaf: true, diags);
        }

        var rows = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        var order = new List<string>();
        var lines = new Dictionary<string, int>(StringComparer.Ordinal);
        List<string>? defaults = null;
        int newMountSeq = 0;

        for (int r = 1; r < records.Count; r++)
        {
            var rec = records[r];
            if (rec.Fields.Count < header.Count)
            {
                diags.Add(new DataDiagnostic(
                    DiagnosticSeverity.Error,
                    "row-width",
                    fileLabel,
                    rec.Line,
                    null,
                    $"Row has {rec.Fields.Count} fields, needs at least {header.Count}."));
                continue;
            }

            if (spec.HasDefaultRow && defaults is null && rec.Fields[0] == "default")
            {
                defaults = rec.Fields;
                continue;
            }

            var row = new Dictionary<string, string>(columns.Count, StringComparer.Ordinal);
            foreach (var (col, idx) in colIndex)
            {
                string val = idx < rec.Fields.Count ? rec.Fields[idx] : "";
                if (val.Length == 0 && defaults is not null && idx > 0 && idx < defaults.Count)
                {
                    val = defaults[idx];
                }
                row[col] = val;
            }

            string key;
            if (tableName == "mounts" && row.GetValueOrDefault("index", "") is "" or "-1")
            {
                newMountSeq++;
                key = $"{row.GetValueOrDefault("parent", "")}/__new_{newMountSeq}";
            }
            else
            {
                key = string.Join("/", spec.KeyColumns.Select(k => row.GetValueOrDefault(k, "")).Where(v => v.Length > 0));
            }

            if (key.Length == 0) continue;

            if (rows.ContainsKey(key))
            {
                diags.Add(new DataDiagnostic(
                    DiagnosticSeverity.Warning,
                    "duplicate-key",
                    fileLabel,
                    rec.Line,
                    null,
                    $"Duplicate TAF key '{key}' at line {rec.Line} (policy: {spec.RepeatPolicy})."));
                if (spec.RepeatPolicy != "last") continue;
            }
            else
            {
                order.Add(key);
            }

            rows[key] = row;
            lines[key] = rec.Line;
        }

        return new CsvTable(tableName, isTafTable: true, columns, order, rows, lines, diags);
    }

    private static CsvTable EmptyTable(string name, bool isTaf, List<DataDiagnostic> diags) =>
        new(
            name,
            isTaf,
            Array.Empty<string>(),
            Array.Empty<string>(),
            new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal),
            new Dictionary<string, int>(StringComparer.Ordinal),
            diags);

    private static List<(int Line, List<string> Fields)> ScanRecords(
        string text,
        int lineOffset,
        string fileLabel,
        List<DataDiagnostic> diags)
    {
        var records = new List<(int Line, List<string> Fields)>();
        int i = 0;
        int n = text.Length;
        int lineNo = 1;
        var current = new StringBuilder();

        while (i < n)
        {
            int recordLine = lineNo + lineOffset;
            var fields = new List<string>();
            current.Clear();
            bool inQuotes = false;
            bool endedByNewline = false;

            while (i < n)
            {
                char c = text[i];
                if (c == '\r' && i + 1 < n && text[i + 1] == '\n')
                {
                    i++;
                    continue;
                }

                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < n && text[i + 1] == '"')
                        {
                            current.Append('"');
                            i += 2;
                            continue;
                        }
                        inQuotes = false;
                        i++;
                        continue;
                    }
                    if (c == '\n') lineNo++;
                    current.Append(c);
                    i++;
                    continue;
                }

                if (c == '"')
                {
                    inQuotes = true;
                    i++;
                    continue;
                }
                if (c == ',')
                {
                    fields.Add(current.ToString());
                    current.Clear();
                    i++;
                    continue;
                }
                if (c == '\n')
                {
                    i++;
                    lineNo++;
                    fields.Add(current.ToString());
                    records.Add((recordLine, fields));
                    endedByNewline = true;
                    break;
                }

                current.Append(c);
                i++;
            }

            if (!endedByNewline)
            {
                if (inQuotes)
                {
                    diags.Add(new DataDiagnostic(
                        DiagnosticSeverity.Warning,
                        "unterminated-quote",
                        fileLabel,
                        recordLine,
                        null,
                        "Unterminated quoted field."));
                }
                fields.Add(current.ToString());
                records.Add((recordLine, fields));
            }
        }

        return records;
    }
}
