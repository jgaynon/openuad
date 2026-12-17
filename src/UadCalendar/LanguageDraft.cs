namespace UadCalendar;

/// <summary>Editable override layer. The original packs and source files never change.</summary>
public sealed class LanguageDraft
{
    private sealed record Edit(string Key, string[]? Before, string[]? After);
    private readonly LanguagePack _english;
    private readonly LanguagePack _active;
    private readonly SortedDictionary<string, string[]> _changes = new(StringComparer.Ordinal);
    private readonly Stack<Edit> _undo = new();
    private readonly Stack<Edit> _redo = new();

    public LanguageDraft(LanguagePack english, LanguagePack active)
    {
        _english = english ?? throw new ArgumentNullException(nameof(english));
        _active = active ?? throw new ArgumentNullException(nameof(active));
    }

    /// <summary>
    /// Reopens a previously exported overlay pack on top of the original English and
    /// active language packs without modifying either baseline pack. Entries matching
    /// the active baseline are omitted from <see cref="ChangedKeys"/>.
    /// </summary>
    public static LanguageDraft ReopenOverlay(LanguagePack english, LanguagePack active, LanguagePack overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        var draft = new LanguageDraft(english, active);
        foreach (string key in overlay.Keys)
        {
            var values = overlay.Options(key);
            if (values.Count == 0)
            {
                continue;
            }
            if (!active.Options(key).SequenceEqual(values))
            {
                draft._changes[key] = values.ToArray();
            }
        }
        return draft;
    }

    public bool CanUndo => _undo.Count != 0;
    public bool CanRedo => _redo.Count != 0;
    public IEnumerable<string> ChangedKeys => _changes.Keys;

    public IReadOnlyList<string> Options(string key) =>
        _changes.TryGetValue(key, out var values) ? Array.AsReadOnly(values) : _active.Options(key);

    public void Set(string key, params string[] options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrEmpty(key) || key.IndexOfAny([';', '\r', '\n']) >= 0)
            throw new ArgumentException("Expected a nonempty single-field key.", nameof(key));
        if (options.Length == 0 || options.Any(v => v is null || v.Contains('\r') || v.Contains('◙')
            || v.Contains("\\n") || v.Contains("\\t")))
            throw new ArgumentException("Supply decoded values that can round-trip through .lng.", nameof(options));
        if (Options(key).SequenceEqual(options)) return;
        Change(key, _active.Options(key).SequenceEqual(options) ? null : options.ToArray());
    }

    public void Revert(string key)
    {
        if (_changes.ContainsKey(key)) Change(key, null);
    }

    private void Change(string key, string[]? after)
    {
        _changes.TryGetValue(key, out var before);
        _undo.Push(new Edit(key, before, after));
        _redo.Clear();
        Apply(key, after);
    }

    private void Apply(string key, string[]? values)
    {
        if (values == null) _changes.Remove(key);
        else _changes[key] = values;
    }

    public bool Undo()
    {
        if (!_undo.TryPop(out var edit)) return false;
        Apply(edit.Key, edit.Before);
        _redo.Push(edit);
        return true;
    }

    public bool Redo()
    {
        if (!_redo.TryPop(out var edit)) return false;
        Apply(edit.Key, edit.After);
        _undo.Push(edit);
        return true;
    }

    private static string Encode(string value) =>
        value.Replace(";", "◙").Replace("\n", "\\n").Replace("\t", "\\t");

    // Serialize only edited keys. Preserve every original option on untouched keys.
    public string OverrideText() => string.Concat(_changes.Select(pair =>
        pair.Key + ";" + string.Join(';', pair.Value.Select(Encode)) + "\n"));

    public LanguagePack Snapshot() => LanguagePack.Parse(new StringReader(OverrideText()));

    public IReadOnlyList<LanguageFinding> Validate() =>
        LanguageAudit.Compare(_english, _active, Snapshot());

    public LocalizationSession Preview()
    {
        var session = new LocalizationSession(_english);
        session.Select(_active, Snapshot());
        return session;
    }
}
