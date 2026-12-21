using System;
using System.IO;
using System.Text.Json;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>A feedback note written locally: the player's message plus optional contact and campaign context.</summary>
public sealed record FeedbackEntry(string SavedUtc, string Message, string? Contact, string? Campaign, string Client, string Platform);

/// <summary>
/// Writes player feedback to timestamped JSON files under a folder (<c>user://feedback</c> by default).
/// Nothing is sent anywhere automatically: the files wait for a playtester to share them.
/// </summary>
public static class FeedbackStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static string Save(string message, string? contact = null, string? campaign = null,
        DateTime? nowUtc = null, string root = "user://feedback")
    {
        string dir = root.StartsWith("user://", StringComparison.Ordinal) || root.StartsWith("res://", StringComparison.Ordinal)
            ? ProjectSettings.GlobalizePath(root)
            : root;
        Directory.CreateDirectory(dir);
        var now = nowUtc ?? DateTime.UtcNow;
        string stem = $"feedback-{now:yyyyMMdd-HHmmss}";
        string path = Path.Combine(dir, stem + ".json");
        for (int suffix = 2; File.Exists(path); suffix++) path = Path.Combine(dir, $"{stem}-{suffix}.json");
        var entry = new FeedbackEntry(
            now.ToString("O"),
            message.Trim(),
            string.IsNullOrWhiteSpace(contact) ? null : contact.Trim(),
            string.IsNullOrWhiteSpace(campaign) ? null : campaign.Trim(),
            "OpenUAD",
            $"{OS.GetName()} {OS.GetVersion()}");
        File.WriteAllText(path, JsonSerializer.Serialize(entry, Json));
        return path;
    }
}
