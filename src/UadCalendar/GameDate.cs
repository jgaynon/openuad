using System.Globalization;

namespace UadCalendar;

public struct GameDate : IComparable<GameDate>, IEquatable<GameDate>
{
    public int Turn;

    public GameDate(int turn)
    {
        Turn = turn;
    }

    public int NextTurn()
    {
        return ++Turn;
    }

    public int MonthsPassedSince(GameDate earlier)
    {
        return Turn - earlier.Turn;
    }

    public float YearsPassedSince(GameDate earlier)
    {
        return (float)(Turn - earlier.Turn) / 12.0f;
    }

    public int CompareTo(GameDate other)
    {
        return Turn.CompareTo(other.Turn);
    }

    public DateTime AsDate(int startYear)
    {
        return new DateTime(startYear, 1, 1).AddMonths(Turn);
    }

    public string Format(int startYear, bool onlyYear, Func<string, string> localize)
    {
        DateTime date = AsDate(startYear);
        string year = date.ToString("yyyy", CultureInfo.InvariantCulture);
        if (onlyYear)
        {
            return year;
        }

        string monthKey = "$month_" + date.ToString("MMMM", CultureInfo.InvariantCulture);
        string localizedMonth = localize(monthKey);
        return localizedMonth + " " + year;
    }

    public string Format(int startYear, Func<string, string> localize)
    {
        return Format(startYear, false, localize);
    }

    public bool Equals(GameDate other)
    {
        return Turn == other.Turn;
    }

    public override bool Equals(object? obj)
    {
        return obj is GameDate other && Equals(other);
    }

    public override int GetHashCode()
    {
        return Turn;
    }

    public static bool operator ==(GameDate left, GameDate right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(GameDate left, GameDate right)
    {
        return !left.Equals(right);
    }
}
