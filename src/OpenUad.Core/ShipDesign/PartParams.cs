using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenUad.Core.ShipDesign;

/// <summary>
/// The <c>param</c> column of <c>parts.csv</c>: comma-separated tags and calls such as <c>type(bc)</c>,
/// <c>var(stern_flat;mounts_b)</c> and <c>need(BC_Hood;BC_Super)</c>. A name may be repeated.
/// </summary>
public sealed class PartParams
{
    public static readonly PartParams Empty = new(new HashSet<string>(), new List<(string, string[])>());

    private readonly List<(string Name, string[] Args)> _calls;

    private PartParams(HashSet<string> tags, List<(string, string[])> calls)
    {
        Tags = tags;
        _calls = calls;
    }

    public IReadOnlySet<string> Tags { get; }

    public IEnumerable<string[]> Calls(string name) => _calls.Where(c => c.Name == name).Select(c => c.Args);
    internal IReadOnlyList<(string Name, string[] Args)> AllCalls => _calls;
    internal string? FirstArgument => _calls.Count == 0 ? null : _calls[0].Args.FirstOrDefault();

    /// <summary>The hull class token, such as <c>bb</c>, from <c>type(...)</c>.</summary>
    public string ShipType => Calls("type").FirstOrDefault()?.FirstOrDefault() ?? "";

    public IReadOnlyList<string> Variations => Calls("var").SelectMany(a => a).ToArray();

    /// <summary>The newest <c>gN</c> generation tag, or 0.</summary>
    public int Generation
    {
        get
        {
            int best = 0;
            foreach (string t in Tags)
            {
                if (t.Length == 2 && t[0] == 'g' && char.IsAsciiDigit(t[1])) best = Math.Max(best, t[1] - '0');
            }
            return best;
        }
    }

    /// <summary>Every <c>need(a;b)</c> must be met by at least one of its options among the hull's tags.</summary>
    public bool AreNeedsMetBy(PartParams hull) =>
        Calls("need").All(options => options.Any(o => hull.Tags.Contains(o) || o.Equals(hull.ShipType, StringComparison.OrdinalIgnoreCase)));

    public static PartParams Parse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Empty;
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var calls = new List<(string, string[])>();
        foreach (string item in SplitTopLevel(raw))
        {
            int open = item.IndexOf('(');
            if (open <= 0)
            {
                tags.Add(item);
                continue;
            }
            int close = item.LastIndexOf(')');
            string inner = item[(open + 1)..(close > open ? close : item.Length)];
            calls.Add((item[..open].Trim(), inner.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
        }
        return new PartParams(tags, calls);
    }

    public static IReadOnlyDictionary<string, float> ParseStats(string raw)
    {
        var stats = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var (name, args) in Parse(raw)._calls)
        {
            if (args.Length > 0 && float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) stats[name] = v;
        }
        return stats;
    }

    private static IEnumerable<string> SplitTopLevel(string raw)
    {
        int depth = 0, start = 0;
        for (int i = 0; i <= raw.Length; i++)
        {
            if (i < raw.Length)
            {
                if (raw[i] == '(') depth++;
                else if (raw[i] == ')') depth = Math.Max(0, depth - 1);
                if (raw[i] != ',' || depth > 0) continue;
            }
            string item = raw[start..i].Trim();
            start = i + 1;
            if (item.Length > 0) yield return item;
        }
    }
}
