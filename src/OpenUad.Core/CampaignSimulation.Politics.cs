using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    private void AdvanceInternalPolitics()
    {
        if (Outcome is not null) return;
        int electionPeriod = Math.Max(12, Params.GetInt("election_period_months", 48));
        foreach (var nation in Nations.Where(n => n.IsMajorPower && !n.IsDisabled).ToList())
        {
            var random = new BattleRandom(AiPersonality.Mix($"politics/{nation.Id}/{CurrentTurn}", RandomSeed));
            if (nation.GovernmentChangePenalty > 0f)
                nation.GovernmentChangePenalty = Math.Max(0f, nation.GovernmentChangePenalty - 0.01f);

            // Small party-share drift each month.
            if (nation.PartyShares.Length == 5)
            {
                float total = 0f;
                for (int i = 0; i < 5; i++)
                {
                    nation.PartyShares[i] = Math.Max(0.01f, nation.PartyShares[i] + (random.NextFloat() - 0.5f) * 0.01f);
                    total += nation.PartyShares[i];
                }
                for (int i = 0; i < 5; i++) nation.PartyShares[i] /= total;
            }

            if (nation.Unrest >= 100f)
            {
                TriggerRevolution(nation, random);
                continue;
            }

            if (nation.Government is 1 or 2 && CurrentTurn > 0 && CurrentTurn - nation.LastElectionsTurn >= electionPeriod)
                HoldElection(nation, random, urgent: false, out _);
        }
    }

    private void HoldElection(NationState nation, BattleRandom random, bool urgent, out string text)
    {
        int winner = nation.MainParty;
        if (nation.PartyShares.Length == 5)
        {
            if (urgent)
            {
                // An urgent election reshuffles the parties before the vote.
                float total = 0f;
                for (int i = 0; i < 5; i++)
                {
                    nation.PartyShares[i] = Math.Max(0.01f, nation.PartyShares[i] + (random.NextFloat() - 0.5f) * 0.25f);
                    total += nation.PartyShares[i];
                }
                for (int i = 0; i < 5; i++) nation.PartyShares[i] /= total;
            }
            winner = 0;
            for (int i = 1; i < 5; i++) if (nation.PartyShares[i] > nation.PartyShares[winner]) winner = i;
        }
        bool changedParty = winner != nation.MainParty;
        nation.MainParty = winner;
        if (urgent && nation.Government < 2) nation.Government = 2;
        nation.LastElectionsTurn = CurrentTurn;
        text = changedParty
            ? $"{PartyNameFor(nation, winner)} won the elections in {nation.DisplayName} and formed a new government."
            : $"{PartyNameFor(nation, winner)} won again and retains control of {nation.DisplayName}.";
        Report("Politics", text);
    }

    private static string PartyNameFor(NationState nation, int party) => party switch
    {
        0 => "Nationalists", 1 => "Right Wing", 2 => "Centre", 3 => "Left Wing", 4 => "Communists", _ => "Independents",
    };

    private void TriggerRevolution(NationState nation, BattleRandom random)
    {
        nation.InRevolution = true;
        nation.Unrest = 0f;
        if (nation.Government != 0)
        {
            if (nation.PartyShares.Length == 5)
            {
                float total = 0f;
                for (int i = 0; i < 5; i++)
                {
                    nation.PartyShares[i] = Math.Max(0.01f, nation.PartyShares[i] + (random.NextFloat() - 0.5f) * 0.4f);
                    total += nation.PartyShares[i];
                }
                for (int i = 0; i < 4; i++) nation.PartyShares[i] /= total;
                nation.PartyShares[4] = Math.Max(0.01f, 1f / total);
            }
        }
        HoldElection(nation, random, urgent: true, out string electionText);
        float threshold = Params.GetFloat("naval_prestige_vs_unrest_threshold", 25f);
        if (nation.Reputation > threshold)
        {
            nation.GovernmentChangePenalty = Params.GetFloat("goverment_changed_naval_funds_penalty", 0.5f);
            if (nation.ImportedEconomy is { } econ)
                nation.ImportedEconomy = econ with { GovernmentChangePenalty = nation.GovernmentChangePenalty, InRevolution = true };
            Report("Politics", $"Revolution in {nation.DisplayName}: {electionText} The admiral remains in post; naval funds penalised.");
            return;
        }
        Report("Politics", $"Revolution in {nation.DisplayName}: {electionText}");
        if (nation.IsHuman)
            FinishCampaign(CampaignEndReason.HighUnrest, false,
                $"Revolution! Unrest swept {nation.DisplayName} from power; the admiralty was replaced.");
        else
        {
            nation.GovernmentChangePenalty = Params.GetFloat("goverment_changed_naval_funds_penalty", 0.5f);
            Report("Politics", $"{nation.DisplayName} formed a new government after the revolution.");
        }
    }

    private void FinishCampaign(CampaignEndReason reason, bool playerWon, string message)
    {
        if (Outcome is not null) return;
        Outcome = new CampaignOutcome(reason, playerWon, message, CurrentTurn);
        Report("Campaign", message);
    }

    private void CheckCampaignEnd()
    {
        if (Outcome is not null) return;
        var human = Nations.FirstOrDefault(n => n.IsHuman);
        if (human is null) return;
        if (CurrentDate.Year > 1964)
        {
            FinishCampaign(CampaignEndReason.Retirement, true, "The campaign reached its final year; your admiral retires.");
            return;
        }
        bool hasProvinceData = Provinces.Count > 0;
        double bankruptLimit = Math.Max(1e9, human.StateBudget * 0.5);
        foreach (var nation in Nations.Where(n => n.IsMajorPower && !n.IsDisabled).ToArray())
        {
            bool everOwned = Provinces.Any(p => p.ControllerId == nation.Id || p.PreviousOwner == nation.Id);
            bool ownsAny = Provinces.Any(p => p.ControllerId == nation.Id);
            bool bankrupt = nation.StateBudget <= 1.0 && nation.Cash < 0 || nation.Cash < -Math.Max(bankruptLimit, nation.StateBudget * 2);
            if (bankrupt)
            {
                if (nation.IsHuman) { FinishCampaign(CampaignEndReason.TotalBankrupt, false, "The nation's budget collapsed; the campaign is over."); return; }
                nation.IsDisabled = true;
                Report("Diplomacy", $"{nation.DisplayName} was dissolved after an economic collapse.");
                continue;
            }
            if (hasProvinceData && everOwned && !ownsAny)
            {
                if (nation.IsHuman) { FinishCampaign(CampaignEndReason.TotalDefeat, false, "All your provinces were lost; the campaign is over."); return; }
                nation.IsDisabled = true;
                Report("Diplomacy", $"{nation.DisplayName} was dissolved after losing all its provinces.");
            }
        }
        if (Nations.Count(n => n.IsMajorPower && !n.IsDisabled) == 1 && !human.IsDisabled && Nations.FirstOrDefault(n => n.IsMajorPower && !n.IsDisabled) == human)
            FinishCampaign(CampaignEndReason.Victory, true, $"{human.DisplayName} stands as the sole remaining major power.");
    }
}
