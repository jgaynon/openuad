using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>Options overlay: audio, graphics/frame controls and rebindable battle keys.</summary>
public partial class SettingsScreen : Control
{
    public event Action? Closed;

    private readonly GameSettings _settings;
    private readonly Dictionary<string, Button> _keyButtons = new(StringComparer.Ordinal);
    private string? _capturingAction;
    private Label? _status;
    private HSlider? _masterSlider, _musicSlider, _sfxSlider;
    private CheckBox? _fullscreen, _vsync;
    private OptionButton? _fpsPicker;
    private Label? _masterValue, _musicValue, _sfxValue;

    private static readonly int[] FpsOptions = { 30, 60, 120, 144, 0 };

    public SettingsScreen(GameSettings settings)
    {
        _settings = settings;
        Name = "SettingsScreen";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;

        var backdrop = new ColorRect { Color = UiTheme.Background, MouseFilter = MouseFilterEnum.Ignore };
        backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(backdrop);

        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach (string edge in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride($"margin_{edge}", 36);
        AddChild(margin);
        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 10);
        margin.AddChild(root);

        var header = new HBoxContainer();
        root.AddChild(header);
        var title = Ui.Label("Options", UiTheme.FontSizeTitle, UiTheme.Accent);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(title);
        var close = new Button { Text = "Back" };
        close.Pressed += () =>
        {
            _settings.Save(GameSettings.DefaultPath, out _);
            _settings.Apply(this);
            Closed?.Invoke();
        };
        header.AddChild(close);

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(body);
        root.AddChild(scroll);

        // Audio.
        body.AddChild(Ui.SectionHeader("Audio"));
        var audio = new VBoxContainer();
        audio.AddThemeConstantOverride("separation", 4);
        body.AddChild(audio);
        (_masterSlider, _masterValue) = SliderRow(audio, "Master volume", _settings.MasterVolume, v =>
        {
            _settings.MasterVolume = (int)v;
            _settings.Apply(this);
        });
        (_musicSlider, _musicValue) = SliderRow(audio, "Music volume", _settings.MusicVolume, v =>
        {
            _settings.MusicVolume = (int)v;
            _settings.Apply(this);
        });
        (_sfxSlider, _sfxValue) = SliderRow(audio, "UI/effects volume", _settings.SfxVolume, v =>
        {
            _settings.SfxVolume = (int)v;
            _settings.Apply(this);
        });

        // Graphics.
        body.AddChild(Ui.SectionHeader("Graphics and display"));
        var graphics = new GridContainer { Columns = 2 };
        graphics.AddThemeConstantOverride("h_separation", 12);
        graphics.AddThemeConstantOverride("v_separation", 6);
        body.AddChild(graphics);
        graphics.AddChild(new Label { Text = "Fullscreen" });
        _fullscreen = new CheckBox { ButtonPressed = _settings.Fullscreen };
        _fullscreen.Toggled += on => { _settings.Fullscreen = on; _settings.Apply(this); };
        graphics.AddChild(_fullscreen);
        graphics.AddChild(new Label { Text = "VSync" });
        _vsync = new CheckBox { ButtonPressed = _settings.VSync };
        _vsync.Toggled += on => { _settings.VSync = on; _settings.Apply(this); };
        graphics.AddChild(_vsync);
        graphics.AddChild(new Label { Text = "Frame limit" });
        _fpsPicker = new OptionButton { FitToLongestItem = false, ClipText = true };
        foreach (int fps in FpsOptions)
        {
            _fpsPicker.AddItem(fps == 0 ? "Unlimited" : $"{fps} FPS");
            _fpsPicker.SetItemMetadata(_fpsPicker.ItemCount - 1, fps);
        }
        int selected = _fpsPicker.ItemCount - 1;
        for (int i = 0; i < _fpsPicker.ItemCount; i++)
            if (_fpsPicker.GetItemMetadata(i).AsInt32() == _settings.FpsLimit) { selected = i; break; }
        _fpsPicker.Select(Math.Max(0, selected));
        _fpsPicker.ItemSelected += i =>
        {
            _settings.FpsLimit = _fpsPicker.GetItemMetadata((int)i).AsInt32();
            _settings.Apply(this);
        };
        graphics.AddChild(_fpsPicker);

        // Key bindings.
        body.AddChild(Ui.SectionHeader("Battle key bindings"));
        body.AddChild(Ui.Label("Choose a binding, then press the new key. Escape cancels capture.", 12, UiTheme.TextSecondary));
        var bindings = new GridContainer { Columns = 2 };
        bindings.AddThemeConstantOverride("h_separation", 12);
        bindings.AddThemeConstantOverride("v_separation", 4);
        body.AddChild(bindings);
        foreach (var (id, label) in GameSettings.Actions)
        {
            bindings.AddChild(Ui.Label(label, 13, UiTheme.TextPrimary));
            var button = new Button { Text = _settings.KeyFor(id).ToString(), SizeFlagsHorizontal = SizeFlags.ExpandFill };
            button.Pressed += () => BeginCapture(id);
            _keyButtons[id] = button;
            bindings.AddChild(button);
        }

        _status = Ui.Label("", 12, UiTheme.TextSecondary);
        body.AddChild(_status);
        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 8);
        var reset = new Button { Text = "Reset defaults", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        reset.Pressed += () =>
        {
            _settings.ResetDefaults();
            RefreshControls();
            _status!.Text = "Defaults restored (not saved until Save or Back).";
        };
        actions.AddChild(reset);
        var save = new Button { Text = "Save & Close", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        save.Pressed += () =>
        {
            bool ok = _settings.Save(GameSettings.DefaultPath, out string? error);
            _settings.Apply(this);
            _status!.Text = ok ? "Options saved." : $"Cannot save options: {error}";
            if (ok) Closed?.Invoke();
        };
        actions.AddChild(save);
        root.AddChild(actions);
    }

    private static (HSlider, Label) SliderRow(Container parent, string label, int value, Action<float> changed)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        var text = new Label { Text = label, CustomMinimumSize = new Vector2(150, 0) };
        row.AddChild(text);
        var slider = new HSlider { MinValue = 0, MaxValue = 100, Step = 1, Value = value, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var readout = new Label { Text = $"{value}%", CustomMinimumSize = new Vector2(46, 0) };
        slider.ValueChanged += v =>
        {
            readout.Text = $"{(int)v}%";
            changed((float)v);
        };
        row.AddChild(slider);
        row.AddChild(readout);
        parent.AddChild(row);
        return (slider, readout);
    }

    private void BeginCapture(string action)
    {
        _capturingAction = action;
        if (_keyButtons.TryGetValue(action, out var button)) button.Text = "Press a key...";
        if (_status is not null) _status.Text = $"Capturing {GameSettings.Actions.First(a => a.Id == action).Label}...";
    }

    public override void _Input(InputEvent @event)
    {
        if (_capturingAction is null || @event is not InputEventKey { Pressed: true, Echo: false } key) return;
        string action = _capturingAction;
        _capturingAction = null;
        if (key.Keycode != Key.Escape)
        {
            _settings.SetKey(action, key.Keycode);
            if (_status is not null) _status.Text = $"Bound {GameSettings.Actions.First(a => a.Id == action).Label} to {key.Keycode}.";
        }
        else if (_status is not null) _status.Text = "Key capture cancelled.";
        if (_keyButtons.TryGetValue(action, out var button)) button.Text = _settings.KeyFor(action).ToString();
        GetViewport()?.SetInputAsHandled();
    }

    private void RefreshControls()
    {
        if (_masterSlider is not null) _masterSlider.SetValueNoSignal(_settings.MasterVolume);
        if (_masterValue is not null) _masterValue.Text = $"{_settings.MasterVolume}%";
        if (_musicSlider is not null) _musicSlider.SetValueNoSignal(_settings.MusicVolume);
        if (_musicValue is not null) _musicValue.Text = $"{_settings.MusicVolume}%";
        if (_sfxSlider is not null) _sfxSlider.SetValueNoSignal(_settings.SfxVolume);
        if (_sfxValue is not null) _sfxValue.Text = $"{_settings.SfxVolume}%";
        if (_fullscreen is not null) _fullscreen.ButtonPressed = _settings.Fullscreen;
        if (_vsync is not null) _vsync.ButtonPressed = _settings.VSync;
        if (_fpsPicker is not null)
            for (int i = 0; i < _fpsPicker.ItemCount; i++)
                if (_fpsPicker.GetItemMetadata(i).AsInt32() == _settings.FpsLimit) _fpsPicker.Select(i);
        foreach (var (id, button) in _keyButtons) button.Text = _settings.KeyFor(id).ToString();
    }
}
