using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Data;

namespace OpenUad.Core.ShipDesign;

/// <summary>
/// Headless AI ship designer (pure <c>OpenUad.Core</c>, no prefab mounts required).
/// Produces battle-ready <see cref="FleetShip"/>s for any surface combatant class using the shipped
/// <see cref="ShipCatalog"/>, <see cref="DesignTech"/>, <see cref="TorpedoTech"/> and <see cref="ShipDesignEvaluator"/>.
/// </summary>
public static class AiShipDesigner
{
    public static readonly string[] SurfaceClasses = { "bb", "bc", "ca", "cl", "dd", "tb" };

    /// <summary>
    /// Selects an eligible hull for <paramref name="shipClass"/> and <paramref name="nationId"/>, preferring
    /// hulls allowed for that nation and from the earliest/closest generation appropriate to <paramref name="year"/>.
    /// </summary>
    public static PartSpec? PickHull(ShipCatalog catalog, string nationId, string shipClass, int year, BattleRandom random)
    {
        var ofClass = catalog.Parts.Values
            .Where(p => p.Type == "hull" &&
                p.Params.ShipType.Equals(shipClass, StringComparison.OrdinalIgnoreCase) &&
                p.TonnageMax > 0f &&
                !p.Params.Tags.Contains("tr"))
            .ToList();
        if (ofClass.Count == 0) return null;

        var own = ofClass.Where(h => h.Countries.Count == 0 || h.Countries.Contains(nationId)).ToList();
        var pool = own.Count > 0 ? own : ofClass;

        // Rough generation target by decade so 1890-1905 builds early hulls and later decades advance.
        int targetGen = Math.Clamp(1 + (year - 1890) / 8, 1, 9);
        var atOrBelow = pool.Where(h => h.Params.Generation <= targetGen).ToList();
        if (atOrBelow.Count > 0)
        {
            int bestGen = atOrBelow.Max(h => h.Params.Generation);
            pool = atOrBelow.Where(h => h.Params.Generation == bestGen).ToList();
        }
        else
        {
            int earliest = pool.Min(h => h.Params.Generation);
            pool = pool.Where(h => h.Params.Generation == earliest).ToList();
        }

        return pool.OrderBy(h => h.Name, StringComparer.Ordinal).ElementAt(random.Index(pool.Count));
    }

    /// <summary>Returns whether the catalog has at least one usable hull for <paramref name="shipClass"/>.</summary>
    public static bool HasHullFor(ShipCatalog catalog, string nationId, string shipClass) =>
        catalog.Parts.Values.Any(p => p.Type == "hull" &&
            p.Params.ShipType.Equals(shipClass, StringComparison.OrdinalIgnoreCase) &&
            p.TonnageMax > 0f &&
            (p.Countries.Count == 0 || p.Countries.Contains(nationId) || true));

    /// <summary>
    /// Designs a battle-ready surface warship for <paramref name="nationId"/> and returns the ship together with its
    /// evaluated construction cost. Returns <c>null</c> if the catalog has no hull or ship type for <paramref name="shipClass"/>.
    /// </summary>
    public static (FleetShip Ship, float Cost)? DesignShip(
        LoadedGameData data,
        ShipCatalog catalog,
        string nationId,
        string shipClass,
        int year,
        string shipName,
        BattleRandom random)
    {
        var hull = PickHull(catalog, nationId, shipClass, year, random);
        if (hull is null) return null;
        return DesignShipOnHull(data, catalog, hull, nationId, year, shipName, random);
    }

    /// <summary>Designs a battle-ready surface warship on a specified hull, for scripted missions and skirmishes.</summary>
    public static (FleetShip Ship, float Cost)? DesignShipOnHull(
        LoadedGameData data,
        ShipCatalog catalog,
        PartSpec hull,
        string nationId,
        int year,
        string shipName,
        BattleRandom random,
        DesignTech? techOverride = null)
    {
        string shipClass = hull.Params.ShipType;
        if (!catalog.ShipTypes.TryGetValue(shipClass, out var shipType)) return null;

        float minTons = hull.TonnageMin > 0f ? hull.TonnageMin : hull.TonnageMax * 0.5f;
        float maxTons = MathF.Max(minTons, hull.TonnageMax);
        float tonnage = minTons + (maxTons - minTons) * (0.35f + 0.5f * random.NextFloat());
        tonnage = MathF.Round(tonnage / 50f) * 50f;
        tonnage = Math.Clamp(tonnage, minTons, maxTons);

        float speedMin = shipType.SpeedMin > 0f ? shipType.SpeedMin : 14f;
        float speedMax = shipType.SpeedMax > speedMin ? shipType.SpeedMax : speedMin + 8f;
        if (hull.SpeedLimiter > 0f)
        {
            speedMax = MathF.Min(speedMax, hull.SpeedLimiter);
            if (speedMin > speedMax) speedMin = speedMax;
        }
        float speed = MathF.Round(speedMin + (speedMax - speedMin) * ClassSpeedShare(shipClass, random));
        speed = Math.Clamp(speed, speedMin, speedMax);

        var armor = ClassArmorScheme(shipClass, shipType.ArmorMax, year);
        var tech = techOverride ?? DesignTech.ForYear(data, year);

        // Estimate hull dimensions from displacement (length scales ~tonnage^(1/3)).
        float length = Math.Clamp(MathF.Pow(tonnage, 1f / 3f) * LengthFactor(shipClass), 40f, 300f);
        float beam = length * BeamRatio(shipClass);
        float citadelHalf = length * 0.3f;

        var guns = BuildBattery(catalog, shipType, hull, shipClass, length, beam, armor);
        var torpedoTech = TorpedoTech.ForYear(data, year);
        var torpedoes = BuildTorpedoes(shipClass, length, torpedoTech);

        var blueprint = new ShipBlueprint(
            shipName,
            hull.Name,
            tonnage,
            speed,
            armor,
            Array.Empty<string>(),
            Array.Empty<PlacedPart>())
        {
            Tech = tech,
            CitadelLength = citadelHalf * 2f,
            OperatingRange = 2,
            Survivability = 2,
            Quarters = 1,
            InCampaign = true,
        };

        var eval = ShipDesignEvaluator.Evaluate(blueprint, catalog, data.Params);
        float cost = float.IsFinite(eval.TotalCost) && eval.TotalCost > 0f
            ? eval.TotalCost
            : MathF.Max(100_000f, tonnage * FallbackCostPerTon(shipClass));
        int crew = eval.TotalCrew > 0 ? eval.TotalCrew : Math.Max(20, (int)MathF.Round(tonnage * 0.05f));

        var spec = new BattleShipSpec(shipName, 0, shipType, tonnage, length, beam, speed, armor, -citadelHalf, citadelHalf, guns)
        {
            Torpedoes = torpedoes,
            Survivability = 0.5f,
            TotalCrew = crew,
            HitSize = hull.Stats.GetValueOrDefault("hit_size", 0f),
        };

        int? rangeKm = shipType.MaxRangeKm is > 0f and var maxRange ? (int)MathF.Round(maxRange) : null;
        var ship = new FleetShip(shipName, shipClass, spec)
        {
            HullPartName = hull.Name,
            RangeKm = rangeKm,
            DesignCost = cost,
            Fuel = 100f,
            Condition = 1f,
        };
        return (ship, cost);
    }

    private static float ClassSpeedShare(string shipClass, BattleRandom random)
    {
        float baseShare = shipClass switch
        {
            "dd" or "tb" => 0.72f,
            "bc" or "cl" => 0.62f,
            "ca" => 0.50f,
            _ => 0.38f,
        };
        return Math.Clamp(baseShare + (random.NextFloat() - 0.5f) * 0.16f, 0.2f, 0.9f);
    }

    private static float LengthFactor(string shipClass) => shipClass switch
    {
        "dd" or "tb" => 7.6f,
        "cl" => 7.1f,
        "bc" => 6.9f,
        "ca" => 6.4f,
        _ => 5.8f,
    };

    private static float BeamRatio(string shipClass) => shipClass switch
    {
        "dd" or "tb" => 0.105f,
        "cl" => 0.11f,
        "bc" => 0.13f,
        "ca" => 0.135f,
        _ => 0.165f,
    };

    private static float FallbackCostPerTon(string shipClass) => shipClass switch
    {
        "dd" or "tb" => 1200f,
        "cl" => 1000f,
        _ => 900f,
    };

    private static ArmorScheme ClassArmorScheme(string shipClass, float armorMax, int year)
    {
        float cap = armorMax > 0f ? armorMax : 16f;
        float era = Math.Clamp(0.65f + (year - 1890) * 0.01f, 0.6f, 1.15f);
        float Belt(float inches) => Math.Clamp(MathF.Round(inches * era * 2f) / 2f, 0.5f, cap);

        return shipClass switch
        {
            "bb" => new ArmorScheme(
                BeltInches: Belt(10f), BeltExtendedInches: Belt(4.5f),
                DeckInches: Belt(2.5f), DeckExtendedInches: Belt(1.5f),
                ConningTowerInches: Belt(10f), SuperstructureInches: Belt(2f),
                TurretInches: Belt(10f), TurretTopInches: Belt(3f),
                BarbetteInches: Belt(9f), SecondaryTurretInches: Belt(4f)),
            "bc" => new ArmorScheme(
                BeltInches: Belt(7f), BeltExtendedInches: Belt(3f),
                DeckInches: Belt(2f), DeckExtendedInches: Belt(1f),
                ConningTowerInches: Belt(8f), SuperstructureInches: Belt(1.5f),
                TurretInches: Belt(7.5f), TurretTopInches: Belt(2.5f),
                BarbetteInches: Belt(7f), SecondaryTurretInches: Belt(3f)),
            "ca" => new ArmorScheme(
                BeltInches: Belt(5f), BeltExtendedInches: Belt(2f),
                DeckInches: Belt(1.5f), DeckExtendedInches: Belt(1f),
                ConningTowerInches: Belt(5f), SuperstructureInches: Belt(1f),
                TurretInches: Belt(5f), TurretTopInches: Belt(1.5f),
                BarbetteInches: Belt(4.5f), SecondaryTurretInches: Belt(2f)),
            "cl" => new ArmorScheme(
                BeltInches: Belt(2.5f), BeltExtendedInches: Belt(1f),
                DeckInches: Belt(1.5f), DeckExtendedInches: Belt(0.75f),
                ConningTowerInches: Belt(3f), SuperstructureInches: Belt(0.5f),
                TurretInches: Belt(2.5f), TurretTopInches: Belt(1f),
                BarbetteInches: Belt(2f), SecondaryTurretInches: Belt(1f)),
            _ => new ArmorScheme(
                BeltInches: Belt(1f), BeltExtendedInches: Belt(0.5f),
                DeckInches: Belt(0.5f), DeckExtendedInches: Belt(0.5f),
                ConningTowerInches: Belt(1f), SuperstructureInches: 0f,
                TurretInches: Belt(0.75f), TurretTopInches: 0.5f,
                BarbetteInches: 0.5f),
        };
    }

    private static List<BattleGunSpec> BuildBattery(
        ShipCatalog catalog, ShipTypeSpec shipType, PartSpec hull, string shipClass,
        float length, float beam, ArmorScheme armor)
    {
        var guns = new List<BattleGunSpec>();
        float maxAllowed = hull.MaxAllowedCaliber > 0f ? hull.MaxAllowedCaliber : shipType.MainTo;
        float mainMin = shipType.MainFrom > 0f ? shipType.MainFrom : 2f;
        float mainMax = MathF.Min(shipType.MainTo > 0f ? shipType.MainTo : 12f, maxAllowed);
        int mainInches = FindClosestGunCaliber(catalog, MathF.Round((mainMin + mainMax) * 0.5f), mainMin, mainMax);
        if (mainInches > 0 && catalog.Guns.TryGetValue(mainInches.ToString(CultureInfo.InvariantCulture), out var mainSpec))
        {
            var resolved = catalog.ResolveGun(mainSpec, mainInches);
            int barrels = shipClass is "bb" or "bc" or "ca" ? 2 : 1;
            float[] positions = shipClass is "bb" or "bc" or "ca" or "cl"
                ? new[] { length * 0.28f, -length * 0.28f }
                : new[] { length * 0.25f };
            for (int i = 0; i < positions.Length; i++)
            {
                float yaw = positions[i] >= 0f ? 0f : 180f;
                guns.Add(new BattleGunSpec($"ai_main_{mainInches}in_{i + 1}", resolved, 1, barrels, true,
                    0f, positions[i], yaw, 140f)
                {
                    SideArmorInches = armor.TurretInches,
                    TopArmorInches = armor.TurretTopInches,
                    BarbetteArmorInches = armor.BarbetteInches,
                });
            }
        }

        if (shipClass is "bb" or "bc" or "ca")
        {
            int secTarget = shipClass == "ca" ? 4 : 6;
            int secInches = FindClosestGunCaliber(catalog, secTarget, 2f, MathF.Max(2f, mainInches - 2f));
            if (secInches > 0 && secInches != mainInches &&
                catalog.Guns.TryGetValue(secInches.ToString(CultureInfo.InvariantCulture), out var secSpec))
            {
                var resolved = catalog.ResolveGun(secSpec, secInches);
                float sideX = beam * 0.42f;
                foreach (float z in new[] { length * 0.1f, -length * 0.1f })
                {
                    guns.Add(new BattleGunSpec($"ai_sec_{secInches}in_p", resolved, 1, 1, false, -sideX, z, -90f, 75f)
                    {
                        IsCasemate = true,
                        SideArmorInches = armor.SecondaryTurretInches,
                    });
                    guns.Add(new BattleGunSpec($"ai_sec_{secInches}in_s", resolved, 1, 1, false, sideX, z, 90f, 75f)
                    {
                        IsCasemate = true,
                        SideArmorInches = armor.SecondaryTurretInches,
                    });
                }
            }
        }

        return guns;
    }

    private static int FindClosestGunCaliber(ShipCatalog catalog, float target, float min, float max)
    {
        int best = 0;
        float bestDiff = float.MaxValue;
        foreach (string key in catalog.Guns.Keys)
        {
            if (!int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int inches)) continue;
            if (inches < min - 0.5f || inches > max + 0.5f) continue;
            float diff = MathF.Abs(inches - target);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = inches;
            }
        }
        return best;
    }

    private static List<TorpedoTubeSpec> BuildTorpedoes(string shipClass, float length, TorpedoTech? tech)
    {
        if (tech is null || shipClass is not ("dd" or "tb" or "cl" or "ca"))
            return new List<TorpedoTubeSpec>();

        int barrels = shipClass is "dd" or "tb" ? 2 : 1;
        return new List<TorpedoTubeSpec>
        {
            new($"ai_tt_1", 0f, -length * 0.05f, 0f, 60f, barrels, tech.SpeedKnots, tech.RangeMeters)
            {
                DamageMod = tech.DamageMod,
                DudMod = tech.DudMod,
                AccuracyMod = tech.AccuracyMod,
                BothSides = true,
            }
        };
    }
}
