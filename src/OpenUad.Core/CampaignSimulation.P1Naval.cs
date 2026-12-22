using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    private IReadOnlyList<SubmarineClassSpec> _submarineClasses = Array.Empty<SubmarineClassSpec>();
    public IReadOnlyList<SubmarineClassSpec> SubmarineClasses => _submarineClasses;
    public List<MinefieldState> Minefields { get; } = new();
    public List<BlockadeState> Blockades { get; } = new();
    public List<CanalState> Canals { get; } = new();
    public List<TaskForceState> TaskForces { get; } = new();

    /// <summary>Loads submarine classes and canals from the game's tables, keeping any existing canal opening state.</summary>
    public void ConfigureGameData(LoadedGameData data)
    {
        _submarineClasses = P1Catalogs.Submarines(data);
        var specs = P1Catalogs.Canals(data);
        if (specs.Count == 0) return;
        var existing = Canals.ToDictionary(c => c.Id, StringComparer.Ordinal);
        Canals.Clear();
        foreach (var spec in specs)
        {
            if (existing.TryGetValue(spec.Id, out var old))
            {
                old.Name = spec.Name;
                old.ProvinceId = spec.ProvinceId;
                old.AvailabilityYear = spec.AvailabilityYear;
                Canals.Add(old);
            }
            else
            {
                Canals.Add(new CanalState
                {
                    Id = spec.Id, Name = spec.Name, ProvinceId = spec.ProvinceId,
                    AvailabilityYear = spec.AvailabilityYear, Longitude = spec.Longitude, Latitude = spec.Latitude,
                    Open = CurrentDate.Year >= spec.AvailabilityYear,
                });
            }
        }
    }

    public SubmarineClassSpec? SubmarineClass(string? classId) =>
        classId is null ? null : _submarineClasses.FirstOrDefault(c => string.Equals(c.Id, classId, StringComparison.Ordinal));

    public bool IsSubmarineUnlocked(NationState nation, string classId) =>
        _designUnlocks?.IsSubmarineUnlocked(nation, classId) ?? true;

    public IReadOnlyList<SubmarineClassSpec> AvailableSubmarineClasses(NationState nation) =>
        _submarineClasses.Where(spec =>
            (spec.Countries.Count == 0 || spec.Countries.Contains(nation.Id)) &&
            IsSubmarineUnlocked(nation, spec.Id)).ToArray();

    public static int SubmarineBuildMonths(SubmarineClassSpec spec) =>
        Math.Clamp((int)MathF.Ceiling(MathF.Max(1f, spec.Displacement) / 250f), 1, 36);

    public static string SubmarineRoleName(int role) => role switch
    {
        0 => "Defend", 1 => "Restricted", _ => "Unrestricted",
    };

    public bool CanOrderSubmarine(NationState nation, string classId, out string? problem)
    {
        problem = null;
        if (!IsAtTurnBoundary) { problem = "Finish the turn first."; return false; }
        if (!Nations.Contains(nation)) { problem = "Unknown nation."; return false; }
        var spec = SubmarineClass(classId);
        if (spec is null) { problem = "Unknown submarine class."; return false; }
        if (spec.Countries.Count > 0 && !spec.Countries.Contains(nation.Id)) { problem = "That class is not built by your nation."; return false; }
        if (!IsSubmarineUnlocked(nation, classId)) { problem = "That submarine class has not been researched."; return false; }
        if (!double.IsFinite(nation.Cash) || nation.Cash < spec.Cost) { problem = "Not enough cash for the submarine."; return false; }
        return true;
    }

    /// <summary>Orders one submarine for the player's nation.</summary>
    public bool TryOrderSubmarine(NationState nation, string classId, out string? problem)
    {
        if (!CanOrderSubmarine(nation, classId, out problem)) return false;
        if (!nation.IsHuman) { problem = "Only the player's submarine orders are placed here."; return false; }
        return OrderSubmarineCore(nation, classId, out problem);
    }

    /// <summary>Orders one submarine for any nation (also used by tests and AI hooks).</summary>
    public bool TryOrderSubmarineFor(NationState nation, string classId, out string? problem)
    {
        if (!CanOrderSubmarine(nation, classId, out problem)) return false;
        return OrderSubmarineCore(nation, classId, out problem);
    }

    private bool OrderSubmarineCore(NationState nation, string classId, out string? problem)
    {
        problem = null;
        var spec = SubmarineClass(classId)!;
        string name = spec.Name;
        for (int n = 2; Nation(nation.Id)!.Submarines.Any(s => s.Name == name) ||
             nation.SubmarineQueue.Any(o => o.Name == name); n++) name = $"{spec.Name} {n}";
        int months = SubmarineBuildMonths(spec);
        nation.SubmarineQueue.Add(new SubmarineOrder(classId, name, spec.Cost, months));
        nation.Cash -= spec.Cost;
        Report("Fleet", $"{nation.DisplayName} ordered submarine {name} ({months} months).");
        return true;
    }

    public bool CancelSubmarineOrder(NationState nation, int index, out double refund)
    {
        refund = 0d;
        if (!IsAtTurnBoundary || !Nations.Contains(nation) || !nation.IsHuman ||
            index < 0 || index >= nation.SubmarineQueue.Count) return false;
        var order = nation.SubmarineQueue[index];
        refund = order.PaidCost * Math.Clamp(Params.GetFloat("shipyard_cancel_refund", 0.5f), 0f, 1f);
        nation.Cash += refund;
        nation.SubmarineQueue.RemoveAt(index);
        return true;
    }

    public bool CancelSubmarineOrderByName(NationState nation, string name, out double refund)
    {
        refund = 0d;
        int index = nation.SubmarineQueue.FindIndex(o => string.Equals(o.Name, name, StringComparison.Ordinal));
        return index >= 0 && CancelSubmarineOrder(nation, index, out refund);
    }

    public bool SetSubmarineRole(NationState nation, string name, int role, out string? problem)
    {
        problem = null;
        if (!IsAtTurnBoundary || !Nations.Contains(nation) || !nation.IsHuman) { problem = "Wait for the turn boundary."; return false; }
        if (role is < 0 or > 2) { problem = "Unknown submarine role."; return false; }
        int index = nation.Submarines.FindIndex(s => s.Name == name);
        if (index < 0) { problem = "Unknown submarine."; return false; }
        nation.Submarines[index] = nation.Submarines[index] with { Role = role };
        return true;
    }

    public bool SetSubmarineMothballed(NationState nation, string name, bool mothballed, out string? problem)
    {
        problem = null;
        if (!IsAtTurnBoundary || !Nations.Contains(nation) || !nation.IsHuman) { problem = "Wait for the turn boundary."; return false; }
        int index = nation.Submarines.FindIndex(s => s.Name == name);
        if (index < 0) { problem = "Unknown submarine."; return false; }
        nation.Submarines[index] = nation.Submarines[index] with { Mothballed = mothballed };
        return true;
    }

    public bool ScrapSubmarine(NationState nation, string name, out float refund, out string? problem)
    {
        refund = 0f;
        problem = null;
        if (!IsAtTurnBoundary || !Nations.Contains(nation) || !nation.IsHuman) { problem = "Wait for the turn boundary."; return false; }
        int index = nation.Submarines.FindIndex(s => s.Name == name);
        if (index < 0) { problem = "Unknown submarine."; return false; }
        var sub = nation.Submarines[index];
        var spec = SubmarineClass(sub.ClassId);
        float rate = Math.Clamp(Params.GetFloat("scrap_income_rate", 0.05f), 0f, 1f);
        refund = (spec?.Cost ?? (float)sub.Upkeep * 20f) * rate;
        nation.Cash += refund;
        nation.Submarines.RemoveAt(index);
        Report("Fleet", $"{nation.DisplayName} scrapped submarine {name} for ${refund:N0}.");
        return true;
    }

    private void AdvanceSubmarineOrders(NationState nation)
    {
        if (nation.SubmarineQueue.Count == 0) return;
        var order = nation.SubmarineQueue[0];
        if (nation.IsBlockaded)
        {
            float stallChance = Math.Clamp(Params.GetFloat("blockade_submarine_stall_chance", 0.25f), 0f, 1f);
            if (stallChance > 0f)
            {
                var random = new BattleRandom(AiPersonality.Mix(
                    $"blockade-submarine/{nation.Id}/{order.Name}/{CurrentTurn}", RandomSeed));
                if (random.NextFloat() < stallChance)
                {
                    Report("Blockade", $"{nation.DisplayName}'s submarine {order.Name} construction stalled by the blockade.");
                    return;
                }
            }
        }
        if (order.MonthsRemaining > 1)
        {
            nation.SubmarineQueue[0] = order with { MonthsRemaining = order.MonthsRemaining - 1 };
            return;
        }
        nation.SubmarineQueue.RemoveAt(0);
        var spec = SubmarineClass(order.ClassId);
        double upkeep = spec is null ? 0d : Params.GetFloat("ship_maintenance", 0.05f) * spec.Cost;
        EnsureTaskForce(nation.Id);
        var main = TaskForces.FirstOrDefault(t => t.NationId == nation.Id && t.IsMain)
            ?? TaskForces.FirstOrDefault(t => t.NationId == nation.Id);
        string home = main?.HomePortId ?? PrimaryLocation(nation);
        string? patrol = main?.PatrolAreaId ?? FleetTheatre?.Map.Places.FirstOrDefault(p => p.Kind == CampaignPlaceKind.SeaArea)?.Id;
        nation.Submarines.Add(new SubmarineState(order.Name, order.Name, order.ClassId, (int)SubmarineRole.Restricted, false, 1f, 100f, 0f, upkeep)
        {
            LocationId = home, HomePortId = home, PatrolAreaId = patrol,
        });
        nation.ShipsBuilt++;
        Report("Fleet", $"{nation.DisplayName} commissioned submarine {order.Name}.");
    }

    private bool IsShipActiveForMines(FleetShip ship)
    {
        if (ship.IsSunk || ship.Condition <= 0f || ship.Mothballed || ship.Refitting) return false;
        return ship.ImportedState is null or { Status: SavedVesselStatus.InPort or SavedVesselStatus.AtSea };
    }

    /// <summary>The mine-laying value of a surface ship, from its mines components and mine-laying technology.</summary>
    public float MinelayingValue(FleetShip ship)
    {
        float level = 0f;
        DesignTech? tech = null;
        if (ship.Blueprint is { } blueprint)
        {
            foreach (string component in blueprint.ComponentNames)
            {
                if (component.StartsWith("mines_", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(component["mines_".Length..], out int n)) level = Math.Max(level, n);
            }
            tech = blueprint.Tech;
        }
        else if (ship.ImportedDesignInputs?.Components.Values is { } importedComponents)
        {
            foreach (string component in importedComponents)
            {
                if (component.StartsWith("mines_", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(component["mines_".Length..], out int n)) level = Math.Max(level, n);
            }
        }
        if (level <= 0f) return 0f;
        float techBonus = tech?.Effects.GetValueOrDefault("minelaying") / 100f ?? 0f;
        return level * MathF.Max(0f, 1f + techBonus);
    }

    /// <summary>The minesweeping value of a surface ship, from its minesweep components and technology.</summary>
    public float MinesweepingValue(FleetShip ship)
    {
        float level = 0f;
        DesignTech? tech = null;
        if (ship.Blueprint is { } blueprint)
        {
            foreach (string component in blueprint.ComponentNames)
            {
                if (component.StartsWith("minesweep_", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(component["minesweep_".Length..], out int n)) level = Math.Max(level, n);
            }
            tech = blueprint.Tech;
        }
        else if (ship.ImportedDesignInputs?.Components.Values is { } importedComponents)
        {
            foreach (string component in importedComponents)
            {
                if (component.StartsWith("minesweep_", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(component["minesweep_".Length..], out int n)) level = Math.Max(level, n);
            }
        }
        if (level <= 0f) return 0f;
        float techBonus = (tech?.Effects.GetValueOrDefault("minesweeping") ?? 0f) / 100f;
        return level * 10f * MathF.Max(0f, 1f + techBonus) * (1f + Params.GetFloat("mine_sweepers_power_mod", 0.5f));
    }

    public float TaskForceMinesweeping(TaskForceState taskForce)
    {
        var nation = Nation(taskForce.NationId);
        if (nation is null) return 0f;
        return nation.Fleet.Where(s => !s.IsSunk && taskForce.ShipNames.Contains(s.Name))
            .Sum(MinesweepingValue);
    }

    private string PrimaryLocation(NationState nation)
    {
        EnsureTaskForce(nation.Id);
        var main = TaskForces.FirstOrDefault(t => t.NationId == nation.Id && t.IsMain)
            ?? TaskForces.FirstOrDefault(t => t.NationId == nation.Id);
        if (main?.LocationId is { Length: > 0 } location) return location;
        return FleetTheatre?.StationFor(nation.Id)?.LocationId ?? $"port-{nation.Id}";
    }

    private bool EnemyOf(string firstId, string secondId) =>
        FindRelation(firstId, secondId) is { AtWar: true };

    /// <summary>Submarine and mine warfare at the end of the month.</summary>
    private void AdvanceSubmarineWarfare()
    {
        EnsureTaskForces();
        EnsureSubmarineLocations();
        foreach (var nation in Nations)
        {
            if (nation.IsDisabled) continue;
            // Boats in port recover condition slowly.
            for (int i = 0; i < nation.Submarines.Count; i++)
            {
                var sub = nation.Submarines[i];
                if (sub.Mothballed || sub.Condition >= 1f || PrimaryLocation(nation) != (FleetTheatre?.StationFor(nation.Id)?.HomePortId ?? $"port-{nation.Id}")) continue;
                nation.Submarines[i] = sub with { Condition = MathF.Min(1f, sub.Condition + 0.05f) };
            }
            if (!Relations.Any(r => r.AtWar && (r.NationA == nation.Id || r.NationB == nation.Id))) continue;
            foreach (var sub in nation.Submarines.ToArray())
            {
                if (sub.Mothballed || sub.Condition <= 0f) continue;
                if (SubmarineBattles.Any(b => b.Active && b.AttackerNationId == nation.Id && b.SubmarineName == sub.Name)) continue;
                var spec = SubmarineClass(sub.ClassId);
                if (spec is null) continue;
                foreach (var enemy in Nations.Where(n => !n.IsDisabled && n.Id != nation.Id && EnemyOf(nation.Id, n.Id)).ToArray())
                {
                    var relation = FindRelation(nation.Id, enemy.Id);
                    if (relation is not { AtWar: true }) continue;
                    bool playerIsA = relation.NationA == nation.Id;
                    bool attackingRole = sub.SubRole != SubmarineRole.Defend;
                    if (attackingRole)
                    {
                        float multiplier = sub.SubRole == SubmarineRole.Unrestricted
                            ? Params.GetFloat("sub_unrestricted_raidingPower_multiplier", 2f)
                            : Params.GetFloat("sub_defend_raidingPower_multiplier", 0.75f);
                        float locationFactor = 1f;
                        if (FleetTheatre is { } theatre && sub.LocationId is { } boatLocation)
                        {
                            if (sub.InTransit || (sub.Route?.Count ?? 0) > 0) locationFactor = 0.5f;
                            else if (theatre.Map.FindPlace(boatLocation) is { Kind: CampaignPlaceKind.SeaArea })
                                locationFactor = sub.PatrolAreaId == boatLocation ? 1.25f : 0.75f;
                            else locationFactor = 0.1f;
                        }
                        float raid = spec.RaidingPower / 50_000_000f * multiplier * locationFactor;
                        if (raid > 0f)
                        {
                            float before = enemy.TransportCapacity;
                            enemy.TransportCapacity = MathF.Max(0f, enemy.TransportCapacity - raid * 10f);
                            float vp = spec.RaidingPower / 2_000_000f * multiplier * locationFactor;
                            if (playerIsA) relation.VictoryPointsA += vp; else relation.VictoryPointsB += vp;
                            Report("Submarines", $"{nation.DisplayName}'s {sub.Name} raided {enemy.DisplayName} shipping " +
                                $"(-{MathF.Max(0f, before - enemy.TransportCapacity):F1}% transport capacity, +{vp:F1} war score).");
                        }
                    }
                    // Detection and escort combat.
                    float asw = enemy.Fleet.Where(IsDeployable).Sum(s =>
                        s.ShipClass.Equals("dd", StringComparison.OrdinalIgnoreCase) || s.ShipClass.Equals("tb", StringComparison.OrdinalIgnoreCase)
                            ? 1f : 0.15f);
                    float detectChance = Math.Clamp((0.05f + asw * 0.08f) / (1f + spec.Stealth * 0.5f), 0f, 0.75f);
                    if (detectChance <= 0f) continue;
                    var random = new BattleRandom(AiPersonality.Mix($"subwar/{nation.Id}/{enemy.Id}/{sub.Name}/{CurrentTurn}", RandomSeed));
                    if (random.NextFloat() >= detectChance) continue;
                    float survival = Math.Clamp(spec.HullStrength / (spec.HullStrength + asw * 12f + 1f), 0.15f, 0.9f);
                    var detectedType = PickSubmarineBattleType(nation, enemy, sub);
                    var encounterRecord = new SubmarineBattleState
                    {
                        AttackerNationId = nation.Id, DefenderNationId = enemy.Id, SubmarineName = sub.Name,
                        SubmarineClassId = sub.ClassId, LocationId = sub.LocationId ?? PrimaryLocation(enemy), Round = 1,
                        StartedTurn = CurrentTurn, SubmarineHull = MathF.Max(10f, spec.HullStrength * 10f),
                        EscortNames = enemy.Fleet.Where(IsDeployable).Take(4).Select(s => s.Name).ToList(),
                        EscortHull = enemy.Fleet.Where(IsDeployable).Take(4).Sum(s => 12f + s.Spec.Tonnage / 4000f),
                        Transports = 0, BattleTypeId = detectedType?.Id,
                        MissionTitle = detectedType is null ? "Submarine detected" : SubmarineBattleTitle(detectedType, true),
                        MissionText = detectedType is null ? "" : SubmarineBattleText(detectedType),
                    };
                    if (random.NextFloat() < survival)
                    {
                        int index = nation.Submarines.FindIndex(s => s.Name == sub.Name);
                        if (index >= 0) nation.Submarines[index] = sub with { Condition = MathF.Max(0f, sub.Condition - 0.25f) };
                        // The boat gets a shot at an escort before escaping.
                        var target = enemy.Fleet.Where(IsDeployable).OrderBy(s => s.Spec.Tonnage).LastOrDefault();
                        if (target is not null)
                        {
                            int targetIndex = enemy.Fleet.IndexOf(target);
                            float damage = Math.Clamp(spec.Attack * 0.04f, 0.02f, 0.3f);
                            if (targetIndex >= 0)
                                enemy.Fleet[targetIndex] = target with { Condition = MathF.Max(0f, target.Condition - damage) };
                            Report("Submarines", $"{sub.Name} was detected by {enemy.DisplayName} but escaped after damaging {target.Name}.");
                            encounterRecord.EscortHull = MathF.Max(0f, encounterRecord.EscortHull - 10f);
                            encounterRecord.Log.Add($"Detected by {enemy.DisplayName} escorts; escaped after damaging {target.Name}.");
                        }
                        encounterRecord.Active = false;
                        encounterRecord.Result = "Withdrawn";
                        SubmarineBattles.Add(encounterRecord);
                        if (SubmarineBattles.Count > 100) SubmarineBattles.RemoveAt(0);
                        break;
                    }
                    nation.Submarines.Remove(sub);
                    enemy.ShipsLost += 0;
                    float lossVp = spec.Attack * 5f;
                    if (playerIsA) { relation.VictoryPointsA -= lossVp; relation.VictoryPointsB += lossVp; }
                    else { relation.VictoryPointsB -= lossVp; relation.VictoryPointsA += lossVp; }
                    encounterRecord.Active = false;
                    encounterRecord.Result = "Defeat";
                    encounterRecord.Log.Add($"Detected and sunk by {enemy.DisplayName}'s escorts (+{lossVp:F0} enemy war score).");
                    SubmarineBattles.Add(encounterRecord);
                    if (SubmarineBattles.Count > 100) SubmarineBattles.RemoveAt(0);
                    Report("Submarines", $"{enemy.DisplayName}'s escorts sank {sub.Name} (+{lossVp:F0} war score).");
                    break;
                }
            }
        }
    }

    /// <summary>Lays new mines, sweeps enemy fields and damages ships sailing through fields.</summary>
    private void AdvanceMineWarfare()
    {
        EnsureTaskForces();
        float cap = MathF.Max(100f, Params.GetFloat("max_minefield_size", 2f) * 500f);
        // Lay fields.
        foreach (var nation in Nations)
        {
            if (nation.IsDisabled) continue;
            bool atWar = Relations.Any(r => r.AtWar && (r.NationA == nation.Id || r.NationB == nation.Id));
            if (!atWar) continue;
            foreach (var taskForce in TaskForcesOf(nation.Id))
            {
                float laying = nation.Fleet.Where(s => IsShipActiveForMines(s) && taskForce.ShipNames.Contains(s.Name))
                    .Sum(MinelayingValue) * 10f;
                if (laying > 0f) AddMinefield(nation.Id, taskForce.LocationId, laying, cap, submarineLaid: false);
            }
            foreach (var sub in nation.Submarines)
            {
                if (sub.Mothballed || sub.Condition <= 0f || sub.SubRole == SubmarineRole.Defend) continue;
                var spec = SubmarineClass(sub.ClassId);
                if (spec is null || spec.Mines <= 0f) continue;
                var enemy = Nations.FirstOrDefault(n => !n.IsDisabled && n.Id != nation.Id && EnemyOf(nation.Id, n.Id));
                if (enemy is null) continue;
                string location = PrimaryLocation(enemy);
                AddMinefield(nation.Id, location, spec.Mines * Params.GetFloat("submarine_minefield_modifier", 8f) * 0.5f, cap, submarineLaid: true);
            }
        }
        // Sweep and damage every force at a location (or within a field's radius) with hostile fields.
        foreach (var nation in Nations)
        {
            if (nation.IsDisabled) continue;
            foreach (var taskForce in TaskForcesOf(nation.Id).ToArray())
            {
                if (taskForce.LastMineCheckedTurn == CurrentTurn) continue;
                ApplyMinefieldsToTaskForce(nation, taskForce, taskForce.LocationId);
                taskForce.LastMineCheckedTurn = CurrentTurn;
            }
        }
        Minefields.RemoveAll(m => !m.Active || m.Strength <= 0.01f);
    }

    /// <summary>Fields that affect a location either exactly or within their radius on the campaign map.</summary>
    private bool MinefieldAffectsLocation(MinefieldState field, string locationId)
    {
        if (field.LocationId == locationId) return true;
        if (FleetTheatre is not { } theatre) return false;
        var place = theatre.Map.FindPlace(locationId);
        if (place is null) return false;
        if (field.Polygon.Count >= 3)
            return PointInPolygon(new ChartCoordinate(place.Longitude, place.Latitude), field.Polygon);
        if (field.RadiusKm <= 0f) return false;
        var center = theatre.Map.FindPlace(field.LocationId);
        if (center is null) return false;
        double dLat = (place.Latitude - center.Latitude) * 111.0;
        double dLon = (place.Longitude - center.Longitude) * 111.0 * Math.Cos(center.Latitude * Math.PI / 180.0);
        return Math.Sqrt(dLat * dLat + dLon * dLon) <= field.RadiusKm;
    }

    private void ApplyMinefieldsToTaskForce(NationState nation, TaskForceState taskForce, string locationId,
        string? fromLocationId = null)
    {
        var fields = Minefields.Where(m => m.Active && m.OwnerId != nation.Id && m.Strength > 0f &&
            EnemyOf(m.OwnerId, nation.Id) &&
            (MinefieldAffectsLocation(m, locationId) ||
             (fromLocationId is not null && (MinefieldAffectsLocation(m, fromLocationId) ||
                 MinefieldAffectsRouteLeg(m, fromLocationId, locationId))))).ToArray();
        if (fields.Length == 0) return;
        var ships = nation.Fleet.Where(s => IsShipActiveForMines(s) && taskForce.ShipNames.Contains(s.Name)).ToArray();
        if (ships.Length == 0) return;
        float sweep = ships.Sum(MinesweepingValue);
        if (sweep > 0f)
        {
            float perField = sweep / fields.Length;
            foreach (var field in fields)
            {
                float before = field.Strength;
                field.Strength = MathF.Max(0f, field.Strength - perField);
                if (field.Strength <= 0f) field.Active = false;
                if (before != field.Strength)
                    Report("Mines", $"{taskForce.Name} swept {before - field.Strength:F0} mines at {locationId}.");
            }
        }
        float prevention = Math.Clamp(ships.Count(s => MinesweepingValue(s) > 0f) * Params.GetFloat("mine_sweep_prevention", 0.2f), 0f, 0.85f);
        foreach (var field in fields.Where(f => f.Active && f.Strength > 0f))
        {
            foreach (var ship in ships)
            {
                float chance = Math.Clamp(field.Strength * Params.GetFloat("minefield_hit_spenting", 0.02f) / 100f *
                    (1f - prevention), 0f, 0.6f);
                if (chance <= 0f) continue;
                var random = new BattleRandom(AiPersonality.Mix($"mine/{field.Id}/{ship.Name}/{CurrentTurn}", RandomSeed));
                if (random.NextFloat() >= chance) continue;
                float damage = Math.Clamp(Params.GetFloat("minefield_dmg_factor_ships", 0.06f) * 2f, 0.01f, 0.5f);
                HitShipByMine(nation, ship, damage, locationId);
            }
        }
    }

    private void AddMinefield(string ownerId, string locationId, float strength, float cap, bool submarineLaid)
    {
        if (string.IsNullOrEmpty(locationId) || strength <= 0f) return;
        var field = Minefields.FirstOrDefault(m => m.Active && m.OwnerId == ownerId && m.LocationId == locationId && m.SubmarineLaid == submarineLaid);
        if (field is null)
        {
            field = new MinefieldState
            {
                OwnerId = ownerId, LocationId = locationId, CreatedTurn = CurrentTurn, SubmarineLaid = submarineLaid,
                RadiusKm = Params.GetFloat("sub_zone_radius_min", 10f),
            };
            Minefields.Add(field);
        }
        field.Strength = MathF.Min(cap, field.Strength + strength);
    }

    /// <summary>Lays or adds strength to a polygonal minefield area (lon/lat vertices in order).</summary>
    public MinefieldState? AddMinefieldPolygon(string ownerId, string locationId, IEnumerable<ChartCoordinate> polygon,
        float strength, bool submarineLaid = false)
    {
        var points = polygon?.Where(p => p is not null && p.Longitude is >= -180 and <= 180 && p.Latitude is >= -90 and <= 90)
            .ToList() ?? new List<ChartCoordinate>();
        if (points.Count < 3 || strength <= 0f) return null;
        float cap = MathF.Max(100f, Params.GetFloat("max_minefield_size", 2f) * 500f);
        string areaKey = string.Join(",", points.Select(p => $"{p.Longitude:F4},{p.Latitude:F4}"));
        var field = Minefields.FirstOrDefault(m => m.Active && m.OwnerId == ownerId && m.LocationId == locationId &&
            m.SubmarineLaid == submarineLaid && m.Polygon.Count >= 3 &&
            string.Equals(string.Join(",", m.Polygon.Select(p => $"{p.Longitude:F4},{p.Latitude:F4}")), areaKey, StringComparison.Ordinal));
        if (field is null)
        {
            field = new MinefieldState
            {
                OwnerId = ownerId, LocationId = locationId, CreatedTurn = CurrentTurn, SubmarineLaid = submarineLaid,
                RadiusKm = Params.GetFloat("sub_zone_radius_min", 10f), Polygon = points.ToList(), Strength = 0f,
            };
            Minefields.Add(field);
        }
        field.Strength = MathF.Min(cap, field.Strength + strength);
        return field;
    }

    private static bool PointInPolygon(ChartCoordinate point, IReadOnlyList<ChartCoordinate> polygon)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            bool crosses = ((a.Latitude > point.Latitude) != (b.Latitude > point.Latitude)) &&
                point.Longitude < (b.Longitude - a.Longitude) * (point.Latitude - a.Latitude) /
                    ((b.Latitude - a.Latitude) == 0 ? 1e-12 : b.Latitude - a.Latitude) + a.Longitude;
            if (crosses) inside = !inside;
        }
        return inside;
    }

    private static bool SegmentIntersectsPolygon(ChartCoordinate a, ChartCoordinate b, IReadOnlyList<ChartCoordinate> polygon)
    {
        if (PointInPolygon(a, polygon) || PointInPolygon(b, polygon)) return true;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            if (SegmentsIntersect(a, b, polygon[j], polygon[i])) return true;
        return false;
    }

    private static bool SegmentsIntersect(ChartCoordinate a, ChartCoordinate b, ChartCoordinate c, ChartCoordinate d)
    {
        static double Cross(ChartCoordinate p, ChartCoordinate q, ChartCoordinate r) =>
            (q.Longitude - p.Longitude) * (r.Latitude - p.Latitude) - (q.Latitude - p.Latitude) * (r.Longitude - p.Longitude);
        double d1 = Cross(a, b, c), d2 = Cross(a, b, d), d3 = Cross(c, d, a), d4 = Cross(c, d, b);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }

    private bool MinefieldAffectsRouteLeg(MinefieldState field, string fromId, string toId)
    {
        if (FleetTheatre is not { } theatre) return false;
        var from = theatre.Map.FindPlace(fromId);
        var to = theatre.Map.FindPlace(toId);
        if (from is null || to is null) return false;
        var points = new List<ChartCoordinate> { new(from.Longitude, from.Latitude) };
        // Chart passages may bend through a waypoint; test every sub-segment, not just the chord.
        if (theatre.Map.FindPassage(fromId, toId)?.Bend is { } bend) points.Add(bend);
        points.Add(new ChartCoordinate(to.Longitude, to.Latitude));
        var center = field.Polygon.Count >= 3 ? null : theatre.Map.FindPlace(field.LocationId);
        if (field.Polygon.Count < 3 && (field.RadiusKm <= 0f || center is null)) return false;
        double lonScale = center is null ? 1.0 : 111.0 * Math.Cos(center.Latitude * Math.PI / 180.0);
        for (int i = 1; i < points.Count; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            if (field.Polygon.Count >= 3)
            {
                if (SegmentIntersectsPolygon(a, b, field.Polygon)) return true;
                continue;
            }
            // Closest approach of the route sub-segment to the field centre in local kilometres, so a leg
            // that clips a circular field near either end is detected even when its midpoint lies outside.
            double ax = (a.Longitude - center!.Longitude) * lonScale;
            double ay = (a.Latitude - center.Latitude) * 111.0;
            double bx = (b.Longitude - center.Longitude) * lonScale;
            double by = (b.Latitude - center.Latitude) * 111.0;
            double dx = bx - ax, dy = by - ay;
            double lengthSquared = dx * dx + dy * dy;
            double t = lengthSquared <= 1e-12 ? 0.0 : Math.Clamp(-(ax * dx + ay * dy) / lengthSquared, 0.0, 1.0);
            double closestX = ax + t * dx, closestY = ay + t * dy;
            if (Math.Sqrt(closestX * closestX + closestY * closestY) <= field.RadiusKm) return true;
        }
        return false;
    }

    /// <summary>Active hostile fields affecting a nation at a place (including polygon areas).</summary>
    public IReadOnlyList<MinefieldState> HostileMinefieldsAt(NationState nation, string locationId) =>
        Minefields.Where(m => m.Active && m.OwnerId != nation.Id && m.Strength > 0f &&
            EnemyOf(m.OwnerId, nation.Id) && MinefieldAffectsLocation(m, locationId)).ToArray();

    /// <summary>Active hostile fields affecting a route leg between two places.</summary>
    public IReadOnlyList<MinefieldState> HostileMinefieldsOnRoute(NationState nation, string fromId, string toId) =>
        Minefields.Where(m => m.Active && m.OwnerId != nation.Id && m.Strength > 0f &&
            EnemyOf(m.OwnerId, nation.Id) &&
            (MinefieldAffectsLocation(m, toId) || MinefieldAffectsLocation(m, fromId) || MinefieldAffectsRouteLeg(m, fromId, toId))).ToArray();

    private void HitShipByMine(NationState nation, FleetShip ship, float damage, string location)
    {
        int index = nation.Fleet.FindIndex(s => string.Equals(s.Name, ship.Name, StringComparison.Ordinal));
        if (index < 0) return;
        var current = nation.Fleet[index];
        float condition = MathF.Max(0f, current.Condition - damage);
        if (condition <= 0f)
        {
            nation.Fleet[index] = current with { Condition = 0f, IsSunk = true };
            nation.ShipsLost++;
            Report("Mines", $"{current.Name} struck a mine at {location} and sank.");
        }
        else
        {
            nation.Fleet[index] = current with { Condition = condition };
            Report("Mines", $"{current.Name} struck a mine at {location} (condition {condition:P0}).");
        }
    }

    public IReadOnlyList<MinefieldState> MinefieldsAt(string locationId) =>
        Minefields.Where(m => m.Active && m.LocationId == locationId).ToArray();

    // ---- Blockades ----

    /// <summary>Nations under an active blockade right now.</summary>
    public bool IsNationBlockaded(string nationId) => Blockades.Any(b => b.Active && (b.BlockedId == nationId || b.BlockedAllies.Contains(nationId)));

    private float NationNavalPower(NationState nation) =>
        nation.Fleet.Where(IsDeployable).Sum(ShipPower) +
        nation.Submarines.Where(s => !s.Mothballed).Sum(s => (SubmarineClass(s.ClassId)?.RaidingPower ?? 0f) / 1_000_000f);

    /// <summary>All nations in a nation's transitively allied bloc (including the nation itself), skipping disabled and enemy members.</summary>
    public IReadOnlyList<string> AllianceBloc(string nationId)
    {
        var nations = Nations.ToDictionary(n => n.Id, n => n, StringComparer.Ordinal);
        return new[] { nationId }.Concat(AllianceBlocAllies(nationId, null, nations)).ToArray();
    }

    private List<string> AllianceBlocAllies(string sideId, string? enemyId, Dictionary<string, NationState> nations)
    {
        var bloc = new HashSet<string>(StringComparer.Ordinal) { sideId };
        var allies = new List<string>();
        if (!nations.TryGetValue(sideId, out var root) || root.IsDisabled) return allies;
        var queue = new Queue<string>();
        queue.Enqueue(sideId);
        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            foreach (var relation in Relations)
            {
                if (!relation.IsAlliance || relation.AtWar) continue;
                string? neighbour = relation.NationA == current ? relation.NationB :
                    relation.NationB == current ? relation.NationA : null;
                if (neighbour is null || neighbour == sideId || neighbour == enemyId || bloc.Contains(neighbour)) continue;
                if (!nations.TryGetValue(neighbour, out var ally) || ally.IsDisabled) continue;
                if (FindRelation(neighbour, current) is { AtWar: true }) continue;
                bloc.Add(neighbour);
                allies.Add(neighbour);
                queue.Enqueue(neighbour);
            }
        }
        return allies;
    }

    private float BlockadeSidePower(string sideId, string enemyId, Dictionary<string, NationState> nations)
    {
        if (!nations.TryGetValue(sideId, out var side)) return 0f;
        float total = NationNavalPower(side) + MinorAllianceFleetPower(sideId) * 0.5f;
        foreach (string allyId in AllianceBlocAllies(sideId, enemyId, nations))
        {
            if (!nations.TryGetValue(allyId, out var ally)) continue;
            total += (NationNavalPower(ally) + MinorAllianceFleetPower(allyId) * 0.5f) * 0.75f;
        }
        return total;
    }

    private List<string> SideAllies(string sideId, string enemyId, Dictionary<string, NationState> nations) =>
        AllianceBlocAllies(sideId, enemyId, nations);

    private bool CanBlockadeNation(NationState blocker, NationState blocked, Dictionary<string, NationState> nations)
    {
        if (FleetTheatre is not { } theatre) return false;
        var bloc = new List<string> { blocker.Id };
        bloc.AddRange(AllianceBlocAllies(blocker.Id, blocked.Id, nations));
        var coalitionForces = TaskForces.Where(t => bloc.Contains(t.NationId, StringComparer.Ordinal)).ToArray();
        if (coalitionForces.Length <= 1)
            return bloc.Any(id => Nation(id) is { IsDisabled: false } member && CanBlockade(theatre, member, blocked));
        var seaForces = coalitionForces.Where(IsTaskForceAtSea).ToArray();
        if (seaForces.Length == 0) return false;
        float power = seaForces.Sum(TaskForcePower);
        if (power <= 0f) return false;
        float enemyAtSea = TaskForces.Where(t => t.NationId == blocked.Id && IsTaskForceAtSea(t)).Sum(TaskForcePower);
        if (enemyAtSea >= power) return false;
        var contest = seaForces.Select(t => t.LocationId).ToHashSet(StringComparer.Ordinal);
        if (TaskForces.Where(t => t.NationId == blocked.Id && !IsTaskForceInPort(t)).Any(t => contest.Contains(t.LocationId))) return false;
        return true;
    }

    private void UpdateBlockadeRecord(NationState blockader, NationState blocked, bool active, float blockaderPower,
        float blockedPower, Dictionary<string, NationState> nations)
    {
        var state = Blockades.FirstOrDefault(b => b.BlockaderId == blockader.Id && b.BlockedId == blocked.Id);
        if (active)
        {
            if (state is null)
            {
                state = new BlockadeState { BlockaderId = blockader.Id, BlockedId = blocked.Id, StartTurn = CurrentTurn };
                Blockades.Add(state);
                Report("Blockade", $"{blockader.DisplayName} blockades {blocked.DisplayName}.");
            }
            bool wasEnding = state.Ending || !state.Active;
            state.Active = true;
            state.Ending = false;
            state.EndingTurnsLeft = 0;
            state.BlockaderAllies = SideAllies(blockader.Id, blocked.Id, nations);
            state.BlockedAllies = SideAllies(blocked.Id, blockader.Id, nations);
            state.BlockaderPower = blockaderPower;
            state.BlockedPower = blockedPower;
            state.Influence = Math.Clamp(blockaderPower / MathF.Max(1f, blockaderPower + blockedPower), 0f, 1f);
            if (wasEnding) Report("Blockade", $"{blockader.DisplayName} tightened its blockade of {blocked.DisplayName} again.");
        }
        else if (state is not null)
        {
            if (state.Active)
            {
                state.Active = false;
                state.Ending = true;
                state.EndingTurnsLeft = Math.Max(1, (int)MathF.Round(Params.GetFloat("blockade_ending_turns", 2f)));
                Report("Blockade", $"The blockade of {blocked.DisplayName} is lifting.");
            }
            else if (state.Ending)
            {
                state.EndingTurnsLeft--;
                if (state.EndingTurnsLeft <= 0) Blockades.Remove(state);
            }
        }
    }

    private void RemoveBlockadesForPair(DiplomaticRelation relation)
    {
        Blockades.RemoveAll(b => (b.BlockaderId == relation.NationA && b.BlockedId == relation.NationB) ||
                                 (b.BlockaderId == relation.NationB && b.BlockedId == relation.NationA));
    }

    /// <summary>Marks blockaded nations for the income modifier without applying prestige (used at turn start and load).</summary>
    public void RefreshBlockadeIncomeFlags()
    {
        foreach (var nation in Nations) nation.IsBlockaded = false;
        foreach (var state in Blockades.Where(b => b.Active))
        {
            if (Nation(state.BlockedId) is { } blocked) blocked.IsBlockaded = true;
            foreach (string allyId in state.BlockedAllies)
                if (Nation(allyId) is { } ally) ally.IsBlockaded = true;
        }
    }

    /// <summary>Refreshes blockade income flags, prestige losses and income modifiers for the coming month.</summary>
    private void ApplyBlockadeFlags()
    {
        foreach (var nation in Nations) nation.IsBlockaded = false;
        float prestige = Params.GetFloat("blockader_prestige_per_turn", -3f);
        foreach (var state in Blockades.Where(b => b.Active).ToArray())
        {
            var blocked = Nation(state.BlockedId);
            if (blocked is null || blocked.IsDisabled) continue;
            blocked.IsBlockaded = true;
            blocked.Reputation += prestige;
            foreach (string allyId in state.BlockedAllies)
                if (Nation(allyId) is { IsDisabled: false } ally) ally.IsBlockaded = true;
        }
    }

    /// <summary>End-of-month relation blockade update: computes the full blockade state, then awards VP/unrest.</summary>
    private void AdvanceBlockadePhaseForRelation(DiplomaticRelation relation, NationState first, NationState second,
        Dictionary<string, NationState> nations)
    {
        bool positionBlockades = Ruleset.FleetPositionBlockades && FleetTheatre is not null;
        if (!relation.AtWar)
        {
            relation.ABlockadesB = relation.BBlockadesA = false;
            RemoveBlockadesForPair(relation);
        }
        else if (positionBlockades)
        {
            bool aBlocksB = CanBlockadeNation(first, second, nations);
            bool bBlocksA = CanBlockadeNation(second, first, nations);
            relation.ABlockadesB = aBlocksB;
            relation.BBlockadesA = bBlocksA;
            float firstPower = BlockadeSidePower(first.Id, second.Id, nations);
            float secondPower = BlockadeSidePower(second.Id, first.Id, nations);
            UpdateBlockadeRecord(first, second, aBlocksB, firstPower, secondPower, nations);
            UpdateBlockadeRecord(second, first, bBlocksA, secondPower, firstPower, nations);
        }
        // In position-blockade campaigns the relation's war month and blockade VP are scored here, after engagements.
        // Without them the resolution loop already ticked the relation once at the start of its encounter pass.
        if (positionBlockades) DiplomacyEngine.TickWarAndBlockades(relation, first, second, Params);
    }

    // ---- Canals ----

    /// <summary>Opens every canal whose year has arrived.</summary>
    private void AdvanceCanals()
    {
        int year = CurrentDate.Year;
        foreach (var canal in Canals)
        {
            if (canal.Open || year < canal.AvailabilityYear) continue;
            canal.Open = true;
            canal.OpenedTurn = CurrentTurn;
            Report("World", $"{canal.Name} has opened.");
        }
    }

    public bool IsCanalPassable(CanalState canal, string nationId)
    {
        if (!canal.Open) return false;
        var province = Provinces.FirstOrDefault(p => p.Id == canal.ProvinceId);
        if (province is null) return true;
        if (province.ControllerId == nationId) return true;
        if (AreAllied(nationId, province.ControllerId) && FindRelation(nationId, province.ControllerId) is not { AtWar: true }) return true;
        if (FindRelation(nationId, province.ControllerId) is { AtWar: true }) return false;
        return true;
    }

    public string? CanalPlaceId(CanalState canal)
    {
        if (FleetTheatre is not { } theatre) return null;
        string id = canal.Id;
        foreach (string suffix in new[] { "_canal", "_straits", "_strait" })
            if (id.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) { id = id[..^suffix.Length]; break; }
        id = id.Replace('_', '-').ToLowerInvariant();
        if (theatre.Map.FindPlace(id) is not null) return id;
        // Fall back to a place whose name shares the canal's distinctive word.
        string word = canal.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant() ?? "";
        if (word.Length >= 4)
            return theatre.Map.Places.FirstOrDefault(p =>
                p.Name.ToLowerInvariant().Contains(word) || p.Id.ToLowerInvariant().Contains(word))?.Id;
        return null;
    }

    private CanalState? CanalAtPlace(string placeId) =>
        Canals.FirstOrDefault(c => string.Equals(CanalPlaceId(c), placeId, StringComparison.Ordinal));

    /// <summary>Whether a place may be entered by a nation's ships (false when a closed or hostile canal blocks it).</summary>
    public bool IsPlacePassable(string nationId, string placeId)
    {
        var canal = CanalAtPlace(placeId);
        return canal is null || IsCanalPassable(canal, nationId);
    }

    /// <summary>Dijkstra route that honours canal availability and passage rights.</summary>
    private List<string>? FindPassableRoute(string nationId, string originId, string destinationId)
    {
        if (FleetTheatre is not { } theatre) return null;
        var map = theatre.Map;
        if (map.FindPlace(originId) is null || map.FindPlace(destinationId) is null) return null;
        if (!IsPlacePassable(nationId, destinationId) && !string.Equals(destinationId, originId, StringComparison.Ordinal)) return null;
        var adjacency = new Dictionary<string, List<SeaPassage>>(StringComparer.Ordinal);
        foreach (var passage in map.Passages)
        {
            if (!adjacency.TryGetValue(passage.FromId, out var a)) adjacency[passage.FromId] = a = new List<SeaPassage>();
            if (!adjacency.TryGetValue(passage.ToId, out var b)) adjacency[passage.ToId] = b = new List<SeaPassage>();
            a.Add(passage);
            b.Add(passage with { FromId = passage.ToId, ToId = passage.FromId });
        }
        var queue = new PriorityQueue<string, (int Months, int Order)>();
        var distance = new Dictionary<string, int>(StringComparer.Ordinal) { [originId] = 0 };
        var previous = new Dictionary<string, string>(StringComparer.Ordinal);
        int order = 0;
        queue.Enqueue(originId, (0, order++));
        while (queue.TryDequeue(out var current, out var priority))
        {
            if (distance[current] != priority.Months) continue;
            if (current == destinationId)
            {
                var path = new List<string>();
                while (previous.TryGetValue(current, out var prev))
                {
                    path.Add(current);
                    current = prev;
                }
                path.Reverse();
                return path;
            }
            if (!adjacency.TryGetValue(current, out var exits)) continue;
            foreach (var leg in exits)
            {
                if (leg.ToId != destinationId)
                {
                    if (map.FindPlace(leg.ToId)?.Kind == CampaignPlaceKind.Port) continue;
                    if (!IsPlacePassable(nationId, leg.ToId)) continue;
                }
                int cost = priority.Months + Math.Max(1, leg.Months);
                if (distance.TryGetValue(leg.ToId, out int known) && cost >= known) continue;
                distance[leg.ToId] = cost;
                previous[leg.ToId] = current;
                queue.Enqueue(leg.ToId, (cost, order++));
            }
        }
        return null;
    }
}
