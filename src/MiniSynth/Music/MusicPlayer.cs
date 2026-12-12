using MiniSynth.Voices;

namespace MiniSynth.Music;

/// <summary>Plays one <see cref="MusicTrack"/> at a time on a <see cref="Mixer"/>, the way REDSHIFT plays its
/// music: the base loop runs continuously, the layer swells in and out with <see cref="Intensity"/> at the same
/// playback position, and a new track crossfades over the old one. Call it from the game thread; every fade and
/// start is counted in samples on the audio thread, so nothing depends on the frame rate.</summary>
public sealed class MusicPlayer
{
    public const float DefaultFadeSeconds = 1.2f;

    private readonly Mixer _mixer;
    private Voice? _base;
    private Voice? _layer;

    public MusicPlayer(Mixer mixer, Bus? bus = null)
    {
        _mixer = mixer;
        Bus = bus ?? mixer.Bus("music");
    }

    /// <summary>The bus the music plays on; its volume is the music slider.</summary>
    public Bus Bus { get; }

    public MusicTrack? Current { get; private set; }

    /// <summary>0 is calm (base only), 1 is full (the layer all the way in).</summary>
    public float Intensity { get; private set; }

    /// <summary>Seconds into the current loop, as of the last mixer block.</summary>
    public double Position => _base is null || Current is null ? 0 : _base.Position % Current.LoopSeconds;

    /// <summary>Switch to <paramref name="track"/>, crossfading over <paramref name="fadeSeconds"/>. Playing the
    /// track that is already playing does nothing. With <paramref name="onBar"/> and a current track that has a
    /// tempo, the new track comes in on the current track's next bar line, and the old one fades out by then.</summary>
    public void Play(MusicTrack track, float fadeSeconds = DefaultFadeSeconds, bool onBar = false)
    {
        if (ReferenceEquals(track, Current) && _base is { IsPlaying: true }) return;
        if (track.Base.SampleRate != _mixer.SampleRate)
        {
            // Playback would still work (sources resample), but layers and grids are counted in the track's samples.
            throw new ArgumentException($"track '{track.Name}' is {track.Base.SampleRate} Hz; the mixer runs at {_mixer.SampleRate} Hz", nameof(track));
        }

        var old = (_base, _layer, Current);
        Voice? anchor = null;
        double grid = 0;
        double wait = 0;
        if (onBar && old.Current is { BarSeconds: > 0 } playing && old._base is { IsPlaying: true } oldBase)
        {
            anchor = oldBase;
            grid = playing.BarSeconds;
            wait = grid - oldBase.Position % grid;   // an estimate here; the audio thread works out the exact sample
        }

        var (baseGain, layerGain) = track.Gains(Intensity);
        var parts = new List<(IVoiceSource, float, float, float, bool)> { (new SampleSource(track.Base, loop: true), 0f, 1f, 0f, true) };
        if (track.Layer is not null) parts.Add((new SampleSource(track.Layer, loop: true), 0f, 1f, 0f, true));
        var voices = _mixer.StartTogether(parts, Bus, anchor, grid);

        float fade = MathF.Max(0f, fadeSeconds);
        voices[0].FadeTo(baseGain, fade);
        if (voices.Length > 1) voices[1].FadeTo(layerGain, fade);

        float outFade = (float)wait + fade;
        old._base?.Stop(outFade);
        old._layer?.Stop(outFade);
        _base = voices[0];
        _layer = voices.Length > 1 ? voices[1] : null;
        Current = track;
    }

    /// <summary>Move the layer toward <paramref name="intensity"/> over <paramref name="seconds"/>.</summary>
    public void SetIntensity(float intensity, float seconds = DefaultFadeSeconds)
    {
        Intensity = float.IsFinite(intensity) ? Math.Clamp(intensity, 0f, 1f) : Intensity;
        if (Current is null || _base is null) return;
        var (baseGain, layerGain) = Current.Gains(Intensity);
        _base.FadeTo(baseGain, seconds);
        _layer?.FadeTo(layerGain, seconds);
    }

    /// <summary>Play a one-shot in time with the music: on the next beat, or the next bar with
    /// <paramref name="onBar"/>. With no track or no tempo it plays at once.</summary>
    public Voice Stinger(Sound sound, bool onBar = false, float volume = 1f)
    {
        double grid = Current is null ? 0 : onBar ? Current.BarSeconds : Current.BeatSeconds;
        return _base is { IsPlaying: true } anchor && grid > 0
            ? _mixer.PlayAt(sound, anchor, grid, volume, bus: Bus)
            : _mixer.Play(sound, volume, bus: Bus);
    }

    public void Stop(float fadeSeconds = DefaultFadeSeconds)
    {
        _base?.Stop(fadeSeconds);
        _layer?.Stop(fadeSeconds);
        _base = null;
        _layer = null;
        Current = null;
    }
}
