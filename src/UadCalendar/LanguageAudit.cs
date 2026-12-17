using System.Globalization;
using System.Text;

namespace UadCalendar;

public sealed record LanguageFinding(string Code, string Key, int? Option, string Source,
    string? ComparedWith = null);

public static class LanguageAudit
{
    // Validate syntax with the same runtime used for preview. Inspect indices without
    // allocating an argument array or formatting arbitrary alignment widths.
    private static HashSet<int>? Indices(string text)
    {
#if NET8_0_OR_GREATER
        try { CompositeFormat.Parse(text); }
        catch (FormatException) { return null; }

        var indices = new HashSet<int>();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '{') continue;
            if (i + 1 < text.Length && text[i + 1] == '{')
            {
                i++;
                continue;
            }
            int start = ++i;
            while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
            if (!int.TryParse(text.AsSpan(start, i - start), NumberStyles.None,
                CultureInfo.InvariantCulture, out int index)) return null;
            indices.Add(index);
        }
        return indices;
#else
        var indices = new HashSet<int>();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '}')
            {
                if (i + 1 < text.Length && text[i + 1] == '}') { i++; continue; }
                return null;
            }
            if (text[i] != '{') continue;
            if (i + 1 < text.Length && text[i + 1] == '{') { i++; continue; }
            int start = ++i;
            while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
            if (i == start || !int.TryParse(text.AsSpan(start, i - start), NumberStyles.None,
                CultureInfo.InvariantCulture, out int index)) return null;
            while (i < text.Length && text[i] == ' ') i++;
            if (i < text.Length && text[i] == ',')
            {
                i++;
                while (i < text.Length && text[i] == ' ') i++;
                if (i < text.Length && text[i] == '-') i++;
                int alignStart = i;
                while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
                if (i == alignStart || !int.TryParse(text.AsSpan(alignStart, i - alignStart),
                    NumberStyles.None, CultureInfo.InvariantCulture, out _)) return null;
                while (i < text.Length && text[i] == ' ') i++;
            }
            if (i < text.Length && text[i] == ':')
            {
                i++;
                while (i < text.Length && text[i] != '}')
                {
                    if (text[i] == '{') return null;
                    i++;
                }
            }
            if (i >= text.Length || text[i] != '}') return null;
            indices.Add(index);
        }
        return indices;
#endif
    }

    public static IReadOnlyList<LanguageFinding> Compare(LanguagePack english, LanguagePack active,
        LanguagePack? replacements = null, LanguagePack? fill = null)
    {
        var result = new List<LanguageFinding>();
        var layers = new (string Name, LanguagePack? Pack)[]
        {
            ("override", replacements), ("active", active), ("fill", fill)
        };
        var keys = new SortedSet<string>(english.Keys, StringComparer.Ordinal);
        foreach (var layer in layers)
            if (layer.Pack != null) keys.UnionWith(layer.Pack.Keys);

        foreach (string key in keys)
        {
            var reference = english.Options(key).Select(Indices).ToArray();
            for (int i = 0; i < reference.Length; i++)
                if (reference[i] == null)
                    result.Add(new("invalid-format", key, i + 1, "english"));

            var present = layers.Where(l => l.Pack?.Contains(key) == true).ToArray();
            if (present.Length == 0)
            {
                result.Add(new("missing-translation", key, null, "english"));
                continue;
            }
            var (source, winner) = present[0];
            var values = winner!.Options(key);
            foreach (var (name, other) in present.Skip(1))
                if (!values.SequenceEqual(other!.Options(key)))
                    result.Add(new("layer-conflict", key, null, source, name));

            if (values.Count == 0) result.Add(new("no-options", key, null, source));
            for (int i = 0; i < values.Count; i++)
            {
                var actual = Indices(values[i]);
                var expected = reference.Length == 0 ? null : reference[i < reference.Length ? i : 0];
                if (actual == null)
                    result.Add(new("invalid-format", key, i + 1, source));
                else if (expected != null && !actual.SetEquals(expected))
                    result.Add(new("placeholder-mismatch", key, i + 1, source, "english"));
            }
        }
        return result.AsReadOnly();
    }
}
