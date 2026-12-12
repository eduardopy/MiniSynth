# MiniSynth

A small C# library for making game sound effects in code. You build a sound from oscillators, envelopes and
filters, render it to a float buffer once, and play it through whatever audio API you use. No dependencies,
no sample files, and the same input always renders the same samples.

It came out of REDSHIFT, where every weapon, impact and control sound is synthesised at startup. The recipes
in `Sfx` are that game's sounds, and a test renders them against a copy of the game's original code to prove
the port is exact, bit for bit.

## What's in it

| Type | What it does |
| --- | --- |
| `Osc` | Sine, band-limited saw and square, soft square, triangle, hashed white noise |
| `Phase` | An accumulated phase, so a sweeping pitch stays continuous |
| `Env` | Attack, exponential decay, pluck, linear sweep, exponential pitch drop, ADSR |
| `Dsp` | One-pole low-pass and high-pass, a resonant state-variable low-pass with a moving cutoff, tanh soft clip, bitcrush, limit, normalize, fade, mix, and a small Schroeder reverb |
| `Sound` | A buffer and its sample rate, with a fluent chain over `Dsp` |
| `Patch` | A sound described in JSON: layers, pitch paths, envelopes, filters, effects |
| `Sfx` | Ready-made sounds: laser, heavy laser, beam, ion, fire, flak, kinetic, missile, pike, hit, explosion |
| `Wav` | 16-bit PCM bytes and mono WAV files |

## In code

```csharp
using MiniSynth;

// A falling zap: a detuned saw pair through a plunging resonant filter.
var a = new Phase();
var b = new Phase();
var zap = Sound.Render(0.25f, (i, t) =>
    {
        float hz = Env.Drop(t, from: 2200f, to: 300f, tau: 0.02f);
        return 0.5f * Osc.SawBL(a.Advance(hz, 44100), 12)
             + 0.5f * Osc.SawBL(b.Advance(hz * 1.007f, 44100), 12);
    })
    .SweepResonant(7800f, 1400f, q: 3.2f, shape: 0.4f)
    .Shape(t => Env.Decay(t, 0.06f))
    .SoftClip(1.6f)
    .Reverb(0.12f, 0.2f)
    .Limit(0.95f);

zap.SaveWav("zap.wav");

// Or take one of the ready-made sounds. The number varies the noise between takes.
var shot = Sfx.Laser(variant: 2);
```

## As data

A patch is a list of layers mixed together, then run through the patch's own effects. Unknown wave, filter
and effect names are errors, so a typo can't silently mute a layer.

```json
{
  "name": "coin",
  "seconds": 0.35,
  "layers": [
    { "wave": "square", "shape": 9, "gain": 0.5, "seconds": 0.07, "pitch": { "from": 988 } },
    { "wave": "square", "shape": 9, "gain": 0.5, "start": 0.07, "pitch": { "from": 1319 },
      "envelope": { "decay": 0.09 }, "filters": [ { "type": "lowpass", "hz": 7000 } ] }
  ],
  "effects": [ { "type": "fade" }, { "type": "limit", "amount": 0.9 } ]
}
```

```csharp
var coin = Patch.Load("patches/coin.json").Render(seed: 0);
```

**Layer:** `wave` (`sine`, `saw`, `square`, `softsquare`, `triangle`, `noise`), `gain`, `start` and `seconds`
in seconds, `pitch`, `shape` (harmonics for saw and square, drive for softsquare), `detune` (a second voice at
this pitch ratio), `envelope`, `filters`, `effects`.

**Pitch:** `from`, optional `to`. With `tau` the pitch drops exponentially toward `to`; without it, it moves
in a straight line across the layer. `vibratoHz` and `vibratoDepth` (in Hz) ride on top.

**Envelope:** `attack` seconds, then exponential `decay` (a time constant), and a linear `release` over the
layer's last seconds.

**Steps** (filters and effects use the same list):

| `type` | Settings |
| --- | --- |
| `lowpass`, `highpass` | `hz`, optional `passes` |
| `resonant` | `hz`, `q` |
| `sweep` | `from`, `to`, `q`, optional `shape` (the cutoff moves along t^shape) |
| `softclip` | `drive` |
| `bitcrush` | `bits`, optional `hold` |
| `gain`, `limit`, `normalize` | `amount` |
| `fade` | optional `in`, `out` in seconds |
| `reverb` | `tail`, `wet`, optional `room`, `feedback` |

`patches/` has six to start from: click, coin, jump, zap, power-up and wind.

## Playing it

The library stops at a float buffer, so it works with any engine. For MonoGame or FNA:

```csharp
var effect = new SoundEffect(sound.ToPcm16(), sound.SampleRate, AudioChannels.Mono);
effect.Play();
```

For anything that takes a WAV file or stream, use `sound.SaveWav(path)` or `Wav.Write(stream, sound.Samples, sound.SampleRate)`.

## Hearing everything

```sh
dotnet run --project samples/Preview -- out/ patches/
```

That writes a WAV for every recipe and every patch into `out/`.

## Limits

- Mono only, and rendered ahead of time. It isn't a real-time synth or a music sequencer.
- The plain low-pass and high-pass are one-pole filters (6 dB per octave). Use `passes` to steepen them, or
  the resonant filter for a sharper cut.
- The resonant filter clamps its cutoff to a fifth of the sample rate to stay stable, so very high sweeps flatten out.
- Rendering is deterministic for the same runtime and CPU family. Bit-exact output across different CPUs
  isn't promised, because `MathF.Sin` and `MathF.Tanh` may differ in the last bit between platforms.

## Building

```sh
dotnet test
```

Targets .NET 8. The tests cover the filters, the patch format, the WAV writer and the bit-for-bit match with
REDSHIFT's original code.
