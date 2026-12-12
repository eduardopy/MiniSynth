namespace MiniSynth.Music;

/// <summary>How a track's layer joins its base loop as intensity rises.</summary>
public enum LayerMode
{
    /// <summary>The base stays at full volume and the layer (a stem, such as drums) fades in on top.</summary>
    Additive,

    /// <summary>The base fades out as the layer (a full alternate mix) fades in, with equal power, so the
    /// loudness holds through the middle.</summary>
    Crossfade,
}

/// <summary>One piece of music in two locked layers: a base loop and an optional layer that comes in with
/// intensity, such as an explore loop and its combat stem. The layer is cut or padded to the base's length so
/// the two stay sample-locked on every loop.</summary>
public sealed class MusicTrack
{
    /// <param name="bpm">Tempo, for starting tracks on a bar and stingers on a beat. 0 means no grid.</param>
    public MusicTrack(string name, Sound baseLoop, Sound? layer = null, LayerMode mode = LayerMode.Additive, float bpm = 0f, int beatsPerBar = 4)
    {
        if (baseLoop.Samples.Length == 0) throw new ArgumentException("the base loop is empty", nameof(baseLoop));
        if (layer is not null && layer.SampleRate != baseLoop.SampleRate)
        {
            throw new ArgumentException($"the layer is {layer.SampleRate} Hz and the base is {baseLoop.SampleRate} Hz", nameof(layer));
        }

        if (!float.IsFinite(bpm) || bpm < 0f) throw new ArgumentOutOfRangeException(nameof(bpm));
        if (beatsPerBar < 1) throw new ArgumentOutOfRangeException(nameof(beatsPerBar));

        Name = name;
        Base = baseLoop;
        Layer = layer is null ? null : FitTo(layer, baseLoop.Samples.Length);
        Mode = mode;
        Bpm = bpm;
        BeatsPerBar = beatsPerBar;
    }

    public string Name { get; }

    public Sound Base { get; }

    public Sound? Layer { get; }

    public LayerMode Mode { get; }

    public float Bpm { get; }

    public int BeatsPerBar { get; }

    public double LoopSeconds => Base.Samples.Length / (double)Base.SampleRate;

    public double BeatSeconds => Bpm > 0f ? 60.0 / Bpm : 0;

    public double BarSeconds => BeatSeconds * BeatsPerBar;

    /// <summary>Base and layer volumes for an intensity from 0 to 1.</summary>
    public (float Base, float Layer) Gains(float intensity)
    {
        float i = Math.Clamp(intensity, 0f, 1f);
        if (Layer is null) return (1f, 0f);
        return Mode == LayerMode.Additive
            ? (1f, i)
            : (MathF.Cos(i * MathF.PI / 2f), MathF.Sin(i * MathF.PI / 2f));
    }

    private static Sound FitTo(Sound layer, int length)
    {
        if (layer.Samples.Length == length) return layer;
        var fitted = new float[length];
        Array.Copy(layer.Samples, fitted, Math.Min(length, layer.Samples.Length));
        return new Sound(fitted, layer.SampleRate);
    }
}
