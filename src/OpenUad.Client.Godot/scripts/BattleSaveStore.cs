using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;
using OpenUad.Core;
using OpenUad.Core.Battle;

namespace OpenUad.Client.Godot;

/// <summary>Reads and writes middle-of-battle saves under user://battle-saves/.</summary>
public static class BattleSaveStore
{
    private const string Folder = "user://battle-saves";
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static string DirectoryPath => ProjectSettings.GlobalizePath(Folder);

    public static string? Save(BattleSaveState state, out string? error)
    {
        error = null;
        try
        {
            string dir = DirectoryPath;
            System.IO.Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string baseName = string.IsNullOrWhiteSpace(state.Title) ? state.Kind : state.Title;
            foreach (char c in Path.GetInvalidFileNameChars()) baseName = baseName.Replace(c, '_');
            string path = Path.Combine(dir, $"{baseName}-{stamp}.json");
            for (int n = 2; File.Exists(path); n++)
                path = Path.Combine(dir, $"{baseName}-{stamp}-{n}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(state, Json));
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or JsonException)
        {
            error = ex.Message;
            return null;
        }
    }

    public static IReadOnlyList<string> List()
    {
        try
        {
            string dir = DirectoryPath;
            if (!System.IO.Directory.Exists(dir)) return Array.Empty<string>();
            return System.IO.Directory.EnumerateFiles(dir)
                .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(OpenUadCampaignSave.Extension, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>A one-line description for the saved-battles list, covering both standalone battle JSON and campaign battle saves.</summary>
    public static string Describe(string path)
    {
        if (Path.GetExtension(path).Equals(OpenUadCampaignSave.Extension, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var info = OpenUadCampaignSave.ReadSummary(path);
                return $"Campaign battle - {info.Nation ?? "campaign"} turn {info.Turn} - {info.FileName}";
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return Path.GetFileName(path);
            }
        }
        var state = Load(path);
        return state is null ? Path.GetFileName(path) :
            $"{state.Title} - {state.Kind} - {TimeSpan.FromSeconds(state.Tick * 0.25f):h\\:mm\\:ss} - {state.Ships.Length} ships";
    }

    public static BattleSaveState? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var state = JsonSerializer.Deserialize<BattleSaveState>(File.ReadAllText(path), Json);
            return state is { Version: >= 1, Ships.Length: > 0 } ? state : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            GD.PushWarning($"Cannot read battle save '{path}': {ex.Message}");
            return null;
        }
    }
}
