using System;

namespace OpenUad.Core.Battle;

/// <summary>Percentage changes to gunnery accuracy. Each input is an independent factor, with zero neutral.</summary>
public sealed record BattleConditions(float DaylightPercent = 0f, float WeatherPercent = 0f,
    float WindPercent = 0f, float SeaStatePercent = 0f, float GlarePercent = 0f)
{
    internal float Accuracy => Factor(DaylightPercent) * Factor(WeatherPercent) * Factor(WindPercent) *
        Factor(SeaStatePercent) * Factor(GlarePercent);

    private static float Factor(float percent) =>
        float.IsFinite(percent) ? 1f + Math.Clamp(percent, -100f, 100f) / 100f : 1f;
}
