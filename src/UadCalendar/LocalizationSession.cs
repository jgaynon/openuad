namespace UadCalendar;

/// <summary>Offline selection with deterministic first-option lookup and English fallback.</summary>
public sealed class LocalizationSession
{
    private readonly LanguagePack _english;
    private LocalizationTable _table;

    public LocalizationSession(LanguagePack english)
    {
        ArgumentNullException.ThrowIfNull(english);
        _english = english;
        _table = english.WithFallback(english);
    }

    public void Select(LanguagePack active, LanguagePack? replacements = null, LanguagePack? fill = null)
    {
        ArgumentNullException.ThrowIfNull(active);
        _table = active.WithFallback(_english, replacements, fill);
    }

    public string Localize(string tag, params object[] args) => _table.Localize(tag, args);

    public string FormatDate(int startYear, int turn) =>
        new GameDate(turn).Format(startYear, tag => _table.Localize(tag));
}
