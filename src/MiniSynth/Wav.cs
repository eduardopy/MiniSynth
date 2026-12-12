using System.Buffers.Binary;

namespace MiniSynth;

/// <summary>Mono 16-bit PCM output.</summary>
public static class Wav
{
    public static byte[] ToPcm16(float[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            float v = float.IsFinite(samples[i]) ? Math.Clamp(samples[i], -1f, 1f) : 0f;
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), (short)MathF.Round(v * short.MaxValue));
        }

        return bytes;
    }

    public static void Write(Stream stream, float[] samples, int sampleRate = Dsp.DefaultSampleRate)
    {
        byte[] pcm = ToPcm16(samples);
        Span<byte> header = stackalloc byte[44];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 36 + pcm.Length);
        "WAVE"u8.CopyTo(header[8..]);
        "fmt "u8.CopyTo(header[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1);           // PCM
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], 1);           // mono
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], pcm.Length);
        stream.Write(header);
        stream.Write(pcm);
    }

    public static void Save(string path, float[] samples, int sampleRate = Dsp.DefaultSampleRate)
    {
        using var file = File.Create(path);
        Write(file, samples, sampleRate);
    }
}
