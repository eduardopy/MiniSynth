// Render every built-in recipe, and any patch files you name, to WAV files you can listen to, plus scene.wav:
// three seconds of the live mixer (an engine hum that follows a throttle, panned shots, a stop and a fade).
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
return 0;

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

void Save(string name, Sound sound)
{
    string path = Path.Combine(outDir, name + ".wav");
    sound.SaveWav(path);
    Console.WriteLine($"{name,-12} {sound.Seconds,5:0.00} s  peak {Dsp.Peak(sound.Samples):0.00}  {path}");
}
