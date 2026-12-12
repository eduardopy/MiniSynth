// Render every built-in recipe, and any patch files you name, to WAV files you can listen to, plus scene.wav:
// three seconds of the live mixer (an engine hum that follows a throttle, panned shots, a stop and a fade), music.wav,
// and rolls of every patch kind plus mutants of each patch you name.
//   dotnet run --project samples/Preview -- out/            (recipes only)
//   dotnet run --project samples/Preview -- out/ patches/   (recipes and every patch in the folder)
using MiniSynth;

if (args.Length == 0)
{
    Console.Error.WriteLine("usage: Preview <output folder> [patch file or folder ...]");
    return 2;
}

string outDir = Directory.CreateDirectory(args[0]).FullName;
foreach (var (name, make) in Sfx.All)
{
    Save(name, make(0));
}

foreach (string arg in args.Skip(1))
{
    var files = Directory.Exists(arg) ? Directory.GetFiles(arg, "*.json") : [arg];
    foreach (string file in files.Order())
    {
        try
        {
            var patch = Patch.Load(file);
            Save(string.IsNullOrEmpty(patch.Name) ? Path.GetFileNameWithoutExtension(file) : patch.Name, patch.Render());
        }
        catch (PatchException exc)
        {
            Console.Error.WriteLine($"{file}: {exc.Message}");
            return 1;
        }
    }
}

SaveScene(Path.Combine(outDir, "scene.wav"));
SaveMusic(Path.Combine(outDir, "music.wav"));
SaveRolls(outDir);
return 0;

// roll-<kind>.wav: five rolls of each kind, back to back, each saved as rolled/<kind>-<seed>.json to keep.
// mutants-<patch>.wav: the bundled patch first, then five mutants of it at amount 0.3.
void SaveRolls(string dir)
{
    string rolled = Directory.CreateDirectory(Path.Combine(dir, "rolled")).FullName;
    foreach (var kind in Enum.GetValues<PatchKind>())
    {
        var patches = Enumerable.Range(1, 5).Select(seed => Patch.Random(kind, seed)).ToList();
        foreach (var patch in patches) File.WriteAllText(Path.Combine(rolled, patch.Name + ".json"), patch.ToJson());
        SaveSequence($"roll-{kind.ToString().ToLowerInvariant()}", patches);
    }

    foreach (string file in args.Skip(1).SelectMany(a => Directory.Exists(a) ? Directory.GetFiles(a, "*.json") : [a]).Order())
    {
        var parent = Patch.Load(file);
        SaveSequence($"mutants-{Path.GetFileNameWithoutExtension(file)}", [parent, .. Enumerable.Range(1, 5).Select(seed => parent.Mutate(seed, 0.3f))]);
    }
}

void SaveSequence(string name, IReadOnlyList<Patch> patches)
{
    const float Gap = 0.3f;
    var track = Sound.Silence(0.01f);
    float at = 0f;
    foreach (var patch in patches)
    {
        track.Mix(patch.Render(), 1f, at);
        at += patch.Seconds + Gap;
    }

    Save(name, track);
}

// The live mixer, driven the way a game would drive it: calls between reads, one block at a time.
static void SaveScene(string path)
{
    var mixer = new MiniSynth.Voices.Mixer(channels: 2);
    var engine = new MiniSynth.Voices.OscillatorSource(p => 0.6f * Osc.SawBL(p, 10) + 0.4f * Osc.Sine(p * 0.5f), 45f);
    var hum = mixer.Play(engine, volume: 0.0f);
    var output = new List<float>();
    var block = new float[512 * 2];
    int blocks = (int)(3f * mixer.SampleRate / 512);
    for (int b = 0; b < blocks; b++)
    {
        float t = b * 512f / mixer.SampleRate;
        hum.Volume = MathF.Min(0.25f, t * 0.5f);
        engine.Frequency = 45f + 40f * MathF.Min(1f, t / 1.5f);          // throttle up over 1.5 s
        if (b % 20 == 0 && t < 2f)                                        // a shot every ~0.23 s, swinging left to right
        {
            mixer.Play(Sfx.Laser(variant: b), volume: 0.6f, pan: MathF.Sin(b * 0.7f), pitch: 1f + (b % 3) * 0.06f);
        }

        if (b == blocks / 2) mixer.Play(Sfx.Explosion(), volume: 0.8f);
        if (t >= 2.2f) hum.Stop(0.6f);
        mixer.Read(block);
        output.AddRange(block);
    }

    var samples = output.ToArray();
    Dsp.Limit(samples, 0.95f);
    Wav.Save(path, samples, mixer.SampleRate, channels: 2);
    Console.WriteLine($"{"scene",-12} {samples.Length / 2f / mixer.SampleRate,5:0.00} s  stereo, live mixer  {path}");
}

// The music player: two synthesised tracks, each a base loop and a drum layer. Explore, a fight swells in,
// a stinger lands on the bar, the next track comes in on the bar, then everything fades.
static void SaveMusic(string path)
{
    var mixer = new MiniSynth.Voices.Mixer(channels: 2);
    var music = new MiniSynth.Music.MusicPlayer(mixer);
    var first = Demo.Track("drift", bpm: 110f, root: 55f, minor: true);
    var second = Demo.Track("rise", bpm: 110f, root: 73.42f, minor: false);
    var output = new List<float>();
    var block = new float[512 * 2];
    double t = 0;
    bool swelled = false, stung = false, switched = false, settled = false, ended = false;
    music.Play(first, fadeSeconds: 1f);
    while (t < 20)
    {
        if (!swelled && t >= 4) { music.SetIntensity(1f, 1.5f); swelled = true; }
        if (!stung && t >= 7.2) { music.Stinger(Sfx.Explosion(), onBar: true, volume: 0.5f); stung = true; }
        if (!switched && t >= 10) { music.Play(second, fadeSeconds: 1.5f, onBar: true); switched = true; }
        if (!settled && t >= 14) { music.SetIntensity(0f, 2f); settled = true; }
        if (!ended && t >= 17.5) { music.Stop(2f); ended = true; }
        mixer.Read(block);
        output.AddRange(block);
        t += 512.0 / mixer.SampleRate;
    }

    var samples = output.ToArray();
    Dsp.Limit(samples, 0.95f);
    Wav.Save(path, samples, mixer.SampleRate, channels: 2);
    Console.WriteLine($"{"music",-12} {samples.Length / 2f / mixer.SampleRate,5:0.00} s  stereo, music player  {path}");
}

void Save(string name, Sound sound)
{
    string path = Path.Combine(outDir, name + ".wav");
    sound.SaveWav(path);
    Console.WriteLine($"{name,-12} {sound.Seconds,5:0.00} s  peak {Dsp.Peak(sound.Samples):0.00}  {path}");
}

/// <summary>Two-bar loops for the music demo, written with nothing but the library's own parts.</summary>
static class Demo
{
    public static MiniSynth.Music.MusicTrack Track(string name, float bpm, float root, bool minor)
    {
        float beat = 60f / bpm;
        float bars = 2f, seconds = beat * 4 * bars;
        float third = minor ? 1.1892f : 1.2599f;
        var pad = Sound.Silence(seconds);
        float[] chordRoots = [1f, minor ? 0.8909f : 1.3348f];   // i-VI or I-IV, one chord per bar
        for (int bar = 0; bar < 2; bar++)
        {
            foreach (float ratio in new[] { 1f, third, 1.4983f })
            {
                float hz = root * 4f * chordRoots[bar] * ratio;
                var a = new Phase();
                var b = new Phase();
                var note = Sound.Render(beat * 4, (_, tt) => 0.5f * Osc.SawBL(a.Advance(hz, 44100), 8) + 0.5f * Osc.SawBL(b.Advance(hz * 1.004f, 44100), 8))
                    .LowPass(1400f, 2).Shape(tt => Env.Adsr(tt, 0.3f, 0.5f, 0.7f, 0.4f, beat * 4 - 0.4f)).Gain(0.12f);
                pad.Mix(note, 1f, bar * beat * 4);
            }

            for (int step = 0; step < 8; step++)
            {
                float hz = root * chordRoots[bar] * (step % 4 == 3 ? 1.4983f : 1f);
                var p = new Phase();
                var bass = Sound.Render(beat * 0.45f, (_, tt) => Osc.SoftSquare(p.Advance(hz, 44100), 2f))
                    .Resonant(500f, 2f).Shape(tt => Env.Pluck(tt, 0.004f, 0.12f)).Gain(0.35f);
                pad.Mix(bass, 1f, bar * beat * 4 + step * beat / 2);
            }
        }

        var drums = Sound.Silence(seconds);
        int n = (int)(44100 * 0.4f);
        for (int b = 0; b < 8; b++)
        {
            float at = b * beat;
            if (b % 2 == 0) drums.Mix(new Sound(Sfx.Boom(n, 160f, 50f, 0.12f, 45f, 0.9f)), 1f, at);
            else drums.Mix(new Sound(Sfx.Crack(n, 2500f, 0.02f, 0.5f, b)).Mix(new Sound(Sfx.Debris(n, 800f, 6000f, 0.08f, 0.5f, b + 9))), 1f, at);
            for (int h = 0; h < 2; h++)
            {
                drums.Mix(new Sound(Sfx.Debris((int)(44100 * 0.06f), 7000f, 16000f, 0.015f, 0.35f, b * 2 + h + 40)), 1f, at + h * beat / 2);
            }
        }

        drums.Limit(1f);
        return new MiniSynth.Music.MusicTrack(name, pad.ToLoop(seconds), drums.ToLoop(seconds), MiniSynth.Music.LayerMode.Additive, bpm);
    }
}
