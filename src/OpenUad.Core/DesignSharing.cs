using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Core;

/// <summary>
/// A local user design pool (shared designs): the constructor's Save/Share buttons can add designs to a JSON file,
/// and a new campaign with the shared-designs option imports them into the player's design list.
/// </summary>
public static class DesignPoolStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public static IReadOnlyList<ShipBlueprint> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return Array.Empty<ShipBlueprint>();
            var designs = JsonSerializer.Deserialize<ShipBlueprint[]>(File.ReadAllText(path), Json);
            return designs is null ? Array.Empty<ShipBlueprint>()
                : designs.Where(d => d is { Name: { Length: > 0 }, HullPartName: { Length: > 0 } }).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return Array.Empty<ShipBlueprint>();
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
            File.WriteAllText(path, JsonSerializer.Serialize(designs, Json));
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
            var list = designs.Where(d => d is { Name: { Length: > 0 }, HullPartName: { Length: > 0 } })
                .GroupBy(d => d.Name, StringComparer.Ordinal).Select(g => g.First())
                .Take(Math.Max(1, maximum)).ToArray();
            File.WriteAllText(path, JsonSerializer.Serialize(list, Json));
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
