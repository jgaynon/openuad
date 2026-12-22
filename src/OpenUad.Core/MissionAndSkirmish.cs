using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>A scripted mission ready to fight: both fleets, objectives and the mission's custom rules.</summary>
public sealed record MissionSetup(
    MissionSpec Spec,
    IReadOnlyList<FleetShip> PlayerFleet,
    IReadOnlyList<FleetShip> EnemyFleet,
    float DistanceMeters,
    string PlayerNation,
    string EnemyNation,
    BattleObjectiveSet? Objectives,
    double MoneyBonus,
    bool EnemyHoldsPosition,
    bool PlayerHoldsPosition,
    bool NoRetreat,
    bool EnemyRunsAway,
    string? RequiredWeather,
    string? RequiredDaytime)
{
    /// <summary>The mission choice's technology effects applied to the player's fleet designs.</summary>
    public DesignTech? PlayerTech { get; init; }
    /// <summary>Resolved technology ids for the selected mission choice branch.</summary>
    public IReadOnlyList<string> ChoiceTechnologies { get; init; } = Array.Empty<string>();
}

/// <summary>Builds scripted mission and skirmish fleets from the shipped game data.</summary>
public static class MissionBuilder
{
    private static readonly Regex CallRegex = new(@"([A-Za-z_][A-Za-z0-9_]*)\s*\(([^)]*)\)", RegexOptions.Compiled);

    public static MissionSetup? Build(LoadedGameData? data, ShipCatalog? catalog, MissionSpec mission, int choiceIndex = 0,
        string? playerNation = null, string? enemyNation = null, ulong seed = 1)
    {
        if (data is null || catalog is null) return null;
        int playerYear = mission.PlayerYear > 0 ? mission.PlayerYear : 1900;
        int enemyYear = mission.EnemyYear > 0 ? mission.EnemyYear : playerYear;
        playerNation ??= "britain";
        enemyNation ??= "germany";
        double moneyBonus = 0;
        bool enemyHolds = false, playerHolds = false, noRetreat = false, runsAway = false;
        string? weather = null, daytime = null;
        foreach (Match match in CallRegex.Matches(mission.CustomParams ?? ""))
        {
            string name = match.Groups[1].Value.ToLowerInvariant();
            string arg = match.Groups[2].Value.Trim();
            switch (name)
            {
                case "country_player" when arg.Length > 0: playerNation = arg.ToLowerInvariant(); break;
                case "country_enemy" when arg.Length > 0: enemyNation = arg.ToLowerInvariant(); break;
                case "dont_move": enemyHolds = true; break;
                case "dont_move_player": playerHolds = true; break;
                case "no_retreat": noRetreat = true; break;
                case "run_away": runsAway = true; break;
                case "weather" when arg.Length > 0: weather = arg; break;
                case "daytime" when arg.Length > 0: daytime = arg; break;
            }
        }
        // Choice branches: the later choices (usually money/trades) still show in the mission card; a money(...) branch applies.
        if (mission.Choices.Count > 0 && choiceIndex >= 0 && choiceIndex < mission.Choices.Count)
        {
            foreach (Match match in CallRegex.Matches(mission.Choices[choiceIndex]))
                if (match.Groups[1].Value.Equals("money", StringComparison.OrdinalIgnoreCase) &&
                    double.TryParse(match.Groups[2].Value.TrimStart('+', ' '), NumberStyles.Float, CultureInfo.InvariantCulture, out double money))
                    moneyBonus += money;
        }
        var random = new BattleRandom(seed == 0 ? 1 : seed);
        string selectedChoice = choiceIndex >= 0 && choiceIndex < mission.Choices.Count ? mission.Choices[choiceIndex] : "";
        var choiceTechIds = ResolveChoiceTechnologies(data, selectedChoice);
        var playerTech = DesignTech.ForYearWithTechnologies(data, playerYear, choiceTechIds);
        var player = BuildSide(data, catalog, mission.PlayerHullEntries, playerNation, playerYear, 0, "Player", mission.ShipLimit, random,
            addDefault: true, techOverride: playerTech);
        var enemy = BuildSide(data, catalog, mission.EnemyHullEntries, enemyNation, enemyYear, 1, "Enemy", 0, random, addDefault: false);
        if (enemy.Count == 0) return null;
        // Apply the custom enemy armor and speed overrides.
        float? armorMm = null, speed = null;
        foreach (Match match in CallRegex.Matches(mission.CustomParams ?? ""))
        {
            string name = match.Groups[1].Value.ToLowerInvariant();
            if (!float.TryParse(match.Groups[2].Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) continue;
            if (name == "armor") armorMm = value;
            else if (name == "speed") speed = value;
        }
        if (armorMm is float mm and > 0f)
        {
            float inches = mm / 25.4f;
            enemy = enemy.Select(s => s with
            {
                Spec = s.Spec with { Armor = ScaleArmor(s.Spec, inches) },
            }).ToList();
        }
        if (speed is float knots and > 0f)
            enemy = enemy.Select(s => s with { Spec = s.Spec with { MaxSpeedKnots = knots } }).ToList();
        var objectives = MissionObjectives(mission.VictoryCondition);
        float distance = mission.Distance > 0f ? mission.Distance : 4000f;
        return new MissionSetup(mission, player, enemy, distance, playerNation, enemyNation,
            objectives is null ? null : new BattleObjectiveSet(0, 0, objectives, Array.Empty<BattleObjective>()),
            moneyBonus, enemyHolds, playerHolds, noRetreat, runsAway, weather, daytime)
        {
            PlayerTech = playerTech, ChoiceTechnologies = choiceTechIds,
        };
    }

    /// <summary>Maps a mission's victory text (sink/kill/protect/survive) to battle objectives.</summary>
    public static IReadOnlyList<BattleObjective>? MissionObjectives(string? win)
    {
        if (string.IsNullOrWhiteSpace(win)) return null;
        string text = win.Replace("\r", "").Replace("\n", " ").Trim();
        if (text.Equals("survive", StringComparison.OrdinalIgnoreCase))
            return new[] { new BattleObjective(BattleObjectiveKind.Protect, 100f) };
        // BattleObjectives.Parse accepts the same kill/protect/sink/close syntax the mission table uses.
        var parsed = BattleObjectives.Parse(text);
        return parsed.Count > 0 ? parsed : null;
    }

    private static List<FleetShip> BuildSide(LoadedGameData data, ShipCatalog catalog, IReadOnlyList<MissionHullEntry> entries,
        string nation, int year, int side, string prefix, int shipLimit, BattleRandom random, bool addDefault,
        DesignTech? techOverride = null)
    {
        var ships = new List<FleetShip>();
        foreach (var entry in entries)
        {
            var hull = ResolveHull(catalog, entry.Hull, nation);
            if (hull is null) continue;
            int count = Math.Max(1, entry.Amount);
            if (shipLimit > 0) count = Math.Min(count, Math.Max(0, shipLimit - ships.Count));
            for (int i = 0; i < count; i++)
            {
                string name = $"{prefix} {hull.DisplayName}" + (count > 1 ? $" {i + 1}" : "");
                if (AiShipDesigner.DesignShipOnHull(data, catalog, hull, nation, year, name, random, techOverride) is not { } design) continue;
                var spec = design.Ship.Spec with { Side = side, Name = name };
                if (entry.SizeRatio > 0f && MathF.Abs(entry.SizeRatio - 1f) > 1e-4f)
                {
                    float ratio = entry.SizeRatio;
                    spec = spec with
                    {
                        Tonnage = spec.Tonnage * ratio,
                        Length = spec.Length * MathF.Sqrt(ratio),
                        Beam = spec.Beam * MathF.Sqrt(ratio),
                    };
                }
                ships.Add(design.Ship with { Name = name, Spec = spec });
            }
            if (shipLimit > 0 && ships.Count >= shipLimit) break;
        }
        if (ships.Count == 0 && addDefault)
        {
            foreach (string cls in new[] { "bb", "ca", "dd" })
            {
                if (AiShipDesigner.DesignShip(data, catalog, nation, cls, year, $"{prefix} {cls.ToUpperInvariant()}", random) is not { } design) continue;
                ships.Add(design.Ship with { Name = $"{prefix} {cls.ToUpperInvariant()}", Spec = design.Ship.Spec with { Side = side } });
                break;
            }
        }
        return ships;
    }

    /// <summary>
    /// Resolves a mission choice branch's <c>tech(type;level)</c> entries to technology row ids. The mission table's
    /// gun branch names map onto the catalog's gun_sec/gun_main groups; level limits the numeric row suffix.
    /// </summary>
    public static IReadOnlyList<string> ResolveChoiceTechnologies(LoadedGameData data, string? choice)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(choice) || data.GetTable("technologies") is not { } table) return Array.Empty<string>();
        foreach (Match match in CallRegex.Matches(choice))
        {
            if (!match.Groups[1].Value.Equals("tech", StringComparison.OrdinalIgnoreCase)) continue;
            string[] args = match.Groups[2].Value.Split(';', StringSplitOptions.TrimEntries);
            if (args.Length < 2) continue;
            string rawType = args[0].ToLowerInvariant();
            string type = rawType switch
            {
                "gun_small" or "gun_medium" => "gun_sec",
                "gun_large" or "gun_verylarge" or "gun_xlarge" => "gun_main",
                _ => rawType,
            };
            if (!int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int level) ||
                !float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float levelF))
                continue;
            var rows = table.Order.Where(id => id != "default" && table.Rows.TryGetValue(id, out var r) &&
                r.GetValueOrDefault("type", "").Trim().Equals(type, StringComparison.OrdinalIgnoreCase)).ToList();
            var bySuffix = new List<string>();
            foreach (string id in rows)
            {
                int split = id.LastIndexOf('_');
                if (split > 0 && int.TryParse(id[(split + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n <= levelF)
                    bySuffix.Add(id);
            }
            if (bySuffix.Count > 0) foreach (string id in bySuffix) result.Add(id);
            else foreach (string id in rows.Take(Math.Clamp((int)levelF, 0, rows.Count))) result.Add(id);
        }
        return result.ToArray();
    }

    /// <summary>Resolves a mission hull token against the catalog, tolerating case and matching prefixes.</summary>
    public static PartSpec? ResolveHull(ShipCatalog catalog, string token, string nation)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        string wanted = token.Trim();
        if (catalog.Parts.TryGetValue(wanted, out var exact) && exact.Type == "hull") return exact;
        var match = catalog.Parts.Values.Where(p => p.Type == "hull").FirstOrDefault(p =>
            p.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (match is not null) return match;
        var prefixed = catalog.Parts.Values.Where(p => p.Type == "hull" &&
            p.Name.StartsWith(wanted + "_", StringComparison.OrdinalIgnoreCase) &&
            (p.Countries.Count == 0 || p.Countries.Contains(nation))).OrderBy(p => p.Name, StringComparer.Ordinal).FirstOrDefault();
        if (prefixed is not null) return prefixed;
        return catalog.Parts.Values.Where(p => p.Type == "hull" &&
                (p.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase) || p.Params.ShipType.Equals(wanted, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(p => p.Name, StringComparer.Ordinal).FirstOrDefault();
    }

    private static ArmorScheme ScaleArmor(BattleShipSpec spec, float beltInches)
    {
        var old = spec.Armor;
        float scale = old.BeltInches > 0.01f ? beltInches / old.BeltInches : 1f;
        ArmorScheme Scaled(ArmorScheme a) => a with
        {
            BeltInches = beltInches,
            BeltExtendedInches = a.BeltExtendedInches * scale,
            DeckInches = a.DeckInches * scale,
            DeckExtendedInches = a.DeckExtendedInches * scale,
            ConningTowerInches = a.ConningTowerInches * scale,
            SuperstructureInches = a.SuperstructureInches * scale,
            TurretInches = a.TurretInches * scale,
            TurretTopInches = a.TurretTopInches * scale,
            BarbetteInches = a.BarbetteInches * scale,
            SecondaryTurretInches = a.SecondaryTurretInches * scale,
        };
        return Scaled(old);
    }
}

/// <summary>Builds both skirmish fleets from a <see cref="SkirmishSetup"/>: nation, year, class counts and seed.</summary>
public static class SkirmishBuilder
{
    public static (IReadOnlyList<FleetShip> Player, IReadOnlyList<FleetShip> Enemy)? Build(LoadedGameData? data, ShipCatalog? catalog,
        SkirmishSetup setup, out string? error)
    {
        error = null;
        if (data is null || catalog is null) { error = "Game data is not loaded."; return null; }
        var random = new BattleRandom(setup.Seed == 0 ? 1UL : setup.Seed);
        var player = BuildSide(data, catalog, setup.PlayerNation, setup.PlayerYear, setup.PlayerShips, 0, "Player", random);
        var enemy = BuildSide(data, catalog, setup.EnemyNation, setup.EnemyYear, setup.EnemyShips, 1, "Enemy", random);
        if (player.Count == 0 || enemy.Count == 0) { error = "Choose at least one ship for each side."; return null; }
        return (player, enemy);
    }

    private static List<FleetShip> BuildSide(LoadedGameData data, ShipCatalog catalog, string nation, int year,
        Dictionary<string, int> classes, int side, string prefix, BattleRandom random)
    {
        var ships = new List<FleetShip>();
        foreach (var (cls, rawCount) in classes.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            int count = Math.Clamp(rawCount, 0, 16);
            for (int i = 0; i < count; i++)
            {
                string name = $"{prefix} {cls.ToUpperInvariant()}" + (count > 1 ? $" {i + 1}" : "");
                if (AiShipDesigner.DesignShip(data, catalog, nation, cls, year, name, random) is not { } design) continue;
                ships.Add(design.Ship with { Name = name, Spec = design.Ship.Spec with { Side = side } });
            }
        }
        // An empty side gets one default battleship so the setup is still playable.
        if (ships.Count == 0)
        {
            string name = $"{prefix} BB";
            if (AiShipDesigner.DesignShip(data, catalog, nation, "bb", year, name, random) is { } fallback)
                ships.Add(fallback.Ship with { Name = name, Spec = fallback.Ship.Spec with { Side = side } });
        }
        return ships;
    }
}

/// <summary>Local storage of completed scripted missions (the original keeps mission progress in its settings).</summary>
public static class MissionProgressStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static HashSet<string> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new HashSet<string>(StringComparer.Ordinal);
            var list = JsonSerializer.Deserialize<string[]>(File.ReadAllText(path), Json);
            return list is null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(list, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    public static void Save(string path, IEnumerable<string> completed)
    {
        try
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(path, JsonSerializer.Serialize(completed.OrderBy(x => x, StringComparer.Ordinal).ToArray(), Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static bool RecordWin(string path, string missionId)
    {
        var done = Load(path);
        bool added = done.Add(missionId);
        if (added) Save(path, done);
        return added;
    }
}
