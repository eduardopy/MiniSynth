namespace LanternFlight.MonoGame.Core;

/// <summary>Deterministic mono sample recipes and their DSP helpers.
/// Returns fresh float buffers; owns no device, playback, files, or live simulation state.
/// Partials group sound families; SoundDirector decides when and how loudly to play them.</summary>
internal static partial class SoundSynthesis
{
    internal const int SampleRate = 44100;   // CD-rate: preserve the existing sample grid and timbre.

    /// <summary>Render an amplitude-over-time wave to a float buffer.</summary>
    private static float[] Render(float seconds, Func<float, float> wave)
    {
        int samples = (int)(SampleRate * seconds);
        var buf = new float[samples];
        for (int i = 0; i < samples; i++)
        {
            buf[i] = wave(i / (float)SampleRate);
        }

        return buf;
    }

    /// <summary>A phase-accumulating tone: integrates the instantaneous frequency so a fast pitch sweep glides
    /// cleanly instead of the chirpy artifacts of the old f(t)*t shortcut. <paramref name="osc"/> takes the
    /// running phase (radians) + time; <paramref name="amp"/> shapes the envelope. This is what gives the blaster
    /// its smooth metallic plunge.</summary>
    private static float[] RenderTone(float seconds, Func<float, float> freq, Func<float, float> amp, Func<float, float, float> osc)
    {
        int samples = (int)(SampleRate * seconds);
        var buf = new float[samples];
        float phase = 0f;
        for (int i = 0; i < samples; i++)
        {
            float t = i / (float)SampleRate;
            phase += MathF.Tau * MathF.Max(0f, freq(t)) / SampleRate;
            buf[i] = osc(phase, t) * amp(t);
        }

        return buf;
    }

    /// <summary>Soft (tanh) saturation: rounds peaks into a fatter, punchier body instead of harsh digital
    /// clipping. Drive &gt; 1 pushes harder. This is most of what makes a slug or a boom land.</summary>
    private static void SoftClip(float[] buf, float drive)
    {
        float norm = MathF.Tanh(drive);
        for (int i = 0; i < buf.Length; i++)
        {
            buf[i] = MathF.Tanh(buf[i] * drive) / norm;
        }
    }

    /// <summary>Scale a buffer DOWN (never up) so its peak sits at <paramref name="ceiling"/>, so the 16-bit
    /// clamp never flat-tops (clips) it. A true peak limiter, applied to the loud weapon mixes.</summary>
    private static void Limit(float[] buf, float ceiling)
    {
        float peak = 0f;
        foreach (float v in buf)
        {
            peak = MathF.Max(peak, MathF.Abs(v));
        }

        if (peak > ceiling)
        {
            float g = ceiling / peak;
            for (int i = 0; i < buf.Length; i++)
            {
                buf[i] *= g;
            }
        }
    }

    /// <summary>One-pole low-pass (run <paramref name="passes"/> times for a steeper slope). Turns harsh white
    /// noise into soft "air" — a whoosh or a rumble — instead of digital static. cutoff in Hz.</summary>
    private static void LowPass(float[] buf, float cutoffHz, int passes = 1)
    {
        float dt = 1f / SampleRate;
        float rc = 1f / (MathF.Tau * cutoffHz);
        float a = dt / (rc + dt);
        for (int p = 0; p < passes; p++)
        {
            float prev = 0f;
            for (int i = 0; i < buf.Length; i++)
            {
                prev += a * (buf[i] - prev);
                buf[i] = prev;
            }
        }
    }

    /// <summary>2-pole RESONANT low-pass (a Chamberlin state-variable filter) whose cutoff sweeps from
    /// <paramref name="cutStartHz"/> to <paramref name="cutEndHz"/> across the buffer (along t^shape).
    /// q&gt;1 puts a resonant peak at the cutoff — the analog "squelch"/vowel that reads as a real synth.
    /// This is the music engine's key timbre tool: tanh warmth alone reads acoustic; resonance reads
    /// electronic. In-place. (Cutoff is clamped low enough that the SVF stays stable with resonance.)</summary>
    private static void SweepReson(float[] buf, float cutStartHz, float cutEndHz, float q, float shape = 1f)
    {
        float damp = Math.Clamp(1f / MathF.Max(0.3f, q), 0f, 1.9f);
        float low = 0f, band = 0f;
        int nm1 = Math.Max(1, buf.Length - 1);
        for (int i = 0; i < buf.Length; i++)
        {
            float u = shape == 1f ? i / (float)nm1 : MathF.Pow(i / (float)nm1, shape);
            float cut = cutStartHz + (cutEndHz - cutStartHz) * u;
            float fco = 2f * MathF.Sin(MathF.PI * MathF.Min(cut, SampleRate * 0.20f) / SampleRate);
            float input = buf[i];
            low += fco * band;
            float high = input - low - damp * band;
            band += fco * high;
            buf[i] = low;
        }
    }

    /// <summary>Fixed-cutoff resonant low-pass — a <see cref="SweepReson"/> that doesn't move.</summary>
    private static void ResonantLowPass(float[] buf, float cutoffHz, float q) => SweepReson(buf, cutoffHz, cutoffHz, q);

    /// <summary>High-pass = the signal minus its low-pass. Returns a new buffer; the input is untouched.</summary>
    private static float[] HighPass(float[] buf, float cutoffHz, int passes = 1)
    {
        var lp = (float[])buf.Clone();
        LowPass(lp, cutoffHz, passes);
        var o = new float[buf.Length];
        for (int i = 0; i < buf.Length; i++)
        {
            o[i] = buf[i] - lp[i];
        }

        return o;
    }

    /// <summary>Lo-fi: quantize to <paramref name="bits"/> and sample-and-hold every <paramref name="hold"/>
    /// samples — a digital / chiptune edge for the Engi-flavoured cues. In-place.</summary>
    private static void BitCrush(float[] buf, int bits, int hold = 1)
    {
        float lv = 1 << (bits - 1);
        float held = 0f;
        for (int i = 0; i < buf.Length; i++)
        {
            if (hold <= 1 || i % hold == 0)
            {
                held = MathF.Round(Math.Clamp(buf[i], -1f, 1f) * lv) / lv;
            }

            buf[i] = held;
        }
    }

    /// <summary>Band-limited saw from an accumulated phase (a sum of harmonics) — richer than a naive ramp and
    /// without its worst aliasing. The analog-subtractive workhorse: build these, then carve with a resonant filter.</summary>
    private static float SawBL(float phase, int harmonics)
    {
        float s = 0f;
        for (int k = 1; k <= harmonics; k++)
        {
            s += MathF.Sin(k * phase) / k;
        }

        return s * (2f / MathF.PI);
    }

    /// <summary>Scale a buffer so its peak sits exactly at <paramref name="peak"/> (up OR down) — the lab's per-file
    /// normalize, so the quieter voiced/impact cues land at a consistent level. (<see cref="Limit"/> only scales down.)</summary>
    private static void Normalize(float[] buf, float peak)
    {
        float pk = 0f;
        foreach (float v in buf) pk = MathF.Max(pk, MathF.Abs(v));
        if (pk > 1e-9f)
        {
            float g = peak / pk;
            for (int i = 0; i < buf.Length; i++) buf[i] *= g;
        }
    }

    /// <summary>Per-sample tanh soft-clip (normalized) — the scalar form of <see cref="SoftClip"/>.</summary>
    private static float SoftClipSample(float x, float drive) => MathF.Tanh(x * drive) / MathF.Tanh(drive);

    /// <summary>Add <paramref name="src"/> into <paramref name="dst"/> at a sample offset (e.g. layering a crisp
    /// attack tick over a tone). Only the overlapping region is written.</summary>
    private static void MixInto(float[] dst, float[] src, int offset, float gain)
    {
        int n = Math.Min(src.Length, dst.Length - offset);
        for (int i = 0; i < n; i++)
        {
            dst[offset + i] += src[i] * gain;
        }
    }

    /// <summary>A compact Schroeder reverb — four feedback comb filters in parallel, then two allpass diffusers —
    /// mixed back with the dry signal. Returns a new, longer buffer (dry + tail). It's what gives the lasers
    /// their little bit of "space" instead of a dead, dry pop. roomScale stretches the delays (bigger = roomier).</summary>
    private static float[] Reverb(float[] dry, float tailSeconds, float wet, float roomScale = 1f, float feedback = 0.8f)
    {
        int tail = (int)(SampleRate * tailSeconds);
        var x = new float[dry.Length + tail];
        Array.Copy(dry, x, dry.Length);

        int D(float ms) => Math.Max(1, (int)(SampleRate * ms * 0.001f * roomScale));
        var wetBuf = new float[x.Length];
        foreach (int d in (int[])[D(29.7f), D(37.1f), D(41.1f), D(43.7f)])
        {
            var y = new float[x.Length];
            for (int n = 0; n < x.Length; n++)
            {
                y[n] = x[n] + (n >= d ? feedback * y[n - d] : 0f);
            }

            for (int i = 0; i < x.Length; i++)
            {
                wetBuf[i] += y[i] * 0.25f;
            }
        }

        foreach (int d in (int[])[D(5.0f), D(1.7f)])
        {
            var y = new float[wetBuf.Length];
            const float g = 0.7f;
            for (int n = 0; n < wetBuf.Length; n++)
            {
                float xd = n >= d ? wetBuf[n - d] : 0f;
                float yd = n >= d ? y[n - d] : 0f;
                y[n] = -g * wetBuf[n] + xd + g * yd;
            }

            wetBuf = y;
        }

        var o = new float[x.Length];
        for (int i = 0; i < o.Length; i++)
        {
            o[i] = x[i] + wetBuf[i] * wet;
        }

        return o;
    }

    private static float Sine(float t, float frequency)
    {
        return MathF.Sin(MathF.Tau * frequency * t);
    }

    private static float Square(float t, float frequency)
    {
        return MathF.Sin(MathF.Tau * frequency * t) >= 0f ? 1f : -1f;
    }

    private static float Saw(float t, float frequency)
    {
        float phase = t * frequency % 1f;
        return phase * 2f - 1f;
    }

    /// <summary>Linear frequency sweep across the sound's duration.</summary>
    private static float Sweep(float t, float seconds, float from, float to)
    {
        return from + (to - from) * Math.Clamp(t / seconds, 0f, 1f);
    }

    private static float Decay(float t, float seconds)
    {
        return MathF.Max(0f, 1f - t / seconds);
    }

    private static float Attack(float t, float seconds)
    {
        return Math.Clamp(t / seconds, 0f, 1f);
    }

    /// <summary>Deterministic white noise (hash of the sample index).</summary>
    /// <summary>White noise: a hash of the sample's FLOAT BITS, not an integer recovered from t. The old version
    /// did <c>(uint)(t * SampleRate)</c>, but that round-trip lost float precision and made the noise repeat and
    /// skip samples — a patterned buzz, not clean hiss. Hashing the bits gives a fresh, full-range value every
    /// sample. This was the main source of the "dirty" sound.</summary>
    private static float Noise(float t)
    {
        uint x = BitConverter.SingleToUInt32Bits(t);
        x ^= 0x9E3779B9u;
        x *= 0x85EBCA6Bu;
        x ^= x >> 13;
        x *= 0xC2B2AE35u;
        x ^= x >> 16;
        return (int)x * (1f / 2147483648f);
    }
}
