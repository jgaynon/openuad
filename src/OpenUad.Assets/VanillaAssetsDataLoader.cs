using System;
using System.Collections.Generic;
using System.IO;
using OpenUad.Data;

namespace OpenUad.Assets;

/// <summary>
/// Loads all 35 vanilla UAD tables directly from a player's local <c>resources.assets</c>
/// (with optional ordered <c>Mods/</c> overlays applied on top via <see cref="ModOverlayLoader"/>).
/// </summary>
public static class VanillaAssetsDataLoader
{
    public static LoadedGameData LoadFromInstall(
        string installRootDirectory,
        IReadOnlyList<ModLayerSpec>? mods = null)
    {
        string resPath = Path.Combine(installRootDirectory, "Ultimate Admiral Dreadnoughts_Data", "resources.assets");
        if (!File.Exists(resPath))
        {
            throw new FileNotFoundException($"Vanilla resources.assets not found at '{resPath}'.", resPath);
        }

        var tables = new Dictionary<string, CsvTable>(StringComparer.Ordinal);
        var diagnostics = new List<DataDiagnostic>();

        using (var reader = UnityAssetsReader.Open(resPath))
        {
            foreach (string tableName in UadCsvParser.KnownVanillaTables)
            {
                byte[]? bytes = reader.TryReadTextAssetBytes(tableName);
                if (bytes is null) continue;
                var parsed = UadCsvParser.ParseVanilla(tableName, bytes, tableName + ".csv");
                tables[tableName] = parsed;
                diagnostics.AddRange(parsed.Diagnostics);
            }
            foreach (string tableName in UadCsvParser.CampaignMapTables)
            {
                byte[]? bytes = reader.TryReadTextAssetBytes(tableName);
                if (bytes is null) continue;
                var parsed = UadCsvParser.ParseTaf(tableName, bytes, tableName + ".csv");
                tables[tableName] = parsed;
                diagnostics.AddRange(parsed.Diagnostics);
            }
        }

        var applied = new List<string>();
        if (mods is not null && mods.Count > 0)
        {
            var modData = ModOverlayLoader.Load(null, mods);
            applied.AddRange(modData.AppliedModOrder);
            diagnostics.AddRange(modData.Diagnostics);
            foreach (var (name, modTable) in modData.Tables)
            {
                tables[name] = modTable;
            }
        }

        var paramStore = tables.TryGetValue("params", out var pt)
            ? ParamStore.FromTable(pt)
            : new ParamStore(new Dictionary<string, string>(StringComparer.Ordinal));

        return new LoadedGameData(tables, paramStore, applied, diagnostics);
    }
}
