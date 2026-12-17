namespace UadCalendar;

public sealed record DuplicateKey(string Key, int FirstLine, int DuplicateLine);

/// <summary>One decoded language file. Keys and option order are preserved exactly.</summary>
public sealed class LanguagePack
{
    private readonly Dictionary<string, string[]> _entries;

    private LanguagePack(Dictionary<string, string[]> entries, List<DuplicateKey> duplicates)
    {
        _entries = entries;
        Duplicates = duplicates.AsReadOnly();
    }

    public IReadOnlyList<DuplicateKey> Duplicates { get; }
    public IEnumerable<string> Keys => _entries.Keys;
    public bool Contains(string key) => _entries.ContainsKey(key);

    public IReadOnlyList<string> Options(string key) =>
        _entries.TryGetValue(key, out var values) ? Array.AsReadOnly(values) : Array.Empty<string>();

    public static LanguagePack Parse(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var entries = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var firstLines = new Dictionary<string, int>(StringComparer.Ordinal);
        var duplicates = new List<DuplicateKey>();
        int number = 0;
        while (reader.ReadLine() is string line)
        {
            number++;
            string[] fields = line.Split(';');
            string key = fields[0];
            if (!firstLines.TryAdd(key, number))
            {
                duplicates.Add(new DuplicateKey(key, firstLines[key], number));
                continue;
            }

            // Decode values after splitting. A literal ◙ belongs to a value, not a new column.
            string[] options = fields[1..];
            for (int i = 0; i < options.Length; i++)
                options[i] = options[i].Replace("\\n", "\n").Replace('◙', ';').Replace("\\t", "\t");
            entries.Add(key, options);
        }
        return new LanguagePack(entries, duplicates);
    }

    internal LocalizationTable WithFallback(LanguagePack english,
        LanguagePack? replacements = null, LanguagePack? fill = null)
    {
        if (replacements is null && fill is null)
            return new LocalizationTable(_entries, english._entries);

        var merged = new Dictionary<string, string[]>(_entries, StringComparer.Ordinal);
        if (replacements is not null)
            foreach (var (key, values) in replacements._entries)
                merged[key] = values;
        if (fill is not null)
            foreach (var (key, values) in fill._entries)
                merged.TryAdd(key, values);
        return new LocalizationTable(merged, english._entries);
    }
}
