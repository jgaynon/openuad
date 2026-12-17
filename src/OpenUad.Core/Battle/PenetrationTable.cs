using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenUad.Data;

namespace OpenUad.Core.Battle;

/// <summary>One <c>penetration.csv</c> row: millimetres of side and deck armour by range.</summary>
public sealed record PenetrationRow(float CaliberInch, IReadOnlyList<float> Vertical, IReadOnlyList<float> Horizontal);

public sealed class PenetrationTable
{
    private static readonly int[] VerticalKm = { 0, 1, 5, 10, 15, 20, 25, 30, 35, 40, 50 };
    private static readonly int[] HorizontalKm = { 5, 10, 15, 20, 25, 30, 35, 40, 50 };

    private readonly List<PenetrationRow> _rows;
    internal IReadOnlyList<PenetrationRow> Rows => _rows;

    public PenetrationTable(IReadOnlyList<PenetrationRow> rows)
    {
        if (rows.Count == 0) throw new ArgumentException("At least one calibre is required.", nameof(rows));
        foreach (var row in rows)
        {
            if (row.Vertical.Count != VerticalKm.Length || row.Horizontal.Count != HorizontalKm.Length)
                throw new ArgumentException($"Calibre {row.CaliberInch} needs {VerticalKm.Length} side and {HorizontalKm.Length} deck values.", nameof(rows));
        }
        _rows = rows.OrderBy(r => r.CaliberInch).ToList();
    }

    public static PenetrationTable FromGameData(LoadedGameData data)
    {
        var table = data.GetTable("penetration") ?? throw new InvalidOperationException("The penetration table is missing.");
        var rows = new List<PenetrationRow>();
        foreach (string id in table.Order)
        {
            if (id is "default" or "start") continue;
            var r = table.Rows[id];
            float Cell(string name) => float.TryParse(r.GetValueOrDefault(name, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;
            if (Cell("caliberInch") <= 0f) continue;
            rows.Add(new PenetrationRow(Cell("caliberInch"),
                VerticalKm.Select(k => Cell($"vert_{k}")).ToArray(),
                HorizontalKm.Select(k => Cell($"horiz_{k}")).ToArray()));
        }
        return new PenetrationTable(rows);
    }

    /// <summary>Linear in range and calibre. Ranges outside the table continue the line through the two nearest entries.</summary>
    public float Lookup(float caliberInch, float rangeKm, bool sideHit)
    {
        int upper = _rows.FindIndex(r => r.CaliberInch >= caliberInch);
        if (upper < 0) upper = _rows.Count - 1;
        int lower = upper > 0 && _rows[upper].CaliberInch > caliberInch ? upper - 1 : upper;
        float high = AtRange(_rows[upper], rangeKm, sideHit);
        if (lower == upper) return MathF.Max(0f, high);
        float low = AtRange(_rows[lower], rangeKm, sideHit);
        float t = (caliberInch - _rows[lower].CaliberInch) / (_rows[upper].CaliberInch - _rows[lower].CaliberInch);
        return MathF.Max(0f, low + (high - low) * t);
    }

    private static float AtRange(PenetrationRow row, float km, bool sideHit)
    {
        var keys = sideHit ? VerticalKm : HorizontalKm;
        var values = sideHit ? row.Vertical : row.Horizontal;
        int i = 0;
        while (i < keys.Length - 2 && km > keys[i + 1]) i++;
        float t = (km - keys[i]) / (keys[i + 1] - keys[i]);
        return values[i] + (values[i + 1] - values[i]) * t;
    }
}
