namespace UadCalendar;

public static class CampaignPrewarm
{
    public const float DefaultFleetGenerationYears = 5.0f;

    public static int ComputeInitialTurn(float fleetGenerationYears)
    {
        return -(int)(fleetGenerationYears * 12.0f);
    }

    public static IReadOnlyList<int> PrewarmSequence(float fleetGenerationYears)
    {
        int initial = ComputeInitialTurn(fleetGenerationYears);
        if (initial >= 0)
        {
            return Array.Empty<int>();
        }

        var turns = new List<int>(-initial);
        for (int turn = initial; turn < 0; turn++)
        {
            turns.Add(turn);
        }

        return turns;
    }
}
