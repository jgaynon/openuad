using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Data;

namespace OpenUad.Core.ShipDesign;

/// <summary>
/// Which hulls and parts a nation's researched technologies unlock, read from the technologies table's
/// <c>unlock(...)</c>, <c>unlockpart(...)</c> and <c>component</c> columns. When a data set has no unlock effects
/// at all (synthetic tests), every hull and part is allowed.
/// </summary>
public sealed class DesignUnlocks
{
    private readonly Dictionary<string, HashSet<string>> _hullUnlocksByTech = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _partUnlocksByTech = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _componentTechByPart = new(StringComparer.OrdinalIgnoreCase);

    public bool HasHullUnlocks => _hullUnlocksByTech.Count > 0;
    public bool HasPartUnlocks => _partUnlocksByTech.Count > 0 || _componentTechByPart.Count > 0;
    public bool HasSubmarineUnlocks => _hullUnlocksByTech.Values.Any(set => set.Any(name => name.StartsWith("sub_", StringComparison.OrdinalIgnoreCase)));

    public static DesignUnlocks FromGameData(LoadedGameData data)
    {
        var result = new DesignUnlocks();
        if (data.GetTable("technologies") is not { } table) return result;
        foreach (string id in table.Order)
        {
            var row = table.Rows[id];
            string raw = row.GetValueOrDefault("effect", "");
            var parsed = PartParams.Parse(raw);
            foreach (string[] args in parsed.Calls("unlock"))
            {
                if (args.Length == 0) continue;
                if (!result._hullUnlocksByTech.TryGetValue(id, out var set))
                    result._hullUnlocksByTech[id] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string name in args) if (name.Length > 0) set.Add(name.Trim());
            }
            foreach (string[] args in parsed.Calls("unlockpart"))
            {
                if (args.Length == 0) continue;
                if (!result._partUnlocksByTech.TryGetValue(id, out var set))
                    result._partUnlocksByTech[id] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string name in args) if (name.Length > 0) set.Add(name.Trim());
            }
            string component = row.GetValueOrDefault("component", "").Trim();
            if (component.Length > 0) result._componentTechByPart[component] = id;
        }
        return result;
    }

    public bool IsHullUnlocked(NationState nation, string hullPartName)
    {
        if (!HasHullUnlocks || string.IsNullOrWhiteSpace(hullPartName)) return true;
        foreach (var tech in nation.Technologies)
        {
            if (!tech.IsResearched) continue;
            if (_hullUnlocksByTech.TryGetValue(tech.Id, out var set) && set.Contains(hullPartName)) return true;
        }
        return false;
    }

    /// <summary>Whether a submarine class has been unlocked by research, using the same unlock(...) effects as hulls.</summary>
    public bool IsSubmarineUnlocked(NationState nation, string submarineId)
    {
        if (!HasSubmarineUnlocks || string.IsNullOrWhiteSpace(submarineId)) return true;
        foreach (var tech in nation.Technologies)
        {
            if (!tech.IsResearched) continue;
            if (_hullUnlocksByTech.TryGetValue(tech.Id, out var set) && set.Contains(submarineId)) return true;
        }
        return false;
    }

    /// <summary>True when some technology names this part (directly or through a component); otherwise it is never locked.</summary>
    public bool IsLockedPart(string partName)
    {
        if (string.IsNullOrWhiteSpace(partName)) return false;
        if (_componentTechByPart.ContainsKey(partName)) return true;
        foreach (var set in _partUnlocksByTech.Values)
            if (set.Contains(partName)) return true;
        return false;
    }

    public bool IsPartUnlocked(NationState nation, string partName)
    {
        if (!HasPartUnlocks || string.IsNullOrWhiteSpace(partName)) return true;
        bool anyData = false;
        foreach (var tech in nation.Technologies)
        {
            bool namedByUnlock = _partUnlocksByTech.TryGetValue(tech.Id, out var set) && set.Contains(partName);
            bool namedByComponent = _componentTechByPart.TryGetValue(partName, out var componentTech);
            if (!namedByUnlock && !namedByComponent) continue;
            anyData = true;
            if (!tech.IsResearched) continue;
            if (namedByUnlock) return true;
            if (namedByComponent && string.Equals(tech.Id, componentTech, StringComparison.Ordinal)) return true;
        }
        // A part no technology mentions (towers, funnels, generic mounts) is not gated by unlock lists.
        return !anyData;
    }

    /// <summary>The design technology a nation's researched technologies grant, with the chosen components counted.</summary>
    public static DesignTech TechForNation(LoadedGameData data, NationState nation, IEnumerable<string> components)
    {
        var ids = nation.Technologies.Where(t => t.IsResearched).Select(t => t.Id).ToArray();
        return DesignTech.FromTechnologies(data, ids, components);
    }
}
