using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

/// <summary>
/// A full-screen "Load Game" panel that lists the player's saved campaigns (nation, year, turn,
/// last played) as buttons, with a browse fallback for vanilla saves or saves kept elsewhere.
/// </summary>
public partial class LoadGameScreen : Control
{
    public event Action<string>? SaveSelected;
    public event Action? BrowsePressed;
    public event Action? BackPressed;

    private readonly VBoxContainer _list;

    public LoadGameScreen(string campaignsDir)
    {
        Name = "LoadGameScreen";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;

        var backdrop = new ColorRect { Color = UiTheme.Background, MouseFilter = MouseFilterEnum.Ignore };
        backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(backdrop);

        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Stop };
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(center);

        var column = new VBoxContainer { CustomMinimumSize = new Vector2(600, 0) };
        column.AddThemeConstantOverride("separation", UiTheme.SpacingLarge);
        center.AddChild(column);

        var title = Ui.Label(Loc.T("menu.load", "Load Game"), UiTheme.FontSizeTitle);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        column.AddChild(title);

        var panel = new PanelContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 340) };
        scroll.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        panel.AddChild(scroll);
        var margin = new MarginContainer();
        foreach (string edge in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride($"margin_{edge}", UiTheme.Spacing);
        scroll.AddChild(margin);
        _list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _list.AddThemeConstantOverride("separation", UiTheme.Spacing);
        margin.AddChild(_list);
        column.AddChild(panel);

        Populate(campaignsDir);

        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", UiTheme.SpacingLarge);
        var browse = Ui.SecondaryButton("Browse for a save…");
        browse.TooltipText = Loc.T("load.browseTip", "Open a .openuad save or a vanilla .bin save kept elsewhere.");
        browse.Pressed += () => { UiSfx.Click(this); BrowsePressed?.Invoke(); };
        row.AddChild(browse);
        var back = Ui.SecondaryButton(Loc.T("options.back", "Back"));
        back.Pressed += () => { UiSfx.Click(this); BackPressed?.Invoke(); };
        row.AddChild(back);
        column.AddChild(row);
    }

    private void Populate(string campaignsDir)
    {
        string dir;
        try { dir = ProjectSettings.GlobalizePath(campaignsDir); }
        catch { dir = campaignsDir; }

        var infos = new List<OpenUadSaveInfo>();
        if (Directory.Exists(dir))
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*" + OpenUadCampaignSave.Extension)
                .OrderByDescending(File.GetLastWriteTimeUtc))
            {
                try { infos.Add(OpenUadCampaignSave.ReadSummary(file)); }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidDataException)
                {
                    // A corrupt or foreign file is skipped rather than failing the whole list.
                }
            }
        }

        if (infos.Count == 0)
        {
            var empty = Ui.Label(Loc.T("shell.noSaved", "No saved campaigns yet. Start a new campaign and save it."), 0, UiTheme.TextSecondary);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _list.AddChild(empty);
            return;
        }

        foreach (var info in infos)
        {
            var button = new Button
            {
                Text = SaveLabel(info),
                CustomMinimumSize = new Vector2(0, 44),
                Alignment = HorizontalAlignment.Left,
            };
            button.TooltipText = info.Path;
            button.Pressed += () => { UiSfx.Click(this); SaveSelected?.Invoke(info.Path); };
            _list.AddChild(button);
        }
    }

    private static string SaveLabel(OpenUadSaveInfo info)
    {
        string when = info.LastWrittenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        string nation = string.IsNullOrEmpty(info.Nation) ? "?" : info.Nation;
        string tag = (info.IsImportedVanilla ? " · vanilla" : "") +
            (info.FileName.StartsWith("autosave", StringComparison.OrdinalIgnoreCase) ? " · autosave" : "");
        return $"{nation} · {info.StartYear} · {CampaignDate(info.StartYear, info.Turn)} · Turn {info.Turn} · {when}{tag}";
    }

    private static string CampaignDate(int startYear, int turn)
    {
        string[] months = { "January", "February", "March", "April", "May", "June", "July", "August",
            "September", "October", "November", "December" };
        return $"{months[turn % 12]} {startYear + turn / 12}";
    }
}
