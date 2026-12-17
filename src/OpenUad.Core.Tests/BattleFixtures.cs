using OpenUad.Data;

namespace OpenUad.Core.Tests;

/// <summary>Finds locally recorded fixtures. An explicit root requires a complete battle fixture set.</summary>
internal static class BattleFixtures
{
    internal sealed class Unavailable(string message) : Exception(message);

    private const string RootVariable = "OPENUAD_BATTLE_FIXTURES";

    public static string FindCapture(string name)
    {
        foreach (string root in Roots())
        {
            string capture = Path.Combine(root, "battle-probe", "captures", name);
            if (Directory.Exists(capture)) return capture;
        }
        throw Missing($"Battle capture '{name}' is missing.");
    }

    public static LoadedGameData LoadVanillaTables()
    {
        string? incomplete = null;
        foreach (string root in Roots())
        {
            foreach (string profile in new[] { "iso-base", "iso-taf" })
            {
                string folder = Path.Combine(root, profile, "unused", "Default_Files", "UAD_Files");
                if (!Directory.Exists(folder)) continue;
                var missing = new[] { "guns.csv", "penetration.csv", "technologies.csv", "params.csv" }
                    .Where(file => !File.Exists(Path.Combine(folder, file))).ToArray();
                if (missing.Length == 0) return ModOverlayLoader.Load(folder, Array.Empty<ModLayerSpec>());
                incomplete ??= $"Incomplete battle tables in '{folder}': {string.Join(", ", missing)}";
            }
        }
        if (incomplete is not null) throw new InvalidDataException(incomplete);
        throw Missing("Local battle tables are missing.");
    }

    private static IEnumerable<string> Roots()
    {
        string? configuredRoot = Environment.GetEnvironmentVariable(RootVariable);
        if (!string.IsNullOrWhiteSpace(configuredRoot))
        {
            yield return Path.GetFullPath(configuredRoot);
            yield break;
        }

        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            yield return Path.Combine(dir.FullName, "testdata");
    }

    private static Exception Missing(string reason) =>
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RootVariable))
            ? new Unavailable(reason)
            : new InvalidDataException($"{reason} Check {RootVariable}.");
}
