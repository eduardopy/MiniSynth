// Render every built-in recipe, and any patch files you name, to WAV files you can listen to.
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

return 0;

void Save(string name, Sound sound)
{
    string path = Path.Combine(outDir, name + ".wav");
    sound.SaveWav(path);
    Console.WriteLine($"{name,-12} {sound.Seconds,5:0.00} s  peak {Dsp.Peak(sound.Samples):0.00}  {path}");
}
