using System;

namespace OpenUad.Core.Battle;

/// <summary>Percentage changes to gunnery accuracy. Each input is an independent factor, with zero neutral.</summary>
public sealed record BattleConditions(float DaylightPercent = 0f, float WeatherPercent = 0f,
    float WindPercent = 0f, float SeaStatePercent = 0f, float GlarePercent = 0f)
{
    /// <summary>The summed percentage change to every ship's detection range (time of day, weather, waves, wind).</summary>
    public float DetectionPercent { get; init; }

    /// <summary>The sea's wave class, 0 (calm) to 5 (very rough), as the accuracy table's waves rows run.</summary>
    public int WaveClass { get; init; }

    /// <summary>
    /// The wave power, 0 to 12, that sets how fast ships' acceleration swings: the lower edge of the wave class's band
    /// (class c covers 2c + 2 to 2c + 4), and 0 for a calm sea.
    /// </summary>
    internal float WavePower => Math.Clamp(WaveClass, 0, 5) is var c and > 0 ? 2f * c + 2f : 0f;

    /// <summary>Multiplies detection ranges; never negative.</summary>
    internal float Detection => float.IsFinite(DetectionPercent) ? MathF.Max(0f, 1f + DetectionPercent / 100f) : 1f;

    internal float Accuracy => Factor(DaylightPercent) * Factor(WeatherPercent) * Factor(WindPercent) *
        Factor(SeaStatePercent) * Factor(GlarePercent);

    private static float Factor(float percent) =>
        float.IsFinite(percent) ? 1f + Math.Clamp(percent, -100f, 100f) / 100f : 1f;
}
