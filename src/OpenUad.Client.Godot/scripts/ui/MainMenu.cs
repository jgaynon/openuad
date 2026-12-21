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

        var newButton = Ui.PrimaryButton("New Campaign");
        newButton.Pressed += () => NewCampaignPressed?.Invoke();
        column.AddChild(newButton);

        var continueButton = Ui.PrimaryButton("Continue");
        continueButton.Pressed += () => ContinuePressed?.Invoke();
        column.AddChild(continueButton);

        var loadButton = Ui.PrimaryButton("Load Game");
        loadButton.Pressed += () => LoadGamePressed?.Invoke();
        column.AddChild(loadButton);

        var quitButton = Ui.PrimaryButton("Quit");
        quitButton.Pressed += () => QuitPressed?.Invoke();
        column.AddChild(quitButton);

        var footer = Ui.Label("Early access — not affiliated with the original game", UiTheme.FontSizeSmall, UiTheme.TextSecondary);
        footer.HorizontalAlignment = HorizontalAlignment.Center;
        column.AddChild(footer);
    }
}
