using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenUad.Data;

/// <summary>
/// Typed parameter store backed by <c>params.csv</c> with exact byte-for-byte key matching
/// (preserving genuine vanilla keys with literal spaces such as <c>"peace_enemy_vp_ratio "</c>
/// and <c>"tension_ vs_enemyofally"</c>).
/// </summary>
public sealed class ParamStore
{
    private readonly Dictionary<string, string> _values;
    private static readonly Regex GroupedNumber = new(
        @"\A[+-]?[0-9]{1,3}(?:,[0-9]{3})+(?:\.[0-9]*)?(?:[eE][+-]?[0-9]+)?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public ParamStore(IReadOnlyDictionary<string, string> values)
    {
        _values = new Dictionary<string, string>(values, StringComparer.Ordinal);
    }

    public static ParamStore FromTable(CsvTable paramsTable)
    {
        var map = new Dictionary<string, string>(paramsTable.Rows.Count, StringComparer.Ordinal);
        foreach (string key in paramsTable.Order)
        {
            string? val = paramsTable.GetCell(key, "value");
            if (val is not null)
            {
                map[key] = val;
            }
        }
        return new ParamStore(map);
    }

    public int Count => _values.Count;

    /// <summary>Identifies the exact parameter keys and values, independently of insertion order.</summary>
    public string ContentFingerprint() => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(_values.OrderBy(entry => entry.Key, StringComparer.Ordinal))));

    public bool ContainsKey(string key) => _values.ContainsKey(key);

    public bool TryGetRaw(string key, out string value) => _values.TryGetValue(key, out value!);

    public float GetFloat(string key, float fallback)
    {
        if (_values.TryGetValue(key, out string? raw) &&
            !string.IsNullOrWhiteSpace(raw) &&
            TryParseNumber(raw.Trim(), out float parsed))
        {
            return parsed;
        }
        return fallback;
    }

    public int GetInt(string key, int fallback)
    {
        if (_values.TryGetValue(key, out string? raw) && !string.IsNullOrWhiteSpace(raw))
        {
            string trimmed = raw.Trim();
            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i))
            {
                return i;
            }
            if (TryParseNumber(trimmed, out float f) && (double)f >= int.MinValue && (double)f <= int.MaxValue)
            {
                return (int)f;
            }
        }
        return fallback;
    }

    private static bool TryParseNumber(string text, out float value)
    {
        NumberStyles style = NumberStyles.Float;
        if (text.Contains(',') && GroupedNumber.IsMatch(text)) style |= NumberStyles.AllowThousands;
        return float.TryParse(text, style, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
    }

    public bool GetBool(string key, bool fallback)
    {
        if (!_values.TryGetValue(key, out string? raw) || string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }
        string trimmed = raw.Trim();
        if (trimmed is "1" || trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("t", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("y", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (trimmed is "0" or "-" || trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("f", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("n", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return fallback;
    }

    public string GetString(string key, string fallback = "") =>
        _values.TryGetValue(key, out string? raw) ? raw : fallback;
}
