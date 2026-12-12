namespace MiniSynth;

/// <summary>Ready-made game sound effects, built from <see cref="Osc"/>, <see cref="Env"/> and <see cref="Dsp"/>.
/// They are also worked examples: read one to see how a layered sound is put together. <c>variant</c>
/// arguments change only the noise, so repeated shots don't sound like one sample on a loop.
/// Each recipe renders at 44.1 kHz and peaks at or below 0.97.</summary>
public static class Sfx
{
    private const int Rate = Dsp.DefaultSampleRate;

    private static float T(int i) => i / (float)Rate;

    // ----- Layers: small pieces the recipes stack. -----

    /// <summary>A sharp attack: a high-passed noise burst and a short ping at <paramref name="bright"/> Hz.</summary>
    public static float[] Snap(float bright, float seconds, float gain, int seed)
    {
        int m = (int)(Rate * seconds);
        var s = new float[m];
        for (int i = 0; i < m; i++) s[i] = Osc.Noise(T(i) + seed * 0.013f) * MathF.Exp(-T(i) / 0.0035f);
        s = Dsp.HighPass(s, bright * 0.6f);
        for (int i = 0; i < m; i++)
        {
            float t = T(i);
            s[i] = (s[i] * 0.75f + MathF.Sin(MathF.Tau * bright * t) * MathF.Exp(-t / 0.004f) * 0.35f) * gain;
        }

        return s;
    }

    /// <summary>The crack of an impact, padded to <paramref name="n"/> samples.</summary>
    public static float[] Crack(int n, float bright, float seconds, float gain, int seed)
    {
        int m = Math.Min((int)(Rate * seconds), n);
        var burst = new float[m];
        for (int i = 0; i < m; i++) burst[i] = Osc.Noise(T(i) + seed * 0.013f) * MathF.Exp(-T(i) / 0.0022f);
        burst = Dsp.HighPass(burst, bright * 0.6f);
        var output = new float[n];
        for (int i = 0; i < m; i++)
        {
            float t = T(i);
            output[i] = burst[i] * gain + MathF.Sin(MathF.Tau * bright * t) * MathF.Exp(-t / 0.003f) * gain * 0.35f;
        }

        return output;
    }

    /// <summary>The weight of an impact: a body plunging from <paramref name="fromHz"/> to <paramref name="toHz"/>
    /// over a sub sine, soft-clipped.</summary>
    public static float[] Boom(int n, float fromHz, float toHz, float tau, float subHz, float gain)
    {
        var output = new float[n];
        float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = T(i);
            float f = toHz + (fromHz - toHz) * MathF.Exp(-t / 0.02f);
            ph += MathF.Tau * f / Rate;
            float body = MathF.Sin(ph) * MathF.Exp(-t / tau);
            float sub = MathF.Sin(MathF.Tau * subHz * t) * MathF.Exp(-t / (tau * 1.3f)) * 0.7f;
            output[i] = Dsp.SoftClip(body + sub, 1.8f) * gain;
        }

        return output;
    }

    /// <summary>A tail of debris: noise band-passed between <paramref name="lowHz"/> and <paramref name="highHz"/>,
    /// fading in over 20 ms and out with time constant <paramref name="tau"/>.</summary>
    public static float[] Debris(int n, float lowHz, float highHz, float tau, float gain, int seed)
    {
        var nz = new float[n];
        for (int i = 0; i < n; i++) nz[i] = Osc.Noise(T(i) + seed * 0.013f);
        nz = Dsp.HighPass(nz, lowHz);
        Dsp.LowPass(nz, highHz, 1);
        for (int i = 0; i < n; i++)
        {
            float t = T(i);
            nz[i] *= MathF.Exp(-t / tau) * gain * (0.35f + 0.65f * Math.Clamp(t / 0.02f, 0f, 1f));
        }

        return nz;
    }

    private static Sound Finish(float[] buf, float tail, float wet, float ceiling)
    {
        var mix = Dsp.Reverb(buf, tail, wet, 1f);
        Dsp.Limit(mix, ceiling);
        return new Sound(mix, Rate);
    }

    // ----- Shots. -----

    /// <summary>A laser: detuned saws, a soft square and a sub through a plunging resonant cutoff, with a bright
    /// zap on top and a snap at the front. <paramref name="heavy"/> gives the darker, slightly longer take.</summary>
    public static Sound Laser(bool heavy = false, int variant = 0)
    {
        int n = (int)(Rate * (heavy ? 0.24f : 0.22f));
        var body = new float[n];
        var extra = new float[n];
        float p1 = 0f, p2 = 0f, ptop = 0f, psub = 0f;
        float fhi = heavy ? 1500f : 1900f, flo = heavy ? 230f : 320f, tau = heavy ? 0.018f : 0.016f;
        float subBase = heavy ? 100f : 120f, sq = heavy ? 1.6f : 1.5f;
        for (int i = 0; i < n; i++)
        {
            float t = T(i);
            float f = flo + fhi * MathF.Exp(-t / tau);
            p1 += MathF.Tau * f / Rate;
            p2 += MathF.Tau * f * 1.007f / Rate;
            ptop += MathF.Tau * f * 2f / Rate;
            float fsub = subBase + 80f * MathF.Exp(-t / 0.02f);
            psub += MathF.Tau * fsub / Rate;
            body[i] = 0.5f * Osc.SawBL(p1, 12) + 0.5f * Osc.SawBL(p2, 12) + 0.30f * Osc.SoftSquare(p1, sq) + 0.18f * MathF.Sin(2f * p1);
            extra[i] = MathF.Sin(ptop) * MathF.Exp(-t / 0.04f) * (heavy ? 0.12f : 0.16f)
                + Osc.SoftSquare(psub, 1.4f) * MathF.Exp(-t / 0.045f) * 0.35f;
        }

        Dsp.SweepResonant(body, heavy ? 6800f : 7800f, heavy ? 1100f : 1400f, heavy ? 3.4f : 3.2f, heavy ? 0.42f : 0.40f);
        Dsp.SoftClip(body, heavy ? 1.9f : 1.8f);
        for (int i = 0; i < n; i++) body[i] = body[i] * MathF.Exp(-T(i) / (heavy ? 0.065f : 0.06f)) * 0.8f + extra[i];
        Dsp.MixInto(body, Snap(heavy ? 5400f : 6800f, 0.014f, heavy ? 0.7f : 0.85f, (heavy ? 3 : 2) + variant * 5), 0, 1f);
        Dsp.SoftClip(body, 1.2f);
        return Finish(body, heavy ? 0.14f : 0.12f, heavy ? 0.22f : 0.20f, 0.95f);
    }

    /// <summary>A 1.6 s sustained beam: a wobbling saw pair with an opening filter and a hiss of air.</summary>
    public static Sound Beam(int variant = 0)
    {
        int n = (int)(Rate * 1.6f);
        var buf = new float[n];
        float p1 = 0f, p2 = 0f, p3 = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = T(i);
            float f = 520f + 7f * MathF.Sin(MathF.Tau * 24f * t);
            p1 += MathF.Tau * f / Rate;
            p2 += MathF.Tau * f * 1.004f / Rate;
            p3 += MathF.Tau * f * 3f / Rate;
            buf[i] = 0.5f * Osc.SawBL(p1, 14) + 0.5f * Osc.SawBL(p2, 14) + 0.3f * Osc.SoftSquare(p1, 1.4f)
                + MathF.Sin(p3) * 0.10f * (0.5f + 0.5f * MathF.Sin(MathF.Tau * 6f * t));
        }

        Dsp.SweepResonant(buf, 2600f, 5200f, 2.4f, 1.0f);
        var air = new float[n];
        for (int i = 0; i < n; i++) air[i] = Osc.Noise(T(i) + 5f + variant * 0.37f);
        Dsp.LowPass(air, 6000f, 1);
        air = Dsp.HighPass(air, 2500f);
        int a = (int)(0.04f * Rate), rel = (int)(0.12f * Rate);
        for (int i = 0; i < n; i++)
        {
            float env = 1f;
            if (i < a) env = MathF.Pow(i / (float)a, 0.6f);
            if (i > n - rel) env *= (n - i) / (float)rel;
            buf[i] = (buf[i] + air[i] * 0.05f) * env;
        }

        Dsp.SoftClip(buf, 1.5f);
        return Finish(buf, 0.22f, 0.26f, 0.95f);
    }

    /// <summary>A one-second electric warble, bitcrushed.</summary>
    public static Sound Ion(int variant = 0)
    {
        int n = (int)(Rate * 1.0f);
        var buf = new float[n];
        float p = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = T(i);
            float f = 540f + 280f * MathF.Sin(MathF.Tau * 70f * t);
            p += MathF.Tau * f / Rate;
            buf[i] = Osc.SoftSquare(p, 1.6f) + 0.4f * Osc.SawBL(p, 12);
        }

        Dsp.SweepResonant(buf, 3400f, 1400f, 3.6f, 0.7f);
        Dsp.BitCrush(buf, 8);
        for (int i = 0; i < n; i++)
        {
            float t = T(i);
            buf[i] *= MathF.Exp(-t / 0.45f) * (0.7f + 0.3f * MathF.Sin(MathF.Tau * 180f * t));
        }

        Dsp.MixInto(buf, Snap(5600f, 0.015f, 0.4f, 4 + variant * 5), 0, 1f);
        Dsp.SoftClip(buf, 1.6f);
        return Finish(buf, 0.18f, 0.22f, 0.95f);
    }

    /// <summary>A whoosh of fire that opens up.</summary>
    public static Sound Fire(int variant = 0)
    {
        int n = (int)(Rate * 0.34f);
        var buf = new float[n];
        for (int i = 0; i < n; i++) buf[i] = Osc.Noise(T(i) + 6f + variant * 0.37f);
        Dsp.LowPass(buf, 2400f, 2);
        for (int i = 0; i < n; i++)
        {
            float t = T(i);
            buf[i] = buf[i] * 1.6f * (Math.Clamp(t / 0.05f, 0f, 1f) * MathF.Exp(-t / 0.30f)) + MathF.Sin(MathF.Tau * 110f * t) * 0.20f * MathF.Exp(-t / 0.28f);
        }

        Dsp.SweepResonant(buf, 800f, 3200f, 2.0f, 1.0f);
        Dsp.SoftClip(buf, 1.2f);
        return Finish(buf, 0.16f, 0.18f, 0.95f);
    }

    /// <summary>A scatter of seven bright pops.</summary>
    public static Sound Flak(int variant = 0)
    {
        int n = (int)(Rate * 0.42f);
        var buf = new float[n];
        float[] at = [0.00f, 0.03f, 0.06f, 0.085f, 0.11f, 0.135f, 0.155f];
        float[] hz = [1200f, 1700f, 950f, 1500f, 1100f, 1850f, 1350f];
        float[] gains = [1.0f, 0.7f, 0.85f, 0.6f, 0.9f, 0.65f, 0.8f];
        int m = (int)(Rate * 0.03f);
        for (int k = 0; k < at.Length; k++)
        {
            int start = (int)(at[k] * Rate);
            for (int i = 0; i < m && start + i < n; i++)
            {
                float t = T(i);
                buf[start + i] += MathF.Tanh((Osc.Noise(t + k + variant * 0.5f) * 0.7f + MathF.Sin(MathF.Tau * hz[k] * t) * 0.4f) * MathF.Exp(-t / 0.012f) * 1.5f) * gains[k];
            }
        }

        buf = Dsp.HighPass(buf, 600f);
        Dsp.SoftClip(buf, 1.3f);
        return Finish(buf, 0.14f, 0.22f, 0.95f);
    }

    /// <summary>A heavy slug: a deep pitch-drop thump, a metallic crack and a sub.</summary>
    public static Sound Kinetic(int variant = 0)
    {
        int n = (int)(Rate * 0.20f);
        var buf = new float[n];
        var crack = new float[n];
        float p = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = T(i);
            float f = 90f + 280f * MathF.Exp(-t / 0.02f);
            p += MathF.Tau * f / Rate;
            buf[i] = MathF.Sin(p) * MathF.Exp(-t / 0.09f);
            crack[i] = Osc.Noise(t + 11f + variant * 0.37f) * MathF.Exp(-t / 0.004f);
        }

        crack = Dsp.HighPass(crack, 3000f);
        for (int i = 0; i < n; i++)
        {
            float t = T(i);
            buf[i] = MathF.Tanh((buf[i] + crack[i] * 0.5f) * 2.0f) / MathF.Tanh(2.0f) + MathF.Sin(MathF.Tau * 55f * t) * MathF.Exp(-t / 0.07f) * 0.5f;
        }

        Dsp.SoftClip(buf, 1.2f);
        return Finish(buf, 0.12f, 0.14f, 0.97f);
    }

    /// <summary>A low launch: a dark whoosh, a rising rumble and a thump.</summary>
    public static Sound Missile(int variant = 0)
    {
        int n = (int)(Rate * 0.9f);
        var nz = new float[n];
        var rumble = new float[n];
        var thump = new float[n];
        float pr = 0f, pt = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = T(i);
            nz[i] = Osc.Noise(t + 12f + variant * 0.37f);
            float fr = 70f + 40f * Math.Clamp(t / 0.6f, 0f, 1f);
            pr += MathF.Tau * fr / Rate;
            float ft = 150f + 90f * MathF.Exp(-t / 0.02f);
            pt += MathF.Tau * ft / Rate;
            rumble[i] = MathF.Sin(pr) * MathF.Exp(-t / 0.5f) * 0.5f;
            thump[i] = MathF.Tanh(MathF.Sin(pt) * 1.6f) / MathF.Tanh(1.6f) * MathF.Exp(-t / 0.06f) * 0.4f;
        }

        Dsp.LowPass(nz, 1100f, 2);
        var low = new float[n];
        for (int i = 0; i < n; i++)
        {
            float t = T(i);
            low[i] = nz[i] * Math.Clamp(t / 0.05f, 0f, 1f) * MathF.Exp(-t / 0.5f) * 0.55f + rumble[i];
        }

        Dsp.LowPass(low, 1400f, 1);
        for (int i = 0; i < n; i++) low[i] += thump[i];
        Dsp.SoftClip(low, 1.2f);
        return Finish(low, 0.18f, 0.16f, 0.95f);
    }

    /// <summary>A thin, bright pierce that falls in pitch.</summary>
    public static Sound Pike(int variant = 0)
    {
        int n = (int)(Rate * 0.14f);
        var buf = new float[n];
        float p = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = T(i);
            float f = 560f + 1400f * MathF.Exp(-t / 0.05f);
            p += MathF.Tau * f / Rate;
            buf[i] = Osc.SoftSquare(p, 1.5f) + 0.3f * Osc.SawBL(p, 12);
        }

        Dsp.SweepResonant(buf, 7000f, 1800f, 3.6f, 0.5f);
        Dsp.SoftClip(buf, 1.7f);
        for (int i = 0; i < n; i++) buf[i] *= MathF.Exp(-T(i) / 0.05f);
        Dsp.MixInto(buf, Snap(7400f, 0.01f, 0.5f, 5 + variant * 5), 0, 1f);
        return Finish(buf, 0.12f, 0.24f, 0.95f);
    }

    // ----- Impacts. -----

    /// <summary>A solid hit: a crack, a low body and a tail of debris. <paramref name="seed"/> varies the noise.</summary>
    public static Sound Hit(int seed = 0)
    {
        int n = (int)(Rate * 1.2f);
        var buf = Crack(n, 3000f, 0.012f, 0.35f, seed);
        Dsp.MixInto(buf, Boom(n, 240f, 150f, 0.20f, 85f, 0.5f), 0, 1f);
        Dsp.MixInto(buf, Debris(n, 200f, 2800f, 0.42f, 0.6f, seed + 1), 0, 1f);
        Dsp.SoftClip(buf, 1.1f);
        var sound = Finish(buf, 0.22f, 0.18f, 0.97f);
        return sound.Normalize(0.9f);
    }

    /// <summary>A two-second explosion: a small boom, a loud bright crackle and a low rumble.</summary>
    public static Sound Explosion(int seed = 22)
    {
        int n = (int)(Rate * 2.0f);
        var buf = Crack(n, 5200f, 0.016f, 0.5f, seed);
        Dsp.MixInto(buf, Boom(n, 150f, 46f, 0.5f, 38f, 0.32f), 0, 1f);
        Dsp.MixInto(buf, Debris(n, 450f, 7800f, 0.9f, 0.9f, seed + 1), 0, 1f);
        Dsp.MixInto(buf, Debris(n, 130f, 480f, 1.2f, 0.4f, seed + 2), 0, 1f);
        Dsp.SoftClip(buf, 1.1f);
        var sound = Finish(buf, 0.30f, 0.20f, 0.97f);
        return sound.Normalize(0.9f);
    }

    /// <summary>Every recipe by name, for previews and tools.</summary>
    public static IReadOnlyDictionary<string, Func<int, Sound>> All { get; } = new Dictionary<string, Func<int, Sound>>
    {
        ["laser"] = v => Laser(false, v),
        ["laser-heavy"] = v => Laser(true, v),
        ["beam"] = Beam,
        ["ion"] = Ion,
        ["fire"] = Fire,
        ["flak"] = Flak,
        ["kinetic"] = Kinetic,
        ["missile"] = Missile,
        ["pike"] = Pike,
        ["hit"] = Hit,
        ["explosion"] = v => Explosion(22 + v * 3),
    };
}
