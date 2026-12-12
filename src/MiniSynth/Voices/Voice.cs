namespace MiniSynth.Voices;

/// <summary>A sound that is playing. Keep it to change volume, pitch or pan while it plays, or to stop it.
/// Its setters are safe to call from the game thread while the mixer runs on the audio thread; each change
/// glides over a few milliseconds so it doesn't click.</summary>
public sealed class Voice
{
    private float _volume;
    private float _pitch;
    private float _pan;
    private float _stopFade = -1f;
    private volatile bool _finished;

    // Audio-thread state.
    internal readonly IVoiceSource Source;
    internal int DelayFrames;
    internal float Gain;
    internal float CurrentPitch;
    internal float CurrentPan;
    internal float FadeStep;
    internal bool Stopping;

    internal Voice(long id, IVoiceSource source, Bus bus, float volume, float pitch, float pan, bool loops, int delayFrames)
    {
        Id = id;
        Source = source;
        Bus = bus;
        Loops = loops;
        _volume = Mixer.Clean(volume, 0f, 4f, 1f);
        _pitch = Mixer.Clean(pitch, Mixer.MinPitch, Mixer.MaxPitch, 1f);
        _pan = Mixer.Clean(pan, -1f, 1f, 0f);
        Gain = _volume;
        CurrentPitch = _pitch;
        CurrentPan = _pan;
        DelayFrames = delayFrames;
    }

    /// <summary>Order of play: a higher id started later.</summary>
    public long Id { get; }

    public Bus Bus { get; }

    public bool Loops { get; }

    /// <summary>False once the sound has ended or finished fading out.</summary>
    public bool IsPlaying => !_finished;

    public float Volume
    {
        get => Volatile.Read(ref _volume);
        set => Volatile.Write(ref _volume, Mixer.Clean(value, 0f, 4f, Volume));
    }

    /// <summary>Playback rate: 1 is as rendered, 2 an octave up, 0.5 an octave down.</summary>
    public float Pitch
    {
        get => Volatile.Read(ref _pitch);
        set => Volatile.Write(ref _pitch, Mixer.Clean(value, Mixer.MinPitch, Mixer.MaxPitch, Pitch));
    }

    /// <summary>Pitch in semitones from as rendered; 12 is an octave up.</summary>
    public float Semitones
    {
        get => 12f * MathF.Log2(Pitch);
        set => Pitch = MathF.Pow(2f, value / 12f);
    }

    /// <summary>-1 is hard left, 1 hard right. Ignored by a mono mixer.</summary>
    public float Pan
    {
        get => Volatile.Read(ref _pan);
        set => Volatile.Write(ref _pan, Mixer.Clean(value, -1f, 1f, Pan));
    }

    /// <summary>Fade out over <paramref name="fadeSeconds"/> and end. A later call can shorten the fade but not
    /// lengthen it.</summary>
    public void Stop(float fadeSeconds = 0.01f)
    {
        float fade = float.IsFinite(fadeSeconds) ? MathF.Max(0f, fadeSeconds) : 0f;
        float seen = Volatile.Read(ref _stopFade);
        while (seen < 0f || fade < seen)
        {
            float was = Interlocked.CompareExchange(ref _stopFade, fade, seen);
            if (was == seen) return;
            seen = was;
        }
    }

    internal float RequestedStop => Volatile.Read(ref _stopFade);

    internal void Finish() => _finished = true;
}
