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
    private OptionButton? _fpsPicker, _languagePicker, _resolutionPicker, _renderPicker;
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
        var title = Ui.Label(Loc.T("options.title", "Options"), UiTheme.FontSizeTitle, UiTheme.Accent);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(title);
        var close = new Button { Text = Loc.T("options.back", "Back") };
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

        // General: language.
        var general = new GridContainer { Columns = 2 };
        general.AddThemeConstantOverride("h_separation", 12);
        general.AddThemeConstantOverride("v_separation", 6);
        body.AddChild(general);
        general.AddChild(new Label { Text = Loc.T("options.language", "Language") });
        _languagePicker = new OptionButton { FitToLongestItem = false, ClipText = true };
        foreach (var (code, label) in Loc.Languages)
        {
            _languagePicker.AddItem(label);
            _languagePicker.SetItemMetadata(_languagePicker.ItemCount - 1, code);
        }
        for (int i = 0; i < _languagePicker.ItemCount; i++)
            if (_languagePicker.GetItemMetadata(i).AsString() == _settings.Language) _languagePicker.Select(i);
        _languagePicker.ItemSelected += i =>
        {
            _settings.Language = _languagePicker.GetItemMetadata((int)i).AsString();
            Loc.Language = _settings.Language;
            _settings.Apply(this);
            if (_status is not null) _status.Text = Loc.T("options.languageNote", "Language changes apply to rebuilt screens.");
        };
        general.AddChild(_languagePicker);

        // Audio.
        body.AddChild(Ui.SectionHeader(Loc.T("options.audio", "Audio")));
        var audio = new VBoxContainer();
        audio.AddThemeConstantOverride("separation", 4);
        body.AddChild(audio);
        (_masterSlider, _masterValue) = SliderRow(audio, Loc.T("options.master", "Master volume"), _settings.MasterVolume, v =>
        {
            _settings.MasterVolume = (int)v;
            _settings.Apply(this);
        });
        (_musicSlider, _musicValue) = SliderRow(audio, Loc.T("options.music", "Music volume"), _settings.MusicVolume, v =>
        {
            _settings.MusicVolume = (int)v;
            _settings.Apply(this);
        });
        (_sfxSlider, _sfxValue) = SliderRow(audio, Loc.T("options.sfx", "UI/effects volume"), _settings.SfxVolume, v =>
        {
            _settings.SfxVolume = (int)v;
            _settings.Apply(this);
        });

        // Graphics.
        body.AddChild(Ui.SectionHeader(Loc.T("options.graphics", "Graphics and display")));
        var graphics = new GridContainer { Columns = 2 };
        graphics.AddThemeConstantOverride("h_separation", 12);
        graphics.AddThemeConstantOverride("v_separation", 6);
        body.AddChild(graphics);
        graphics.AddChild(new Label { Text = Loc.T("options.fullscreen", "Fullscreen") });
        _fullscreen = new CheckBox { ButtonPressed = _settings.Fullscreen };
        _fullscreen.Toggled += on => { _settings.Fullscreen = on; _settings.Apply(this); };
        graphics.AddChild(_fullscreen);
        graphics.AddChild(new Label { Text = Loc.T("options.vsync", "VSync") });
        _vsync = new CheckBox { ButtonPressed = _settings.VSync };
        _vsync.Toggled += on => { _settings.VSync = on; _settings.Apply(this); };
        graphics.AddChild(_vsync);
        graphics.AddChild(new Label { Text = Loc.T("options.fps", "Frame limit") });
        _fpsPicker = new OptionButton { FitToLongestItem = false, ClipText = true };
        foreach (int fps in FpsOptions)
        {
            _fpsPicker.AddItem(fps == 0 ? Loc.T("options.unlimited", "Unlimited") : $"{fps} FPS");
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
        graphics.AddChild(new Label { Text = Loc.T("options.resolution", "Resolution") });
        _resolutionPicker = new OptionButton { FitToLongestItem = false, ClipText = true };
        foreach (var (w, h) in GameSettings.Resolutions)
        {
            _resolutionPicker.AddItem($"{w} x {h}");
            _resolutionPicker.SetItemMetadata(_resolutionPicker.ItemCount - 1, $"{w}x{h}");
            if (w == _settings.ResolutionWidth && h == _settings.ResolutionHeight) _resolutionPicker.Select(_resolutionPicker.ItemCount - 1);
        }
        _resolutionPicker.ItemSelected += i =>
        {
            string[] parts = _resolutionPicker.GetItemMetadata((int)i).AsString().Split('x');
            if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
            {
                _settings.ResolutionWidth = w; _settings.ResolutionHeight = h;
                _settings.Apply(this);
            }
        };
        graphics.AddChild(_resolutionPicker);
        graphics.AddChild(new Label { Text = Loc.T("options.render", "3D scale") });
        _renderPicker = new OptionButton { FitToLongestItem = false, ClipText = true };
        foreach (int scale in GameSettings.RenderScales)
        {
            _renderPicker.AddItem($"{scale}%");
            _renderPicker.SetItemMetadata(_renderPicker.ItemCount - 1, scale);
            if (scale == _settings.RenderScale) _renderPicker.Select(_renderPicker.ItemCount - 1);
        }
        _renderPicker.ItemSelected += i =>
        {
            _settings.RenderScale = _renderPicker.GetItemMetadata((int)i).AsInt32();
            _settings.Apply(this);
        };
        graphics.AddChild(_renderPicker);

        // Key bindings.
        body.AddChild(Ui.SectionHeader(Loc.T("options.bindings", "Key bindings")));
        body.AddChild(Ui.Label(Loc.T("options.bindHint", "Choose a binding, then press the new key. Escape cancels capture."), 12, UiTheme.TextSecondary));
        var bindings = new GridContainer { Columns = 2 };
        bindings.AddThemeConstantOverride("h_separation", 12);
        bindings.AddThemeConstantOverride("v_separation", 4);
        body.AddChild(bindings);
        foreach (var (id, label) in GameSettings.Actions)
        {
            bindings.AddChild(Ui.Label(Loc.T($"action.{id}", label), 13, UiTheme.TextPrimary));
            var button = new Button { Text = _settings.KeyFor(id).ToString(), SizeFlagsHorizontal = SizeFlags.ExpandFill };
            button.Pressed += () => BeginCapture(id);
            _keyButtons[id] = button;
            bindings.AddChild(button);
        }

        _status = Ui.Label("", 12, UiTheme.TextSecondary);
        body.AddChild(_status);
        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 8);
        var reset = new Button { Text = Loc.T("options.reset", "Reset defaults"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        reset.Pressed += () =>
        {
            _settings.ResetDefaults();
            RefreshControls();
            _status!.Text = Loc.T("options.defaultsRestored", "Defaults restored (not saved until Save or Back).");
        };
        actions.AddChild(reset);
        var save = new Button { Text = Loc.T("options.save", "Save & Close"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        save.Pressed += () =>
        {
            bool ok = _settings.Save(GameSettings.DefaultPath, out string? error);
            _settings.Apply(this);
            _status!.Text = ok ? Loc.T("options.saved", "Options saved.") : Loc.Format("options.saveFailed", "Cannot save options: {0}", error ?? "?");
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
        if (_status is not null)
        {
            var label = GameSettings.Actions.First(a => a.Id == action).Label;
            _status.Text = Loc.Format("options.capturing", $"Capturing {label}...", Loc.T($"action.{action}", label));
        }
    }

    public override void _Input(InputEvent @event)
    {
        if (_capturingAction is null || @event is not InputEventKey { Pressed: true, Echo: false } key) return;
        string action = _capturingAction;
        _capturingAction = null;
        if (key.Keycode != Key.Escape)
        {
            _settings.SetKey(action, key.Keycode);
            if (_status is not null)
            {
                var label = GameSettings.Actions.First(a => a.Id == action).Label;
                _status.Text = Loc.Format("options.bound", $"Bound {label} to {key.Keycode}.",
                    Loc.T($"action.{action}", label), key.Keycode);
            }
        }
        else if (_status is not null) _status.Text = Loc.T("options.cancelled", "Key capture cancelled.");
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
        if (_languagePicker is not null)
            for (int i = 0; i < _languagePicker.ItemCount; i++)
                if (_languagePicker.GetItemMetadata(i).AsString() == _settings.Language) _languagePicker.Select(i);
        if (_resolutionPicker is not null)
            for (int i = 0; i < _resolutionPicker.ItemCount; i++)
                if (_resolutionPicker.GetItemMetadata(i).AsString() == $"{_settings.ResolutionWidth}x{_settings.ResolutionHeight}") _resolutionPicker.Select(i);
        if (_renderPicker is not null)
            for (int i = 0; i < _renderPicker.ItemCount; i++)
                if (_renderPicker.GetItemMetadata(i).AsInt32() == _settings.RenderScale) _renderPicker.Select(i);
        foreach (var (id, button) in _keyButtons) button.Text = _settings.KeyFor(id).ToString();
    }
}
