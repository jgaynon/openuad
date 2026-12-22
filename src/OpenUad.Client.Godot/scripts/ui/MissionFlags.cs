using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>Colour and orientation definitions for the 3D mission flag tokens flown by ships in tactical battles.</summary>
public static class MissionFlags
{
    private readonly record struct FlagDesign(Color[] Stripes, bool Vertical);

    /// <summary>One row of the vanilla flags.csv table: default files and per-government overrides.</summary>
    public sealed record FlagTableEntry(
        string CivilFlag,
        string NavalFlag,
        IReadOnlyDictionary<string, string> CivilGovernment,
        IReadOnlyDictionary<string, string> NavalGovernment);

    private static readonly Regex GovFlagRegex = new(@"([A-Za-z]+)\s*\(([^)]+)\)", RegexOptions.Compiled);

    private static readonly Dictionary<string, FlagDesign> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["confederacy"] = new(new[] { new Color(0.72f, 0.12f, 0.15f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["csa"] = new(new[] { new Color(0.72f, 0.12f, 0.15f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["union"] = new(new[] { new Color(0.13f, 0.25f, 0.55f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["usa"] = new(new[] { new Color(0.13f, 0.25f, 0.55f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["united_states"] = new(new[] { new Color(0.13f, 0.25f, 0.55f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["britain"] = new(new[] { new Color(0.10f, 0.18f, 0.44f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["uk"] = new(new[] { new Color(0.10f, 0.18f, 0.44f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["germany"] = new(new[] { new Color(0.08f, 0.08f, 0.08f), new Color(0.94f, 0.93f, 0.88f), new Color(0.65f, 0.10f, 0.10f) }, false),
        ["france"] = new(new[] { new Color(0.10f, 0.22f, 0.60f), new Color(0.95f, 0.95f, 0.92f), new Color(0.75f, 0.12f, 0.14f) }, true),
        ["italy"] = new(new[] { new Color(0.12f, 0.52f, 0.22f), new Color(0.95f, 0.95f, 0.92f), new Color(0.75f, 0.12f, 0.14f) }, true),
        ["russia"] = new(new[] { new Color(0.95f, 0.95f, 0.92f), new Color(0.12f, 0.24f, 0.56f), new Color(0.70f, 0.10f, 0.12f) }, false),
        ["japan"] = new(new[] { new Color(0.95f, 0.95f, 0.92f), new Color(0.78f, 0.12f, 0.16f), new Color(0.95f, 0.95f, 0.92f) }, false),
        ["spain"] = new(new[] { new Color(0.72f, 0.12f, 0.14f), new Color(0.93f, 0.76f, 0.16f), new Color(0.72f, 0.12f, 0.14f) }, false),
        ["austria"] = new(new[] { new Color(0.10f, 0.10f, 0.10f), new Color(0.93f, 0.76f, 0.16f), new Color(0.60f, 0.10f, 0.10f) }, false),
        ["china"] = new(new[] { new Color(0.75f, 0.12f, 0.14f), new Color(0.93f, 0.78f, 0.16f), new Color(0.75f, 0.12f, 0.14f) }, false),
    };

    /// <summary>Candidate game flag directories under an installation root, if present.</summary>
    public static IReadOnlyList<string> DefaultDirectories(string? installRoot)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(installRoot)) return list;
        list.Add(Path.Combine(installRoot, "Flags"));
        list.Add(Path.Combine(installRoot, "Ultimate Admiral Dreadnoughts_Data", "StreamingAssets", "Flags"));
        return list;
    }

    /// <summary>
    /// Finds a vanilla flag image for a token (jack variants preferred, then exact token, then civil),
    /// returning null when no matching file exists so callers keep the code-drawn fallback.
    /// </summary>
    public static string? ResolveTexturePath(string? token, IReadOnlyList<string>? directories,
        string? government = null)
    {
        if (string.IsNullOrWhiteSpace(token) || directories is null) return null;
        string key = NormalizeFlagKey(token);
        if (key.Length == 0) return null;
        var table = LoadFlagTable(directories);
        if (table.TryGetValue(key, out var entry))
        {
            foreach (string filename in TableCandidates(entry, government))
            {
                string? found = FindFlagFile(directories, filename);
                if (found is not null) return found;
            }
        }
        string? best = null;
        int bestRank = int.MaxValue;
        foreach (string directory in directories.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            if (!Directory.Exists(directory)) continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(directory))
                {
                    string extension = Path.GetExtension(file).ToLowerInvariant();
                    if (extension is not (".png" or ".jpg" or ".jpeg")) continue;
                    string stem = NormalizeFlagKey(Path.GetFileNameWithoutExtension(file));
                    int rank = stem == key ? 0
                        : stem == key + "jack" || stem == key + "naval" || stem == key + "navaljack" ? 1
                        : stem == key + "civil" ? 2 : int.MaxValue;
                    if (rank == int.MaxValue) continue;
                    if (rank < bestRank || (rank == bestRank &&
                        string.CompareOrdinal(file.ToLowerInvariant(), best?.ToLowerInvariant()) < 0))
                    {
                        bestRank = rank;
                        best = file;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Ignore unreadable flag folders and keep the fallback token.
            }
        }
        return best;
    }

    /// <summary>Loads a vanilla flag texture when available; null means use the code-drawn stripe token.</summary>
    public static Texture2D? TryLoadTexture(string? token, IReadOnlyList<string>? directories,
        string? government = null)
    {
        string? path = ResolveTexturePath(token, directories, government);
        if (path is null) return null;
        try
        {
            var image = new Image();
            if (image.Load(path) != Error.Ok || image.IsEmpty()) return null;
            return ImageTexture.CreateFromImage(image);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Parses flags.csv rows into a normalized player-name table (ignoring comments/blank rows).</summary>
    public static IReadOnlyDictionary<string, FlagTableEntry> ParseFlagTable(IEnumerable<string> lines)
    {
        var table = new Dictionary<string, FlagTableEntry>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int>? columns = null;
        foreach (string raw in lines)
        {
            string line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
            var cells = ParseCsvLine(line);
            if (cells.Count == 0) continue;
            if (cells[0].StartsWith("@", StringComparison.Ordinal))
            {
                columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < cells.Count; i++)
                    columns[cells[i].TrimStart('@').Trim()] = i;
                continue;
            }
            if (columns is null) continue;
            string key = NormalizeFlagKey(Cell(cells, columns, "name"));
            if (key.Length == 0) continue;
            string civil = Cell(cells, columns, "civilFlag");
            string naval = Cell(cells, columns, "navalFlag");
            var civilGov = ParseGovernmentFlags(Cell(cells, columns, "civilGovFlags"));
            var navalGov = ParseGovernmentFlags(Cell(cells, columns, "navalGovFlags"));
            if (civil.Length == 0 && naval.Length == 0 && civilGov.Count == 0 && navalGov.Count == 0) continue;
            table[key] = new FlagTableEntry(civil, naval, civilGov, navalGov);
        }
        return table;
    }

    /// <summary>Loads flags.csv from the given flag folders, their parents or StreamingAssets siblings.</summary>
    public static IReadOnlyDictionary<string, FlagTableEntry> LoadFlagTable(IReadOnlyList<string>? directories)
    {
        var table = new Dictionary<string, FlagTableEntry>(StringComparer.OrdinalIgnoreCase);
        if (directories is null) return table;
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string directory in directories)
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            try
            {
                string full = Path.GetFullPath(directory);
                string trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                candidates.Add(Path.Combine(trimmed, "flags.csv"));
                candidates.Add(Path.Combine(trimmed, "Flags", "flags.csv"));
                candidates.Add(Path.Combine(trimmed, "StreamingAssets", "flags.csv"));
                string? parent = Path.GetDirectoryName(trimmed);
                if (!string.IsNullOrEmpty(parent)) candidates.Add(Path.Combine(parent, "flags.csv"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Ignore invalid flag directories and keep the code-drawn fallback.
            }
        }
        foreach (string path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                foreach (var pair in ParseFlagTable(File.ReadLines(path)))
                    table[pair.Key] = pair.Value;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Ignore unreadable tables and fall back to name matching.
            }
        }
        return table;
    }

    /// <summary>Maps the game government kind and governing party to a flags.csv government key.</summary>
    public static string GovernmentTag(int government, int mainParty) => government switch
    {
        0 or 1 => "Monarchy",
        2 when mainParty == 4 => "Communists",
        2 when mainParty is 0 or 1 => "Fascists",
        2 => "Democracy",
        _ => "Democracy",
    };

    private static IEnumerable<string> TableCandidates(FlagTableEntry entry, string? government)
    {
        string? gov = CanonicalGovernment(government);
        if (gov is not null)
        {
            string? navalGov = GovernmentFile(entry.NavalGovernment, gov);
            if (navalGov is not null) yield return navalGov;
            string? civilGov = GovernmentFile(entry.CivilGovernment, gov);
            if (civilGov is not null) yield return civilGov;
        }
        if (!string.IsNullOrWhiteSpace(entry.NavalFlag)) yield return entry.NavalFlag;
        if (!string.IsNullOrWhiteSpace(entry.CivilFlag)) yield return entry.CivilFlag;
    }

    private static string? GovernmentFile(IReadOnlyDictionary<string, string> files, string canonical)
    {
        foreach (var pair in files)
            if (string.Equals(CanonicalGovernment(pair.Key), canonical, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(pair.Value)) return pair.Value;
        return null;
    }

    private static string? CanonicalGovernment(string? government)
    {
        string key = NormalizeFlagKey(government ?? "");
        return key switch
        {
            "" => null,
            "monarchy" or "absolutemonarchy" or "constitutionmonarchy" or "constitutionalmonarchy" => "Monarchy",
            "fascist" or "fascists" => "Fascists",
            "communist" or "communists" => "Communists",
            "democracy" or "democratic" or "republic" => "Democracy",
            _ => key,
        };
    }

    private static string? FindFlagFile(IReadOnlyList<string> directories, string filename)
    {
        string safe = Path.GetFileName(filename.Trim());
        if (safe.Length == 0) return null;
        foreach (string directory in directories.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            if (!Directory.Exists(directory)) continue;
            try
            {
                string direct = Path.Combine(directory, safe);
                if (File.Exists(direct) &&
                    Path.GetExtension(direct).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg") return direct;
                foreach (string file in Directory.EnumerateFiles(directory))
                {
                    string extension = Path.GetExtension(file).ToLowerInvariant();
                    if (extension is not (".png" or ".jpg" or ".jpeg")) continue;
                    if (string.Equals(Path.GetFileName(file), safe, StringComparison.OrdinalIgnoreCase)) return file;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Keep looking in the next flag directory.
            }
        }
        return null;
    }

    private static Dictionary<string, string> ParseGovernmentFlags(string cell)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(cell)) return result;
        foreach (Match match in GovFlagRegex.Matches(cell))
        {
            string gov = match.Groups[1].Value.Trim();
            string file = match.Groups[2].Value.Trim();
            if (gov.Length > 0 && file.Length > 0) result[gov] = file;
        }
        return result;
    }

    private static string Cell(List<string> cells, Dictionary<string, int> columns, string name) =>
        columns.TryGetValue(name, out int index) && index >= 0 && index < cells.Count ? cells[index] : "";

    private static List<string> ParseCsvLine(string line)
    {
        var cells = new List<string>();
        var value = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { value.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else value.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { cells.Add(value.ToString().Trim()); value.Clear(); }
            else value.Append(ch);
        }
        cells.Add(value.ToString().Trim());
        return cells;
    }

    private static string NormalizeFlagKey(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Display label for a mission flag token ("custom_flag" becomes "Custom Flag").</summary>
    public static string DisplayName(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return "Default";
        string[] words = token.Trim().Replace('-', '_').Split('_', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
            if (words[i].Length > 0) words[i] = char.ToUpperInvariant(words[i][0]) + words[i][1..].ToLowerInvariant();
        return words.Length == 0 ? "Default" : string.Join(" ", words);
    }

    public static bool VerticalStripes(string? token) =>
        token is not null && Known.TryGetValue(token.Trim(), out var design) && design.Vertical;

    /// <summary>Three stripe colours for a token; unknown tokens get a stable palette derived from the text.</summary>
    public static IReadOnlyList<Color> StripesFor(string? token)
    {
        if (token is not null && Known.TryGetValue(token.Trim(), out var design)) return design.Stripes;
        string key = token?.Trim().ToLowerInvariant() ?? "default";
        uint hash = 2166136261u;
        foreach (char ch in key) { hash ^= ch; hash *= 16777619u; }
        Color[] palette =
        {
            new(0.72f, 0.12f, 0.15f), new(0.94f, 0.93f, 0.88f), new(0.13f, 0.25f, 0.55f),
            new(0.10f, 0.46f, 0.22f), new(0.93f, 0.76f, 0.16f), new(0.10f, 0.10f, 0.10f),
            new(0.48f, 0.20f, 0.55f), new(0.12f, 0.52f, 0.58f),
        };
        int a = (int)(hash % (uint)palette.Length);
        int b = (int)((hash / (uint)palette.Length) % (uint)palette.Length);
        int c = (int)((hash / (uint)(palette.Length * palette.Length)) % (uint)palette.Length);
        if (b == a) b = (b + 3) % palette.Length;
        if (c == a || c == b) c = (c + 5) % palette.Length;
        if (c == a || c == b) c = (c + 1) % palette.Length;
        return new[] { palette[a], palette[b], palette[c] };
    }
}
