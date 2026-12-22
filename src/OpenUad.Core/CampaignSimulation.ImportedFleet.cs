using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;

namespace OpenUad.Core;

/// <summary>One nation's forces present in an imported region and its war-score flag against the player.</summary>
public sealed record ImportedRegionForce(string NationId, string NationName, int Ships, float Tonnage, float Power,
    bool IsPlayer, bool AtWarWithPlayer, float PlayerWarScore, float EnemyWarScore);

/// <summary>Region/area summary for an imported campaign chart: forces, port count, province count and VP flags.</summary>
public sealed record ImportedRegionSummary(string PlaceId, string Name, int Ports, int Provinces,
    IReadOnlyList<ImportedRegionForce> Forces, IReadOnlyList<string> Flags);

public sealed partial class CampaignSimulation
{
    private static bool ImportedBoundary(CampaignSimulation sim) =>
        sim.IsAtTurnBoundary && !sim.HasPendingFleetBattle && sim.PendingWartimeEncounter is null;

    private static CampaignWorldPoint? ImportedCurrentPosition(SavedTaskForce force) =>
        force.Path.Count > 0 && force.PathIndex >= 0 && force.PathIndex < force.Path.Count
            ? force.Path[force.PathIndex]
            : force.Position;

    private static FleetShip? ImportedVessel(NationState? nation, string vesselId) =>
        nation?.Fleet.FirstOrDefault(s => s.ImportedState?.VesselId == vesselId);

    private string UniqueImportedTaskForceId(string stem)
    {
        string id = stem;
        for (int n = 2; ImportedTaskForces.Any(f => f.Id == id); n++) id = $"{stem}-{n}";
        return id;
    }

    /// <summary>Splits selected vessels of an imported task force into a new stationary force at its current position.</summary>
    public bool TrySplitImportedTaskForce(string forceId, IEnumerable<string> vesselIds, out string? newForceId, out string? problem)
    {
        newForceId = null;
        problem = null;
        if (!ImportedBoundary(this)) { problem = "Finish the turn first."; return false; }
        int index = Array.FindIndex(ImportedTaskForces.ToArray(), f => f.Id == forceId);
        if (index < 0) { problem = "Unknown task force."; return false; }
        var force = ImportedTaskForces[index];
        var moving = vesselIds.Distinct(StringComparer.Ordinal).Where(force.VesselIds.Contains).ToList();
        if (moving.Count == 0) { problem = "Choose at least one ship."; return false; }
        if (moving.Count >= force.VesselIds.Count) { problem = "Leave at least one ship in the original task force."; return false; }
        var remaining = force.VesselIds.Where(id => !moving.Contains(id)).ToArray();
        var updated = force with { VesselIds = remaining };
        var point = ImportedCurrentPosition(force);
        newForceId = UniqueImportedTaskForceId($"{force.Id}-tf");
        var created = new SavedTaskForce(newForceId, force.Nation, moving.ToArray(), force.OriginPort, null, force.OriginPort,
            0, point, Array.Empty<CampaignWorldPoint>(), Array.Empty<CampaignWorldPoint>())
        {
            RepairPriority = force.RepairPriority,
        };
        var list = ImportedTaskForces.ToList();
        list[index] = updated;
        list.Add(created);
        ImportedTaskForces = list.ToArray();
        SetImportedTaskForceRoleIndex(created, out _);
        return true;
    }

    private void SetImportedTaskForceRoleIndex(SavedTaskForce force, out int role)
    {
        role = 0;
        foreach (var nation in Nations)
        {
            var ship = ImportedVessel(nation, force.VesselIds.FirstOrDefault() ?? "");
            if (ship?.ImportedState?.Role is int r) { role = r; break; }
        }
    }

    /// <summary>Merges one imported force into another of the same nation at the same chart position.</summary>
    public bool TryMergeImportedTaskForces(string sourceId, string targetId, out string? problem)
    {
        problem = null;
        if (!ImportedBoundary(this)) { problem = "Finish the turn first."; return false; }
        var source = ImportedTaskForces.FirstOrDefault(f => f.Id == sourceId);
        var target = ImportedTaskForces.FirstOrDefault(f => f.Id == targetId);
        if (source is null || target is null || sourceId == targetId) { problem = "Unknown task force."; return false; }
        if (source.Nation != target.Nation) { problem = "Task forces must belong to the same nation."; return false; }
        var sourcePos = ImportedCurrentPosition(source);
        var targetPos = ImportedCurrentPosition(target);
        if (sourcePos is not null && targetPos is not null &&
            (MathF.Abs(sourcePos.X - targetPos.X) > 2f || MathF.Abs(sourcePos.Z - targetPos.Z) > 2f))
        {
            problem = "Task forces must be at the same chart position.";
            return false;
        }
        var merged = target.VesselIds.Concat(source.VesselIds).Distinct(StringComparer.Ordinal).ToArray();
        var list = ImportedTaskForces.ToList();
        int ti = list.FindIndex(f => f.Id == targetId);
        list[ti] = target with { VesselIds = merged };
        list.RemoveAll(f => f.Id == sourceId);
        ImportedTaskForces = list.ToArray();
        return true;
    }

    /// <summary>Moves selected ships from one imported task force to another of the same nation.</summary>
    public bool TryMoveImportedShips(string fromForceId, string toForceId, IEnumerable<string> vesselIds, out string? problem)
    {
        problem = null;
        if (!ImportedBoundary(this)) { problem = "Finish the turn first."; return false; }
        var sourceForce = ImportedTaskForces.FirstOrDefault(f => f.Id == fromForceId);
        var targetForce = ImportedTaskForces.FirstOrDefault(f => f.Id == toForceId);
        if (sourceForce is null || targetForce is null || fromForceId == toForceId) { problem = "Unknown task force."; return false; }
        if (sourceForce.Nation != targetForce.Nation) { problem = "Task forces must belong to the same nation."; return false; }
        var moving = vesselIds.Distinct(StringComparer.Ordinal).Where(sourceForce.VesselIds.Contains).ToList();
        if (moving.Count == 0) { problem = "Choose at least one ship."; return false; }
        var list = ImportedTaskForces.ToList();
        int fi = list.FindIndex(f => f.Id == fromForceId);
        int ti = list.FindIndex(f => f.Id == toForceId);
        var remaining = sourceForce.VesselIds.Where(id => !moving.Contains(id)).ToArray();
        list[ti] = targetForce with { VesselIds = targetForce.VesselIds.Concat(moving).Distinct(StringComparer.Ordinal).ToArray() };
        if (remaining.Length == 0) list.RemoveAt(fi);
        else list[fi] = sourceForce with { VesselIds = remaining };
        ImportedTaskForces = list.ToArray();
        return true;
    }

    /// <summary>Ships currently lying in a port, by tonnage against its effective capacity.</summary>
    public float ImportedPortOccupancy(string portId)
    {
        float total = 0f;
        foreach (var nation in Nations)
            foreach (var ship in nation.Fleet)
            {
                if (ship.IsSunk || ship.ImportedState is not { } state) continue;
                if (!string.Equals(state.Port, portId, StringComparison.Ordinal)) continue;
                if (state.Status == SavedVesselStatus.AtSea) continue;
                total += ship.Spec.Tonnage;
            }
        return total;
    }

    /// <summary>Sends selected imported task-force ships into a port, enforcing the port's tonnage capacity when known.</summary>
    public bool TryMoveImportedShipsToPort(string forceId, string portId, IEnumerable<string> vesselIds, out string? problem)
    {
        problem = null;
        if (!ImportedBoundary(this)) { problem = "Finish the turn first."; return false; }
        var force = ImportedTaskForces.FirstOrDefault(f => f.Id == forceId);
        if (force is null) { problem = "Unknown task force."; return false; }
        var port = ImportedPorts.FirstOrDefault(p => p.Id == portId);
        if (port is null) { problem = "Unknown port."; return false; }
        var moving = vesselIds.Distinct(StringComparer.Ordinal).Where(force.VesselIds.Contains).ToList();
        if (moving.Count == 0) { problem = "Choose at least one ship."; return false; }
        var nation = Nations.FirstOrDefault(n => n.Id == force.Nation);
        if (nation is null) { problem = "Unknown nation."; return false; }
        float movedTons = moving.Sum(id => ImportedVessel(nation, id)?.Spec.Tonnage ?? 0f);
        if (port.EffectiveCapacity is int capacity && capacity > 0)
        {
            float occupied = ImportedPortOccupancy(portId);
            if (occupied + movedTons > capacity)
            {
                problem = $"Port capacity exceeded ({occupied + movedTons:N0} / {capacity:N0} t).";
                return false;
            }
        }
        foreach (string id in moving)
        {
            var ship = ImportedVessel(nation, id);
            if (ship?.ImportedState is not { } state) continue;
            int index = nation.Fleet.FindIndex(s => ReferenceEquals(s, ship));
            if (index >= 0)
                nation.Fleet[index] = ship with
                {
                    ImportedState = state with
                    {
                        Status = SavedVesselStatus.InPort, Port = port.Id,
                        Location = port.SeaAreaId ?? state.Location, TaskForceId = Guid.Empty.ToString(),
                    },
                };
        }
        var remaining = force.VesselIds.Where(id => !moving.Contains(id)).ToArray();
        var list = ImportedTaskForces.ToList();
        int fi = list.FindIndex(f => f.Id == forceId);
        if (remaining.Length == 0) list.RemoveAt(fi); else list[fi] = force with { VesselIds = remaining };
        ImportedTaskForces = list.ToArray();
        return true;
    }

    /// <summary>Forms a new imported task force from ships lying in a port.</summary>
    public bool TryCreateImportedTaskForceFromPort(string portId, IEnumerable<string> vesselIds, out SavedTaskForce? created, out string? problem)
    {
        created = null;
        problem = null;
        if (!ImportedBoundary(this)) { problem = "Finish the turn first."; return false; }
        var port = ImportedPorts.FirstOrDefault(p => p.Id == portId);
        if (port is null) { problem = "Unknown port."; return false; }
        var wanted = vesselIds.Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0) { problem = "Choose at least one ship."; return false; }
        NationState? nation = null; var ships = new List<(NationState Nation, int Index, FleetShip Ship, SavedVesselState State)>();
        foreach (var candidate in Nations)
            foreach (string id in wanted)
            {
                var ship = ImportedVessel(candidate, id);
                if (ship?.ImportedState is not { } state || state.Status != SavedVesselStatus.InPort ||
                    !string.Equals(state.Port, portId, StringComparison.Ordinal)) continue;
                if (nation is not null && nation.Id != candidate.Id) { problem = "Choose ships of one nation."; return false; }
                nation = candidate;
                ships.Add((candidate, candidate.Fleet.FindIndex(s => ReferenceEquals(s, ship)), ship, state));
            }
        if (nation is null || ships.Count == 0) { problem = "No matching ships are in that port."; return false; }
        string forceId = UniqueImportedTaskForceId($"import-tf-{portId}-{CurrentTurn}");
        var seaArea = port.SeaAreaId ?? ImportedSeaAreas.FirstOrDefault(a => a.ProvinceIds.Contains(port.ProvinceId ?? ""))?.Id;
        var centre = ImportedSeaAreas.FirstOrDefault(a => a.Id == seaArea)?.VirtualCenter;
        created = new SavedTaskForce(forceId, nation.Id, ships.Select(s => s.Ship.ImportedState!.VesselId!).ToArray(),
            seaArea, null, port.Id, 0, centre, Array.Empty<CampaignWorldPoint>(), Array.Empty<CampaignWorldPoint>());
        foreach (var entry in ships)
            nation.Fleet[entry.Index] = entry.Ship with
            {
                ImportedState = entry.State with
                {
                    Status = SavedVesselStatus.AtSea, TaskForceId = forceId, Location = seaArea ?? entry.State.Location,
                },
            };
        ImportedTaskForces = ImportedTaskForces.Append(created).ToArray();
        return true;
    }

    /// <summary>Sets the campaign role of every ship in an imported task force.</summary>
    public bool TrySetImportedTaskForceRole(string forceId, int role, out string? problem)
    {
        problem = null;
        if (!ImportedBoundary(this)) { problem = "Finish the turn first."; return false; }
        if (role is < 0 or > 5) { problem = "Unknown role."; return false; }
        var force = ImportedTaskForces.FirstOrDefault(f => f.Id == forceId);
        if (force is null) { problem = "Unknown task force."; return false; }
        var nation = Nations.FirstOrDefault(n => n.Id == force.Nation);
        if (nation is null) { problem = "Unknown nation."; return false; }
        foreach (string id in force.VesselIds)
        {
            var ship = ImportedVessel(nation, id);
            if (ship?.ImportedState is not { } state) continue;
            int index = nation.Fleet.FindIndex(s => ReferenceEquals(s, ship));
            if (index >= 0) nation.Fleet[index] = ship with { ImportedState = state with { Role = role } };
        }
        var list = ImportedTaskForces.ToList();
        int fi = list.FindIndex(f => f.Id == forceId);
        list[fi] = force with { RepairPriority = force.RepairPriority };
        ImportedTaskForces = list.ToArray();
        return true;
    }

    /// <summary>Sets the repair priority of an imported task force.</summary>
    public bool TrySetImportedTaskForceRepairPriority(string forceId, int priority, out string? problem)
    {
        problem = null;
        if (!ImportedBoundary(this)) { problem = "Finish the turn first."; return false; }
        if (priority is < 0 or > 3) { problem = "Unknown repair priority."; return false; }
        var force = ImportedTaskForces.FirstOrDefault(f => f.Id == forceId);
        if (force is null) { problem = "Unknown task force."; return false; }
        var list = ImportedTaskForces.ToList();
        int fi = list.FindIndex(f => f.Id == forceId);
        list[fi] = force with { RepairPriority = priority };
        ImportedTaskForces = list.ToArray();
        return true;
    }

    /// <summary>Marks a port as a favourite (as the game's port popup does).</summary>
    public bool SetImportedPortFavorite(string portId, bool favorite, out string? problem)
    {
        problem = null;
        int index = ImportedPorts.ToList().FindIndex(p => p.Id == portId);
        if (index < 0) { problem = "Unknown port."; return false; }
        var list = ImportedPorts.ToList();
        list[index] = list[index] with { IsFavorite = favorite };
        ImportedPorts = list.ToArray();
        return true;
    }

    /// <summary>Region/area forces and VP flags for the imported campaign map information panel.</summary>
    public ImportedRegionSummary ImportedRegion(string placeId)
    {
        var port = ImportedPorts.FirstOrDefault(p => p.Id == placeId);
        string? seaAreaId = port?.SeaAreaId ?? ImportedSeaAreas.FirstOrDefault(a => a.ProvinceIds.Contains(port?.ProvinceId ?? ""))?.Id;
        string? areaId = port is null ? placeId : seaAreaId;
        var area = ImportedSeaAreas.FirstOrDefault(a => a.Id == areaId);
        string name = port?.Id ?? area?.Id ?? placeId;
        int ports = port is not null ? 1 : ImportedPorts.Count(p => p.SeaAreaId == areaId ||
            (p.SeaAreaId is null && area is not null && p.ProvinceId is not null && area.ProvinceIds.Contains(p.ProvinceId)));
        int provinces = area?.ProvinceIds.Count ?? (port?.ProvinceId is not null ? 1 : 0);
        var player = Nations.FirstOrDefault(n => n.IsHuman);
        var byNation = new Dictionary<string, (int Ships, float Tonnage, float Power)>(StringComparer.Ordinal);
        foreach (var force in ImportedTaskForces)
        {
            bool matches = force.OriginPort == placeId || force.Origin == placeId || force.Destination == placeId ||
                (port is not null && force.OriginPort == port.Id) ||
                (areaId is not null && (force.Origin == areaId || force.Destination == areaId ||
                    ImportedPorts.FirstOrDefault(p => p.Id == force.OriginPort)?.SeaAreaId == areaId));
            if (!matches) continue;
            var nation = Nations.FirstOrDefault(n => n.Id == force.Nation);
            float tonnage = force.VesselIds.Sum(id => ImportedVessel(nation, id)?.Spec.Tonnage ?? 0f);
            float power = force.VesselIds.Sum(id => ImportedVessel(nation, id) is { } ship ? ShipPower(ship) : 0f);
            var current = byNation.GetValueOrDefault(force.Nation);
            byNation[force.Nation] = (current.Ships + force.VesselIds.Count, current.Tonnage + tonnage, current.Power + power);
        }
        // Ships lying in the selected port count as a static force of their owner nation.
        if (port is not null)
            foreach (var nation in Nations)
                foreach (var ship in nation.Fleet)
                {
                    if (ship.IsSunk || ship.ImportedState is not { } state || state.Port != port.Id ||
                        state.Status == SavedVesselStatus.AtSea) continue;
                    var current = byNation.GetValueOrDefault(nation.Id);
                    byNation[nation.Id] = (current.Ships + 1, current.Tonnage + ship.Spec.Tonnage, current.Power + ShipPower(ship));
                }
        var forces = new List<ImportedRegionForce>();
        var flags = new List<string>();
        foreach (var (nationId, totals) in byNation.OrderByDescending(kv => kv.Value.Tonnage))
        {
            var nation = Nations.FirstOrDefault(n => n.Id == nationId);
            var relation = player is null || player.Id == nationId ? null : FindRelation(player.Id, nationId);
            bool atWar = relation?.AtWar == true;
            float playerVp = relation is null ? 0f : relation.NationA == player?.Id ? relation.VictoryPointsA : relation.VictoryPointsB;
            float enemyVp = relation is null ? 0f : relation.NationA == player?.Id ? relation.VictoryPointsB : relation.VictoryPointsA;
            var entry = new ImportedRegionForce(nationId, nation?.DisplayName ?? nationId, totals.Ships, totals.Tonnage, totals.Power,
                nation?.IsHuman == true, atWar, playerVp, enemyVp);
            forces.Add(entry);
            flags.Add($"{(atWar ? "At war" : "VP flag")} - {entry.NationName}: {entry.Ships} ships, {entry.Tonnage:N0} t" +
                (atWar ? $", war score {playerVp:F0} vs {enemyVp:F0}" : ""));
        }
        if (forces.Count == 0) flags.Add("No forces in this region.");
        return new ImportedRegionSummary(placeId, name, ports, provinces, forces, flags);
    }
}
