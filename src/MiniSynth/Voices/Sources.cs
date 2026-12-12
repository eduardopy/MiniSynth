namespace MiniSynth.Voices;

/// <summary>Something a voice can play. The mixer calls <see cref="Render"/> on its audio thread, one block at a
/// time, with the playback rate for every sample of the block (1 is normal speed, 2 an octave up).</summary>
public interface IVoiceSource
{
    /// <summary>Write mono samples into <paramref name="destination"/>. <paramref name="pitch"/> has one rate per
    /// sample. Return how many samples were written; fewer than the destination length means the source has
    /// finished and the voice ends.</summary>
    int Render(Span<float> destination, ReadOnlySpan<float> pitch, int sampleRate);
}

/// <summary>Plays a rendered buffer, resampled with linear interpolation so pitch can change while it plays.
/// A buffer at another sample rate plays at its own speed.</summary>
public sealed class SampleSource : IVoiceSource
{
    private readonly float[] _samples;
    private readonly int _sourceRate;
    private readonly bool _loop;
    private readonly double _loopStart;
    private readonly double _loopEnd;
    private double _position;

    /// <param name="loop">Repeat until stopped.</param>
    /// <param name="loopStart">Where a loop jumps back to, in seconds. The part before it plays once, as an intro.</param>
    /// <param name="loopEnd">Where a loop jumps back from, in seconds; defaults to the end of the buffer.</param>
    public SampleSource(Sound sound, bool loop = false, float loopStart = 0f, float? loopEnd = null)
        : this(sound.Samples, sound.SampleRate, loop, loopStart, loopEnd)
    {
    }

    public SampleSource(float[] samples, int sampleRate, bool loop = false, float loopStart = 0f, float? loopEnd = null)
    {
        _samples = samples;
        _sourceRate = sampleRate;
        _loop = loop && samples.Length > 1;
        if (!_loop)
        {
            _loopEnd = samples.Length;
            return;
        }

        _loopEnd = loopEnd is float e ? Math.Clamp(Math.Round(e * (double)sampleRate), 1, samples.Length) : samples.Length;   // loop points land on whole samples
        _loopStart = Math.Clamp(Math.Round(loopStart * (double)sampleRate), 0, _loopEnd - 1);
    }

    public int Render(Span<float> destination, ReadOnlySpan<float> pitch, int sampleRate)
    {
        double rateRatio = _sourceRate / (double)sampleRate;
        double end = _loop ? _loopEnd : _samples.Length;
        for (int i = 0; i < destination.Length; i++)
        {
            if (_position >= end)
            {
                if (!_loop) return i;
                _position = _loopStart + (_position - _loopEnd) % (_loopEnd - _loopStart);
            }

            int index = (int)_position;
            float frac = (float)(_position - index);
            float a = _samples[index];
            float b = index + 1 < end ? _samples[index + 1] : _loop ? _samples[(int)_loopStart] : 0f;
            destination[i] = a + (b - a) * frac;
            _position += pitch[i] * rateRatio;
        }

        return destination.Length;
    }
}

/// <summary>An endless oscillator for sounds that follow the game, like an engine hum whose pitch tracks the
/// throttle. Change <see cref="Frequency"/> from any thread; the voice's pitch multiplies it.</summary>
public sealed class OscillatorSource : IVoiceSource
{
    private readonly Func<float, float> _wave;
    private float _frequency;
    private float _phase;

    /// <param name="wave">A wave of phase in radians, such as <c>Osc.Sine</c> or <c>p =&gt; Osc.SawBL(p, 12)</c>.</param>
    public OscillatorSource(Func<float, float> wave, float frequency)
    {
        _wave = wave;
        _frequency = frequency;
    }

    public float Frequency
    {
        get => Volatile.Read(ref _frequency);
        set => Volatile.Write(ref _frequency, float.IsFinite(value) ? MathF.Max(0f, value) : 0f);
    }

    public int Render(Span<float> destination, ReadOnlySpan<float> pitch, int sampleRate)
    {
        float hz = Frequency;
        for (int i = 0; i < destination.Length; i++)
        {
            destination[i] = _wave(_phase);
            _phase += MathF.Tau * hz * pitch[i] / sampleRate;
            if (_phase > MathF.Tau * 1024f) _phase -= MathF.Tau * 1024f;   // keep float precision over long runs
        }

        return destination.Length;
    }
}
