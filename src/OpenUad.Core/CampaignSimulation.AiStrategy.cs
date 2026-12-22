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
        if (_aiData is null || _aiCatalog is null) return;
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
                .OrderBy(s => s.DesignCost ?? s.Spec.Price).ThenBy(s => s.Name, StringComparer.Ordinal).FirstOrDefault();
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
        var designed = AiShipDesigner.DesignShip(_aiData, _aiCatalog, nation.Id, ship.ShipClass, year,
            $"{ship.Name} refit", random);
        if (designed is not { } result) return;
        var (target, designCost) = result;
        if (!double.IsFinite(designCost) || designCost <= 0d) return;
        float refitCost = (float)(designCost * Params.GetFloat("refit_cost_fraction", 0.4f));
        if (nation.Cash - refitCost < reserve) return;
        int months = Math.Max(1, ConstructionMonths(ship.Spec.Tonnage) / 2);
        nation.Cash -= refitCost;
        var targetSpec = target.Spec with { Name = ship.Name };
        var targetBlueprint = (target.Blueprint ?? ship.Blueprint) is { } blueprint ? blueprint with { Name = ship.Name } : null;
        nation.Fleet[index] = ship with
        {
            Refitting = true, RefitProgress = 0f, RefitPaused = false, RefitMonths = months,
            RefitSpec = targetSpec, RefitBlueprint = targetBlueprint,
            RefitHullPartName = target.HullPartName, RefitDesignCost = target.DesignCost ?? (float)designCost,
        };
        Report("Fleet", $"{nation.DisplayName} begins refitting {ship.Name} ({months} months, ${refitCost:N0}).");
    }
}
