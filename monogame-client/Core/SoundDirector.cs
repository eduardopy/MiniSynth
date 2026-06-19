using Microsoft.Xna.Framework.Audio;

namespace LanternFlight.MonoGame.Core;

/// <summary>
/// Procedural audio: every cue is synthesized PCM at startup (the client ships zero
/// assets, sound included). Watches the simulation each frame and voices weapon fire,
/// impacts, the firing-solution alarm, pause ticks, jumps, and run outcomes.
/// Construction is fail-soft: with no audio device the game stays silent and alive.
/// </summary>
public sealed class SoundDirector
{
    private const int SampleRate = 44100;   // CD-rate: smoother highs, far less of the old 22k aliasing buzz

    private readonly SimulationHost _host;
    private readonly SoundEffect _click;
    private readonly SoundEffect _playerFire;
    private readonly SoundEffect _enemyFire;
    private readonly SoundEffect _impactEnemy;
    private readonly SoundEffect _impactShip;

    // Per-weapon-family voices, so each weapon sounds like itself. Laser (and any non-weapon
    // pulse) falls back to the generic _playerFire/_enemyFire pew above. Enemy fire reuses the
    // same timbres pitched down at the call site, so the bank stays small.
    private readonly SoundEffect _fireBeam;
    private readonly SoundEffect _fireIon;
    private readonly SoundEffect _fireFire;
    private readonly SoundEffect _fireFlak;
    private readonly SoundEffect _fireKinetic;
    private readonly SoundEffect _fireMissile;
    private readonly SoundEffect _firePike;
    private readonly SoundEffect _impactShield;
    private readonly SoundEffect _impactBoom;
    private readonly SoundEffect _impactIonHit;
    private readonly SoundEffect _impactFireHit;

    private readonly SoundEffect _lockAlarm;
    private readonly SoundEffect _pauseTick;
    private readonly SoundEffect _jump;
    private readonly SoundEffect _jumpPull;
    private readonly SoundEffect _salvage;
    private readonly SoundEffect _victory;
    private readonly SoundEffect _defeat;
    private readonly SoundEffect _heavySwitch;
    private readonly SoundEffect _retune;
    private readonly SoundEffect _hailSting;
    private readonly SoundEffect _teletype;
    private readonly SoundEffect _commSquawk;
    private readonly SoundEffect _crewWound;
    private readonly SoundEffect _crewDown;
    private readonly SoundEffect _o2Alarm;       // life-support warning when air runs low
    private readonly SoundEffect _buy;           // a store purchase confirm (cha-ching)
    private readonly SoundEffect _upgrade;       // a system refit / power-up
    private readonly SoundEffect _barkHuman;     // per-species voices on the crew comm chip
    private readonly SoundEffect _barkEngi;
    private readonly SoundEffect _barkMantis;
    private readonly SoundEffect _barkRock;
    private readonly SoundEffect _barkZoltan;

    // The bed: a low engine rumble under everything, its volume riding the state.
    // (The CRT whine was removed - an 8kHz tone just read as a piercing whine.)
    private readonly SoundEffectInstance? _engineHum;
    private bool _bedStarted;
    private float _engineVol;

    private int _lastPulseId;
    private GamePhase _previousPhase;
    private bool _previousPaused;
    private float _previousCharge;
    private int _previousBeaconIndex;
    private bool _previousFleeing;
    private int _previousIntruders;
    private bool _previousHail;
    private int _previousCommSerial;
    private int _previousScrap;
    private bool _previousLowO2;
    private int _livingCrew = -1;
    private HashSet<string> _lowCrew = new();

    private SoundDirector(SimulationHost host)
    {
        _host = host;
        _previousPhase = host.State.Phase;
        _previousBeaconIndex = host.State.BeaconIndex;
        _previousScrap = host.State.Ship?.Scrap ?? 0;

        _click = Synth(0.035f, t => Sine(t, 2100f) * Decay(t, 0.035f) * 0.5f);
        // The LASER = a Star Wars-style blaster, the way the original was a hammer struck on a guy-wire: a metal
        // tone whose pitch PLUNGES fast (the "dewww"), with an inharmonic partial for the twang, a crisp attack
        // tick, soft-clipped for body, then a short reverb tail for space. No sawtooth = no aliasing buzz.
        float[] blaster = RenderTone(0.17f,
            t => 180f + 1750f * MathF.Exp(-t / 0.013f),                                                  // the fast pitch plunge
            t => MathF.Exp(-t / 0.06f),                                                                  // snappy decay
            (ph, t) => MathF.Sin(ph) * 0.6f + MathF.Sin(ph * 2.01f) * 0.22f + MathF.Sin(ph * 3.0f) * 0.10f);  // 2.01x = metallic
        MixInto(blaster, Render(0.012f, t => Noise(t) * MathF.Exp(-t / 0.0022f)), 0, 0.55f);             // a crisp attack tick
        SoftClip(blaster, 1.7f);
        float[] blasterMix = Reverb(blaster, 0.16f, 0.30f, 1.0f);
        Limit(blasterMix, 0.95f);   // post-reverb peak was ~1.2 → tame it so the PCM clamp never flat-tops (clips) it
        _playerFire = ToEffect(blasterMix);

        // Enemy fire = the same trick pitched down + grittier, in a slightly bigger room.
        float[] enemyBlaster = RenderTone(0.19f,
            t => 130f + 1150f * MathF.Exp(-t / 0.017f),
            t => MathF.Exp(-t / 0.07f),
            (ph, t) => MathF.Sin(ph) * 0.55f + MathF.Sin(ph * 2.02f) * 0.2f + Noise(t) * 0.12f * MathF.Exp(-t / 0.02f));
        SoftClip(enemyBlaster, 1.55f);
        float[] enemyMix = Reverb(enemyBlaster, 0.18f, 0.32f, 1.15f);
        Limit(enemyMix, 0.95f);
        _enemyFire = ToEffect(enemyMix);
        _impactEnemy = Synth(0.09f, t => (Noise(t) * 0.55f + Sine(t, 190f) * 0.5f) * Decay(t, 0.09f));
        _impactShip = Synth(0.16f, t => (Noise(t) * 0.4f + Sine(t, 105f) * 0.75f) * Decay(t, 0.16f));

        // The weapon families. Beam = a sustained electric sear (two near-frequencies beating);
        // ion = a stuttering blue zap; fire = an incendiary whoosh; flak = a gravelly scatter of
        // pops; kinetic = a heavy down-thumping slug; missile = a launch whoosh (the boom is its
        // impact); pike = a thin high pierce. All categorically distinct - tune the mix by ear.
        // Beam = a sustained energy sear: a clean phase-accurate harmonic stack with a gentle vibrato for life
        // (no beating, no reverb-comb ringing — both made the old one buzz), with a faint airy shimmer on top.
        float[] beam = RenderTone(0.30f,
            t => 540f + 5f * MathF.Sin(t * 34f),
            t => Attack(t, 0.05f) * (0.7f + 0.3f * Decay(t, 0.30f)),
            (ph, t) => MathF.Sin(ph) * 0.42f + MathF.Sin(ph * 2f) * 0.13f + MathF.Sin(ph * 3f) * 0.06f);
        float[] beamShimmer = Render(0.30f, t => Noise(t));
        LowPass(beamShimmer, 3200f, 2);
        for (int i = 0; i < beam.Length; i++)
        {
            beam[i] += beamShimmer[i] * 0.05f * Decay(i / (float)SampleRate, 0.30f);
        }

        _fireBeam = ToEffect(beam);
        // Ion = an electric warble with a SOFT pulse (no hard stutter) in a distinct mid register.
        _fireIon = ToEffect(Reverb(RenderTone(0.22f,
            t => 760f + 300f * MathF.Sin(t * 90f),
            t => Decay(t, 0.22f) * (0.7f + 0.3f * MathF.Sin(t * 220f)),
            (ph, t) => MathF.Sin(ph) * 0.46f + MathF.Sin(ph * 2f) * 0.12f + Noise(t) * 0.08f), 0.12f, 0.20f, 0.8f));
        // Fire = an incendiary whoosh: LOW-PASSED noise (soft air, not harsh static) swelling over a warm body.
        float[] fire = Render(0.30f, t => Noise(t));
        LowPass(fire, 1900f, 2);
        for (int i = 0; i < fire.Length; i++)
        {
            float ft = i / (float)SampleRate;
            fire[i] = fire[i] * 1.7f * Attack(ft, 0.06f) * Decay(ft, 0.30f) + Sine(ft, 96f) * 0.22f * Decay(ft, 0.30f);
        }

        SoftClip(fire, 1.2f);
        _fireFire = ToEffect(fire);
        // Flak = a gravelly scatter of pops.
        _fireFlak = Synth(0.18f, t =>
            Noise(t) * 0.5f * Decay(t % 0.028f, 0.028f) * Decay(t, 0.18f) + Sine(t, 240f) * 0.15f * Decay(t, 0.06f));
        // Kinetic = a heavy slug: a deep down-thump with a crack, soft-clipped for body (dry — it's mass, not energy).
        float[] kinetic = RenderTone(0.16f,
            t => 88f + 230f * MathF.Exp(-t / 0.02f),
            t => MathF.Exp(-t / 0.07f),
            (ph, t) => MathF.Sin(ph) * 0.8f + Noise(t) * 0.32f * MathF.Exp(-t / 0.01f));
        SoftClip(kinetic, 1.8f);
        Limit(kinetic, 0.95f);
        _fireKinetic = ToEffect(kinetic);
        // Missile = a launch whoosh (the boom is its impact).
        _fireMissile = Synth(0.24f, t =>
            (Noise(t) * 0.32f + Sine(t, Sweep(t, 0.24f, 200f, 520f)) * 0.3f) * Attack(t, 0.03f) * Decay(t, 0.24f));
        // Pike = a thin lance: a quick pierce that descends, with its shrill top pulled well down.
        _firePike = ToEffect(Reverb(RenderTone(0.13f,
            t => 520f + 1080f * MathF.Exp(-t / 0.05f),
            t => MathF.Exp(-t / 0.055f),
            (ph, t) => MathF.Sin(ph) * 0.5f + MathF.Sin(ph * 1.5f) * 0.12f), 0.12f, 0.24f, 0.8f));

        // Impacts that read the weapon: a shield layer pops with a bright rising ring; a heavy
        // round (missile/bomb/kinetic) lands a low boom; ion settles into an electric zap; fire
        // ignites with a crackling whoosh. Everything else uses the generic thud above.
        // A shield layer popping: a bright rising ring with a little space.
        _impactShield = ToEffect(Reverb(Render(0.16f, t =>
            Sine(t, Sweep(t, 0.16f, 720f, 1160f)) * 0.4f * Decay(t, 0.16f) + Noise(t) * 0.08f * Decay(t, 0.05f)),
            0.14f, 0.26f, 0.8f));
        // A heavy round landing: a low boom, soft-clipped so it lands with body instead of harsh noise.
        float[] boom = Render(0.34f, t =>
            (Noise(t) * 0.55f + Sine(t, Sweep(t, 0.34f, 150f, 48f)) * 0.7f) * Decay(t, 0.34f));
        SoftClip(boom, 1.6f);
        _impactBoom = ToEffect(boom);
        _impactIonHit = Synth(0.14f, t =>
            (Square(t, 1400f) * 0.18f + Noise(t) * 0.32f) * Decay(t, 0.14f));
        _impactFireHit = Synth(0.22f, t =>
            (Noise(t) * 0.4f + Sine(t, 120f) * 0.3f) * Decay(t, 0.22f));
        _lockAlarm = Synth(0.30f, t => Square(t, t % 0.15f < 0.075f ? 760f : 580f) * 0.25f * Attack(t, 0.02f));
        _pauseTick = Synth(0.05f, t => Sine(t, 1350f) * Decay(t, 0.05f) * 0.35f);
        _jump = Synth(0.32f, t => (Sine(t, Sweep(t, 0.32f, 180f, 860f)) * 0.6f + Noise(t) * 0.18f) * Decay(t, 0.32f));
        // Hauling the FTL throw: a heavy lever CLUNK, then the drive winding up — a rising hum + a sub-octave
        // for weight, swelling in as the spool builds. (The arrival warp is the separate _jump above.)
        _jumpPull = Synth(0.8f, t =>
            (Sine(t, 82f) * 0.7f + Noise(t) * 0.28f) * Decay(t, 0.07f)                          // the lever throw clunk
            + Sine(t, Sweep(t, 0.8f, 150f, 560f)) * 0.32f * Attack(t, 0.14f) * Decay(t, 0.8f)    // the drive spooling up
            + Sine(t, Sweep(t, 0.8f, 74f, 280f)) * 0.18f * Attack(t, 0.14f) * Decay(t, 0.8f));   // a sub-octave for weight
        _salvage = Synth(0.28f, t => Sine(t, t < 0.12f ? 660f : 990f) * Decay(t % 0.14f, 0.14f) * 0.45f);
        _victory = Synth(0.55f, t => Sine(t, t < 0.16f ? 523f : t < 0.32f ? 659f : 784f) * Decay(t % 0.18f, 0.20f) * 0.5f);
        _defeat = Synth(0.65f, t => Saw(t, 88f) * (1f - t / 0.65f) * 0.45f);

        // The desk's voice: a paddle throw is a contact tick over a low thunk; a
        // retune is snow with a falling whistle; a hail is a two-tone comm chirp
        // arriving through static.
        _heavySwitch = Synth(0.09f, t =>
            Sine(t, 1750f) * Decay(t, 0.012f) * 0.5f +
            Sine(t, 132f) * Decay(t, 0.09f) * 0.85f +
            Noise(t) * 0.12f * Decay(t, 0.03f));
        _retune = Synth(0.34f, t =>
            Noise(t) * 0.5f * Decay(t, 0.34f) +
            Sine(t, Sweep(t, 0.34f, 1400f, 240f)) * 0.2f * Decay(t, 0.30f));
        _hailSting = Synth(0.42f, t =>
            Sine(t, t < 0.14f ? 622f : t < 0.27f ? 466f : 622f) * Decay(t % 0.14f, 0.15f) * 0.4f +
            Noise(t) * 0.05f);

        // The teletype: a short clatter of struck keys as the dispatch prints.
        _teletype = Synth(0.46f, t =>
        {
            float strike = t % 0.052f;
            return (Sine(t, 1900f) * 0.5f + Noise(t) * 0.5f) * Decay(strike, 0.014f) * 0.4f;
        });

        // The comm squawk: a contact opening the channel, static breaking into a chirp.
        _commSquawk = Synth(0.16f, t =>
            Noise(t) * 0.4f * Decay(t, 0.05f) +
            Sine(t, t < 0.06f ? 0f : 880f) * Decay(t % 0.05f, 0.06f) * 0.3f);

        // A hand taking a bad wound: a short low grunt of effort. A hand going down: a somber falling tone.
        _crewWound = Synth(0.16f, t => (Sine(t, Sweep(t, 0.16f, 430f, 250f)) * 0.4f + Noise(t) * 0.22f) * Decay(t, 0.16f));
        _crewDown = Synth(0.7f, t =>
            (Sine(t, Sweep(t, 0.7f, 300f, 110f)) * 0.5f + Sine(t, Sweep(t, 0.7f, 150f, 55f)) * 0.3f) * Decay(t, 0.7f) +
            Noise(t) * 0.12f * Decay(t, 0.14f));

        // O2 warning: a two-tone life-support klaxon with a breathy hiss beneath — distinct from the higher
        // combat lock alarm.
        _o2Alarm = Synth(0.6f, t =>
            Sine(t, t % 0.3f < 0.15f ? 494f : 370f) * 0.32f * Decay(t % 0.3f, 0.3f) * Attack(t, 0.008f)
            + Noise(t) * 0.04f * Decay(t, 0.6f));

        // A store purchase: two rising notes + a bright coin ring — a clean "cha-ching" confirm.
        _buy = Synth(0.22f, t =>
            ((t < 0.07f ? Sine(t, 784f) * Decay(t, 0.08f) : Sine(t, 1175f) * Decay(t - 0.07f, 0.15f)) * 0.42f
            + Sine(t, 2350f) * 0.10f * Decay(t, 0.06f)) * Attack(t, 0.004f));

        // A system refit: a rising power-up sweep + an octave blooming above it — "system online".
        _upgrade = Synth(0.5f, t =>
            (Sine(t, Sweep(t, 0.35f, 300f, 760f)) * 0.36f + Sine(t, Sweep(t, 0.35f, 600f, 1520f)) * 0.14f)
            * Attack(t, 0.02f) * Decay(t, 0.5f));

        // Per-species voices for the crew comm chip — a quick syllable that reads as "who just spoke".
        _barkHuman = Synth(0.14f, t => Sine(t, Sweep(t, 0.14f, 320f, 280f)) * 0.4f * Decay(t, 0.14f) * Attack(t, 0.01f) + Noise(t) * 0.03f);
        _barkEngi = Synth(0.16f, t => Square(t, t % 0.05f < 0.025f ? 1200f : 1600f) * 0.18f * Decay(t % 0.05f, 0.05f) * Decay(t, 0.16f));
        _barkMantis = Synth(0.15f, t => Noise(t) * 0.4f * Decay(t % 0.012f, 0.012f) * Decay(t, 0.15f) + Sine(t, 900f) * 0.08f * Decay(t, 0.15f));
        float[] rock = RenderTone(0.20f,
            t => 150f - 55f * Attack(t, 0.20f),
            t => Attack(t, 0.02f) * Decay(t, 0.20f),
            (ph, t) => MathF.Sin(ph) * 0.5f + MathF.Sin(ph * 1.5f) * 0.12f);
        float[] gravel = Render(0.20f, t => Noise(t));
        LowPass(gravel, 700f, 2);
        for (int i = 0; i < rock.Length; i++)
        {
            rock[i] += gravel[i] * 0.4f * Decay(i / (float)SampleRate, 0.20f);
        }

        SoftClip(rock, 1.3f);
        _barkRock = ToEffect(rock);
        _barkZoltan = Synth(0.18f, t => (Sine(t, 1320f) * 0.3f + Sine(t, 1980f) * 0.16f) * Decay(t, 0.18f) * Attack(t, 0.005f));

        // The looping engine rumble. A whole number of periods at the sample rate so the
        // loop point never clicks (60Hz divides 0.5s). Deliberately LOW - a felt rumble,
        // no high partials, so it never reads as a whine.
        SoundEffect engine = Synth(0.5f, t =>
            (Sine(t, 55f) * 0.62f + Sine(t, 110f) * 0.26f) * 0.5f +
            Noise(t) * 0.05f);

        _engineHum = TryLoop(engine);
    }

    private static SoundEffectInstance? TryLoop(SoundEffect effect)
    {
        try
        {
            SoundEffectInstance instance = effect.CreateInstance();
            instance.IsLooped = true;
            instance.Volume = 0f;
            return instance;
        }
        catch
        {
            return null;
        }
    }

    public static SoundDirector? TryCreate(SimulationHost host)
    {
        try
        {
            return new SoundDirector(host);
        }
        catch
        {
            // No audio device (or backend failure): play silent.
            return null;
        }
    }

    public void PlayClick()
    {
        Play(_click, 0.35f);
    }

    /// <summary>A physical key or paddle on the desk being thrown.</summary>
    public void PlayHeavySwitch()
    {
        Play(_heavySwitch, 0.5f);
    }

    /// <summary>A tube acquiring a new signal.</summary>
    public void PlayRetune()
    {
        Play(_retune, 0.32f);
    }

    /// <summary>The FTL throw hauled down: a heavy clunk, then the drive spooling up.</summary>
    public void PlayJumpPull()
    {
        Play(_jumpPull, 0.55f);
    }

    /// <summary>A system refit landing — a power-up sweep. Played by the Refit Bay when an upgrade succeeds.</summary>
    public void PlayUpgrade()
    {
        Play(_upgrade, 0.5f);
    }

    /// <summary>The species of whoever is speaking on the comm chip (resolved from the roster by id), so each
    /// hand's bark carries its own voice. Empty if the speaker isn't one of your crew.</summary>
    private string SpeakerSpecies(RunState state)
    {
        string id = state.CommSpeakerId;
        if (string.IsNullOrEmpty(id))
        {
            return "";
        }

        if (state.Ship != null)
        {
            foreach (CrewRuntime cr in state.Ship.Crew)
            {
                if (string.Equals(cr.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return cr.Species;
                }
            }
        }

        foreach (BoarderRuntime b in state.Boarders)
        {
            if (string.Equals(b.Crew.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return b.Crew.Species;
            }
        }

        return "";
    }

    private SoundEffect SpeciesBark(string species) => species.ToLowerInvariant() switch
    {
        "engi" => _barkEngi,
        "mantis" => _barkMantis,
        "rock" => _barkRock,
        "zoltan" => _barkZoltan,
        _ => _barkHuman,
    };

    private static bool AnyRoomLowOxygen(ShipRuntime ship)
    {
        foreach (RoomRuntime r in ship.Rooms)
        {
            if (r.Oxygen < GameSimulation.LowOxygenThreshold)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The dispatch printing: a clatter of struck keys. Called when the wire is answered.</summary>
    public void PlayTeletype()
    {
        Play(_teletype, 0.4f);
    }

    public void Update()
    {
        RunState state = _host.State;

        UpdateBed(state);

        // The comm chip opening: a squawk through static, pitched up for your own
        // crew (the friendly channel reads bright), down for the contact.
        if (state.CommSerial != _previousCommSerial)
        {
            _previousCommSerial = state.CommSerial;
            if (state.CommSerial > 0)
            {
                if (state.CommFriendly)
                {
                    Play(SpeciesBark(SpeakerSpecies(state)), 0.42f);   // your crew: a per-species voice on the chip
                }
                else
                {
                    Play(_commSquawk, 0.4f, -0.2f);                     // the contact opening the channel
                }
            }
        }

        // Your crew taking wounds and going down: a soft cry the first time a hand crosses into a dangerous
        // wound, and a somber tone whenever the living headcount drops. Boarders aboard the enemy count as yours.
        int living = 0;
        var lowNow = new HashSet<string>();
        void ScanCrew(CrewRuntime c)
        {
            if (c.Hp <= 0)
            {
                return;
            }

            living++;
            if (c.MaxHp > 0 && c.Hp <= (int)MathF.Ceiling(c.MaxHp * 0.4f))
            {
                lowNow.Add(c.Id);
                if (!_lowCrew.Contains(c.Id))
                {
                    Play(_crewWound, 0.28f);
                }
            }
        }

        if (state.Ship != null)
        {
            foreach (CrewRuntime c in state.Ship.Crew)
            {
                ScanCrew(c);
            }
        }

        foreach (BoarderRuntime b in state.Boarders)
        {
            ScanCrew(b.Crew);
        }

        if (_livingCrew >= 0 && living < _livingCrew)
        {
            Play(_crewDown, 0.5f);
        }

        _livingCrew = living;
        _lowCrew = lowNow;

        foreach (CombatPulse pulse in _host.Pulses)
        {
            if (pulse.Id > _lastPulseId)
            {
                _lastPulseId = pulse.Id;
                // A small per-shot detune spreads a volley; enemy fire sits a touch lower than yours.
                float pitch = (pulse.Shot % 3 - 1) * 0.06f + (pulse.FromEnemy ? -0.18f : 0.04f);
                Play(FireVoice(pulse.Kind, pulse.FromEnemy), 0.28f, Math.Clamp(pitch, -1f, 1f));
            }

            if (!pulse.ImpactPlayed && pulse.Age >= 0.16f)
            {
                pulse.ImpactPlayed = true;
                (SoundEffect snd, float vol) = ImpactVoice(pulse.Kind, pulse.TargetKey, pulse.FromEnemy);
                Play(snd, vol, pulse.FromEnemy ? -0.12f : 0f);
            }
        }

        if (state.Phase != _previousPhase)
        {
            switch (state.Phase)
            {
                case GamePhase.Combat:
                    Play(_lockAlarm, 0.30f);
                    break;
                case GamePhase.Reward when _previousPhase == GamePhase.Combat:
                    Play(_salvage, 0.40f);
                    break;
                case GamePhase.Victory:
                    Play(_victory, 0.45f);
                    break;
                case GamePhase.Defeat:
                    Play(_defeat, 0.45f);
                    break;
            }

            _previousPhase = state.Phase;
        }

        if (state.Paused != _previousPaused)
        {
            _previousPaused = state.Paused;
            Play(_pauseTick, 0.35f, state.Paused ? 0f : 0.25f);
        }

        float charge = state.Phase == GamePhase.Combat ? _host.Sim.EnemyWeaponCharge() : 0f;
        if (charge > 0.85f && _previousCharge <= 0.85f)
        {
            Play(_lockAlarm, 0.28f);
        }

        _previousCharge = charge;

        bool fleeing = state.Phase == GamePhase.Combat && _host.Sim.EnemyFleeing();
        if (fleeing && !_previousFleeing)
        {
            Play(_lockAlarm, 0.30f, -0.25f);
        }

        _previousFleeing = fleeing;

        bool hail = _host.Sim.HasActiveSurrenderOffer();
        if (hail && !_previousHail)
        {
            Play(_hailSting, 0.5f);
        }

        _previousHail = hail;

        int intruders = state.Intruders.Count;
        if (intruders > _previousIntruders)
        {
            Play(_lockAlarm, 0.34f, 0.3f);
            Play(_impactShip, 0.34f);
        }

        _previousIntruders = intruders;

        if (state.BeaconIndex != _previousBeaconIndex)
        {
            _previousBeaconIndex = state.BeaconIndex;
            Play(_jump, 0.40f);
        }

        // Low O2: a life-support klaxon the first frame air goes critical (mirrors the dash AIR lamp).
        bool lowO2 = state.Ship != null && (state.Ship.Oxygen < 40f || AnyRoomLowOxygen(state.Ship));
        if (lowO2 && !_previousLowO2)
        {
            Play(_o2Alarm, 0.4f);
        }

        _previousLowO2 = lowO2;

        // A store purchase: scrap dropping while docked at a supplier rings the buy confirm.
        int scrap = state.Ship?.Scrap ?? 0;
        if (scrap < _previousScrap && _host.Sim.IsAtStore)
        {
            Play(_buy, 0.5f);
        }

        _previousScrap = scrap;
    }

    /// <summary>
    /// The ambient bed under the desk: a low engine rumble that swells a little in a
    /// fight and a hard burn. Silent in the yard and on the end cards. Volumes are
    /// eased so nothing snaps on or off. Kept quiet and low - presence, not noise.
    /// </summary>
    private void UpdateBed(RunState state)
    {
        if (_engineHum is null)
        {
            return;
        }

        if (!_bedStarted)
        {
            _bedStarted = true;
            TryStartLoop(_engineHum);
        }

        bool aboard = state.Phase is GamePhase.Combat or GamePhase.Event or GamePhase.Map or GamePhase.Reward;

        // A faint always-on idle that opens up a touch in combat and a hard burn.
        float engineTarget = 0f;
        if (aboard)
        {
            engineTarget = 0.03f;
            if (state.Phase == GamePhase.Combat)
            {
                engineTarget = 0.055f;
            }

            if (_host.Sim.HardBurnActive)
            {
                engineTarget += 0.04f;
            }

            if (state.FuelDumpRangeTimer > 0f)
            {
                engineTarget += 0.03f;
            }
        }

        _engineVol += (engineTarget - _engineVol) * 0.05f;
        SetLoopVolume(_engineHum, _engineVol);
    }

    private static void TryStartLoop(SoundEffectInstance? instance)
    {
        try
        {
            instance?.Play();
        }
        catch
        {
            // A backend that refuses the loop just stays silent.
        }
    }

    private static void SetLoopVolume(SoundEffectInstance? instance, float volume)
    {
        if (instance is null)
        {
            return;
        }

        try
        {
            instance.Volume = Math.Clamp(volume, 0f, 1f);
        }
        catch
        {
            // Ignore: volume control is best-effort.
        }
    }

    private static void Play(SoundEffect effect, float volume, float pitch = 0f)
    {
        try
        {
            effect.Play(volume, pitch, 0f);
        }
        catch
        {
            // A failed one-shot must never take the frame down.
        }
    }

    /// <summary>The fire voice for a weapon family. Laser and any non-weapon pulse
    /// (boarders/hazard/stress) fall back to the generic pew, which is itself a laser.</summary>
    private SoundEffect FireVoice(string kind, bool fromEnemy) => kind switch
    {
        "beam" => _fireBeam,
        "ion" => _fireIon,
        "fire" => _fireFire,
        "flak" => _fireFlak,
        "kinetic" => _fireKinetic,
        "pike" => _firePike,
        "missile" or "bomb" => _fireMissile,
        _ => fromEnemy ? _enemyFire : _playerFire,
    };

    /// <summary>The impact voice. A shield layer popping rings the same whatever struck it; on a
    /// hull/room the weapon family colours the hit (heavy boom, ion zap, fire crackle, else a thud).</summary>
    private (SoundEffect snd, float vol) ImpactVoice(string kind, string targetKey, bool fromEnemy)
    {
        if (targetKey == "shield-bubble")
        {
            return (_impactShield, 0.30f);
        }

        return kind switch
        {
            "missile" or "bomb" or "kinetic" => (_impactBoom, 0.42f),
            "ion" => (_impactIonHit, 0.30f),
            "fire" => (_impactFireHit, 0.34f),
            _ => (fromEnemy ? _impactShip : _impactEnemy, 0.38f),
        };
    }

    // ----- synthesis -----

    private static SoundEffect Synth(float seconds, Func<float, float> wave) => ToEffect(Render(seconds, wave));

    /// <summary>Render an amplitude-over-time wave to a float buffer.</summary>
    private static float[] Render(float seconds, Func<float, float> wave)
    {
        int samples = (int)(SampleRate * seconds);
        var buf = new float[samples];
        for (int i = 0; i < samples; i++)
        {
            buf[i] = wave(i / (float)SampleRate);
        }

        return buf;
    }

    /// <summary>A phase-accumulating tone: integrates the instantaneous frequency so a fast pitch sweep glides
    /// cleanly instead of the chirpy artifacts of the old f(t)*t shortcut. <paramref name="osc"/> takes the
    /// running phase (radians) + time; <paramref name="amp"/> shapes the envelope. This is what gives the blaster
    /// its smooth metallic plunge.</summary>
    private static float[] RenderTone(float seconds, Func<float, float> freq, Func<float, float> amp, Func<float, float, float> osc)
    {
        int samples = (int)(SampleRate * seconds);
        var buf = new float[samples];
        float phase = 0f;
        for (int i = 0; i < samples; i++)
        {
            float t = i / (float)SampleRate;
            phase += MathF.Tau * MathF.Max(0f, freq(t)) / SampleRate;
            buf[i] = osc(phase, t) * amp(t);
        }

        return buf;
    }

    /// <summary>Quantise a float buffer to 16-bit PCM (with a touch of headroom) and wrap it as a SoundEffect.</summary>
    private static SoundEffect ToEffect(float[] buf)
    {
        var data = new byte[buf.Length * 2];
        for (int i = 0; i < buf.Length; i++)
        {
            short pcm = (short)(Math.Clamp(buf[i], -1f, 1f) * short.MaxValue * 0.92f);
            data[i * 2] = (byte)(pcm & 0xFF);
            data[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
        }

        return new SoundEffect(data, SampleRate, AudioChannels.Mono);
    }

    /// <summary>Soft (tanh) saturation: rounds peaks into a fatter, punchier body instead of harsh digital
    /// clipping. Drive &gt; 1 pushes harder. This is most of what makes a slug or a boom land.</summary>
    private static void SoftClip(float[] buf, float drive)
    {
        float norm = MathF.Tanh(drive);
        for (int i = 0; i < buf.Length; i++)
        {
            buf[i] = MathF.Tanh(buf[i] * drive) / norm;
        }
    }

    /// <summary>Scale a buffer DOWN (never up) so its peak sits at <paramref name="ceiling"/>, so the 16-bit
    /// clamp never flat-tops (clips) it. A true peak limiter, applied to the loud weapon mixes.</summary>
    private static void Limit(float[] buf, float ceiling)
    {
        float peak = 0f;
        foreach (float v in buf)
        {
            peak = MathF.Max(peak, MathF.Abs(v));
        }

        if (peak > ceiling)
        {
            float g = ceiling / peak;
            for (int i = 0; i < buf.Length; i++)
            {
                buf[i] *= g;
            }
        }
    }

    /// <summary>One-pole low-pass (run <paramref name="passes"/> times for a steeper slope). Turns harsh white
    /// noise into soft "air" — a whoosh or a rumble — instead of digital static. cutoff in Hz.</summary>
    private static void LowPass(float[] buf, float cutoffHz, int passes = 1)
    {
        float dt = 1f / SampleRate;
        float rc = 1f / (MathF.Tau * cutoffHz);
        float a = dt / (rc + dt);
        for (int p = 0; p < passes; p++)
        {
            float prev = 0f;
            for (int i = 0; i < buf.Length; i++)
            {
                prev += a * (buf[i] - prev);
                buf[i] = prev;
            }
        }
    }

    /// <summary>Add <paramref name="src"/> into <paramref name="dst"/> at a sample offset (e.g. layering a crisp
    /// attack tick over a tone). Only the overlapping region is written.</summary>
    private static void MixInto(float[] dst, float[] src, int offset, float gain)
    {
        int n = Math.Min(src.Length, dst.Length - offset);
        for (int i = 0; i < n; i++)
        {
            dst[offset + i] += src[i] * gain;
        }
    }

    /// <summary>A compact Schroeder reverb — four feedback comb filters in parallel, then two allpass diffusers —
    /// mixed back with the dry signal. Returns a new, longer buffer (dry + tail). It's what gives the lasers
    /// their little bit of "space" instead of a dead, dry pop. roomScale stretches the delays (bigger = roomier).</summary>
    private static float[] Reverb(float[] dry, float tailSeconds, float wet, float roomScale = 1f, float feedback = 0.8f)
    {
        int tail = (int)(SampleRate * tailSeconds);
        var x = new float[dry.Length + tail];
        Array.Copy(dry, x, dry.Length);

        int D(float ms) => Math.Max(1, (int)(SampleRate * ms * 0.001f * roomScale));
        var wetBuf = new float[x.Length];
        foreach (int d in (int[])[D(29.7f), D(37.1f), D(41.1f), D(43.7f)])
        {
            var y = new float[x.Length];
            for (int n = 0; n < x.Length; n++)
            {
                y[n] = x[n] + (n >= d ? feedback * y[n - d] : 0f);
            }

            for (int i = 0; i < x.Length; i++)
            {
                wetBuf[i] += y[i] * 0.25f;
            }
        }

        foreach (int d in (int[])[D(5.0f), D(1.7f)])
        {
            var y = new float[wetBuf.Length];
            const float g = 0.7f;
            for (int n = 0; n < wetBuf.Length; n++)
            {
                float xd = n >= d ? wetBuf[n - d] : 0f;
                float yd = n >= d ? y[n - d] : 0f;
                y[n] = -g * wetBuf[n] + xd + g * yd;
            }

            wetBuf = y;
        }

        var o = new float[x.Length];
        for (int i = 0; i < o.Length; i++)
        {
            o[i] = x[i] + wetBuf[i] * wet;
        }

        return o;
    }

    private static float Sine(float t, float frequency)
    {
        return MathF.Sin(MathF.Tau * frequency * t);
    }

    private static float Square(float t, float frequency)
    {
        return MathF.Sin(MathF.Tau * frequency * t) >= 0f ? 1f : -1f;
    }

    private static float Saw(float t, float frequency)
    {
        float phase = t * frequency % 1f;
        return phase * 2f - 1f;
    }

    /// <summary>Linear frequency sweep across the sound's duration.</summary>
    private static float Sweep(float t, float seconds, float from, float to)
    {
        return from + (to - from) * Math.Clamp(t / seconds, 0f, 1f);
    }

    private static float Decay(float t, float seconds)
    {
        return MathF.Max(0f, 1f - t / seconds);
    }

    private static float Attack(float t, float seconds)
    {
        return Math.Clamp(t / seconds, 0f, 1f);
    }

    /// <summary>Deterministic white noise (hash of the sample index).</summary>
    /// <summary>White noise: a hash of the sample's FLOAT BITS, not an integer recovered from t. The old version
    /// did <c>(uint)(t * SampleRate)</c>, but that round-trip lost float precision and made the noise repeat and
    /// skip samples — a patterned buzz, not clean hiss. Hashing the bits gives a fresh, full-range value every
    /// sample. This was the main source of the "dirty" sound.</summary>
    private static float Noise(float t)
    {
        uint x = BitConverter.SingleToUInt32Bits(t);
        x ^= 0x9E3779B9u;
        x *= 0x85EBCA6Bu;
        x ^= x >> 13;
        x *= 0xC2B2AE35u;
        x ^= x >> 16;
        return (int)x * (1f / 2147483648f);
    }
}
