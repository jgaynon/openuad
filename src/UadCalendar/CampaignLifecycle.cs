namespace UadCalendar;

public static class CampaignLifecycle
{
    public const int MinStartYear = 1890;
    public const int DefaultMaxStartYear = 1940;
    public const int FormulasMaxYear = 1960;
    public const int RetirementYear = 1965;

    public static bool IsRetirementYear(int startYear, GameDate date)
    {
        return date.AsDate(startYear).Year >= RetirementYear;
    }

    public static bool IsCreatingOwnShipsStage(GameDate currentDate, bool createOwnFleet)
    {
        return currentDate.Turn == 0 && createOwnFleet;
    }

    public static int ResolveStartYear(int requestedStartYear, int fallbackStartYear = 1900)
    {
        return requestedStartYear == -1 ? fallbackStartYear : requestedStartYear;
    }
}
