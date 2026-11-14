namespace LanternFlight.MonoGame.Core;

internal static partial class SoundSynthesis
{
    // ===== HYBRID WEAPON VOICES (our layered/produced character, pulled to FTL's brightness + length) =====

    /// <summary>A sharp transient: a high-passed noise burst + a high ping. Used as the attack "crack" layer.</summary>
    private static float[] Snap(float bright, float dur, float gain, int seed)
    {
        int m = (int)(SampleRate * dur); var s = new float[m];
        for (int i = 0; i < m; i++) { float t = i / (float)SampleRate; s[i] = Noise(t + seed * 0.013f) * MathF.Exp(-t / 0.0035f); }
        s = HighPass(s, bright * 0.6f);
        for (int i = 0; i < m; i++) { float t = i / (float)SampleRate; s[i] = (s[i] * 0.75f + MathF.Sin(MathF.Tau * bright * t) * MathF.Exp(-t / 0.004f) * 0.35f) * gain; }
        return s;
    }

    /// <summary>The LASER (player or enemy): detuned saws + soft square + sub through a resonant cutoff plunge,
    /// a bright top zap, a sub, a crisp snap. Short + bright (FTL), warm + layered (ours).</summary>
    internal static float[] LaserShot(bool enemy, int v = 0)
    {
        int n = (int)(SampleRate * (enemy ? 0.24f : 0.22f));
        var body = new float[n]; var extra = new float[n];
        float p1 = 0f, p2 = 0f, ptop = 0f, psub = 0f;
        float fhi = enemy ? 1500f : 1900f, flo = enemy ? 230f : 320f, tau = enemy ? 0.018f : 0.016f, subBase = enemy ? 100f : 120f, sq = enemy ? 1.6f : 1.5f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = flo + fhi * MathF.Exp(-t / tau);
            p1 += MathF.Tau * f / SampleRate; p2 += MathF.Tau * f * 1.007f / SampleRate; ptop += MathF.Tau * f * 2f / SampleRate;
            float fsub = subBase + 80f * MathF.Exp(-t / 0.02f); psub += MathF.Tau * fsub / SampleRate;
            body[i] = 0.5f * SawBL(p1, 12) + 0.5f * SawBL(p2, 12) + 0.30f * MathF.Tanh(MathF.Sin(p1) * sq) + 0.18f * MathF.Sin(2f * p1);
            extra[i] = MathF.Sin(ptop) * MathF.Exp(-t / 0.04f) * (enemy ? 0.12f : 0.16f) + MathF.Tanh(MathF.Sin(psub) * 1.4f) * MathF.Exp(-t / 0.045f) * 0.35f;
        }
        SweepReson(body, enemy ? 6800f : 7800f, enemy ? 1100f : 1400f, enemy ? 3.4f : 3.2f, enemy ? 0.42f : 0.40f);
        SoftClip(body, enemy ? 1.9f : 1.8f);
        for (int i = 0; i < n; i++) body[i] = body[i] * MathF.Exp(-(i / (float)SampleRate) / (enemy ? 0.065f : 0.06f)) * 0.8f + extra[i];
        MixInto(body, Snap(enemy ? 5400f : 6800f, 0.014f, enemy ? 0.7f : 0.85f, (enemy ? 3 : 2) + v * 5), 0, 1f);
        SoftClip(body, 1.2f);
        float[] mix = Reverb(body, enemy ? 0.14f : 0.12f, enemy ? 0.22f : 0.20f, 1f); Limit(mix, 0.95f); return mix;
    }

    /// <summary>A long, bright, moving sustained sear (FTL beam ~1.6 s, very bright).</summary>
    internal static float[] BeamShot(int v = 0)
    {
        int n = (int)(SampleRate * 1.6f); var buf = new float[n]; float p1 = 0f, p2 = 0f, p3 = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate; float f = 520f + 7f * MathF.Sin(MathF.Tau * 24f * t);
            p1 += MathF.Tau * f / SampleRate; p2 += MathF.Tau * f * 1.004f / SampleRate; p3 += MathF.Tau * f * 3f / SampleRate;
            buf[i] = 0.5f * SawBL(p1, 14) + 0.5f * SawBL(p2, 14) + 0.3f * MathF.Tanh(MathF.Sin(p1) * 1.4f) + MathF.Sin(p3) * 0.10f * (0.5f + 0.5f * MathF.Sin(MathF.Tau * 6f * t));
        }
        SweepReson(buf, 2600f, 5200f, 2.4f, 1.0f);
        var air = new float[n]; for (int i = 0; i < n; i++) air[i] = Noise(i / (float)SampleRate + 5f + v * 0.37f);
        LowPass(air, 6000f, 1); air = HighPass(air, 2500f);
        int a = (int)(0.04f * SampleRate), rel = (int)(0.12f * SampleRate);
        for (int i = 0; i < n; i++)
        {
            float env = 1f; if (i < a) env = MathF.Pow(i / (float)a, 0.6f); if (i > n - rel) env *= (n - i) / (float)rel;
            buf[i] = (buf[i] + air[i] * 0.05f) * env;
        }
        SoftClip(buf, 1.5f); float[] mix = Reverb(buf, 0.22f, 0.26f, 1f); Limit(mix, 0.95f); return mix;
    }

    /// <summary>An electric warble, bitcrushed, ~1 s (FTL ion).</summary>
    internal static float[] IonShot(int v = 0)
    {
        int n = (int)(SampleRate * 1.0f); var buf = new float[n]; float p = 0f;
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; float f = 540f + 280f * MathF.Sin(MathF.Tau * 70f * t); p += MathF.Tau * f / SampleRate; buf[i] = MathF.Tanh(MathF.Sin(p) * 1.6f) + 0.4f * SawBL(p, 12); }
        SweepReson(buf, 3400f, 1400f, 3.6f, 0.7f); BitCrush(buf, 8);
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; buf[i] *= MathF.Exp(-t / 0.45f) * (0.7f + 0.3f * MathF.Sin(MathF.Tau * 180f * t)); }
        MixInto(buf, Snap(5600f, 0.015f, 0.4f, 4 + v * 5), 0, 1f); SoftClip(buf, 1.6f);
        float[] mix = Reverb(buf, 0.18f, 0.22f, 1f); Limit(mix, 0.95f); return mix;
    }

    /// <summary>An incendiary whoosh that opens up.</summary>
    internal static float[] FireShot(int v = 0)
    {
        int n = (int)(SampleRate * 0.34f); var buf = new float[n];
        for (int i = 0; i < n; i++) buf[i] = Noise(i / (float)SampleRate + 6f + v * 0.37f);
        LowPass(buf, 2400f, 2);
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; buf[i] = buf[i] * 1.6f * (Math.Clamp(t / 0.05f, 0f, 1f) * MathF.Exp(-t / 0.30f)) + MathF.Sin(MathF.Tau * 110f * t) * 0.20f * MathF.Exp(-t / 0.28f); }
        SweepReson(buf, 800f, 3200f, 2.0f, 1.0f); SoftClip(buf, 1.2f);
        float[] mix = Reverb(buf, 0.16f, 0.18f, 1f); Limit(mix, 0.95f); return mix;
    }

    /// <summary>A sharp, bright scatter of pops (FTL flak/kernel).</summary>
    internal static float[] FlakShot(int v = 0)
    {
        int n = (int)(SampleRate * 0.42f); var buf = new float[n];
        float[] pos = { 0.00f, 0.03f, 0.06f, 0.085f, 0.11f, 0.135f, 0.155f };
        float[] frq = { 1200f, 1700f, 950f, 1500f, 1100f, 1850f, 1350f };
        float[] gns = { 1.0f, 0.7f, 0.85f, 0.6f, 0.9f, 0.65f, 0.8f };
        int m = (int)(SampleRate * 0.03f);
        for (int k = 0; k < pos.Length; k++)
        {
            int start = (int)(pos[k] * SampleRate);
            for (int i = 0; i < m && start + i < n; i++) { float t = i / (float)SampleRate; buf[start + i] += MathF.Tanh((Noise(t + k + v * 0.5f) * 0.7f + MathF.Sin(MathF.Tau * frq[k] * t) * 0.4f) * MathF.Exp(-t / 0.012f) * 1.5f) * gns[k]; }
        }
        buf = HighPass(buf, 600f); SoftClip(buf, 1.3f);
        float[] mix = Reverb(buf, 0.14f, 0.22f, 1f); Limit(mix, 0.95f); return mix;
    }

    /// <summary>A heavy slug: a deep pitch-drop thump + a metallic crack + sub.</summary>
    internal static float[] KineticShot(int v = 0)
    {
        int n = (int)(SampleRate * 0.20f); var buf = new float[n]; var ck = new float[n]; float p = 0f;
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; float f = 90f + 280f * MathF.Exp(-t / 0.02f); p += MathF.Tau * f / SampleRate; buf[i] = MathF.Sin(p) * MathF.Exp(-t / 0.09f); ck[i] = Noise(t + 11f + v * 0.37f) * MathF.Exp(-t / 0.004f); }
        ck = HighPass(ck, 3000f);
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; buf[i] = MathF.Tanh((buf[i] + ck[i] * 0.5f) * 2.0f) / MathF.Tanh(2.0f) + MathF.Sin(MathF.Tau * 55f * t) * MathF.Exp(-t / 0.07f) * 0.5f; }
        SoftClip(buf, 1.2f); float[] mix = Reverb(buf, 0.12f, 0.14f, 1f); Limit(mix, 0.97f); return mix;
    }

    /// <summary>A LOW, dark launch whoosh + rumble + a thump (FTL missile-small).</summary>
    internal static float[] MissileShot(int v = 0)
    {
        int n = (int)(SampleRate * 0.9f); var nz = new float[n]; var rumble = new float[n]; var thump = new float[n]; float pr = 0f, pt = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate; nz[i] = Noise(t + 12f + v * 0.37f);
            float fr = 70f + 40f * Math.Clamp(t / 0.6f, 0f, 1f); pr += MathF.Tau * fr / SampleRate;
            float ft = 150f + 90f * MathF.Exp(-t / 0.02f); pt += MathF.Tau * ft / SampleRate;
            rumble[i] = MathF.Sin(pr) * MathF.Exp(-t / 0.5f) * 0.5f; thump[i] = MathF.Tanh(MathF.Sin(pt) * 1.6f) / MathF.Tanh(1.6f) * MathF.Exp(-t / 0.06f) * 0.4f;
        }
        LowPass(nz, 1100f, 2);
        var low = new float[n];
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; low[i] = nz[i] * Math.Clamp(t / 0.05f, 0f, 1f) * MathF.Exp(-t / 0.5f) * 0.55f + rumble[i]; }
        LowPass(low, 1400f, 1);
        for (int i = 0; i < n; i++) low[i] += thump[i];
        SoftClip(low, 1.2f); float[] mix = Reverb(low, 0.18f, 0.16f, 1f); Limit(mix, 0.95f); return mix;
    }

    /// <summary>A thin, bright pierce that descends.</summary>
    internal static float[] PikeShot(int v = 0)
    {
        int n = (int)(SampleRate * 0.14f); var buf = new float[n]; float p = 0f;
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; float f = 560f + 1400f * MathF.Exp(-t / 0.05f); p += MathF.Tau * f / SampleRate; buf[i] = MathF.Tanh(MathF.Sin(p) * 1.5f) + 0.3f * SawBL(p, 12); }
        SweepReson(buf, 7000f, 1800f, 3.6f, 0.5f); SoftClip(buf, 1.7f);
        for (int i = 0; i < n; i++) buf[i] *= MathF.Exp(-(i / (float)SampleRate) / 0.05f);
        MixInto(buf, Snap(7400f, 0.01f, 0.5f, 5 + v * 5), 0, 1f);
        float[] mix = Reverb(buf, 0.12f, 0.24f, 1f); Limit(mix, 0.95f); return mix;
    }

    // ===== LAYERED IMPACTS (a sharp transient CRACK + a sub/low BOOM body + a broadband DEBRIS tail) =====

    /// <summary>LAYER 1 — a sharp transient: a high-passed noise burst + a short high ping.</summary>
    private static float[] Crack(int n, float bright, float dur, float gain, int seed)
    {
        int m = Math.Min((int)(SampleRate * dur), n);
        var burst = new float[m];
        for (int i = 0; i < m; i++) { float t = i / (float)SampleRate; burst[i] = Noise(t + seed * 0.013f) * MathF.Exp(-t / 0.0022f); }
        burst = HighPass(burst, bright * 0.6f);
        var outBuf = new float[n];
        for (int i = 0; i < m; i++) { float t = i / (float)SampleRate; outBuf[i] = burst[i] * gain + MathF.Sin(MathF.Tau * bright * t) * MathF.Exp(-t / 0.003f) * gain * 0.35f; }
        return outBuf;
    }

    /// <summary>LAYER 2 — the deep sub+low BOOM (the weight): a fast pitch plunge body + a sub sine, soft-clipped.</summary>
    private static float[] Boom(int n, float f0, float f1, float tau, float sub, float gain)
    {
        var outBuf = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = f1 + (f0 - f1) * MathF.Exp(-t / 0.02f); ph += MathF.Tau * f / SampleRate;
            float body = MathF.Sin(ph) * MathF.Exp(-t / tau);
            float subv = MathF.Sin(MathF.Tau * sub * t) * MathF.Exp(-t / (tau * 1.3f)) * 0.7f;
            outBuf[i] = SoftClipSample(body + subv, 1.8f) * gain;
        }

        return outBuf;
    }

    /// <summary>LAYER 3 — a band of DEBRIS/crackle ringing out (the tail): band-passed noise with a quick fade-in.</summary>
    private static float[] Debris(int n, float lo, float hi, float tau, float gain, int seed)
    {
        var nz = new float[n];
        for (int i = 0; i < n; i++) nz[i] = Noise(i / (float)SampleRate + seed * 0.013f);
        nz = HighPass(nz, lo); LowPass(nz, hi, 1);
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; nz[i] *= MathF.Exp(-t / tau) * gain * (0.35f + 0.65f * Math.Clamp(t / 0.02f, 0f, 1f)); }
        return nz;
    }

    /// <summary>A hull hit (FTL ~70% sub/low + a debris tail): a thud + a low body + some debris. seed varies the noise.</summary>
    internal static float[] HullHit(int seed)
    {
        int n = (int)(SampleRate * 1.2f);
        var outBuf = Crack(n, 3000f, 0.012f, 0.35f, seed);
        MixInto(outBuf, Boom(n, 240f, 150f, 0.20f, 85f, 0.5f), 0, 1f);
        MixInto(outBuf, Debris(n, 200f, 2800f, 0.42f, 0.6f, seed + 1), 0, 1f);
        SoftClip(outBuf, 1.1f);
        float[] mix = Reverb(outBuf, 0.22f, 0.18f, 1f); Limit(mix, 0.97f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A shield layer popping: a low wobble swell (slow attack) + a light contact tick.</summary>
    internal static float[] ShieldHit(int v = 0)
    {
        int n = (int)(SampleRate * 0.9f); var tone = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = 300f + 110f * MathF.Sin(MathF.Tau * 12f * t); ph += MathF.Tau * f / SampleRate;
            float env = Math.Clamp(t / 0.08f, 0f, 1f) * MathF.Exp(-t / 0.30f);
            tone[i] = MathF.Tanh(MathF.Sin(ph) * 1.4f) * env;   // soft_square (non-normalized, like the lab) under its swell envelope
        }

        ResonantLowPass(tone, 620f, 2.5f);
        var outBuf = new float[n];
        for (int i = 0; i < n; i++) outBuf[i] = tone[i] * 0.6f;
        MixInto(outBuf, Crack(n, 1600f, 0.008f, 0.12f, 30 + v * 5), 0, 1f);
        SoftClip(outBuf, 1.3f);
        float[] mix = Reverb(outBuf, 0.18f, 0.20f, 1f); Limit(mix, 0.95f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A heavy round (missile/bomb/kinetic) landing on the hull: a low-bright crack + a deep punchy boom +
    /// a short low debris tail. Layered, but kept short + sub-weighted so it lands per-hit (the long 2-s breakup
    /// boom is held for an actual kill).</summary>
    internal static float[] HeavyBoom(int v = 0)
    {
        int n = (int)(SampleRate * 0.6f);
        var outBuf = Crack(n, 3000f, 0.014f, 0.6f, 40 + v * 5);                  // a present crack so it reads as an impact, not just a sub
        MixInto(outBuf, Boom(n, 240f, 95f, 0.30f, 55f, 0.5f), 0, 1f);    // a deep boom that still lands above the sub floor
        MixInto(outBuf, Debris(n, 180f, 2400f, 0.40f, 0.5f, 41 + v * 5), 0, 1f); // low-mid body so it has weight on small speakers too
        SoftClip(outBuf, 1.15f);
        float[] mix = Reverb(outBuf, 0.20f, 0.18f, 1f); Limit(mix, 0.97f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>An ion round landing: a bright electric crack + a bitcrushed warble zap decaying fast + a little debris.</summary>
    internal static float[] IonHit(int v = 0)
    {
        int n = (int)(SampleRate * 0.3f); var z = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = 1300f + 200f * MathF.Sin(MathF.Tau * 90f * t); ph += MathF.Tau * f / SampleRate;
            z[i] = MathF.Tanh(MathF.Sin(ph) * 1.6f) + 0.3f * SawBL(ph, 10);
        }

        SweepReson(z, 3000f, 1200f, 3.2f, 0.7f); BitCrush(z, 8);
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; z[i] *= MathF.Exp(-t / 0.12f) * (0.7f + 0.3f * MathF.Sin(MathF.Tau * 160f * t)); }
        var outBuf = new float[n];
        for (int i = 0; i < n; i++) outBuf[i] = z[i] * 0.6f;
        MixInto(outBuf, Crack(n, 4000f, 0.010f, 0.35f, 50 + v * 5), 0, 1f);
        MixInto(outBuf, Debris(n, 600f, 4000f, 0.12f, 0.3f, 51 + v * 5), 0, 1f);
        SoftClip(outBuf, 1.4f);
        float[] mix = Reverb(outBuf, 0.14f, 0.20f, 1f); Limit(mix, 0.95f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A fire round igniting on the hull: a low whoosh + a small boom + a bright crackle tail.</summary>
    internal static float[] FireHit(int v = 0)
    {
        int n = (int)(SampleRate * 0.32f);
        var whoosh = new float[n];
        for (int i = 0; i < n; i++) whoosh[i] = Noise(i / (float)SampleRate + 60f + v * 0.37f);
        LowPass(whoosh, 3200f, 2);                                       // a brighter whoosh — fire reads in the mids, not the sub
        var outBuf = new float[n];
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; outBuf[i] = whoosh[i] * 1.3f * (Math.Clamp(t / 0.02f, 0f, 1f) * MathF.Exp(-t / 0.16f)); }
        MixInto(outBuf, Boom(n, 150f, 95f, 0.10f, 55f, 0.18f), 0, 1f);   // just a small thump under the flames, not a sub bomb
        MixInto(outBuf, Debris(n, 1400f, 7000f, 0.18f, 0.6f, 61 + v * 5), 0, 1f); // the loud bright crackle is the body of the fire
        SoftClip(outBuf, 1.2f);
        float[] mix = Reverb(outBuf, 0.14f, 0.18f, 1f); Limit(mix, 0.95f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A flak/scatter round landing: a crack + a loud mid debris burst + a light boom (~0.6 s).</summary>
    internal static float[] FlakImpact(int v = 0)
    {
        int n = (int)(SampleRate * 0.6f);
        var outBuf = Crack(n, 3500f, 0.012f, 0.5f, 25 + v * 5);
        MixInto(outBuf, Boom(n, 270f, 130f, 0.10f, 110f, 0.30f), 0, 1f);
        MixInto(outBuf, Debris(n, 350f, 3000f, 0.30f, 0.70f, 26 + v * 5), 0, 1f);
        SoftClip(outBuf, 1.1f);
        float[] mix = Reverb(outBuf, 0.16f, 0.22f, 1f); Limit(mix, 0.97f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>The big ship-breakup explosion: a small boom + a LOUD bright debris crackle + a low rumble (~2 s,
    /// debris-heavy like FTL). Held for an actual kill, not per-hit.</summary>
    internal static float[] Explosion()
    {
        int n = (int)(SampleRate * 2.0f);
        var outBuf = Crack(n, 5200f, 0.016f, 0.5f, 22);
        MixInto(outBuf, Boom(n, 150f, 46f, 0.5f, 38f, 0.32f), 0, 1f);
        MixInto(outBuf, Debris(n, 450f, 7800f, 0.9f, 0.9f, 23), 0, 1f);
        MixInto(outBuf, Debris(n, 130f, 480f, 1.2f, 0.4f, 24), 0, 1f);
        SoftClip(outBuf, 1.1f);
        float[] mix = Reverb(outBuf, 0.30f, 0.20f, 1f); Limit(mix, 0.97f); Normalize(mix, 0.9f); return mix;
    }
}
