using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>Persistent player options: audio/graphics settings and battle key bindings.</summary>
public sealed class GameSettings
{
    public const string DefaultPath = "user://settings.json";

    /// <summary>Actions shown in the Options screen, in display order.</summary>
    public static readonly (string Id, string Label)[] Actions =
    {
        ("Pause", "Pause battle"), ("Fire", "Hold fire"), ("Torpedoes", "Hold torpedoes"),
        ("Smoke", "Lay smoke"), ("Line", "Line abreast"), ("Split", "Split off division"),
        ("Join", "Join nearest division"), ("AvoidTorpedoes", "Avoid torpedoes"),
        ("Retreat", "Retreat division"), ("TurnLeft", "Turn left"), ("TurnRight", "Turn right"),
        ("SpeedUp", "Increase speed"), ("SpeedDown", "Decrease speed"), ("ManualHelm", "Manual helm"),
        ("ConstructorUndo", "Constructor undo (Ctrl)"), ("ConstructorRedo", "Constructor redo (Ctrl)"),
        ("ConstructorSave", "Save design (Ctrl)"),
        ("TabPrevious", "Previous tab"), ("TabNext", "Next tab"),
        ("WorldMap", "Campaign map"), ("NextTurn", "Next turn"),
    };

    public static readonly IReadOnlyDictionary<string, Key> DefaultKeys = new Dictionary<string, Key>(StringComparer.Ordinal)
    {
        ["Pause"] = Key.Space, ["Fire"] = Key.F, ["Torpedoes"] = Key.T, ["Smoke"] = Key.G,
        ["Line"] = Key.L, ["Split"] = Key.X, ["Join"] = Key.J, ["AvoidTorpedoes"] = Key.V,
        ["Retreat"] = Key.R, ["TurnLeft"] = Key.A, ["TurnRight"] = Key.D,
        ["SpeedUp"] = Key.W, ["SpeedDown"] = Key.S, ["ManualHelm"] = Key.Key1,
        ["ConstructorUndo"] = Key.Z, ["ConstructorRedo"] = Key.Y, ["ConstructorSave"] = Key.S,
        ["TabPrevious"] = Key.Q, ["TabNext"] = Key.E, ["WorldMap"] = Key.M, ["NextTurn"] = Key.N,
    };

    /// <summary>The active options used by the running client.</summary>
    public static GameSettings Current { get; set; } = new();

    public static readonly (int Width, int Height)[] Resolutions =
    {
        (1280, 720), (1600, 900), (1920, 1080), (2560, 1440),
    };

    public static readonly int[] RenderScales = { 75, 100, 125, 150 };

    public string Language { get; set; } = "en";
    public int MasterVolume { get; set; } = 100;
    public int MusicVolume { get; set; } = 70;
    public int SfxVolume { get; set; } = 80;
    public bool Fullscreen { get; set; }
    public bool VSync { get; set; } = true;
    /// <summary>Frame cap; 0 means unlimited.</summary>
    public int FpsLimit { get; set; } = 60;
    public int ResolutionWidth { get; set; } = 1920;
    public int ResolutionHeight { get; set; } = 1080;
    public int RenderScale { get; set; } = 100;
    public Dictionary<string, string> KeyBindings { get; set; } = DefaultKeyNames();

    public static string GlobalDefaultPath => ProjectSettings.GlobalizePath(DefaultPath);

    private static Dictionary<string, string> DefaultKeyNames() =>
        DefaultKeys.ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.Ordinal);

    public Key KeyFor(string action) =>
        KeyBindings.TryGetValue(action, out string? name) && Enum.TryParse<Key>(name, true, out var key) && key != Key.None
            ? key : DefaultKeys.GetValueOrDefault(action, Key.None);

    public string ActionFor(Key key)
    {
        foreach (var (id, _) in Actions)
            if (KeyFor(id) == key) return id;
        return "";
    }

    public void SetKey(string action, Key key) => KeyBindings[action] = key.ToString();

    public void ResetDefaults()
    {
        Language = "en"; MasterVolume = 100; MusicVolume = 70; SfxVolume = 80;
        Fullscreen = false; VSync = true; FpsLimit = 60;
        ResolutionWidth = 1920; ResolutionHeight = 1080; RenderScale = 100;
        KeyBindings = DefaultKeyNames();
    }

    public static GameSettings Load(string path)
    {
        try
        {
            string full = path.StartsWith("user://", StringComparison.Ordinal) ? ProjectSettings.GlobalizePath(path) : path;
            if (!File.Exists(full)) return new GameSettings();
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, WriteIndented = true };
            var loaded = JsonSerializer.Deserialize<GameSettings>(File.ReadAllText(full), options) ?? new GameSettings();
            loaded.Normalise();
            return loaded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return new GameSettings();
        }
    }

    private void Normalise()
    {
        if (!Loc.IsSupported(Language)) Language = "en";
        MasterVolume = Math.Clamp(MasterVolume, 0, 100);
        MusicVolume = Math.Clamp(MusicVolume, 0, 100);
        SfxVolume = Math.Clamp(SfxVolume, 0, 100);
        if (FpsLimit < 0 || FpsLimit > 360) FpsLimit = 60;
        if (!Array.Exists(Resolutions, r => r.Width == ResolutionWidth && r.Height == ResolutionHeight))
        {
            ResolutionWidth = 1920; ResolutionHeight = 1080;
        }
        if (Array.IndexOf(RenderScales, RenderScale) < 0) RenderScale = 100;
        KeyBindings ??= DefaultKeyNames();
        foreach (var (action, defaultKey) in DefaultKeys)
            if (!KeyBindings.TryGetValue(action, out string? existing) ||
                !Enum.TryParse<Key>(existing, true, out var key) || key == Key.None)
                KeyBindings[action] = defaultKey.ToString();
    }

    public bool Save(string path, out string? error)
    {
        error = null;
        try
        {
            string full = path.StartsWith("user://", StringComparison.Ordinal) ? ProjectSettings.GlobalizePath(path) : path;
            string? directory = Path.GetDirectoryName(Path.GetFullPath(full));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var options = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(full, JsonSerializer.Serialize(this, options));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Applies audio, graphics and frame-limit settings to the running client.</summary>
    public void Apply(Node? context)
    {
        Loc.Language = Language;
        UiSfx.Enabled = SfxVolume > 0;
        UiSfx.VolumeScale = 1f;
        try
        {
            int master = AudioServer.GetBusIndex("Master");
            if (master >= 0)
                AudioServer.SetBusVolumeDb(master, Mathf.LinearToDb(Math.Clamp(MasterVolume / 100f, 0.0001f, 1f)));
            int music = AudioServer.GetBusIndex("Music");
            if (music < 0)
            {
                AudioServer.AddBus();
                music = AudioServer.BusCount - 1;
                AudioServer.SetBusName(music, "Music");
                AudioServer.SetBusSend(music, "Master");
            }
            AudioServer.SetBusVolumeDb(music, Mathf.LinearToDb(Math.Clamp(MusicVolume / 100f, 0.0001f, 1f)));
            int sfx = AudioServer.GetBusIndex("SFX");
            if (sfx < 0)
            {
                AudioServer.AddBus();
                sfx = AudioServer.BusCount - 1;
                AudioServer.SetBusName(sfx, "SFX");
                AudioServer.SetBusSend(sfx, "Master");
            }
            AudioServer.SetBusVolumeDb(sfx, Mathf.LinearToDb(Math.Clamp(SfxVolume / 100f, 0.0001f, 1f)));
            Engine.MaxFps = FpsLimit;
            if (context is null || !context.IsInsideTree()) return;
            DisplayServer.WindowSetMode(Fullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed);
            if (!Fullscreen) DisplayServer.WindowSetSize(new Vector2I(ResolutionWidth, ResolutionHeight));
            DisplayServer.WindowSetVsyncMode(VSync ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
            if (context.GetViewport() is { } viewport)
                viewport.Scaling3DScale = Math.Clamp(RenderScale / 100f, 0.5f, 2f);
        }
        catch (Exception)
        {
            // Headless or torn-down display/audio drivers must never break menus.
        }
    }
}
