using Xunit;

namespace MiniSynth.Tests;

public class PatchTests
{
    private const string Blip = """
        {
          "name": "blip",
          "seconds": 0.2,
          "layers": [
            { "wave": "square", "pitch": { "from": 880, "to": 1320 }, "envelope": { "attack": 0.002, "decay": 0.05 },
              "filters": [ { "type": "lowpass", "hz": 6000 } ] }
          ],
          "effects": [ { "type": "limit", "amount": 0.9 } ]
        }
        """;

    [Fact]
    public void Patch_renders_deterministically()
    {
        var patch = Patch.FromJson(Blip);
        Assert.Equal(patch.Render(1).Samples, patch.Render(1).Samples);
        Assert.Equal(Dsp.Samples(0.2f), patch.Render().Samples.Length);
        Assert.True(Dsp.Peak(patch.Render().Samples) <= 0.9f + 1e-6f);
    }

    [Fact]
    public void Seed_changes_only_noise()
    {
        var tone = Patch.FromJson(Blip);
        Assert.Equal(tone.Render(1).Samples, tone.Render(2).Samples);

        var hiss = Patch.FromJson("""{ "seconds": 0.1, "layers": [ { "wave": "noise" } ] }""");
        Assert.NotEqual(hiss.Render(1).Samples, hiss.Render(2).Samples);
    }

    [Fact]
    public void Json_round_trips()
    {
        var patch = Patch.FromJson(Blip);
        var again = Patch.FromJson(patch.ToJson());
        Assert.Equal(patch.Render().Samples, again.Render().Samples);
        Assert.Equal(patch.ToJson(), again.ToJson());
    }

    [Theory]
    [InlineData("""{ "seconds": 0.1, "layers": [ { "wave": "sawtooth", "pitch": { "from": 100 } } ] }""", "wave 'sawtooth'")]
    [InlineData("""{ "seconds": 0.1, "layers": [ { "wave": "saw" } ] }""", "needs a pitch")]
    [InlineData("""{ "seconds": 0.1, "layers": [ { "wave": "noise", "filters": [ { "type": "lowpas", "hz": 1 } ] } ] }""", "type 'lowpas'")]
    [InlineData("""{ "seconds": 0.1, "layers": [ { "wave": "noise", "filters": [ { "type": "resonant", "hz": 1 } ] } ] }""", "needs q")]
    [InlineData("""{ "seconds": 0, "layers": [ { "wave": "noise" } ] }""", "seconds must be above 0")]
    [InlineData("""{ "seconds": 0.1, "layers": [] }""", "at least one layer")]
    [InlineData("""{ "seconds": 0.1, "layerz": [] }""", "not a valid patch")]
    public void Bad_patches_say_what_is_wrong(string json, string expected)
    {
        var error = Assert.Throws<PatchException>(() => Patch.FromJson(json));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void Shipped_patches_load_and_render()
    {
        string[] files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "patches"), "*.json");
        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            var sound = Patch.Load(file).Render();
            Assert.All(sound.Samples, v => Assert.True(float.IsFinite(v)));
            Assert.True(Dsp.Peak(sound.Samples) > 0.05f, $"{Path.GetFileName(file)} is silent");
            Assert.True(Dsp.Peak(sound.Samples) <= 1f, $"{Path.GetFileName(file)} clips");
        }
    }
}
