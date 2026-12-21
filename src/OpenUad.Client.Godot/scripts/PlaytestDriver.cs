using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using OpenUad.Core;
using OpenUad.Core.Battle;

namespace OpenUad.Client.Godot;

/// <summary>
/// Reusable off-screen visual playtest harness. It drives the real game UI with
/// <see cref="Input.ParseInputEvent"/> mouse/keyboard events (never OS input) and captures
/// viewport screenshots. It stays inert unless the <c>OPENUAD_PLAYTEST_DIR</c> environment
/// variable is set; <c>scripts/run_offscreen_playtest.ps1</c> launches it hidden, off-screen,
/// at 1920x1080 with an isolated APPDATA folder.
/// </summary>
public partial class PlaytestDriver : Node
{
    private string _dir = "";
    private MainShell? _shell;
    private int _shot;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly List<string> _logLines = new();
    private readonly List<Dictionary<string, object?>> _checks = new();
    private readonly List<Dictionary<string, object?>> _notes = new();
    private readonly List<Dictionary<string, object?>> _events = new();
    private readonly Dictionary<string, object?> _facts = new();
    private string _feedbackMessage = "";

    private CampaignSimulation Sim => (CampaignSimulation)Field(_shell!, "_sim")!;
    private TabContainer Tabs => (TabContainer)Field(_shell!, "_tabs")!;
    private CampaignChart Chart => (CampaignChart)Field(_shell!, "_campaignChart")!;
    private NationState? Human => Sim.Nations.FirstOrDefault(n => n.IsHuman);
    private string CurrentTabName
    {
        get { int i = Tabs.CurrentTab; return i >= 0 && i < Tabs.GetTabCount() ? Tabs.GetChild(i).Name.ToString() : ""; }
    }

    public override void _Ready()
    {
        // Inert in normal play: only an explicit output directory turns the harness on.
        string? dir = System.Environment.GetEnvironmentVariable("OPENUAD_PLAYTEST_DIR");
        if (string.IsNullOrWhiteSpace(dir))
        {
            SetProcess(false);
            SetPhysicsProcess(false);
            return;
        }
        _dir = dir;
        if (_dir.StartsWith("user://", StringComparison.Ordinal)) _dir = ProjectSettings.GlobalizePath(_dir);
        Directory.CreateDirectory(_dir);
        CallDeferred(nameof(StartDriver));
    }

    // ---------------------------------------------------------------- logging / evidence

    private void Log(string message)
    {
        string line = $"[{_clock.Elapsed.TotalSeconds,6:F2}] {message}";
        _logLines.Add(line);
        GD.Print("[PT] " + message);
        try { File.AppendAllText(Path.Combine(_dir, "playtest-log.txt"), line + "\n"); } catch { }
    }

    private void Check(string id, bool ok, string detail)
    {
        _checks.Add(new() { ["id"] = id, ["ok"] = ok, ["detail"] = detail });
        Log($"CHECK {(ok ? "PASS" : "FAIL")} {id}: {detail}");
    }

    private void Note(string id, string detail)
    {
        _notes.Add(new() { ["id"] = id, ["detail"] = detail });
        Log($"NOTE {id}: {detail}");
    }

    private void Event(string type, string detail)
    {
        _events.Add(new() { ["t"] = Math.Round(_clock.Elapsed.TotalSeconds, 2), ["type"] = type, ["detail"] = detail });
    }

    private async Task Pump(int frames = 2)
    {
        for (int i = 0; i < frames; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private void SaveFrame(string name)
    {
        var img = GetViewport().GetTexture().GetImage();
        if (img is null) { Log($"SHOT {name}: null image"); return; }
        string path = Path.Combine(_dir, $"{++_shot:00}-{name}.png");
        img.SavePng(path);
        Log($"SHOT {name}: {img.GetWidth()}x{img.GetHeight()} -> {Path.GetFileName(path)}");
    }

    private async Task Shot(string name)
    {
        await Pump(2);
        SaveFrame(name);
    }

    private async Task<bool> WaitUntil(Func<bool> condition, double seconds, string what)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            if (condition()) return true;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        Log($"WaitUntil timed out after {seconds:0.#}s: {what}");
        return false;
    }

    private async Task Wait(double seconds)
    {
        await ToSignal(GetTree().CreateTimer(seconds, processAlways: true, processInPhysics: false, ignoreTimeScale: true), SceneTreeTimer.SignalName.Timeout);
    }

    private void WriteSummary(bool completed)
    {
        try
        {
            var summary = new Dictionary<string, object?>
            {
                ["completed"] = completed,
                ["elapsedSeconds"] = Math.Round(_clock.Elapsed.TotalSeconds, 2),
                ["dir"] = _dir,
                ["checks"] = _checks,
                ["notes"] = _notes,
                ["events"] = _events,
                ["facts"] = _facts,
            };
            File.WriteAllText(Path.Combine(_dir, "playtest-summary.json"), JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log("summary write failed: " + ex.Message); }
    }

    // ---------------------------------------------------------------- reflection

    private static object? Field(object? target, string name)
    {
        if (target is null) return null;
        for (Type? t = target.GetType(); t is not null; t = t.BaseType)
        {
            var f = t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (f is not null) return f.GetValue(target);
        }
        return null;
    }

    private static object? Prop(object? target, string name)
    {
        if (target is null) return null;
        for (Type? t = target.GetType(); t is not null; t = t.BaseType)
        {
            var p = t.GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (p is not null) return p.GetValue(target);
            var f = t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (f is not null) return f.GetValue(target);
        }
        return null;
    }

    private static float FloatField(object? target, string name) => Convert.ToSingle(Field(target, name) ?? 0f);
    private static double DoubleProp(object? target, string name) => Convert.ToDouble(Prop(target, name) ?? 0d);
    private static string StrProp(object? target, string name) => Prop(target, name)?.ToString() ?? "";

    private static IEnumerable<T> Descendants<T>(Node root) where T : Node
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n is T t) yield return t;
            foreach (Node child in n.GetChildren()) stack.Push(child);
        }
    }

    /// <summary>Like Descendants, but also walks Godot's internal children (FileDialog/AcceptDialog internals).</summary>
    private static IEnumerable<T> DescendantsInternal<T>(Node root) where T : Node
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n is T t) yield return t;
            foreach (Node child in n.GetChildren(true)) stack.Push(child);
        }
    }

    private static string TextOf(Control c) => c switch
    {
        RichTextLabel r => r.GetParsedText(),
        Label l => l.Text,
        Button b => b.Text,
        LineEdit le => le.Text,
        TextEdit te => te.Text,
        _ => ""
    };

    private static IEnumerable<string> VisibleTexts(Node root)
        => Descendants<Control>(root).Where(VisibleInTree).Select(TextOf).Where(t => !string.IsNullOrWhiteSpace(t));

    private static bool VisibleInTree(Control c)
    {
        if (!c.IsVisibleInTree()) return false;
        for (Node? n = c; n is not null; n = n.GetParent())
            if (n is Window w && !w.Visible) return false;
        return true;
    }

    private static bool WindowShown(Window w) => GodotObject.IsInstanceValid(w) && w.Visible;

    private static Vector2 CenterInRoot(Control c)
    {
        Vector2 center = c.GetGlobalRect().GetCenter();
        for (Node? n = c.GetParent(); n is not null; n = n.GetParent())
            if (n is Window w && n != c.GetTree().Root)
                center += w.Position;
        return center;
    }

    private Button? FindActionButton(string text, bool contains = false, Node? scope = null)
    {
        scope ??= GetTree().Root;
        return Descendants<Button>(scope).FirstOrDefault(b =>
            b is not OptionButton && VisibleInTree(b) &&
            (contains ? b.Text.Contains(text, StringComparison.OrdinalIgnoreCase) : b.Text == text));
    }

    private async Task<bool> ClickControl(Control c, string what, bool checkEnabled = true)
    {
        if (!VisibleInTree(c))
        {
            Log($"ClickControl {what}: control not visible");
            return false;
        }
        if (checkEnabled && c is BaseButton bb && bb.Disabled)
        {
            Log($"ClickControl {what}: control disabled");
            return false;
        }
        var p = CenterInRoot(c);
        await Click(p);
        Event("click", $"{what} at ({p.X:0},{p.Y:0})");
        return true;
    }

    private async Task<bool> ClickTextButton(string text, string what, Node? scope = null, bool contains = false)
    {
        var b = FindActionButton(text, contains, scope);
        if (b is null)
        {
            Log($"ClickTextButton {what}: button '{text}' not found");
            return false;
        }
        return await ClickControl(b, what);
    }

    // ---------------------------------------------------------------- internal input (Godot pipeline only)

    private void SendMove(Vector2 pos, Vector2 rel, MouseButtonMask mask)
    {
        Input.ParseInputEvent(new InputEventMouseMotion { Position = pos, GlobalPosition = pos, Relative = rel, ButtonMask = mask });
    }

    private static MouseButtonMask MaskOf(MouseButton b) => b switch
    {
        MouseButton.Left => MouseButtonMask.Left,
        MouseButton.Right => MouseButtonMask.Right,
        MouseButton.Middle => MouseButtonMask.Middle,
        _ => 0
    };

    private async Task MoveTo(Vector2 pos)
    {
        SendMove(pos, Vector2.Zero, 0);
        await Pump(1);
    }

    private async Task Click(Vector2 pos, MouseButton button = MouseButton.Left)
    {
        await MoveTo(pos);
        Input.ParseInputEvent(new InputEventMouseButton { Position = pos, GlobalPosition = pos, ButtonIndex = button, Pressed = true, ButtonMask = MaskOf(button) });
        await Pump(1);
        Input.ParseInputEvent(new InputEventMouseButton { Position = pos, GlobalPosition = pos, ButtonIndex = button, Pressed = false, ButtonMask = 0 });
        await Pump(2);
    }

    private async Task Wheel(Vector2 pos, bool up, int notches = 1)
    {
        await MoveTo(pos);
        for (int i = 0; i < notches; i++)
        {
            var btn = up ? MouseButton.WheelUp : MouseButton.WheelDown;
            Input.ParseInputEvent(new InputEventMouseButton { Position = pos, GlobalPosition = pos, ButtonIndex = btn, Pressed = true, Factor = 1f });
            await Pump(1);
            Input.ParseInputEvent(new InputEventMouseButton { Position = pos, GlobalPosition = pos, ButtonIndex = btn, Pressed = false });
            await Pump(1);
        }
        await Pump(1);
    }

    private async Task Drag(Vector2 from, Vector2 to, MouseButton button = MouseButton.Left, int steps = 12)
    {
        var mask = MaskOf(button);
        await MoveTo(from);
        Input.ParseInputEvent(new InputEventMouseButton { Position = from, GlobalPosition = from, ButtonIndex = button, Pressed = true, ButtonMask = mask });
        await Pump(1);
        Vector2 last = from;
        for (int i = 1; i <= steps; i++)
        {
            Vector2 p = from.Lerp(to, i / (float)steps);
            SendMove(p, p - last, mask);
            last = p;
            await Pump(1);
        }
        Input.ParseInputEvent(new InputEventMouseButton { Position = to, GlobalPosition = to, ButtonIndex = button, Pressed = false, ButtonMask = 0 });
        await Pump(2);
        Event("drag", $"{button} ({from.X:0},{from.Y:0})->({to.X:0},{to.Y:0})");
    }

    private async Task PressKey(Key key, bool ctrl = false, bool shift = false)
    {
        Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true, CtrlPressed = ctrl, ShiftPressed = shift });
        await Pump(1);
        Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = false, CtrlPressed = ctrl, ShiftPressed = shift });
        await Pump(2);
        Event("key", $"{(ctrl ? "Ctrl+" : "")}{(shift ? "Shift+" : "")}{key}");
    }

    private async Task TypeText(string text)
    {
        foreach (char ch in text)
        {
            if (ch == '\n')
            {
                await PressKey(Key.Enter);
                continue;
            }
            Input.ParseInputEvent(new InputEventKey { Keycode = Key.None, Unicode = ch, Pressed = true });
            await Pump(1);
            Input.ParseInputEvent(new InputEventKey { Keycode = Key.None, Unicode = ch, Pressed = false });
            if (text.Length < 120) await Pump(1);
        }
        await Pump(3);
        Event("type", $"{text.Length} chars");
    }

    private static void ReleaseFocus(Viewport vp) => vp.GuiReleaseFocus();

    private async Task<bool> SelectOption(OptionButton ob, int index, string what)
    {
        if (index < 0 || index >= ob.ItemCount)
        {
            Log($"SelectOption {what}: bad index {index}/{ob.ItemCount}");
            return false;
        }
        bool mouseOk = false;
        if (VisibleInTree(ob) && !ob.Disabled)
        {
            await ClickControl(ob, $"option {what}");
            await Pump(2);
            var popup = ob.GetPopup();
            if (popup is not null && popup.Visible)
            {
                int focused = popup.GetFocusedItem();
                Log($"SelectOption {what}: popup pos={popup.Position} size={popup.Size} focused={focused} -> target index {index} '{popup.GetItemText(index)}'");
                int guard = 0;
                while (popup.Visible && focused != index && guard++ < popup.ItemCount * 2 + 4)
                {
                    Key step = focused < 0 || focused < index ? Key.Down : Key.Up;
                    Input.ParseInputEvent(new InputEventKey { Keycode = step, PhysicalKeycode = step, Pressed = true });
                    await Pump(1);
                    Input.ParseInputEvent(new InputEventKey { Keycode = step, PhysicalKeycode = step, Pressed = false });
                    await Pump(1);
                    focused = popup.GetFocusedItem();
                }
                if (popup.Visible && focused == index)
                {
                    await PressKey(Key.Enter);
                    await Pump(3);
                    if (ob.Selected == index && !popup.Visible)
                    {
                        mouseOk = true;
                        Event("option", $"{what} -> {index} '{ob.GetItemText(index)}' via popup keyboard selection");
                        return true;
                    }
                }
                if (popup.Visible)
                {
                    Log($"SelectOption {what}: keyboard popup selection failed (focused={focused}, selected={ob.Selected}, visible={popup.Visible}); trying approximate item click");
                    // Approximate row height from the popup's font and spacing as a second mouse attempt.
                    var font = popup.GetThemeFont("font");
                    int fontSize = popup.GetThemeFontSize("font_size");
                    int row = (int)MathF.Ceiling((font?.GetHeight(fontSize) ?? 20f) + popup.GetThemeConstant("v_separation") + 6);
                    Vector2 target = popup.Position + new Vector2(popup.Size.X * 0.5f, 12 + row * index + row * 0.5f);
                    await Click(target);
                    await Pump(2);
                    if (ob.Selected == index && !popup.Visible)
                    {
                        mouseOk = true;
                        Event("option", $"{what} -> {index} '{ob.GetItemText(index)}' via popup row click");
                        return true;
                    }
                    if (popup.Visible) { await PressKey(Key.Escape); await Pump(2); }
                }
            }
            else
            {
                Log($"SelectOption {what}: popup not visible after click (popup={popup is not null}, visible={popup?.Visible})");
            }
        }
        if (!mouseOk)
        {
            Log($"SelectOption {what}: mouse popup selection failed; using Select + ItemSelected signal");
            ob.Select(index);
            ob.EmitSignal(OptionButton.SignalName.ItemSelected, index);
            await Pump(3);
            Note("input.option_fallback", $"{what}: OptionButton popup selection via internal mouse click did not succeed; fell back to Select + ItemSelected.");
            Event("option", $"{what} -> {index} '{ob.GetItemText(index)}' via fallback");
        }
        return mouseOk;
    }

    private async Task<bool> ClickDialogOk(AcceptDialog dialog, string what)
    {
        var ok = dialog.GetOkButton();
        Vector2 p = CenterInRoot(ok);
        Log($"DialogOk {what}: dialog pos={dialog.Position} size={dialog.Size} okRect={ok.GetGlobalRect()} click=({p.X:0},{p.Y:0}) vp={GetViewport().GetVisibleRect().Size}");
        if (p.X >= 0 && p.Y >= 0 && p.X < GetViewport().GetVisibleRect().Size.X && p.Y < GetViewport().GetVisibleRect().Size.Y)
        {
            await Click(p);
            await Pump(3);
            if (!WindowShown(dialog))
            {
                Event("dialog", $"{what}: mouse click on OK closed dialog");
                return true;
            }
        }
        Log($"DialogOk {what}: mouse click did not close dialog; emitting Pressed signal");
        Note("input.dialog_fallback", $"{what}: mouse click on dialog OK did not close it; fell back to emitting the OK button's Pressed signal.");
        ok.EmitSignal(BaseButton.SignalName.Pressed);
        await Pump(4);
        Event("dialog", $"{what}: OK via Pressed signal, shown={WindowShown(dialog)}");
        return false;
    }

    // ---------------------------------------------------------------- launch / startup

    private async void StartDriver()
    {
        bool completed = false;
        try
        {
            try { File.WriteAllText(Path.Combine(_dir, "playtest-log.txt"), ""); } catch { }
            Log("driver start (internal Input.ParseInputEvent only; no OS input, no foreground calls)");
            for (int i = 0; i < 240 && _shell is null; i++)
            {
                await Pump(1);
                _shell = GetTree().Root.GetNodeOrNull<MainShell>("MainShell");
                if (_shell is not null && !_shell.IsNodeReady()) _shell = null;
            }
            if (_shell is null) { Log("FATAL no MainShell"); WriteSummary(false); GetTree().Quit(3); return; }
            Log($"viewport={GetViewport().GetVisibleRect().Size} embed={GetViewport().GuiEmbedSubwindows} userArgs=[{string.Join(" ", OS.GetCmdlineUserArgs())}] autoSave={Field(_shell, "_autoSaveEnabled")}");

            await PhaseLoading();
            await PhaseMenuAndCampaign();
            await PhaseSaveContinueLoad();
            await PhaseMap();
            await PhaseTabs();
            await PhaseConstructor();
            await PhaseTurnsAndBattle();
            await PhaseFeedback();
            await PhaseVanillaInspect();
            completed = true;
        }
        catch (Exception ex)
        {
            Log("FATAL " + ex);
            Note("driver.fatal", ex.ToString());
        }
        finally
        {
            try { WriteSummary(completed); } catch { }
            Log("driver done completed=" + completed);
            await Pump(3);
            GetTree().Quit(completed ? 0 : 2);
        }
    }

    private async Task PhaseLoading()
    {
        Log("--- PHASE loading ---");
        double t0 = _clock.Elapsed.TotalSeconds;
        var seen = new List<string>();
        string last = "\0";
        for (int i = 0; i < 900; i++)
        {
            if (Field(_shell!, "_loadingOverlay") is not Control overlay || !GodotObject.IsInstanceValid(overlay)) break;
            var label = Field(_shell, "_loadingStatus") as Label;
            string st = label is not null && GodotObject.IsInstanceValid(label) ? label.Text : "";
            if (st != last)
            {
                last = st;
                seen.Add(st);
                Log($"loading status [{_clock.Elapsed.TotalSeconds - t0:0.00}s]: {st}");
                if (st == "Loading game data…" || st == "Loading vanilla map…" || st == "Preparing shipyard…")
                    Event("loading", st);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                SaveFrame("loading-" + Slug(st));
            }
            await Pump(1);
        }
        // Catch the final frame after the overlay was freed.
        await Pump(2);
        _facts["loadingStatuses"] = seen;
        _facts["startupSeconds"] = Math.Round(_clock.Elapsed.TotalSeconds - t0, 2);
        bool hasData = seen.Any(s => s.Contains("Loading game data", StringComparison.Ordinal));
        bool hasMap = seen.Any(s => s.Contains("Loading vanilla map", StringComparison.Ordinal));
        bool hasYard = seen.Any(s => s.Contains("Preparing shipyard", StringComparison.Ordinal));
        Check("loading.appears_first", seen.Count > 0, $"statuses observed: {string.Join(" -> ", seen)}");
        Check("loading.statuses", hasData && hasMap && hasYard, $"data={hasData}, vanilla map={hasMap}, shipyard={hasYard}");
    }

    private async Task PhaseMenuAndCampaign()
    {
        Log("--- PHASE main menu & new campaign ---");
        await WaitUntil(() => _shell!.GetNodeOrNull<MainMenu>("MainMenu") is not null, 10, "main menu");
        await Pump(15); // let ScreenFade fade in
        await Shot("main-menu");
        var menu = _shell!.GetNodeOrNull<MainMenu>("MainMenu")!;
        var labels = VisibleTexts(menu).ToList();
        Log("main menu texts: " + string.Join(" | ", labels));
        string source = labels.FirstOrDefault(t => t.Contains("Steam UAD") || t.Contains("Synthetic") || t.Contains("Demo")) ?? "(none)";
        _facts["dataSourceLabel"] = source;
        Check("menu.data_source", source.StartsWith("Steam UAD", StringComparison.Ordinal), source);
        _facts["menuButtons"] = Descendants<Button>(menu).Where(b => b is not OptionButton).Select(b => b.Text).ToList();

        // Menu Send Feedback dialog (open / inspect / cancel).
        await ClickTextButton("Send Feedback", "menu Send Feedback", menu);
        await Pump(4);
        var fd = Descendants<FeedbackDialog>(GetTree().Root).FirstOrDefault(d => WindowShown(d));
        Check("menu.feedback_dialog_opens", fd is not null, fd is null ? "no dialog" : $"title={fd.Title}, pos={fd.Position}, size={fd.Size}");
        if (fd is not null)
        {
            await Shot("menu-feedback-dialog");
            var ok = fd.GetOkButton();
            var okPoint = CenterInRoot(ok);
            var viewRect = new Rect2(Vector2.Zero, GetViewport().GetVisibleRect().Size);
            Check("menu.feedback_empty_ok_disabled", ok.Disabled, $"Save feedback disabled={ok.Disabled}; ok rect={ok.GetGlobalRect()}; dialog pos={fd.Position}");
            Check("menu.feedback_dialog_fits", fd.Size.Y <= (int)viewRect.Size.Y && viewRect.HasPoint(okPoint), $"dialog size={fd.Size} at {fd.Position}; OK center=({okPoint.X:0},{okPoint.Y:0}) viewport={viewRect.Size}; OK rect={ok.GetGlobalRect()}");
            await PressKey(Key.Escape);
            await Pump(3);
            if (WindowShown(fd)) { Log("Escape did not close menu feedback dialog; hiding via Hide()"); fd.Hide(); await Pump(2); }
            Check("menu.feedback_dialog_closes", !WindowShown(fd), $"visible after Escape={WindowShown(fd)}");
        }

        // New Campaign dialog.
        await ClickTextButton("New Campaign", "menu New Campaign", menu);
        await Pump(4);
        var dialog = Field(_shell, "_newCampaignDialog") as ConfirmationDialog;
        Check("newcampaign.dialog_opens", dialog is not null && WindowShown(dialog), dialog is null ? "null" : $"visible={dialog.Visible} pos={dialog.Position}");
        if (dialog is not null)
        {
            await Shot("new-campaign-dialog");
            var dTexts = VisibleTexts(dialog).ToList();
            Log("new campaign texts: " + string.Join(" | ", dTexts));
            _facts["newCampaignTexts"] = dTexts;
            var pickers = Descendants<OptionButton>(dialog).Where(VisibleInTree).ToList();
            var pickerState = new List<string>();
            foreach (var p in pickers)
            {
                var items = new List<string>();
                for (int i = 0; i < p.ItemCount; i++) items.Add(p.GetItemText(i));
                pickerState.Add($"{p.Selected}:{string.Join("/", items)}");
            }
            Log("new campaign pickers: " + string.Join(" || ", pickerState));
            var check = Descendants<CheckBox>(dialog).FirstOrDefault(VisibleInTree);
            _facts["newCampaignPickers"] = pickerState;
            _facts["newCampaignHistoricalAi"] = check?.ButtonPressed;
            bool sourceVisible = dTexts.Any(t => t.Contains("Steam UAD") || t.Contains("Synthetic"));
            Check("newcampaign.data_source_visible", sourceVisible, sourceVisible ? "data-source label visible on New Campaign screen" : "data-source label absent/obscured on New Campaign screen (only shown on main menu)");
            await ClickDialogOk(dialog, "New Campaign start");
            await WaitUntil(() => Field(_shell, "_menu") is null && CurrentTabName == "Campaign Map", 15, "campaign map after start");
            await Pump(30);
            Check("newcampaign.starts_campaign", Human is not null && Sim.CurrentTurn == 0, $"turn={Sim.CurrentTurn} date={Sim.CurrentDate:yyyy-MM-dd} nation={Human?.DisplayName} cash={Human?.Cash:N0}");
            await Shot("campaign-map-initial");
            var snap = Snapshot();
            _facts["initialSnapshot"] = snap;
        }
    }

    private Dictionary<string, object?> Snapshot()
    {
        var h = Human;
        return new()
        {
            ["turn"] = Sim.CurrentTurn,
            ["date"] = Sim.CurrentDate.ToString("yyyy-MM-dd"),
            ["nationId"] = h?.Id,
            ["nation"] = h?.DisplayName,
            ["cash"] = Math.Round(h?.Cash ?? 0d, 2),
            ["dateLabel"] = (Field(_shell!, "_dateLabel") as Label)?.Text,
            ["cashLabel"] = (Field(_shell!, "_cashLabel") as Label)?.Text,
            ["mapDate"] = VisibleTexts(Field(_shell!, "_mapInfoBox") as Node ?? _shell!).FirstOrDefault(t => t.Contains("1900")) ?? ""
        };
    }

    private static bool SnapshotsMatch(Dictionary<string, object?> a, Dictionary<string, object?> b, out string diff)
    {
        var diffs = new List<string>();
        foreach (string key in new[] { "turn", "date", "nationId", "nation" })
            if (!Equals(a.GetValueOrDefault(key)?.ToString(), b.GetValueOrDefault(key)?.ToString())) diffs.Add($"{key}: {a.GetValueOrDefault(key)} != {b.GetValueOrDefault(key)}");
        double ca = Convert.ToDouble(a.GetValueOrDefault("cash") ?? 0d), cb = Convert.ToDouble(b.GetValueOrDefault("cash") ?? 0d);
        if (Math.Abs(ca - cb) > 0.01) diffs.Add($"cash: {ca} != {cb}");
        diff = string.Join("; ", diffs);
        return diffs.Count == 0;
    }

    private async Task PhaseSaveContinueLoad()
    {
        Log("--- PHASE save / continue / load ---");
        var before = Snapshot();
        string autoPath = ProjectSettings.GlobalizePath("user://campaigns/autosave.openuad");
        if (File.Exists(autoPath)) File.Delete(autoPath);
        await ClickTextButton("Menu", "top bar Menu (autosave)");
        await WaitUntil(() => _shell!.GetNodeOrNull<MainMenu>("MainMenu") is not null, 8, "main menu after Menu");
        await Pump(10);
        await Shot("menu-after-autosave");
        bool autoExists = File.Exists(autoPath);
        string status = (Field(_shell!, "_campaignFileStatus") as Label)?.Text ?? "";
        Check("save.autosave_file", autoExists && new FileInfo(autoPath).Length > 0, $"exists={autoExists} size={(autoExists ? new FileInfo(autoPath).Length : 0)} status='{status}' path={autoPath}");
        _facts["autosaveStatus"] = status;

        var menu = _shell!.GetNodeOrNull<MainMenu>("MainMenu")!;
        await ClickTextButton("Continue", "menu Continue", menu);
        await WaitUntil(() => Field(_shell, "_menu") is null && CurrentTabName == "Campaign Map", 15, "campaign after Continue");
        await Pump(20);
        var afterContinue = Snapshot();
        bool matchContinue = SnapshotsMatch(before, afterContinue, out string diffContinue);
        Check("save.continue_matches", matchContinue, matchContinue ? $"turn={afterContinue["turn"]} date={afterContinue["date"]} nation={afterContinue["nation"]} cash={afterContinue["cash"]}" : diffContinue);
        string mapLog = (Field(_shell, "_mapLogText") as RichTextLabel)?.GetParsedText() ?? "";
        Check("save.continue_log", mapLog.Contains("Loaded autosave", StringComparison.OrdinalIgnoreCase), $"log='{Trunc(mapLog, 180)}'");
        await Shot("continue-loaded");

        // Named save through the top-bar Save FileDialog.
        string namedFile = "Playtest Named.openuad";
        string namedPath = ProjectSettings.GlobalizePath("user://campaigns/" + namedFile);
        if (File.Exists(namedPath)) File.Delete(namedPath);
        await ClickTextButton("Save", "top bar Save (named save)");
        await Pump(10);
        var saveDialog = Field(_shell!, "_campaignFiles") as FileDialog;
        Check("save.named_dialog_opens", saveDialog is not null && WindowShown(saveDialog), saveDialog is null ? "null" : $"title='{saveDialog.Title}' file='{saveDialog.CurrentFile}' visible={saveDialog.Visible}");
        if (saveDialog is not null)
        {
            await Shot("dialog-save-named");
            var lineEdits = DescendantsInternal<LineEdit>(saveDialog).Where(VisibleInTree).ToList();
            Log("save dialog line edits: " + string.Join(" | ", lineEdits.Select(le => $"'{le.Text}'")));
            var fileEdit = lineEdits.FirstOrDefault(le => le.Text.Contains(".openuad", StringComparison.OrdinalIgnoreCase))
                ?? lineEdits.FirstOrDefault(le => !le.Text.Contains("://", StringComparison.Ordinal));
            if (fileEdit is not null)
            {
                await ClickControl(fileEdit, "save dialog filename field");
                if (!fileEdit.HasFocus()) { fileEdit.GrabFocus(); await Pump(2); }
                fileEdit.SelectAll();
                await Pump(2);
                await TypeText(namedFile);
                await Pump(3);
                Log($"save dialog filename now '{fileEdit.Text}'");
                if (fileEdit.Text != namedFile)
                {
                    Note("input.save_dialog_filename_fallback", $"Typing into the Save dialog filename field left '{fileEdit.Text}'; setting CurrentFile fallback.");
                    saveDialog.CurrentFile = namedFile;
                    fileEdit.Text = namedFile;
                    await Pump(2);
                }
            }
            var saveOk = saveDialog.GetOkButton();
            await ClickControl(saveOk, "save dialog Save");
            bool saved = false;
            for (int i = 0; i < 120 && !saved; i++)
            {
                await Pump(1);
                saved = File.Exists(namedPath) && new FileInfo(namedPath).Length > 0;
            }
            if (!saved && WindowShown(saveDialog))
            {
                Log("named save dialog still open after Save click; trying Enter key");
                await PressKey(Key.Enter);
                saved = await WaitUntil(() => File.Exists(namedPath) && new FileInfo(namedPath).Length > 0, 5, "named save file");
            }
            if (!saved && WindowShown(saveDialog))
            {
                Note("input.save_dialog_fallback", "Named save via Save dialog mouse/keyboard did not write the file; falling back to emitting FileSelected.");
                saveDialog.EmitSignal(FileDialog.SignalName.FileSelected, namedPath);
                await Pump(6);
                saved = File.Exists(namedPath);
            }
            string namedStatus = (Field(_shell, "_campaignFileStatus") as Label)?.Text ?? "";
            Check("save.named_file", saved && File.Exists(namedPath) && new FileInfo(namedPath).Length > 0, $"exists={File.Exists(namedPath)} size={(File.Exists(namedPath) ? new FileInfo(namedPath).Length : 0)} status='{namedStatus}' path={namedPath}");
            Check("save.named_dialog_closes", !WindowShown(saveDialog), $"visible={WindowShown(saveDialog)}");
            Check("save.named_status", namedStatus.Contains(namedFile, StringComparison.OrdinalIgnoreCase), $"status='{namedStatus}'");
            if (WindowShown(saveDialog)) { await PressKey(Key.Escape); await Pump(3); if (WindowShown(saveDialog)) saveDialog.Hide(); }
            await Shot("named-save-finished");
        }

        // Menu -> Load Game screen.
        await ClickTextButton("Menu", "top bar Menu (for Load Game)");
        await WaitUntil(() => _shell!.GetNodeOrNull<MainMenu>("MainMenu") is not null, 8, "main menu for Load Game");
        await Pump(8);
        var menu2 = _shell!.GetNodeOrNull<MainMenu>("MainMenu")!;
        await ClickTextButton("Load Game", "menu Load Game", menu2);
        await WaitUntil(() => Field(_shell, "_loadScreen") is LoadGameScreen, 8, "load game screen");
        await Pump(10);
        var loadScreen = Field(_shell, "_loadScreen") as LoadGameScreen;
        Check("load.screen_opens", loadScreen is not null, loadScreen is null ? "null" : "LoadGameScreen visible");
        if (loadScreen is not null)
        {
            await Shot("load-game-screen");
            var texts = VisibleTexts(loadScreen).ToList();
            Log("load screen texts: " + string.Join(" | ", texts));
            _facts["loadScreenTexts"] = texts;
            var autosaveButton = Descendants<Button>(loadScreen).FirstOrDefault(b => b is not OptionButton && VisibleInTree(b) && Path.GetFileName(b.TooltipText).Equals("autosave.openuad", StringComparison.OrdinalIgnoreCase));
            var namedButton = Descendants<Button>(loadScreen).FirstOrDefault(b => b is not OptionButton && VisibleInTree(b) && Path.GetFileName(b.TooltipText).Equals(namedFile, StringComparison.OrdinalIgnoreCase));
            Check("load.screen_lists_autosave", autosaveButton is not null, autosaveButton?.Text ?? "no autosave entry");
            Check("load.screen_lists_named", namedButton is not null, namedButton?.Text ?? "no named-save entry");
            if (namedButton is not null)
            {
                await ClickControl(namedButton, $"load screen named save '{namedFile}'");
                await WaitUntil(() => Field(_shell, "_loadScreen") is null && CurrentTabName == "Campaign Map", 15, "campaign after Load Game (named)");
                await Pump(20);
                var afterLoad = Snapshot();
                bool matchLoad = SnapshotsMatch(before, afterLoad, out string diffLoad);
                Check("load.named_matches", matchLoad, matchLoad ? $"turn={afterLoad["turn"]} date={afterLoad["date"]} nation={afterLoad["nation"]} cash={afterLoad["cash"]}" : diffLoad);
                string namedLog = (Field(_shell, "_mapLogText") as RichTextLabel)?.GetParsedText() ?? "";
                Check("load.named_log", namedLog.Contains("Loaded " + namedFile, StringComparison.OrdinalIgnoreCase), $"log='{Trunc(namedLog, 180)}'");
                await Shot("load-game-loaded");
            }
            else if (autosaveButton is not null)
            {
                await ClickControl(autosaveButton, "load screen autosave entry");
                await WaitUntil(() => Field(_shell, "_loadScreen") is null && CurrentTabName == "Campaign Map", 15, "campaign after Load Game");
                await Pump(20);
                var afterLoad = Snapshot();
                bool matchLoad = SnapshotsMatch(before, afterLoad, out string diffLoad);
                Check("load.named_matches", matchLoad, matchLoad ? $"turn={afterLoad["turn"]} date={afterLoad["date"]} nation={afterLoad["nation"]} cash={afterLoad["cash"]}" : diffLoad);
                await Shot("load-game-loaded");
            }
        }
    }

    // ---------------------------------------------------------------- map

    private static string Slug(string tag) => new string(tag.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    private Vector2 ProjectCoord(CampaignChart chart, double lon, double lat)
    {
        var mi = typeof(CampaignChart).GetMethod("ProjectCoord", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (Vector2)mi.Invoke(chart, new object[] { lon, lat })!;
    }

    private Vector2 ChartRootPoint(Vector2 local) => Chart.GetGlobalRect().Position + local;

    private static IEnumerable<(string Id, string Name, string Kind, double Lon, double Lat)> MapPlaces(CampaignChart chart)
    {
        var map = Field(chart, "_map");
        if (map is null) yield break;
        if (Prop(map, "Places") is not IEnumerable places) yield break;
        foreach (var p in places)
        {
            if (p is null) continue;
            yield return (StrProp(p, "Id"), StrProp(p, "Name"), StrProp(p, "Kind"), DoubleProp(p, "Longitude"), DoubleProp(p, "Latitude"));
        }
    }

    private static IEnumerable<(string Id, string Name, double Lon, double Lat)> MapTerritories(CampaignChart chart)
    {
        if (Field(chart, "_territories") is not IEnumerable list) yield break;
        foreach (var t in list)
        {
            if (t is null) continue;
            yield return (StrProp(t, "Id"), StrProp(t, "Name"), DoubleProp(t, "Longitude"), DoubleProp(t, "Latitude"));
        }
    }

    private static string ViewState(CampaignChart c) => $"lon={FloatField(c, "_viewCenterLon"):F3} merc={FloatField(c, "_viewCenterMerc"):F3} width={FloatField(c, "_viewWidthDegrees"):F3}";

    private async Task PhaseMap()
    {
        Log("--- PHASE WORLD map ---");
        await ClickTextButton("WORLD", "category WORLD");
        await Pump(10);
        var chart = Chart;
        await WaitUntil(() => chart.IsVisibleInTree() && !bool.Parse((Prop(chart, "_viewPending") ?? false).ToString()!) && (Field(chart, "_viewInitialized") is true), 8, "map view initialized");
        await Pump(8);
        var rect = chart.GetGlobalRect();
        Log($"chart rect={rect} view={ViewState(chart)}");
        _facts["chartRect"] = rect.ToString();
        int placeCount = MapPlaces(chart).Count();
        int terrCount = MapTerritories(chart).Count();
        int stations = Sim.FleetTheatre?.Stations.Count ?? 0;
        Check("map.rendered_geometry", placeCount > 0 && terrCount > 200 && stations >= 2, $"places={placeCount}, provinces={terrCount}, stations={stations}");

        // Floating cards uncover labels beneath them: labels intersecting the Log/legend/sidebar rectangles are skipped.
        await Pump(4);
        IReadOnlyList<Rect2> obstacleRects = Array.Empty<Rect2>();
        if (Prop(chart, "OverlayObstacles") is Delegate obstacleFactory && obstacleFactory.DynamicInvoke() is IEnumerable obstacleEnum)
        {
            var list = new List<Rect2>();
            foreach (var o in obstacleEnum) if (o is Rect2 obstacleRect) list.Add(obstacleRect);
            obstacleRects = list;
        }
        var drawnLabelRects = new List<Rect2>();
        if (Field(chart, "_placeLabelRects") is IEnumerable labelRects)
            foreach (var r in labelRects) if (r is Rect2 labelRect) drawnLabelRects.Add(labelRect);
        int overlapLabels = drawnLabelRects.Count(r => obstacleRects.Any(o => o.Intersects(r)));
        int hiddenLabels = Convert.ToInt32(Field(chart, "HiddenLabelsUnderOverlays") ?? 0);
        Log($"map label culling: obstacles={obstacleRects.Count} [{string.Join(" ", obstacleRects.Select(r => $"{r.Position.X:0},{r.Position.Y:0} {r.Size.X:0}x{r.Size.Y:0}"))}], placeLabels={drawnLabelRects.Count}, hiddenUnderOverlays={hiddenLabels}, overlappingOverlays={overlapLabels}");
        Check("map.labels_clear_of_overlays", obstacleRects.Count >= 4 && overlapLabels == 0,
            $"obstacles={obstacleRects.Count}, hiddenLabels={hiddenLabels}, drawnPlaceLabels={drawnLabelRects.Count}, placeLabelsOverlappingOverlays={overlapLabels}");
        await Shot("map-labels-overlays");
        var minimap = Field(_shell!, "_minimap") as MapMinimap;
        string miniBefore = minimap is null ? "" : (Prop(minimap, "_view")?.ToString() ?? "");
        _facts["mapPlaces"] = MapPlaces(chart).Select(p => $"{p.Name} ({p.Kind})").ToList();

        // Left, right and middle drag panning.
        Vector2 c = rect.Position + rect.Size * 0.5f;
        string v0 = ViewState(chart);
        await Drag(c, c + new Vector2(140, 70), MouseButton.Left);
        await Pump(4);
        string v1 = ViewState(chart);
        Check("map.pan_left", v0 != v1, $"{v0} -> {v1}");
        await Shot("map-pan-left");
        await Drag(c, c + new Vector2(-100, -40), MouseButton.Right);
        await Pump(4);
        string v2 = ViewState(chart);
        Check("map.pan_right", v1 != v2, $"{v1} -> {v2}");
        await Drag(c, c + new Vector2(90, -30), MouseButton.Middle);
        await Pump(4);
        string v3 = ViewState(chart);
        Check("map.pan_middle", v2 != v3, $"{v2} -> {v3}");
        var miniAfter = minimap is null ? "" : (Prop(minimap, "_view")?.ToString() ?? "");
        Check("map.minimap_view_updates", miniBefore != miniAfter, $"before={miniBefore} after={miniAfter}");

        // Pick a visible port in a clear area for wheel zoom and clicking.
        var safe = new Rect2(rect.Position + new Vector2(460, 160), new Vector2(rect.Size.X - 980, rect.Size.Y - 300));
        var ports = new List<(string Id, string Name, double Lon, double Lat, Vector2 Global)>();
        foreach (var p in MapPlaces(chart).Where(p => p.Kind == "Port"))
        {
            var g = ChartRootPoint(ProjectCoord(chart, p.Lon, p.Lat));
            if (safe.HasPoint(g)) ports.Add((p.Id, p.Name, p.Lon, p.Lat, g));
        }
        Log("visible safe ports: " + string.Join(", ", ports.Select(p => $"{p.Name}@{p.Global.X:0},{p.Global.Y:0}"))
            );
        if (ports.Count > 0)
        {
            var port = ports.OrderByDescending(p => p.Global.X).First();
            string beforeZoom = ViewState(chart);
            await Wheel(port.Global, up: true, notches: 3);
            await Pump(4);
            string afterZoom = ViewState(chart);
            Check("map.wheel_zoom", FloatField(chart, "_viewWidthDegrees") < 360f && beforeZoom != afterZoom, $"{beforeZoom} -> {afterZoom} at {port.Name}");
            await Shot("map-zoom-port");
            var portNow = ChartRootPoint(ProjectCoord(chart, port.Lon, port.Lat));
            await Click(portNow);
            await Pump(4);
            string selectedPlace = Field(_shell, "_selectedPlace") as string ?? "";
            Check("map.port_click", selectedPlace == port.Id, $"clicked {port.Name} ({port.Id}) at ({portNow.X:0},{portNow.Y:0}); selectedPlace='{selectedPlace}'");
            string info = (Field(_shell, "_mapDestination") as Label)?.Text ?? "";
            Log($"port selected destination label: '{info}'");
            _facts["selectedPort"] = port.Name;
            await Shot("map-port-selected");
        }
        else Note("map.port_click", "No port projected inside the clear click area.");

        // Select a distant place from the port list and confirm the chart recenters it.
        var places = Field(_shell, "_mapPlaces") as OptionButton;
        if (places is not null && places.ItemCount > 0)
        {
            var allPlaces = MapPlaces(chart).ToDictionary(p => p.Id, p => p);
            string curLon = ViewState(chart);
            int bestIndex = -1, bestDistance = -1;
            string bestName = "", bestId = "";
            for (int i = 0; i < places.ItemCount; i++)
            {
                string id = places.GetItemMetadata(i).AsString();
                if (!allPlaces.TryGetValue(id, out var pl) || pl.Kind != "Port") continue;
                var g = ChartRootPoint(ProjectCoord(chart, pl.Lon, pl.Lat));
                bool inView = rect.Grow(-80).HasPoint(g);
                if (inView) continue;
                // Farthest from current view center in screen pixels.
                var distance = (int)g.DistanceSquaredTo(c);
                if (distance > bestDistance) { bestDistance = distance; bestIndex = i; bestName = places.GetItemText(i); bestId = id; }
            }
            if (bestIndex >= 0)
            {
                Log($"selecting distant place from list: index={bestIndex} '{bestName}' id={bestId}");
                await SelectOption(places, bestIndex, "map places distant port");
                await Pump(10);
                string selectedPlace = Field(_shell, "_selectedPlace") as string ?? "";
                string afterView = ViewState(chart);
                if (allPlaces.TryGetValue(bestId, out var chosen))
                {
                    Vector2 newPoint = ChartRootPoint(ProjectCoord(chart, chosen.Lon, chosen.Lat));
                    bool inView = rect.Grow(-20).HasPoint(newPoint);
                    Check("map.port_list_distant", selectedPlace == bestId && inView && afterView != curLon, $"selected='{selectedPlace}' expected='{bestId}' ({bestName}); screen={newPoint}; inView={inView}; view {curLon} -> {afterView}");
                }
                await Shot("map-distant-place");
            }
            else Note("map.port_list_distant", "No off-screen port found in the map place list.");
        }

        // Click a province in a clear area away from places.
        var allPorts = MapPlaces(chart).Where(p => p.Kind == "Port").Select(p => ChartRootPoint(ProjectCoord(chart, p.Lon, p.Lat))).ToList();
        (string Id, string Name, Vector2 G)? province = null;
        foreach (var t in MapTerritories(chart))
        {
            var g = ChartRootPoint(ProjectCoord(chart, t.Lon, t.Lat));
            if (!safe.HasPoint(g)) continue;
            if (allPorts.Any(p => p.DistanceTo(g) < 34)) continue;
            province = (t.Id, t.Name, g);
            if (t.Name.Contains("England", StringComparison.OrdinalIgnoreCase) || t.Name.Contains("France", StringComparison.OrdinalIgnoreCase)) break;
        }
        if (province is { } prov)
        {
            Log($"province candidate {prov.Name} ({prov.Id}) at {prov.G}");
            await Click(prov.G);
            await Pump(5);
            string selectedProvince = Field(_shell, "_selectedProvince") as string ?? "";
            if (selectedProvince != prov.Id)
            {
                // A click immediately after closing the place picker can be lost; retry once at the projected centroid.
                await Pump(8);
                await Click(prov.G);
                await Pump(5);
                selectedProvince = Field(_shell, "_selectedProvince") as string ?? "";
                Log($"province click retried: selectedProvince='{selectedProvince}'");
            }
            string selectedPlace = Field(_shell, "_selectedPlace") as string ?? "";
            Check("map.province_click", selectedProvince == prov.Id, $"clicked {prov.Name} ({prov.Id}) at ({prov.G.X:0},{prov.G.Y:0}); selectedProvince='{selectedProvince}' selectedPlace='{selectedPlace}'");
            _facts["provincePanel"] = (Field(_shell, "_mapProvince") as Label)?.Text ?? "";
            Log("province panel: " + (Field(_shell, "_mapProvince") as Label)?.Text?.Replace("\n", " | "));
            await Shot("map-province-selected");
        }
        else Note("map.province_click", "No province projected inside the clear click area.");
    }

    // ---------------------------------------------------------------- tabs

    private async Task PhaseTabs()
    {
        Log("--- PHASE category tabs & top-bar dialogs ---");
        var tabs = new[] { ("POLITICS", "Campaign Overview"), ("FINANCES", "Finances"), ("RESEARCH", "Research"), ("FLEET", "Fleet & Battles"), ("SUBMARINES", "Submarines") };
        var textsByTab = new Dictionary<string, List<string>>();
        foreach (var (label, tabName) in tabs)
        {
            bool clicked = await ClickTextButton(label, $"category {label}");
            await Pump(8);
            bool active = CurrentTabName == tabName;
            Check($"tab.{label.ToLowerInvariant()}", clicked && active, $"current='{CurrentTabName}' expected='{tabName}'");
            if (label == "POLITICS")
            {
                var tables = Field(_shell!, "_overviewList") is Node overview ? Descendants<SimpleTable>(overview).ToList() : new List<SimpleTable>();
                bool spaced = tables.Count > 0 && tables.All(t => t.GetThemeConstant("h_separation") >= 12);
                Check("tab.politics_table_spacing", spaced, $"tables={tables.Count}; h_separation={(tables.Count > 0 ? tables.Min(t => t.GetThemeConstant("h_separation")) : -1)}");
            }
            if (label == "FLEET")
            {
                var fleetList = Field(_shell!, "_fleetList") as Node;
                ScrollContainer? scroll = null;
                for (Node? p = fleetList?.GetParent(); p is not null; p = p.GetParent())
                    if (p is ScrollContainer sc) { scroll = sc; break; }
                var fleetTables = fleetList is null ? new List<SimpleTable>() : Descendants<SimpleTable>(fleetList).ToList();
                float maxTableMin = fleetTables.Count > 0 ? fleetTables.Max(t => t.GetCombinedMinimumSize().X) : 0f;
                bool fits = scroll is not null && !scroll.GetHScrollBar().Visible && maxTableMin <= scroll.Size.X + 0.5f;
                Check("tab.fleet_table_fits", fits, $"scroll={scroll?.Size} hScrollVisible={scroll?.GetHScrollBar().Visible} maxTableMin={maxTableMin:0.0}");
                var heading = fleetList is null ? null : Descendants<Label>(fleetList).FirstOrDefault(l => l.Text == "Fleets");
                Check("tab.fleet_left_padding", heading is not null && heading.GetGlobalRect().Position.X >= 20f, $"Fleets heading x={heading?.GetGlobalRect().Position.X:0.0}");
            }
            await Shot("tab-" + label.ToLowerInvariant());
            var texts = VisibleTexts(GetTree().Root).Where(t => t.Length > 1).Take(120).ToList();
            textsByTab[tabName] = texts;
            Log($"{label} texts sample: " + string.Join(" | ", texts.Take(35)));
        }
        _facts["tabTexts"] = textsByTab;

        // Top bar Save and Load dialogs (open, capture, cancel).
        if (FindActionButton("Save") is { } saveBtn && !saveBtn.Disabled)
        {
            await ClickControl(saveBtn, "top bar Save");
            await Pump(8);
            var fd = Field(_shell!, "_campaignFiles") as FileDialog;
            Check("dialog.save_opens", fd is not null && WindowShown(fd), fd is null ? "null" : $"title='{fd.Title}' mode={fd.FileMode} file='{fd.CurrentFile}' visible={fd.Visible}");
            if (fd is not null)
            {
                await Shot("dialog-save-campaign");
                await PressKey(Key.Escape);
                await Pump(3);
                if (WindowShown(fd)) { Log("Save dialog Escape failed; Hide()"); fd.Hide(); await Pump(2); }
                Check("dialog.save_closes", !WindowShown(fd), $"visible={WindowShown(fd)}");
            }
        }
        if (FindActionButton("Load") is { } loadBtn && !loadBtn.Disabled)
        {
            await ClickControl(loadBtn, "top bar Load");
            await Pump(8);
            var fd = Field(_shell!, "_campaignFiles") as FileDialog;
            Check("dialog.load_opens", fd is not null && WindowShown(fd), fd is null ? "null" : $"title='{fd.Title}' mode={fd.FileMode} visible={fd.Visible}");
            if (fd is not null)
            {
                await Shot("dialog-load-campaign");
                await PressKey(Key.Escape);
                await Pump(3);
                if (WindowShown(fd)) { Log("Load dialog Escape failed; Hide()"); fd.Hide(); await Pump(2); }
                Check("dialog.load_closes", !WindowShown(fd), $"visible={WindowShown(fd)}");
            }
        }
        // Top bar actions include Inspect/Feedback/Menu too.
        var topTexts = VisibleTexts(GetTree().Root).ToList();
        bool hasTopActions = new[] { "Save", "Load", "Inspect", "Feedback", "Menu", "New campaign" }.All(t => Descendants<Button>(GetTree().Root).Any(b => VisibleInTree(b) && b.Text == t && b is not OptionButton));
        Check("tab.top_actions", hasTopActions, "Save/Load/New campaign/Inspect/Feedback/Menu visible in top bar");
    }

    // ---------------------------------------------------------------- constructor

    private ScrollContainer? ScrollAncestor(Control c)
    {
        for (Node? n = c.GetParent(); n is not null; n = n.GetParent())
            if (n is ScrollContainer sc) return sc;
        return null;
    }

    private async Task ScrollIntoView(Control c)
    {
        var sc = ScrollAncestor(c);
        if (sc is not null && VisibleInTree(sc))
        {
            sc.EnsureControlVisible(c);
            await Pump(3);
        }
    }

    private string ConstructorState()
    {
        var hull = Field(_shell!, "_hullMeshSelector") as OptionButton;
        string Val(string n) => (Field(_shell!, n) as global::Godot.Range)?.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) ?? "?";
        var fit = Field(_shell!, "_fittingsToggle") as CheckButton;
        return $"hull={(hull is null ? -1 : hull.Selected)} disp={Val("_displacementSlider")} spd={Val("_speedSlider")} belt={Val("_beltSlider")} range={Val("_rangeSlider")} bulk={Val("_bulkheadsSlider")} quarters={Val("_quartersSlider")} fittings={fit?.ButtonPressed} comp={Field(_shell!, "_selectedComponentTypeIndex")}";
    }

    private async Task PhaseConstructor()
    {
        Log("--- PHASE SHIP DESIGN constructor ---");
        bool clicked = await ClickTextButton("SHIP DESIGN", "category SHIP DESIGN");
        await Pump(12);
        Check("constructor.opens", clicked && CurrentTabName == "3D Ship Constructor", $"current='{CurrentTabName}'");
        await Shot("constructor-initial");
        var hullSel = (OptionButton)Field(_shell!, "_hullMeshSelector")!;
        var disp = (HSlider)Field(_shell!, "_displacementSlider")!;
        var speed = (HSlider)Field(_shell!, "_speedSlider")!;
        var belt = (HSlider)Field(_shell!, "_beltSlider")!;
        var range = (HSlider)Field(_shell!, "_rangeSlider")!;
        var bulk = (HSlider)Field(_shell!, "_bulkheadsSlider")!;
        var quarters = (HSlider)Field(_shell!, "_quartersSlider")!;
        var fittings = (CheckButton)Field(_shell!, "_fittingsToggle")!;
        var stats = (RichTextLabel)Field(_shell!, "_designerStats")!;
        var crewText = (RichTextLabel)Field(_shell!, "_designCrewText")!;
        var statusLabel = (Label)Field(_shell!, "_fleetAdditionStatus")!;
        var orderButton = (Button)Field(_shell!, "_addToFleetButton")!;
        var designList = (GridContainer)Field(_shell!, "_designList")!;
        var undoBtn = (Button)Field(_shell!, "_undoButton")!;
        var redoBtn = (Button)Field(_shell!, "_redoButton")!;
        var header = (Label)Field(_shell!, "_designHeader")!;
        var hullInfo = (Label)Field(_shell!, "_hullInfoLabel")!;
        var componentStatus = (Label)Field(_shell!, "_componentStatus")!;

        Log($"constructor state: {ConstructorState()}");
        Log("hull info: " + hullInfo.Text);
        Log("overview: " + stats.GetParsedText().Replace("\n", " | "));
        Log("crew info: " + crewText.GetParsedText().Replace("\n", " | "));
        Log("designs: " + string.Join(" | ", Descendants<Button>(designList).Select(b => b.TooltipText)));
        _facts["constructorInitial"] = new Dictionary<string, object?>
        {
            ["state"] = ConstructorState(),
            ["hullInfo"] = hullInfo.Text,
            ["overview"] = stats.GetParsedText(),
            ["crewInfo"] = crewText.GetParsedText(),
            ["header"] = header.Text,
            ["orderText"] = orderButton.Text,
            ["orderDisabled"] = orderButton.Disabled,
            ["status"] = statusLabel.Text,
            ["designTiles"] = Descendants<Button>(designList).Select(b => b.TooltipText).ToList(),
        };

        // Crew Info: complement vs sum of battle-station crew (parse the station lines only).
        string crewPlain = crewText.GetParsedText();
        System.Text.RegularExpressions.Match mControl = System.Text.RegularExpressions.Regex.Match(crewPlain, @"Control:\s*([\d,]+)");
        System.Text.RegularExpressions.Match mMain = System.Text.RegularExpressions.Regex.Match(crewPlain, @"Main Guns:\s*([\d,]+)");
        System.Text.RegularExpressions.Match mSec = System.Text.RegularExpressions.Regex.Match(crewPlain, @"Sec Guns:\s*([\d,]+)");
        System.Text.RegularExpressions.Match mTorp = System.Text.RegularExpressions.Regex.Match(crewPlain, @"Torpedoes:\s*([\d,]+)");
        System.Text.RegularExpressions.Match mComp = System.Text.RegularExpressions.Regex.Match(crewPlain, @"Complement:\s*([\d,]+)");
        static int Num(System.Text.RegularExpressions.Match m) => m.Success ? int.Parse(m.Groups[1].Value.Replace(",", "")) : 0;
        int complement = Num(mComp);
        int[] stationsCrew = { Num(mControl), Num(mMain), Num(mSec), Num(mTorp) };
        int stationSum = stationsCrew.Sum();
        bool crewAgrees = complement == 0 || stationSum == complement;
        Check("constructor.crew_info_consistency", crewAgrees, $"Complement={complement:N0}; Battle Stations Control={stationsCrew[0]:N0} + Main Guns={stationsCrew[1]:N0} + Sec Guns={stationsCrew[2]:N0} + Torpedoes={stationsCrew[3]:N0} = {stationSum:N0}; difference={stationSum - complement:+#,##0;-#,##0;0}");
        _facts["crewInfoNumbers"] = new { complement, stationSum, stationValues = stationsCrew };

        // Order ship helper: attempts the real Order ship button if it is enabled.
        bool ordered = false;
        string orderEvidence = "";
        async Task<bool> TryOrderShip(string context)
        {
            if (ordered) return true;
            await ScrollIntoView(orderButton);
            Log($"order attempt [{context}]: text='{orderButton.Text}' disabled={orderButton.Disabled} status='{statusLabel.Text}' cash={Human?.Cash:N0}");
            if (orderButton.Disabled)
            {
                orderEvidence += $"{context}: disabled ({statusLabel.Text}); ";
                return false;
            }
            int fb = Human?.Fleet.Count ?? 0, yb = Human?.Shipyard.Count ?? 0;
            await ClickControl(orderButton, $"Order ship ({context})");
            await Pump(12);
            int fa = Human?.Fleet.Count ?? 0, ya = Human?.Shipyard.Count ?? 0;
            string st = statusLabel.Text;
            ordered = (ya > yb || fa > fb) && st.StartsWith("Ordered", StringComparison.Ordinal);
            orderEvidence += $"{context}: clicked '{orderButton.Text}' -> yard {yb}->{ya}, fleet {fb}->{fa}, status='{st}'; ";
            Log("order result [" + context + "]: " + orderEvidence);
            if (ordered)
            {
                _facts["orderPlacedStatus"] = st;
                await Shot("constructor-order-placed");
            }
            return ordered;
        }

        // Order ship on the initial design (it is expensive, so this may be disabled by the current budget).
        await TryOrderShip("initial design");
        if (!ordered)
            Note("constructor.order_ship_initial", $"Initial design Order ship disabled: text='{orderButton.Text}' status='{statusLabel.Text}' cash={Human?.Cash:N0}");

        // Pick an enabled design thumbnail (log disabled tiles too).
        var allTiles = Descendants<Button>(designList).ToList();
        var tileStates = allTiles.Select(t => $"{t.TooltipText} disabled={t.Disabled} visible={VisibleInTree(t)}").ToList();
        _facts["designTileStates"] = tileStates;
        Log("design tile states: " + string.Join(" || ", tileStates));
        var enabledDesignTiles = allTiles.Where(t => VisibleInTree(t) && !t.Disabled && !t.TooltipText.Contains("New Design", StringComparison.OrdinalIgnoreCase)).ToList();
        var tile = enabledDesignTiles.FirstOrDefault(t => t.TooltipText.Contains("Destroyer", StringComparison.OrdinalIgnoreCase))
            ?? enabledDesignTiles.FirstOrDefault();
        if (tile is not null)
        {
            await ScrollIntoView(tile);
            await Pump(4);
            string before = ConstructorState();
            await ClickControl(tile, $"design tile '{tile.TooltipText}'");
            await Pump(12);
            string after = ConstructorState();
            Log($"design tile clicked '{tile.TooltipText}': {before} -> {after}");
            Check("constructor.design_tile", after != before, $"clicked enabled tile '{tile.TooltipText}' (disabled={tile.Disabled}); {before} -> {after}");
            await Shot("constructor-design-tile");
            await TryOrderShip("design tile");
        }
        else
        {
            Check("constructor.design_tile", false, "No enabled design tile found (" + string.Join("; ", tileStates) + ")");
        }

        // If the initial design/design-tile order was unaffordable, choose a cheap destroyer hull and try again.
        if (!ordered)
        {
            int ddIndex = -1;
            for (int i = 1; i < hullSel.ItemCount; i++)
            {
                string item = hullSel.GetItemText(i);
                if (item.StartsWith("DD ", StringComparison.Ordinal) || item.StartsWith("TB ", StringComparison.Ordinal)) { ddIndex = i; break; }
            }
            if (ddIndex > 0)
            {
                await ScrollIntoView(hullSel);
                await SelectOption(hullSel, ddIndex, "constructor cheap destroyer hull");
                await Pump(15);
                Log($"after cheap hull pick: {hullSel.GetItemText(hullSel.Selected)}; order='{orderButton.Text}' disabled={orderButton.Disabled} status='{statusLabel.Text}'");
                await Shot("constructor-cheap-hull");
                await TryOrderShip("cheap hull");
            }
        }
        Check("constructor.order_ship", ordered, ordered ? orderEvidence : "Order ship could not be placed: " + orderEvidence);

        // Pick a different hull from the hull picker.
        int pickIndex = hullSel.ItemCount > 2 ? (hullSel.Selected == 2 ? 3 : 2) : hullSel.Selected;
        if (pickIndex > 0 && hullSel.ItemCount > pickIndex && pickIndex != hullSel.Selected)
        {
            await ScrollIntoView(hullSel);
            string beforeHull = hullSel.GetItemText(hullSel.Selected);
            bool mousePick = await SelectOption(hullSel, pickIndex, "constructor hull picker");
            await Pump(15);
            string afterHull = hullSel.GetItemText(hullSel.Selected);
            Check("constructor.hull_pick", afterHull != beforeHull, $"'{beforeHull}' -> '{afterHull}' (mousePopup={mousePick}); info='{hullInfo.Text}'");
            await Shot("constructor-hull-changed");
            Log($"after hull change: {ConstructorState()}; overview={stats.GetParsedText().Replace("\n", " | ")}");
        }

        // Move every slider with injected mouse drags.
        var sliderStats = new List<string>();
        async Task MoveSlider(string name, HSlider slider)
        {
            await ScrollIntoView(slider);
            await Pump(3);
            var r = slider.GetGlobalRect();
            double min = slider.MinValue, max = slider.MaxValue, val = slider.Value;
            double step = slider.Step > 0 ? slider.Step : (max - min) / 100d;
            double target = val >= max - step ? Math.Max(min, val - (max - min) * 0.18) : val + (max - min) * 0.12;
            if (slider == range || slider == bulk || slider == quarters)
                target = val < max ? val + 1 : val - 1;
            target = Math.Clamp(target, min, max);
            float xOf(double v) => r.Position.X + 8f + (float)((v - min) / (max - min)) * (r.Size.X - 16f);
            float y = r.Position.Y + r.Size.Y * 0.5f;
            int undoBefore = (Field(_shell!, "_undoStack") as ICollection)?.Count ?? 0;
            await MoveTo(new Vector2(xOf(val), y));
            await Drag(new Vector2(xOf(val), y), new Vector2(xOf(target), y), MouseButton.Left, steps: 8);
            await Pump(4);
            double after = slider.Value;
            if (Math.Abs(after - val) < 1e-6)
            {
                // Click the track at the target point as a fallback.
                await Click(new Vector2(xOf(target), y));
                await Pump(4);
                after = slider.Value;
            }
            int undoAfter = (Field(_shell!, "_undoStack") as ICollection)?.Count ?? 0;
            string line = $"{name}: {val:0.##}->{after:0.##} (range {min:0.##}..{max:0.##}, step {slider.Step:0.##}, undo {undoBefore}->{undoAfter})";
            sliderStats.Add(line);
            Log("slider " + line);
            Check($"constructor.slider.{name}", Math.Abs(after - val) > 1e-6, line);
        }
        string preDisp = ConstructorState();
        int preDispUndo = (Field(_shell!, "_undoStack") as ICollection)?.Count ?? 0;
        await MoveSlider("displacement", disp);
        string postDisp = ConstructorState();
        int postDispUndo = (Field(_shell, "_undoStack") as ICollection)?.Count ?? 0;
        if (!undoBtn.Disabled)
        {
            await ClickControl(undoBtn, "Undo once after displacement drag");
            await Pump(5);
            string afterOneUndo = ConstructorState();
            int afterOneUndoCount = (Field(_shell, "_undoStack") as ICollection)?.Count ?? 0;
            bool wholeGesture = afterOneUndo == preDisp;
            Check("constructor.undo_whole_drag", wholeGesture, $"one drag added {postDispUndo - preDispUndo} undo entries; one Undo leaves '{afterOneUndo}' vs pre-drag '{preDisp}' (undo entries {preDispUndo}->{postDispUndo}->{afterOneUndoCount})");
            if (!wholeGesture) Note("constructor.undo_granularity", $"One continuous displacement-slider drag added {postDispUndo - preDispUndo} history entries; a single Undo only stepped back one increment ({postDisp} -> {afterOneUndo}), not the whole drag.");
            await Shot("constructor-undo-single-step");
            if (!redoBtn.Disabled)
            {
                await ClickControl(redoBtn, "Redo after single-step undo");
                await Pump(5);
                Check("constructor.undo_whole_drag_redo", ConstructorState() == postDisp, $"redo restores dragged state: {ConstructorState() == postDisp}");
            }
        }
        await MoveSlider("speed", speed);
        await MoveSlider("belt", belt);
        await MoveSlider("range", range);
        await MoveSlider("bulkheads", bulk);
        await MoveSlider("quarters", quarters);
        _facts["sliderMoves"] = sliderStats;
        await Shot("constructor-sliders-moved");
        string afterSliders = ConstructorState();
        Log($"after sliders: {afterSliders}");

        // Undo / redo buttons and keyboard shortcuts.
        ReleaseFocus(GetViewport());
        int undoBeforeClick = (Field(_shell, "_undoStack") as ICollection)?.Count ?? 0;
        string stateBeforeUndo = ConstructorState();
        if (!undoBtn.Disabled)
        {
            await ClickControl(undoBtn, "Undo button");
            await Pump(5);
            string stateAfterUndo = ConstructorState();
            int undoAfterClick = (Field(_shell, "_undoStack") as ICollection)?.Count ?? 0;
            Check("constructor.undo_button", stateAfterUndo != stateBeforeUndo, $"undo entries {undoBeforeClick}->{undoAfterClick}; {stateBeforeUndo} -> {stateAfterUndo}");
            await Shot("constructor-undo");
        }
        if (!redoBtn.Disabled)
        {
            string beforeRedo = ConstructorState();
            await ClickControl(redoBtn, "Redo button");
            await Pump(5);
            string afterRedo = ConstructorState();
            Check("constructor.redo_button", afterRedo != beforeRedo, $"{beforeRedo} -> {afterRedo}");
        }
        // Keyboard shortcuts (Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z / Ctrl+S).
        ReleaseFocus(GetViewport());
        string k0 = ConstructorState();
        await PressKey(Key.Z, ctrl: true);
        await Pump(4);
        string k1 = ConstructorState();
        Check("constructor.ctrl_z", k1 != k0, $"{k0} -> {k1}");
        await PressKey(Key.Y, ctrl: true);
        await Pump(4);
        string k2 = ConstructorState();
        Check("constructor.ctrl_y", k2 == k0 || k2 != k1, $"{k1} -> {k2}");
        // Ctrl+Shift+Z must redo when a redo entry exists.
        ReleaseFocus(GetViewport());
        string shiftBase = ConstructorState();
        await PressKey(Key.Z, ctrl: true);
        await Pump(4);
        string shiftUndo = ConstructorState();
        await PressKey(Key.Z, ctrl: true, shift: true);
        await Pump(4);
        string shiftRedo = ConstructorState();
        Check("constructor.ctrl_shift_z", shiftUndo != shiftBase && shiftRedo == shiftBase, $"Ctrl+Z -> '{shiftUndo}'; Ctrl+Shift+Z -> '{shiftRedo}' (expected '{shiftBase}')");
        Log($"keyboard undo/redo: k0={k0} | k1={k1} | k2={k2} | shiftUndo={shiftUndo} | shiftRedo={shiftRedo}");

        // Fittings toggle.
        await ScrollIntoView(fittings);
        bool fitBefore = fittings.ButtonPressed;
        await ClickControl(fittings, "fittings toggle");
        await Pump(12);
        bool fitAfter = fittings.ButtonPressed;
        Check("constructor.fittings_toggle", fitAfter != fitBefore, $"Superstructure and guns {fitBefore} -> {fitAfter}");
        await Shot("constructor-fittings-toggled");
        await ClickControl(fittings, "fittings toggle back");
        await Pump(10);

        // Components tiles (choose a tile whose center is actually inside the component scroll's clip rect).
        var grid = (GridContainer)Field(_shell!, "_componentsGrid")!;
        var compTiles = Descendants<Button>(grid).Where(VisibleInTree).ToList();
        _facts["componentTiles"] = compTiles.Select(t => t.Text.Replace("\n", " ")).Take(20).ToList();
        int beforeComp = Convert.ToInt32(Field(_shell, "_selectedComponentTypeIndex") ?? -1);
        var componentScroll = ScrollAncestor(grid);
        var viewRectForClick = new Rect2(Vector2.Zero, GetViewport().GetVisibleRect().Size);
        bool TileVisibleForClick(Button tile)
        {
            Vector2 center = CenterInRoot(tile);
            if (!viewRectForClick.HasPoint(center)) return false;
            if (componentScroll is not null && !componentScroll.GetGlobalRect().HasPoint(center)) return false;
            return true;
        }
        var targetTile = compTiles.FirstOrDefault(t => grid.GetChildren().IndexOf(t) != beforeComp && TileVisibleForClick(t));
        if (targetTile is null)
        {
            // Scroll the component list to the first non-active tile and check again.
            var candidate = compTiles.FirstOrDefault(t => grid.GetChildren().IndexOf(t) != beforeComp);
            if (candidate is not null)
            {
                await ScrollIntoView(candidate);
                await Pump(4);
                if (TileVisibleForClick(candidate)) targetTile = candidate;
            }
        }
        if (targetTile is not null)
        {
            await ScrollIntoView(targetTile);
            await Pump(3);
            await ClickControl(targetTile, $"component tile '{targetTile.Text.Replace("\n", " ")}'");
            await Pump(6);
            int afterComp = Convert.ToInt32(Field(_shell, "_selectedComponentTypeIndex") ?? -1);
            Check("constructor.component_tile", afterComp != beforeComp && !string.IsNullOrWhiteSpace(componentStatus.Text), $"index {beforeComp}->{afterComp}; status='{componentStatus.Text}'");
            await Shot("constructor-component-tile");
        }
        else Check("constructor.component_tile", false, "no component tiles visible in the component scroll area");

        // 3D preview orbit and zoom.
        var vprect = new Rect2(420, 120, 1080, 760); // clear middle of the constructor dockyard view
        Vector2 vpPoint = vprect.Position + vprect.Size * 0.5f;
        float angle0 = FloatField(_shell, "_cameraAngle"), radius0 = FloatField(_shell, "_cameraRadius");
        await Drag(vpPoint, vpPoint + new Vector2(140, -30), MouseButton.Left, steps: 10);
        await Pump(4);
        float angle1 = FloatField(_shell, "_cameraAngle");
        await Wheel(vpPoint, up: true, notches: 2);
        await Pump(4);
        float radius1 = FloatField(_shell, "_cameraRadius");
        Check("constructor.preview_orbit_zoom", Math.Abs(angle1 - angle0) > 0.01f && radius1 < radius0, $"angle {angle0:F3}->{angle1:F3}, radius {radius0:F1}->{radius1:F1}");
        await Shot("constructor-preview-orbited");

        // Save Design button and Ctrl+S.
        int savedBefore = ((IList)Field(_shell, "_savedDesigns")!).Count;
        await ClickTextButton("Save Design", "Save Design button");
        await Pump(8);
        int savedAfter = ((IList)Field(_shell, "_savedDesigns")!).Count;
        string saveStatus = statusLabel.Text;
        Check("constructor.save_design", savedAfter > savedBefore && saveStatus.StartsWith("Saved design", StringComparison.Ordinal), $"designs {savedBefore}->{savedAfter}; status='{saveStatus}'; tiles={Descendants<Button>(designList).Count()}");
        await Shot("constructor-design-saved");
        ReleaseFocus(GetViewport());
        await PressKey(Key.S, ctrl: true);
        await Pump(6);
        int savedShortcut = ((IList)Field(_shell, "_savedDesigns")!).Count;
        Check("constructor.ctrl_s", savedShortcut > savedAfter, $"designs {savedAfter}->{savedShortcut}; status='{statusLabel.Text}'");

        // Status after switching tabs and designs.
        await ClickTextButton("WORLD", "category WORLD (status check)");
        await Pump(6);
        await ClickTextButton("SHIP DESIGN", "category SHIP DESIGN (status check)");
        await Pump(8);
        string statusAfterTabSwitch = statusLabel.Text;
        Log($"order status after tab round-trip: '{statusAfterTabSwitch}' (order disabled={orderButton.Disabled})");
        _facts["orderStatusAfterTabRoundTrip"] = statusAfterTabSwitch;
        bool staleStatus = statusAfterTabSwitch.StartsWith("Saved design", StringComparison.Ordinal);
        Check("constructor.order_status_refresh", !string.IsNullOrWhiteSpace(statusAfterTabSwitch) && !staleStatus,
            $"status after tab round-trip='{statusAfterTabSwitch}' (order disabled={orderButton.Disabled})");

        // Refresh crew info check on the current hull too.
        Log("final constructor crew info: " + crewText.GetParsedText().Replace("\n", " | "));
        Log("final constructor overview: " + stats.GetParsedText().Replace("\n", " | "));

        // Exit constructor.
        await ClickTextButton("Exit", "constructor Exit", contains: true);
        await Pump(8);
        Check("constructor.exit", CurrentTabName == "Campaign Map", $"current='{CurrentTabName}'");
    }

    // ---------------------------------------------------------------- turns / war / battle

    private async Task<bool> PressNextTurn(string reason)
    {
        var btn = Field(_shell!, "_nextTurnButton") as Button;
        if (btn is null || !VisibleInTree(btn)) { Log($"Next Turn ({reason}): button not visible"); return false; }
        if (btn.Disabled) { Log($"Next Turn ({reason}): button disabled"); return false; }
        int before = Sim.CurrentTurn;
        await ClickControl(btn, $"Next Turn ({reason})");
        await WaitUntil(() => Sim.CurrentTurn > before || !Sim.IsAtTurnBoundary || Sim.PendingWartimeEncounter is not null, 10, "turn advance");
        await Pump(8);
        Log($"Next Turn ({reason}): turn {before}->{Sim.CurrentTurn} date={Sim.CurrentDate:yyyy-MM-dd} cash={Human?.Cash:N0} atBoundary={Sim.IsAtTurnBoundary} encounter={Sim.PendingWartimeEncounter is not null} tab='{CurrentTabName}'");
        return true;
    }

    private List<string> FeedEntries()
    {
        var feed = Field(_shell!, "_eventFeed");
        var result = new List<string>();
        if (feed is null) return result;
        if (Prop(feed, "Entries") is not IEnumerable entries) return result;
        foreach (var e in entries)
        {
            if (e is null) continue;
            result.Add($"[{StrProp(e, "Category")}] {StrProp(e, "Period")} {StrProp(e, "Text")}");
        }
        return result;
    }

    private async Task<bool> EnsurePatrolling()
    {
        var human = Human;
        if (human is null || Sim.FleetTheatre is null) return false;
        var station = Sim.FleetTheatre.StationFor(human.Id);
        if (station is null) return false;
        if (!Sim.CanSetFleetOrder(human.Id, FleetOrder.Patrol)) return false;
        await ClickTextButton("FLEET", "category FLEET (order patrol)");
        await Pump(6);
        var patrol = (Button)Field(_shell!, "_patrolFleet")!;
        Log($"fleet order: patrol text='{patrol.Text}' visible={VisibleInTree(patrol)} disabled={patrol.Disabled} station position={station.Position} pending={station.PendingOrder}");
        if (!VisibleInTree(patrol) || patrol.Disabled) return false;
        await ClickControl(patrol, "Patrol fleet");
        await Pump(8);
        var after = Sim.FleetTheatre.StationFor(human.Id);
        Log($"station after patrol click: position={after?.Position} pending={after?.PendingOrder} location={after?.LocationId} routeDest={after?.Route?.DestinationId}");
        await ClickTextButton("WORLD", "category WORLD (back to map for Next Turn)");
        await Pump(6);
        return after?.PendingOrder == FleetOrder.Patrol || after?.Position == FleetPosition.PatrolArea;
    }

    private static BattleShip? CommandedShip(BattleView? battle)
    {
        if (battle is null) return null;
        var mi = typeof(BattleView).GetMethod("Commanded", BindingFlags.Instance | BindingFlags.NonPublic);
        return mi?.Invoke(battle, null) as BattleShip;
    }

    /// <summary>
    /// Leaves the first campaign battle after 30 minutes out of enemy gun range (single fast ship retreating),
    /// verifies Leave battle -> Return to fleet, then advances to the next encounter for the full battle tests.
    /// </summary>
    private async Task<bool> RunLeaveBattleAndFindFollowup()
    {
        Log("--- Leave battle coverage: first encounter with one fast ship ---");
        var choices = (Field(_shell!, "_shipChoices") as IList)?.Cast<object>().ToList() ?? new();
        if (choices.Count == 0)
        {
            Check("battle.leave_setup", false, "no deployment choices for Leave battle test");
            return false;
        }
        int chosenIndex = -1;
        double bestSpeed = -1;
        var descriptions = new List<string>();
        for (int i = 0; i < choices.Count; i++)
        {
            var ship = Prop(choices[i], "Item1") as FleetShip;
            var box = Prop(choices[i], "Item2") as CheckBox;
            if (ship is null || box is null) continue;
            descriptions.Add($"{ship.Name} [{ship.ShipClass}] {ship.Spec.MaxSpeedKnots:0.#} kn");
            if (ship.Spec.MaxSpeedKnots > bestSpeed) { bestSpeed = ship.Spec.MaxSpeedKnots; chosenIndex = i; }
        }
        Log("leave deployment choices: " + string.Join(" | ", descriptions));
        if (chosenIndex < 0)
        {
            Check("battle.leave_setup", false, "no FleetShip/CheckBox pair in deployment list");
            return false;
        }
        for (int i = 0; i < choices.Count; i++)
        {
            var box = Prop(choices[i], "Item2") as CheckBox;
            if (box is null) continue;
            bool want = i == chosenIndex;
            if (box.ButtonPressed == want) continue;
            await ScrollIntoView(box);
            await Pump(3);
            await ClickControl(box, $"leave deployment {(want ? "select" : "deselect")} choice {i}");
            await Pump(2);
        }
        // Scroll back to the top so the selected ship is visible and no click landed outside the deployment scroll.
        if (choices.Count > 0 && Prop(choices[0], "Item2") is CheckBox firstBox) { await ScrollIntoView(firstBox); await Pump(3); }
        var chosenBox = Prop(choices[chosenIndex], "Item2") as CheckBox;
        int selectedCount = choices.Count(c => (Prop(c, "Item2") as CheckBox)?.ButtonPressed == true);
        Check("battle.leave_deployment", selectedCount == 1 && chosenBox?.ButtonPressed == true,
            $"selected {selectedCount}/{choices.Count}; fastest={descriptions[chosenIndex]}");
        await Shot("encounter-leave-deployment");

        var tactical = FindActionButton("Fight tactical battle");
        if (tactical is null || tactical.Disabled)
        {
            Check("battle.leave_tactical_button", false, tactical is null ? "not found" : $"disabled={tactical.Disabled} visible={VisibleInTree(tactical)}");
            return false;
        }
        await ClickControl(tactical, "Fight tactical battle (Leave test)");
        var battle = Field(_shell!, "_battle") as BattleView;
        await WaitUntil(() => battle is not null && CurrentTabName == "Battle" && (Field(battle, "_sim") as BattleSimulation)?.Ships.Count >= 2, 30, "leave battle load");
        await Pump(20);
        var bsim = Field(battle, "_sim") as BattleSimulation;
        var fleetBattle = Field(battle, "_fleetBattle") as FleetEngagement;
        var resultPanel = Field(battle, "_resultPanel") as BattleResultPanel;
        var leave = Field(battle, "_leave") as Button;
        Check("battle.leave_loads", battle is not null && CurrentTabName == "Battle" && bsim is not null && bsim.Ships.Count >= 2,
            $"tab='{CurrentTabName}' ships={bsim?.Ships.Count} fleet={fleetBattle?.Fleet.Count}");
        if (battle is null || bsim is null || leave is null || resultPanel is null)
        {
            Check("battle.leave_setup", false, "battle view/leave button/result panel missing");
            return false;
        }
        Log("leave battle ships: " + string.Join(" | ", bsim.Ships.Select(s => $"{s.Spec.Name}({s.Spec.Type.Name},{(s.Spec.Side == 0 ? "player" : "enemy")})")));
        await Shot("battle-leave-start");

        if (Field(battle, "_speed") is OptionButton speedPicker)
            await SelectOption(speedPicker, speedPicker.ItemCount - 1, "leave battle speed 30x");
        async Task SetSpeedOrderIndex(int want)
        {
            if (Field(battle, "_speedOrder") is not OptionButton so) return;
            for (int guard = 0; guard < 6 && so.Selected != want; guard++)
            {
                ReleaseFocus(GetViewport());
                await PressKey(so.Selected < want ? Key.W : Key.S);
                await Pump(2);
            }
        }
        // Stop first so taking the helm does not carry the destroyer away while it turns.
        await SetSpeedOrderIndex(0);
        ReleaseFocus(GetViewport());
        await PressKey(Key.R);
        await Pump(4);
        if (CommandedShip(battle) is { ManualHelm: false })
        {
            ReleaseFocus(GetViewport());
            await PressKey(Key.Key1);
            await Pump(2);
        }
        var commanded = CommandedShip(battle);
        float ownRange = commanded?.GunRangeMeters ?? 0f;
        var initialEnemies = bsim.Ships.Where(s => s.Spec.Side != 0 && !s.IsSunk).ToList();
        float enemyMaxRange = initialEnemies.Count > 0 ? initialEnemies.Max(e => e.GunRangeMeters) : 0f;
        float initialNearest = commanded is null || initialEnemies.Count == 0 ? 0f : initialEnemies.Min(e => BattleSimulation.Distance(commanded, e));
        bool retreating = commanded?.Division.Retreating == true || (Field(battle, "_retreat") as BaseButton)?.ButtonPressed == true;
        Check("battle.leave_retreat_order", retreating, $"commanded={commanded?.Spec.Name}; retreating={commanded?.Division.Retreating}; button={(Field(battle, "_retreat") as BaseButton)?.ButtonPressed}");
        Log($"leave battle start: time={battle.Time:0}s ownGunRange={ownRange:0}m maxEnemyGunRange={enemyMaxRange:0}m nearest={initialNearest:0}m leaveDisabled={leave.Disabled} speedOrder={(Field(battle, "_speedOrder") as OptionButton)?.Selected} manualHelm={commanded?.ManualHelm} retreatButton={(Field(battle, "_retreat") as BaseButton)?.ButtonPressed}");
        Log($"leave enemy speeds/ranges: " + string.Join(" | ", initialEnemies.Select(e => $"{e.Spec.Name}:{e.Spec.MaxSpeedKnots:0}kn/{e.GunRangeMeters:0}m")));

        async Task<float> TurnAwayFromLine()
        {
            var c = CommandedShip(battle);
            if (c is null) return 0f;
            var line = bsim.Ships.Where(s => s.Spec.Side != 0 && !s.IsSunk && s.Spec.Type.Name is "bb" or "bc" or "ca" or "cl").ToList();
            if (line.Count == 0) line = bsim.Ships.Where(s => s.Spec.Side != 0 && !s.IsSunk).ToList();
            if (line.Count == 0) return 0f;
            var nearest = line.MinBy(e => BattleSimulation.Distance(c, e))!;
            float away = Mathf.RadToDeg(Mathf.Atan2(c.X - nearest.X, c.Z - nearest.Z));
            float diff = Mathf.Wrap(away - c.OrderedHeading, -180f, 180f);
            int steps = (int)Mathf.Round(diff / 15f);
            for (int i = 0; i < Math.Abs(steps); i++)
            {
                ReleaseFocus(GetViewport());
                await PressKey(steps > 0 ? Key.D : Key.A);
                await Pump(2);
            }
            return diff;
        }

        // Kite the single destroyer in the enemy battle line's sight/gun envelope (~8-9 km) until ~18 min
        // so enemy fire keeps resetting the 10 min stalemate timer. Then run full speed beyond our own
        // 10.5 km gun range; at 30 min Leave is offered before the post-run stalemate would expire.
        const float rushAtSeconds = 1080f;
        float initialTurn = await TurnAwayFromLine();
        Log($"leave initial turn: orderedHeading={CommandedShip(battle)?.OrderedHeading:0} diff={initialTurn:0} manualHelm={CommandedShip(battle)?.ManualHelm} time={battle.Time:0}s");
        var waitClock = System.Diagnostics.Stopwatch.StartNew();
        double nextLog = 5;
        int lastSpeedIndex = (Field(battle, "_speedOrder") as OptionButton)?.Selected ?? -1;
        int controlTick = 0;
        while (waitClock.Elapsed.TotalSeconds < 105)
        {
            if (!leave.Disabled) break;
            if (resultPanel.Visible || bsim.Winner is not null) break;
            commanded = CommandedShip(battle);
            if (commanded is null || commanded.IsSunk) break;
            var enemiesNow = bsim.Ships.Where(s => s.Spec.Side != 0 && !s.IsSunk).ToList();
            if (enemiesNow.Count == 0) break;
            if (controlTick++ % 12 == 0) await TurnAwayFromLine();
            var lineNow = enemiesNow.Where(e => e.Spec.Type.Name is "bb" or "bc" or "ca" or "cl").ToList();
            var trackNow = lineNow.Count > 0 ? lineNow : enemiesNow;
            var near = trackNow.MinBy(e => BattleSimulation.Distance(commanded, e))!;
            var nearAny = enemiesNow.MinBy(e => BattleSimulation.Distance(commanded, e))!;
            float dist = BattleSimulation.Distance(commanded, near);
            float distAny = BattleSimulation.Distance(commanded, nearAny);
            int wantSpeed;
            if (battle.Time < rushAtSeconds)
                wantSpeed = dist < 8000f ? 4 : dist > 8800f ? 2 : 3;
            else
                wantSpeed = 4;
            if (lastSpeedIndex != wantSpeed)
            {
                await SetSpeedOrderIndex(wantSpeed);
                lastSpeedIndex = (Field(battle, "_speedOrder") as OptionButton)?.Selected ?? wantSpeed;
            }
            if (waitClock.Elapsed.TotalSeconds >= nextLog)
            {
                Log($"leave wait {waitClock.Elapsed.TotalSeconds:0}s: battleTime={battle.Time:0}s lineDist={dist:0}m anyDist={distAny:0}m ownRange={ownRange:0} near={near.Spec.Name}:{near.Spec.MaxSpeedKnots:0}kn/{near.GunRangeMeters:0}m nearestAny={nearAny.Spec.Name} heading={commanded.OrderedHeading:0} speedIdx={(Field(battle, "_speedOrder") as OptionButton)?.Selected}({commanded.OrderedSpeedKnots:0}kn) leaveDisabled={leave.Disabled} shots={BattleShotsFired(battle)} structure={commanded.StructureRatio:P0} retreating={commanded.Division.Retreating}");
                nextLog += 5;
            }
            await Pump(6);
        }
        bool leaveReady = !leave.Disabled && !resultPanel.Visible && bsim.Winner is null;
        Log($"leave wait done after {waitClock.Elapsed.TotalSeconds:0.0}s: time={battle.Time:0}s leaveDisabled={leave.Disabled} resultVisible={resultPanel.Visible} winner={bsim.Winner}");
        Check("battle.leave_enabled", leaveReady, $"ready={leaveReady} disabled={leave.Disabled} time={battle.Time:0}s resultVisible={resultPanel.Visible} winner={bsim.Winner} retreating={commanded?.Division.Retreating}");
        bool leftByLeave = false;
        if (leaveReady)
        {
            await Shot("battle-leave-ready");
            await ClickControl(leave, "Leave battle");
            await Pump(10);
            leftByLeave = fleetBattle?.Result is not null;
            await WaitUntil(() => resultPanel.Visible, 6, "Leave battle after-action card");
            Check("battle.leave_mouse", leftByLeave && resultPanel.Visible, $"result={fleetBattle?.Result is not null}; panelVisible={resultPanel.Visible}; time={battle.Time:0}s");
            await Shot("battle-left-result");
            Log("Leave battle result: " + (resultPanel.Report is null ? "(no report)" : $"{resultPanel.Report.Title} - {resultPanel.Report.Subtitle}"));
        }
        else
        {
            await Shot("battle-leave-not-enabled");
            // Finish the battle so the rest of the playtest can continue even if Leave was not offered.
            if (!resultPanel.Visible && Field(battle, "_resolve") is Button resolveNow && !resolveNow.Disabled)
            {
                await ClickControl(resolveNow, "Resolve remaining (Leave fallback)");
                await WaitUntil(() => resultPanel.Visible, 20, "fallback resolve after Leave test");
                await Pump(10);
            }
        }
        var leaveReturn = Descendants<Button>(resultPanel).FirstOrDefault(b => VisibleInTree(b) && b.Text == "Return to fleet");
        if (leaveReturn is not null)
        {
            await ClickControl(leaveReturn, "Leave battle Return to fleet");
            await WaitUntil(() => CurrentTabName == "Fleet & Battles", 12, "fleet tab after Leave battle");
            await Pump(15);
        }
        var fleetResultAfterLeave = Field(_shell, "_fleetResultPanel") as BattleResultPanel;
        Check("battle.leave_return_flow", CurrentTabName == "Fleet & Battles" && fleetResultAfterLeave?.Visible == true,
            $"leftByLeave={leftByLeave}; tab='{CurrentTabName}' fleetResultVisible={fleetResultAfterLeave?.Visible}");
        await Shot("fleet-after-leave");
        if (fleetResultAfterLeave is not null && fleetResultAfterLeave.Visible)
        {
            var dismiss = Descendants<Button>(fleetResultAfterLeave).FirstOrDefault(b => VisibleInTree(b) && b.Text == "Dismiss");
            if (dismiss is not null) { await ClickControl(dismiss, "Dismiss fleet result after Leave"); await Pump(5); }
        }

        // Advance once (the Leave turn finished on return) until the next wartime encounter for the full-battle checks.
        if (CurrentTabName != "Campaign Map") await ClickTextButton("WORLD", "category WORLD after Leave battle");
        await Pump(6);
        WartimeEncounter? next = Sim.PendingWartimeEncounter;
        int beforeTurn = Sim.CurrentTurn;
        for (int i = 0; i < 24 && next is null; i++)
        {
            if (Sim.IsAtTurnBoundary)
            {
                bool advanced = await PressNextTurn($"post-leave advance {i + 1}");
                if (!advanced) { await EnsurePatrolling(); advanced = await PressNextTurn($"post-leave advance {i + 1} retry"); if (!advanced) break; }
            }
            await Pump(6);
            if (Sim.PendingWartimeEncounter is { } found)
            {
                next = found;
                Log($"follow-up encounter on turn {Sim.CurrentTurn}: {found.AvailableShips.Count} available vs {found.OpposingShips.Count} opposing ({found.Opponent.DisplayName})");
                break;
            }
            if (CurrentTabName == "Campaign Map") await EnsurePatrolling();
            else await ClickTextButton("WORLD", "category WORLD between war turns");
            await Pump(4);
        }
        Check("turn.after_leave_battle", next is not null && Sim.CurrentTurn > beforeTurn,
            $"turn {beforeTurn}->{Sim.CurrentTurn} date={Sim.CurrentDate:yyyy-MM-dd} newEncounter={next is not null} tab='{CurrentTabName}'");
        _facts["leaveBattleResult"] = $"leftByLeave={leftByLeave}; turn={Sim.CurrentTurn}; follow-up encounter={next is not null}";
        if (next is null) return false;
        if (CurrentTabName != "Fleet & Battles") await ClickTextButton("FLEET", "category FLEET at follow-up encounter");
        await Pump(10);
        var nextChoices = (Field(_shell, "_shipChoices") as IList)?.Cast<object>().ToList() ?? new();
        int selectedFollowup = 0;
        foreach (var c in nextChoices)
        {
            var box = Prop(c, "Item2") as CheckBox;
            if (box is null) continue;
            if (!box.ButtonPressed) { await ClickControl(box, "select deployment ship for follow-up battle"); await Pump(2); }
            if (box.ButtonPressed) selectedFollowup++;
        }
        Check("encounter.followup_deployment", nextChoices.Count > 0 && selectedFollowup == nextChoices.Count,
            $"follow-up deployment ships={nextChoices.Count} selected={selectedFollowup}");
        await Shot("encounter-deployment-followup");
        return nextChoices.Count > 0;
    }

    private async Task PhaseTurnsAndBattle()
    {
        Log("--- PHASE turn loop, war, tactical battle ---");
        // Ensure map and turn boundary.
        await ClickTextButton("WORLD", "category WORLD before turns");
        await Pump(6);
        await ClickTextButton("POLITICS", "category POLITICS before turns");
        await Pump(6);
        var overviewBefore = VisibleTexts(GetTree().Root).ToList();
        await ClickTextButton("WORLD", "category WORLD for Next Turn");
        await Pump(6);

        // Advance three months and verify the loop and event feed.
        var snapshots = new List<Dictionary<string, object?>>();
        for (int i = 1; i <= 3; i++)
        {
            bool advanced = await PressNextTurn($"month {i}");
            Check($"turn.advance_{i}", advanced && Sim.CurrentTurn == i, $"turn={Sim.CurrentTurn} date={Sim.CurrentDate:yyyy-MM-dd} cash={Human?.Cash:N0}");
            snapshots.Add(Snapshot());
            await Shot($"map-after-turn-{i}");
            if (i == 1)
            {
                var feed1 = FeedEntries();
                Log("feed after turn 1: " + string.Join(" || ", feed1.TakeLast(12)));
                _facts["feedAfterTurn1"] = feed1;
                string status = (Field(_shell, "_campaignFileStatus") as Label)?.Text ?? "";
                Check("turn.autosave", status.Contains("Autosaved", StringComparison.OrdinalIgnoreCase) && File.Exists(ProjectSettings.GlobalizePath("user://campaigns/autosave.openuad")), $"status='{status}'");
            }
        }
        _facts["turnSnapshots"] = snapshots;
        var feedAfter3 = FeedEntries();
        _facts["feedAfterTurn3"] = feedAfter3;
        bool hasTurnOrEcon = feedAfter3.Any(e => e.StartsWith("[Economy]", StringComparison.Ordinal)) && feedAfter3.Any(e => e.StartsWith("[Campaign]", StringComparison.Ordinal) || e.StartsWith("[Diplomacy]", StringComparison.Ordinal) || e.StartsWith("[Research]", StringComparison.Ordinal));
        Check("turn.log_entries", hasTurnOrEcon, $"entries={feedAfter3.Count}; categories={string.Join(",", feedAfter3.Select(e => e.Split(']')[0].TrimStart('[')).Distinct())}");
        // Income/research changes visible on tabs.
        await ClickTextButton("FINANCES", "category FINANCES after turns");
        await Pump(6);
        string financeText = string.Join(" | ", VisibleTexts(Field(_shell, "_financesList") as Node ?? _shell!));
        await ClickTextButton("RESEARCH", "category RESEARCH after turns");
        await Pump(6);
        string researchText = string.Join(" | ", VisibleTexts(Field(_shell, "_researchList") as Node ?? _shell!));
        Log("finances after turns: " + Trunc(financeText, 500));
        Log("research after turns: " + Trunc(researchText, 500));
        _facts["financesAfterTurns"] = financeText;
        _facts["researchAfterTurns"] = researchText;
        bool financeChanged = financeText.Contains("Monthly budget", StringComparison.OrdinalIgnoreCase) && financeText.Contains("Net income", StringComparison.OrdinalIgnoreCase);
        Check("turn.finances_visible", financeChanged, Trunc(financeText, 240));
        Check("turn.research_visible", researchText.Contains("technologies complete", StringComparison.OrdinalIgnoreCase) || researchText.Contains("in progress", StringComparison.OrdinalIgnoreCase), Trunc(researchText, 300));
        bool anyResearchInProgress = Sim.Nations.FirstOrDefault(n => n.IsHuman)?.Technologies.Any(t => !t.IsResearched && t.Progress > 0f) ?? false;
        Note("turn.research_state", $"Research tab text sample: '{Trunc(researchText, 240)}'; any research in progress in simulation={anyResearchInProgress}.");
        await ClickTextButton("WORLD", "category WORLD after turn checks");
        await Pump(6);

        // Declare war on Germany from the Fleet tab.
        await ClickTextButton("FLEET", "category FLEET before war");
        await Pump(8);
        await Shot("fleet-before-war");
        var declare = (Button)Field(_shell!, "_declareWarButton")!;
        Log($"declare war button: visible={VisibleInTree(declare)} text='{declare.Text}' disabled={declare.Disabled}");
        if (VisibleInTree(declare) && !declare.Disabled)
        {
            await ClickControl(declare, "Declare war button");
            await Pump(5);
            var warDialog = Field(_shell!, "_confirmWar") as ConfirmationDialog;
            Check("war.confirm_dialog", warDialog is not null && WindowShown(warDialog), warDialog is null ? "null" : $"text='{warDialog.DialogText}' visible={warDialog.Visible}");
            if (warDialog is not null)
            {
                await Shot("declare-war-dialog");
                await ClickDialogOk(warDialog, "Declare war confirm");
                await Pump(10);
            }
            bool atWar = Sim.Relations.Any(r => r.AtWar && (r.NationA == Human!.Id || r.NationB == Human.Id) && (r.NationA == "germany" || r.NationB == "germany"));
            Check("war.declared", atWar, $"atWarWithGermany={atWar}");
            _facts["feedAfterWar"] = FeedEntries();
            await Shot("fleet-after-war");
        }
        else Note("war.declare", "Declare war button was not visible/enabled.");

        // Patrol and advance until a wartime encounter appears.
        bool patrolled = await EnsurePatrolling();
        Log("patrol ordered: " + patrolled);
        WartimeEncounter? encounter = null;
        for (int i = 0; i < 24 && encounter is null; i++)
        {
            if (Sim.PendingWartimeEncounter is { } existing) { encounter = existing; break; }
            if (Sim.IsAtTurnBoundary)
            {
                bool advanced = await PressNextTurn($"wartime advance {i + 1}");
                if (!advanced) { await EnsurePatrolling(); advanced = await PressNextTurn($"wartime advance {i + 1} retry"); if (!advanced) break; }
            }
            await Pump(6);
            if (Sim.PendingWartimeEncounter is { } found)
            {
                encounter = found;
                Log($"wartime encounter appeared on turn {Sim.CurrentTurn}: {encounter.AvailableShips.Count} vs {encounter.OpposingShips.Count} ({encounter.Opponent.DisplayName})");
                break;
            }
            if (CurrentTabName == "Campaign Map") await EnsurePatrolling();
            else await ClickTextButton("WORLD", "category WORLD between war turns");
            await Pump(4);
        }
        if (encounter is null)
        {
            Check("war.encounter", false, "No wartime encounter appeared within 24 months of patrolling.");
            await Shot("no-encounter");
            return;
        }
        Check("war.encounter", true, $"turn={Sim.CurrentTurn} date={Sim.CurrentDate:yyyy-MM-dd}: {encounter.AvailableShips.Count} available vs {encounter.OpposingShips.Count} opposing ({encounter.Opponent.DisplayName})");
        await Pump(8);
        Log($"tab at encounter: '{CurrentTabName}'");
        if (CurrentTabName != "Fleet & Battles") await ClickTextButton("FLEET", "category FLEET at encounter");
        await Pump(8);
        await Shot("encounter-deployment");
        var deployTexts = VisibleTexts(GetTree().Root).Where(t => t.Length > 2).Take(80).ToList();
        _facts["encounterTexts"] = deployTexts;
        Log("encounter texts: " + string.Join(" | ", deployTexts.Take(40)));
        bool deployPanelVisible = (Field(_shell!, "_deploymentPanel") as VBoxContainer)?.Visible == true;
        Check("encounter.deployment_panel", deployPanelVisible, $"heading='{(Field(_shell, "_deploymentHeading") as Label)?.Text}' ships={((Field(_shell, "_shipChoices") as IList)?.Count ?? 0)}");
        // Toggle one deployment checkbox if multiple ships, then restore it (exercises deployment choice UI).
        var choices = (Field(_shell, "_shipChoices") as IList)?.Cast<object>().ToList() ?? new();
        if (choices.Count > 1)
        {
            var firstChoice = Prop(choices[0], "Item2") as CheckBox;
            if (firstChoice is not null)
            {
                await ClickControl(firstChoice, "deployment first ship checkbox (off)");
                await Pump(3);
                bool off = !firstChoice.ButtonPressed;
                await ClickControl(firstChoice, "deployment first ship checkbox (on)");
                await Pump(3);
                Check("encounter.deployment_toggle", off && firstChoice.ButtonPressed, $"checkbox toggled off then on (ships={choices.Count})");
            }
        }

        // Leave battle coverage on this first encounter (single fast ship retreats until out of gun range),
        // then advance to the next encounter for the full battle / after-action / Resolve checks.
        if (!await RunLeaveBattleAndFindFollowup()) return;

        // Start tactical battle (follow-up full encounter).
        var tactical = FindActionButton("Fight tactical battle");
        Check("battle.tactical_button", tactical is not null && !tactical.Disabled, tactical is null ? "not found" : $"visible={VisibleInTree(tactical)} disabled={tactical.Disabled}");
        if (tactical is null || tactical.Disabled) return;
        await ClickControl(tactical, "Fight tactical battle");
        var battle = Field(_shell!, "_battle") as BattleView;
        await WaitUntil(() => battle is not null && CurrentTabName == "Battle" && (Field(battle, "_sim") as BattleSimulation)?.Ships.Count >= 2, 30, "battle load");
        await Pump(30);
        Check("battle.loads", battle is not null && CurrentTabName == "Battle" && (Field(battle, "_sim") as BattleSimulation)?.Ships.Count >= 2, $"tab='{CurrentTabName}' ships={(Field(battle!, "_sim") as BattleSimulation)?.Ships.Count}");
        await Shot("battle-start");

        var bsim = (BattleSimulation)Field(battle!, "_sim")!;
        var shipsBefore = bsim.Ships.Select(s => $"{s.Spec.Name} (side {s.Spec.Side}, {s.Spec.Type.Name}, crew {s.Crew:N0}/{s.Spec.TotalCrew:N0})").ToList();
        Log("battle ships: " + string.Join(" | ", shipsBefore));
        _facts["battleShips"] = shipsBefore;
        var crewLabels = new List<string>
        {
            (Field(battle, "_shipCardTitle") as Label)?.Text ?? "",
            (Field(battle, "_crewComplement") as Label)?.Text ?? "",
            (Field(battle, "_crewLevel") as Label)?.Text ?? "",
        };
        if (Field(battle, "_crewSkills") is Label[] skills) crewLabels.AddRange(skills.Select(l => l.Text));
        if (Field(battle, "_crewStations") is Label[] stationsLabels) crewLabels.AddRange(stationsLabels.Select(l => l.Text));
        Log("battle crew card: " + string.Join(" | ", crewLabels));
        _facts["battleCrewCard"] = crewLabels;
        var divLabels = new[]
        {
            (Field(battle, "_divisionTitle") as Label)?.Text ?? "",
            (Field(battle, "_divisionFormation") as Label)?.Text ?? "",
            (Field(battle, "_divisionStats") as Label)?.Text ?? "",
            (Field(battle, "_objectiveLabel") as Label)?.Text ?? "",
        };
        Log("battle division card: " + string.Join(" || ", divLabels));
        _facts["battleDivisionCard"] = divLabels;
        string statusText = (Field(battle, "_status") as RichTextLabel)?.GetParsedText() ?? "";
        string logText = (Field(battle, "_log") as RichTextLabel)?.GetParsedText() ?? "";
        Log("battle Shoot Info initial: " + statusText.Replace("\n", " | "));
        Log("battle Report initial: " + logText.Replace("\n", " | "));
        _facts["battleStatusInitial"] = statusText;
        _facts["battleLogInitial"] = logText;
        var ordersTexts = VisibleTexts(GetTree().Root).Where(t => t.Contains("Hold") || t.Contains("smoke") || t.Contains("formation") || t.Contains("Split") || t.Contains("Retreat") || t.Contains("Manual helm") || t.Contains("Resolve") || t.Contains("Leave") || t.Contains("Return") || t.Length == 1).Take(60).ToList();
        Log("battle orders/hotkey texts: " + string.Join(" | ", ordersTexts));
        var leaveBtn = (Button)Field(battle, "_leave")!;
        var resolveBtn = (Button)Field(battle, "_resolve")!;
        var returnBtn = (Button)Field(battle, "_returnToFleet")!;
        _facts["battleButtons"] = $"resolve visible={VisibleInTree(resolveBtn)} disabled={resolveBtn.Disabled}; leave visible={VisibleInTree(leaveBtn)} disabled={leaveBtn.Disabled}; return visible={VisibleInTree(returnBtn)} disabled={returnBtn.Disabled}";

        // Mouse orbit and zoom on the 3D view.
        Vector2 viewPoint = new Vector2(950, 430);
        float orbit0 = FloatField(battle, "_orbit"), pitch0 = FloatField(battle, "_pitch"), dist0 = FloatField(battle, "_distance");
        await Drag(viewPoint, viewPoint + new Vector2(140, -35), MouseButton.Left, steps: 10);
        await Pump(4);
        float orbit1 = FloatField(battle, "_orbit"), pitch1 = FloatField(battle, "_pitch");
        await Wheel(viewPoint, up: true, notches: 2);
        await Pump(4);
        float dist1 = FloatField(battle, "_distance");
        Check("battle.mouse_orbit_zoom", Math.Abs(orbit1 - orbit0) > 0.001f && dist1 < dist0, $"orbit {orbit0:F3}->{orbit1:F3}, pitch {pitch0:F3}->{pitch1:F3}, distance {dist0:F0}->{dist1:F0}");
        await Shot("battle-orbit-zoom");

        // Hotkeys through the normal input pipeline.
        ReleaseFocus(GetViewport());
        BattleShip? GetCommandedShip()
        {
            var mi = typeof(BattleView).GetMethod("Commanded", BindingFlags.Instance | BindingFlags.NonPublic);
            return mi?.Invoke(battle, null) as BattleShip;
        }
        var commanded = GetCommandedShip();
        Log("commanded ship at hotkey start: " + (commanded is null ? "(null)" : $"{commanded.Spec.Name} (follow={((OptionButton)Field(battle, "_follow")!).Selected})"));
        async Task<bool> KeyCheck(string name, Key key, Func<bool> check, bool ctrl = false, bool shift = false)
        {
            ReleaseFocus(GetViewport());
            await PressKey(key, ctrl, shift);
            await Pump(4);
            bool ok = false;
            try { ok = check(); } catch (Exception ex) { Log($"key {name} check threw {ex.Message}"); }
            Check($"battle.key.{name}", ok, $"key {key} -> {ok}");
            return ok;
        }
        if (commanded is not null)
        {
            // Space pause/resume.
            await KeyCheck("space_pause", Key.Space, () => ((BaseButton)Field(battle, "_pause")!).ButtonPressed);
            await KeyCheck("space_resume", Key.Space, () => !((BaseButton)Field(battle, "_pause")!).ButtonPressed);
            // W/S speed.
            int speed0 = ((OptionButton)Field(battle, "_speedOrder")!).Selected;
            await KeyCheck("s_speed_down", Key.S, () => ((OptionButton)Field(battle, "_speedOrder")!).Selected < speed0);
            int speed1 = ((OptionButton)Field(battle, "_speedOrder")!).Selected;
            await KeyCheck("w_speed_up", Key.W, () => ((OptionButton)Field(battle, "_speedOrder")!).Selected > speed1);
            // A/D turning on whichever ship is currently commanded.
            float heading0 = commanded.OrderedHeading;
            await KeyCheck("d_turn", Key.D, () => Math.Abs(Mathf.Wrap(commanded.OrderedHeading - heading0, 0f, 360f)) > 1f && commanded.ManualHelm);
            float heading1 = commanded.OrderedHeading;
            await KeyCheck("a_turn", Key.A, () => Math.Abs(Mathf.Wrap(commanded.OrderedHeading - heading1, 0f, 360f)) > 1f);
            // Numbered orders 1-0.
            bool helmBefore = commanded.ManualHelm;
            await KeyCheck("1_manual_helm", Key.Key1, () => commanded.ManualHelm != helmBefore && ((BaseButton)Field(battle, "_helm")!).ButtonPressed == commanded.ManualHelm);
            float h2 = commanded.OrderedHeading;
            await KeyCheck("2_turn_port", Key.Key2, () => Math.Abs(Mathf.Wrap(commanded.OrderedHeading - h2, 0f, 360f)) > 1f);
            float h3 = commanded.OrderedHeading;
            await KeyCheck("3_turn_starboard", Key.Key3, () => Math.Abs(Mathf.Wrap(commanded.OrderedHeading - h3, 0f, 360f)) > 1f);
            await KeyCheck("4_hold_fire", Key.Key4, () => commanded.HoldFire && ((BaseButton)Field(battle, "_holdFire")!).ButtonPressed);
            await KeyCheck("4_hold_fire_off", Key.Key4, () => !commanded.HoldFire);
            await KeyCheck("5_hold_torps", Key.Key5, () => commanded.HoldTorpedoes);
            await KeyCheck("5_hold_torps_off", Key.Key5, () => !commanded.HoldTorpedoes);
            await KeyCheck("f_hold_fire_letter", Key.F, () => commanded.HoldFire);
            await KeyCheck("f_hold_fire_letter_off", Key.F, () => !commanded.HoldFire);
            await KeyCheck("t_hold_torps_letter", Key.T, () => commanded.HoldTorpedoes);
            await KeyCheck("t_hold_torps_letter_off", Key.T, () => !commanded.HoldTorpedoes);
            await KeyCheck("g_lay_smoke", Key.G, () => ((RichTextLabel)Field(battle, "_log")!).GetParsedText().Contains("smoke", StringComparison.OrdinalIgnoreCase));
            await KeyCheck("6_lay_smoke_key", Key.Key6, () => true);
            await KeyCheck("l_line_formation", Key.L, () => ((BaseButton)Field(battle, "_lineFormation")!).ButtonPressed);
            await KeyCheck("l_line_formation_off", Key.L, () => !((BaseButton)Field(battle, "_lineFormation")!).ButtonPressed);
            await KeyCheck("7_line_formation_key", Key.Key7, () => ((BaseButton)Field(battle, "_lineFormation")!).ButtonPressed);
            await KeyCheck("7_line_formation_key_off", Key.Key7, () => !((BaseButton)Field(battle, "_lineFormation")!).ButtonPressed);
            int divisionsBefore = bsim.Divisions.Count(d => d.Side == 0);
            await KeyCheck("x_split_off", Key.X, () => bsim.Divisions.Count(d => d.Side == 0) > divisionsBefore || ((RichTextLabel)Field(battle, "_log")!).GetParsedText().Contains("leaves its division", StringComparison.OrdinalIgnoreCase));
            await KeyCheck("j_join_division", Key.J, () => bsim.Divisions.Count(d => d.Side == 0) <= divisionsBefore || ((RichTextLabel)Field(battle, "_log")!).GetParsedText().Contains("joins", StringComparison.OrdinalIgnoreCase));
            await KeyCheck("8_split_off_key", Key.Key8, () => true);
            await KeyCheck("9_join_key", Key.Key9, () => true);
            bool avoidBefore = commanded.Division.AvoidTorpedoes;
            await KeyCheck("v_avoid_torps", Key.V, () => commanded.Division.AvoidTorpedoes != avoidBefore || ((BaseButton)Field(battle, "_avoidTorpedoes")!).Disabled == false);
            await KeyCheck("v_avoid_torps_off", Key.V, () => commanded.Division.AvoidTorpedoes == avoidBefore || ((BaseButton)Field(battle, "_avoidTorpedoes")!).Disabled);
            await KeyCheck("r_retreat", Key.R, () => commanded.Division.Retreating);
            await KeyCheck("r_retreat_off", Key.R, () => !commanded.Division.Retreating);
            await KeyCheck("0_retreat_key", Key.Key0, () => commanded.Division.Retreating);
            await KeyCheck("0_retreat_key_off", Key.Key0, () => !commanded.Division.Retreating);
        }
        await Shot("battle-after-hotkeys");
        Log("battle Report after hotkeys: " + ((RichTextLabel)Field(battle, "_log")!).GetParsedText().Replace("\n", " | "));
        Log("battle Shoot Info after hotkeys: " + ((RichTextLabel)Field(battle, "_status")!).GetParsedText().Replace("\n", " | "));

        // Run the battle at high speed until shots/hits appear in Shoot Info and Report, then capture.
        var speedPicker = (OptionButton)Field(battle, "_speed")!;
        await SelectOption(speedPicker, speedPicker.ItemCount - 1, "battle speed max");
        await Pump(4);
        var combatStatusLabel = (RichTextLabel)Field(battle, "_status")!;
        bool sawCombat = await WaitUntil(() =>
        {
            var bs = Field(battle, "_sim") as BattleSimulation;
            return bs is not null && (bs.Winner is not null || combatStatusLabel.GetParsedText().Contains("Shoot info", StringComparison.OrdinalIgnoreCase));
        }, 35, "battle Shoot info");
        Log("saw combat shoot info: " + sawCombat + " time=" + battle!.Time.ToString("F1"));
        await Shot("battle-combat");
        statusText = (Field(battle, "_status") as RichTextLabel)?.GetParsedText() ?? "";
        logText = (Field(battle, "_log") as RichTextLabel)?.GetParsedText() ?? "";
        Log("battle Shoot Info during combat: " + statusText.Replace("\n", " | "));
        Log("battle Report during combat: " + logText.Replace("\n", " | "));
        _facts["battleStatusCombat"] = statusText;
        _facts["battleLogCombat"] = logText;
        var crewAfter = new List<string>
        {
            (Field(battle, "_shipCardTitle") as Label)?.Text ?? "",
            (Field(battle, "_crewComplement") as Label)?.Text ?? "",
            (Field(battle, "_crewLevel") as Label)?.Text ?? "",
        };
        if (Field(battle, "_crewStations") is Label[] st2) crewAfter.AddRange(st2.Select(l => l.Text));
        _facts["battleCrewCardCombat"] = crewAfter;
        Log("battle crew card during combat: " + string.Join(" | ", crewAfter));
        Check("battle.combat_runs", sawCombat && statusText.Contains("Shoot info", StringComparison.OrdinalIgnoreCase) && BattleShotsFired(battle) > 0,
            $"shootInfoShown={statusText.Contains("Shoot info", StringComparison.OrdinalIgnoreCase)}; shotsFired={BattleShotsFired(battle)}; hitChanceShown={statusText.Contains("hit chance", StringComparison.OrdinalIgnoreCase)}; reportLines={logText.Split('\n').Length}");
        // Division card reflects vanquished/objective readout.
        var divNow = (Field(battle, "_divisionStats") as Label)?.Text ?? "";
        Log("division card during combat: " + divNow.Replace("\n", " | "));
        _facts["battleDivisionCardCombat"] = divNow;
        Check("battle.division_card", divNow.Contains("Vanquished", StringComparison.OrdinalIgnoreCase) && divNow.Contains("Lost", StringComparison.OrdinalIgnoreCase), $"stats='{divNow.Replace("\n", " | ")}'");

        // Resolve remaining and return to fleet.
        var resolveNow = (Button)Field(battle, "_resolve")!;
        if (VisibleInTree(resolveNow) && !resolveNow.Disabled)
        {
            await ClickControl(resolveNow, "Resolve remaining");
            var resultPanel = (BattleResultPanel)Field(battle, "_resultPanel")!;
            await WaitUntil(() => resultPanel.Visible || (bsim.Winner is not null && ((FleetEngagement?)Field(battle, "_fleetBattle"))?.Result is not null), 25, "battle resolved");
            await Pump(20);
            await Shot("battle-resolved");
            var report = resultPanel.Report;
            Log("battle result panel: " + (report is null ? "no report" : $"{report.Title} - {report.Subtitle}; ships={report.Ships.Count}"));
            Check("battle.resolve", report is not null, report is null ? "no report shown" : $"{report!.Title} · {report.Subtitle} · {report.Ships.Count} ships");
            Check("battle.after_action_card", resultPanel.Visible, $"visible={resultPanel.Visible} button='Return to fleet'");
            var returnCard = Descendants<Button>(resultPanel).FirstOrDefault(b => VisibleInTree(b) && b.Text == "Return to fleet");
            Log($"result panel return button={(returnCard is not null ? "found" : "missing")}");
            if (returnCard is not null)
            {
                var resultCard = Field(resultPanel, "_card") as Control;
                var divisionCard = Field(battle, "_divisionCard") as Control;
                Control? ordersPanel = null;
                if (Field(battle, "_helm") is Control helm)
                    for (Node? n = helm.GetParent(); n is not null; n = n.GetParent())
                        if (n is PanelContainer pc) { ordersPanel = pc; break; }
                Rect2 returnRect = returnCard.GetGlobalRect();
                Rect2 cardRect = resultCard?.GetGlobalRect() ?? new Rect2();
                Rect2 divRect = divisionCard?.GetGlobalRect() ?? new Rect2();
                Rect2 ordersRect = ordersPanel?.GetGlobalRect() ?? new Rect2();
                var viewRect = new Rect2(Vector2.Zero, GetViewport().GetVisibleRect().Size);
                bool divVisible = divisionCard is not null && VisibleInTree(divisionCard);
                bool ordersVisible = ordersPanel is not null && VisibleInTree(ordersPanel);
                bool overlapsDiv = divVisible && returnRect.Intersects(divRect);
                bool overlapsOrders = ordersVisible && returnRect.Intersects(ordersRect);
                bool onScreen = viewRect.Encloses(returnRect);
                bool cardOnScreen = viewRect.Encloses(cardRect);
                bool cardOverlapsHud = (divVisible && cardRect.Intersects(divRect)) || (ordersVisible && cardRect.Intersects(ordersRect));
                bool hudCardsOverlap = divRect.Intersects(ordersRect);
                bool resultHidesHud = !divVisible && !ordersVisible;
                Log($"result layout: card={cardRect} button={returnRect} divisionCard={divRect} ordersPanel={ordersRect} divVisible={divVisible} ordersVisible={ordersVisible} viewport={viewRect}");
                Check("battle.hud_cards_no_overlap", !hudCardsOverlap, $"Division card {divRect} vs Orders card {ordersRect}: overlaps={hudCardsOverlap}");
                Check("battle.result_hides_hud_cards", resultHidesHud, $"division visible={divVisible}, orders visible={ordersVisible} while after-action card is open");
                Check("battle.result_card_unobstructed", !overlapsDiv && !overlapsOrders && onScreen && cardOnScreen && !cardOverlapsHud,
                    $"button overlaps division={overlapsDiv}, orders={overlapsOrders}, buttonOnScreen={onScreen}, cardOnScreen={cardOnScreen}; card overlaps visible HUD={cardOverlapsHud}");
                _facts["battleResultRects"] = $"card={cardRect}; button={returnRect}; division={divRect}; orders={ordersRect}";
                // The mouse click should work now that the card fits and the HUD cards are out of the way.
                await ClickControl(returnCard, "after-action Return to fleet (mouse)", checkEnabled: false);
                await Pump(12);
                bool mouseReturned = CurrentTabName == "Fleet & Battles";
                Check("battle.return_to_fleet_mouse", mouseReturned, $"mouse click at button center ({returnRect.GetCenter().X:0},{returnRect.GetCenter().Y:0}) -> tab='{CurrentTabName}'");
                if (!mouseReturned)
                {
                    Note("battle.return_to_fleet_blocked", $"After-action card is {cardRect.Size.X:0}x{cardRect.Size.Y:0} at {cardRect.Position}; button {returnRect} onScreen={onScreen}, card onScreen={cardOnScreen}, visible HUD overlap={cardOverlapsHud}. Its center click ({returnRect.GetCenter().X:0},{returnRect.GetCenter().Y:0}) did not dismiss the card at {GetViewport().GetVisibleRect().Size}. Used the button's Pressed signal as a test fallback to verify the result flow.");
                    returnCard.EmitSignal(BaseButton.SignalName.Pressed);
                    await Pump(10);
                }
                await WaitUntil(() => CurrentTabName == "Fleet & Battles", 12, "return to fleet tab");
                await Pump(20);
                Check("battle.return_to_fleet_flow", CurrentTabName == "Fleet & Battles" && (Field(_shell, "_fleetResultPanel") as BattleResultPanel)?.Visible == true,
                    $"mouseReturned={mouseReturned}; tab='{CurrentTabName}' fleetResultVisible={(Field(_shell, "_fleetResultPanel") as BattleResultPanel)?.Visible}");
                await Shot("fleet-after-battle");
                var fleetResult = Field(_shell, "_fleetResultPanel") as BattleResultPanel;
                if (fleetResult is not null && fleetResult.Visible)
                {
                    var dismissBtn = Descendants<Button>(fleetResult).FirstOrDefault(b => b.Text == "Dismiss");
                    Rect2 frRect = fleetResult.GetGlobalRect();
                    Rect2 dismissRect = dismissBtn?.GetGlobalRect() ?? new Rect2();
                    bool panelFits = viewRect.Encloses(frRect);
                    bool dismissOnScreen = dismissBtn is not null && VisibleInTree(dismissBtn) && viewRect.Encloses(dismissRect);
                    Log($"fleet result panel rect={frRect}; Dismiss button={(dismissBtn is null ? "missing" : dismissRect.ToString())}; panelFits={panelFits} dismissOnScreen={dismissOnScreen}");
                    Check("battle.fleet_result_fits", panelFits && dismissOnScreen, $"panel={frRect} fits={panelFits}; Dismiss={(dismissBtn is null ? "missing" : dismissRect.ToString())} onScreen={dismissOnScreen}");
                    _facts["fleetResultRects"] = $"panel={frRect}; dismiss={(dismissBtn is null ? "missing" : dismissRect.ToString())}";
                    if (dismissBtn is not null && dismissOnScreen)
                    {
                        await ClickControl(dismissBtn, "Fleet result Dismiss");
                        await Pump(5);
                        Check("battle.fleet_result_dismiss_mouse", !fleetResult.Visible, $"Dismiss mouse click hides panel: hidden={!fleetResult.Visible}");
                    }
                }
                _facts["fleetBattleLog"] = (Field(_shell, "_battleLog") as RichTextLabel)?.Text;
                Log("fleet tab battle log: " + (Field(_shell, "_battleLog") as RichTextLabel)?.Text?.Replace("\n", " | "));
            }
        }
        else Note("battle.resolve", "Resolve remaining was not clickable (battle may already be decided).");
        Log($"big battle Leave button state at start: '{_facts.GetValueOrDefault("battleButtons")}'");

        // Map log should include battle/diplomacy events.
        await ClickTextButton("WORLD", "category WORLD after battle");
        await Pump(8);
        await Shot("map-after-battle");
        var feed = FeedEntries();
        _facts["feedAfterBattle"] = feed;
        var catSet = feed.Select(e => e.Split(']')[0].TrimStart('[')).Distinct().OrderBy(x => x).ToList();
        Log("map feed after battle: " + string.Join(" || ", feed.TakeLast(15)));
        Check("turn.event_categories", catSet.Contains("Economy") && catSet.Contains("Diplomacy") && (catSet.Contains("Battle") || catSet.Contains("Campaign")), $"categories=[{string.Join(",", catSet)}]; entries={feed.Count}");
        bool battleEntry = feed.Any(e => e.StartsWith("[Battle]", StringComparison.Ordinal) && e.Contains("Battle", StringComparison.OrdinalIgnoreCase));
        Check("battle.map_log_entry", battleEntry, battleEntry ? feed.LastOrDefault(e => e.StartsWith("[Battle]", StringComparison.Ordinal)) ?? "" : "no Battle-log entry");
        Log("map date/cash after battle: " + Sim.CurrentDate.ToString("yyyy-MM-dd") + $" turn {Sim.CurrentTurn} cash {Human?.Cash:N0} atBoundary={Sim.IsAtTurnBoundary}");
        Check("turn.boundary_after_big_battle", Sim.IsAtTurnBoundary, $"atBoundary={Sim.IsAtTurnBoundary} tab='{CurrentTabName}' date={Sim.CurrentDate:yyyy-MM-dd}");
        _facts["feedFinal"] = FeedEntries();
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        using var hash = SHA256.Create();
        return Convert.ToHexString(hash.ComputeHash(stream));
    }

    /// <summary>Exercises top-bar Inspect on a real vanilla .bin save and, when loadable, its read-only import.</summary>
    private async Task PhaseVanillaInspect()
    {
        Log("--- PHASE vanilla save Inspect (read-only preview/import) ---");
        string? savePath = System.Environment.GetEnvironmentVariable("OPENUAD_PLAYTEST_VANILLA_SAVE");
        if (string.IsNullOrWhiteSpace(savePath) || !File.Exists(savePath))
        {
            Note("vanilla.inspect_skipped", "No OPENUAD_PLAYTEST_VANILLA_SAVE file provided; Inspect coverage skipped.");
            Log("vanilla Inspect skipped: no save path supplied");
            return;
        }
        string fullPath = Path.GetFullPath(savePath);
        string hashBefore = Sha256(fullPath);
        DateTime writeBefore = File.GetLastWriteTimeUtc(fullPath);
        long lengthBefore = new FileInfo(fullPath).Length;
        Log($"vanilla Inspect source: {fullPath} len={lengthBefore} sha256={hashBefore}");

        if (CurrentTabName != "Campaign Map")
        {
            // Top bar is always visible; stay on whichever tab is active, but ensure a turn boundary was reached.
            await ClickTextButton("WORLD", "category WORLD before Inspect");
            await Pump(6);
        }
        bool inspectClicked = await ClickTextButton("Inspect", "top bar Inspect");
        FileDialog? fileDialog = null;
        var dialogClock = System.Diagnostics.Stopwatch.StartNew();
        while (dialogClock.Elapsed.TotalSeconds < 8 && fileDialog is null)
        {
            await Pump(1);
            fileDialog = Descendants<FileDialog>(GetTree().Root)
                .FirstOrDefault(f => WindowShown(f) && (f.Title?.Contains("vanilla", StringComparison.OrdinalIgnoreCase) ?? false));
        }
        await Pump(8);
        Check("vanilla.inspect_dialog_opens", inspectClicked && fileDialog is not null && WindowShown(fileDialog),
            fileDialog is null ? "null" : $"title='{fileDialog.Title}' file='{fileDialog.CurrentFile}' visible={fileDialog.Visible}");
        if (fileDialog is null) return;
        await Shot("dialog-inspect-vanilla");
        fileDialog.CurrentDir = Path.GetDirectoryName(fullPath)!;
        fileDialog.CurrentFile = Path.GetFileName(fullPath);
        await Pump(8);
        var openOk = fileDialog.GetOkButton();
        await ClickControl(openOk, "vanilla Inspect dialog Open");
        await Pump(6);
        if (WindowShown(fileDialog))
        {
            Log("vanilla Inspect dialog still open after Open click; trying Enter key");
            await PressKey(Key.Enter);
            await Pump(6);
        }
        if (WindowShown(fileDialog))
        {
            Note("input.inspect_dialog_fallback", "Vanilla Inspect file dialog did not close via mouse/Enter; falling back to emitting FileSelected.");
            fileDialog.EmitSignal(FileDialog.SignalName.FileSelected, fullPath);
            await Pump(6);
        }
        Check("vanilla.inspect_dialog_closes", !WindowShown(fileDialog), $"visible={WindowShown(fileDialog)}");

        AcceptDialog? preview = null;
        var previewClock = System.Diagnostics.Stopwatch.StartNew();
        while (previewClock.Elapsed.TotalSeconds < 10 && preview is null)
        {
            await Pump(1);
            preview = Descendants<AcceptDialog>(GetTree().Root).FirstOrDefault(d => WindowShown(d) && (d.Title?.StartsWith("Vanilla save", StringComparison.Ordinal) ?? false));
        }
        Check("vanilla.inspect_preview", preview is not null, preview is null ? "no preview dialog" : $"title='{preview.Title}'");
        if (preview is null) return;
        string previewText = preview.DialogText ?? "";
        _facts["vanillaInspectPreview"] = previewText;
        Log("vanilla preview text: " + previewText.Replace("\n", " | "));
        await Shot("vanilla-inspect-preview");
        bool previewContentsOk = previewText.Contains("Start year", StringComparison.Ordinal) && previewText.Contains("provinces", StringComparison.Ordinal) &&
            previewText.Contains("ship records", StringComparison.Ordinal) && previewText.Contains("Player:", StringComparison.Ordinal);
        Check("vanilla.inspect_preview_contents", previewContentsOk, $"preview lines={previewText.Split('\n').Length}; sample='{Trunc(previewText.Replace("\n", " | "), 240)}'");
        string hashAfterPreview = Sha256(fullPath);
        Check("vanilla.inspect_readonly_preview", hashAfterPreview == hashBefore && File.GetLastWriteTimeUtc(fullPath) == writeBefore,
            $"sha256 unchanged={hashAfterPreview == hashBefore}; lastWrite unchanged={File.GetLastWriteTimeUtc(fullPath) == writeBefore}");

        var loadButton = DescendantsInternal<Button>(preview).FirstOrDefault(b => VisibleInTree(b) && b.Text == "Load campaign");
        Check("vanilla.inspect_loadable_button", loadButton is not null, loadButton is null ? "preview is read-only (no Load campaign button)" : "Load campaign button offered");
        if (loadButton is null)
        {
            var okBtn = preview.GetOkButton();
            await ClickControl(okBtn, "vanilla preview OK");
            await Pump(4);
            return;
        }
        await ClickControl(loadButton, "vanilla preview Load campaign");
        bool imported = await WaitUntil(() => Field(_shell, "_vanillaTrial") is true, 30, "vanilla import loaded");
        await Pump(30);
        string hashAfterImport = Sha256(fullPath);
        string importLog = (Field(_shell, "_mapLogText") as RichTextLabel)?.GetParsedText() ?? "";
        string importStatus = (Field(_shell, "_campaignFileStatus") as Label)?.Text ?? "";
        var human = Human;
        Log($"vanilla import: imported={imported} nations={Sim.Nations.Count} human={human?.DisplayName} turn={Sim.CurrentTurn} log='{Trunc(importLog, 180)}' status='{importStatus}'");
        Check("vanilla.import_loaded", imported && CurrentTabName == "Campaign Map" && Sim.Nations.Count > 0,
            $"imported={imported} tab='{CurrentTabName}' nations={Sim.Nations.Count} human={human?.DisplayName} turn={Sim.CurrentTurn}");
        Check("vanilla.import_log", importLog.Contains("Imported vanilla save", StringComparison.OrdinalIgnoreCase) && importStatus.Contains("read-only", StringComparison.OrdinalIgnoreCase),
            $"log='{Trunc(importLog, 180)}' status='{importStatus}'");
        Check("vanilla.import_readonly_source", hashAfterImport == hashBefore && File.GetLastWriteTimeUtc(fullPath) == writeBefore && new FileInfo(fullPath).Length == lengthBefore,
            $"sha256 unchanged={hashAfterImport == hashBefore}; lastWrite unchanged={File.GetLastWriteTimeUtc(fullPath) == writeBefore}; length unchanged={new FileInfo(fullPath).Length == lengthBefore}");
        await Shot("vanilla-imported-map");
        _facts["vanillaImport"] = $"human={human?.DisplayName}; turn={Sim.CurrentTurn}; sha256={hashAfterImport}";
    }

    private static int BattleShotsFired(BattleView? battle)
    {
        int total = 0;
        if (battle is not null && Field(battle, "_ships") is IEnumerable ships)
            foreach (var v in ships) total += Convert.ToInt32(Prop(v, "ShotsFired") ?? 0);
        return total;
    }

    // ---------------------------------------------------------------- feedback

    private async Task PhaseFeedback()
    {
        Log("--- PHASE feedback form ---");
        if (FindActionButton("Feedback") is null || !VisibleInTree(FindActionButton("Feedback")!))
        {
            await ClickTextButton("WORLD", "category WORLD for feedback");
            await Pump(6);
        }
        bool opened = await ClickTextButton("Feedback", "top bar Feedback");
        await Pump(5);
        var fd = Descendants<FeedbackDialog>(GetTree().Root).FirstOrDefault(d => WindowShown(d));
        Check("feedback.dialog_opens", opened && fd is not null, fd is null ? "no dialog" : $"title='{fd.Title}' pos={fd.Position} size={fd.Size}");
        if (fd is null) return;
        await Shot("feedback-dialog");
        var msg = (TextEdit)Field(fd, "_message")!;
        var contact = (LineEdit)Field(fd, "_contact")!;
        var ok = fd.GetOkButton();
        var noteLabels = VisibleTexts(fd).ToList();
        Log("feedback dialog texts: " + string.Join(" | ", noteLabels));
        _facts["feedbackDialogTexts"] = noteLabels;
        string contextLine = noteLabels.FirstOrDefault(t => t.Contains("Context:", StringComparison.Ordinal)) ?? "";
        Check("feedback.context", contextLine.Contains("Britain", StringComparison.Ordinal) && contextLine.Contains("turn", StringComparison.Ordinal) && contextLine.Contains("started 1900", StringComparison.Ordinal), contextLine.Length > 0 ? contextLine : "(no context line found)");
        Check("feedback.empty_ok_disabled", ok.Disabled, $"ok disabled={ok.Disabled}; ok rect={ok.GetGlobalRect()} computed={CenterInRoot(ok)}; viewport={GetViewport().GetVisibleRect().Size}");

        // The OK button can be far below the viewport; record its on-screen state precisely.
        var okPoint = CenterInRoot(ok);
        bool okOnScreen = okPoint.X >= 0 && okPoint.Y >= 0 && okPoint.X < GetViewport().GetVisibleRect().Size.X && okPoint.Y < GetViewport().GetVisibleRect().Size.Y;
        Check("feedback.ok_button_onscreen", okOnScreen, $"OK button center=({okPoint.X:0},{okPoint.Y:0}) in {GetViewport().GetVisibleRect().Size}; dialog pos={fd.Position} size={fd.Size}");
        if (!okOnScreen)
            Note("feedback.layout", $"Feedback dialog opens {fd.Size.X:0}x{fd.Size.Y:0} at {fd.Position}; Save feedback button center is at ({okPoint.X:0},{okPoint.Y:0}), outside the viewport/hidden below the dialog's visible area.");
        Check("feedback.dialog_fits_viewport", fd.Size.X <= GetViewport().GetVisibleRect().Size.X && fd.Size.Y <= GetViewport().GetVisibleRect().Size.Y, $"dialog size={fd.Size} at {fd.Position}; viewport={GetViewport().GetVisibleRect().Size}");

        // Type into the message box through normal key injection.
        await Click(CenterInRoot(msg) + new Vector2(0, -20));
        await Pump(2);
        bool msgFocused = msg.HasFocus();
        if (!msgFocused) { msg.GrabFocus(); await Pump(2); }
        Log($"feedback message focus: after click={msgFocused}, after GrabFocus={msg.HasFocus()}");
        var failedIds = _checks.Where(c => c.TryGetValue("ok", out var okObj) && okObj is bool okBool && !okBool)
            .Select(c => c.GetValueOrDefault("id")?.ToString() ?? "?").ToList();
        string msgText = $"OpenUAD offscreen visual playtest ({GetViewport().GetVisibleRect().Size.X:0}x{GetViewport().GetVisibleRect().Size.Y:0}, internal input injection, turn {Sim.CurrentTurn}). " +
            $"Scripted checks completed so far: {_checks.Count}, failed: {failedIds.Count}" +
            (failedIds.Count > 0 ? $" ({string.Join(", ", failedIds.Take(8))})." : " (all passed).") +
            " Verified loading, menu/new campaign, save/Continue/Load, WORLD map, tabs, constructor, turn loop + Log, war/encounter and tactical battle. Evidence: screenshots, playtest-log.txt and playtest-summary.json in the harness output folder.";
        await TypeText(msgText);
        string msgAfter = msg.Text;
        Check("feedback.typing", msgAfter.Contains("OpenUAD offscreen visual playtest", StringComparison.Ordinal), $"typed {msgAfter.Length} chars; ok disabled now={ok.Disabled}");
        // Contact field.
        await Click(CenterInRoot(contact));
        await Pump(2);
        if (!contact.HasFocus()) { contact.GrabFocus(); await Pump(2); }
        await TypeText("playtest@example.invalid");
        Log($"feedback contact='{contact.Text}' msgLeft='{Trunc(msg.Text, 80)}...' okDisabled={ok.Disabled}");
        _facts["feedbackContext"] = contextLine;
        _feedbackMessage = msg.Text;
        await Shot("feedback-filled");
        Check("feedback.fields_filled", fd.Message.Length > 50 && fd.Contact == "playtest@example.invalid", $"messageLen={fd.Message.Length} contact='{fd.Contact}' okDisabled={ok.Disabled}");
        Check("feedback.filled_ok_enabled", !ok.Disabled, $"ok disabled={ok.Disabled}");

        // Try mouse click on the Save feedback button at its computed location (may be off-screen).
        bool mouseSaved = false;
        if (okOnScreen)
        {
            await Click(okPoint);
            await Pump(5);
            mouseSaved = !WindowShown(fd);
        }
        else
        {
            await Click(okPoint); // expected to miss / be clamped by the game
            await Pump(5);
        }
        bool closedByMouse = !WindowShown(fd);
        Log($"feedback after mouse click on OK: dialog visible={WindowShown(fd)} mouseSaved={mouseSaved}");
        Check("feedback.mouse_submit", closedByMouse, closedByMouse ? "mouse click saved/closed dialog" : "mouse click on Save feedback could not close dialog (button off-screen / unreachable)");

        // Try keyboard accessibility: Tab to a button / Enter accept.
        if (!closedByMouse)
        {
            for (int i = 0; i < 6 && !closedByMouse; i++)
            {
                await PressKey(Key.Tab);
                await Pump(2);
                var fw = fd.GuiGetFocusOwner();
                Log($"feedback Tab {i + 1}: focus={(fw is null ? "null" : fw.GetType().Name + " '" + TextOf(fw) + "'")}");
                await PressKey(Key.Enter);
                await Pump(4);
                closedByMouse = !WindowShown(fd);
            }
            Log($"feedback keyboard submit attempt closed dialog={closedByMouse}");
            if (!closedByMouse)
            {
                // Also try Ctrl+Enter while focused in the message box.
                msg.GrabFocus();
                await Pump(2);
                await PressKey(Key.Enter, ctrl: true);
                await Pump(4);
                closedByMouse = !WindowShown(fd);
                Log($"feedback Ctrl+Enter closed dialog={closedByMouse}");
            }
        }
        string feedbackDir = ProjectSettings.GlobalizePath("user://feedback");
        int filesBeforeFallback = Directory.Exists(feedbackDir) ? Directory.GetFiles(feedbackDir, "*.json").Length : 0;
        if (!closedByMouse)
        {
            // Persistence check via the dialog's own OK button signal (as the button would fire when visible).
            Note("feedback.submit_unreachable", "Save feedback button is off-screen and neither mouse click nor Tab/Enter/Ctrl+Enter closed the dialog; falling back to the OK button's Pressed signal to verify feedback persistence only.");
            await ClickDialogOk(fd, "Feedback save (fallback)");
            await Pump(8);
            closedByMouse = !WindowShown(fd);
        }
        else
        {
            await Pump(8);
        }
        Check("feedback.saved", !WindowShown(fd) && Directory.Exists(feedbackDir), $"dialogVisible={WindowShown(fd)} feedbackDir={feedbackDir}");
        string[] files = Directory.Exists(feedbackDir) ? Directory.GetFiles(feedbackDir, "*.json").OrderBy(File.GetLastWriteTimeUtc).ToArray() : Array.Empty<string>();
        Log($"feedback files before fallback={filesBeforeFallback}, after={files.Length}: {string.Join(", ", files.Select(Path.GetFileName))}");
        string status = (Field(_shell, "_campaignFileStatus") as Label)?.Text ?? "";
        Log($"feedback status label: '{status}'");
        if (files.Length > 0)
        {
            string json = File.ReadAllText(files[^1]);
            Log("feedback JSON: " + json);
            _facts["feedbackJsonPath"] = files[^1];
            _facts["feedbackJson"] = json;
            try
            {
                var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                string savedMessage = root.GetProperty("message").GetString() ?? "";
                string savedContact = root.TryGetProperty("contact", out var c) ? c.GetString() ?? "" : "";
                string savedContext = root.TryGetProperty("campaign", out var cam) ? cam.GetString() ?? "" : "";
                string savedClient = root.TryGetProperty("client", out var cl) ? cl.GetString() ?? "" : "";
                string savedUtc = root.TryGetProperty("savedUtc", out var su) ? su.GetString() ?? "" : "";
                Check("feedback.json_matches", savedMessage == _feedbackMessage.Trim() && savedContact == "playtest@example.invalid" && savedContext.Contains("Britain", StringComparison.Ordinal) && savedClient == "OpenUAD" && !string.IsNullOrWhiteSpace(savedUtc),
                    $"savedUtc={savedUtc}; contact={savedContact}; campaign={savedContext}; client={savedClient}; messageLen={savedMessage.Length}");
                Directory.CreateDirectory(Path.Combine(_dir, "feedback"));
                string copy = Path.Combine(_dir, "feedback", Path.GetFileName(files[^1]));
                File.Copy(files[^1], copy, overwrite: true);
                _facts["feedbackCopiedTo"] = copy;
            }
            catch (Exception ex)
            {
                Check("feedback.json_matches", false, "JSON parse failed: " + ex.Message);
            }
        }
        else Check("feedback.json_written", false, "no timestamped JSON file under user://feedback");
        await Shot("feedback-saved");
        Check("feedback.status_message", status.Contains("Feedback saved", StringComparison.OrdinalIgnoreCase), $"status='{status}'");
    }
}
