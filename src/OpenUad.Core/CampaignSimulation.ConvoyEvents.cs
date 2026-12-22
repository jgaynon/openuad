using System;
using System.Linq;
using OpenUad.Core.Battle;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    /// <summary>
    /// Monthly random convoy/transport losses for nations under naval threat: an at-war enemy with submarines, an
    /// active blockade, or a fleet on patrol rolls <c>tr_loss_event_chance</c>; a triggered event loses transports
    /// scaled by <c>base_tr_loss</c>/<c>unrestricted_tr_losses_min</c> and feeds the normal transport-loss economy.
    /// </summary>
    private void AdvanceRandomConvoyEvents()
    {
        if (CurrentTurn <= 0) return;
        float eventChance = Params.GetFloat("tr_loss_event_chance", 0f) / 100f;
        float baseLoss = Params.GetFloat("base_tr_loss", 1f);
        if (eventChance <= 0f || baseLoss <= 0f) return;
        foreach (var nation in Nations.Where(n => n.IsMajorPower && !n.IsDisabled).ToArray())
        {
            var enemies = Relations.Where(r => r.AtWar && (r.NationA == nation.Id || r.NationB == nation.Id))
                .Select(r => Nation(r.NationA == nation.Id ? r.NationB : r.NationA))
                .Where(n => n is not null && !n.IsDisabled)
                .Select(n => n!).ToList();
            if (enemies.Count == 0) continue;
            bool threatened = enemies.Any(enemy =>
                enemy.Submarines.Any(s => !s.Mothballed && s.Condition > 0f) ||
                Blockades.Any(b => b.Active && b.BlockaderId == enemy.Id && b.BlockedId == nation.Id) ||
                (FleetTheatre is { } theatre && theatre.StationFor(enemy.Id) is { Position: FleetPosition.PatrolArea }));
            if (!threatened) continue;
            double development = Provinces.Where(p => p.ControllerId == nation.Id).Sum(p => (double)p.Development);
            float developmentFactor = Math.Clamp(1f + (float)(development * Params.GetFloat("tr_loss_development", 100000f) / 1e8f), 0.5f, 2f);
            float chance = Math.Clamp(eventChance * developmentFactor, 0f, 1f);
            var random = new BattleRandom(AiPersonality.Mix($"convoy-loss/{nation.Id}/{CurrentTurn}", RandomSeed));
            if (random.NextFloat() >= chance) continue;
            int losses = Math.Max(1, (int)MathF.Round(Math.Max(1f, Params.GetFloat("unrestricted_tr_losses_min", 2.5f)) *
                baseLoss * (0.5f + random.NextFloat() * 0.5f)));
            var enemy = enemies[random.Index(enemies.Count)];
            float capacityBefore = nation.TransportCapacity;
            for (int i = 0; i < losses; i++)
            {
                float displacement = 10_000f + random.NextFloat() * 10_000f;
                ApplyTransportShipLoss(nation, enemy, displacement);
            }
            nation.ConvoyLossEvents++;
            nation.ConvoyEventTransportsLost += losses;
            nation.LastConvoyLossTurn = CurrentTurn;
            Report("Trade", $"{nation.DisplayName} lost {losses} transport{(losses == 1 ? "" : "s")} to enemy raiders " +
                $"(-{MathF.Max(0f, capacityBefore - nation.TransportCapacity):F1}% transport capacity).");
        }
    }
}
