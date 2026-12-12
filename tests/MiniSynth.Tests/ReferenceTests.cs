using MiniSynth.Tests.Reference;
using Xunit;

namespace MiniSynth.Tests;

/// <summary>The recipes are ports of REDSHIFT's weapon sounds. These tests render both and require the same
/// samples, bit for bit, so the port can't drift from the sound the game shipped.</summary>
public class ReferenceTests
{
    public static TheoryData<string, int> Cases()
    {
        var data = new TheoryData<string, int>();
        foreach (string name in new[] { "laser", "laser-heavy", "beam", "ion", "fire", "flak", "kinetic", "missile", "pike", "hit" })
        {
            data.Add(name, 0);
            data.Add(name, 3);
        }

        data.Add("explosion", 0);
        return data;
    }

    private static float[] Original(string name, int v) => name switch
    {
        "laser" => RedshiftOriginal.LaserShot(false, v),
        "laser-heavy" => RedshiftOriginal.LaserShot(true, v),
        "beam" => RedshiftOriginal.BeamShot(v),
        "ion" => RedshiftOriginal.IonShot(v),
        "fire" => RedshiftOriginal.FireShot(v),
        "flak" => RedshiftOriginal.FlakShot(v),
        "kinetic" => RedshiftOriginal.KineticShot(v),
        "missile" => RedshiftOriginal.MissileShot(v),
        "pike" => RedshiftOriginal.PikeShot(v),
        "hit" => RedshiftOriginal.HullHit(v),
        "explosion" => RedshiftOriginal.Explosion(),
        _ => throw new ArgumentException(name),
    };

    private static Sound Port(string name, int v) => name switch
    {
        "hit" => Sfx.Hit(v),
        "explosion" => Sfx.Explosion(),
        _ => Sfx.All[name](v),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Port_matches_the_original_bit_for_bit(string name, int variant)
    {
        float[] expected = Original(name, variant);
        float[] actual = Port(name, variant).Samples;

        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            if (BitConverter.SingleToInt32Bits(expected[i]) != BitConverter.SingleToInt32Bits(actual[i]))
            {
                Assert.Fail($"{name} v{variant}: sample {i} is {actual[i]:R}, the original is {expected[i]:R}");
            }
        }
    }
}
