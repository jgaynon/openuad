using System.Collections.Generic;
using System.Linq;

namespace OpenUad.Core.ShipDesign;

/// <summary>Technology validation for a complete blueprint: hull, mounted parts and fitted components.</summary>
public static class DesignRules
{
    public static IReadOnlyList<ShipValidationIssue> UnlockedIssues(NationState nation, ShipBlueprint blueprint, DesignUnlocks? unlocks)
    {
        var issues = new List<ShipValidationIssue>();
        if (unlocks is null) return issues;
        if (unlocks.HasHullUnlocks && !unlocks.IsHullUnlocked(nation, blueprint.HullPartName))
            issues.Add(new ShipValidationIssue("hull-locked", $"Hull '{blueprint.HullPartName}' has not been researched."));
        foreach (var placed in blueprint.PlacedParts)
        {
            if (unlocks.HasPartUnlocks && unlocks.IsLockedPart(placed.PartName) && !unlocks.IsPartUnlocked(nation, placed.PartName))
                issues.Add(new ShipValidationIssue("part-locked", $"Part '{placed.PartName}' on {placed.MountKey} has not been researched."));
        }
        foreach (string component in blueprint.ComponentNames.Distinct())
        {
            if (unlocks.HasPartUnlocks && unlocks.IsLockedPart(component) && !unlocks.IsPartUnlocked(nation, component))
                issues.Add(new ShipValidationIssue("component-locked", $"Component '{component}' has not been researched."));
        }
        return issues;
    }

    /// <summary>Chooses the parts that fit a mount, filtered by the nation's unlocked technology.</summary>
    public static IReadOnlyList<PartSpec> PartsForMount(ShipCatalog catalog, MountSpec mount, PartSpec? hull,
        NationState? nation, DesignUnlocks? unlocks)
    {
        var result = new List<PartSpec>();
        foreach (var part in catalog.Parts.Values)
        {
            if (part.Name == hull?.Name) continue;
            if (!MountAccepts(mount, part)) continue;
            if (nation is not null && unlocks is not null && unlocks.HasPartUnlocks &&
                unlocks.IsLockedPart(part.Name) && !unlocks.IsPartUnlocked(nation, part.Name)) continue;
            result.Add(part);
        }
        return result.OrderBy(p => p.DisplayName.Length > 0 ? p.DisplayName : p.Name, System.StringComparer.Ordinal).ToArray();
    }

    public static bool MountAccepts(MountSpec mount, PartSpec part)
    {
        if (!mount.Enabled) return false;
        bool typeOk = mount.Accepts.Count == 0 || mount.Accepts.Contains("any") || mount.Accepts.Contains(part.Type) ||
            mount.Accepts.Overlaps(part.MountPoints);
        if (!typeOk) return false;
        if (part.Type == "gun" || part.Type == "barbette")
        {
            float caliber = part.Caliber > 25f ? part.Caliber / 25.4f : part.CaliberInches;
            if (caliber > 0f && mount.CaliberMax > 0f && caliber > mount.CaliberMax) return false;
            if (caliber > 0f && mount.CaliberMin > 0f && caliber < mount.CaliberMin) return false;
        }
        return true;
    }
}
