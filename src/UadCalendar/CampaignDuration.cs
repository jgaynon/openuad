namespace UadCalendar;

public readonly record struct DurationParts(int Years, int Months);

public static class CampaignDuration
{
    public static DurationParts ComputeVanilla(int turn)
    {
        int years = turn > 12 ? turn / 12 : 0;
        int months = turn - years * 12;
        return new DurationParts(years, months);
    }

    public static DurationParts ComputeOptionalFix(int turn)
    {
        if (turn >= 12)
        {
            int years = turn / 12;
            int months = turn - years * 12;
            return new DurationParts(years, months);
        }

        return new DurationParts(0, turn);
    }
}
