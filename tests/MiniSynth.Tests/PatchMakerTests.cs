using Xunit;

namespace MiniSynth.Tests;

public class PatchMakerTests
{
    private static readonly string PatchDir = Path.Combine(AppContext.BaseDirectory, "patches");

    public static IEnumerable<object[]> Bundled() =>
        Directory.GetFiles(PatchDir, "*.json").Select(path => new object[] { Path.GetFileName(path) });

    private static void AssertPlayable(Patch patch, float ceiling = 0.9f)
    {
        Assert.Empty(patch.Problems());
        var samples = patch.Render(3).Samples;
        Assert.NotEmpty(samples);
        Assert.All(samples, v => Assert.True(float.IsFinite(v)));
        Assert.True(Dsp.Peak(samples) <= ceiling + 1e-5f, $"{patch.Name} peaks at {Dsp.Peak(samples)}");
    }

    [Theory]
    [MemberData(nameof(Bundled))]
    public void Mutants_of_every_bundled_patch_stay_valid(string file)
    {
        var patch = Patch.Load(Path.Combine(PatchDir, file));
        float ceiling = patch.Effects.Where(e => e.Type is "limit" or "normalize").Select(e => e.Amount!.Value).DefaultIfEmpty(1f).Min();
        for (int seed = 0; seed < 40; seed++)
        {
            var mutant = patch.Mutate(seed, 1f);
            AssertPlayable(mutant, ceiling);
            Assert.Equal(patch.Effects.Where(e => e.Type is "limit" or "normalize").Select(e => e.Amount),
                mutant.Effects.Where(e => e.Type is "limit" or "normalize").Select(e => e.Amount));
        }
    }

    [Fact]
    public void Mutation_is_deterministic_and_seeded()
    {
        var patch = Patch.Load(Path.Combine(PatchDir, "zap.json"));
        Assert.Equal(patch.Mutate(7).ToJson(), patch.Mutate(7).ToJson());
        Assert.NotEqual(patch.Mutate(7).ToJson(), patch.Mutate(8).ToJson());
        Assert.NotEqual(patch.Mutate(7, 0.1f).ToJson(), patch.Mutate(7, 0.5f).ToJson());
    }

    [Fact]
    public void Amount_zero_is_a_copy_and_bad_amounts_throw()
    {
        var patch = Patch.Load(Path.Combine(PatchDir, "coin.json"));
        Assert.Equal(patch.ToJson(), patch.Mutate(5, 0f).ToJson());
        Assert.Throws<ArgumentOutOfRangeException>(() => patch.Mutate(1, 1.5f));
        Assert.Throws<ArgumentOutOfRangeException>(() => patch.Mutate(1, float.NaN));
    }

    [Fact]
    public void Small_amounts_stay_close()
    {
        var patch = Patch.Load(Path.Combine(PatchDir, "coin.json"));
        var near = patch.Mutate(11, 0.05f);
        float ratio = near.Layers[0].Pitch!.From / patch.Layers[0].Pitch!.From;
        Assert.InRange(ratio, MathF.Pow(2f, -0.05f) - 1e-4f, MathF.Pow(2f, 0.05f) + 1e-4f);
        Assert.Equal(patch.Layers.Select(l => l.Wave), near.Layers.Select(l => l.Wave).Take(patch.Layers.Count));
    }

    [Fact]
    public void A_long_chain_of_mutations_stays_playable()
    {
        var patch = Patch.Load(Path.Combine(PatchDir, "wind.json"));
        for (int step = 0; step < 60; step++)
        {
            patch = patch.Mutate(step, 1f);
            Assert.Empty(patch.Problems());
        }

        AssertPlayable(patch, 0.7f);
        Assert.All(patch.Effects.Where(e => e.Feedback is not null), e => Assert.True(e.Feedback < 1f));
    }

    [Fact]
    public void Every_kind_rolls_valid_audible_patches()
    {
        foreach (var kind in Enum.GetValues<PatchKind>())
        {
            for (int seed = 0; seed < 30; seed++)
            {
                var patch = Patch.Random(kind, seed);
                AssertPlayable(patch);
                Assert.True(Dsp.Peak(patch.Render().Samples) > 0.05f, $"{patch.Name} is nearly silent");
                Assert.Equal(patch.ToJson(), Patch.FromJson(patch.ToJson()).ToJson());
            }
        }
    }

    [Fact]
    public void Rolls_are_deterministic_and_vary()
    {
        Assert.Equal(Patch.Random(PatchKind.Laser, 4).ToJson(), Patch.Random(PatchKind.Laser, 4).ToJson());
        var distinct = Enumerable.Range(0, 10).Select(s => Patch.Random(PatchKind.Laser, s).ToJson()).Distinct().Count();
        Assert.Equal(10, distinct);
        Assert.Equal("coin-3", Patch.Random(PatchKind.Coin, 3).Name);
    }

    [Fact]
    public void Rolled_values_are_pinned()
    {
        // Guards the seeded generator: a change here changes every saved seed.
        var coin = Patch.Random(PatchKind.Coin, 1);
        Assert.Equal(PinnedCoinFrom, coin.Layers[0].Pitch!.From, 3);
    }

    private const float PinnedCoinFrom = 1297.2275f;
}
