using Xunit;

namespace MiniSynth.Tests;

public class SoundTests
{
    [Theory]
    [MemberData(nameof(Recipes))]
    public void Every_recipe_is_finite_audible_and_under_its_ceiling(string name)
    {
        var sound = Sfx.All[name](0);
        Assert.All(sound.Samples, v => Assert.True(float.IsFinite(v)));
        float peak = Dsp.Peak(sound.Samples);
        Assert.InRange(peak, 0.2f, 0.97f + 1e-6f);
        Assert.InRange(sound.Seconds, 0.1f, 2.5f);
    }

    public static TheoryData<string> Recipes() => new(Sfx.All.Keys);

    [Fact]
    public void Variants_change_the_noise_but_renders_repeat()
    {
        Assert.Equal(Sfx.Kinetic(1).Samples, Sfx.Kinetic(1).Samples);
        Assert.NotEqual(Sfx.Kinetic(1).Samples, Sfx.Kinetic(2).Samples);
    }

    [Fact]
    public void Mix_grows_the_sound_to_fit()
    {
        var a = Sound.Silence(0.1f);
        var b = Sound.Render(0.1f, _ => 1f);
        a.Mix(b, 0.5f, 0.05f);
        Assert.Equal(Dsp.Samples(0.15f), a.Samples.Length);
        Assert.Equal(0f, a.Samples[0]);
        Assert.Equal(0.5f, a.Samples[^1]);
        Assert.Throws<ArgumentException>(() => a.Mix(Sound.Silence(0.1f, 22050)));
    }

    [Fact]
    public void ToLoop_folds_the_tail_onto_the_start()
    {
        var sound = new Sound([1f, 2f, 3f, 4f, 5f], 4);
        var loop = sound.ToLoop(0.75f);   // three samples at 4 Hz
        Assert.Equal([5f, 7f, 3f], loop.Samples);
        Assert.Equal([1f, 2f, 3f, 4f, 5f, 0f], sound.ToLoop(1.5f).Samples);
        Assert.Throws<ArgumentOutOfRangeException>(() => sound.ToLoop(0f));
    }

    [Fact]
    public void Chain_changes_the_sound_in_place()
    {
        var sound = Sound.Render(0.2f, t => 3f * Osc.Sine(t, 220f));
        var same = sound.LowPass(4000f).SoftClip(1.5f).Reverb(0.1f, 0.2f).Limit(0.8f);
        Assert.Same(sound, same);
        Assert.Equal(Dsp.Samples(0.2f) + Dsp.Samples(0.1f), sound.Samples.Length);
        Assert.True(Dsp.Peak(sound.Samples) <= 0.8f + 1e-6f);
    }

    [Fact]
    public void Wav_has_a_valid_header_and_clamped_pcm()
    {
        var sound = new Sound([0f, 1f, -1f, 2f, float.NaN], 22050);
        using var stream = new MemoryStream();
        Wav.Write(stream, sound.Samples, sound.SampleRate);
        byte[] bytes = stream.ToArray();

        Assert.Equal(44 + 5 * 2, bytes.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(bytes.Length - 8, BitConverter.ToInt32(bytes, 4));
        Assert.Equal("WAVEfmt ", System.Text.Encoding.ASCII.GetString(bytes, 8, 8));
        Assert.Equal(1, BitConverter.ToInt16(bytes, 20));   // PCM
        Assert.Equal(1, BitConverter.ToInt16(bytes, 22));   // mono
        Assert.Equal(22050, BitConverter.ToInt32(bytes, 24));
        Assert.Equal(44100, BitConverter.ToInt32(bytes, 28)); // byte rate
        Assert.Equal(16, BitConverter.ToInt16(bytes, 34));
        Assert.Equal("data", System.Text.Encoding.ASCII.GetString(bytes, 36, 4));
        Assert.Equal(10, BitConverter.ToInt32(bytes, 40));

        short[] pcm = Enumerable.Range(0, 5).Select(i => BitConverter.ToInt16(bytes, 44 + i * 2)).ToArray();
        Assert.Equal(new short[] { 0, short.MaxValue, -short.MaxValue, short.MaxValue, 0 }, pcm);
    }
}
