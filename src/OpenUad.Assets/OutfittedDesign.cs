using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Assets;

/// <summary>
/// Turns an outfitted hull into a blueprint for the designer and a ship for the battle. Which armour, speed and firing arcs a
/// default ship gets are OpenUAD's own rules; weights, costs and gun data are the game's.
/// </summary>
public static class OutfittedDesign
{
    private const float MainGunArc = 140f, SideGunArc = 75f, CasemateArc = 60f, TorpedoArc = 60f;
    private static readonly int[] GenerationYears = { 1895, 1906, 1916, 1926, 1936 };

    /// <summary>A typical year for the hull's generation, used to pick engines and torpedoes.</summary>
    public static int YearOf(PartSpec hull) => GenerationYears[Grade(hull) - 1];

    private static int Grade(PartSpec hull) => Math.Clamp(hull.Params.Generation, 1, GenerationYears.Length);

    /// <summary>The rest of a plausible scheme for a given belt.</summary>
    public static ArmorScheme ArmorFor(float belt) => new(
        BeltInches: belt,
        BeltExtendedInches: belt * 0.35f,
        DeckInches: belt * 0.25f,
        DeckExtendedInches: belt * 0.1f,
        ConningTowerInches: belt,
        SuperstructureInches: belt * 0.05f,
        TurretInches: belt,
        TurretTopInches: belt * 0.35f,
        BarbetteInches: belt * 0.9f,
        SecondaryTurretInches: belt * 0.2f);

    public static ShipBlueprint ToBlueprint(OutfittedShip ship, float tonnage, float speedKnots, ArmorScheme armor, DesignTech tech)
    {
        var (min, max) = Citadel(ship);
        float length = max - min, hull = ship.HullModel.Size.Z;
        return new ShipBlueprint(ship.Hull.DisplayName, ship.Hull.Name, tonnage, speedKnots, armor, Array.Empty<string>(),
            ship.Fittings.Select(f => new PlacedPart(f.MountKey, f.Part.Name)
            {
                Grade = Grade(ship.Hull),
                IsMainGun = f.Role == FittingRole.MainGun,
                WeightModifier = f.GunModel?.WeightModifier ?? 1f,
                CarriesGun = ship.Fittings.Any(g => g.Role == FittingRole.MainGun && g.MountKey.StartsWith(f.MountKey + ">", StringComparison.Ordinal)),
            }).ToArray())
        {
            Tech = tech,
            CitadelLength = length,
            CitadelShare = length / hull,
            BowShare = (ship.HullModel.Max.Z - max) / hull,
            SternShare = (min - ship.HullModel.Min.Z) / hull,
        };
    }

    /// <summary>The stretch from the foremost to the aftmost main gun, tower or funnel.</summary>
    /// <summary>The engine room's centre: midway between the end funnels, inside the citadel. Null with no funnels.</summary>
    internal static float? EngineRoom(OutfittedShip ship, float citadelMin, float citadelMax)
    {
        var funnels = ship.Fittings.Where(f => f.Role == FittingRole.Funnel).Select(f => f.Position.Z).ToList();
        if (funnels.Count == 0) return null;
        float centre = (funnels.Min() + funnels.Max()) * 0.5f;
        return citadelMax > citadelMin ? Math.Clamp(centre, citadelMin, citadelMax) : centre;
    }

    private static (float Min, float Max) Citadel(OutfittedShip ship)
    {
        var z = ship.Fittings.Where(f => f.Role is FittingRole.MainGun or FittingRole.MainTower or FittingRole.SecondaryTower or FittingRole.Funnel)
            .Select(f => f.Position.Z).ToList();
        float length = ship.HullModel.Size.Z, middle = (ship.HullModel.Min.Z + ship.HullModel.Max.Z) * 0.5f;
        return z.Count < 2 || z.Max() - z.Min() < 0.2f * length ? (middle - 0.3f * length, middle + 0.3f * length) : (z.Min(), z.Max());
    }

    /// <summary>A speed between the ship type's usual limits, newer hulls being faster.</summary>
    public static float DefaultSpeed(PartSpec hull, ShipCatalog catalog) =>
        catalog.ShipTypes.TryGetValue(hull.Params.ShipType, out var t) && t.SpeedMax > t.SpeedMin
            ? MathF.Round(t.SpeedMin + (t.SpeedMax - t.SpeedMin) * (0.15f + 0.1f * Grade(hull)))
            : 20f;

    /// <summary>The thickest armour, then the highest speed at or below <paramref name="speedKnots"/>, that keeps the design within its displacement.</summary>
    /// <param name="characteristics">Applies choices the fit keeps fixed, such as range, bulkheads and quarters.</param>
    public static ShipBlueprint Fit(OutfittedShip ship, float tonnage, float speedKnots, DesignTech tech, ShipCatalog catalog, ParamStore parameters,
        Func<ShipBlueprint, ShipBlueprint>? characteristics = null)
    {
        float limit = ship.Hull.Params.ShipType switch { "bb" => 14f, "bc" => 10f, "ca" => 6f, "cl" => 3f, _ => 0f };
        ShipBlueprint Design(float belt, float speed)
        {
            var design = ToBlueprint(ship, tonnage, speed, ArmorFor(belt), tech);
            return characteristics is null ? design : characteristics(design);
        }
        bool Fits(ShipBlueprint b) => ShipDesignEvaluator.Evaluate(b, catalog, parameters).RemainingTonnage >= 0f;

        // Give up speed only while less than half the usual armour fits.
        float lowest = speedKnots * 0.6f;
        for (float speed = speedKnots; speed >= lowest; speed -= 0.5f)
        {
            if (!Fits(Design(limit * 0.5f, speed))) continue;
            float belt = limit;
            while (belt > limit * 0.5f && !Fits(Design(belt, speed))) belt -= 0.25f;
            return Design(MathF.Max(belt, limit * 0.5f), speed);
        }
        for (float belt = limit * 0.5f; belt > 0f; belt -= 0.25f)
        {
            if (Fits(Design(belt, lowest))) return Design(belt, lowest);
        }
        return Design(0f, lowest);
    }

    /// <summary>
    /// The battle ship for an outfitted design. With <paramref name="stats"/>, it also carries how far it is seen and sees
    /// (<see cref="WithDetection"/>), so campaign fleets spot each other like skirmish ships.
    /// </summary>
    public static BattleShipSpec ToBattleSpec(OutfittedShip ship, ShipBlueprint design, ShipCatalog catalog, TorpedoTech torpedo, int side,
        string? name = null, ShipStatTable? stats = null)
    {
        var spec = ToBattleSpecWithoutDetection(ship, design, catalog, torpedo, side, name);
        return stats is null ? spec : WithDetection(spec, ship, design, stats);
    }

    /// <summary>
    /// The parts each crew station mans: towers and funnels for control, main and secondary guns with the barbettes
    /// that carry them, and torpedoes. Other parts belong to no station.
    /// </summary>
    public static IReadOnlyList<CrewStationPart> CrewStationParts(OutfittedShip ship) => ship.Fittings
        .Select(f => (Fitting: f, Station: f.Role switch
        {
            FittingRole.MainTower or FittingRole.SecondaryTower or FittingRole.Funnel => CrewStation.Control,
            FittingRole.MainGun => CrewStation.MainGuns,
            FittingRole.SecondaryGun or FittingRole.Casemate => CrewStation.SecondaryGuns,
            FittingRole.Torpedo => CrewStation.Torpedoes,
            FittingRole.Barbette => ship.Fittings.FirstOrDefault(g => g.MountKey.StartsWith(f.MountKey + ">", StringComparison.Ordinal) &&
                g.Role is FittingRole.MainGun or FittingRole.SecondaryGun or FittingRole.Casemate)?.Role switch
            {
                FittingRole.MainGun => CrewStation.MainGuns,
                null => (CrewStation?)null,
                _ => CrewStation.SecondaryGuns,
            },
            _ => (CrewStation?)null,
        }))
        .Where(p => p.Station is not null)
        .Select(p => new CrewStationPart(p.Station!.Value, p.Fitting.Position.Z, p.Fitting.Part.Crew))
        .ToArray();

    private static BattleShipSpec ToBattleSpecWithoutDetection(OutfittedShip ship, ShipBlueprint design, ShipCatalog catalog,
        TorpedoTech torpedo, int side, string? name)
    {
        if (!catalog.ShipTypes.TryGetValue(ship.Hull.Params.ShipType, out var type))
            throw new ArgumentException($"Hull '{ship.Hull.Name}' has no known ship type.", nameof(ship));
        var (min, max) = Citadel(ship);
        float beam = ship.HullModel.Size.X * MathF.Max(0.5f, 1f + design.BeamPercent / 100f);
        return new BattleShipSpec(name ?? ship.Hull.DisplayName, side, type, design.TargetDisplacementTons, ship.HullModel.Size.Z, beam,
            design.DesignSpeedKnots, design.Armor, min, max,
            Guns(ship, catalog, design.Tech.WeaponDamageBonus, design.Tech, design.PlacedParts).Select(g => g.Spec).ToArray())
        {
            Survivability = design.Survivability / 4f,
            CrewQuarters = design.Quarters,
            HullCrew = ship.Hull.Crew,
            CrewStationParts = CrewStationParts(ship),
            GunDamageReceived = design.Tech.GunDamageReceived,
            SmokeDurationMod = design.Tech.Add("smoke_duration"),
            SmokeCooldownMod = design.Tech.Reduce("smoke_cooldown"),
            ConningTowerZ = ship.Fittings.FirstOrDefault(f => f.Role == FittingRole.MainTower)?.Position.Z,
            FireControlZ = ship.Fittings.FirstOrDefault(f => f.Role == FittingRole.SecondaryTower)?.Position.Z,
            EngineRoomZ = EngineRoom(ship, min, max),
            Torpedoes = ship.Fittings.Where(f => f.Role == FittingRole.Torpedo).Select(f => Launcher(f, torpedo)).ToArray(),
        };
    }

    /// <summary>
    /// The battle ship with how far it is seen and sees, from the stats its hull and every fitted part carry.
    /// Also sets its cruising speed from its technology and stats. Detection is unchanged when the stat table has no visibility stat.
    /// </summary>
    public static BattleShipSpec WithDetection(BattleShipSpec spec, OutfittedShip ship, ShipBlueprint design, ShipStatTable stats)
    {
        var parts = new List<IReadOnlyDictionary<string, float>>(ship.Fittings.Count + 1) { ship.Hull.Stats };
        foreach (var fitting in ship.Fittings) parts.Add(fitting.Part.Stats);
        float StatEffect(string effect) => stats.Effect(effect, stat => stats.Total(stat, parts, design.Tech.StatPercents), HullShape.Neutral(ship.Hull));
        float PartsEffect(string effect) => stats.Effect(effect, stat => stats.Total(stat, parts), HullShape.Neutral(ship.Hull));
        float techAccuracy = 1f + design.Tech.StatPercents.GetValueOrDefault("accuracy") / 100f;
        float techAccuracyLong = 1f + design.Tech.StatPercents.GetValueOrDefault("accuracy_long") / 100f;
        spec = spec with
        {
            CruiseSpeedKnots = BattleShipSpec.CruiseKnots(spec.MaxSpeedKnots, design.Tech.Maxima.GetValueOrDefault("cruising_speed"),
                StatEffect("cruise_speed_stat")),
            TurningMod = design.Tech.Add("turning") * StatEffect("rotation_speed"),
            RudderMod = design.Tech.Add("rudder_max"),
            TurnChangeMod = design.Tech.Add("turning_change") * StatEffect("rotation_speed_change"),
            AccelerationTech = design.Tech.Add("accel"),
            AccelerationStat = StatEffect("acceleration"),
            AccelerationTopStat = StatEffect("acceleration_top"),
            DecelerationMod = design.Tech.Add("decel") * StatEffect("deceleration"),
            EngineRoomZ = EngineRoom(ship, spec.CitadelMinZ, spec.CitadelMaxZ),
            EngineHitMod = design.Tech.Reduce("engine_d"),
            EngineSlowdownMod = design.Tech.Reduce("engine_r"),
            ModuleRepairMod = design.Tech.Add("module_repair") * StatEffect("module_repair"),
            EngineRepairMod = design.Tech.Add("module_repair_engine"),
            PumpMod = design.Tech.Add("pump") * StatEffect("pump"),
            FireStopMod = design.Tech.Add("fire_stop") * StatEffect("fire_stop"),
            DamageControlTotal = stats.Total(BattleShipSpec.DamageControlStat, parts, design.Tech.StatPercents),
            DamageControlEffects = stats.EffectsOf(BattleShipSpec.DamageControlStat),
            StructureSlowdownStat = StatEffect("structure_slowdown"),
            PenetrationTech = (design.Tech.Add("ap_penetration") + design.Tech.Add("he_penetration")) / 2f,
            FloodingSlowdownStat = StatEffect("flooding_slowdown"),
            Accuracy = PartsEffect("accuracy"),
            TechnologyAccuracy = MathF.Max(0f, techAccuracy),
            AccuracyLong = PartsEffect("accuracy_long"),
            LongRangeTech = MathF.Max(0f, techAccuracyLong),
            Aim = StatEffect("aim"),
            HitSize = StatEffect("hit_size"),
        };
        if (!stats.Has("vis")) return spec;
        return spec with
        {
            VisibilityMeters = stats.Visibility(parts, design.TargetDisplacementTons, ship.Hull.TonnageMin, ship.Hull.TonnageMax,
                HullShape.Neutral(ship.Hull), design.Tech.StatPercents),
            SpottingMeters = stats.Spotting(parts, design.Tech.StatPercents),
        };
    }

    /// <summary>The ship's guns in battle order, each with the fitting that shows it.</summary>
    public static IReadOnlyList<(BattleGunSpec Spec, ShipFitting Fitting)> Guns(OutfittedShip ship, ShipCatalog catalog,
        float weaponDamageBonus = 1f, DesignTech? tech = null, IReadOnlyList<PlacedPart>? placements = null)
    {
        var guns = new List<(BattleGunSpec, ShipFitting)>();
        foreach (var f in ship.Fittings)
        {
            if (f.Role is not (FittingRole.MainGun or FittingRole.SecondaryGun or FittingRole.Casemate)) continue;
            var placed = placements?.FirstOrDefault(p => string.Equals(p.MountKey, f.MountKey, StringComparison.Ordinal));
            float baseCaliber = f.Part.Caliber > 25f ? f.Part.Caliber / 25.4f : f.Part.CaliberInches;
            float caliberInches = placed?.CaliberOverride ?? baseCaliber;
            string key = ((int)MathF.Round(caliberInches)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!catalog.Guns.TryGetValue(key, out var gun)) continue;
            gun = catalog.ResolveGun(gun, caliberInches + (placed?.BoreInches ?? 0f));
            float arc = f.Role switch { FittingRole.MainGun => MainGunArc, FittingRole.Casemate => CasemateArc, _ => SideGunArc };
            int barrels = Math.Max(1, placed?.BarrelsOverride ?? f.Part.Barrels);
            float turretAccuracy = tech is null ? 1f
                : MathF.Max(0f, 1f + 0.01f * tech.Effects.GetValueOrDefault($"turret_b_accuracy;{barrels}"));
            float lengthRatio = f.GunModel?.LengthModifier ?? 1f;
            if (placed?.Length is { } lengthStep)
                lengthRatio *= Math.Clamp(1f + lengthStep * 0.02f, 0.7f, 1.4f);
            guns.Add((new BattleGunSpec(f.Part.DisplayName, gun, Grade(ship.Hull), barrels, f.Role == FittingRole.MainGun,
                f.Position.X, f.Position.Z, Yaw(f), arc)
            {
                WeaponDamageBonus = weaponDamageBonus,
                TurretAccuracy = turretAccuracy,
                BarrelLengthRatio = lengthRatio,
                IsCasemate = f.Role == FittingRole.Casemate,
            }, f));
        }
        return guns;
    }

    public static float Yaw(ShipFitting fitting) => MathF.Atan2(fitting.World.M31, fitting.World.M33) * 180f / MathF.PI;

    private static TorpedoTubeSpec Launcher(ShipFitting f, TorpedoTech tech) =>
        new(f.Part.DisplayName, f.Position.X, f.Position.Z, f.Position.X < -0.5f ? -90f : 90f,
            TorpedoArc, Math.Max(1, f.Part.Barrels), tech.SpeedKnots, tech.RangeMeters)
        {
            DamageMod = tech.DamageMod, DudMod = tech.DudMod, AccuracyMod = tech.AccuracyMod, BothSides = MathF.Abs(f.Position.X) < 0.5f,
        };
}
