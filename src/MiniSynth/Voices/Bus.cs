namespace MiniSynth.Voices;

/// <summary>A volume control shared by a group of voices, such as effects, music or interface sounds, so a
/// settings slider can turn a whole group down at once. Changes glide over a few milliseconds instead of
/// clicking.</summary>
public sealed class Bus
{
    private float _volume;
    private bool _muted;
    private float _current;

    internal Bus(string name, float volume)
    {
        Name = name;
        _volume = Mixer.Clean(volume, 0f, 4f, 1f);
        _current = _volume;
    }

    public string Name { get; }

    public float Volume
    {
        get => Volatile.Read(ref _volume);
        set => Volatile.Write(ref _volume, Mixer.Clean(value, 0f, 4f, 1f));
    }

    public bool Muted
    {
        get => Volatile.Read(ref _muted);
        set => Volatile.Write(ref _muted, value);
    }

    /// <summary>Fill <paramref name="gains"/> with this bus's gain for each sample of the block. Audio thread only.</summary>
    internal void Ramp(Span<float> gains, float step)
    {
        float target = Muted ? 0f : Volume;
        float g = _current;
        for (int i = 0; i < gains.Length; i++)
        {
            g = Mixer.Slew(g, target, step);
            gains[i] = g;
        }

        _current = g;
    }
}
