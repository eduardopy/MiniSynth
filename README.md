# MiniSynth

A small C# library for making game sound effects in code. You build a sound from oscillators, envelopes and
filters, render it to a float buffer once, and play it through whatever audio API you use. No dependencies,
no sample files, and the same input always renders the same samples.

It came out of REDSHIFT, where every weapon, impact and control sound is synthesised at startup. The recipes
in `Sfx` are that game's sounds, and a test renders them against a copy of the game's original code to prove
the port is exact, bit for bit.

The sounds are a homage to FTL: Faster Than Light, which inspired them. The effects are synthesised from code,
the repository holds no audio from that game, and this project isn't affiliated with Subset Games.

## What's in it

| Type | What it does |
| --- | --- |
| `Osc` | Sine, band-limited saw and square, soft square, triangle, hashed white noise |
| `Phase` | An accumulated phase, so a sweeping pitch stays continuous |
| `Env` | Attack, exponential decay, pluck, linear sweep, exponential pitch drop, ADSR |
| `Dsp` | One-pole low-pass and high-pass, a resonant state-variable low-pass with a moving cutoff, tanh soft clip, bitcrush, limit, normalize, fade, mix, and a small Schroeder reverb |
| `Sound` | A buffer and its sample rate, with a fluent chain over `Dsp` |
| `Patch` | A sound described in JSON: layers, pitch paths, envelopes, filters, effects. `Patch.Random` rolls one, sfxr-style; `Mutate` makes another like it |
| `Sfx` | Ready-made sounds: laser, heavy laser, beam, ion, fire, flak, kinetic, missile, pike, hit, explosion |
| `Wav` | 16-bit PCM bytes and WAV files, mono or stereo |
| `Voices.Mixer` | Live playback: start, steer and stop voices from the game while the audio thread pulls samples |
| `Music.MusicPlayer` | Two-layer game music: a base loop and a layer that swells with intensity, crossfades between tracks, starts on the bar, stingers on the beat |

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

## Live playback

`Mixer` plays sounds while the game runs. The game thread starts voices and changes them; the audio thread
calls `Read` for the next block. Volume, pitch and pan changes glide over a few milliseconds, so nothing
clicks, and a stop fades out.

```csharp
using MiniSynth.Voices;

var mixer = new Mixer(sampleRate: 44100, channels: 2, maxVoices: 32);
var music = mixer.Bus("music", volume: 0.6f);       // buses for settings sliders

var shot = mixer.Play(Sfx.Laser(), pan: -0.3f, pitch: 1.05f);
var alarm = mixer.Play(alarmSound, loop: true, bus: music);
mixer.Play(Sfx.Kinetic(), delay: 0.12f);            // starts exactly 0.12 s later

// A hum that follows the throttle.
var engine = new OscillatorSource(p => Osc.SawBL(p, 10), 45f);
var hum = mixer.Play(engine, volume: 0.3f);
engine.Frequency = 45f + 40f * throttle;            // every frame

alarm.Stop(fadeSeconds: 0.3f);
music.Volume = settings.MusicVolume;
```

When more than `maxVoices` are playing, the oldest one-shot fades out to make room; loops go last.

With MonoGame or FNA, feed it through a `DynamicSoundEffectInstance`:

```csharp
const int Frames = 1024;                            // about 23 ms at 44.1 kHz
var floats = new float[Frames * 2];
var bytes = new byte[Frames * 2 * 2];
var stream = new DynamicSoundEffectInstance(44100, AudioChannels.Stereo);
stream.BufferNeeded += (_, _) =>
{
    while (stream.PendingBufferCount < 3)               // a little queued ahead covers a slow frame
    {
        mixer.Read(floats);
        Wav.ToPcm16(floats, bytes);
        stream.SubmitBuffer(bytes);
    }
};
stream.Play();
```

Three 1024-frame buffers is about 70 ms of latency; fewer is snappier but gaps sooner on a slow frame.
`mixer.Render(seconds)` renders offline in the same blocks, which is how the tests check it.

## Music

`MusicPlayer` plays game music the way REDSHIFT does. A track is a base loop plus an optional layer, kept
sample-locked. As intensity rises the layer comes in at the same playback position, so an explore loop blooms
into its combat version with no restart, and settles back when the fight ends.

```csharp
using MiniSynth.Music;

var music = new MusicPlayer(mixer);                  // plays on mixer.Bus("music")
var sector = new MusicTrack("sector-1", exploreLoop, combatStem, LayerMode.Additive, bpm: 110f);
var boss = new MusicTrack("boss", bossCalm, bossFull, LayerMode.Crossfade, bpm: 140f);

music.Play(sector);                                  // fades in over 1.2 s
music.SetIntensity(1f, seconds: 1.5f);               // a fight starts
music.Stinger(alarmHit, onBar: true);                // lands on the next bar line
music.Play(boss, fadeSeconds: 2f, onBar: true);      // the boss track comes in on the bar
music.SetIntensity(0f);                              // the fight ends
```

- **Additive:** the base stays full and the layer (a stem, like drums) fades in on top.
- **Crossfade:** the base hands over to the layer (a full alternate mix) with equal power.
- A layer of a different length is cut or padded to the base's length, so the two never drift.
- Starts on a bar and stingers on a beat are worked out on the audio thread from the music's own sample
  count, so they land on the exact sample whatever the frame rate.
- `Sound.ToLoop(seconds)` folds a note's tail back onto the start, for loops that wrap without a cut.

A track change fades the old track out linearly while the new one fades in, as REDSHIFT does. Two unrelated
pieces dip a little in loudness through the middle of that fade.

## Rolling and mutating

`Patch.Random` rolls a new patch, the way sfxr's buttons do. `Mutate` makes a variation of any patch, so you can
keep pressing "another like that" until one fits:

```csharp
var coin = Patch.Random(PatchKind.Coin, seed: 12);   // Coin, Laser, Explosion, PowerUp, Hit, Jump, Blip
var near = coin.Mutate(seed: 3, amount: 0.2f);        // 0 is a copy, 1 moves pitches up to an octave
File.WriteAllText("coin.json", near.ToJson());        // keep the one you like as data
```

Both are seeded and use their own generator, so a seed gives the same patch on every machine and .NET version.
Every result passes `Validate`. Mutation keeps the kinds of waves, filters and effects, nudges every number
within a safe range (the reverb's feedback stays below 0.92 so it can't ring forever), and leaves the patch's
own `limit` and `normalize` levels alone, so a mutant is never louder than its parent.

## Hearing everything

```sh
dotnet run --project samples/Preview -- out/ patches/
```

That writes a WAV for every recipe and every patch into `out/`, plus two scenes. `scene.wav` is three seconds
of the live mixer with a throttled engine hum, panned shots and an explosion. `music.wav` is twenty seconds of
the music player on two synthesised tracks: a fight swells in, a stinger lands on the bar, the second track
comes in on the bar, and it all fades out. `roll-<kind>.wav` plays five rolls of each kind, saved alongside as
`rolled/<kind>-<seed>.json`, and `mutants-<patch>.wav` plays each patch you named followed by five mutants of it.

## Limits

- Sounds are mono and rendered ahead of time; the mixer plays them live, in mono or stereo. The music
  player plays loops you've made; it isn't a sequencer or a tracker.
- The plain low-pass and high-pass are one-pole filters (6 dB per octave). Use `passes` to steepen them, or
  the resonant filter for a sharper cut.
- The resonant filter clamps its cutoff to a fifth of the sample rate to stay stable, so very high sweeps flatten out.
- Rendering is deterministic for the same runtime and CPU family. Bit-exact output across different CPUs
  isn't promised, because `MathF.Sin` and `MathF.Tanh` may differ in the last bit between platforms.

## History

Started in June 2026 as the sound engine for my own game, and rebuilt as a library in December.

## Building

```sh
dotnet test
```

Targets .NET 8. The tests cover the filters, the patch format, the WAV writer, the live mixer (including
playing from one thread while another reads, and identical output whatever the block size), the music
player (sample-locked layers, timed fades, bar and beat starts) and the bit-for-bit match with REDSHIFT's
original code.

## License

MIT. See [LICENSE](LICENSE).
