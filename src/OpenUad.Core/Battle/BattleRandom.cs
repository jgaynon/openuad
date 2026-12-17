using System;

namespace OpenUad.Core.Battle;

/// <summary>A small seeded generator (SplitMix64), so a battle replays identically on every platform.</summary>
public sealed class BattleRandom
{
    private ulong _state;

    public BattleRandom(ulong seed) => _state = seed;

    internal ulong State => _state;

    /// <summary>At least 0 and below 1.</summary>
    public float NextFloat()
    {
        ulong z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (z >> 40) * (1f / (1 << 24));
    }

    public float Range(float a, float b) => a + (b - a) * NextFloat();

    public int Index(int count) => Math.Min(count - 1, (int)(NextFloat() * count));

    /// <summary>The game's <c>Util.Chance</c>.</summary>
    public bool Chance(float percent) => NextFloat() * 99.999f < percent;

    /// <summary>
    /// The game's <c>Util.DistribNormSkewed</c>. Skewing above 0 stretches the upside, so the mean is above the centre.
    /// </summary>
    public float Skewed(float center, float randomness, float skewing)
    {
        float sum = 0f;
        for (int i = 0; i < 3; i++)
        {
            // The game draws the downside first.
            float down = 0.2f * Range(-1f, 0f) * Range(1f, 1f + skewing);
            sum += down + NextFloat() * Range(1f, 1f + skewing);
        }
        return center * (1f + randomness * sum / 3f);
    }
}
