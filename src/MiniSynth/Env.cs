namespace MiniSynth;

/// <summary>Envelopes and sweeps as plain functions of time in seconds.</summary>
public static class Env
{
    /// <summary>Linear rise from 0 to 1 over <paramref name="seconds"/>.</summary>
    public static float Attack(float t, float seconds) => seconds <= 0f ? 1f : Math.Clamp(t / seconds, 0f, 1f);

    /// <summary>Exponential decay with time constant <paramref name="tau"/>: 1 at t = 0, about 0.37 at t = tau.</summary>
    public static float Decay(float t, float tau) => MathF.Exp(-t / tau);

    /// <summary>A plucked shape: linear attack, then exponential decay from the peak.</summary>
    public static float Pluck(float t, float attack, float tau) => t < attack ? Attack(t, attack) : Decay(t - attack, tau);

    /// <summary>Linear value sweep across <paramref name="seconds"/>, held at <paramref name="to"/> after.</summary>
    public static float Sweep(float t, float seconds, float from, float to) => from + (to - from) * Math.Clamp(t / seconds, 0f, 1f);

    /// <summary>Exponential approach: starts at <paramref name="from"/> and settles toward <paramref name="to"/>
    /// with time constant <paramref name="tau"/>. The classic laser and kick pitch drop.</summary>
    public static float Drop(float t, float from, float to, float tau) => to + (from - to) * MathF.Exp(-t / tau);

    /// <summary>Attack, decay, sustain, release. <paramref name="length"/> is when the release starts.</summary>
    public static float Adsr(float t, float attack, float decay, float sustain, float release, float length)
    {
        if (t < 0f)
        {
            return 0f;
        }

        float held = t < attack ? Attack(t, attack)
            : t < attack + decay ? 1f - (1f - sustain) * ((t - attack) / decay)
            : sustain;
        if (t <= length)
        {
            return held;
        }

        float level = Adsr(length, attack, decay, sustain, release, length);
        return release <= 0f ? 0f : level * MathF.Max(0f, 1f - (t - length) / release);
    }
}
