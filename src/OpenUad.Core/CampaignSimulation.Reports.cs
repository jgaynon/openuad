using System;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    /// <summary>Adds a human-readable line to the month's report (shown in the event feed).</summary>
    internal void Report(string category, string message)
    {
        _reports?.Add(string.IsNullOrEmpty(category) ? message : $"{category}: {message}");
    }
}
