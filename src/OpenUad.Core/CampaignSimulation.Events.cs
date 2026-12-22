using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>One answer shown on a pending event; the effects are applied when it is chosen.</summary>
public sealed class ActiveEventAnswer
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public float Money { get; set; }
    public float Budget { get; set; }
    public float Wealth { get; set; }
    public float Relation { get; set; }
    public float Reputation { get; set; }
    public float Respect { get; set; }
}

/// <summary>A pending event instance (only the player's pending events are kept between turns).</summary>
public sealed class ActiveEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string EventId { get; set; } = "";
    public string NationId { get; set; } = "";
    public int Turn { get; set; }
    public string? TargetNationId { get; set; }
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public List<ActiveEventAnswer> Answers { get; set; } = new();
}

public sealed partial class CampaignSimulation
{
    private sealed record EventTemplate(string Id, string Param, float Weight, string Text,
        IReadOnlyList<ActiveEventAnswer> Answers);
    private sealed record ParsedEventRow(string Id, string Type, float Weight, string Param, string Text,
        float Money, float Budget, float Wealth, float Relation, float Reputation, float Respect, bool Enabled);

    private List<EventTemplate> _events = new();
    private List<ActiveEvent> _pendingEvents = new();

    public IReadOnlyList<ActiveEvent> PendingEvents => _pendingEvents;
    public ActiveEvent? PendingPlayerEvent => _pendingEvents.FirstOrDefault(e => Nation(e.NationId)?.IsHuman == true);

    /// <summary>Loads random event definitions from the game's <c>events</c> table.</summary>
    public void ConfigureEvents(LoadedGameData data)
    {
        _events = new List<EventTemplate>();
        if (data.GetTable("events") is not { } table) return;
        var rows = new Dictionary<string, ParsedEventRow>(StringComparer.Ordinal);
        foreach (string id in table.Order)
        {
            if (id is "default" or "start") continue;
            var row = table.Rows[id];
            bool enabled = row.GetValueOrDefault("enabled", "").Trim() is not ("0" or "-1");
            if (!enabled) continue;
            string type = row.GetValueOrDefault("type", "").Trim();
            float Num(string name) => float.TryParse(row.GetValueOrDefault(name, "").Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) ? v : 0f;
            rows[id] = new ParsedEventRow(id, type, Math.Max(0f, Num("chance")),
                row.GetValueOrDefault("param", "").Trim(), EventText(row.GetValueOrDefault("text", "").Trim()),
                Num("money"), Num("budget"), Num("wealth"), Num("relation"), Num("reputation"), Num("respect"), enabled);
        }
        var answersByParent = new Dictionary<string, List<ActiveEventAnswer>>(StringComparer.Ordinal);
        foreach (var row in rows.Values.Where(r => r.Type.Equals("answer", StringComparison.OrdinalIgnoreCase)))
        {
            string parent = row.Id;
            int cut = parent.LastIndexOf('_');
            if (cut > 0) parent = parent[..cut];
            if (!answersByParent.TryGetValue(parent, out var list))
                answersByParent[parent] = list = new List<ActiveEventAnswer>();
            list.Add(new ActiveEventAnswer
            {
                Id = row.Id, Text = string.IsNullOrWhiteSpace(row.Text) ? "Continue" : row.Text,
                Money = row.Money, Budget = row.Budget, Wealth = row.Wealth, Relation = row.Relation,
                Reputation = row.Reputation, Respect = row.Respect,
            });
        }
        foreach (var row in rows.Values.Where(r => !r.Type.Equals("answer", StringComparison.OrdinalIgnoreCase)))
        {
            if (row.Weight <= 0f) continue;
            var answers = answersByParent.TryGetValue(row.Id, out var found) ? found.OrderBy(a => a.Id, StringComparer.Ordinal).ToList() : null;
            if (answers is null || answers.Count == 0)
            {
                answers = new List<ActiveEventAnswer>
                {
                    new()
                    {
                        Id = row.Id, Text = "Acknowledge", Money = row.Money, Budget = row.Budget, Wealth = row.Wealth,
                        Relation = row.Relation, Reputation = row.Reputation, Respect = row.Respect,
                    },
                };
            }
            string param = row.Param.ToLowerInvariant();
            _events.Add(new EventTemplate(row.Id, param, row.Weight,
                string.IsNullOrWhiteSpace(row.Text) ? PrettifyEvent(row.Id) : row.Text, answers));
        }
    }

    private static string PrettifyEvent(string id)
    {
        string s = id.Replace('_', ' ').Replace('-', ' ').Trim();
        if (s.Length == 0) return "Event";
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    private static string EventText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        if (!raw.StartsWith('$')) return raw;
        string s = raw.TrimStart('$');
        foreach (string prefix in new[] { "event_text_", "event_answer_", "Ui_World_" })
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) s = s[prefix.Length..];
        return PrettifyEvent(s);
    }

    private static string EventTitle(string id)
    {
        string s = id.TrimStart('$');
        foreach (string prefix in new[] { "event_name_", "event_title_", "Ui_World_" })
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) s = s[prefix.Length..];
        return PrettifyEvent(s);
    }

    /// <summary>Rolls this month's events for every major nation; the player's are left pending in interactive play.</summary>
    private int RollEventsForTurn(bool interactive, IReadOnlySet<string>? skipNations = null)
    {
        if (_events.Count == 0 || Nations.Count == 0) return 0;
        float chance = Params.GetFloat("event_chance_happen_one", 50f);
        if (chance <= 0f) return 0;
        int fired = 0;
        foreach (var nation in Nations.Where(n => n.IsMajorPower && !n.IsDisabled &&
                     skipNations?.Contains(n.Id) != true).ToList())
        {
            if (nation.IsHuman && _pendingEvents.Any(e => e.NationId == nation.Id)) continue;
            var random = new BattleRandom(AiPersonality.Mix($"events/{nation.Id}/{CurrentTurn}", RandomSeed));
            if (random.NextFloat() * 100f >= chance) continue;
            var eligible = _events.Where(e => !nation.UsedEvents.Contains(e.Id) && EventAllowed(e, nation)).ToList();
            if (eligible.Count == 0) continue;
            float total = eligible.Sum(e => e.Weight);
            if (!(total > 0f)) continue;
            float pick = random.NextFloat() * total;
            EventTemplate? chosen = null;
            foreach (var template in eligible)
            {
                pick -= template.Weight;
                if (pick <= 0f) { chosen = template; break; }
            }
            chosen ??= eligible[^1];
            nation.UsedEvents.Add(chosen.Id);
            var targets = Nations.Where(n => n.Id != nation.Id && n.IsMajorPower && !n.IsDisabled).ToList();
            var target = targets.Count == 0 ? null : targets[random.Index(targets.Count)];
            var instance = new ActiveEvent
            {
                EventId = chosen.Id, NationId = nation.Id, Turn = CurrentTurn, TargetNationId = target?.Id,
                Title = EventTitle(chosen.Id), Text = ResolveEventTags(chosen.Text, nation, target),
                Answers = chosen.Answers.Select(a => new ActiveEventAnswer
                {
                    Id = a.Id, Text = ResolveEventTags(a.Text, nation, target), Money = a.Money, Budget = a.Budget,
                    Wealth = a.Wealth, Relation = a.Relation, Reputation = a.Reputation, Respect = a.Respect,
                }).ToList(),
            };
            if (interactive && nation.IsHuman)
            {
                _pendingEvents.Add(instance);
                continue;
            }
            var answer = instance.Answers[random.Index(instance.Answers.Count)];
            string message = ApplyEventAnswer(nation, instance, answer);
            fired++;
            Report("Event", $"{nation.DisplayName}: {instance.Title} — {message}");
        }
        return fired;
    }

    private bool EventAllowed(EventTemplate template, NationState nation)
    {
        string param = template.Param;
        if (param.Length == 0) return true;
        bool atWar = Relations.Any(r => r.AtWar && (r.NationA == nation.Id || r.NationB == nation.Id));
        bool Wants(string word) => param.StartsWith(word, StringComparison.Ordinal) &&
            (param.Length == word.Length || !char.IsLetterOrDigit(param[word.Length]));
        if (Wants("war")) return atWar;
        if (Wants("peace")) return !atWar;
        return true;
    }

    private string ResolveEventTags(string text, NationState nation, NationState? target)
    {
        if (string.IsNullOrEmpty(text)) return text;
        string result = text;
        if (target is not null)
        {
            foreach (string tag in new[] { "[ENEMY]", "[FRIEND]", "[ALLIED]", "[WAR]", "[FRIENDLY]", "[MINOR]" })
                result = result.Replace(tag, target.DisplayName, StringComparison.OrdinalIgnoreCase);
        }
        foreach (string tag in new[] { "[ENEMY]", "[FRIEND]", "[ALLIED]", "[WAR]", "[FRIENDLY]", "[MINOR]" })
            result = result.Replace(tag, "another power", StringComparison.OrdinalIgnoreCase);
        result = result.Replace("(NAME)", nation.DisplayName, StringComparison.OrdinalIgnoreCase)
            .Replace("(NATION.CURRENT)", nation.DisplayName, StringComparison.OrdinalIgnoreCase);
        return result;
    }

    private string ApplyEventAnswer(NationState nation, ActiveEvent instance, ActiveEventAnswer answer)
    {
        var parts = new List<string>();
        if (answer.Money != 0f)
        {
            double monthly = EconomyEngine.ComputeMonthlyBreakdown(nation, Params).MonthlyBudget;
            double delta = monthly * answer.Money / 100.0;
            nation.Cash += delta;
            parts.Add($"cash {(delta >= 0 ? "+" : "")}${delta:N0}");
        }
        if (answer.Budget != 0f)
        {
            nation.StateBudget = Math.Max(0d, nation.StateBudget * (1 + answer.Budget / 100.0));
            parts.Add($"state budget {answer.Budget:+0;-0}%");
        }
        if (answer.Wealth != 0f)
        {
            if (nation.ImportedEconomy is { } economy)
                nation.ImportedEconomy = economy with { Wealth = economy.Wealth + answer.Wealth / 100f };
            else
                nation.StateBudget = Math.Max(0d, nation.StateBudget * (1 + answer.Wealth / 100.0));
            parts.Add($"wealth {answer.Wealth:+0;-0}%");
        }
        if (answer.Relation != 0f && instance.TargetNationId is { } targetId)
        {
            var relation = RelationOrAdd(nation.Id, targetId);
            if (relation is not null)
            {
                SetTension(relation, relation.Tension + answer.Relation, nation);
                parts.Add($"relations {answer.Relation:+0;-0}");
            }
        }
        if (answer.Reputation != 0f)
        {
            nation.Reputation += answer.Reputation;
            parts.Add($"reputation {answer.Reputation:+0;-0}");
        }
        if (answer.Respect != 0f)
        {
            nation.Unrest = Math.Clamp(nation.Unrest + answer.Respect, 0f, 100f);
            parts.Add($"unrest {answer.Respect:+0;-0}");
        }
        return parts.Count == 0 ? "acknowledged" : string.Join(", ", parts);
    }

    /// <summary>Answers a pending player event and applies its effects.</summary>
    public bool AnswerEvent(Guid eventId, string answerId, out string message)
    {
        message = "";
        int index = _pendingEvents.FindIndex(e => e.Id == eventId);
        if (index < 0) return false;
        var instance = _pendingEvents[index];
        var nation = Nation(instance.NationId);
        var answer = instance.Answers.FirstOrDefault(a => a.Id == answerId);
        if (nation is null || answer is null) return false;
        message = ApplyEventAnswer(nation, instance, answer);
        _pendingEvents.RemoveAt(index);
        Report("Event", $"{nation.DisplayName}: {instance.Title} — {message}");
        return true;
    }

    internal List<ActiveEvent> PendingEventsSnapshot() => _pendingEvents;
    internal void RestorePendingEvents(IEnumerable<ActiveEvent> events) => _pendingEvents = events.ToList();
}
