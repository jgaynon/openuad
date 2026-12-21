using System;
using System.Linq;
using Godot;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    /// <summary>
    /// Opens the in-game feedback form. A submitted note is written to <c>user://feedback/</c> with campaign context
    /// (nation, turn, save provenance); nothing leaves the machine automatically.
    /// </summary>
    private void OpenFeedbackDialog()
    {
        string? context = null;
        if (_sim is not null)
        {
            var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
            context = $"{human?.DisplayName ?? "No player"} · turn {_sim.CurrentTurn} · started {_sim.StartYear}" +
                (_vanillaTrial ? " · imported vanilla save" : "");
        }
        var dialog = new FeedbackDialog(context);
        AddChild(dialog);
        dialog.Submitted += (message, contact) =>
        {
            try
            {
                string path = FeedbackStore.Save(message, contact, context);
                SetCampaignFileStatus($"Feedback saved to {path}");
                GD.Print($"[OpenUAD] Saved feedback to {path}");
            }
            catch (Exception ex) when (IsCampaignFileError(ex))
            {
                SetCampaignFileStatus($"Feedback could not be saved: {ex.Message}");
            }
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(560, 420));
    }
}
