using System;
using System.Globalization;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>
/// Turns a saved/shared <see cref="ShipBlueprint"/> (from the constructor or a mission loadout) into a battle-ready
/// <see cref="FleetShip"/> without needing the 3D outfit; used by skirmish shared designs and mission pre-battle ships.
/// </summary>
public static class BlueprintFleetBuilder
{
    public static FleetShip? Build(LoadedGameData? data, ShipCatalog? catalog, ShipBlueprint design, string nation,
        int year, int side, string name, BattleRandom random)
    {
        if (data is null || catalog is null) return null;
        if (!catalog.Parts.TryGetValue(design.HullPartName, out var hull) || hull.Type != "hull") return null;
        if (!catalog.ShipTypes.TryGetValue(hull.Params.ShipType, out var shipType)) return null;
        float tonnage = MathF.Max(100f, design.TargetDisplacementTons);
        float speed = MathF.Max(1f, design.DesignSpeedKnots);
        float length = Math.Clamp(MathF.Pow(tonnage, 1f / 3f) * LengthFactor(hull.Params.ShipType), 30f, 380f);
        float beam = length * BeamRatio(hull.Params.ShipType) * MathF.Max(0.5f, 1f + design.BeamPercent / 100f);
        float halfCitadel = design.CitadelLength > 1f ? design.CitadelLength * 0.5f : length * 0.3f;
        var evaluation = ShipDesignEvaluator.Evaluate(design, catalog, data.Params);
        float? cost = evaluation.TotalCost > 0f && float.IsFinite(evaluation.TotalCost) ? evaluation.TotalCost : null;

        var guns = new System.Collections.Generic.List<BattleGunSpec>();
        float maxCaliber = 0f;
        foreach (var placed in design.PlacedParts)
        {
            if (catalog.Parts.TryGetValue(placed.PartName, out var part) && part.Type == "gun")
            {
                float c = placed.CaliberOverride ?? (part.Caliber > 25f ? part.Caliber / 25.4f : part.CaliberInches);
                maxCaliber = MathF.Max(maxCaliber, c);
            }
        }
        foreach (var placed in design.PlacedParts)
        {
            if (!catalog.Parts.TryGetValue(placed.PartName, out var part)) continue;
            MountSpec? mount = catalog.Mounts.GetValueOrDefault(placed.MountKey);
            float px = mount?.PosX ?? 0f, py = mount?.PosY ?? 0f, pz = mount?.PosZ ?? 0f;
            float yaw = mount?.Rotation ?? 0f;
            if (part.Type == "gun")
            {
                float caliber = placed.CaliberOverride ?? (part.Caliber > 25f ? part.Caliber / 25.4f : part.CaliberInches);
                string key = ((int)MathF.Round(caliber)).ToString(CultureInfo.InvariantCulture);
                if (!catalog.Guns.TryGetValue(key, out var baseGun)) continue;
                var gun = catalog.ResolveGun(baseGun, caliber);
                int barrels = Math.Max(1, placed.BarrelsOverride ?? part.Barrels);
                bool main = placed.IsMainGun || caliber >= maxCaliber - 0.05f;
                float arc = part.MountPoints.Contains("casemate") ? 60f : main ? 140f : 75f;
                guns.Add(new BattleGunSpec(part.DisplayName.Length > 0 ? part.DisplayName : part.Name, gun,
                    Math.Clamp(placed.Grade, 1, 5), barrels, main, px, pz, yaw, arc)
                {
                    IsCasemate = part.MountPoints.Contains("casemate"),
                    WeaponDamageBonus = design.Tech.WeaponDamageBonus,
                    SideArmorInches = placed.SideArmorInches ?? design.Armor.TurretInches,
                    TopArmorInches = placed.TopArmorInches ?? design.Armor.TurretTopInches,
                    BarbetteArmorInches = placed.BarbetteArmorInches ?? design.Armor.BarbetteInches,
                });
            }
        }
        // A shared design with no guns (synthetic blueprint) still gets the designer's default battery.
        if (guns.Count == 0)
        {
            var fallback = AiShipDesigner.DesignShipOnHull(data, catalog, hull, nation, year, name, random, design.Tech);
            if (fallback is null) return null;
            var baseSpec = fallback.Value.Ship.Spec with
            {
                Side = side, Name = name, Tonnage = tonnage, MaxSpeedKnots = speed, Armor = design.Armor,
                Price = cost ?? fallback.Value.Cost,
            };
            return fallback.Value.Ship with
            {
                Name = name, Spec = baseSpec, Blueprint = design with { Name = name }, HullPartName = hull.Name,
                DesignCost = cost ?? fallback.Value.Cost, RangeKm = CampaignFleet.DesignRangeKm(design, catalog),
            };
        }
        var torpedoes = new System.Collections.Generic.List<TorpedoTubeSpec>();
        var torpedoTech = TorpedoTech.ForYear(data, year);
        if (torpedoTech is not null)
        {
            foreach (var placed in design.PlacedParts)
            {
                if (!catalog.Parts.TryGetValue(placed.PartName, out var part) || part.Type != "torpedo") continue;
                MountSpec? mount = catalog.Mounts.GetValueOrDefault(placed.MountKey);
                float px = mount?.PosX ?? 0f, pz = mount?.PosZ ?? 0f, yaw = mount?.Rotation ?? 0f;
                torpedoes.Add(new TorpedoTubeSpec(part.DisplayName.Length > 0 ? part.DisplayName : part.Name, px, pz, yaw, 60f,
                    Math.Max(1, placed.BarrelsOverride ?? part.Barrels), torpedoTech.SpeedKnots, torpedoTech.RangeMeters)
                {
                    DamageMod = torpedoTech.DamageMod, DudMod = torpedoTech.DudMod, AccuracyMod = torpedoTech.AccuracyMod,
                    BothSides = MathF.Abs(px) < 0.5f,
                });
            }
        }
        float crew = evaluation.TotalCrew > 0 ? evaluation.TotalCrew : Math.Max(20, MathF.Round(tonnage * 0.05f));
        var spec = new BattleShipSpec(name, side, shipType, tonnage, length, beam, speed, design.Armor,
            -halfCitadel, halfCitadel, guns)
        {
            Torpedoes = torpedoes,
            Survivability = design.Survivability / 4f,
            CrewQuarters = design.Quarters,
            HullCrew = hull.Crew,
            GunDamageReceived = design.Tech.GunDamageReceived,
            SmokeDurationMod = design.Tech.Add("smoke_duration"),
            SmokeCooldownMod = design.Tech.Reduce("smoke_cooldown"),
            PenetrationTech = (design.Tech.Add("ap_penetration") + design.Tech.Add("he_penetration")) / 2f,
            TotalCrew = crew,
            Price = cost ?? 0f,
            CrewTrainingAmount = design.CrewTraining,
        };
        return new FleetShip(name, hull.Params.ShipType, spec)
        {
            Blueprint = design with { Name = name },
            HullPartName = hull.Name,
            DesignCost = cost,
            RangeKm = CampaignFleet.DesignRangeKm(design, catalog),
        };
    }

    private static float LengthFactor(string cls) => cls switch
    {
        "dd" or "tb" => 7.6f, "cl" => 7.1f, "bc" => 6.9f, "ca" => 6.4f, _ => 5.8f,
    };

    private static float BeamRatio(string cls) => cls switch
    {
        "dd" or "tb" => 0.105f, "cl" => 0.11f, "bc" => 0.13f, "ca" => 0.135f, _ => 0.165f,
    };
}
