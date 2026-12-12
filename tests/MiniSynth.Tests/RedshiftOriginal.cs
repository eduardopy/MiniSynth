// A verbatim copy of the original REDSHIFT synthesis code (monogame-client/Core/SoundSynthesis*.cs), kept only so
// the tests can prove the library's port renders the same samples bit for bit. Only the namespace, the class name
// and the access modifiers differ. Do not tidy this file: its value is that it is unchanged.
#pragma warning disable
namespace MiniSynth.Tests.Reference;

internal static partial class RedshiftOriginal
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

    /// <summary>Linear frequency sweep across the sound's duration.</summary>
    private static float Sweep(float t, float seconds, float from, float to)
    {
        return from + (to - from) * Math.Clamp(t / seconds, 0f, 1f);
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
