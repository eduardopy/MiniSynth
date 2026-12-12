using MiniSynth.Music;
using MiniSynth.Voices;
using Xunit;

namespace MiniSynth.Tests;

public class MusicTests
{
    private const int Rate = Dsp.DefaultSampleRate;

    private static Sound Constant(float seconds, float value) => Sound.Render(seconds, _ => value);

    private static Sound Pattern(int length, Func<int, float> f) => new(Enumerable.Range(0, length).Select(f).ToArray(), Rate);

    [Fact]
    public void Layer_stays_sample_locked_to_the_base_across_loops()
    {
        var baseLoop = Pattern(1000, i => (i % 97) / 100f);
        var layer = Pattern(1000, i => (i % 13) / 1000f);
        var mixer = new Mixer(channels: 1);
        var music = new MusicPlayer(mixer);
        music.SetIntensity(1f);
        music.Play(new MusicTrack("t", baseLoop, layer), fadeSeconds: 0f);
        var output = mixer.Render(0.2f, blockFrames: 333);

        for (int n = Rate / 100; n < output.Length; n++)   // after the 5 ms click guard
        {
            float expected = baseLoop.Samples[n % 1000] + layer.Samples[n % 1000];
            Assert.Equal(expected, output[n], 5);
        }
    }

    [Fact]
    public async Task Layer_locks_even_when_started_while_the_audio_thread_reads()
    {
        var baseLoop = Pattern(Rate, _ => 1f);
        var layer = Pattern(Rate, i => i % 100 == 0 ? 1f : 0f);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            var mixer = new Mixer(channels: 1);
            var music = new MusicPlayer(mixer);
            music.SetIntensity(1f);
            var heard = new List<float>();
            using var done = new CancellationTokenSource();
            var audio = Task.Run(() =>
            {
                var block = new float[64];
                int after = 0;   // keep reading a quarter second past the moment the track was started
                while (after < Rate / 4)
                {
                    bool started = done.IsCancellationRequested;
                    mixer.Read(block);
                    heard.AddRange(block);
                    if (started) after += block.Length;
                }
            });

            await Task.Delay(attempt % 3);
            music.Play(new MusicTrack("t", baseLoop, layer), fadeSeconds: 0f);
            done.Cancel();
            await audio;

            int start = heard.FindIndex(v => v != 0f);
            Assert.InRange(start, 0, heard.Count - Rate / 8);
            for (int n = start + 500; n < heard.Count; n++)
            {
                Assert.Equal((n - start) % 100 == 0 ? 2f : 1f, heard[n], 5);
            }
        }
    }

    [Fact]
    public void Intensity_fades_the_layer_in_over_the_time_given()
    {
        var mixer = new Mixer(channels: 1);
        var music = new MusicPlayer(mixer);
        music.Play(new MusicTrack("t", Constant(1f, 0f), Constant(1f, 1f)), fadeSeconds: 0f);
        mixer.Render(0.05f);
        music.SetIntensity(1f, seconds: 0.5f);
        var output = mixer.Render(1f);

        Assert.InRange(output[Dsp.Samples(0.25f)], 0.49f, 0.51f);
        Assert.InRange(Array.FindIndex(output, v => v >= 1f), Dsp.Samples(0.499f), Dsp.Samples(0.501f));
        Assert.Equal(1f, music.Intensity);
    }

    [Fact]
    public void Crossfade_layers_keep_equal_power()
    {
        var track = new MusicTrack("t", Constant(0.1f, 1f), Constant(0.1f, 1f), LayerMode.Crossfade);
        var (b, l) = track.Gains(0.5f);
        Assert.Equal(1f, b * b + l * l, 5);
        Assert.Equal((1f, 0f), track.Gains(0f));
        Assert.Equal(0f, track.Gains(1f).Base, 5);
        Assert.Equal((1f, 0.25f), new MusicTrack("a", Constant(0.1f, 1f), Constant(0.1f, 1f)).Gains(0.25f));
        Assert.Equal((1f, 0f), new MusicTrack("solo", Constant(0.1f, 1f)).Gains(1f));
    }

    [Fact]
    public void A_new_track_crossfades_over_the_old_one()
    {
        var mixer = new Mixer(channels: 1);
        var music = new MusicPlayer(mixer);
        music.Play(new MusicTrack("a", Constant(1f, 1f)), fadeSeconds: 0f);
        mixer.Render(0.1f);
        var a = mixer.PlayingCount;
        music.Play(new MusicTrack("b", Constant(1f, 1f)), fadeSeconds: 0.4f);
        var output = mixer.Render(0.6f);

        Assert.Equal(1, a);
        Assert.All(output, v => Assert.InRange(v, 0.999f, 1.001f));   // linear out + linear in = steady level
        Assert.Equal(1, mixer.PlayingCount);
        Assert.Equal("b", music.Current!.Name);
    }

    [Fact]
    public void Playing_the_current_track_again_changes_nothing()
    {
        var mixer = new Mixer(channels: 1);
        var music = new MusicPlayer(mixer);
        var track = new MusicTrack("a", Constant(1f, 1f), Constant(1f, 0.5f));
        music.Play(track);
        mixer.Render(0.01f);
        music.Play(track);
        mixer.Render(0.01f);
        Assert.Equal(2, mixer.PlayingCount);
    }

    [Fact]
    public void On_bar_the_new_track_starts_on_the_next_bar_line()
    {
        var mixer = new Mixer(channels: 1);
        var music = new MusicPlayer(mixer);
        music.Play(new MusicTrack("a", Constant(2f, 0f), bpm: 600f), fadeSeconds: 0f);   // a bar is 0.4 s
        var before = mixer.Render(0.25f);
        music.Play(new MusicTrack("b", Constant(1f, 1f)), fadeSeconds: 0f, onBar: true);
        var after = mixer.Render(0.5f);

        Assert.All(before, v => Assert.Equal(0f, v));
        int first = Array.FindIndex(after, v => v != 0f);
        Assert.Equal((int)Math.Round(0.4 * Rate) - Dsp.Samples(0.25f), first);
    }

    [Fact]
    public void Stingers_land_on_the_beat_or_the_bar()
    {
        var mixer = new Mixer(channels: 1);
        var music = new MusicPlayer(mixer);
        music.Play(new MusicTrack("a", Constant(2f, 0f), bpm: 600f), fadeSeconds: 0f);   // a beat is 0.1 s
        mixer.Render(0.123f);
        music.Stinger(Constant(0.01f, 1f));
        music.Stinger(Constant(0.01f, 0.5f), onBar: true);
        var output = mixer.Render(0.5f);
        int start = Dsp.Samples(0.123f);

        Assert.Equal((int)Math.Round(0.2 * Rate) - start, Array.FindIndex(output, v => v != 0f));
        Assert.Equal(0.5f, output[(int)Math.Round(0.4 * Rate) - start]);
    }

    [Fact]
    public void Stinger_without_a_tempo_plays_at_once()
    {
        var mixer = new Mixer(channels: 1);
        var music = new MusicPlayer(mixer);
        music.Stinger(Constant(0.01f, 1f));
        Assert.Equal(1f, mixer.Render(0.01f)[0]);
    }

    [Fact]
    public void Tracks_fit_the_layer_to_the_base()
    {
        var shortLayer = new MusicTrack("a", Constant(1f, 1f), Constant(0.5f, 1f));
        Assert.Equal(Rate, shortLayer.Layer!.Samples.Length);
        Assert.Equal(0f, shortLayer.Layer.Samples[^1]);
        var longLayer = new MusicTrack("b", Constant(1f, 1f), Constant(2f, 1f));
        Assert.Equal(Rate, longLayer.Layer!.Samples.Length);
        Assert.Throws<ArgumentException>(() => new MusicTrack("c", Constant(1f, 1f), Sound.Render(1f, _ => 1f, 22050)));
        Assert.Throws<ArgumentException>(() => new MusicTrack("d", new Sound([], Rate)));
        Assert.Equal(2.0, new MusicTrack("e", Constant(1f, 1f), bpm: 120f).BarSeconds, 6);
    }

    [Fact]
    public void Stop_fades_the_music_out()
    {
        var mixer = new Mixer(channels: 1);
        var music = new MusicPlayer(mixer);
        music.Play(new MusicTrack("a", Constant(1f, 1f), Constant(1f, 1f)), fadeSeconds: 0f);
        mixer.Render(0.05f);
        music.Stop(0.2f);
        var output = mixer.Render(0.3f);
        Assert.Null(music.Current);
        Assert.Equal(0, mixer.PlayingCount);
        Assert.Equal(0f, output[^1]);
    }
}
