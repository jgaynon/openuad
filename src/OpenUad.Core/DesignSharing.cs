using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Core;

/// <summary>
/// A local user design pool (shared designs): the constructor's Save/Share buttons can add designs to a JSON file,
/// and a new campaign with the shared-designs option imports them into the player's design list.
/// </summary>
public static class DesignPoolStore
{
    private const string PoolFormat = "OpenUAD.DesignPool";
    private const int PoolVersion = 2;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };
    private static readonly JsonSerializerOptions CanonicalJson = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    private sealed record PoolFile(string Format, int Version, PoolEntry[] Designs);
    private sealed record PoolEntry(ShipBlueprint Design, string ContentHash);

    /// <summary>Result of validating a local design file, including legacy/checksum migration counts.</summary>
    public sealed record DesignPoolLoadResult(IReadOnlyList<ShipBlueprint> Designs, int Migrated, int Rejected, bool WasLegacy);

    /// <summary>Stable SHA-256 checksum of a design's content (independent of file formatting).</summary>
    public static string ContentHash(ShipBlueprint design) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(design, CanonicalJson))).ToLowerInvariant();

    public static DesignPoolLoadResult LoadChecked(string path)
    {
        try
        {
            if (!File.Exists(path)) return new(Array.Empty<ShipBlueprint>(), 0, 0, false);
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                var legacy = root.Deserialize<ShipBlueprint[]>(Json) ?? Array.Empty<ShipBlueprint>();
                var valid = legacy.Where(IsValid).ToArray();
                return new(valid, valid.Length, Math.Max(0, legacy.Length - valid.Length), true);
            }
            if (root.ValueKind != JsonValueKind.Object) return new(Array.Empty<ShipBlueprint>(), 0, 0, false);
            var file = root.Deserialize<PoolFile>(Json);
            if (file?.Designs is null) return new(Array.Empty<ShipBlueprint>(), 0, 0, false);
            var accepted = new List<ShipBlueprint>();
            int migrated = 0, rejected = 0;
            foreach (var entry in file.Designs)
            {
                if (entry?.Design is not { } design || !IsValid(design))
                {
                    rejected++;
                    continue;
                }
                string expected = ContentHash(design);
                if (string.IsNullOrWhiteSpace(entry.ContentHash))
                {
                    migrated++;
                    accepted.Add(design);
                }
                else if (!string.Equals(entry.ContentHash.Trim(), expected, StringComparison.OrdinalIgnoreCase))
                {
                    rejected++;
                }
                else accepted.Add(design);
            }
            return new(accepted, migrated, rejected, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or InvalidOperationException)
        {
            return new(Array.Empty<ShipBlueprint>(), 0, 0, false);
        }
    }

    public static IReadOnlyList<ShipBlueprint> Load(string path) => LoadChecked(path).Designs;

    private static bool IsValid(ShipBlueprint? design) =>
        design is { Name.Length: > 0, HullPartName.Length: > 0 };

    private static void WriteFile(string path, IReadOnlyList<ShipBlueprint> designs)
    {
        var file = new PoolFile(PoolFormat, PoolVersion,
            designs.Select(design => new PoolEntry(design, ContentHash(design))).ToArray());
        File.WriteAllText(path, JsonSerializer.Serialize(file, Json));
    }

    /// <summary>Rewrites a legacy or unhashed design file as the checksummed v2 format, keeping valid designs.</summary>
    public static bool Migrate(string path, out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(path)) return false;
            var result = LoadChecked(path);
            WriteFile(path, result.Designs);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool Share(string path, ShipBlueprint design, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(design.Name) || string.IsNullOrWhiteSpace(design.HullPartName))
        {
            error = "A design needs a name and a hull before it can be shared.";
            return false;
        }
        try
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var designs = Load(path).Where(d => !string.Equals(d.Name, design.Name, StringComparison.Ordinal)).ToList();
            designs.Insert(0, design);
            if (designs.Count > 60) designs.RemoveRange(60, designs.Count - 60);
            WriteFile(path, designs);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Persists a full list of local designs (used for the saved-design library as well as the shared pool).</summary>
    public static bool Save(string path, IEnumerable<ShipBlueprint> designs, out string? error, int maximum = 60)
    {
        error = null;
        try
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var list = designs.Where(IsValid)
                .GroupBy(d => d.Name, StringComparer.Ordinal).Select(g => g.First())
                .Take(Math.Max(1, maximum)).ToArray();
            WriteFile(path, list);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Removes a named design from a local design file.</summary>
    public static bool Remove(string path, string name, out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(path)) return false;
            var designs = Load(path).Where(d => !string.Equals(d.Name, name, StringComparison.Ordinal)).ToArray();
            return Save(path, designs, out error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static ShipBlueprint? Take(string path, string name) =>
        Load(path).FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));
}
