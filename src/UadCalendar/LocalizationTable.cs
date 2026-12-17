using System.Globalization;

namespace UadCalendar;

public sealed class LocalizationTable
{
    private readonly Dictionary<string, string[]> _activeLanguage;
    private readonly Dictionary<string, string[]> _defaultLanguage;

    public LocalizationTable(
        IReadOnlyDictionary<string, string[]> activeLanguage,
        IReadOnlyDictionary<string, string[]> defaultLanguage)
    {
        _activeLanguage = new Dictionary<string, string[]>(activeLanguage, StringComparer.Ordinal);
        _defaultLanguage = new Dictionary<string, string[]>(defaultLanguage, StringComparer.Ordinal);
    }

    public string Localize(string tag, params object[] args)
    {
        if (string.IsNullOrEmpty(tag) || tag[0] != '$')
        {
            return tag;
        }

        if (tag.Contains(';'))
        {
            string[] parts = tag.Split(';');
            if (parts.Length > 1)
            {
                tag = parts[0];
                var localizedArgs = new object[parts.Length - 1];
                for (int i = 1; i < parts.Length; i++)
                {
                    string part = parts[i];
                    localizedArgs[i - 1] = part.StartsWith('$')
                        ? Localize(part)
                        : part;
                }

                args = localizedArgs;
            }
        }

        if (!_activeLanguage.TryGetValue(tag, out string[]? options) &&
            !_defaultLanguage.TryGetValue(tag, out options))
        {
            return "#" + tag;
        }

        if (options.Length == 0)
        {
            return "#" + tag;
        }

        if (args.Length > 0)
        {
            return string.Format(CultureInfo.InvariantCulture, options[0], args);
        }

        return options[0];
    }
}
