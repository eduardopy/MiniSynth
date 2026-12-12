namespace MiniSynth;

/// <summary>Oscillators. Phase-based waves take an accumulated phase in radians (see <see cref="Phase"/>), so a
/// sweeping pitch stays continuous; time-based helpers take seconds.</summary>
public static class Osc
{
    public static float Sine(float phase) => MathF.Sin(phase);

    /// <summary>Sine at a fixed frequency, from time in seconds.</summary>
    public static float Sine(float t, float frequency) => MathF.Sin(MathF.Tau * frequency * t);

    /// <summary>Band-limited saw: a sum of <paramref name="harmonics"/> harmonics. Richer than a naive ramp and
    /// without its worst aliasing. Build these, then carve them with a resonant filter.</summary>
    public static float SawBL(float phase, int harmonics)
    {
        float s = 0f;
        for (int k = 1; k <= harmonics; k++)
        {
            s += MathF.Sin(k * phase) / k;
        }

        return s * (2f / MathF.PI);
    }

    /// <summary>A rounded square: a sine pushed through tanh. Drive near 1 is soft, 3 and up is close to square.</summary>
    public static float SoftSquare(float phase, float drive) => MathF.Tanh(MathF.Sin(phase) * drive);

    /// <summary>Band-limited square (odd harmonics only).</summary>
    public static float SquareBL(float phase, int harmonics)
    {
        float s = 0f;
        for (int k = 1; k <= harmonics; k += 2)
        {
            s += MathF.Sin(k * phase) / k;
        }

        return s * (4f / MathF.PI);
    }

    public static float Triangle(float phase)
    {
        float x = phase / MathF.Tau;
        x -= MathF.Floor(x);
        return 4f * MathF.Abs(x - 0.5f) - 1f;
    }

    /// <summary>White noise in [-1, 1) from a hash of the float bits of <paramref name="t"/>. Offsetting t
    /// (t + seed * 0.37f) gives an independent stream. Hashing the bits, not an integer rebuilt from t, keeps
    /// every sample fresh instead of a patterned buzz.</summary>
    public static float Noise(float t)
    {
        uint x = BitConverter.SingleToUInt32Bits(t);
        return Hash(x);
    }

    /// <summary>White noise in [-1, 1) for sample <paramref name="index"/> of stream <paramref name="seed"/>.</summary>
    public static float Noise(int index, int seed) => Hash(unchecked((uint)index * 0x9E3779B1u ^ (uint)seed * 0x85EBCA77u));

    private static float Hash(uint x)
    {
        x ^= 0x9E3779B9u;
        x *= 0x85EBCA6Bu;
        x ^= x >> 13;
        x *= 0xC2B2AE35u;
        x ^= x >> 16;
        return (int)x * (1f / 2147483648f);
    }
}

/// <summary>An accumulated oscillator phase. Advance it once per sample by the current frequency, so pitch sweeps
/// stay smooth.</summary>
public struct Phase
{
    public float Value;

    public float Advance(float frequency, int sampleRate)
    {
        Value += MathF.Tau * frequency / sampleRate;
        return Value;
    }

    public static implicit operator float(Phase phase) => phase.Value;
}
