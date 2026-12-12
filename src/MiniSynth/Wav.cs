using System.Buffers.Binary;

namespace MiniSynth;

/// <summary>16-bit PCM output, mono or interleaved stereo.</summary>
public static class Wav
{
    public static byte[] ToPcm16(float[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        ToPcm16(samples, bytes);
        return bytes;
    }

    /// <summary>Write 16-bit little-endian PCM into <paramref name="destination"/>, which needs two bytes per
    /// sample. Values are clamped to [-1, 1] and anything not finite becomes silence. This is the per-buffer step
    /// when streaming a <see cref="Voices.Mixer"/> into an engine.</summary>
    public static void ToPcm16(ReadOnlySpan<float> samples, Span<byte> destination)
    {
        if (destination.Length < samples.Length * 2)
        {
            throw new ArgumentException("destination needs two bytes per sample", nameof(destination));
        }

        for (int i = 0; i < samples.Length; i++)
        {
            float v = float.IsFinite(samples[i]) ? Math.Clamp(samples[i], -1f, 1f) : 0f;
            BinaryPrimitives.WriteInt16LittleEndian(destination[(i * 2)..], (short)MathF.Round(v * short.MaxValue));
        }
    }

    public static void Write(Stream stream, float[] samples, int sampleRate = Dsp.DefaultSampleRate)
        => Write(stream, samples, sampleRate, 1);

    /// <summary>Write a WAV file. For stereo, <paramref name="samples"/> is interleaved left, right.</summary>
    public static void Write(Stream stream, float[] samples, int sampleRate, int channels)
    {
        if (channels is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(channels), "1 or 2 channels");
        byte[] pcm = ToPcm16(samples);
        Span<byte> header = stackalloc byte[44];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 36 + pcm.Length);
        "WAVE"u8.CopyTo(header[8..]);
        "fmt "u8.CopyTo(header[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1);           // PCM
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], sampleRate * 2 * channels);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], (short)(2 * channels));
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], pcm.Length);
        stream.Write(header);
        stream.Write(pcm);
    }

    public static void Save(string path, float[] samples, int sampleRate = Dsp.DefaultSampleRate, int channels = 1)
    {
        using var file = File.Create(path);
        Write(file, samples, sampleRate, channels);
    }
}
