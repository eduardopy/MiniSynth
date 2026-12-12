using Xunit;

namespace MiniSynth.Tests;

public class DspTests
{
    private const int Rate = Dsp.DefaultSampleRate;

    private static float[] Tone(float hz, float seconds = 0.5f) => Dsp.Render(seconds, t => Osc.Sine(t, hz));

    /// <summary>Root mean square over the second half, after any filter has settled.</summary>
    private static float SteadyRms(float[] buf)
    {
        double sum = 0;
        int from = buf.Length / 2;
        for (int i = from; i < buf.Length; i++) sum += buf[i] * (double)buf[i];
        return (float)Math.Sqrt(sum / (buf.Length - from));
    }

    [Fact]
    public void Render_length_follows_seconds_and_rate()
    {
        Assert.Equal(22050, Dsp.Render(0.5f, _ => 0f).Length);
        Assert.Equal(24000, Dsp.Render(0.5f, _ => 0f, 48000).Length);
        Assert.Empty(Dsp.Render(-1f, _ => 0f));
    }

    [Fact]
    public void LowPass_keeps_lows_and_cuts_highs()
    {
        var low = Tone(100f);
        var high = Tone(8000f);
        Dsp.LowPass(low, 1000f, 2);
        Dsp.LowPass(high, 1000f, 2);
        Assert.InRange(SteadyRms(low), 0.68f, 0.72f);   // a sine's RMS is 0.707
        Assert.True(SteadyRms(high) < 0.02f, $"8 kHz through a 1 kHz low-pass kept {SteadyRms(high)}");
    }

    [Fact]
    public void HighPass_keeps_highs_and_cuts_lows()
    {
        var low = Dsp.HighPass(Tone(50f), 2000f);
        var high = Dsp.HighPass(Tone(10000f), 2000f);
        Assert.True(SteadyRms(low) < 0.04f, $"50 Hz through a 2 kHz high-pass kept {SteadyRms(low)}");
        Assert.True(SteadyRms(high) > 0.55f, $"10 kHz through a 2 kHz high-pass kept only {SteadyRms(high)}"); // one-pole: gentle, ~0.61
    }

    [Fact]
    public void Resonance_boosts_the_cutoff()
    {
        var flat = Tone(1000f);
        var peaked = Tone(1000f);
        Dsp.ResonantLowPass(flat, 1000f, 0.7f);
        Dsp.ResonantLowPass(peaked, 1000f, 4f);
        Assert.True(SteadyRms(peaked) > 2.5f * SteadyRms(flat), $"Q 4 gave {SteadyRms(peaked)}, Q 0.7 gave {SteadyRms(flat)}");
    }

    [Fact]
    public void Resonant_filter_stays_stable_above_its_clamp()
    {
        var buf = Dsp.Render(0.5f, t => Osc.Noise(t));
        Dsp.SweepResonant(buf, 20000f, 40000f, 50f);
        Assert.All(buf, v => Assert.True(float.IsFinite(v) && MathF.Abs(v) < 100f));
    }

    [Fact]
    public void SoftClip_keeps_full_scale_input_within_one()
    {
        var buf = Dsp.Render(0.1f, t => Osc.Sine(t, 220f));
        Dsp.SoftClip(buf, 2f);
        Assert.InRange(Dsp.Peak(buf), 0.99f, 1f + 1e-6f);

        // Louder input can pass 1, but never 1 / tanh(drive).
        var hot = Dsp.Render(0.1f, t => 5f * Osc.Sine(t, 220f));
        Dsp.SoftClip(hot, 2f);
        Assert.True(Dsp.Peak(hot) <= 1f / MathF.Tanh(2f) + 1e-6f);
    }

    [Fact]
    public void Limit_only_scales_down_and_Normalize_hits_the_target()
    {
        var quiet = Tone(440f);
        Dsp.Gain(quiet, 0.3f);
        Dsp.Limit(quiet, 0.9f);
        Assert.InRange(Dsp.Peak(quiet), 0.299f, 0.301f);

        var loud = Tone(440f);
        Dsp.Gain(loud, 3f);
        Dsp.Limit(loud, 0.9f);
        Assert.InRange(Dsp.Peak(loud), 0.8999f, 0.9001f);

        Dsp.Normalize(quiet, 0.5f);
        Assert.InRange(Dsp.Peak(quiet), 0.4999f, 0.5001f);

        var silence = new float[100];
        Dsp.Normalize(silence, 1f);
        Assert.All(silence, v => Assert.Equal(0f, v));
    }

    [Fact]
    public void Reverb_adds_its_tail_and_rings_after_the_dry_sound()
    {
        var click = new float[Rate / 10];
        click[0] = 1f;
        var wet = Dsp.Reverb(click, 0.3f, 0.5f);
        Assert.Equal(click.Length + (int)(Rate * 0.3f), wet.Length);
        Assert.True(Dsp.Peak(wet[(Rate / 10)..]) > 0.001f, "nothing rang past the dry sound");
    }

    [Fact]
    public void BitCrush_leaves_only_the_allowed_levels()
    {
        var buf = Tone(440f);
        Dsp.BitCrush(buf, 3, 4);
        Assert.All(buf, v => Assert.Equal(0f, v * 4f - MathF.Round(v * 4f)));
        for (int i = 0; i + 3 < buf.Length; i += 4)
        {
            Assert.Equal(buf[i], buf[i + 3]);
        }
    }

    [Fact]
    public void MixInto_writes_only_the_overlap()
    {
        var dst = new float[4];
        Dsp.MixInto(dst, [1f, 1f, 1f], 2, 0.5f);
        Assert.Equal([0f, 0f, 0.5f, 0.5f], dst);
        Dsp.MixInto(dst, [1f, 1f, 1f], -2, 1f);
        Assert.Equal([1f, 0f, 0.5f, 0.5f], dst);
    }

    [Fact]
    public void Noise_is_deterministic_bounded_and_not_stuck()
    {
        var a = Dsp.Render(0.2f, t => Osc.Noise(t));
        var b = Dsp.Render(0.2f, t => Osc.Noise(t));
        Assert.Equal(a, b);
        Assert.All(a, v => Assert.InRange(v, -1f, 1f));
        Assert.InRange(a.Average(), -0.02f, 0.02f);
        Assert.True(a.Distinct().Count() > a.Length * 0.99);
        Assert.NotEqual(Osc.Noise(5, 1), Osc.Noise(5, 2));
    }

    [Fact]
    public void Oscillators_stay_in_range()
    {
        var phase = new Phase();
        for (int i = 0; i < Rate; i++)
        {
            float p = phase.Advance(440f, Rate);
            Assert.InRange(Osc.SawBL(p, 12), -1.2f, 1.2f);
            Assert.InRange(Osc.SquareBL(p, 12), -1.25f, 1.25f);
            Assert.InRange(Osc.Triangle(p), -1f, 1f);
            Assert.InRange(Osc.SoftSquare(p, 3f), -1f, 1f);
        }
    }

    [Fact]
    public void Adsr_reaches_sustain_and_releases_to_zero()
    {
        Assert.Equal(0f, Env.Adsr(-0.1f, 0.1f, 0.1f, 0.5f, 0.2f, 1f));
        Assert.Equal(1f, Env.Adsr(0.1f, 0.1f, 0.1f, 0.5f, 0.2f, 1f), 4);
        Assert.Equal(0.5f, Env.Adsr(0.5f, 0.1f, 0.1f, 0.5f, 0.2f, 1f), 4);
        Assert.Equal(0.25f, Env.Adsr(1.1f, 0.1f, 0.1f, 0.5f, 0.2f, 1f), 4);
        Assert.Equal(0f, Env.Adsr(1.3f, 0.1f, 0.1f, 0.5f, 0.2f, 1f));
    }
}
