using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Data;

namespace OpenUad.Core.ShipDesign;

/// <summary>Armour thickness in inches, ordered from the outside in. Zero means a plate is absent.</summary>
public readonly record struct InnerArmor(float FirstInches, float SecondInches, float ThirdInches);

public sealed record ArmorScheme(
    float BeltInches = 0f,
    float BeltExtendedInches = 0f,
    float DeckInches = 0f,
    float DeckExtendedInches = 0f,
    float ConningTowerInches = 0f,
    float SuperstructureInches = 0f,
    float TurretInches = 0f,
    float TurretTopInches = 0f,
    float BarbetteInches = 0f,
    float SecondaryTurretInches = 0f)
{
    public InnerArmor InnerBelt { get; init; }
    public InnerArmor InnerDeck { get; init; }
    /// <summary>Each end's own plate, when known; otherwise both ends use the shared extended thickness.</summary>
    public float? BeltBowInches { get; init; }
    public float? BeltSternInches { get; init; }
    public float? DeckBowInches { get; init; }
    public float? DeckSternInches { get; init; }
}

public sealed record PlacedPart(
    string MountKey,
    string PartName,
    float? CaliberOverride = null,
    int? BarrelsOverride = null)
{
    /// <summary>Gun mark, 1 to 5.</summary>
    public int Grade { get; init; } = 1;
    public bool IsMainGun { get; init; }
    /// <summary>The gun model's <c>weight_modifier_N</c>.</summary>
    public float WeightModifier { get; init; } = 1f;
    /// <summary>
    /// The gun's barrel length step chosen in the designer, 0 being the standard length. Without one the game makes no
    /// length adjustment at all.
    /// </summary>
    public float? Length { get; init; }
    /// <summary>
    /// How far, in inches to one decimal, the designer widened this calibre's bore. Weights move toward the next calibre's.
    /// </summary>
    public float BoreInches { get; init; }
    /// <summary>This gun's own turret side, top and barbette armour in inches, when the design sets it per calibre.</summary>
    public float? SideArmorInches { get; init; }
    public float? TopArmorInches { get; init; }
    public float? BarbetteArmorInches { get; init; }
    /// <summary>For a barbette: a gun stands on it, so it carries barbette armour.</summary>
    public bool CarriesGun { get; init; }
    /// <summary>Free placement nudge in metres from the mount's own position.</summary>
    public float OffsetX { get; init; }
    public float OffsetY { get; init; }
    public float OffsetZ { get; init; }
    /// <summary>Extra yaw in degrees around the mount's own rotation.</summary>
    public float YawOffset { get; init; }
}

public sealed record ShipBlueprint(
    string Name,
    string HullPartName,
    float TargetDisplacementTons,
    float DesignSpeedKnots,
    ArmorScheme Armor,
    IReadOnlyList<string> ComponentNames,
    IReadOnlyList<PlacedPart> PlacedParts)
{
    public DesignTech Tech { get; init; } = new();
    /// <summary>Distance in metres from the foremost to the aftmost part that the citadel has to cover.</summary>
    public float CitadelLength { get; init; }
    /// <summary>The citadel's share of the hull's length.</summary>
    public float CitadelShare { get; init; } = 0.6f;
    /// <summary>The share of the hull ahead of the citadel and behind it; half of the rest each when not given.</summary>
    public float? BowShare { get; init; }
    public float? SternShare { get; init; }
    /// <summary>0 (very low) to 4 (very high).</summary>
    public int OperatingRange { get; init; } = 2;
    /// <summary>0 to 4: bulkheads.</summary>
    public int Survivability { get; init; } = 2;
    /// <summary>0 cramped, 1 standard, 2 spacious.</summary>
    public int Quarters { get; init; } = 1;
    /// <summary>0 to 100.</summary>
    public int CrewTraining { get; init; }
    /// <summary>
    /// A campaign ship. The game prices crew training only outside the campaign, so campaign ships carry no training cost.
    /// </summary>
    public bool InCampaign { get; init; }
    /// <summary>The hull's beam and draught sliders, in percent; 0 is the hull as drawn.</summary>
    public float BeamPercent { get; init; }
    public float DraughtPercent { get; init; }
}

public sealed record ShipValidationIssue(string Code, string Message);

public sealed record ShipEvaluationResult(
    bool IsValid,
    IReadOnlyList<ShipValidationIssue> Issues,
    float HullWeightTons,
    float ArmorWeightTons,
    float PropulsionWeightTons,
    float CrewWeightTons,
    float PartsWeightTons,
    /// <summary>Mines, minesweeping gear and depth charges, the only components that add tons of their own.</summary>
    float ComponentsWeightTons,
    float TotalWeightTons,
    float RemainingTonnage,
    float TotalCost,
    int TotalCrew,
    float RequiredHorsepower)
{
    public IReadOnlyList<WeightRow> Rows { get; init; } = Array.Empty<WeightRow>();
}

/// <summary>
/// Evaluates a blueprint: weight and cost from <see cref="ShipWeightModel"/>, plus displacement limits and
/// mount constraints (<c>accepts</c>, caliber/barrel bounds, duplicate placement).
/// </summary>
public static class ShipDesignEvaluator
{
    public static ShipEvaluationResult Evaluate(
        ShipBlueprint blueprint,
        ShipCatalog catalog,
        ParamStore parameters)
    {
        var issues = new List<ShipValidationIssue>();

        if (!catalog.Parts.TryGetValue(blueprint.HullPartName, out var hull))
        {
            issues.Add(new ShipValidationIssue("unknown-hull", $"Hull '{blueprint.HullPartName}' does not exist in parts catalog."));
            return new ShipEvaluationResult(false, issues, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        float disp = blueprint.TargetDisplacementTons;
        if (hull.TonnageMin > 0f && disp < hull.TonnageMin)
        {
            issues.Add(new ShipValidationIssue("tonnage-below-min",
                $"Displacement {disp:F0}t is below hull minimum {hull.TonnageMin:F0}t."));
        }
        if (hull.TonnageMax > 0f && disp > hull.TonnageMax)
        {
            issues.Add(new ShipValidationIssue("tonnage-above-max",
                $"Displacement {disp:F0}t exceeds hull maximum {hull.TonnageMax:F0}t."));
        }

        var usedMounts = new HashSet<string>(StringComparer.Ordinal);

        foreach (var placed in blueprint.PlacedParts)
        {
            if (!usedMounts.Add(placed.MountKey))
            {
                issues.Add(new ShipValidationIssue("duplicate-mount",
                    $"Mount '{placed.MountKey}' already has a part assigned."));
            }

            if (!catalog.Parts.TryGetValue(placed.PartName, out var part))
            {
                issues.Add(new ShipValidationIssue("unknown-part",
                    $"Placed part '{placed.PartName}' does not exist in parts catalog."));
                continue;
            }

            float effCaliber = placed.CaliberOverride ?? part.CaliberInches;
            int effBarrels = placed.BarrelsOverride ?? part.Barrels;

            // A barbette lists the largest gun it can carry, which is not a gun of its own.
            if (hull.MaxAllowedCaliber > 0f && effBarrels > 0 && effCaliber > hull.MaxAllowedCaliber)
            {
                issues.Add(new ShipValidationIssue("caliber-exceeds-hull",
                    $"Part '{placed.PartName}' caliber {effCaliber:G}\" exceeds hull max {hull.MaxAllowedCaliber:G}\"."));
            }

            if (catalog.Mounts.TryGetValue(placed.MountKey, out var mount))
            {
                if (!mount.Enabled)
                {
                    issues.Add(new ShipValidationIssue("mount-disabled",
                        $"Mount '{placed.MountKey}' is disabled."));
                }
                if (mount.Accepts.Count > 0 && !mount.Accepts.Contains("any") &&
                    !string.IsNullOrEmpty(part.Type) && !mount.Accepts.Contains(part.Type) && !mount.Accepts.Overlaps(part.MountPoints))
                {
                    issues.Add(new ShipValidationIssue("mount-type-mismatch",
                        $"Mount '{placed.MountKey}' accepts [{string.Join(", ", mount.Accepts)}] but part '{part.Name}' has type '{part.Type}'."));
                }
                if (effCaliber > 0f)
                {
                    if (mount.CaliberMin > 0f && effCaliber < mount.CaliberMin)
                    {
                        issues.Add(new ShipValidationIssue("caliber-below-mount-min",
                            $"Mount '{placed.MountKey}' requires caliber >= {mount.CaliberMin:G}\", got {effCaliber:G}\"."));
                    }
                    if (mount.CaliberMax > 0f && effCaliber > mount.CaliberMax)
                    {
                        issues.Add(new ShipValidationIssue("caliber-above-mount-max",
                            $"Mount '{placed.MountKey}' allows caliber <= {mount.CaliberMax:G}\", got {effCaliber:G}\"."));
                    }
                }
                if (effBarrels > 0)
                {
                    if (mount.BarrelsMin > 0 && effBarrels < mount.BarrelsMin)
                    {
                        issues.Add(new ShipValidationIssue("barrels-below-mount-min",
                            $"Mount '{placed.MountKey}' requires >= {mount.BarrelsMin} barrels, got {effBarrels}."));
                    }
                    if (mount.BarrelsMax > 0 && effBarrels > mount.BarrelsMax)
                    {
                        issues.Add(new ShipValidationIssue("barrels-above-mount-max",
                            $"Mount '{placed.MountKey}' allows <= {mount.BarrelsMax} barrels, got {effBarrels}."));
                    }
                }
            }
            else if (catalog.Mounts.Count > 0)
            {
                issues.Add(new ShipValidationIssue("unknown-mount",
                    $"Mount '{placed.MountKey}' does not exist in mounts catalog."));
            }
        }

        foreach (string compName in blueprint.ComponentNames)
        {
            if (!catalog.Components.ContainsKey(compName))
            {
                issues.Add(new ShipValidationIssue("unknown-component",
                    $"Component '{compName}' does not exist in components catalog."));
            }
        }

        var rows = ShipWeightModel.Rows(blueprint, hull, catalog, parameters);
        float Sum(params string[] prefixes) => rows.Where(r => prefixes.Any(x => r.Name.StartsWith(x, StringComparison.Ordinal))).Sum(r => r.Weight);
        float hullWeight = Sum("hull", "survivability");
        float armorWeight = rows.Where(r => r.Material == ShipMaterial.Armor).Sum(r => r.Weight);
        float propulsionWeight = Sum("engines", "op_range");
        float partsWeight = rows.Sum(r => r.Weight) - hullWeight - armorWeight - propulsionWeight;
        // Components act through technology multipliers (their table weight is a choice probability, not tons). Mines,
        // minesweeping gear and depth charges are the exception: their technologies add tonnage directly.
        float componentsWeight = ShipWeightModel.MineWeight(blueprint.Tech);

        int totalCrew = ShipWeightModel.TotalCrew(blueprint, hull, catalog, parameters);
        var (people, quarters) = ShipWeightModel.CrewWeight(totalCrew, disp, hull.HullWeightRatio,
            blueprint.OperatingRange, blueprint.Quarters, blueprint.Tech, parameters);
        float crewWeight = people + quarters;
        float totalCost = rows.Sum(r => r.Cost);
        totalCost += ShipWeightModel.ExtraCost(totalCost, quarters, blueprint.CrewTraining, blueprint.Quarters, parameters, !blueprint.InCampaign)
            + ShipWeightModel.MineCost(blueprint.Tech, parameters);
        float requiredHp = catalog.ShipTypes.TryGetValue(hull.Params.ShipType, out var shipType)
            ? ShipWeightModel.Horsepower(shipType, disp, blueprint.DesignSpeedKnots) : 0f;

        float totalWeight = hullWeight + armorWeight + propulsionWeight + crewWeight + partsWeight + componentsWeight;
        float remaining = disp - totalWeight;
        if (remaining < 0f)
        {
            issues.Add(new ShipValidationIssue("overweight",
                $"Ship weight {totalWeight:F1}t exceeds target displacement {disp:F1}t by {-remaining:F1}t."));
        }

        return new ShipEvaluationResult(
            IsValid: issues.Count == 0,
            Issues: issues,
            HullWeightTons: hullWeight,
            ArmorWeightTons: armorWeight,
            PropulsionWeightTons: propulsionWeight,
            CrewWeightTons: crewWeight,
            PartsWeightTons: partsWeight,
            ComponentsWeightTons: componentsWeight,
            TotalWeightTons: totalWeight,
            RemainingTonnage: remaining,
            TotalCost: totalCost,
            TotalCrew: totalCrew,
            RequiredHorsepower: requiredHp)
        {
            Rows = rows,
        };
    }
}
