namespace MiniSynth;

/// <summary>Effects and filters on raw float buffers. Methods that keep the length work in place; methods that
/// change it (<see cref="Reverb"/>) or need the original (<see cref="HighPass"/>) return a new buffer.</summary>
public static class Dsp
{
    public const int DefaultSampleRate = 44100;

    /// <summary>Fill a new buffer from a function of time in seconds.</summary>
    public static float[] Render(float seconds, Func<float, float> wave, int sampleRate = DefaultSampleRate)
    {
        var buf = new float[Samples(seconds, sampleRate)];
        for (int i = 0; i < buf.Length; i++)
        {
            buf[i] = wave(i / (float)sampleRate);
        }

        return buf;
    }

    public static int Samples(float seconds, int sampleRate = DefaultSampleRate) => Math.Max(0, (int)(sampleRate * seconds));

    /// <summary>Tanh saturation: rounds peaks into a fuller body instead of harsh digital clipping. Drive above 1
    /// pushes harder. Input within [-1, 1] comes out within [-1, 1]; louder input can reach 1 / tanh(drive).</summary>
    public static void SoftClip(float[] buf, float drive)
    {
        float norm = MathF.Tanh(drive);
        for (int i = 0; i < buf.Length; i++)
        {
            buf[i] = MathF.Tanh(buf[i] * drive) / norm;
        }
    }

    public static float SoftClip(float sample, float drive) => MathF.Tanh(sample * drive) / MathF.Tanh(drive);

    /// <summary>Scale the buffer down, never up, so its peak sits at <paramref name="ceiling"/>.</summary>
    public static void Limit(float[] buf, float ceiling)
    {
        float peak = Peak(buf);
        if (peak > ceiling)
        {
            Gain(buf, ceiling / peak);
        }
    }

    /// <summary>Scale the buffer up or down so its peak sits exactly at <paramref name="peak"/>.</summary>
    public static void Normalize(float[] buf, float peak)
    {
        float current = Peak(buf);
        if (current > 1e-9f)
        {
            Gain(buf, peak / current);
        }
    }

    public static float Peak(float[] buf)
    {
        float peak = 0f;
        foreach (float v in buf)
        {
            peak = MathF.Max(peak, MathF.Abs(v));
        }

        return peak;
    }

    public static void Gain(float[] buf, float gain)
    {
        for (int i = 0; i < buf.Length; i++)
        {
            buf[i] *= gain;
        }
    }

    /// <summary>One-pole low-pass (6 dB per octave, so gentle), run <paramref name="passes"/> times for a steeper slope. Turns white noise into
    /// soft air, a whoosh or a rumble.</summary>
    public static void LowPass(float[] buf, float cutoffHz, int passes = 1, int sampleRate = DefaultSampleRate)
    {
        float dt = 1f / sampleRate;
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

    /// <summary>High-pass: the signal minus its low-pass. Returns a new buffer.</summary>
    public static float[] HighPass(float[] buf, float cutoffHz, int passes = 1, int sampleRate = DefaultSampleRate)
    {
        var lp = (float[])buf.Clone();
        LowPass(lp, cutoffHz, passes, sampleRate);
        var output = new float[buf.Length];
        for (int i = 0; i < buf.Length; i++)
        {
            output[i] = buf[i] - lp[i];
        }

        return output;
    }

    /// <summary>Two-pole resonant low-pass (a Chamberlin state-variable filter) whose cutoff moves from
    /// <paramref name="fromHz"/> to <paramref name="toHz"/> across the buffer, along t^<paramref name="shape"/>.
    /// Q above 1 adds a resonant peak at the cutoff: the squelch that makes a sound read as a synth. The cutoff
    /// is clamped to a fifth of the sample rate so the filter stays stable.</summary>
    public static void SweepResonant(float[] buf, float fromHz, float toHz, float q, float shape = 1f, int sampleRate = DefaultSampleRate)
    {
        float damp = Math.Clamp(1f / MathF.Max(0.3f, q), 0f, 1.9f);
        float low = 0f, band = 0f;
        int last = Math.Max(1, buf.Length - 1);
        for (int i = 0; i < buf.Length; i++)
        {
            float u = shape == 1f ? i / (float)last : MathF.Pow(i / (float)last, shape);
            float cut = fromHz + (toHz - fromHz) * u;
            float fco = 2f * MathF.Sin(MathF.PI * MathF.Min(cut, sampleRate * 0.20f) / sampleRate);
            low += fco * band;
            float high = buf[i] - low - damp * band;
            band += fco * high;
            buf[i] = low;
        }
    }

    public static void ResonantLowPass(float[] buf, float cutoffHz, float q, int sampleRate = DefaultSampleRate)
        => SweepResonant(buf, cutoffHz, cutoffHz, q, 1f, sampleRate);

    /// <summary>Quantise to <paramref name="bits"/> and hold each value for <paramref name="hold"/> samples:
    /// a lo-fi, chiptune edge.</summary>
    public static void BitCrush(float[] buf, int bits, int hold = 1)
    {
        float levels = 1 << (bits - 1);
        float held = 0f;
        for (int i = 0; i < buf.Length; i++)
        {
            if (hold <= 1 || i % hold == 0)
            {
                held = MathF.Round(Math.Clamp(buf[i], -1f, 1f) * levels) / levels;
            }

            buf[i] = held;
        }
    }

    /// <summary>Add <paramref name="src"/> into <paramref name="dst"/> from sample <paramref name="offset"/>.
    /// Only the overlap is written.</summary>
    public static void MixInto(float[] dst, float[] src, int offset, float gain)
    {
        int start = Math.Max(0, offset);
        int skip = start - offset;
        int n = Math.Min(src.Length - skip, dst.Length - start);
        for (int i = 0; i < n; i++)
        {
            dst[start + i] += src[skip + i] * gain;
        }
    }

    /// <summary>Linear fade in over <paramref name="inSeconds"/> and out over <paramref name="outSeconds"/>,
    /// to avoid clicks at the ends.</summary>
    public static void Fade(float[] buf, float inSeconds, float outSeconds, int sampleRate = DefaultSampleRate)
    {
        int a = Samples(inSeconds, sampleRate), r = Samples(outSeconds, sampleRate);
        for (int i = 0; i < buf.Length; i++)
        {
            float g = 1f;
            if (i < a) g *= i / (float)a;
            if (r > 0 && i > buf.Length - r) g *= (buf.Length - i) / (float)r;
            buf[i] *= g;
        }
    }

    /// <summary>A compact Schroeder reverb: four feedback combs in parallel, then two allpass diffusers, mixed
    /// back with the dry signal. Returns a new buffer that is <paramref name="tailSeconds"/> longer.
    /// <paramref name="roomScale"/> stretches the delays; bigger sounds roomier.</summary>
    public static float[] Reverb(float[] dry, float tailSeconds, float wet, float roomScale = 1f, float feedback = 0.8f, int sampleRate = DefaultSampleRate)
    {
        var x = new float[dry.Length + Samples(tailSeconds, sampleRate)];
        Array.Copy(dry, x, dry.Length);

        int Delay(float ms) => Math.Max(1, (int)(sampleRate * ms * 0.001f * roomScale));
        var wetBuf = new float[x.Length];
        foreach (int d in new[] { Delay(29.7f), Delay(37.1f), Delay(41.1f), Delay(43.7f) })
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

        foreach (int d in new[] { Delay(5.0f), Delay(1.7f) })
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

        var output = new float[x.Length];
        for (int i = 0; i < output.Length; i++)
        {
            output[i] = x[i] + wetBuf[i] * wet;
        }

        return output;
    }
}
