using System;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    private void AssignAdmiralNames(LoadedGameData data)
    {
        int year = StartYear + CurrentTurn / 12;
        foreach (var nation in Nations)
        {
            if (nation.IsHuman)
            {
                nation.AdmiralName = "";
                continue;
            }
            if (nation.Personality is not { } personality)
            {
                nation.AdmiralName = "";
                continue;
            }
            string? historical = personality.AdmiralNameAt(year);
            if (Ruleset.HistoricalAi && historical is { Length: > 0 })
            {
                nation.AdmiralName = historical;
                continue;
            }
            string? randomName = AiPersonality.RandomAdmiral(data, nation.Id,
                AiPersonality.Mix($"admiral/{nation.Id}", RandomSeed));
            nation.AdmiralName = randomName ?? historical ?? "";
        }
    }

    /// <summary>Updates historical admiral names as the campaign enters a new decade.</summary>
    private void RefreshHistoricalAdmiralNames()
    {
        if (!Ruleset.HistoricalAi) return;
        int year = CurrentDate.Year;
        foreach (var nation in Nations)
        {
            if (nation.IsHuman || nation.Personality is not { } personality) continue;
            if (personality.AdmiralNameAt(year) is { Length: > 0 } name) nation.AdmiralName = name;
        }
    }

    /// <summary>
    /// Monthly AI fleet management driven by the personality table: ship roles by sea-control/invade/protect/
    /// unrestricted probabilities, submarine roles, excess-ship scrapping and occasional refits to new designs.
    /// Requires <see cref="ConfigureAiShipbuilding"/> for refits; roles and scrapping run with any configured AI nation.
    /// </summary>
    private void RunAiFleetStrategy(NationState nation)
    {
        if (nation.IsHuman || nation.IsDisabled || !nation.IsMajorPower || nation.ImportedEconomy is not null) return;
        if (nation.Personality is not { } personality) return;
        bool atWar = Relations.Any(r => r.AtWar && (r.NationA == nation.Id || r.NationB == nation.Id));
        AssignAiRoles(nation, personality, atWar);
        DeployAiTaskForces(nation, personality, atWar);
        if (_aiData is null || _aiCatalog is null) return;
        MaintainAiDesignLibrary(nation, personality);
        ScrapExcessAiShips(nation);
        bool home = FleetTheatre?.StationFor(nation.Id) is null or { Position: FleetPosition.HomePort };
        if (!home)
        {
            if (FleetTheatre is not null && FleetTheatre.StationFor(nation.Id) is { } seaStation) return;
        }
        var random = new BattleRandom(AiPersonality.Mix($"ai-strategy/{nation.Id}/{CurrentTurn}", RandomSeed));
        if (random.NextFloat() > Math.Clamp(personality.Refit * 0.15f, 0f, 0.3f)) return;
        AttemptAiRefit(nation, personality, random);
    }

    private void AssignAiRoles(NationState nation, AiPersonality personality, bool atWar)
    {
        int year = CurrentDate.Year;
        for (int i = 0; i < nation.Fleet.Count; i++)
        {
            var ship = nation.Fleet[i];
            if (ship.IsSunk) continue;
            var random = new BattleRandom(AiPersonality.Mix($"ai-role/{nation.Id}/{ship.Name}/{year}", RandomSeed));
            float roll = random.NextFloat();
            int role;
            if (!atWar)
            {
                role = roll < personality.ProtectProbability * 0.2f ? 4 : 0;
            }
            else if (ship.ShipClass is "bb" or "bc")
            {
                role = roll < personality.SeaControlProbability ? 1
                    : roll < personality.SeaControlProbability + personality.InvadeProbability * 0.25f ? 3 : 0;
            }
            else if (ship.ShipClass is "dd" or "tb")
            {
                float protect = personality.ProtectProbability;
                float sea = personality.SeaControlProbability;
                role = roll < protect ? 4 : roll < protect + sea * 0.4f ? 1
                    : roll < protect + sea * 0.4f + personality.InvadeProbability * 0.15f ? 3 : 0;
            }
            else
            {
                float protect = personality.ProtectProbability;
                float sea = personality.SeaControlProbability;
                role = roll < protect ? 4 : roll < protect + sea * 0.5f ? 1
                    : roll < protect + sea * 0.5f + personality.InvadeProbability * 0.2f ? 3 : 0;
            }
            if (ship.Role != role) nation.Fleet[i] = ship with { Role = role };
        }
        for (int i = 0; i < nation.Submarines.Count; i++)
        {
            var sub = nation.Submarines[i];
            if (sub.Mothballed) continue;
            var random = new BattleRandom(AiPersonality.Mix($"ai-sub-role/{nation.Id}/{sub.Name}/{year}", RandomSeed));
            float roll = random.NextFloat();
            int role = atWar
                ? (roll < personality.UnrestrictedProbability ? 2 : roll < personality.UnrestrictedProbability + 0.35f ? 1 : 0)
                : (roll < 0.2f ? 1 : 0);
            if (sub.Role != role) nation.Submarines[i] = sub with { Role = role };
        }
    }

    private void ScrapExcessAiShips(NationState nation)
    {
        int limit = Math.Max(1, _aiMaxShipsPerNation);
        while (nation.Fleet.Count(s => !s.IsSunk) > limit)
        {
            bool home = FleetTheatre?.StationFor(nation.Id) is null or { Position: FleetPosition.HomePort };
            if (!home) return;
            var ship = nation.Fleet.Where(s => !s.IsSunk && s.ImportedState is null && !s.Refitting && !s.Mothballed)
                .OrderBy(s => s.ConstructionFlaw is null ? 1 : 0)
                .ThenBy(s => s.Condition)
                .ThenBy(s => s.DesignCost ?? s.Spec.Price)
                .ThenBy(s => s.Name, StringComparer.Ordinal).FirstOrDefault();
            if (ship is null) return;
            int index = nation.Fleet.FindIndex(s => ReferenceEquals(s, ship));
            if (index < 0) return;
            float refund = ScrapIncome(ship);
            nation.Cash += refund;
            nation.Fleet.RemoveAt(index);
            Report("Fleet", $"{nation.DisplayName} scrapped {ship.Name} for ${refund:N0}.");
        }
    }

    private void AttemptAiRefit(NationState nation, AiPersonality personality, BattleRandom random)
    {
        if (_aiData is null || _aiCatalog is null) return;
        double reserve = Math.Max(0d, nation.StateBudget * 0.05d);
        if (!double.IsFinite(nation.Cash) || nation.Cash <= reserve) return;
        var candidates = nation.Fleet.Where(s => !s.IsSunk && s.ImportedState is null && !s.Refitting && !s.Mothballed &&
            s.Condition >= 0.5f && s.ShipClass is "bb" or "bc" or "ca" or "cl" or "dd" or "tb").ToList();
        if (candidates.Count == 0) return;
        var ship = candidates[random.Index(candidates.Count)];
        int index = nation.Fleet.FindIndex(s => ReferenceEquals(s, ship));
        if (index < 0) return;
        int year = CurrentDate.Year;
        FleetShip? target = null;
        float designCost = 0f;
        var saved = nation.Designs.Where(d => !nation.ObsoleteDesigns.Contains(d.Name, StringComparer.Ordinal) &&
            DesignClass(_aiCatalog, d) == ship.ShipClass).ToList();
        if (saved.Count > 0)
        {
            var savedDesign = saved
                .OrderByDescending(d => DesignYear(d.Name))
                .ThenByDescending(d => d.TargetDisplacementTons)
                .ThenBy(d => d.Name, StringComparer.Ordinal)
                .First();
            if (BlueprintFleetBuilder.Build(_aiData, _aiCatalog, savedDesign, nation.Id, year, 0, ship.Name, random) is { } built)
            {
                target = built;
                designCost = built.DesignCost ?? built.Spec.Price;
            }
        }
        if (target is null)
        {
            var designed = AiShipDesigner.DesignShip(_aiData, _aiCatalog, nation.Id, ship.ShipClass, year,
                $"{ship.Name} refit", random);
            if (designed is not { } result) return;
            target = result.Ship;
            designCost = result.Cost;
            RecordAiShipDesign(nation, _aiCatalog, target, ship.ShipClass, year);
        }
        if (target is null || !double.IsFinite(designCost) || designCost <= 0d) return;
        float refitCost = (float)(designCost * Params.GetFloat("refit_cost_fraction", 0.4f));
        if (nation.Cash - refitCost < reserve) return;
        int months = Math.Max(1, ConstructionMonths(ship.Spec.Tonnage) / 2);
        nation.Cash -= refitCost;
        var targetSpec = target.Spec with { Name = ship.Name };
        var targetBlueprint = ship.Blueprint;
        nation.Fleet[index] = ship with
        {
            Refitting = true, RefitProgress = 0f, RefitPaused = false, RefitMonths = months,
            RefitSpec = targetSpec, RefitBlueprint = targetBlueprint,
            RefitHullPartName = target.HullPartName, RefitDesignCost = target.DesignCost ?? (float)designCost,
        };
        Report("Fleet", $"{nation.DisplayName} begins refitting {ship.Name} ({months} months, ${refitCost:N0}).");
    }

    /// <summary>Builds an AI ship from a non-obsolete saved design when one matches the class, else designs and records a new one.</summary>
    private (FleetShip Ship, double Cost)? BuildAiShipForClass(NationState nation, LoadedGameData data, ShipCatalog catalog,
        string shipClass, int year, string shipName, BattleRandom random)
    {
        var saved = nation.Designs.Where(d => !nation.ObsoleteDesigns.Contains(d.Name, StringComparer.Ordinal) &&
            DesignClass(catalog, d) == shipClass).ToList();
        if (saved.Count > 0)
        {
            var design = saved[random.Index(saved.Count)];
            if (BlueprintFleetBuilder.Build(data, catalog, design, nation.Id, year, 0, shipName, random) is { } built)
            {
                double savedCost = built.DesignCost is float price && price > 0f ? price : Math.Max(100_000d, built.Spec.Tonnage * 200d);
                // AI-built ships stay headless (no prefab Blueprint); the reusable plan lives in nation.Designs.
                return (built with { Blueprint = null, Name = shipName, Spec = built.Spec with { Name = shipName, Side = 0 } }, savedCost);
            }
        }
        var designed = AiShipDesigner.DesignShip(data, catalog, nation.Id, shipClass, year, shipName, random);
        if (designed is not { } result) return null;
        RecordAiShipDesign(nation, catalog, result.Ship, shipClass, year);
        return result;
    }

    private void MaintainAiDesignLibrary(NationState nation, AiPersonality personality)
    {
        if (_aiData is null || _aiCatalog is null) return;
        // Seed a plan for each surface class the nation builds when its library is empty, then manage obsolete plans.
        if (nation.Designs.Count == 0)
        {
            int year = CurrentDate.Year;
            var random = new BattleRandom(AiPersonality.Mix($"ai-design-library/{nation.Id}/{year}", RandomSeed));
            foreach (string shipClass in AiShipDesigner.SurfaceClasses)
            {
                float ratio = personality.BuildRatios.TryGetValue(shipClass, out float weight) ? weight : 0f;
                if (ratio <= 0f) continue;
                string name = $"{nation.DisplayName} {shipClass.ToUpperInvariant()} {year} Design";
                if (AiShipDesigner.DesignShip(_aiData, _aiCatalog, nation.Id, shipClass, year, name, random) is { } designed)
                    RecordAiShipDesign(nation, _aiCatalog, designed.Ship, shipClass, year);
            }
        }
        // Keep the newest two plans per class active; older plans become obsolete, and the library stays bounded.
        foreach (string shipClass in AiShipDesigner.SurfaceClasses)
        {
            var sameClass = nation.Designs.Where(d => DesignClass(_aiCatalog, d) == shipClass)
                .OrderByDescending(d => DesignYear(d.Name)).ToList();
            foreach (var old in sameClass.Skip(2))
                if (!nation.ObsoleteDesigns.Contains(old.Name, StringComparer.Ordinal)) nation.ObsoleteDesigns.Add(old.Name);
            foreach (var old in sameClass.Where(d => DesignYear(d.Name) > 0 && CurrentDate.Year - DesignYear(d.Name) > 15))
                if (!nation.ObsoleteDesigns.Contains(old.Name, StringComparer.Ordinal)) nation.ObsoleteDesigns.Add(old.Name);
        }
        // Refresh outdated active plans so the library follows the current year/technology instead of
        // reusing an initial design forever.
        int refreshYears = Math.Max(1, Params.GetInt("ai_design_refresh_years", 5));
        int maxLibrary = Math.Max(1, Params.GetInt("ai_design_library_max", 16));
        int currentYear = CurrentDate.Year;
        foreach (string shipClass in AiShipDesigner.SurfaceClasses)
        {
            float ratio = personality.BuildRatios.TryGetValue(shipClass, out float weight) ? weight : 0f;
            if (ratio <= 0f) continue;
            var active = nation.Designs.Where(d => !nation.ObsoleteDesigns.Contains(d.Name, StringComparer.Ordinal) &&
                DesignClass(_aiCatalog, d) == shipClass).ToList();
            int newestYear = active.Count == 0 ? 0 : active.Max(d => DesignYear(d.Name));
            if (active.Count > 0 && newestYear > 0 && currentYear - newestYear < refreshYears) continue;
            if (currentYear <= newestYear) continue;
            string name = $"{nation.DisplayName} {shipClass.ToUpperInvariant()} {currentYear} Design";
            if (nation.Designs.Any(d => string.Equals(d.Name, name, StringComparison.Ordinal))) continue;
            var random = new BattleRandom(AiPersonality.Mix(
                $"ai-design-refresh/{nation.Id}/{currentYear}/{shipClass}", RandomSeed));
            if (AiShipDesigner.DesignShip(_aiData, _aiCatalog, nation.Id, shipClass, currentYear, name, random) is { } designed)
                RecordAiShipDesign(nation, _aiCatalog, designed.Ship, shipClass, currentYear);
        }
        foreach (string shipClass in AiShipDesigner.SurfaceClasses)
        {
            var sameClass = nation.Designs.Where(d => DesignClass(_aiCatalog, d) == shipClass)
                .OrderByDescending(d => DesignYear(d.Name)).ToList();
            foreach (var old in sameClass.Skip(2))
                if (!nation.ObsoleteDesigns.Contains(old.Name, StringComparer.Ordinal)) nation.ObsoleteDesigns.Add(old.Name);
        }
        if (nation.Designs.Count > maxLibrary)
        {
            foreach (var extra in nation.Designs.Skip(maxLibrary).ToArray()) nation.Designs.Remove(extra);
        }
    }

    private static string DesignClass(ShipCatalog catalog, ShipBlueprint design) =>
        catalog.Parts.TryGetValue(design.HullPartName, out var hull) ? hull.Params.ShipType : "";

    private static int DesignYear(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = parts.Length - 1; i >= 0; i--)
            if (int.TryParse(parts[i], out int year)) return year;
        return 0;
    }

    private void RecordAiShipDesign(NationState nation, ShipCatalog catalog, FleetShip ship, string shipClass, int year)
    {
        var blueprint = ship.Blueprint ?? new ShipBlueprint(
            ship.Name, ship.HullPartName ?? "", MathF.Max(100f, ship.Spec.Tonnage), ship.Spec.MaxSpeedKnots,
            ship.Spec.Armor, Array.Empty<string>(), Array.Empty<PlacedPart>())
        {
            Tech = _aiData is null ? new DesignTech() : DesignTech.ForYear(_aiData, year),
            CitadelLength = MathF.Max(1f, ship.Spec.CitadelMaxZ - ship.Spec.CitadelMinZ),
            OperatingRange = 2, Survivability = 2, Quarters = 1, InCampaign = true,
        };
        RecordAiDesign(nation, catalog, shipClass, year, blueprint, ship.HullPartName);
    }

    private void RecordAiDesign(NationState nation, ShipCatalog catalog, string shipClass, int year, ShipBlueprint? blueprint,
        string? hullPartName)
    {
        if (blueprint is null) return;
        string name = $"{nation.DisplayName} {shipClass.ToUpperInvariant()} {year} Design";
        var design = blueprint with
        {
            Name = name,
            HullPartName = string.IsNullOrWhiteSpace(blueprint.HullPartName) ? hullPartName ?? "" : blueprint.HullPartName,
        };
        if (string.IsNullOrWhiteSpace(design.HullPartName)) return;
        int existing = nation.Designs.FindIndex(d => string.Equals(d.Name, name, StringComparison.Ordinal));
        if (existing >= 0) nation.Designs[existing] = design;
        else nation.Designs.Insert(0, design);
        // Older plans of the same class become obsolete once a newer plan is recorded.
        var sameClass = nation.Designs.Where(d => DesignClass(catalog, d) == shipClass)
            .OrderByDescending(d => DesignYear(d.Name)).ToList();
        foreach (var old in sameClass.Skip(2))
            if (!nation.ObsoleteDesigns.Contains(old.Name, StringComparer.Ordinal)) nation.ObsoleteDesigns.Add(old.Name);
    }

    /// <summary>
    /// AI map deployment: builds needed-tonnage fronts for each war enemy (prioritising an active invasion and the
    /// player), forms detached squadrons sized to cover under-tonnage fronts up to the configured limit, sends the main
    /// fleet to the largest remaining deficit and withdraws everything home when peace returns.
    /// </summary>
    private void DeployAiTaskForces(NationState nation, AiPersonality personality, bool atWar)
    {
        if (FleetTheatre is not { } theatre) return;
        EnsureTaskForces();
        var forces = TaskForces.Where(t => t.NationId == nation.Id).ToList();
        var main = forces.FirstOrDefault(t => t.IsMain);
        if (main is null) return;
        var plans = atWar ? BuildAiFrontPlans(nation, personality, theatre) : new List<AiFrontPlan>();
        var priorityPlans = plans.Count == 0 ? plans : plans
            .OrderByDescending(p => p.IsInvasion)
            .ThenBy(p => p.IsHomePatrol)
            .ThenByDescending(p => p.NeededTonnage * AiFrontWeight(p))
            .ThenBy(p => p.AreaId, StringComparer.Ordinal)
            .ToList();
        var targets = priorityPlans.Select(p => p.AreaId).ToList();
        var detachments = forces.Where(f => !f.IsMain && f.ShipNames.Count > 0).ToList();
        int maxDetached = Math.Max(1, Params.GetInt("ai_max_detached_squadrons", 3));
        int maxShipsPerDetachment = Math.Max(1, Params.GetInt("ai_max_ships_per_detachment", 6));
        int wantedDetached = atWar ? Math.Min(maxDetached, Math.Max(1, targets.Count)) : 0;
        float reserveFraction = Math.Clamp(Params.GetFloat("ai_home_reserve_tonnage_fraction", 0.2f), 0f, 0.8f);
        float ShipTonnage(string name) => nation.Fleet.FirstOrDefault(s => s.Name == name)?.Spec.Tonnage ?? 0f;
        float MainTonnage() => main.ShipNames.Sum(ShipTonnage);
        float reserveTonnage = MainTonnage() * reserveFraction;
        while (detachments.Count < wantedDetached && main.ShipNames.Count > 2)
        {
            var plan = priorityPlans[detachments.Count % Math.Max(1, priorityPlans.Count)];
            float assigned = detachments.Where(t => TaskForceCoversArea(t, plan.AreaId)).Sum(TaskForceTonnage);
            float remaining = MathF.Max(0f, plan.NeededTonnage - assigned);
            var available = main.ShipNames
                .Select(name => (Name: name, Ship: nation.Fleet.FirstOrDefault(s => s.Name == name)))
                .Where(x => x.Ship is not null && !x.Ship.IsSunk)
                .OrderByDescending(x => x.Ship!.Spec.Tonnage)
                .ThenBy(x => x.Name, StringComparer.Ordinal)
                .ToList();
            var take = new List<string>();
            float keptTonnage = MainTonnage();
            foreach (var (name, ship) in available)
            {
                if (main.ShipNames.Count - take.Count <= 2 || take.Count >= maxShipsPerDetachment) break;
                float tonnage = ship!.Spec.Tonnage;
                if (take.Count > 0 && (remaining <= 0f || keptTonnage - tonnage < reserveTonnage)) break;
                take.Add(name);
                keptTonnage -= tonnage;
                remaining -= tonnage;
            }
            if (take.Count == 0) break;
            main.ShipNames.RemoveAll(take.Contains);
            _taskForceCounter++;
            var detached = new TaskForceState
            {
                Id = $"tf-{nation.Id}-ai-{CurrentTurn}-{_taskForceCounter}",
                Name = $"{nation.DisplayName} Squadron {_taskForceCounter}",
                NationId = nation.Id,
                HomePortId = main.HomePortId,
                LocationId = main.LocationId,
                PatrolAreaId = plan.AreaId,
                RoleIndex = plan.RoleIndex,
                RepairPriority = main.RepairPriority,
                CreatedTurn = CurrentTurn,
            };
            detached.ShipNames.AddRange(take);
            TaskForces.Add(detached);
            detachments.Add(detached);
        }
        if (atWar && plans.Count > 0 && detachments.Count > 0)
        {
            var detachmentPlans = new List<AiFrontPlan>();
            for (int i = 0; i < detachments.Count; i++)
                detachmentPlans.Add(priorityPlans[Math.Min(i, priorityPlans.Count - 1)]);
            RebalanceAiDetachments(nation, main, detachments, detachmentPlans, priorityPlans,
                maxShipsPerDetachment, reserveFraction);
        }
        if (main.IsMain)
        {
            if (!atWar || plans.Count == 0)
            {
                if (main.LocationId != main.HomePortId && main.Route.Count == 0 && !main.InTransit)
                    QueueAiTaskForceMove(nation, main, main.HomePortId);
            }
            else
            {
                float DeficitOf(AiFrontPlan plan) => MathF.Max(0f, plan.NeededTonnage -
                    detachments.Where(t => TaskForceCoversArea(t, plan.AreaId)).Sum(TaskForceTonnage));
                var candidatePlans = plans.Where(p => !p.IsHomePatrol).ToList();
                if (candidatePlans.Count == 0) candidatePlans = plans;
                var mainPlan = candidatePlans.Where(p => p.IsInvasion).OrderByDescending(DeficitOf)
                    .ThenBy(p => p.AreaId, StringComparer.Ordinal).FirstOrDefault()
                    ?? candidatePlans.OrderByDescending(DeficitOf).ThenBy(p => p.AreaId, StringComparer.Ordinal).First();
                string mainTarget = mainPlan.AreaId;
                main.RoleIndex = mainPlan.RoleIndex;
                main.PatrolAreaId = mainTarget;
                if (main.LocationId != mainTarget && main.Route.Count == 0 && !main.InTransit)
                    QueueAiTaskForceMove(nation, main, mainTarget);
            }
        }
        for (int i = 0; i < detachments.Count; i++)
        {
            var force = detachments[i];
            if (!atWar || plans.Count == 0)
            {
                force.RoleIndex = 0;
                if (force.LocationId != force.HomePortId && force.Route.Count == 0 && !force.InTransit)
                    QueueAiTaskForceMove(nation, force, force.HomePortId);
                continue;
            }
            var plan = priorityPlans[Math.Min(i, priorityPlans.Count - 1)];
            force.RoleIndex = plan.RoleIndex;
            force.PatrolAreaId = plan.AreaId;
            if (force.LocationId != plan.AreaId && force.Route.Count == 0 && !force.InTransit)
                QueueAiTaskForceMove(nation, force, plan.AreaId);
        }
    }

    private static string? FindAiTargetSeaArea(NationState nation, NationState? enemy, string? targetProvince,
        FleetTheatre theatre)
    {
        var areas = theatre.Map.Places.Where(p => p.Kind == CampaignPlaceKind.SeaArea).ToList();
        if (enemy is not null && theatre.StationFor(enemy.Id) is { } enemyStation)
        {
            if (enemyStation.PatrolAreaId is { } patrol && areas.Any(a => a.Id == patrol))
                return patrol;
        }
        if (areas.Count == 0) return null;
        string origin = theatre.StationFor(nation.Id)?.LocationId ?? areas[0].Id;
        // Prefer an enemy-held port's connected sea area when a specific invasion province is active,
        // choosing the shortest sea-zone route from that port (then from our own station).
        var enemyPort = theatre.Map.Places.FirstOrDefault(p => p.Kind == CampaignPlaceKind.Port && enemy is not null &&
            (p.OwnerId == enemy.Id || theatre.StationFor(enemy.Id)?.HomePortId == p.Id));
        if (targetProvince is not null) enemyPort ??= theatre.Map.Places.FirstOrDefault(p => p.Kind == CampaignPlaceKind.Port && p.OwnerId is not null && p.OwnerId != nation.Id);
        if (enemyPort is not null)
        {
            var connected = areas.Where(a => FindRoute(theatre, enemyPort.Id, a.Id) is not null)
                .OrderBy(a => FindRoute(theatre, enemyPort.Id, a.Id)!.Months)
                .ThenBy(a => FindRoute(theatre, origin, a.Id)?.Months ?? int.MaxValue)
                .ThenBy(a => a.Id, StringComparer.Ordinal)
                .FirstOrDefault();
            if (connected is not null) return connected.Id;
        }
        // Otherwise choose the nearest passable area from the nation's current home/station.
        return areas.Where(a => a.Id != origin && FindRoute(theatre, origin, a.Id) is not null)
            .OrderBy(a => FindRoute(theatre, origin, a.Id)!.Months).ThenBy(a => a.Id, StringComparer.Ordinal).Select(a => a.Id).FirstOrDefault()
            ?? areas.Where(a => a.Id != origin).OrderBy(a => a.Id, StringComparer.Ordinal).Select(a => a.Id).FirstOrDefault();
    }

    private static SeaRoute? FindRoute(FleetTheatre theatre, string from, string to) => theatre.Map.FindRoute(from, to);

    private bool QueueAiTaskForceMove(NationState nation, TaskForceState force, string destinationId)
    {
        if (FleetTheatre is not { } theatre || !IsAtTurnBoundary) return false;
        if (force.IsMain && theatre.StationFor(nation.Id) is { Position: not FleetPosition.InTransit })
            if (!TrySetAiStationOrder(nation.Id, destinationId)) return false;
        var route = FindPassableRoute(nation.Id, force.LocationId, destinationId);
        if (route is null || route.Count == 0) return false;
        force.Route = route;
        force.LegMonthsRemaining = theatre.Map.FindPassage(force.LocationId, route[0])?.Months ?? 1;
        force.InTransit = true;
        if (theatre.Map.FindPlace(destinationId)?.Kind == CampaignPlaceKind.SeaArea) force.PatrolAreaId = destinationId;
        return true;
    }
}
