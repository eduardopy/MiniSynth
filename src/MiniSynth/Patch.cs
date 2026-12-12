using System.Text.Json;
using System.Text.Json.Serialization;

namespace MiniSynth;

/// <summary>A sound described as data: layers of oscillators, each with a pitch path, an envelope, filters and
/// effects, mixed and then run through the patch's own effects. Patches load from JSON, so a designer can tune
/// a sound without touching code.</summary>
public sealed partial record Patch
{
    public string Name { get; init; } = "";
    public float Seconds { get; init; }
    public List<Layer> Layers { get; init; } = [];
    public List<Step> Effects { get; init; } = [];

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
    };

    public static Patch FromJson(string json)
    {
        Patch patch;
        try
        {
            patch = JsonSerializer.Deserialize<Patch>(json, Json) ?? throw new PatchException("the patch is empty");
        }
        catch (JsonException exc)
        {
            throw new PatchException($"not a valid patch: {exc.Message}", exc);
        }

        patch.Validate();
        return patch;
    }

    public static Patch Load(string path) => FromJson(File.ReadAllText(path));

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Every problem with the patch, or none. Unknown wave, filter and effect names are errors here, so a
    /// typo can't silently mute a layer.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (Seconds <= 0f) problems.Add("seconds must be above 0");
        if (Layers.Count == 0) problems.Add("a patch needs at least one layer");
        for (int i = 0; i < Layers.Count; i++)
        {
            Layers[i].Check($"layers[{i}]", problems);
        }

        for (int i = 0; i < Effects.Count; i++)
        {
            Effects[i].Check($"effects[{i}]", problems);
        }

        return problems;
    }

    public void Validate()
    {
        var problems = Problems();
        if (problems.Count > 0)
        {
            throw new PatchException($"patch '{Name}': " + string.Join("; ", problems));
        }
    }

    /// <summary>Render to a new sound. <paramref name="seed"/> changes the noise only, so one patch can give
    /// several takes of the same sound.</summary>
    public Sound Render(int seed = 0, int sampleRate = Dsp.DefaultSampleRate)
    {
        Validate();
        var mix = Sound.Silence(Seconds, sampleRate);
        for (int i = 0; i < Layers.Count; i++)
        {
            var layer = Layers[i];
            mix.Mix(layer.Render(Seconds, seed * 7919 + i * 104729, sampleRate), 1f, layer.Start);
        }

        foreach (var step in Effects)
        {
            step.Apply(mix);
        }

        return mix;
    }
}

public sealed record Layer
{
    public static readonly IReadOnlySet<string> Waves = new HashSet<string> { "sine", "saw", "square", "softsquare", "triangle", "noise" };

    public string Wave { get; init; } = "sine";
    public float Gain { get; init; } = 1f;
    /// <summary>Seconds into the patch where this layer begins.</summary>
    public float Start { get; init; }
    /// <summary>Length of this layer; defaults to the rest of the patch.</summary>
    public float? Seconds { get; init; }
    public Pitch? Pitch { get; init; }
    /// <summary>Harmonics for saw and square (default 12), drive for softsquare (default 1.5).</summary>
    public float? Shape { get; init; }
    /// <summary>A second voice at this pitch ratio (1.007 thickens a saw), mixed equally with the first.</summary>
    public float? Detune { get; init; }
    public Envelope? Envelope { get; init; }
    public List<Step> Filters { get; init; } = [];
    public List<Step> Effects { get; init; } = [];

    internal void Check(string where, List<string> problems)
    {
        if (!Waves.Contains(Wave)) problems.Add($"{where}.wave '{Wave}' is not one of {string.Join(", ", Waves)}");
        if (Wave != "noise" && Pitch is null) problems.Add($"{where} needs a pitch");
        if (Seconds is <= 0f) problems.Add($"{where}.seconds must be above 0");
        if (Start < 0f) problems.Add($"{where}.start can't be negative");
        Pitch?.Check($"{where}.pitch", problems);
        for (int i = 0; i < Filters.Count; i++) Filters[i].Check($"{where}.filters[{i}]", problems);
        for (int i = 0; i < Effects.Count; i++) Effects[i].Check($"{where}.effects[{i}]", problems);
    }

    internal Sound Render(float patchSeconds, int seed, int sampleRate)
    {
        float seconds = Seconds ?? MathF.Max(0f, patchSeconds - Start);
        var a = new Phase();
        var b = new Phase();
        float ratio = Detune ?? 0f;
        var sound = Sound.Render(seconds, (i, t) =>
        {
            float hz = Pitch?.At(t, seconds) ?? 0f;
            float v = Wave == "noise" ? Osc.Noise(i, seed) : Voice(a.Advance(hz, sampleRate));
            if (ratio > 0f && Wave != "noise")
            {
                v = 0.5f * v + 0.5f * Voice(b.Advance(hz * ratio, sampleRate));
            }

            return v * (Envelope?.At(t, seconds) ?? 1f) * Gain;
        }, sampleRate);

        foreach (var step in Filters) step.Apply(sound);
        foreach (var step in Effects) step.Apply(sound);
        return sound;
    }

    private float Voice(float phase) => Wave switch
    {
        "saw" => Osc.SawBL(phase, (int)(Shape ?? 12)),
        "square" => Osc.SquareBL(phase, (int)(Shape ?? 12)),
        "softsquare" => Osc.SoftSquare(phase, Shape ?? 1.5f),
        "triangle" => Osc.Triangle(phase),
        _ => Osc.Sine(phase),
    };
}

/// <summary>A pitch path in Hz. With <see cref="Tau"/>, pitch drops exponentially from <see cref="From"/> toward
/// <see cref="To"/>; without it, pitch moves linearly across the layer. Vibrato rides on top.</summary>
public sealed record Pitch
{
    public float From { get; init; }
    public float? To { get; init; }
    public float? Tau { get; init; }
    public float VibratoHz { get; init; }
    public float VibratoDepth { get; init; }

    internal void Check(string where, List<string> problems)
    {
        if (From <= 0f) problems.Add($"{where}.from must be above 0 Hz");
        if (To is <= 0f) problems.Add($"{where}.to must be above 0 Hz");
        if (Tau is <= 0f) problems.Add($"{where}.tau must be above 0");
    }

    internal float At(float t, float seconds)
    {
        float to = To ?? From;
        float hz = Tau is float tau ? Env.Drop(t, From, to, tau) : Env.Sweep(t, seconds, From, to);
        return VibratoDepth == 0f ? hz : hz + VibratoDepth * MathF.Sin(MathF.Tau * VibratoHz * t);
    }
}

/// <summary>Attack in seconds, then exponential decay with time constant <see cref="Decay"/>, and a linear
/// release over the last <see cref="Release"/> seconds of the layer.</summary>
public sealed record Envelope
{
    public float Attack { get; init; }
    public float? Decay { get; init; }
    public float Release { get; init; }

    internal float At(float t, float seconds)
    {
        float level = Env.Attack(t, Attack);
        if (Decay is float tau && t > Attack) level *= Env.Decay(t - Attack, tau);
        if (Release > 0f && t > seconds - Release) level *= MathF.Max(0f, (seconds - t) / Release);
        return level;
    }
}

/// <summary>One filter or effect. <see cref="Type"/> picks it; the other fields are its settings.</summary>
public sealed record Step
{
    public static readonly IReadOnlySet<string> Types = new HashSet<string>
    {
        "lowpass", "highpass", "resonant", "sweep", "softclip", "bitcrush", "gain", "limit", "normalize", "fade", "reverb",
    };

    public string Type { get; init; } = "";
    public float? Hz { get; init; }
    public float? From { get; init; }
    public float? To { get; init; }
    public float? Q { get; init; }
    public float? Shape { get; init; }
    public int? Passes { get; init; }
    public float? Drive { get; init; }
    public int? Bits { get; init; }
    public int? Hold { get; init; }
    public float? Amount { get; init; }
    public float? In { get; init; }
    public float? Out { get; init; }
    public float? Tail { get; init; }
    public float? Wet { get; init; }
    public float? Room { get; init; }
    public float? Feedback { get; init; }

    internal void Check(string where, List<string> problems)
    {
        void Need(string field, object? value)
        {
            if (value is null) problems.Add($"{where} ({Type}) needs {field}");
        }

        switch (Type)
        {
            case "lowpass" or "highpass": Need("hz", Hz); break;
            case "resonant": Need("hz", Hz); Need("q", Q); break;
            case "sweep": Need("from", From); Need("to", To); Need("q", Q); break;
            case "softclip": Need("drive", Drive); break;
            case "bitcrush":
                Need("bits", Bits);
                if (Bits is < 1 or > 24) problems.Add($"{where} bits must be 1 to 24");
                break;
            case "gain" or "limit" or "normalize": Need("amount", Amount); break;
            case "fade": break;
            case "reverb": Need("tail", Tail); Need("wet", Wet); break;
            default: problems.Add($"{where}.type '{Type}' is not one of {string.Join(", ", Types)}"); break;
        }
    }

    internal void Apply(Sound sound)
    {
        switch (Type)
        {
            case "lowpass": sound.LowPass(Hz!.Value, Passes ?? 1); break;
            case "highpass": sound.HighPass(Hz!.Value, Passes ?? 1); break;
            case "resonant": sound.Resonant(Hz!.Value, Q!.Value); break;
            case "sweep": sound.SweepResonant(From!.Value, To!.Value, Q!.Value, Shape ?? 1f); break;
            case "softclip": sound.SoftClip(Drive!.Value); break;
            case "bitcrush": sound.BitCrush(Bits!.Value, Hold ?? 1); break;
            case "gain": sound.Gain(Amount!.Value); break;
            case "limit": sound.Limit(Amount!.Value); break;
            case "normalize": sound.Normalize(Amount!.Value); break;
            case "fade": sound.Fade(In ?? 0.005f, Out ?? 0.01f); break;
            case "reverb": sound.Reverb(Tail!.Value, Wet!.Value, Room ?? 1f, Feedback ?? 0.8f); break;
        }
    }
}

public sealed class PatchException : Exception
{
    public PatchException(string message, Exception? inner = null) : base(message, inner) { }
}
