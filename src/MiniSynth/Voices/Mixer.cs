using System.Collections.Concurrent;

namespace MiniSynth.Voices;

/// <summary>A software mixer for live game audio. The game thread starts and steers voices; the audio thread
/// calls <see cref="Read"/> to pull the next block of samples and hands them to the engine (MonoGame's
/// <c>DynamicSoundEffectInstance</c>, NAudio, OpenAL, a WAV file). Output is mono or interleaved stereo floats.
/// Given the same calls between the same reads, it renders the same samples.</summary>
public sealed class Mixer
{
    internal const float MinPitch = 0.0625f;   // four octaves down
    internal const float MaxPitch = 16f;       // four octaves up
    private const float GlideSeconds = 0.005f; // how long a volume change takes to land
    private const float StealFadeSeconds = 0.005f;
    private const float PitchGlideSeconds = 0.01f; // time constant for pitch and pan moves

    private readonly ConcurrentQueue<Start> _starting = new();
    private readonly ConcurrentDictionary<long, Voice> _playing = new();
    private readonly List<Voice> _active = [];
    private readonly object _busLock = new();
    private Bus[] _buses;
    private long _nextId;

    // Audio-thread scratch, grown on demand.
    private float[] _mono = [];
    private float[] _pitch = [];
    private float[] _master = [];
    private readonly Dictionary<Bus, float[]> _busGains = [];

    public Mixer(int sampleRate = Dsp.DefaultSampleRate, int channels = 2, int maxVoices = 32)
    {
        if (sampleRate is < 8000 or > 192000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (channels is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(channels), "1 or 2 channels");
        if (maxVoices < 1) throw new ArgumentOutOfRangeException(nameof(maxVoices));
        SampleRate = sampleRate;
        Channels = channels;
        MaxVoices = maxVoices;
        Master = new Bus("master", 1f);
        Effects = new Bus("effects", 1f);
        _buses = [Effects];
    }

    public int SampleRate { get; }

    public int Channels { get; }

    /// <summary>When a new voice would pass this, the oldest one-shot is faded out to make room.</summary>
    public int MaxVoices { get; }

    /// <summary>The overall volume, after every bus.</summary>
    public Bus Master { get; }

    /// <summary>The bus voices use when none is given.</summary>
    public Bus Effects { get; }

    /// <summary>Voices started and not yet finished, including ones still waiting on a delay.</summary>
    public int PlayingCount => _playing.Count;

    /// <summary>The bus with this name, made on first use.</summary>
    public Bus Bus(string name, float volume = 1f)
    {
        lock (_busLock)
        {
            foreach (var bus in _buses)
            {
                if (bus.Name == name) return bus;
            }

            var made = new Bus(name, volume);
            _buses = [.. _buses, made];
            return made;
        }
    }

    /// <summary>Play a rendered sound.</summary>
    /// <param name="loop">Repeat until stopped; see <see cref="SampleSource"/> for a loop that skips an intro.</param>
    /// <param name="delay">Seconds to wait before it starts, counted in samples, so sounds can be lined up exactly.</param>
    public Voice Play(Sound sound, float volume = 1f, float pitch = 1f, float pan = 0f, bool loop = false, float delay = 0f, Bus? bus = null)
        => Play(new SampleSource(sound, loop), volume, pitch, pan, delay, bus, loop);

    /// <summary>Play any source, such as an <see cref="OscillatorSource"/> or your own.</summary>
    /// <param name="loops">Whether the source plays until stopped. Endless voices are the last to be stolen.</param>
    public Voice Play(IVoiceSource source, float volume = 1f, float pitch = 1f, float pan = 0f, float delay = 0f, Bus? bus = null, bool loops = true)
    {
        var voice = Create(source, volume, pitch, pan, loops, (int)(Clean(delay, 0f, 3600f, 0f) * SampleRate), bus);
        _starting.Enqueue(new Start([voice], null, 0));
        return voice;
    }

    /// <summary>Play a sound in time with <paramref name="anchor"/>: it starts on the next multiple of
    /// <paramref name="gridSeconds"/> in the anchor's own timeline, worked out on the audio thread so it lands
    /// on the exact sample. With a music loop as the anchor and one beat as the grid, a stinger lands on the beat.</summary>
    public Voice PlayAt(Sound sound, Voice anchor, double gridSeconds, float volume = 1f, float pitch = 1f, float pan = 0f, Bus? bus = null)
        => StartTogether([(new SampleSource(sound), volume, pitch, pan, false)], bus, anchor, gridSeconds)[0];

    /// <summary>Start several voices on the same sample, optionally on the next grid line of an anchor voice.
    /// They go to the audio thread as one unit, so a block can't fall between them.</summary>
    internal Voice[] StartTogether(IReadOnlyList<(IVoiceSource Source, float Volume, float Pitch, float Pan, bool Loops)> parts, Bus? bus, Voice? anchor, double gridSeconds)
    {
        var voices = new Voice[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            var (source, volume, pitch, pan, loops) = parts[i];
            voices[i] = Create(source, volume, pitch, pan, loops, 0, bus);
        }

        double grid = double.IsFinite(gridSeconds) ? Math.Max(0, gridSeconds) : 0;
        _starting.Enqueue(new Start(voices, anchor, (long)Math.Round(grid * SampleRate)));
        return voices;
    }

    private Voice Create(IVoiceSource source, float volume, float pitch, float pan, bool loops, int delayFrames, Bus? bus)
    {
        if (bus is not null && Array.IndexOf(_buses, bus) < 0)
        {
            throw new ArgumentException($"bus '{bus.Name}' belongs to another mixer; make it with Bus(name) on this one", nameof(bus));
        }

        var voice = new Voice(Interlocked.Increment(ref _nextId), source, bus ?? Effects, volume, pitch, pan, loops, delayFrames)
        {
            SampleRate = SampleRate,
        };
        _playing[voice.Id] = voice;
        return voice;
    }

    public void StopAll(float fadeSeconds = 0.01f)
    {
        foreach (var voice in _playing.Values) voice.Stop(fadeSeconds);
    }

    /// <summary>Fill <paramref name="output"/> with the next block: mono samples, or interleaved left and right.
    /// Call it from one thread only, usually the engine's audio callback.</summary>
    public void Read(Span<float> output)
    {
        if (output.Length % Channels != 0) throw new ArgumentException("output must hold whole frames", nameof(output));
        output.Clear();
        int frames = output.Length / Channels;
        if (frames == 0) return;
        Grow(frames);
        float glide = 1f / (GlideSeconds * SampleRate);
        Admit(glide);

        Master.Ramp(_master.AsSpan(0, frames), glide);
        foreach (var bus in _buses)
        {
            if (!_busGains.TryGetValue(bus, out var gains) || gains.Length < frames)
            {
                _busGains[bus] = gains = new float[_mono.Length];
            }

            bus.Ramp(gains.AsSpan(0, frames), glide);
        }

        float smooth = 1f - MathF.Exp(-1f / (PitchGlideSeconds * SampleRate));
        for (int v = _active.Count - 1; v >= 0; v--)
        {
            var voice = _active[v];
            if (!MixVoice(voice, output, frames, glide, smooth))
            {
                voice.Finish();
                _playing.TryRemove(voice.Id, out _);
                _active.RemoveAt(v);
            }
        }
    }

    /// <summary>Render the next <paramref name="seconds"/> offline, in the same blocks a game would pull.</summary>
    public float[] Render(float seconds, int blockFrames = 512)
    {
        var output = new float[Dsp.Samples(seconds, SampleRate) * Channels];
        for (int at = 0; at < output.Length; at += blockFrames * Channels)
        {
            Read(output.AsSpan(at, Math.Min(blockFrames * Channels, output.Length - at)));
        }

        return output;
    }

    private void Admit(float glide)
    {
        while (_starting.TryDequeue(out var start))
        {
            int delay = 0;
            if (start.Anchor is not null)
            {
                long played = start.Anchor.FramesPlayed;
                long wait = start.GridFrames <= 0 ? 0 : (start.GridFrames - played % start.GridFrames) % start.GridFrames;
                delay = (int)Math.Min(int.MaxValue, wait + start.Anchor.DelayFrames);
            }

            foreach (var voice in start.Voices)
            {
                int live = 0;
                foreach (var other in _active) if (!other.Stopping) live++;
                if (live >= MaxVoices) Steal();
                voice.DelayFrames += delay;
                voice.GlideStep = glide;
                _active.Add(voice);
            }
        }
    }

    /// <summary>Fade the oldest one-shot, or the oldest voice if every one loops.</summary>
    private void Steal()
    {
        Voice? victim = null;
        foreach (var voice in _active)
        {
            if (voice.Stopping) continue;
            if (victim is null || (victim.Loops && !voice.Loops)) victim = voice;
            if (!victim.Loops) break;   // _active is in start order
        }

        victim?.Stop(StealFadeSeconds);
        if (victim is not null) BeginStop(victim);
    }

    private void BeginStop(Voice voice)
    {
        if (voice.Stopping) return;
        float fade = voice.RequestedStop;
        voice.Stopping = true;
        voice.FadeStep = fade <= 0f ? float.MaxValue : MathF.Max(voice.Gain, 1e-6f) / (fade * SampleRate);
    }

    /// <summary>Add one voice into the block. Returns false when the voice has ended.</summary>
    private bool MixVoice(Voice voice, Span<float> output, int frames, float glide, float smooth)
    {
        if (!voice.Stopping && voice.RequestedStop >= 0f) BeginStop(voice);
        if (voice.Stopping && (voice.FadeStep == float.MaxValue || voice.DelayFrames > 0)) return false;   // a voice stopped before it began never sounds

        int start = Math.Min(voice.DelayFrames, frames);
        voice.DelayFrames -= start;
        if (start == frames) return true;

        int count = frames - start;
        float pitchTarget = voice.Pitch;
        float p = voice.CurrentPitch;
        for (int i = 0; i < count; i++)
        {
            p += (pitchTarget - p) * smooth;
            _pitch[i] = p;
        }

        voice.CurrentPitch = p;
        var mono = _mono.AsSpan(0, count);
        int made = voice.Source.Render(mono, _pitch.AsSpan(0, count), SampleRate);
        var busGains = _busGains[voice.Bus];
        long fade = voice.FadeRequest;
        if (fade != voice.SeenFade)
        {
            voice.SeenFade = fade;
            var (to, seconds) = Voice.Unpack(fade);
            voice.GlideStep = seconds <= 0f ? glide : MathF.Max(MathF.Abs(to - voice.Gain), 1e-6f) / (seconds * SampleRate);
        }

        float target = Voice.Unpack(voice.SeenFade).Volume, step = voice.GlideStep;
        float panTarget = voice.Pan;
        float pan = voice.CurrentPan, g = voice.Gain;
        bool stereo = Channels == 2;
        for (int i = 0; i < made; i++)
        {
            if (voice.Stopping)
            {
                target = 0f;
                step = voice.FadeStep;
            }

            g = Slew(g, target, step);
            int f = start + i;
            float s = mono[i] * g * busGains[f] * _master[f];
            if (!stereo)
            {
                output[f] += s;
                continue;
            }

            pan += (panTarget - pan) * smooth;
            float angle = (pan + 1f) * (MathF.PI / 4f);
            output[2 * f] += s * MathF.Cos(angle);
            output[2 * f + 1] += s * MathF.Sin(angle);
        }

        voice.Gain = g;
        voice.CurrentPan = pan;
        voice.FramesPlayed += made;
        if (made < count) return false;           // the source ran out
        return !(voice.Stopping && g <= 0f);       // the fade has landed
    }

    private void Grow(int frames)
    {
        if (_mono.Length >= frames) return;
        int size = Math.Max(frames, 256);
        _mono = new float[size];
        _pitch = new float[size];
        _master = new float[size];
        foreach (var bus in _busGains.Keys.ToList()) _busGains[bus] = new float[size];
    }

    private sealed record Start(Voice[] Voices, Voice? Anchor, long GridFrames);

    internal static float Slew(float value, float target, float step)
        => value < target ? MathF.Min(target, value + step) : MathF.Max(target, value - step);

    internal static float Clean(float value, float min, float max, float fallback)
        => float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}
