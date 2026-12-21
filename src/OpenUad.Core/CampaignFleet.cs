using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>
/// Turns warships decoded from a campaign save into battle-ready <see cref="FleetShip"/>s using the shipped
/// catalog: armour zones by name, gun mounts at their recorded positions and turret data from <c>guns.csv</c>.
/// Gun grade, technology bonuses and crew are not in the decoded fields yet, so they stay neutral.
/// </summary>
public static class CampaignFleet
{
    private const float MainGunArc = 140f, SideGunArc = 75f, CasemateArc = 60f, TorpedoArc = 60f;

    public static FleetShip? ToFleetShip(SavedShip saved, ShipCatalog catalog, TorpedoTech? torpedo = null,
        LoadedGameData? data = null)
    {
        if (!catalog.ShipTypes.TryGetValue(saved.ShipClass, out var type)) return null;
        float length = saved.Length > 1f ? saved.Length : 150f;
        float beam = saved.Beam > 1f ? saved.Beam : length * 0.13f;

        var gunSpecs = new List<(BattleGunSpec Spec, float Caliber)>();
        var torpedoes = new List<TorpedoTubeSpec>();
        float maxCaliber = 0f;
        foreach (var part in saved.Parts)
        {
            if (!catalog.Parts.TryGetValue(part.Name, out var spec)) continue;
            if (spec.Type == "gun")
            {
                float inches = spec.Caliber > 25f ? spec.Caliber / 25.4f : spec.CaliberInches;
                if (inches <= 0f) continue;
                maxCaliber = MathF.Max(maxCaliber, inches);
            }
        }
        foreach (var part in saved.Parts)
        {
            if (!catalog.Parts.TryGetValue(part.Name, out var spec)) continue;
            if (spec.Type == "gun")
            {
                float inches = spec.Caliber > 25f ? spec.Caliber / 25.4f : spec.CaliberInches;
                string key = ((int)MathF.Round(inches)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!catalog.Guns.TryGetValue(key, out var baseGun)) continue;
                bool main = inches >= maxCaliber - 0.05f;
                var gun = catalog.ResolveGun(baseGun, inches);
                bool casemate = spec.MountPoints.Contains("casemate");
                var own = saved.DesignInputs is { } design ? SavedArmorFor(design, catalog, spec) : null;
                gunSpecs.Add((new BattleGunSpec(part.Name, gun, 1, Math.Max(1, spec.Barrels), main,
                    part.X, part.Z, part.Yaw, spec.Type == "gun" && !main ? SideGunArc : MainGunArc)
                {
                    IsCasemate = casemate,
                    SideArmorInches = own?.SideMm / 25.4f, TopArmorInches = own?.TopMm / 25.4f, BarbetteArmorInches = own?.BarbetteMm / 25.4f,
                }, inches));
            }
            else if (spec.Type == "torpedo" && torpedo is not null)
            {
                torpedoes.Add(new TorpedoTubeSpec(part.Name, part.X, part.Z, part.Yaw, TorpedoArc,
                    Math.Max(1, spec.Barrels), torpedo.SpeedKnots, torpedo.RangeMeters)
                {
                    DamageMod = torpedo.DamageMod, DudMod = torpedo.DudMod, AccuracyMod = torpedo.AccuracyMod,
                    BothSides = MathF.Abs(part.X) < 0.5f,
                });
            }
        }

        var armor = saved.Armor;
        float Inches(string zone) => armor.TryGetValue(zone, out float mm) ? mm / 25.4f : 0f;
        float? SavedInches(string zone) => armor.TryGetValue(zone, out float mm) ? mm / 25.4f : null;
        var scheme = new ArmorScheme(
            BeltInches: Inches("Belt"),
            BeltExtendedInches: (Inches("BeltBow") + Inches("BeltStern")) * 0.5f,
            DeckInches: Inches("Deck"),
            DeckExtendedInches: (Inches("DeckBow") + Inches("DeckStern")) * 0.5f,
            ConningTowerInches: Inches("ConningTower"),
            SuperstructureInches: Inches("Superstructure"),
            TurretInches: Inches("TurretSide"),
            TurretTopInches: Inches("TurretTop"),
            BarbetteInches: Inches("Barbette"),
            SecondaryTurretInches: Inches("TurretSide"))
        {
            InnerBelt = ReadLayers("InnerBelt"),
            InnerDeck = ReadLayers("InnerDeck"),
            // An end the save does not mention falls back to the shared end thickness; an explicit zero stays zero.
            BeltBowInches = SavedInches("BeltBow"), BeltSternInches = SavedInches("BeltStern"),
            DeckBowInches = SavedInches("DeckBow"), DeckSternInches = SavedInches("DeckStern"),
        };

        InnerArmor ReadLayers(string zone) =>
            new(Inches(zone + "_1st"), Inches(zone + "_2nd"), Inches(zone + "_3rd"));

        float? TowerPosition(string typeName) => saved.Parts.FirstOrDefault(part =>
            catalog.Parts.TryGetValue(part.Name, out var spec) && spec.Type == typeName)?.Z;

        // Worked out once: the smoke multiplier and the design price both read it.
        var technology = data is null ? null : DesignTechnology(saved, data);
        var battle = new BattleShipSpec(saved.Name, 0, type, saved.Tonnage, length, beam, 20f, scheme,
            -0.3f * length, 0.3f * length, gunSpecs.Select(g => g.Spec).ToArray())
        {
            Survivability = 0.5f,
            Torpedoes = torpedoes,
            // Smoke duration merges as an "add" technology effect.
            SmokeDurationMod = technology?.Add("smoke_duration") ?? 1f,
            SmokeCooldownMod = technology?.Reduce("smoke_cooldown") ?? 1f,
            PenetrationTech = technology is null ? 1f : (technology.Add("ap_penetration") + technology.Add("he_penetration")) / 2f,
            ConningTowerZ = TowerPosition("tower_main"),
            FireControlZ = TowerPosition("tower_sec"),
            HullCrew = catalog.Parts.TryGetValue(saved.HullDesign, out var savedHull) ? savedHull.Crew : 0f,
            CrewStationParts = SavedStationParts(saved, catalog, maxCaliber),
        };
        var ship = new FleetShip(saved.Name, saved.ShipClass, battle)
        {
            HullPartName = saved.HullDesign.Length > 0 ? saved.HullDesign : null,
            SavedParts = saved.Parts.Count > 0 ? saved.Parts : null,
            ImportedState = saved.VesselState is { } imported
                ? imported with { ConstructionDisplacement = ConstructionDisplacement(saved, catalog) }
                : null,
            ImportedDesignInputs = saved.DesignInputs,
            IsSunk = saved.VesselState?.Status == SavedVesselStatus.Sunk
        };
        // The design's complement lets imported ships lose crew, surrender and learn from battle as built ships do.
        var evaluation = data is null ? null : EvaluateDesign(saved, ship, catalog, data, technology);
        if (evaluation is { TotalCrew: > 0 } crewed)
            ship = ship with { Spec = ship.Spec with { TotalCrew = crewed.TotalCrew, CrewQuarters = saved.DesignInputs?.CrewQuarters ?? 1 } };
        return data is not null && ship.ImportedState is { } state
            ? ship with { ImportedState = state with
                {
                    ConstructionTechnologyFactor = ConstructionTechnologyMultiplier(ship, data),
                    CommissioningCrewRequired = EstimateCommissioningCrew(saved, state, catalog, data.Params),
                    MaintenanceTechFactor = MaintenanceTechnologyMultiplier(ship, data),
                    FuelTechFactor = DesignTechnologySum(ship, data, "fuel") is float fuel ? MathF.Max(0f, 1f - fuel / 100f) : null,
                    RangeKm = type.MaxRangeKm is float maxRange && catalog.Parts.TryGetValue(saved.HullDesign, out var hull) &&
                        DesignTechnologySum(ship, data, "fuel_eff") is float efficiency
                        ? CampaignFuel.MaxRangeKm(maxRange, 1f + efficiency / 100f, saved.Tonnage, hull.TonnageMin, hull.TonnageMax)
                        : null,
                    DesignCost = evaluation?.TotalCost is > 0f and var cost && float.IsFinite(cost)
                        ? cost : null,
                } }
            : ship;
    }

    // The saved parts each crew station mans. Barbettes are left out: the save does not say which gun each carries.
    private static IReadOnlyList<CrewStationPart> SavedStationParts(SavedShip saved, ShipCatalog catalog, float maxCaliber) => saved.Parts
        .Where(part => part.Name != saved.HullDesign && catalog.Parts.ContainsKey(part.Name))
        .Select(part => (Part: part, Spec: catalog.Parts[part.Name]))
        .Select(p => (p.Part, p.Spec, Station: p.Spec.Type switch
        {
            "tower_main" or "tower_sec" or "funnel" => CrewStation.Control,
            "gun" => (p.Spec.Caliber > 25f ? p.Spec.Caliber / 25.4f : p.Spec.CaliberInches) >= maxCaliber - 0.05f
                ? CrewStation.MainGuns : CrewStation.SecondaryGuns,
            "torpedo" => CrewStation.Torpedoes,
            _ => (CrewStation?)null,
        }))
        .Where(p => p.Station is not null)
        .Select(p => new CrewStationPart(p.Station!.Value, p.Part.Z, p.Spec.Crew))
        .ToArray();

    private static int? EstimateCommissioningCrew(SavedShip saved, SavedVesselState state, ShipCatalog catalog, ParamStore parameters)
    {
        if (state.ConstructionDisplacement is not float displacement || saved.Tonnage <= 0f ||
            saved.DesignInputs?.CrewQuarters is not int quarters ||
            !catalog.Parts.TryGetValue(saved.HullDesign, out var hull) || hull.TonnageMax <= 0f ||
            saved.Parts.Any(part => !catalog.Parts.ContainsKey(part.Name))) return null;
        float partCrew = hull.Crew + saved.Parts.Where(part => part.Name != hull.Name).Sum(part => catalog.Parts[part.Name].Crew);
        float crew = partCrew * (displacement / hull.TonnageMax) * (displacement / saved.Tonnage) *
            parameters.GetFloat("hull_crew_base_factor", 1f) * ShipWeightModel.QuartersFactor(quarters, parameters);
        return float.IsFinite(crew) && crew >= 0f && crew < int.MaxValue ? (int)MathF.Round(crew) : null;
    }

    /// <summary>Construction reduction for the technologies retained on this design, including its flaws.</summary>
    public static float? ConstructionTechnologyMultiplier(FleetShip ship, LoadedGameData data) =>
        ship.ImportedState is { } state && DesignTechnologySum(ship, data, "build") is float reduction
            ? MathF.Max(0f, 1f - (reduction + state.ConstructionFlawPercent) / 100f) : null;

    /// <summary>Upkeep left after the maintenance reductions of the design's technologies.</summary>
    public static float? MaintenanceTechnologyMultiplier(FleetShip ship, LoadedGameData data) =>
        DesignTechnologySum(ship, data, "maintenance_tech") is float reduction ? MathF.Max(0f, 1f - reduction / 100f) : null;

    /// <summary>
    /// The total of one effect over the technologies saved with the design, counting a component's technology only
    /// when the design fits that component.
    /// </summary>
    private static float? DesignTechnologySum(FleetShip ship, LoadedGameData data, string effect)
    {
        if (ship.ImportedDesignInputs is not { } design || data.GetTable("technologies") is not { } technologies) return null;
        float total = 0f;
        foreach (string id in design.Technologies.Distinct(StringComparer.Ordinal))
        {
            string? effects = technologies.GetCell(id, "effect");
            if (effects is null && !technologies.Rows.ContainsKey(id)) return null;
            string? component = technologies.GetCell(id, "component")?.Trim();
            if (!string.IsNullOrEmpty(component) && !design.Components.Values.Contains(component, StringComparer.Ordinal))
                continue;
            total += PartParams.ParseStats(effects ?? "").GetValueOrDefault(effect);
        }
        return total;
    }

    /// <summary>
    /// A designed ship's range in km, as for imported ships: its type's <c>max_range</c>, its fuel efficiency technology
    /// and its displacement across the hull's tonnage range. Null without a type range or hull.
    /// </summary>
    public static int? DesignRangeKm(ShipBlueprint design, ShipCatalog catalog) =>
        catalog.Parts.TryGetValue(design.HullPartName, out var hull) &&
        catalog.ShipTypes.TryGetValue(hull.Params.ShipType, out var type) && type.MaxRangeKm is float maxRange
            ? CampaignFuel.MaxRangeKm(maxRange, 1f + design.Tech.Effects.GetValueOrDefault("fuel_eff") / 100f,
                design.TargetDisplacementTons, hull.TonnageMin, hull.TonnageMax)
            : null;

    private static float? ConstructionDisplacement(SavedShip ship, ShipCatalog catalog)
    {
        if (!catalog.Parts.TryGetValue(ship.HullDesign, out var hull) ||
            hull.BeamDisplacementExponent is not float beamExponent ||
            hull.DraughtDisplacementExponent is not float draughtExponent ||
            ship.DesignInputs is not { BeamAdjustment: float beam, DraughtAdjustment: float draught } ||
            draught <= -100f || beam <= -100f)
            return null;
        float displacement = ship.Tonnage * MathF.Pow(1 + beam / 100f, beamExponent) *
            MathF.Pow(1 + draught / 100f, draughtExponent);
        return float.IsFinite(displacement) && displacement > 0f ? displacement : null;
    }

    /// <summary>
    /// Diagnostic weight using the current design model. Gun marks, the detailed armour layout and the
    /// citadel are approximated. Campaign advancement does not use this estimate.
    /// </summary>
    public static float? EstimateDesignWeight(SavedShip saved, FleetShip fleetShip, ShipCatalog catalog, LoadedGameData data) =>
        EvaluateDesign(saved, fleetShip, catalog, data)?.TotalWeightTons is > 0f and var weight && float.IsFinite(weight) ? weight : null;

    /// <summary>The ship's own saved technologies, less components it does not carry; otherwise those of its build year.</summary>
    private static DesignTech DesignTechnology(SavedShip saved, LoadedGameData data) =>
        saved.DesignInputs is { Technologies.Count: > 0 } inputs
            ? DesignTech.FromTechnologies(data, inputs.Technologies, inputs.Components.Values)
            : DesignTech.ForYear(data, saved.YearBuilt);

    /// <summary>The saved design run through the designer's weight and price sheet, when its inputs were all saved.</summary>
    private static ShipEvaluationResult? EvaluateDesign(SavedShip saved, FleetShip fleetShip, ShipCatalog catalog, LoadedGameData data,
        DesignTech? technology = null)
    {
        if (saved.DesignInputs is not
            { SpeedMetersPerSecond: > 0f and var speed, OperatingRange: int range, Survivability: int survivability,
              CrewQuarters: int quarters } inputs ||
            fleetShip.ImportedState?.ConstructionDisplacement is not float displacement ||
            !catalog.Parts.ContainsKey(saved.HullDesign) ||
            saved.Parts.Any(part => !catalog.Parts.ContainsKey(part.Name)))
            return null;

        var tech = technology ?? DesignTechnology(saved, data);
        var fittings = ImportedFittings(saved, inputs, tech, catalog);
        var citadel = ImportedCitadel(saved, catalog);
        var blueprint = new ShipBlueprint(saved.Name, saved.HullDesign, displacement, speed / 0.514444f,
            fleetShip.Spec.Armor, inputs.Components.Values.ToArray(), fittings)
        {
            Tech = tech,
            CitadelLength = citadel.Length,
            CitadelShare = citadel.CitadelShare,
            BowShare = citadel.BowShare,
            SternShare = citadel.SternShare,
            OperatingRange = range,
            Survivability = survivability,
            Quarters = quarters,
            InCampaign = true,
            BeamPercent = inputs.BeamAdjustment ?? 0f,
            DraughtPercent = inputs.DraughtAdjustment ?? 0f,
        };
        return ShipDesignEvaluator.Evaluate(blueprint, catalog, data.Params);
    }

    /// <summary>
    /// An imported design's citadel from its saved part positions. Without the hull model, the hull is taken to run from
    /// minus to plus half the saved length.
    /// </summary>
    public static (float Length, float CitadelShare, float BowShare, float SternShare) ImportedCitadel(SavedShip saved, ShipCatalog catalog)
    {
        float size = saved.Length > 1f ? saved.Length : 150f, hullMin = -0.5f * size, hullMax = 0.5f * size;
        catalog.ShipTypes.TryGetValue(saved.ShipClass, out var type);
        var markers = saved.Parts
            .Where(part => part.Name != saved.HullDesign && catalog.Parts.TryGetValue(part.Name, out var spec) && CitadelExtent.IsMarker(spec, type, saved.ShipClass))
            .Select(part => part.Z);
        var (min, max) = CitadelExtent.Of(hullMin, hullMax, markers);
        return (max - min, CitadelExtent.Share(max - min, size), CitadelExtent.Share(hullMax - max, size), CitadelExtent.Share(min - hullMin, size));
    }

    // The designer keeps one choice per calibre and mount kind, stored on whichever turret part it was made for.
    private static bool SameGunChoice(string partName, bool casemate, PartSpec gun, ShipCatalog catalog) =>
        casemate == gun.MountPoints.Contains("casemate") &&
        catalog.Parts.TryGetValue(partName, out var chosen) && chosen.CaliberInches == gun.CaliberInches;

    /// <summary>The turret armour a design saved for a gun's calibre and mount kind.</summary>
    internal static SavedTurretArmor? SavedArmorFor(SavedShipDesignInputs inputs, ShipCatalog catalog, PartSpec gun) =>
        inputs.TurretArmors.FirstOrDefault(c => SameGunChoice(c.PartName, c.Casemate, gun, catalog));

    /// <summary>
    /// An imported design's fittings. Guns take their mark from the technology, their gun model's weight modifier, and
    /// the length and armour the designer saved for their calibre and mount kind.
    /// </summary>
    internal static PlacedPart[] ImportedFittings(SavedShip saved, SavedShipDesignInputs inputs, DesignTech tech, ShipCatalog catalog)
    {
        string shipType = catalog.Parts.TryGetValue(saved.HullDesign, out var hull) ? hull.Params.ShipType : "";
        return saved.Parts.Where(part => part.Name != saved.HullDesign)
            .Select((part, index) => (Index: index, Part: catalog.Parts.GetValueOrDefault(part.Name)))
            .Where(x => x.Part is not null)
            .Select(x => Fitting(x.Index, x.Part!))
            .ToArray();

        PlacedPart Fitting(int index, PartSpec part)
        {
            var placed = new PlacedPart(index.ToString(CultureInfo.InvariantCulture), part.Name);
            if (part.Type == "torpedo") return placed with { Grade = tech.TorpedoGrade };
            if (part.Type != "gun") return placed;
            int grade = tech.GunGrade(part.CaliberInches);
            var caliber = inputs.TurretCalibers.FirstOrDefault(c => SameGunChoice(c.PartName, c.Casemate, part, catalog));
            var armor = SavedArmorFor(inputs, catalog, part);
            float modifier = catalog.FindGunModel(part.Name, saved.Nation, shipType, grade)?.WeightModifier ?? 1f;
            return placed with
            {
                Grade = grade, Length = caliber?.Length,
                BoreInches = caliber is null ? 0f : (float)Math.Round(caliber.DiameterMm / 25.4, 1), WeightModifier = modifier == 0f ? 1f : modifier,
                SideArmorInches = armor?.SideMm / 25.4f, TopArmorInches = armor?.TopMm / 25.4f, BarbetteArmorInches = armor?.BarbetteMm / 25.4f,
            };
        }
    }

    /// <summary>All readable ships of a nation as fleet ships, skipping ones the catalog cannot describe.</summary>
    public static List<FleetShip> FleetOf(SavedCampaign campaign, string nation, ShipCatalog catalog, TorpedoTech? torpedo = null,
        LoadedGameData? data = null) =>
        campaign.Ships.Where(s => s.Nation == nation)
            .Select(s => ToFleetShip(s, catalog, torpedo, data))
            .Where(s => s is not null)
            .Select(s => s!)
            .ToList();
}
