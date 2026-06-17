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
    private const int SampleRate = 22050;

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
    private int _livingCrew = -1;
    private HashSet<string> _lowCrew = new();

    private SoundDirector(SimulationHost host)
    {
        _host = host;
        _previousPhase = host.State.Phase;
        _previousBeaconIndex = host.State.BeaconIndex;

        _click = Synth(0.035f, t => Sine(t, 2100f) * Decay(t, 0.035f) * 0.5f);
        _playerFire = Synth(0.10f, t => Saw(t, Sweep(t, 0.10f, 950f, 320f)) * Decay(t, 0.10f) * 0.6f);
        _enemyFire = Synth(0.12f, t => Saw(t, Sweep(t, 0.12f, 520f, 190f)) * Decay(t, 0.12f) * 0.6f);
        _impactEnemy = Synth(0.09f, t => (Noise(t) * 0.55f + Sine(t, 190f) * 0.5f) * Decay(t, 0.09f));
        _impactShip = Synth(0.16f, t => (Noise(t) * 0.4f + Sine(t, 105f) * 0.75f) * Decay(t, 0.16f));

        // The weapon families. Beam = a sustained electric sear (two near-frequencies beating);
        // ion = a stuttering blue zap; fire = an incendiary whoosh; flak = a gravelly scatter of
        // pops; kinetic = a heavy down-thumping slug; missile = a launch whoosh (the boom is its
        // impact); pike = a thin high pierce. All categorically distinct - tune the mix by ear.
        _fireBeam = Synth(0.30f, t =>
            (Sine(t, 1280f) * 0.34f + Sine(t, 1288f) * 0.30f + Noise(t) * 0.10f) * Attack(t, 0.04f) * (0.55f + 0.45f * Decay(t, 0.30f)));
        _fireIon = Synth(0.20f, t =>
            (Square(t, t % 0.018f < 0.009f ? 880f : 1320f) * 0.26f + Noise(t) * 0.30f) * Decay(t, 0.20f));
        _fireFire = Synth(0.26f, t =>
            (Noise(t) * 0.5f * Attack(t, 0.05f) + Sine(t, 150f) * 0.3f) * Decay(t, 0.26f));
        _fireFlak = Synth(0.18f, t =>
            Noise(t) * 0.5f * Decay(t % 0.028f, 0.028f) * Decay(t, 0.18f) + Sine(t, 240f) * 0.15f * Decay(t, 0.06f));
        _fireKinetic = Synth(0.14f, t =>
            (Sine(t, Sweep(t, 0.14f, 260f, 90f)) * 0.7f + Noise(t) * 0.3f * Decay(t, 0.05f)) * Decay(t, 0.14f));
        _fireMissile = Synth(0.24f, t =>
            (Noise(t) * 0.32f + Sine(t, Sweep(t, 0.24f, 200f, 520f)) * 0.3f) * Attack(t, 0.03f) * Decay(t, 0.24f));
        _firePike = Synth(0.09f, t =>
            Sine(t, Sweep(t, 0.09f, 1900f, 720f)) * 0.4f * Decay(t, 0.09f));

        // Impacts that read the weapon: a shield layer pops with a bright rising ring; a heavy
        // round (missile/bomb/kinetic) lands a low boom; ion settles into an electric zap; fire
        // ignites with a crackling whoosh. Everything else uses the generic thud above.
        _impactShield = Synth(0.16f, t =>
            Sine(t, Sweep(t, 0.16f, 720f, 1160f)) * 0.4f * Decay(t, 0.16f) + Noise(t) * 0.08f * Decay(t, 0.05f));
        _impactBoom = Synth(0.34f, t =>
            (Noise(t) * 0.6f + Sine(t, Sweep(t, 0.34f, 150f, 48f)) * 0.6f) * Decay(t, 0.34f));
        _impactIonHit = Synth(0.14f, t =>
            (Square(t, 1400f) * 0.18f + Noise(t) * 0.32f) * Decay(t, 0.14f));
        _impactFireHit = Synth(0.22f, t =>
            (Noise(t) * 0.4f + Sine(t, 120f) * 0.3f) * Decay(t, 0.22f));
        _lockAlarm = Synth(0.30f, t => Square(t, t % 0.15f < 0.075f ? 760f : 580f) * 0.25f * Attack(t, 0.02f));
        _pauseTick = Synth(0.05f, t => Sine(t, 1350f) * Decay(t, 0.05f) * 0.35f);
        _jump = Synth(0.32f, t => (Sine(t, Sweep(t, 0.32f, 180f, 860f)) * 0.6f + Noise(t) * 0.18f) * Decay(t, 0.32f));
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
                Play(_commSquawk, 0.4f, state.CommFriendly ? 0.25f : -0.2f);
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

    private static SoundEffect Synth(float seconds, Func<float, float> wave)
    {
        int samples = (int)(SampleRate * seconds);
        byte[] data = new byte[samples * 2];
        for (int i = 0; i < samples; i++)
        {
            float t = i / (float)SampleRate;
            float value = Math.Clamp(wave(t), -1f, 1f);
            short pcm = (short)(value * short.MaxValue * 0.85f);
            data[i * 2] = (byte)(pcm & 0xFF);
            data[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
        }

        return new SoundEffect(data, SampleRate, AudioChannels.Mono);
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
    private static float Noise(float t)
    {
        uint x = (uint)(t * SampleRate);
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        return (x & 0xFFFF) / 32768f - 1f;
    }
}
