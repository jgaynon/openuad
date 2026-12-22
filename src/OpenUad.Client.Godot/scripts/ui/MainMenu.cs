using System;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>
/// Full-screen main menu shown on an interactive launch: title, data source, and the
/// New / Load / Quit entry points. It sits on top of the already-bootstrapped shell, so
/// starting or loading a campaign hides it and reveals the game beneath.
/// </summary>
public partial class MainMenu : Control
{
    public event Action? NewCampaignPressed;
    public event Action? ContinuePressed;
    public event Action? LoadGamePressed;
    public event Action? FeedbackPressed;
    public event Action? MissionsPressed;
    public event Action? OptionsPressed;
    public event Action? QuitPressed;

    public MainMenu(string dataSource)
    {
        Name = "MainMenu";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;

        var backdrop = new ColorRect { Color = UiTheme.Background, MouseFilter = MouseFilterEnum.Ignore };
        backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(backdrop);

        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Stop };
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(center);

        var column = new VBoxContainer
        {
            CustomMinimumSize = new Vector2(360, 0),
            Alignment = BoxContainer.AlignmentMode.Center,
        };
        column.AddThemeConstantOverride("separation", UiTheme.SpacingLarge);
        center.AddChild(column);

        var title = Ui.Label("OpenUAD", UiTheme.FontSizeTitle);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        column.AddChild(title);

        var tagline = Ui.Label("An open-source reimplementation of Ultimate Admiral: Dreadnoughts", 0, UiTheme.TextSecondary);
        tagline.HorizontalAlignment = HorizontalAlignment.Center;
        tagline.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(tagline);

        var source = Ui.Label(dataSource, 0, UiTheme.TextSecondary);
        source.HorizontalAlignment = HorizontalAlignment.Center;
        source.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(source);

        column.AddChild(new Control { CustomMinimumSize = new Vector2(0, 12) });

        var newButton = Ui.PrimaryButton(Loc.T("menu.new", "New Campaign"));
        newButton.TooltipText = "Choose a start year, nation, difficulty and AI, then begin a fresh campaign.";
        newButton.Pressed += () => { UiSfx.Click(this); NewCampaignPressed?.Invoke(); };
        column.AddChild(newButton);

        var continueButton = Ui.PrimaryButton(Loc.T("menu.continue", "Continue"));
        continueButton.TooltipText = "Load your most recently saved campaign.";
        continueButton.Pressed += () => { UiSfx.Click(this); ContinuePressed?.Invoke(); };
        column.AddChild(continueButton);

        var missionsButton = Ui.PrimaryButton(Loc.T("menu.missions", "Missions & Battles"));
        missionsButton.TooltipText = "Play scripted missions from missions.csv or resume a saved mid-battle fight.";
        missionsButton.Pressed += () => { UiSfx.Click(this); MissionsPressed?.Invoke(); };
        column.AddChild(missionsButton);

        var optionsButton = Ui.PrimaryButton(Loc.T("menu.options", "Options"));
        optionsButton.TooltipText = "Audio, display and battle key bindings.";
        optionsButton.Pressed += () => { UiSfx.Click(this); OptionsPressed?.Invoke(); };
        column.AddChild(optionsButton);

        var loadButton = Ui.PrimaryButton(Loc.T("menu.load", "Load Game"));
        loadButton.TooltipText = "Pick a saved campaign, or browse for a vanilla save.";
        loadButton.Pressed += () => { UiSfx.Click(this); LoadGamePressed?.Invoke(); };
        column.AddChild(loadButton);

        var feedbackButton = Ui.PrimaryButton(Loc.T("menu.feedback", "Send Feedback"));
        feedbackButton.TooltipText = "Report a problem or idea. Saved locally under user://feedback/.";
        feedbackButton.Pressed += () => { UiSfx.Click(this); FeedbackPressed?.Invoke(); };
        column.AddChild(feedbackButton);

        var quitButton = Ui.PrimaryButton(Loc.T("menu.quit", "Quit"));
        quitButton.Pressed += () => { UiSfx.Click(this); QuitPressed?.Invoke(); };
        column.AddChild(quitButton);

        var footer = Ui.Label("Early access — not affiliated with the original game", UiTheme.FontSizeSmall, UiTheme.TextSecondary);
        footer.HorizontalAlignment = HorizontalAlignment.Center;
        column.AddChild(footer);
    }
}
