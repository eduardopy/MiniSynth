namespace MiniSynth;

/// <summary>A mono buffer with its sample rate, and a fluent chain over <see cref="Dsp"/>:
/// <c>Sound.Render(0.3f, t =&gt; Osc.Noise(t)).LowPass(2400).SoftClip(1.2f).Reverb(0.16f, 0.18f).Limit(0.95f)</c>.
/// Methods that keep the length change this sound in place and return it.</summary>
public sealed class Sound
{
    public Sound(float[] samples, int sampleRate = Dsp.DefaultSampleRate)
    {
        Samples = samples;
        SampleRate = sampleRate;
    }

    public float[] Samples { get; private set; }

    public int SampleRate { get; }

    public float Seconds => Samples.Length / (float)SampleRate;

    public static Sound Silence(float seconds, int sampleRate = Dsp.DefaultSampleRate) => new(new float[Dsp.Samples(seconds, sampleRate)], sampleRate);

    public static Sound Render(float seconds, Func<float, float> wave, int sampleRate = Dsp.DefaultSampleRate)
        => new(Dsp.Render(seconds, wave, sampleRate), sampleRate);

    /// <summary>Fill from a per-sample function that gets the sample index and its time, for voices that carry
    /// state such as a <see cref="Phase"/>.</summary>
    public static Sound Render(float seconds, Func<int, float, float> wave, int sampleRate = Dsp.DefaultSampleRate)
    {
        var buf = new float[Dsp.Samples(seconds, sampleRate)];
        for (int i = 0; i < buf.Length; i++)
        {
            buf[i] = wave(i, i / (float)sampleRate);
        }

        return new Sound(buf, sampleRate);
    }

    public Sound LowPass(float cutoffHz, int passes = 1) { Dsp.LowPass(Samples, cutoffHz, passes, SampleRate); return this; }

    public Sound HighPass(float cutoffHz, int passes = 1) { Samples = Dsp.HighPass(Samples, cutoffHz, passes, SampleRate); return this; }

    public Sound Resonant(float cutoffHz, float q) { Dsp.ResonantLowPass(Samples, cutoffHz, q, SampleRate); return this; }

    public Sound SweepResonant(float fromHz, float toHz, float q, float shape = 1f) { Dsp.SweepResonant(Samples, fromHz, toHz, q, shape, SampleRate); return this; }

    public Sound SoftClip(float drive) { Dsp.SoftClip(Samples, drive); return this; }

    public Sound BitCrush(int bits, int hold = 1) { Dsp.BitCrush(Samples, bits, hold); return this; }

    public Sound Gain(float gain) { Dsp.Gain(Samples, gain); return this; }

    public Sound Limit(float ceiling) { Dsp.Limit(Samples, ceiling); return this; }

    public Sound Normalize(float peak) { Dsp.Normalize(Samples, peak); return this; }

    public Sound Fade(float inSeconds, float outSeconds) { Dsp.Fade(Samples, inSeconds, outSeconds, SampleRate); return this; }

    public Sound Reverb(float tailSeconds, float wet, float roomScale = 1f, float feedback = 0.8f)
    {
        Samples = Dsp.Reverb(Samples, tailSeconds, wet, roomScale, feedback, SampleRate);
        return this;
    }

    /// <summary>Multiply every sample by a function of time, for an envelope.</summary>
    public Sound Shape(Func<float, float> envelope)
    {
        for (int i = 0; i < Samples.Length; i++)
        {
            Samples[i] *= envelope(i / (float)SampleRate);
        }

        return this;
    }

    /// <summary>Layer another sound on top, starting <paramref name="atSeconds"/> in. This sound grows to fit.</summary>
    public Sound Mix(Sound other, float gain = 1f, float atSeconds = 0f)
    {
        if (other.SampleRate != SampleRate)
        {
            throw new ArgumentException($"cannot mix a {other.SampleRate} Hz sound into a {SampleRate} Hz one", nameof(other));
        }

        int offset = Dsp.Samples(atSeconds, SampleRate);
        int needed = offset + other.Samples.Length;
        if (needed > Samples.Length)
        {
            var grown = new float[needed];
            Array.Copy(Samples, grown, Samples.Length);
            Samples = grown;
        }

        Dsp.MixInto(Samples, other.Samples, offset, gain);
        return this;
    }

    /// <summary>A new sound exactly <paramref name="seconds"/> long for looping: anything past the end, like a
    /// note's release, is folded back onto the start, so the loop wraps without a cut.</summary>
    public Sound ToLoop(float seconds)
    {
        int length = Dsp.Samples(seconds, SampleRate);
        if (length <= 0) throw new ArgumentOutOfRangeException(nameof(seconds), "a loop needs at least one sample");
        var loop = new float[length];
        for (int i = 0; i < Samples.Length; i++) loop[i % length] += Samples[i];
        return new Sound(loop, SampleRate);
    }

    public Sound Clone() => new((float[])Samples.Clone(), SampleRate);

    /// <summary>16-bit little-endian PCM, clamped: the bytes MonoGame and FNA take as
    /// <c>new SoundEffect(bytes, sampleRate, AudioChannels.Mono)</c>.</summary>
    public byte[] ToPcm16() => Wav.ToPcm16(Samples);

    public void SaveWav(string path) => Wav.Save(path, Samples, SampleRate);
}
