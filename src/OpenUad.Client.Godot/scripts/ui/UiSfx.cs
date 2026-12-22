using System;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>
/// Tiny procedurally synthesized UI sound cues (clicks and battle-result chimes) built from
/// sine samples at runtime — no audio assets are committed. Silent when the caller is not in
/// the scene tree (unit tests, headless) or when <see cref="Enabled"/> is off.
/// </summary>
public static class UiSfx
{
    public static bool Enabled { get; set; } = true;
    /// <summary>Linear effects volume from options, 0 to 1.</summary>
    public static float VolumeScale { get; set; } = 1f;

    private const int MixRate = 22050;
    private static AudioStreamWav? _click, _victory, _defeat;

    public static void Click(Node context) =>
        Play(context, _click ??= Synth(0.28f, (1320f, 0f, 0.045f)));

    public static void Result(Node context, bool victory) => Play(context, victory
        ? _victory ??= Synth(0.32f, (523.25f, 0f, 0.16f), (659.25f, 0.09f, 0.16f), (783.99f, 0.18f, 0.30f))
        : _defeat ??= Synth(0.30f, (392f, 0f, 0.18f), (329.63f, 0.12f, 0.20f), (261.63f, 0.24f, 0.34f)));

    private static void Play(Node context, AudioStreamWav stream)
    {
        if (!Enabled || context is null || !context.IsInsideTree()) return;
        try
        {
            float scale = Math.Clamp(VolumeScale, 0f, 1f);
            if (scale <= 0f) return;
            string bus = AudioServer.GetBusIndex("SFX") >= 0 ? "SFX" : "Master";
            var player = new AudioStreamPlayer { Stream = stream, Bus = bus, VolumeDb = -12f + Mathf.LinearToDb(scale) };
            player.Finished += player.QueueFree;
            context.AddChild(player);
            player.Play();
        }
        catch (Exception)
        {
            // Audio is decoration; a missing audio device or a torn-down node never breaks play.
        }
    }

    private static AudioStreamWav Synth(float volume, params (float Frequency, float Start, float Length)[] notes)
    {
        float total = 0f;
        foreach (var note in notes) total = MathF.Max(total, note.Start + note.Length);
        int frames = Math.Max(1, (int)(total * MixRate));
        var data = new byte[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            float t = i / (float)MixRate;
            float sample = 0f;
            foreach (var (frequency, start, length) in notes)
            {
                if (t < start || t >= start + length) continue;
                float local = t - start;
                float attack = MathF.Min(1f, local / 0.01f);
                float release = MathF.Min(1f, (length - local) / 0.05f);
                sample += MathF.Sin(MathF.Tau * frequency * local) * attack * release;
            }
            short pcm = (short)(Math.Clamp(sample, -1f, 1f) * volume * short.MaxValue);
            data[i * 2] = (byte)(pcm & 0xFF);
            data[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
        }
        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = MixRate,
            Stereo = false,
            Data = data,
        };
    }
}
