namespace MiniSynth;

/// <summary>The kinds of sound <see cref="Patch.Random"/> can roll, after sfxr's buttons.</summary>
public enum PatchKind { Coin, Laser, Explosion, PowerUp, Hit, Jump, Blip }

public sealed partial record Patch
{
    // Mutation ranges. A mutated or rolled patch always passes Validate and renders finite samples.
    private const float MinHz = 20f, MaxHz = 12000f, MaxFilterHz = 18000f;
    private const float MinSeconds = 0.02f, MaxSeconds = 4f;
    private const float MaxFeedback = 0.92f;   // the reverb's combs ring forever at 1

    /// <summary>A new patch near this one, for "give me another like that". <paramref name="amount"/> runs from 0
    /// (an identical copy) to 1 (pitches move up to an octave, times and filters up to double or half). The waves,
    /// filters and effects stay the same kinds, and the patch's own limit and normalize
    /// steps keep their levels, except that a tonal wave may switch to another tonal wave. The same
    /// seed and amount always give the same patch, on any machine.</summary>
    public Patch Mutate(int seed, float amount = 0.25f)
    {
        if (amount is < 0f or > 1f || float.IsNaN(amount)) throw new ArgumentOutOfRangeException(nameof(amount), "amount runs from 0 to 1");
        Validate();
        if (amount == 0f) return this with { Layers = [.. Layers], Effects = [.. Effects] };

        var rng = new Rng(seed);
        float seconds = rng.Scale(Seconds, amount * 0.5f, MinSeconds, MaxSeconds);
        return this with
        {
            Name = Name.Length == 0 ? $"mutant-{seed}" : $"{Name}-{seed}",
            Seconds = seconds,
            Layers = Layers.Select(layer => MutateLayer(layer, seconds, amount, rng)).ToList(),
            Effects = Effects.Select(step => KeepsLevel(step) ? step : MutateStep(step, amount, rng)).ToList(),
        };
    }

    /// <summary>The patch's own limit and normalize steps set how loud it plays in a game, so mutation leaves them
    /// alone: a mutant is as loud as its parent at most.</summary>
    private static bool KeepsLevel(Step step) => step.Type is "limit" or "normalize";

    /// <summary>Roll a new patch of the given kind, the way sfxr's buttons do. The same kind and seed always give
    /// the same patch, on any machine.</summary>
    public static Patch Random(PatchKind kind, int seed)
    {
        var rng = new Rng(seed * 31 + (int)kind);
        var patch = kind switch
        {
            PatchKind.Coin => Coin(rng),
            PatchKind.Laser => Laser(rng),
            PatchKind.Explosion => Explosion(rng),
            PatchKind.PowerUp => PowerUp(rng),
            PatchKind.Hit => Hit(rng),
            PatchKind.Jump => Jump(rng),
            PatchKind.Blip => Blip(rng),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        patch = patch with { Name = $"{kind.ToString().ToLowerInvariant()}-{seed}" };
        patch.Validate();
        return patch;
    }

    private static readonly string[] Tonal = ["sine", "saw", "square", "softsquare", "triangle"];

    private static Layer MutateLayer(Layer layer, float patchSeconds, float amount, Rng rng)
    {
        string wave = layer.Wave;
        if (wave != "noise" && rng.Chance(amount * 0.15f)) wave = rng.Pick(Tonal);
        float start = Math.Clamp(rng.Scale(layer.Start, amount, 0f, patchSeconds), 0f, patchSeconds * 0.9f);
        float? shape = layer.Shape;
        if (shape is float s)
        {
            shape = wave is "saw" or "square" ? MathF.Round(rng.Scale(s, amount, 1f, 40f)) : rng.Scale(s, amount, 0.5f, 8f);
        }

        return layer with
        {
            Wave = wave,
            Gain = rng.Scale(layer.Gain, amount * 0.5f, 0.05f, 2f),
            Start = start,
            Seconds = rng.Scale(layer.Seconds, amount * 0.5f, 0.005f, MaxSeconds),
            Shape = shape,
            Detune = layer.Detune is float d ? 1f + rng.Scale(MathF.Max(d - 1f, 0.0005f), amount, 0.0005f, 0.05f) : null,
            Pitch = layer.Pitch is { } p ? MutatePitch(p, amount, rng) : null,
            Envelope = layer.Envelope is { } e ? MutateEnvelope(e, amount, rng) : null,
            Filters = layer.Filters.Select(step => MutateStep(step, amount, rng)).ToList(),
            Effects = layer.Effects.Select(step => MutateStep(step, amount, rng)).ToList(),
        };
    }

    private static Pitch MutatePitch(Pitch pitch, float amount, Rng rng) => pitch with
    {
        From = rng.Scale(pitch.From, amount, MinHz, MaxHz),
        To = rng.Scale(pitch.To, amount, MinHz, MaxHz),
        Tau = rng.Scale(pitch.Tau, amount, 0.002f, 2f),
        VibratoHz = rng.Scale(pitch.VibratoHz, amount, 0f, 30f),
        VibratoDepth = rng.Scale(pitch.VibratoDepth, amount, 0f, 200f),
    };

    private static Envelope MutateEnvelope(Envelope env, float amount, Rng rng) => env with
    {
        Attack = rng.Scale(env.Attack, amount, 0f, 1f),
        Decay = rng.Scale(env.Decay, amount, 0.003f, 3f),
        Release = rng.Scale(env.Release, amount, 0f, 1f),
    };

    private static Step MutateStep(Step step, float amount, Rng rng)
    {
        (float lo, float hi) level = step.Type == "gain" ? (0.05f, 4f) : (0.1f, 1f);
        return step with
        {
            Hz = rng.Scale(step.Hz, amount, MinHz, MaxFilterHz),
            From = rng.Scale(step.From, amount, MinHz, MaxFilterHz),
            To = rng.Scale(step.To, amount, MinHz, MaxFilterHz),
            Q = rng.Scale(step.Q, amount, 0.3f, 12f),
            Shape = rng.Scale(step.Shape, amount, 0.2f, 5f),
            Passes = rng.Step(step.Passes, amount, 1, 4),
            Drive = rng.Scale(step.Drive, amount, 0.3f, 10f),
            Bits = rng.Step(step.Bits, amount, 2, 16),
            Hold = rng.Step(step.Hold, amount, 1, 16),
            Amount = rng.Scale(step.Amount, amount * 0.5f, level.lo, level.hi),
            In = rng.Scale(step.In, amount, 0f, 0.5f),
            Out = rng.Scale(step.Out, amount, 0f, 1f),
            Tail = rng.Scale(step.Tail, amount, 0.02f, 3f),
            Wet = rng.Scale(step.Wet, amount, 0f, 1f),
            Room = rng.Scale(step.Room, amount, 0.2f, 3f),
            Feedback = rng.Scale(step.Feedback, amount * 0.25f, 0.05f, MaxFeedback),
        };
    }

    private static readonly List<Step> Finish = [new() { Type = "fade" }, new() { Type = "limit", Amount = 0.9f }];

    private static Patch Coin(Rng rng)
    {
        float first = rng.Range(600f, 1400f), gap = rng.Range(0.04f, 0.09f);
        float ratio = rng.Pick([1.335f, 1.26f, 1.5f, 2f]);
        float shape = MathF.Round(rng.Range(5f, 14f));
        return new Patch
        {
            Seconds = gap + rng.Range(0.15f, 0.4f),
            Layers =
            [
                new() { Wave = "square", Shape = shape, Gain = 0.5f, Seconds = gap, Pitch = new() { From = first }, Envelope = new() { Release = 0.01f } },
                new() { Wave = "square", Shape = shape, Gain = 0.5f, Start = gap, Pitch = new() { From = first * ratio }, Envelope = new() { Decay = rng.Range(0.05f, 0.15f) } },
            ],
            Effects = [.. Finish],
        };
    }

    private static Patch Laser(Rng rng)
    {
        float from = rng.Range(500f, 2000f), seconds = rng.Range(0.15f, 0.4f);
        var layer = new Layer
        {
            Wave = rng.Pick(["saw", "square", "sine", "softsquare"]),
            Shape = null,
            Pitch = new()
            {
                From = from,
                To = from * rng.Range(0.08f, 0.4f),
                Tau = rng.Chance(0.6f) ? rng.Range(0.02f, 0.12f) : null,
                VibratoHz = rng.Chance(0.3f) ? rng.Range(10f, 25f) : 0f,
                VibratoDepth = 0f,
            },
            Envelope = new() { Attack = 0.001f, Decay = rng.Range(0.05f, 0.2f) },
            Filters = rng.Chance(0.5f) ? [new() { Type = "highpass", Hz = rng.Range(150f, 600f) }] : [],
        };
        if (layer.Pitch!.VibratoHz > 0f) layer = layer with { Pitch = layer.Pitch with { VibratoDepth = from * rng.Range(0.02f, 0.08f) } };
        return new Patch { Seconds = seconds, Layers = [layer], Effects = [.. Finish] };
    }

    private static Patch Explosion(Rng rng)
    {
        float seconds = rng.Range(0.5f, 1.4f);
        var layers = new List<Layer>
        {
            new()
            {
                Wave = "noise",
                Envelope = new() { Attack = 0.002f, Decay = rng.Range(0.15f, 0.6f) },
                Filters = [new() { Type = "sweep", From = rng.Range(1500f, 5000f), To = rng.Range(100f, 400f), Q = rng.Range(0.6f, 2f), Shape = rng.Range(0.3f, 0.8f) }],
            },
        };
        if (rng.Chance(0.7f))
        {
            layers.Add(new() { Wave = "sine", Gain = rng.Range(0.4f, 0.9f), Pitch = new() { From = rng.Range(80f, 160f), To = rng.Range(30f, 50f), Tau = rng.Range(0.05f, 0.2f) }, Envelope = new() { Decay = rng.Range(0.1f, 0.3f) } });
        }

        var effects = new List<Step> { new() { Type = "softclip", Drive = rng.Range(1.2f, 3f) } };
        if (rng.Chance(0.5f)) effects.Add(new() { Type = "reverb", Tail = rng.Range(0.2f, 0.8f), Wet = rng.Range(0.15f, 0.4f) });
        effects.AddRange(Finish);
        return new Patch { Seconds = seconds, Layers = layers, Effects = effects };
    }

    private static Patch PowerUp(Rng rng)
    {
        float from = rng.Range(200f, 500f);
        return new Patch
        {
            Seconds = rng.Range(0.3f, 0.7f),
            Layers =
            [
                new()
                {
                    Wave = rng.Pick(["square", "triangle", "saw"]),
                    Pitch = new() { From = from, To = from * rng.Range(2f, 4f), VibratoHz = rng.Chance(0.5f) ? rng.Range(8f, 20f) : 0f, VibratoDepth = from * 0.05f },
                    Envelope = new() { Attack = 0.005f, Release = rng.Range(0.05f, 0.15f) },
                    Filters = [new() { Type = "lowpass", Hz = rng.Range(4000f, 9000f) }],
                },
            ],
            Effects = [.. Finish],
        };
    }

    private static Patch Hit(Rng rng)
    {
        float seconds = rng.Range(0.08f, 0.25f);
        var effects = new List<Step>();
        if (rng.Chance(0.4f)) effects.Add(new() { Type = "bitcrush", Bits = (int)rng.Range(4f, 9f), Hold = (int)rng.Range(1f, 4f) });
        effects.AddRange(Finish);
        return new Patch
        {
            Seconds = seconds,
            Layers =
            [
                new() { Wave = "noise", Gain = rng.Range(0.4f, 0.8f), Envelope = new() { Decay = rng.Range(0.02f, 0.06f) }, Filters = [new() { Type = "lowpass", Hz = rng.Range(2000f, 6000f) }] },
                new() { Wave = "square", Gain = rng.Range(0.3f, 0.6f), Pitch = new() { From = rng.Range(200f, 500f), To = rng.Range(50f, 120f), Tau = rng.Range(0.02f, 0.06f) }, Envelope = new() { Decay = rng.Range(0.03f, 0.08f) } },
            ],
            Effects = effects,
        };
    }

    private static Patch Jump(Rng rng)
    {
        float from = rng.Range(150f, 350f);
        return new Patch
        {
            Seconds = rng.Range(0.15f, 0.3f),
            Layers =
            [
                new() { Wave = "square", Shape = MathF.Round(rng.Range(6f, 14f)), Pitch = new() { From = from, To = from * rng.Range(1.6f, 3f) }, Envelope = new() { Attack = 0.002f, Decay = rng.Range(0.08f, 0.2f) }, Filters = [new() { Type = "lowpass", Hz = rng.Range(3000f, 8000f) }] },
            ],
            Effects = [.. Finish],
        };
    }

    private static Patch Blip(Rng rng) => new()
    {
        Seconds = rng.Range(0.04f, 0.12f),
        Layers = [new() { Wave = rng.Pick(["square", "sine", "triangle"]), Pitch = new() { From = rng.Range(400f, 1500f) }, Envelope = new() { Release = 0.02f } }],
        Effects = [.. Finish],
    };

    /// <summary>SplitMix64, so a seed gives the same numbers on every machine and .NET version.</summary>
    private sealed class Rng(int seed)
    {
        private ulong _state = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL + 0x632BE59BD9B4E019UL;

        private ulong Next()
        {
            ulong z = _state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public float Float() => (Next() >> 40) / (float)(1 << 24);
        public float Range(float lo, float hi) => lo + (hi - lo) * Float();
        public bool Chance(float p) => Float() < p;
        public T Pick<T>(T[] items) => items[(int)(Next() % (ulong)items.Length)];

        /// <summary>Multiply by up to 2^±<paramref name="octaves"/>, then clamp.</summary>
        public float Scale(float value, float octaves, float lo, float hi)
            => Math.Clamp(value * MathF.Pow(2f, Range(-octaves, octaves)), lo, hi);

        public float? Scale(float? value, float octaves, float lo, float hi)
            => value is float v ? Scale(v, octaves, lo, hi) : null;

        public int? Step(int? value, float amount, int lo, int hi)
            => value is int v ? Math.Clamp(v + (int)MathF.Round(Range(-amount, amount) * 3f), lo, hi) : null;
    }
}
