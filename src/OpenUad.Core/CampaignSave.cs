using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Data;

namespace OpenUad.Core;

/// <summary>One nation as stored in a campaign save.</summary>
/// <param name="BudgetBase">The stored base budget field (a negative sentinel means unset).</param>
/// <param name="ResearchedTechs">Technologies at 100% progress, including the special <c>start</c> row.</param>
public sealed record SavedNation(string Name, double Cash, double BudgetBase, double Reputation, float Respect, int Government, int MainParty,
    IReadOnlyList<string> ResearchedTechs);

/// <summary>One province as stored in a campaign save.</summary>
/// <param name="Owner">The nation that controls the province.</param>
public sealed record SavedProvince(string Name, string Owner);

/// <summary>One diplomatic relation as stored in a campaign save.</summary>
/// <param name="Score">The relation score (positive friendly, negative hostile), the same value as in <c>relationMatrix.csv</c>.</param>
public sealed record SavedRelation(string NationA, string NationB, float Score, bool AtWar);

/// <summary>One mounted part of a saved ship, in ship-local metres and degrees.</summary>
public sealed record SavedShipPart(string Name, float X, float Y, float Z, float Yaw);

/// <summary>One warship as stored in a campaign save.</summary>
/// <param name="Length">Hull length in metres (the stored hull size along Z).</param>
/// <param name="Armor">Armour by zone name, in millimetres.</param>
public sealed record SavedShip(string Name, string ShipClass, string Nation, string HullDesign, float Tonnage, int YearBuilt,
    float Length, float Beam, IReadOnlyDictionary<string, float> Armor, IReadOnlyList<SavedShipPart> Parts);

/// <summary>The parts of a decoded campaign save that OpenUAD can read so far.</summary>
public sealed record SavedCampaign(int StartYear, int Turn, IReadOnlyList<SavedNation> Nations, IReadOnlyList<SavedProvince> Provinces,
    IReadOnlyList<SavedRelation> Relations, IReadOnlyList<SavedShip> Ships);

/// <summary>
/// Reads a decoded UAD campaign save (<see cref="UadSaveReader"/>) into campaign state, following the game's
/// save field order. Read-only: it never writes a save.
/// </summary>
public static class CampaignSave
{
    // The player record writes a nil, the name, four values, budgetBase, cash, reputation, respect,
    // government and main party before the rest of the record.
    private const int NameIndex = 1, BudgetBaseIndex = 6, CashIndex = 7, ReputationIndex = 8, RespectIndex = 9, GovernmentIndex = 10, MainPartyIndex = 11;
    private const int TechnologiesIndex = 37;

    /// <summary>The players and provinces arrays in the campaign store.</summary>
    private const int PlayersIndex = 6, ProvincesIndex = 9, ShipsIndex = 13, RelationsIndex = 15;

    public static SavedCampaign Read(CampaignSaveSummary summary)
    {
        if (summary.RawArray.Count <= PlayersIndex || summary.RawArray[PlayersIndex] is not List<object?> players)
            throw new InvalidOperationException("The save has no players array.");
        var nations = new List<SavedNation>();
        foreach (var entry in players)
        {
            if (entry is not List<object?> row) continue;
            string? name = At(row, NameIndex) as string;
            if (string.IsNullOrEmpty(name)) continue;
            var researched = new List<string>();
            if (At(row, TechnologiesIndex) is List<object?> techRows)
            {
                foreach (var tech in techRows)
                {
                    if (tech is List<object?> record && record.Count > 1 && record[0] is string techName && Number(record, 1) >= 100.0)
                        researched.Add(techName);
                }
            }
            nations.Add(new SavedNation(
                name,
                Number(row, CashIndex),
                Number(row, BudgetBaseIndex),
                Number(row, ReputationIndex),
                (float)Number(row, RespectIndex),
                (int)Number(row, GovernmentIndex),
                (int)Number(row, MainPartyIndex),
                researched));
        }
        var provinces = new List<SavedProvince>();
        if (summary.RawArray.Count > ProvincesIndex && summary.RawArray[ProvincesIndex] is List<object?> provinceRows)
        {
            foreach (var entry in provinceRows)
            {
                if (entry is not List<object?> row) continue;
                string? name = At(row, 1) as string;
                string? owner = At(row, 2) as string;
                if (!string.IsNullOrEmpty(name)) provinces.Add(new SavedProvince(name, owner ?? ""));
            }
        }
        var relations = new List<SavedRelation>();
        if (summary.RawArray.Count > RelationsIndex && summary.RawArray[RelationsIndex] is List<object?> relationRows)
        {
            foreach (var entry in relationRows)
            {
                if (entry is not List<object?> row) continue;
                string? a = At(row, 1) as string, b = At(row, 2) as string;
                if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) continue;
                relations.Add(new SavedRelation(a, b, (float)Number(row, 3), At(row, 4) is true));
            }
        }
        var ships = new List<SavedShip>();
        if (summary.RawArray.Count > ShipsIndex && summary.RawArray[ShipsIndex] is List<object?> shipRows)
        {
            foreach (var entry in shipRows)
            {
                if (entry is not List<object?> row) continue;
                string? name = At(row, 60) as string, cls = At(row, 3) as string, nation = At(row, 62) as String;
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(cls)) continue;
                var armor = new Dictionary<string, float>(StringComparer.Ordinal);
                if (At(row, 31) is List<object?> armorRows)
                {
                    foreach (var a in armorRows)
                    {
                        if (a is List<object?> pair && pair.Count >= 2 && pair[0] is int zone)
                            armor[ArmorZone(zone)] = (float)Number(pair, 1);
                    }
                }
                var parts = new List<SavedShipPart>();
                if (At(row, 34) is List<object?> partRows)
                {
                    foreach (var part in partRows)
                    {
                        if (part is not List<object?> record || record.Count < 5) continue;
                        if (record[1] is not string partName || record[3] is not List<object?> position || position.Count < 3)
                            continue;
                        var rotation = record[4] as List<object?>; // x, y, z, w
                        // Unity yaw of the part: the direction of its forward axis (quaternion x, y, z, w).
                        float yaw = rotation is { Count: >= 4 }
                            ? MathF.Atan2(2f * (Quat(rotation, 0) * Quat(rotation, 2) + Quat(rotation, 3) * Quat(rotation, 1)),
                                1f - 2f * (Quat(rotation, 0) * Quat(rotation, 0) + Quat(rotation, 1) * Quat(rotation, 1))) * 180f / MathF.PI
                            : 0f;
                        parts.Add(new SavedShipPart(partName, (float)Number(position, 0), (float)Number(position, 1),
                            (float)Number(position, 2), yaw));
                    }
                }
                ships.Add(new SavedShip(name, cls, nation ?? "", At(row, 10) as string ?? "",
                    (float)Number(row, 15), (int)Number(row, 88),
                    (float)Number(row, 11), (float)Number(row, 12), armor, parts));
            }
        }
        return new SavedCampaign(summary.StartYear ?? 0, summary.CurrentTurn ?? 0, nations, provinces, relations, ships);
    }

    /// <summary>The armour-zone names, by index.</summary>
    private static readonly string[] ArmorZones =
    {
        "Invalid", "None", "Belt", "BeltBow", "BeltStern", "Deck", "DeckBow", "DeckStern", "ConningTower",
        "Superstructure", "TurretTop", "TurretSide", "Barbette", "InnerBelt_1st", "InnerBelt_2nd", "InnerBelt_3rd",
        "InnerDeck_1st", "InnerDeck_2nd", "InnerDeck_3rd",
    };

    public static string ArmorZone(int zone) => zone >= 0 && zone < ArmorZones.Length ? ArmorZones[zone] : $"Zone{zone}";

    private static float Quat(IReadOnlyList<object?> q, int index) => (float)Number(q, index);

    private static object? At(IReadOnlyList<object?> row, int index) => index < row.Count ? row[index] : null;

    private static double Number(IReadOnlyList<object?> row, int index) => At(row, index) switch
    {
        int i => i,
        long l => l,
        ulong u => u,
        float f => f,
        double d => d,
        _ => 0.0,
    };
}
