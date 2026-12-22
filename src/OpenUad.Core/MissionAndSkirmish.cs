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
    /// <summary>Total construction cost of the player's mission fleet.</summary>
    public double PlayerConstructionCost { get; init; }
    /// <summary>dont_shoot side override: player, enemy or both.</summary>
    public string? DontShoot { get; init; }
    /// <summary>dont_shoot_guns side override: player, enemy or both.</summary>
    public string? DontShootGuns { get; init; }
    /// <summary>dont_shoot_torpedoes side override: player, enemy or both.</summary>
    public string? DontShootTorpedoes { get; init; }
    /// <summary>True for the mission's <c>random_pos</c> custom param: rotate the enemy deployment to a seeded bearing.</summary>
    public bool RandomEnemyPosition { get; init; }
    /// <summary>True for the mission's <c>move_aside</c> custom param: enemy steams perpendicular to the player bearing.</summary>
    public bool EnemyMovesAside { get; init; }
    /// <summary>Bearing in degrees used when <see cref="RandomEnemyPosition"/> rotates the enemy fleet.</summary>
    public float RandomEnemyBearingDegrees { get; init; }
    /// <summary>Per-enemy-ship deployment overrides parsed from <c>range(...)</c> and <c>damage(...)</c>.</summary>
    public IReadOnlyList<MissionShipPlacement> EnemyPlacements { get; init; } = Array.Empty<MissionShipPlacement>();
    /// <summary>Mission player flag/country token from <c>flag_player(...)</c>, when supplied.</summary>
    public string? PlayerFlag { get; init; }
    /// <summary>Mission enemy flag/country token from <c>flag_enemy(...)</c>, when supplied.</summary>
    public string? EnemyFlag { get; init; }
    /// <summary>Weather accuracy tokens named by <c>acc(...)</c>.</summary>
    public IReadOnlyList<string> AccuracyWeather { get; init; } = Array.Empty<string>();
    /// <summary>Summed weather accuracy percent from the resolved <c>acc(...)</c> weather rows.</summary>
    public float AccuracyWeatherPercent { get; init; }
    /// <summary>Summed weather detection percent from the resolved <c>acc(...)</c> weather rows.</summary>
    public float AccuracyWeatherDetectionPercent { get; init; }
}

/// <summary>Initial range and/or structural damage override for one enemy ship in a scripted mission.</summary>
public sealed record MissionShipPlacement(int EnemyIndex, float? RangeMeters = null, float? DamagePercent = null);

/// <summary>One allowed hull the player can add to a mission fleet before it starts.</summary>
public sealed record MissionShipOption(string HullToken, string HullPartName, string DisplayName, string ShipClass,
    float Cost, float Tonnage, int Year, bool Available, string Reason, float SizeRatio);

/// <summary>One ship chosen in the mission pre-battle shipbuilding panel.</summary>
public sealed record MissionShipChoice(string HullToken);

/// <summary>Builds scripted mission and skirmish fleets from the shipped game data.</summary>
public static class MissionBuilder
{
    private static readonly Regex CallRegex = new(@"([A-Za-z_][A-Za-z0-9_]*)\s*\(([^)]*)\)", RegexOptions.Compiled);

    public static MissionSetup? Build(LoadedGameData? data, ShipCatalog? catalog, MissionSpec mission, int choiceIndex = 0,
        string? playerNation = null, string? enemyNation = null, ulong seed = 1,
        CampaignDifficulty difficulty = CampaignDifficulty.Normal) =>
        BuildCore(data, catalog, mission, choiceIndex, playerNation, enemyNation, seed, null, out _, out _, difficulty);

    /// <summary>Builds a mission with a pre-battle player shipbuilding selection, enforcing hull, count and money limits.</summary>
    public static MissionSetup? BuildWithPlayerChoices(LoadedGameData? data, ShipCatalog? catalog, MissionSpec mission,
        IReadOnlyList<MissionShipChoice> playerChoices, out double playerCost, out string? problem, int choiceIndex = 0,
        string? playerNation = null, string? enemyNation = null, ulong seed = 1,
        CampaignDifficulty difficulty = CampaignDifficulty.Normal) =>
        BuildCore(data, catalog, mission, choiceIndex, playerNation, enemyNation, seed, playerChoices, out playerCost, out problem, difficulty);

    private static MissionSetup? BuildCore(LoadedGameData? data, ShipCatalog? catalog, MissionSpec mission, int choiceIndex,
        string? playerNation, string? enemyNation, ulong seed, IReadOnlyList<MissionShipChoice>? playerChoices,
        out double playerCost, out string? problem, CampaignDifficulty difficulty)
    {
        playerCost = 0;
        problem = null;
        if (data is null || catalog is null) { problem = "Game data is not loaded."; return null; }
        int playerYear = mission.PlayerYear > 0 ? mission.PlayerYear : 1900;
        int enemyYear = mission.EnemyYear > 0 ? mission.EnemyYear : playerYear;
        playerNation ??= "britain";
        enemyNation ??= "germany";
        double moneyBonus = 0;
        bool enemyHolds = false, playerHolds = false, noRetreat = false, runsAway = false;
        bool randomPosition = false, movesAside = false;
        string? weather = null, daytime = null, dontShoot = null, dontShootGuns = null, dontShootTorpedoes = null;
        string? playerFlag = null, enemyFlag = null;
        var accuracyWeather = new List<string>();
        var rangeRules = new List<(float Range, List<string> Tokens)>();
        var damageRules = new List<(float Percent, List<string> Tokens)>();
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
                case "random_pos": randomPosition = true; break;
                case "move_aside": movesAside = true; break;
                case "weather" when arg.Length > 0: weather = arg; break;
                case "daytime" when arg.Length > 0: daytime = arg; break;
                case "dont_shoot" when arg.Length > 0: dontShoot = arg.ToLowerInvariant(); break;
                case "dont_shoot_guns" when arg.Length > 0: dontShootGuns = arg.ToLowerInvariant(); break;
                case "dont_shoot_torpedoes" when arg.Length > 0: dontShootTorpedoes = arg.ToLowerInvariant(); break;
                case "flag_player" when arg.Length > 0: playerFlag = arg.ToLowerInvariant(); break;
                case "flag_enemy" when arg.Length > 0: enemyFlag = arg.ToLowerInvariant(); break;
                case "acc" when arg.Length > 0:
                    foreach (string token in arg.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (!accuracyWeather.Contains(token, StringComparer.OrdinalIgnoreCase)) accuracyWeather.Add(token);
                    break;
                case "range":
                {
                    string[] parts = arg.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float r) && r > 0f)
                        rangeRules.Add((r, parts.Skip(1).ToList()));
                    break;
                }
                case "damage":
                {
                    string[] parts = arg.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float d) && d > 0f)
                        damageRules.Add((Math.Clamp(d, 0f, 100f), parts.Skip(1).ToList()));
                    break;
                }
            }
        }
        // Bare flags (no parentheses) are separate tokens rather than call(...) matches.
        string customText = mission.CustomParams ?? "";
        bool HasBareFlag(string flag) =>
            Regex.IsMatch(customText, $@"(?<![A-Za-z0-9_]){flag}(?![A-Za-z0-9_])");
        if (HasBareFlag("dont_move")) enemyHolds = true;
        if (HasBareFlag("dont_move_player")) playerHolds = true;
        if (HasBareFlag("no_retreat")) noRetreat = true;
        if (HasBareFlag("run_away")) runsAway = true;
        if (HasBareFlag("random_pos")) randomPosition = true;
        if (HasBareFlag("move_aside")) movesAside = true;
        double effectiveMoneyLimit = EffectiveMoneyLimit(mission, difficulty);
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
        var choiceTechIds = ResolveChoiceTechnologies(data, selectedChoice, playerYear);
        var playerTech = DesignTech.ForYearWithTechnologies(data, playerYear, choiceTechIds);
        List<FleetShip> player;
        if (playerChoices is not null)
        {
            if (!TryBuildPlayerSelection(data, catalog, mission, playerChoices, playerNation, playerYear, playerTech, seed,
                effectiveMoneyLimit, out player, out playerCost, out problem)) return null;
        }
        else
        {
            var auto = AutoFillPlayerChoices(data, catalog, mission, playerNation, playerTech, playerYear, seed, effectiveMoneyLimit);
            if (auto.Count > 0 && TryBuildPlayerSelection(data, catalog, mission, auto, playerNation, playerYear, playerTech, seed,
                effectiveMoneyLimit, out player, out playerCost, out _))
            {
            }
            else
            {
                player = BuildSide(data, catalog, mission.PlayerHullEntries, playerNation, playerYear, 0, "Player", mission.ShipLimit, random,
                    addDefault: true, techOverride: playerTech);
                playerCost = player.Sum(s => (double)(s.DesignCost ?? s.Spec.Price));
            }
        }
        var enemy = BuildSide(data, catalog, mission.EnemyHullEntries, enemyNation, enemyYear, 1, "Enemy", 0, random, addDefault: false);
        if (enemy.Count == 0) { problem = "The mission has no stageable enemy ships."; return null; }
        // Difficulty enemy limits from missions.csv (Easy/Normal easy* columns; optional hard*/legendary* columns).
        var limits = DifficultyLimits(mission, difficulty);
        float caliberLimit = limits.Caliber > 0f ? limits.Caliber : 0f;
        float armorLimitInches = limits.ArmorMm > 0f ? limits.ArmorMm / 25.4f : 0f;
        float speedLimit = limits.Speed > 0f ? limits.Speed : 0f;
        if (caliberLimit > 0f)
            enemy = enemy.Select(s => s with
            {
                Spec = s.Spec with
                {
                    Guns = s.Spec.Guns.Select(g => g.Gun.CaliberInch > caliberLimit
                        ? g with { Gun = g.Gun with { CaliberInch = caliberLimit } } : g).ToArray(),
                },
            }).ToList();
        if (armorLimitInches > 0f)
            enemy = enemy.Select(s => s with
            {
                Spec = s.Spec with { Armor = ScaleArmor(s.Spec, MathF.Min(s.Spec.Armor.BeltInches, armorLimitInches)) },
            }).ToList();
        if (speedLimit > 0f)
            enemy = enemy.Select(s => s with { Spec = s.Spec with { MaxSpeedKnots = MathF.Min(s.Spec.MaxSpeedKnots, speedLimit) } }).ToList();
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
        // Per-ship range(...) and damage(...) overrides match enemy hull tokens against the built ships.
        var placementMap = new Dictionary<int, MissionShipPlacement>();
        void AddPlacement(string token, float? rangeMeters, float? damagePercent)
        {
            string trimmed = token.Trim();
            if (trimmed.Length == 0) return;
            var resolved = ResolveHull(catalog, trimmed, enemyNation);
            for (int i = 0; i < enemy.Count; i++)
            {
                string hullName = enemy[i].HullPartName ?? "";
                bool matches = (resolved is not null && string.Equals(hullName, resolved.Name, StringComparison.OrdinalIgnoreCase)) ||
                    string.Equals(hullName, trimmed, StringComparison.OrdinalIgnoreCase);
                if (!matches) continue;
                placementMap.TryGetValue(i, out var existing);
                placementMap[i] = new MissionShipPlacement(i,
                    rangeMeters ?? existing?.RangeMeters, damagePercent ?? existing?.DamagePercent);
            }
        }
        foreach (var (rangeMeters, tokens) in rangeRules)
            foreach (string token in tokens) AddPlacement(token, rangeMeters, null);
        foreach (var (percent, tokens) in damageRules)
            foreach (string token in tokens) AddPlacement(token, null, percent);
        float randomBearing = 0f;
        if (randomPosition)
            randomBearing = new BattleRandom(AiPersonality.Mix($"missionpos/{mission.Id}/{seed}", unchecked((int)seed))).Range(0f, 360f);
        float accuracyWeatherPercent = 0f, accuracyWeatherDetection = 0f;
        if (accuracyWeather.Count > 0)
        {
            var weatherOptions = BattleConditionOptions.FromGameData(data).In(BattleConditionOptions.Weather);
            foreach (string token in accuracyWeather)
            {
                var option = weatherOptions.FirstOrDefault(o =>
                    string.Equals(o.SubName, token, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(o.Id, token, StringComparison.OrdinalIgnoreCase));
                if (option is null) continue;
                accuracyWeatherPercent += option.AccuracyPercent;
                accuracyWeatherDetection += option.DetectionPercent;
            }
        }
        var objectives = MissionObjectives(mission.VictoryCondition);
        float distance = mission.Distance > 0f ? mission.Distance : 4000f;
        return new MissionSetup(mission, player, enemy, distance, playerNation, enemyNation,
            objectives is null ? null : new BattleObjectiveSet(0, 0, objectives, Array.Empty<BattleObjective>()),
            moneyBonus, enemyHolds, playerHolds, noRetreat, runsAway, weather, daytime)
        {
            PlayerTech = playerTech, ChoiceTechnologies = choiceTechIds, PlayerConstructionCost = playerCost,
            DontShoot = dontShoot, DontShootGuns = dontShootGuns, DontShootTorpedoes = dontShootTorpedoes,
            RandomEnemyPosition = randomPosition, EnemyMovesAside = movesAside, RandomEnemyBearingDegrees = randomBearing,
            EnemyPlacements = placementMap.Values.OrderBy(p => p.EnemyIndex).ToArray(),
            PlayerFlag = playerFlag, EnemyFlag = enemyFlag, AccuracyWeather = accuracyWeather.ToArray(),
            AccuracyWeatherPercent = accuracyWeatherPercent, AccuracyWeatherDetectionPercent = accuracyWeatherDetection,
        };
    }

    /// <summary>True when the mission's Easy/Normal difficulty limits apply.</summary>
    public static bool UsesEasyLimits(CampaignDifficulty difficulty) =>
        difficulty is CampaignDifficulty.Easy or CampaignDifficulty.Normal;

    /// <summary>Enemy caliber, armor, speed and shipbuilding-money modifiers for the chosen difficulty.</summary>
    public static (float Caliber, float ArmorMm, float Speed, float Money) DifficultyLimits(
        MissionSpec mission, CampaignDifficulty difficulty)
    {
        if (UsesEasyLimits(difficulty))
            return (mission.EasyCaliberInches, mission.EasyArmorMm, mission.EasySpeedKnots, mission.EasyMoney);
        if (difficulty == CampaignDifficulty.Hard)
            return (mission.HardCaliberInches, mission.HardArmorMm, mission.HardSpeedKnots, mission.HardMoney);
        float caliber = mission.LegendaryCaliberInches > 0f ? mission.LegendaryCaliberInches : mission.HardCaliberInches;
        float armor = mission.LegendaryArmorMm > 0f ? mission.LegendaryArmorMm : mission.HardArmorMm;
        float speed = mission.LegendarySpeedKnots > 0f ? mission.LegendarySpeedKnots : mission.HardSpeedKnots;
        float money = mission.LegendaryMoney > 0f ? mission.LegendaryMoney : mission.HardMoney;
        return (caliber, armor, speed, money);
    }

    /// <summary>The shipbuilding money limit after the chosen difficulty's money bonus; 0 keeps "no limit".</summary>
    public static float EffectiveMoneyLimit(MissionSpec mission, CampaignDifficulty difficulty = CampaignDifficulty.Normal)
    {
        if (!(mission.MoneyLimit > 0f)) return 0f;
        float bonus = DifficultyLimits(mission, difficulty).Money;
        return mission.MoneyLimit + (bonus > 0f ? bonus : 0f);
    }

    /// <summary>
    /// Builds tactical conditions for a mission, combining the required daytime/weather rows with any summed
    /// <c>acc(...)</c> accuracy weather rows.
    /// </summary>
    public static BattleConditions? Conditions(MissionSetup setup, LoadedGameData? data)
    {
        BattleConditions? conditions = null;
        if (data is not null)
        {
            var options = BattleConditionOptions.FromGameData(data);
            var daytime = setup.RequiredDaytime is { Length: > 0 } day ? options.Find(BattleConditionOptions.Daytime, day) : null;
            var weather = setup.RequiredWeather is { Length: > 0 } w ? options.Find(BattleConditionOptions.Weather, w) : null;
            if (daytime is not null || weather is not null)
                conditions = BattleConditionOptions.Conditions(daytime, weather, null, null);
        }
        if (setup.AccuracyWeatherPercent != 0f || setup.AccuracyWeatherDetectionPercent != 0f)
        {
            var baseConditions = conditions ?? new BattleConditions();
            conditions = baseConditions with
            {
                WeatherPercent = baseConditions.WeatherPercent + setup.AccuracyWeatherPercent,
                DetectionPercent = baseConditions.DetectionPercent + setup.AccuracyWeatherDetectionPercent,
            };
        }
        return conditions;
    }

    /// <summary>
    /// Applies the mission's deployment custom params to an already started engagement: optional random enemy bearing,
    /// per-enemy-ship range(...) placement, move_aside perpendicular course and damage(...) structural damage.
    /// </summary>
    public static void ApplyDeployment(FleetEngagement engagement, MissionSetup setup)
    {
        var sim = engagement.Simulation;
        var playerShips = sim.Ships.Where(s => s.Spec.Side == 0).ToArray();
        var enemyShips = sim.Ships.Where(s => s.Spec.Side == 1).ToArray();
        if (playerShips.Length == 0 || enemyShips.Length == 0) return;
        float px = playerShips.Average(s => s.X), pz = playerShips.Average(s => s.Z);
        if (setup.RandomEnemyPosition && float.IsFinite(setup.RandomEnemyBearingDegrees))
        {
            float degrees = setup.RandomEnemyBearingDegrees;
            float rad = degrees * MathF.PI / 180f;
            float cos = MathF.Cos(rad), sin = MathF.Sin(rad);
            foreach (var ship in enemyShips)
            {
                float dx = ship.X - px, dz = ship.Z - pz;
                ship.X = px + dx * cos + dz * sin;
                ship.Z = pz + dz * cos - dx * sin;
                ship.Heading = Angles.Wrap360(ship.Heading + degrees);
                ship.OrderedHeading = Angles.Wrap360(ship.OrderedHeading + degrees);
            }
        }
        foreach (var placement in setup.EnemyPlacements)
        {
            if (placement.EnemyIndex < 0 || placement.EnemyIndex >= enemyShips.Length) continue;
            var ship = enemyShips[placement.EnemyIndex];
            if (placement.RangeMeters is float range and > 0f)
            {
                float dx = ship.X - px, dz = ship.Z - pz;
                float bearing = dx * dx + dz * dz > 1e-4f ? Angles.Bearing(dx, dz) : 0f;
                var (fx, fz) = Angles.Forward(bearing);
                ship.X = px + fx * range;
                ship.Z = pz + fz * range;
            }
        }
        if (setup.EnemyMovesAside)
        {
            foreach (var ship in enemyShips)
            {
                float bearingToPlayer = Angles.Bearing(px - ship.X, pz - ship.Z);
                float sideway = Angles.Wrap360(bearingToPlayer + 90f);
                ship.Heading = sideway;
                ship.OrderedHeading = sideway;
                float speed = MathF.Min(ship.Spec.MaxSpeedKnots, MathF.Max(12f, ship.SpeedKnots));
                ship.SpeedKnots = speed;
                ship.OrderedSpeedKnots = speed;
                ship.ManualHelm = true;
            }
        }
        foreach (var placement in setup.EnemyPlacements)
        {
            if (placement.EnemyIndex < 0 || placement.EnemyIndex >= enemyShips.Length) continue;
            if (placement.DamagePercent is float percent and > 0f)
                sim.ApplyPreBattleStructureDamage(enemyShips[placement.EnemyIndex], percent / 100f);
        }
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
                ships.Add(design.Ship with { Name = name, Spec = spec, HullPartName = hull.Name });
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

    /// <summary>Whether a hull is available for a nation and mission/skirmish year (country and generation rules).</summary>
    public static bool IsHullAvailable(LoadedGameData? data, ShipCatalog catalog, PartSpec hull, string nation, int year)
    {
        if (hull.Countries.Count > 0 && !hull.Countries.Contains(nation)) return false;
        int generationYear = hull.Params.Generation switch
        {
            <= 1 => 1880,
            2 => 1900,
            3 => 1905,
            4 => 1915,
            5 => 1925,
            _ => 1935,
        };
        return year <= 0 || generationYear <= year;
    }

    /// <summary>Lists the mission's allowed hulls with availability, cost and tonnage for the pre-battle shipbuilding panel.</summary>
    public static IReadOnlyList<MissionShipOption> PlayerShipOptions(LoadedGameData? data, ShipCatalog? catalog,
        MissionSpec mission, string nation = "britain", int? yearOverride = null, int choiceIndex = 0, ulong seed = 1)
    {
        if (data is null || catalog is null) return Array.Empty<MissionShipOption>();
        int year = yearOverride ?? (mission.PlayerYear > 0 ? mission.PlayerYear : 1900);
        string selectedChoice = choiceIndex >= 0 && choiceIndex < mission.Choices.Count ? mission.Choices[choiceIndex] : "";
        var tech = DesignTech.ForYearWithTechnologies(data, year, ResolveChoiceTechnologies(data, selectedChoice, year));
        var options = new List<MissionShipOption>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in mission.PlayerHullEntries)
        {
            var hull = ResolveHull(catalog, entry.Hull, nation);
            if (hull is null) continue;
            string key = hull.Name;
            if (!seen.Add(key)) continue;
            bool available = IsHullAvailable(data, catalog, hull, nation, year);
            string reason = available ? "" : "Not available for this nation/year";
            float cost = 0f, tonnage = MathF.Max(100f, (hull.TonnageMin + hull.TonnageMax) * 0.5f);
            if (available)
            {
                var rnd = new BattleRandom(AiPersonality.Mix($"missionoption/{mission.Id}/{hull.Name}/{seed}", unchecked((int)seed)));
                if (AiShipDesigner.DesignShipOnHull(data, catalog, hull, nation, year, $"Option {hull.DisplayName}", rnd, tech) is { } design)
                {
                    cost = design.Ship.DesignCost ?? 0f;
                    tonnage = design.Ship.Spec.Tonnage;
                }
            }
            options.Add(new MissionShipOption(entry.Hull, hull.Name, hull.DisplayName.Length > 0 ? hull.DisplayName : hull.Name,
                hull.Params.ShipType, cost, tonnage, year, available, reason, entry.SizeRatio > 0f ? entry.SizeRatio : 1f));
        }
        return options;
    }

    /// <summary>Validates a mission fleet selection against allowed hulls, ship limit and shipbuilding money limit.</summary>
    public static bool ValidatePlayerSelection(LoadedGameData? data, ShipCatalog? catalog, MissionSpec mission,
        IReadOnlyList<MissionShipChoice> choices, out double totalCost, out string? problem,
        string nation = "britain", int? yearOverride = null, int choiceIndex = 0, ulong seed = 1,
        CampaignDifficulty difficulty = CampaignDifficulty.Normal)
    {
        totalCost = 0;
        problem = null;
        if (data is null || catalog is null) { problem = "Game data is not loaded."; return false; }
        int year = yearOverride ?? (mission.PlayerYear > 0 ? mission.PlayerYear : 1900);
        string selectedChoice = choiceIndex >= 0 && choiceIndex < mission.Choices.Count ? mission.Choices[choiceIndex] : "";
        var tech = DesignTech.ForYearWithTechnologies(data, year, ResolveChoiceTechnologies(data, selectedChoice, year));
        return TryValidateSelection(data, catalog, mission, choices, nation, year, tech, seed,
            EffectiveMoneyLimit(mission, difficulty), out _, out totalCost, out problem);
    }

    private static bool TryValidateSelection(LoadedGameData data, ShipCatalog catalog, MissionSpec mission,
        IReadOnlyList<MissionShipChoice> choices, string nation, int year, DesignTech tech, ulong seed, double moneyLimit,
        out List<(MissionHullEntry Entry, PartSpec Hull, MissionShipOption Option)> resolved, out double totalCost, out string? problem)
    {
        resolved = new List<(MissionHullEntry, PartSpec, MissionShipOption)>();
        totalCost = 0;
        problem = null;
        if (choices.Count == 0) { problem = "Choose at least one ship."; return false; }
        if (mission.ShipLimit > 0 && choices.Count > mission.ShipLimit)
        {
            problem = $"This mission allows at most {mission.ShipLimit} ship{(mission.ShipLimit == 1 ? "" : "s")}.";
            return false;
        }
        foreach (var choice in choices)
        {
            var hull = ResolveHull(catalog, choice.HullToken, nation);
            if (hull is null) { problem = $"Unknown hull '{choice.HullToken}'."; return false; }
            if (!IsHullAvailable(data, catalog, hull, nation, year))
            {
                problem = $"{hull.DisplayName} is not available in {year}.";
                return false;
            }
            MissionHullEntry? entry = null;
            if (mission.PlayerHullEntries.Count > 0)
            {
                foreach (var candidate in mission.PlayerHullEntries)
                {
                    var allowed = ResolveHull(catalog, candidate.Hull, nation);
                    if (allowed is null) continue;
                    if (string.Equals(allowed.Name, hull.Name, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(candidate.Hull, choice.HullToken, StringComparison.OrdinalIgnoreCase))
                    {
                        entry = candidate;
                        break;
                    }
                }
                if (entry is null) { problem = $"{hull.DisplayName} is not allowed in this mission."; return false; }
            }
            var chosenEntry = entry ?? new MissionHullEntry(choice.HullToken, 1, 1f);
            var rnd = new BattleRandom(AiPersonality.Mix($"missionoption/{mission.Id}/{hull.Name}/{seed}", unchecked((int)seed)));
            if (AiShipDesigner.DesignShipOnHull(data, catalog, hull, nation, year, $"Option {hull.DisplayName}", rnd, tech) is not { } design)
            {
                problem = $"Cannot build {hull.DisplayName}.";
                return false;
            }
            double cost = design.Ship.DesignCost ?? design.Cost;
            var option = new MissionShipOption(chosenEntry.Hull, hull.Name, hull.DisplayName.Length > 0 ? hull.DisplayName : hull.Name,
                hull.Params.ShipType, (float)cost, design.Ship.Spec.Tonnage, year, true, "", chosenEntry.SizeRatio > 0f ? chosenEntry.SizeRatio : 1f);
            resolved.Add((chosenEntry, hull, option));
            totalCost += cost;
        }
        if (moneyLimit > 0 && totalCost > moneyLimit + 0.01)
        {
            problem = $"The fleet costs ${totalCost:N0}, over the ${moneyLimit:N0} shipbuilding limit.";
            return false;
        }
        return true;
    }

    private static bool TryBuildPlayerSelection(LoadedGameData data, ShipCatalog catalog, MissionSpec mission,
        IReadOnlyList<MissionShipChoice> choices, string nation, int year, DesignTech tech, ulong seed, double moneyLimit,
        out List<FleetShip> ships, out double totalCost, out string? problem)
    {
        ships = new List<FleetShip>();
        if (!TryValidateSelection(data, catalog, mission, choices, nation, year, tech, seed, moneyLimit, out var resolved, out totalCost, out problem))
            return false;
        var counts = resolved.GroupBy(r => r.Hull.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (entry, hull, option) in resolved)
        {
            int occurrence = seen.GetValueOrDefault(hull.Name) + 1;
            seen[hull.Name] = occurrence;
            string name = $"Player {hull.DisplayName}" + (counts[hull.Name] > 1 ? $" {occurrence}" : "");
            var rnd = new BattleRandom(AiPersonality.Mix($"missionoption/{mission.Id}/{hull.Name}/{seed}", unchecked((int)seed)));
            if (AiShipDesigner.DesignShipOnHull(data, catalog, hull, nation, year, name, rnd, tech) is not { } design) continue;
            var spec = design.Ship.Spec with { Side = 0, Name = name };
            if (entry.SizeRatio > 0f && MathF.Abs(entry.SizeRatio - 1f) > 1e-4f)
            {
                float ratio = entry.SizeRatio;
                spec = spec with
                {
                    Tonnage = spec.Tonnage * ratio, Length = spec.Length * MathF.Sqrt(ratio), Beam = spec.Beam * MathF.Sqrt(ratio),
                };
            }
            ships.Add(design.Ship with { Name = name, Spec = spec, DesignCost = option.Cost });
        }
        return ships.Count > 0;
    }

    /// <summary>The player's nation from the mission's custom params (<c>country_player</c>), or britain.</summary>
    public static string PlayerNationFor(MissionSpec mission) => MissionCountry(mission, "country_player", "britain");

    /// <summary>The enemy nation from the mission's custom params (<c>country_enemy</c>), or germany.</summary>
    public static string EnemyNationFor(MissionSpec mission) => MissionCountry(mission, "country_enemy", "germany");

    private static string MissionCountry(MissionSpec mission, string call, string fallback) =>
        MissionParam(mission, call) ?? fallback;

    private static string? MissionParam(MissionSpec mission, string call)
    {
        foreach (Match match in CallRegex.Matches(mission.CustomParams ?? ""))
            if (match.Groups[1].Value.Equals(call, StringComparison.OrdinalIgnoreCase) && match.Groups[2].Value.Trim().Length > 0)
                return match.Groups[2].Value.Trim().ToLowerInvariant();
        return null;
    }

    /// <summary>The mission player flag token from <c>flag_player(...)</c>, or null when absent.</summary>
    public static string? PlayerFlagFor(MissionSpec mission) => MissionParam(mission, "flag_player");

    /// <summary>The mission enemy flag token from <c>flag_enemy(...)</c>, or null when absent.</summary>
    public static string? EnemyFlagFor(MissionSpec mission) => MissionParam(mission, "flag_enemy");

    /// <summary>Builds the mission's default (auto) player ship selection, enforcing hull availability, count and money limits.</summary>
    public static IReadOnlyList<MissionShipChoice> AutoPlayerChoices(LoadedGameData? data, ShipCatalog? catalog, MissionSpec mission,
        string? nation = null, int? yearOverride = null, int choiceIndex = 0, ulong seed = 1,
        CampaignDifficulty difficulty = CampaignDifficulty.Normal)
    {
        if (data is null || catalog is null) return Array.Empty<MissionShipChoice>();
        int year = yearOverride ?? (mission.PlayerYear > 0 ? mission.PlayerYear : 1900);
        nation ??= PlayerNationFor(mission);
        string selectedChoice = choiceIndex >= 0 && choiceIndex < mission.Choices.Count ? mission.Choices[choiceIndex] : "";
        var tech = DesignTech.ForYearWithTechnologies(data, year, ResolveChoiceTechnologies(data, selectedChoice, year));
        return AutoFillPlayerChoices(data, catalog, mission, nation, tech, year, seed,
            EffectiveMoneyLimit(mission, difficulty)).ToArray();
    }

    private static List<MissionShipChoice> AutoFillPlayerChoices(LoadedGameData? data, ShipCatalog? catalog, MissionSpec mission,
        string nation, DesignTech tech, int year, ulong seed, double moneyLimit)
    {
        var choices = new List<MissionShipChoice>();
        if (data is null || catalog is null) return choices;
        var options = PlayerShipOptions(data, catalog, mission, nation, year, 0, seed).Where(o => o.Available).ToList();
        if (options.Count == 0) return choices;
        double budget = 0;
        foreach (var entry in mission.PlayerHullEntries)
        {
            var option = options.FirstOrDefault(o => string.Equals(o.HullToken, entry.Hull, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(o.HullPartName, entry.Hull, StringComparison.OrdinalIgnoreCase));
            if (option is null) continue;
            int count = Math.Max(1, entry.Amount);
            for (int i = 0; i < count; i++)
            {
                if (mission.ShipLimit > 0 && choices.Count >= mission.ShipLimit) break;
                if (moneyLimit > 0 && budget + option.Cost > moneyLimit + 0.01) break;
                choices.Add(new MissionShipChoice(option.HullToken));
                budget += option.Cost;
            }
            if (mission.ShipLimit > 0 && choices.Count >= mission.ShipLimit) break;
        }
        if (choices.Count == 0)
        {
            var cheapest = options.OrderBy(o => o.Cost).First();
            if (moneyLimit <= 0 || cheapest.Cost <= moneyLimit + 0.01)
                choices.Add(new MissionShipChoice(cheapest.HullToken));
        }
        return choices;
    }

    /// <summary>
    /// Resolves a mission choice branch's <c>tech(type;count)</c> entries to technology row ids. Matching rows
    /// from the technologies table are filtered to technologies newer than the mission year (when a year is
    /// supplied and row years are available), ordered by year then table order, and limited to the given count.
    /// Legacy gun aliases (gun_sec/gun_main) remain a fallback for synthetic data.
    /// </summary>
    public static IReadOnlyList<string> ResolveChoiceTechnologies(LoadedGameData data, string? choice, int year = -1)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(choice) || data.GetTable("technologies") is not { } table) return Array.Empty<string>();
        foreach (Match match in CallRegex.Matches(choice))
        {
            if (!match.Groups[1].Value.Equals("tech", StringComparison.OrdinalIgnoreCase)) continue;
            string[] args = match.Groups[2].Value.Split(';', StringSplitOptions.TrimEntries);
            if (args.Length < 2) continue;
            string rawType = args[0].ToLowerInvariant();
            if (!float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float countF) ||
                !float.IsFinite(countF)) continue;
            int count = Math.Clamp((int)MathF.Floor(countF), 0, 10_000);
            if (count <= 0) continue;
            // Real mission tech rows use the type names directly (gun_small through gun_xlarge, projectile_explosive);
            // keep the legacy gun_sec/gun_main aliases as a fallback for synthetic/older data.
            List<string> RowsOfType(string type) => table.Order.Where(id => id != "default" && table.Rows.TryGetValue(id, out var r) &&
                r.GetValueOrDefault("type", "").Trim().Equals(type, StringComparison.OrdinalIgnoreCase)).ToList();
            string type = rawType;
            var rows = RowsOfType(type);
            if (rows.Count == 0)
            {
                type = rawType switch
                {
                    "gun_small" or "gun_medium" => "gun_sec",
                    "gun_large" or "gun_verylarge" or "gun_xlarge" => "gun_main",
                    _ => rawType,
                };
                rows = RowsOfType(type);
            }
            if (rows.Count == 0) continue;
            var candidates = rows.Select((id, index) =>
            {
                var row = table.Rows[id];
                int rowYear = int.TryParse(row.GetValueOrDefault("year", "").Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int parsedYear) ? parsedYear : 0;
                return (Id: id, Year: rowYear, Index: index);
            });
            if (year > 0)
                candidates = candidates.Where(c => c.Year <= 0 || c.Year > year);
            foreach (var candidate in candidates
                .OrderBy(c => c.Year <= 0 ? int.MaxValue : c.Year)
                .ThenBy(c => c.Index)
                .Take(count))
                result.Add(candidate.Id);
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
        SkirmishSetup setup, out string? error, IReadOnlyList<ShipBlueprint>? sharedDesigns = null)
    {
        error = null;
        if (data is null || catalog is null) { error = "Game data is not loaded."; return null; }
        var random = new BattleRandom(setup.Seed == 0 ? 1UL : setup.Seed);
        var player = BuildSide(data, catalog, setup.PlayerNation, setup.PlayerYear, setup.PlayerShips, 0, "Player", random,
            setup.UseSharedDesigns ? sharedDesigns : null);
        var enemy = BuildSide(data, catalog, setup.EnemyNation, setup.EnemyYear, setup.EnemyShips, 1, "Enemy", random,
            setup.UseSharedDesigns ? sharedDesigns : null);
        if (player.Count == 0 || enemy.Count == 0) { error = "Choose at least one ship for each side."; return null; }
        return (player, enemy);
    }

    private static List<FleetShip> BuildSide(LoadedGameData data, ShipCatalog catalog, string nation, int year,
        Dictionary<string, int> classes, int side, string prefix, BattleRandom random, IReadOnlyList<ShipBlueprint>? sharedDesigns = null)
    {
        var ships = new List<FleetShip>();
        foreach (var (cls, rawCount) in classes.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            int count = Math.Clamp(rawCount, 0, 16);
            var matching = sharedDesigns?.Where(d => catalog.Parts.TryGetValue(d.HullPartName, out var h) &&
                h.Params.ShipType.Equals(cls, StringComparison.OrdinalIgnoreCase) &&
                MissionBuilder.IsHullAvailable(data, catalog, h, nation, year)).ToArray() ?? Array.Empty<ShipBlueprint>();
            for (int i = 0; i < count; i++)
            {
                string name = $"{prefix} {cls.ToUpperInvariant()}" + (count > 1 ? $" {i + 1}" : "");
                if (matching.Length > 0)
                {
                    var blueprint = matching[i % matching.Length];
                    string sharedName = $"{prefix} {blueprint.Name}" + (count > 1 ? $" {i + 1}" : "");
                    if (BlueprintFleetBuilder.Build(data, catalog, blueprint, nation, year, side, sharedName, random) is { } shared)
                    {
                        ships.Add(shared);
                        continue;
                    }
                }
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
