using System;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>In-game feedback form: a message box, optional contact and a note that feedback is saved locally.</summary>
public partial class FeedbackDialog : ConfirmationDialog
{
    private readonly TextEdit _message;
    private readonly LineEdit _contact;

    /// <summary>Raised with the trimmed message and optional contact when the player confirms a non-empty note.</summary>
    public event Action<string, string?>? Submitted;

    public FeedbackDialog(string? campaign = null)
    {
        Title = Loc.T("feedback.title", "Send feedback");
        OkButtonText = Loc.T("feedback.save", "Save feedback");
        var body = new VBoxContainer { CustomMinimumSize = new Vector2(520, 0) };
        body.AddThemeConstantOverride("separation", UiTheme.Spacing);
        var intro = Ui.Label(Loc.T("feedback.intro", "Describe what happened, what you expected\nand how to reproduce it."), 0, UiTheme.TextSecondary);
        body.AddChild(intro);
        _message = new TextEdit
        {
            PlaceholderText = "Your feedback…",
            CustomMinimumSize = new Vector2(460, 160),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
        };
        body.AddChild(_message);
        body.AddChild(Ui.Label(Loc.T("feedback.contact", "Contact (optional)"), 0, UiTheme.TextSecondary));
        _contact = new LineEdit { PlaceholderText = Loc.T("feedback.contactPlaceholder", "Email, forum or Discord name") };
        body.AddChild(_contact);
        var note = Ui.Label(
            (campaign is null ? "" : $"Context: {campaign}\n") +
            "Feedback is saved locally under user://feedback/ —\nnothing is sent automatically.",
            UiTheme.FontSizeSmall, UiTheme.TextSecondary);
        body.AddChild(note);
        AddChild(body);
        Confirmed += () =>
        {
            if (string.IsNullOrWhiteSpace(_message.Text)) return;
            Submitted?.Invoke(_message.Text.Trim(), string.IsNullOrWhiteSpace(_contact.Text) ? null : _contact.Text.Trim());
        };
    }

    public string Message => _message.Text;
    public string Contact => _contact.Text;

    public override void _Ready()
    {
        GetOkButton().Disabled = string.IsNullOrWhiteSpace(_message.Text);
        _message.TextChanged += () => GetOkButton().Disabled = string.IsNullOrWhiteSpace(_message.Text);
    }
}
