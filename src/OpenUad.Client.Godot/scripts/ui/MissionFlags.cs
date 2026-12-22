using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>Colour and orientation definitions for the 3D mission flag tokens flown by ships in tactical battles.</summary>
public static class MissionFlags
{
    private readonly record struct FlagDesign(Color[] Stripes, bool Vertical);

    private static readonly Dictionary<string, FlagDesign> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["confederacy"] = new(new[] { new Color(0.72f, 0.12f, 0.15f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["csa"] = new(new[] { new Color(0.72f, 0.12f, 0.15f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["union"] = new(new[] { new Color(0.13f, 0.25f, 0.55f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["usa"] = new(new[] { new Color(0.13f, 0.25f, 0.55f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["united_states"] = new(new[] { new Color(0.13f, 0.25f, 0.55f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["britain"] = new(new[] { new Color(0.10f, 0.18f, 0.44f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["uk"] = new(new[] { new Color(0.10f, 0.18f, 0.44f), new Color(0.94f, 0.93f, 0.88f), new Color(0.72f, 0.12f, 0.15f) }, false),
        ["germany"] = new(new[] { new Color(0.08f, 0.08f, 0.08f), new Color(0.94f, 0.93f, 0.88f), new Color(0.65f, 0.10f, 0.10f) }, false),
        ["france"] = new(new[] { new Color(0.10f, 0.22f, 0.60f), new Color(0.95f, 0.95f, 0.92f), new Color(0.75f, 0.12f, 0.14f) }, true),
        ["italy"] = new(new[] { new Color(0.12f, 0.52f, 0.22f), new Color(0.95f, 0.95f, 0.92f), new Color(0.75f, 0.12f, 0.14f) }, true),
        ["russia"] = new(new[] { new Color(0.95f, 0.95f, 0.92f), new Color(0.12f, 0.24f, 0.56f), new Color(0.70f, 0.10f, 0.12f) }, false),
        ["japan"] = new(new[] { new Color(0.95f, 0.95f, 0.92f), new Color(0.78f, 0.12f, 0.16f), new Color(0.95f, 0.95f, 0.92f) }, false),
        ["spain"] = new(new[] { new Color(0.72f, 0.12f, 0.14f), new Color(0.93f, 0.76f, 0.16f), new Color(0.72f, 0.12f, 0.14f) }, false),
        ["austria"] = new(new[] { new Color(0.10f, 0.10f, 0.10f), new Color(0.93f, 0.76f, 0.16f), new Color(0.60f, 0.10f, 0.10f) }, false),
        ["china"] = new(new[] { new Color(0.75f, 0.12f, 0.14f), new Color(0.93f, 0.78f, 0.16f), new Color(0.75f, 0.12f, 0.14f) }, false),
    };

    /// <summary>Candidate game flag directories under an installation root, if present.</summary>
    public static IReadOnlyList<string> DefaultDirectories(string? installRoot)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(installRoot)) return list;
        list.Add(Path.Combine(installRoot, "Flags"));
        list.Add(Path.Combine(installRoot, "Ultimate Admiral Dreadnoughts_Data", "StreamingAssets", "Flags"));
        return list;
    }

    /// <summary>
    /// Finds a vanilla flag image for a token (jack variants preferred, then exact token, then civil),
    /// returning null when no matching file exists so callers keep the code-drawn fallback.
    /// </summary>
    public static string? ResolveTexturePath(string? token, IReadOnlyList<string>? directories)
    {
        if (string.IsNullOrWhiteSpace(token) || directories is null) return null;
        string key = NormalizeFlagKey(token);
        if (key.Length == 0) return null;
        string? best = null;
        int bestRank = int.MaxValue;
        foreach (string directory in directories.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            if (!Directory.Exists(directory)) continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(directory))
                {
                    string extension = Path.GetExtension(file).ToLowerInvariant();
                    if (extension is not (".png" or ".jpg" or ".jpeg")) continue;
                    string stem = NormalizeFlagKey(Path.GetFileNameWithoutExtension(file));
                    int rank = stem == key ? 0
                        : stem == key + "jack" || stem == key + "naval" || stem == key + "navaljack" ? 1
                        : stem == key + "civil" ? 2 : int.MaxValue;
                    if (rank == int.MaxValue) continue;
                    if (rank < bestRank || (rank == bestRank &&
                        string.CompareOrdinal(file.ToLowerInvariant(), best?.ToLowerInvariant()) < 0))
                    {
                        bestRank = rank;
                        best = file;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Ignore unreadable flag folders and keep the fallback token.
            }
        }
        return best;
    }

    /// <summary>Loads a vanilla flag texture when available; null means use the code-drawn stripe token.</summary>
    public static Texture2D? TryLoadTexture(string? token, IReadOnlyList<string>? directories)
    {
        string? path = ResolveTexturePath(token, directories);
        if (path is null) return null;
        try
        {
            var image = new Image();
            if (image.Load(path) != Error.Ok || image.IsEmpty()) return null;
            return ImageTexture.CreateFromImage(image);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string NormalizeFlagKey(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Display label for a mission flag token ("custom_flag" becomes "Custom Flag").</summary>
    public static string DisplayName(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return "Default";
        string[] words = token.Trim().Replace('-', '_').Split('_', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
            if (words[i].Length > 0) words[i] = char.ToUpperInvariant(words[i][0]) + words[i][1..].ToLowerInvariant();
        return words.Length == 0 ? "Default" : string.Join(" ", words);
    }

    public static bool VerticalStripes(string? token) =>
        token is not null && Known.TryGetValue(token.Trim(), out var design) && design.Vertical;

    /// <summary>Three stripe colours for a token; unknown tokens get a stable palette derived from the text.</summary>
    public static IReadOnlyList<Color> StripesFor(string? token)
    {
        if (token is not null && Known.TryGetValue(token.Trim(), out var design)) return design.Stripes;
        string key = token?.Trim().ToLowerInvariant() ?? "default";
        uint hash = 2166136261u;
        foreach (char ch in key) { hash ^= ch; hash *= 16777619u; }
        Color[] palette =
        {
            new(0.72f, 0.12f, 0.15f), new(0.94f, 0.93f, 0.88f), new(0.13f, 0.25f, 0.55f),
            new(0.10f, 0.46f, 0.22f), new(0.93f, 0.76f, 0.16f), new(0.10f, 0.10f, 0.10f),
            new(0.48f, 0.20f, 0.55f), new(0.12f, 0.52f, 0.58f),
        };
        int a = (int)(hash % (uint)palette.Length);
        int b = (int)((hash / (uint)palette.Length) % (uint)palette.Length);
        int c = (int)((hash / (uint)(palette.Length * palette.Length)) % (uint)palette.Length);
        if (b == a) b = (b + 3) % palette.Length;
        if (c == a || c == b) c = (c + 5) % palette.Length;
        if (c == a || c == b) c = (c + 1) % palette.Length;
        return new[] { palette[a], palette[b], palette[c] };
    }
}
