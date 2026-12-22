namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    private const int UnitRollSteps = 1 << 24;

    /// <summary>A uniform roll from 0 to 1 drawn from the campaign's recorded random stream.</summary>
    private double NextCampaignUnit() => NextCampaignInt(UnitRollSteps + 1) / (double)UnitRollSteps;

    /// <summary>
    /// The month's minor alliance changes. Each unallied minor with a port, taken in random order, is courted by a random
    /// major; it joins at the base chance, or the base plus the liked bonus when that major likes it. Then an alliance
    /// lapses when its major's unrest is at its limit, or, after a year, at the departure chance while unrest is high.
    /// Joining adds a share of the minor's province income to the major's state budget; leaving takes it away.
    /// </summary>
    private void UpdateMinorAlliances(IReadOnlyDictionary<string, NationState> byId)
    {
        if (MinorNations.Count == 0) return;
        var majors = Nations.Where(n => n.IsMajorPower).ToList();
        if (majors.Count == 0) return;
        double baseChance = Params.GetFloat("minor_ally_event_chance_base", 0.05f);
        double likedChance = Params.GetFloat("minor_ally_event_chance_liked", 1f);
        double incomeShare = Params.GetFloat("medium_nation_province_income_percent", 0.1f);
        double departChance = Params.GetFloat("minor_ally_depart_chance", 0.2f);

        var allied = MinorAlliances.Select(a => a.Minor).ToHashSet(StringComparer.Ordinal);
        var order = MinorNations.ToList();
        for (int i = order.Count - 1; i > 0; i--)
        {
            int j = NextCampaignInt(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }
        foreach (var minor in order)
        {
            if (minor.IsDissolved || !minor.HasPorts || allied.Contains(minor.Id)) continue;
            var major = majors[NextCampaignInt(majors.Count)];
            double chance = baseChance + (major.LikedNations.Contains(minor.Id, StringComparer.Ordinal) ? likedChance : 0);
            if (NextCampaignUnit() > chance) continue;
            double share = incomeShare * minor.ProvinceIncome;
            MinorAlliances.Add(new MinorAllianceState(major.Id, minor.Id, Math.Max(0, CurrentTurn), share));
            major.StateBudget += share;
            Report("Diplomacy", $"{minor.DisplayName} joined {major.DisplayName}'s sphere of influence.");
        }

        for (int i = 0; i < MinorAlliances.Count; i++)
        {
            var alliance = MinorAlliances[i];
            bool lapses;
            if (!byId.TryGetValue(alliance.Major, out var major)) lapses = true;
            else
                lapses = major.IsDisabled || major.Unrest == 100f ||
                    (CurrentTurn - alliance.FormedTurn >= 12 && NextCampaignUnit() <= departChance && major.Unrest > 50f) ||
                    MinorNations.FirstOrDefault(m => string.Equals(m.Id, alliance.Minor, StringComparison.Ordinal)) is null or { IsDissolved: true };
            if (!lapses) continue;
            if (major is not null) major.StateBudget = Math.Max(0, major.StateBudget - alliance.BudgetShare);
            MinorAlliances.RemoveAt(i--);
        }
    }
}
