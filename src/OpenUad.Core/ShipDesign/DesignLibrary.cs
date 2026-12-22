using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;

namespace OpenUad.Core.ShipDesign;

/// <summary>One design a nation has built or is building, and how many of its ships are afloat or on order.</summary>
public sealed record NationDesign(ShipBlueprint Design, string ShipClass, int Ships)
{
    /// <summary>Marked obsolete by the nation: kept for existing ships, not used for new orders.</summary>
    public bool Obsolete { get; init; }
}

/// <summary>
/// A nation's designs, as the original's constructor lists them: every distinct design among its ships afloat and
/// on order. Ships built to the same plan (hull, tonnage, speed, armour and characteristics) share one entry.
/// </summary>
public static class DesignLibrary
{
    public static IReadOnlyList<NationDesign> Designs(NationState nation)
    {
        var result = new List<NationDesign>();
        var index = new Dictionary<object, int>();
        foreach (var ship in nation.Fleet.Where(s => !s.IsSunk).Concat(nation.Shipyard.Select(o => o.Ship)))
        {
            if (ship.Blueprint is not { } design) continue;
            var key = (design.HullPartName, design.TargetDisplacementTons, design.DesignSpeedKnots, design.Armor,
                design.OperatingRange, design.Survivability, design.Quarters);
            bool obsolete = nation.ObsoleteDesigns.Contains(design.Name, StringComparer.Ordinal);
            if (index.TryGetValue(key, out int at))
                result[at] = result[at] with { Ships = result[at].Ships + 1, Obsolete = result[at].Obsolete || obsolete };
            else
            {
                index[key] = result.Count;
                result.Add(new NationDesign(design, ship.ShipClass, 1) { Obsolete = obsolete });
            }
        }
        return result;
    }
}
