using MiniSynth.Voices;
using Xunit;

namespace MiniSynth.Tests;

public class MixerTests
{
    private const int Rate = Dsp.DefaultSampleRate;

    private static Sound Constant(float seconds, float value = 1f, int rate = Rate) => Sound.Render(seconds, _ => value, rate);

    private static float MaxStep(float[] buf, int channels = 1, int channel = 0)
    {
        float max = 0f;
        for (int i = channel + channels; i < buf.Length; i += channels) max = MathF.Max(max, MathF.Abs(buf[i] - buf[i - channels]));
        return max;
    }

    [Fact]
    public void Plays_a_sound_at_its_volume_then_ends()
    {
        var mixer = new Mixer(channels: 1);
        var voice = mixer.Play(Constant(0.1f), volume: 0.5f);
        var output = mixer.Render(0.2f);

        Assert.Equal(0.5f, output[0]);
        Assert.Equal(0.5f, output[Dsp.Samples(0.1f) - 1]);
        Assert.Equal(0f, output[Dsp.Samples(0.1f)]);
        Assert.False(voice.IsPlaying);
        Assert.Equal(0, mixer.PlayingCount);
    }

    [Fact]
    public void Empty_and_tiny_sounds_end_cleanly()
    {
        var mixer = new Mixer(channels: 1);
        var empty = mixer.Play(new Sound([], Rate));
        var emptyLoop = mixer.Play(new Sound([], Rate), loop: true);
        var one = mixer.Play(new Sound([0.5f], Rate), loop: true);
        var output = mixer.Render(0.01f);
        Assert.False(empty.IsPlaying);
        Assert.False(emptyLoop.IsPlaying);
        Assert.False(one.IsPlaying);
        Assert.Equal(0.5f, output[0]);
    }

    [Fact]
    public void Pan_is_equal_power()
    {
        var mixer = new Mixer(channels: 2);
        mixer.Play(Constant(0.1f), pan: 0f);
        var centre = mixer.Render(0.05f);
        Assert.Equal(MathF.Sqrt(0.5f), centre[0], 4);
        Assert.Equal(MathF.Sqrt(0.5f), centre[1], 4);

        var left = new Mixer(channels: 2);
        left.Play(Constant(0.1f), pan: -1f);
        var hard = left.Render(0.05f);
        Assert.Equal(1f, hard[0], 4);
        Assert.Equal(0f, hard[1], 4);
    }

    [Fact]
    public void Pitch_changes_speed_and_respects_the_source_rate()
    {
        var up = new Mixer(channels: 1);
        var fast = up.Play(Constant(0.2f), pitch: 2f);
        var output = up.Render(0.2f);
        int last = Array.FindLastIndex(output, v => v != 0f);
        Assert.InRange(last, Dsp.Samples(0.1f) - 2, Dsp.Samples(0.1f) + 1);
        Assert.False(fast.IsPlaying);

        // A 22.05 kHz sound keeps its length in a 44.1 kHz mixer.
        var mixer = new Mixer(channels: 1);
        mixer.Play(Constant(0.1f, 1f, 22050));
        int end = Array.FindLastIndex(mixer.Render(0.2f), v => v != 0f);
        Assert.InRange(end, Dsp.Samples(0.1f) - 3, Dsp.Samples(0.1f) + 1);
    }

    [Fact]
    public void Semitones_and_pitch_agree()
    {
        var voice = new Mixer().Play(Constant(0.1f));
        voice.Semitones = 12f;
        Assert.Equal(2f, voice.Pitch, 4);
        voice.Pitch = 0.5f;
        Assert.Equal(-12f, voice.Semitones, 3);
        voice.Pitch = float.NaN;
        Assert.Equal(0.5f, voice.Pitch);
    }

    [Fact]
    public void Delay_starts_on_the_exact_sample()
    {
        var mixer = new Mixer(channels: 1);
        mixer.Play(Constant(0.05f), delay: 0.0123f);
        var output = mixer.Render(0.1f, blockFrames: 100);
        int first = Array.FindIndex(output, v => v != 0f);
        Assert.Equal((int)(0.0123f * Rate), first);
    }

    [Fact]
    public void Stop_fades_without_a_click_and_ends_the_voice()
    {
        var mixer = new Mixer(channels: 1);
        var hum = mixer.Play(new OscillatorSource(Osc.Sine, 220f));
        mixer.Render(0.05f);
        hum.Stop(0.02f);
        var tail = mixer.Render(0.05f);

        Assert.False(hum.IsPlaying);
        Assert.Equal(0f, tail[^1]);
        int silent = Array.FindLastIndex(tail, v => v != 0f);
        Assert.InRange(silent, Dsp.Samples(0.019f), Dsp.Samples(0.021f));
        Assert.True(MaxStep(tail) < 0.04f, $"the fade jumped by {MaxStep(tail)}");
    }

    [Fact]
    public void Stopping_before_a_delay_runs_out_makes_no_sound()
    {
        var mixer = new Mixer(channels: 1);
        var voice = mixer.Play(Constant(0.1f), delay: 0.05f);
        mixer.Render(0.01f);
        voice.Stop(0.1f);
        Assert.All(mixer.Render(0.2f), v => Assert.Equal(0f, v));
        Assert.False(voice.IsPlaying);
    }

    [Fact]
    public void Volume_changes_glide()
    {
        var mixer = new Mixer(channels: 1);
        var voice = mixer.Play(Constant(1f));
        mixer.Render(0.01f);
        voice.Volume = 0f;
        var output = mixer.Render(0.02f);
        Assert.True(MaxStep(output) <= 1f / (0.005f * Rate) + 1e-6f);
        Assert.InRange(Array.FindIndex(output, v => v == 0f), Dsp.Samples(0.0049f), Dsp.Samples(0.0051f));
        Assert.True(voice.IsPlaying);   // silent is not stopped
    }

    [Fact]
    public void FadeTo_takes_exactly_the_time_given()
    {
        var mixer = new Mixer(channels: 1);
        var voice = mixer.Play(Constant(2f), volume: 0f);
        voice.FadeTo(1f, 0.3f);
        Assert.Equal(1f, voice.Volume);
        var output = mixer.Render(0.5f, blockFrames: 77);
        Assert.InRange(Array.FindIndex(output, v => v >= 1f), Dsp.Samples(0.299f), Dsp.Samples(0.301f));
        Assert.InRange(output[Dsp.Samples(0.15f)], 0.49f, 0.51f);
    }

    [Fact]
    public void PlayAt_starts_on_the_anchor_grid_and_counts_the_anchor_delay()
    {
        var mixer = new Mixer(channels: 1);
        var anchor = mixer.Play(new OscillatorSource(_ => 0f, 1f), delay: 0.01f);
        mixer.Render(0.05f);
        mixer.PlayAt(Constant(0.01f), anchor, 0.025);
        var output = mixer.Render(0.1f);
        // The anchor has played 0.04 s; its next 0.025 s line is at 0.05 s, 0.01 s from now.
        Assert.Equal((int)Math.Round(0.025 * Rate) * 2 - (Dsp.Samples(0.05f) - Dsp.Samples(0.01f)), Array.FindIndex(output, v => v != 0f));
        Assert.True(anchor.Position > 0.1);

        var fresh = new Mixer(channels: 1);
        var waiting = fresh.Play(new OscillatorSource(_ => 0f, 1f), delay: 0.02f);
        fresh.PlayAt(Constant(0.01f), waiting, 0.5);
        Assert.Equal(Dsp.Samples(0.02f), Array.FindIndex(fresh.Render(0.05f), v => v != 0f));   // starts with the anchor
    }

    [Fact]
    public void Loops_play_past_the_end_and_can_skip_an_intro()
    {
        var mixer = new Mixer(channels: 1);
        var ramp = new Sound(Enumerable.Range(0, 100).Select(i => (float)i).ToArray(), Rate);
        mixer.Play(new SampleSource(ramp, loop: true, loopStart: 50f / Rate));
        var output = mixer.Render(300f / Rate);
        Assert.Equal(99f, output[99]);
        Assert.Equal(50f, output[100]);
        Assert.Equal(50f, output[150]);
        Assert.Equal(99f, output[199]);
        Assert.Equal(1, mixer.PlayingCount);
    }

    [Fact]
    public void Oscillator_follows_frequency_changes()
    {
        static int Crossings(float[] buf) => buf.Zip(buf.Skip(1)).Count(p => p.First < 0f && p.Second >= 0f);

        var mixer = new Mixer(channels: 1);
        var engine = new OscillatorSource(Osc.Sine, 100f);
        mixer.Play(engine);
        int low = Crossings(mixer.Render(1f));
        engine.Frequency = 300f;
        int high = Crossings(mixer.Render(1f));
        Assert.InRange(low, 99, 101);
        Assert.InRange(high, 298, 301);
    }

    [Fact]
    public void Full_mixer_fades_the_oldest_one_shot_first()
    {
        var mixer = new Mixer(channels: 1, maxVoices: 2);
        var music = mixer.Play(new OscillatorSource(Osc.Sine, 110f));
        var first = mixer.Play(Constant(1f));
        var second = mixer.Play(Constant(1f));
        mixer.Render(0.05f);

        Assert.True(music.IsPlaying);
        Assert.False(first.IsPlaying);
        Assert.True(second.IsPlaying);
        Assert.Equal(2, mixer.PlayingCount);
    }

    [Fact]
    public void Buses_scale_and_mute_their_voices()
    {
        var mixer = new Mixer(channels: 1);
        var music = mixer.Bus("music", 0.5f);
        Assert.Same(music, mixer.Bus("music"));
        mixer.Play(Constant(1f), bus: music);
        mixer.Play(Constant(1f), volume: 0.25f);
        Assert.Equal(0.75f, mixer.Render(0.01f)[0]);

        music.Muted = true;
        mixer.Master.Volume = 0.5f;
        Assert.Equal(0.125f, mixer.Render(0.05f)[^1], 5);

        Assert.Throws<ArgumentException>(() => mixer.Play(Constant(1f), bus: new Mixer().Bus("music")));
    }

    [Fact]
    public void Renders_the_same_whatever_the_block_size()
    {
        static float[] Run(int block)
        {
            var mixer = new Mixer(channels: 2, maxVoices: 3);
            var laser = mixer.Play(Sfx.Laser(), pan: -0.4f);
            mixer.Play(Sfx.Kinetic(), delay: 0.05f, pitch: 0.8f, pan: 0.6f);
            var hum = mixer.Play(new OscillatorSource(p => Osc.SawBL(p, 8), 55f), volume: 0.3f);
            var first = mixer.Render(0.1f, block);
            laser.Pitch = 1.5f;
            laser.FadeTo(0.2f, 0.07f);
            mixer.PlayAt(Sfx.Ion(), hum, 0.033, volume: 0.4f);
            hum.Pan = 1f;
            hum.Stop(0.2f);
            mixer.Play(Sfx.Pike(), volume: 0.7f);
            mixer.Play(Sfx.Fire());
            return [.. first, .. mixer.Render(0.5f, block)];
        }

        var reference = Run(512);
        Assert.Equal(reference, Run(512));
        Assert.Equal(reference, Run(64));
        Assert.Equal(reference, Run(1000));
        Assert.All(reference, v => Assert.True(float.IsFinite(v)));
    }

    [Fact]
    public async Task Game_thread_can_play_while_the_audio_thread_reads()
    {
        var mixer = new Mixer(channels: 2, maxVoices: 16);
        var shot = Sfx.Snap(6000f, 0.01f, 0.5f, 1);
        var sound = new Sound(shot, Rate);
        using var done = new CancellationTokenSource();
        var audio = Task.Run(() =>
        {
            var block = new float[512 * 2];
            while (!done.IsCancellationRequested) mixer.Read(block);
        });

        var voices = new List<Voice>();
        for (int i = 0; i < 2000; i++)
        {
            var voice = mixer.Play(sound, pitch: 0.5f + i % 7 * 0.25f, pan: i % 3 - 1);
            voice.Volume = 0.3f;
            if (i % 5 == 0) voice.Stop(0.001f);
            voices.Add(voice);
        }

        SpinWait.SpinUntil(() => mixer.PlayingCount == 0, TimeSpan.FromSeconds(10));
        done.Cancel();
        await audio;
        Assert.Equal(0, mixer.PlayingCount);
        Assert.All(voices, v => Assert.False(v.IsPlaying));
    }

    [Fact]
    public void Stereo_wav_header_and_streaming_pcm()
    {
        var mixer = new Mixer(channels: 2);
        mixer.Play(Constant(0.01f), pan: -1f);
        var output = mixer.Render(0.01f);

        using var stream = new MemoryStream();
        Wav.Write(stream, output, Rate, 2);
        byte[] bytes = stream.ToArray();
        Assert.Equal(2, BitConverter.ToInt16(bytes, 22));
        Assert.Equal(Rate * 4, BitConverter.ToInt32(bytes, 28));
        Assert.Equal(4, BitConverter.ToInt16(bytes, 32));

        var pcm = new byte[output.Length * 2];
        Wav.ToPcm16(output, pcm);
        Assert.Equal(short.MaxValue, BitConverter.ToInt16(pcm, 0));
        Assert.Equal(0, BitConverter.ToInt16(pcm, 2));
        Assert.Throws<ArgumentException>(() => Wav.ToPcm16(output, new byte[3]));
    }
}
