using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    /// <summary>
    /// Advances medium/minor nations one month: income growth, simple research levels, naval construction from
    /// province income and dissolution when a minor has no home provinces left. Deterministic and save-friendly.
    /// </summary>
    private void AdvanceMinorNations()
    {
        if (MinorNations.Count == 0) return;
        double growth = Params.GetFloat("minor_nation_income_growth", 0.001f);
        double researchRate = Params.GetFloat("minor_nation_research_rate", 0.06f);
        double shipMonths = Math.Max(1f, Params.GetFloat("minor_nation_fleet_build_months", 18f));
        int maxShips = Math.Max(1, Params.GetInt("minor_nation_max_ships", 8));
        for (int i = 0; i < MinorNations.Count; i++)
        {
            var minor = MinorNations[i];
            if (minor.IsDissolved) continue;
            int provinceCount = minor.ProvinceCount;
            if (minor.HasProvinceObjects)
                provinceCount = Provinces.Count(p => string.Equals(p.ControllerId, minor.Id, StringComparison.Ordinal));
            if (provinceCount <= 0 || minor.Unrest >= 100f)
            {
                DissolveMinorNationCore(i, provinceCount <= 0 ? "lost all home provinces" : "collapsed in unrest");
                continue;
            }
            double tradeBonus = MinorTradeIncomeBonus(minor.Id);
            double income = Math.Max(0, minor.ProvinceIncome + tradeBonus) * (1 + growth + minor.ResearchLevel * 0.0005);
            int level = minor.ResearchLevel;
            float progress = minor.ResearchProgress + (float)Math.Max(0, researchRate);
            while (progress >= 1f)
            {
                progress -= 1f;
                level++;
            }
            int ships = minor.Ships;
            float build = minor.FleetBuildProgress + (float)(1.0 / shipMonths) * (1f + level * 0.08f);
            int cap = maxShips + level;
            while (build >= 1f && ships < cap)
            {
                build -= 1f;
                ships++;
            }
            if (ships >= cap) build = Math.Min(build, 0.999f);
            float fleetPower = ships * (400f + level * 75f);
            MinorNations[i] = minor with
            {
                ProvinceIncome = income,
                ProvinceCount = provinceCount,
                ResearchLevel = level,
                ResearchProgress = progress,
                Ships = ships,
                FleetBuildProgress = build,
                FleetPower = fleetPower,
                LastProgressTurn = Math.Max(0, CurrentTurn),
            };
        }
    }

    /// <summary>Monthly extra income a minor receives from its minor trade agreements (share of partners' income).</summary>
    public double MinorTradeIncomeBonus(string minorId)
    {
        if (MinorNationById(minorId) is not { IsDissolved: false }) return 0d;
        double share = Math.Max(0f, Params.GetFloat("minor_trade_income_share", 0.02f));
        if (share <= 0d) return 0d;
        double bonus = 0d;
        foreach (string partnerId in MinorTradePartners(minorId))
        {
            if (IsMinorAtWarWith(minorId, partnerId) || IsMinorAtWarWith(partnerId, minorId) ||
                IsMinorHostileTo(minorId, partnerId) || IsMinorHostileTo(partnerId, minorId)) continue;
            var partner = MinorNationById(partnerId);
            if (partner is { IsDissolved: false }) bonus += Math.Max(0d, partner.ProvinceIncome) * share;
        }
        return bonus;
    }

    /// <summary>Fleet power of the minor allies attached to a major nation, included in blockade strength.</summary>
    public float MinorAllianceFleetPower(string majorId)
    {
        float total = 0f;
        foreach (var alliance in MinorAlliances)
        {
            if (alliance.Major != majorId) continue;
            var minor = MinorNations.FirstOrDefault(m => string.Equals(m.Id, alliance.Minor, StringComparison.Ordinal));
            if (minor is { IsDissolved: false }) total += minor.FleetPower;
        }
        return total;
    }

    /// <summary>Dissolves a medium/minor nation by id (for example after losing its last home province).</summary>
    public bool TryDissolveMinorNation(string minorId, string reason = "lost all home provinces")
    {
        int index = MinorNations.FindIndex(m => string.Equals(m.Id, minorId, StringComparison.Ordinal));
        if (index < 0 || MinorNations[index].IsDissolved) return false;
        DissolveMinorNationCore(index, reason);
        return true;
    }

    private void DissolveMinorNationCore(int index, string reason)
    {
        var minor = MinorNations[index];
        MinorNations[index] = minor with { IsDissolved = true, Ships = 0, FleetPower = 0f };
        MinorPacts.RemoveAll(p => string.Equals(p.First, minor.Id, StringComparison.Ordinal) ||
            string.Equals(p.Second, minor.Id, StringComparison.Ordinal));
        for (int i = MinorAlliances.Count - 1; i >= 0; i--)
        {
            var alliance = MinorAlliances[i];
            if (alliance.Minor != minor.Id) continue;
            if (Nation(alliance.Major) is { } major)
                major.StateBudget = Math.Max(0, major.StateBudget - alliance.BudgetShare);
            MinorAlliances.RemoveAt(i);
        }
        Report("Diplomacy", $"{minor.DisplayName} was dissolved after it {reason}.");
    }
}
