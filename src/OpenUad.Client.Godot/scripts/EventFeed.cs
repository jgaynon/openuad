using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenUad.Client.Godot;

/// <summary>Structured campaign event/notification feed rendered by the map Log card.</summary>
public sealed class EventFeed
{
    public sealed record Entry(string Period, string Category, string Text, bool Important = false);

    private readonly List<Entry> _entries = new();
    public IReadOnlyList<Entry> Entries => _entries;

    public void Clear() => _entries.Clear();

    public void Add(string period, string category, string text, bool important = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _entries.Add(new Entry(period ?? "", category ?? "Campaign", text.Trim(), important));
        if (_entries.Count > 200) _entries.RemoveRange(0, _entries.Count - 200);
    }

    public void AddLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        string period = "", text = line.Trim();
        int separator = text.IndexOf(" - ", StringComparison.Ordinal);
        if (separator > 0 && separator <= 24)
        {
            period = text[..separator];
            text = text[(separator + 3)..];
        }
        Add(period, InferCategory(text), text, InferImportant(text));
    }

    public static string InferCategory(string text)
    {
        string lower = text.ToLowerInvariant();
        if (lower.Contains("peace") || lower.Contains("war declared") || lower.Contains("alliance") || lower.Contains("declared war"))
            return "Diplomacy";
        if (lower.Contains("battle") || lower.Contains("sunk") || lower.Contains("sank") || lower.Contains("torpedo"))
            return "Battle";
        if (lower.Contains("research") || lower.Contains("technology") || lower.Contains("researched"))
            return "Research";
        if (lower.Contains("treasury") || lower.Contains("cash") || lower.Contains("income") || lower.Contains("budget") ||
            lower.Contains("funds") || lower.Contains("autosaved") || lower.Contains("order"))
            return "Economy";
        return "Campaign";
    }

    public static bool InferImportant(string text)
    {
        string lower = text.ToLowerInvariant();
        return lower.Contains("battle") || lower.Contains("war") || lower.Contains("peace") ||
               lower.Contains("research completed") || lower.Contains("sunk");
    }

    public static string CategoryColor(string category) => category switch
    {
        "Battle" => "#ff9a7a",
        "Research" => "#8fc4ff",
        "Economy" => "#9bd18f",
        "Diplomacy" => "#e6c36a",
        "Turn" => "#d9b877",
        "System" => "#b7ad99",
        _ => "#d8ccb0",
    };

    public string ToBbcode(int max = 80)
    {
        if (_entries.Count == 0) return "[color=#b7ad99]No dispatches yet.[/color]";
        return string.Join("\n", _entries.Skip(Math.Max(0, _entries.Count - max)).Select(entry =>
        {
            string period = string.IsNullOrEmpty(entry.Period) ? "" : $"[color=#9c9484]{Escape(entry.Period)}[/color] ";
            string category = $"[color={CategoryColor(entry.Category)}]{Escape(entry.Category.ToUpperInvariant())}[/color]";
            string text = entry.Important ? "#fff3d6" : "#e8e0cc";
            return $"{period}{category}  [color={text}]{Escape(entry.Text)}[/color]";
        }));
    }

    private static string Escape(string text) => text.Replace("[", "[lb]");
}
