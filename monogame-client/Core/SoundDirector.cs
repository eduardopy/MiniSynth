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

    // Weapon + impact voices are POOLS of 3 variants each, picked at random per shot — exactly how FTL works,
    // where every category ships 3 samples (laser_3/3b/3c, kernel_launch1/2/3, IonHitShip1/2/3) so a volley
    // never machine-guns the same sample. Variants differ in their noise/transient SEED; a small per-shot pitch
    // jitter rides on top. Laser (and any non-weapon pulse) falls back to the generic _playerFire/_enemyFire pool.
    private readonly SoundEffect[] _playerFire;
    private readonly SoundEffect[] _enemyFire;
    private readonly SoundEffect[] _impactEnemy;
    private readonly SoundEffect[] _impactShip;
    private readonly SoundEffect[] _fireBeam;
    private readonly SoundEffect[] _fireIon;
    private readonly SoundEffect[] _fireFire;
    private readonly SoundEffect[] _fireFlak;
    private readonly SoundEffect[] _fireKinetic;
    private readonly SoundEffect[] _fireMissile;
    private readonly SoundEffect[] _firePike;
    private readonly SoundEffect[] _impactShield;
    private readonly SoundEffect[] _impactBoom;
    private readonly SoundEffect[] _impactIonHit;
    private readonly SoundEffect[] _impactFireHit;
    private readonly SoundEffect[] _impactFlak;     // a flak/scatter round landing: a crack + a mid debris burst
    private readonly SoundEffect _shipExplode;      // a ship breaking up: the big layered debris-heavy explosion (a real kill only)
    private readonly SoundEffect _shieldDown;       // shields fully collapsed — a falling electric shimmer (FTL shield_down1)
    private readonly SoundEffect _shieldUp;         // shields back online — a rising bloom (FTL shield_up1)
    private readonly Random _rng = new();           // per-shot variant picker

    private readonly SoundEffect _lockAlarm;
    private readonly SoundEffect _pauseTick;
    private readonly SoundEffect _jump;
    private readonly SoundEffect _jumpPull;
    private readonly SoundEffect _jumpReady;     // the FTL "you're cleared to jump" bell (matched to FTL's bell.ogg)
    private readonly SoundEffect _weaponReady;   // a weapon finishing its charge — a short rising ready-chime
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
    private readonly SoundEffect _alarmFire;     // a room caught fire aboard your ship
    private readonly SoundEffect _alarmLowHull;  // hull integrity critical
    private readonly SoundEffect _alarmBoarders; // intruders aboard
    private readonly SoundEffect _alarmPoison;   // a toxic atmosphere aboard
    private readonly SoundEffect _airVent;       // a room depressurizing — air rushing out to space
    private readonly SoundEffect _airFill;       // a room re-pressurizing — air rushing back in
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
    private bool _previousFire;
    private bool _previousPoison;
    private bool _previousLowHull;
    private bool _previousVenting;
    private int _livingCrew = -1;
    private HashSet<string> _lowCrew = new();
    private int _previousEnemyHull = int.MaxValue;       // last combat-frame enemy hull, so a kill (->0) rings the ship-breakup boom (a surrender clears at hull>0 and stays quiet)
    private bool[] _weaponPrimed = Array.Empty<bool>();  // per-slot "was ready last frame", to ring the chime only on the rising edge a weapon finishes charging
    private int _previousShieldLayers = -1;              // full player shield layers last frame (-1 = uninitialised); rings the down/up stings on a change to/from zero

    private SoundDirector(SimulationHost host)
    {
        _host = host;
        _previousPhase = host.State.Phase;
        _previousBeaconIndex = host.State.BeaconIndex;
        _previousScrap = host.State.Ship?.Scrap ?? 0;

        _click = Synth(0.035f, t => Sine(t, 2100f) * Decay(t, 0.035f) * 0.5f);
        // Hybrid weapon voices (our layered character, pulled to FTL's brightness + length) — each a POOL of 3
        // seed-varied variants, picked at random per shot so a volley doesn't machine-gun the same sample.
        _playerFire = Pool(v => LaserShot(false, v));
        _enemyFire = Pool(v => LaserShot(true, v));
        // Layered hull hits (FTL ~70% sub/low + a debris tail): a sharp CRACK + a low BOOM body + a broadband
        // DEBRIS tail. Player vs enemy use different seed bases; each pools 3 variants.
        _impactEnemy = Pool(v => HullHit(20 + v * 10));
        _impactShip = Pool(v => HullHit(70 + v * 10));

        // The weapon families (beam sear / ion zap / fire whoosh / flak scatter / kinetic slug / missile launch /
        // pike pierce), each categorically distinct and each a 3-variant pool.
        _fireBeam = Pool(BeamShot);
        _fireIon = Pool(IonShot);
        _fireFire = Pool(FireShot);
        _fireFlak = Pool(FlakShot);
        _fireKinetic = Pool(KineticShot);
        _fireMissile = Pool(MissileShot);
        _firePike = Pool(PikeShot);

        // Impacts that read the weapon, all rebuilt in the layered (crack + body + tail) style. A shield layer
        // pops with a low wobble swell + a light tick; a heavy round (missile/bomb/kinetic) lands a punchy low
        // boom; ion settles into an electric zap; fire ignites with a crackling whoosh; flak scatters a mid
        // burst. Everything else uses the layered hull thud above. The big ship-breakup boom is held for kills.
        _impactShield = Pool(ShieldHit);
        _impactBoom = Pool(HeavyBoom);
        _impactIonHit = Pool(IonHit);
        _impactFireHit = Pool(FireHit);
        _impactFlak = Pool(FlakImpact);
        _shipExplode = ToEffect(Explosion());
        // Shield STATE stings (separate from the per-hit ripple): the shields fully collapsing vs coming back.
        _shieldDown = ToEffect(ShieldDown());
        _shieldUp = ToEffect(ShieldUp());
        _lockAlarm = Synth(0.30f, t => Square(t, t % 0.15f < 0.075f ? 760f : 580f) * 0.25f * Attack(t, 0.02f));
        _pauseTick = Synth(0.05f, t => Sine(t, 1350f) * Decay(t, 0.05f) * 0.35f);
        _jump = Synth(0.32f, t => (Sine(t, Sweep(t, 0.32f, 180f, 860f)) * 0.6f + Noise(t) * 0.18f) * Decay(t, 0.32f));
        // Hauling the FTL throw: a heavy lever CLUNK, then the drive winding up — a rising hum + a sub-octave
        // for weight, swelling in as the spool builds. (The arrival warp is the separate _jump above.)
        _jumpPull = Synth(0.8f, t =>
            (Sine(t, 82f) * 0.7f + Noise(t) * 0.28f) * Decay(t, 0.07f)                          // the lever throw clunk
            + Sine(t, Sweep(t, 0.8f, 150f, 560f)) * 0.32f * Attack(t, 0.14f) * Decay(t, 0.8f)    // the drive spooling up
            + Sine(t, Sweep(t, 0.8f, 74f, 280f)) * 0.18f * Attack(t, 0.14f) * Decay(t, 0.8f));   // a sub-octave for weight
        // The jump-cleared bell + the weapon-ready chime, matched to FTL's measured references (bell.ogg /
        // WeaponReady2). The bell is one mellow strike ~474 Hz with a long ring; the chime a short rising swell.
        _jumpReady = ToEffect(JumpChargedBell());
        _weaponReady = ToEffect(WeaponReadyChime());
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

        // A hand taking a bad wound / going down — re-done as SHORT VOCAL CRIES (FTL's crew are voiced, not
        // musical tones): a glottal source through resonant FORMANTS = a stylized "ungh" wince and a descending
        // "ah" death cry with a breath under it.
        _crewWound = ToEffect(CrewWound());
        _crewDown = ToEffect(CrewDown());

        // O2 warning: a two-tone life-support klaxon with a breathy hiss beneath — distinct from the higher
        // combat lock alarm.
        _o2Alarm = Synth(0.6f, t =>
            Sine(t, t % 0.3f < 0.15f ? 494f : 370f) * 0.32f * Decay(t % 0.3f, 0.3f) * Attack(t, 0.008f)
            + Noise(t) * 0.04f * Decay(t, 0.6f));

        // The new alert + atmosphere bank (built from the same layered/measured engine as the rest): each alarm
        // has its own personality so you can tell a fire from boarders from a failing hull without looking, and
        // the air whooshes voice a room venting to space vs. re-pressurizing.
        _alarmFire = ToEffect(AlarmFire());
        _alarmLowHull = ToEffect(AlarmLowHull());
        _alarmBoarders = ToEffect(AlarmBoarders());
        _alarmPoison = ToEffect(AlarmPoison());
        _airVent = ToEffect(AirVent());
        _airFill = ToEffect(AirFill());

        // A store purchase: two rising notes + a bright coin ring — a clean "cha-ching" confirm.
        _buy = Synth(0.22f, t =>
            ((t < 0.07f ? Sine(t, 784f) * Decay(t, 0.08f) : Sine(t, 1175f) * Decay(t - 0.07f, 0.15f)) * 0.42f
            + Sine(t, 2350f) * 0.10f * Decay(t, 0.06f)) * Attack(t, 0.004f));

        // A system refit: a rising power-up sweep + an octave blooming above it — "system online".
        _upgrade = Synth(0.5f, t =>
            (Sine(t, Sweep(t, 0.35f, 300f, 760f)) * 0.36f + Sine(t, Sweep(t, 0.35f, 600f, 1520f)) * 0.14f)
            * Attack(t, 0.02f) * Decay(t, 0.5f));

        // Per-species voices for the crew comm chip — a quick voiced syllable that reads as "who just spoke",
        // each its own pitch/formants/articulation: human a neutral "uh", Engi a bitcrushed vocoder blip,
        // Mantis a gated chitter, Rock a deep gravelly rumble, Zoltan a bright rising shimmer.
        _barkHuman = ToEffect(BarkHuman());
        _barkEngi = ToEffect(BarkEngi());
        _barkMantis = ToEffect(BarkMantis());
        _barkRock = ToEffect(BarkRock());
        _barkZoltan = ToEffect(BarkZoltan());

        _engineHum = TryLoop(ToEffect(EngineBed()));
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

    private static bool AnyRoomOnFire(ShipRuntime ship)
    {
        foreach (RoomRuntime r in ship.Rooms)
        {
            if (r.OnFire)
            {
                return true;
            }
        }

        return false;
    }

    private static bool AnyRoomPoisoned(ShipRuntime ship)
    {
        foreach (RoomRuntime r in ship.Rooms)
        {
            if (r.Poison >= 10f)   // PoisonHarmThreshold — a toxic atmosphere the crew can't fight, only vent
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

        UpdateWeaponReady(state);
        if (state.Phase == GamePhase.Combat && state.Enemy is not null)
        {
            _previousEnemyHull = state.Enemy.Hull;   // remember the live hull so a kill (->0) can ring the breakup boom at resolution
        }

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
                PlayPool(FireVoice(pulse.Kind, pulse.FromEnemy), 0.28f, Math.Clamp(pitch, -1f, 1f));
            }

            if (!pulse.ImpactPlayed && pulse.Age >= 0.16f)
            {
                pulse.ImpactPlayed = true;
                (SoundEffect[] pool, float vol) = ImpactVoice(pulse.Kind, pulse.TargetKey, pulse.FromEnemy);
                PlayPool(pool, vol, pulse.FromEnemy ? -0.12f : 0f);
            }
        }

        if (state.Phase != _previousPhase)
        {
            switch (state.Phase)
            {
                case GamePhase.Combat:
                    Play(_lockAlarm, 0.30f);
                    _previousEnemyHull = int.MaxValue;   // fresh fight — don't let a prior kill's 0-hull leak into this resolution
                    break;
                case GamePhase.Reward when _previousPhase == GamePhase.Combat:
                    if (_previousEnemyHull <= 0)
                    {
                        Play(_shipExplode, 0.5f);        // the enemy ship broke up (a real kill; a surrender clears at hull>0 and stays quiet)
                    }

                    Play(_salvage, 0.40f);
                    Play(_jumpReady, 0.42f);             // combat's over, the drive's clear — you may jump out (FTL's post-fight bell)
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
            Play(_alarmBoarders, 0.42f);   // a dedicated hostile-boarder klaxon (was the generic lock alarm)
            PlayPool(_impactShip, 0.34f);  // + the thud of the pod slamming home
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

        // Hazards aboard, each its own alarm the first frame it crosses into danger (mirrors the dash lamps).
        ShipRuntime? ship = state.Ship;
        bool fire = ship != null && AnyRoomOnFire(ship);
        if (fire && !_previousFire)
        {
            Play(_alarmFire, 0.4f);
        }

        _previousFire = fire;

        bool poison = ship != null && AnyRoomPoisoned(ship);
        if (poison && !_previousPoison)
        {
            Play(_alarmPoison, 0.4f);
        }

        _previousPoison = poison;

        bool lowHull = ship is { HullMax: > 0 } && ship.Hull <= ship.HullMax * 0.3f;
        if (lowHull && !_previousLowHull)
        {
            Play(_alarmLowHull, 0.45f);
        }

        _previousLowHull = lowHull;

        // Air moving: a room opening to space (depressurize, air rushing OUT) vs. sealing + re-pressurizing (air IN).
        bool venting = _host.Sim.AnyVentOpen();
        if (venting && !_previousVenting)
        {
            Play(_airVent, 0.4f);
        }
        else if (!venting && _previousVenting)
        {
            Play(_airFill, 0.38f);
        }

        _previousVenting = venting;

        // Shields fully collapsing vs coming back online — the dramatic STATE stings (separate from the per-hit
        // ripple), wired to the integer shield-layer count crossing to / from zero. Seeded silently on the first
        // frame so a fresh run charging its shields from 0 doesn't ring shields-up on startup.
        int shieldLayers = ship != null ? (int)MathF.Floor(ship.ShieldBubble) : _previousShieldLayers;
        if (_previousShieldLayers < 0)
        {
            _previousShieldLayers = Math.Max(0, shieldLayers);
        }
        else if (ship != null)
        {
            if (shieldLayers == 0 && _previousShieldLayers > 0)
            {
                Play(_shieldDown, 0.42f);
            }
            else if (shieldLayers > 0 && _previousShieldLayers == 0)
            {
                Play(_shieldUp, 0.38f);
            }

            _previousShieldLayers = shieldLayers;
        }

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

        // No always-on idle: a quiet cabin stays quiet. The engine bed rises only when the drive is
        // actually working — a fight, a hard burn, or a fuel-dump sprint — and decays back to silence.
        float engineTarget = 0f;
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

    /// <summary>Build a 3-variant pool of a voice — the same builder run with three decorrelated seeds — so
    /// repeated shots pull a different sample each time (FTL's launchSounds/hitSounds approach).</summary>
    private static SoundEffect[] Pool(Func<int, float[]> build) =>
        new[] { ToEffect(build(0)), ToEffect(build(1)), ToEffect(build(2)) };

    /// <summary>Play a random variant from a pool (with optional per-shot pitch jitter layered on top).</summary>
    private void PlayPool(SoundEffect[] pool, float volume, float pitch = 0f)
    {
        if (pool.Length > 0)
        {
            Play(pool[_rng.Next(pool.Length)], volume, pitch);
        }
    }

    /// <summary>The fire voice for a weapon family. Laser and any non-weapon pulse
    /// (boarders/hazard/stress) fall back to the generic pew, which is itself a laser.</summary>
    private SoundEffect[] FireVoice(string kind, bool fromEnemy) => kind switch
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
    private (SoundEffect[] pool, float vol) ImpactVoice(string kind, string targetKey, bool fromEnemy)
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
            "flak" => (_impactFlak, 0.40f),
            _ => (fromEnemy ? _impactShip : _impactEnemy, 0.38f),
        };
    }

    /// <summary>Rings the weapon-ready chime once on the rising edge a player weapon finishes charging
    /// (Armed && Charge ≥ Cooldown). Only while already in a fight, and never on the frame combat opens — so a
    /// pre-igniter / warm-rack gun that starts hot doesn't chime on entry. Charge zeroes on fire, so every
    /// recharge re-arms the edge, exactly like FTL's per-weapon ready blip.</summary>
    private void UpdateWeaponReady(RunState state)
    {
        ShipRuntime? ship = state.Ship;
        int count = ship?.Weapons.Count ?? 0;
        if (_weaponPrimed.Length != count)
        {
            Array.Resize(ref _weaponPrimed, count);
        }

        bool ringingAllowed = state.Phase == GamePhase.Combat && _previousPhase == GamePhase.Combat;
        for (int i = 0; i < count; i++)
        {
            WeaponRuntime w = ship!.Weapons[i];
            WeaponDef? def = _host.Sim.Weapon(w.WeaponId);
            bool ready = w.Armed && def is { Cooldown: > 0f } && w.Charge >= def.Cooldown;
            if (ready && !_weaponPrimed[i] && ringingAllowed)
            {
                Play(_weaponReady, 0.30f, (i % 2) * 0.05f);   // tiny per-slot detune so a synchronized pair doesn't phase-flam
            }

            _weaponPrimed[i] = ready;
        }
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

    /// <summary>2-pole RESONANT low-pass (a Chamberlin state-variable filter) whose cutoff sweeps from
    /// <paramref name="cutStartHz"/> to <paramref name="cutEndHz"/> across the buffer (along t^shape).
    /// q&gt;1 puts a resonant peak at the cutoff — the analog "squelch"/vowel that reads as a real synth.
    /// This is the music engine's key timbre tool: tanh warmth alone reads acoustic; resonance reads
    /// electronic. In-place. (Cutoff is clamped low enough that the SVF stays stable with resonance.)</summary>
    private static void SweepReson(float[] buf, float cutStartHz, float cutEndHz, float q, float shape = 1f)
    {
        float damp = Math.Clamp(1f / MathF.Max(0.3f, q), 0f, 1.9f);
        float low = 0f, band = 0f;
        int nm1 = Math.Max(1, buf.Length - 1);
        for (int i = 0; i < buf.Length; i++)
        {
            float u = shape == 1f ? i / (float)nm1 : MathF.Pow(i / (float)nm1, shape);
            float cut = cutStartHz + (cutEndHz - cutStartHz) * u;
            float fco = 2f * MathF.Sin(MathF.PI * MathF.Min(cut, SampleRate * 0.20f) / SampleRate);
            float input = buf[i];
            low += fco * band;
            float high = input - low - damp * band;
            band += fco * high;
            buf[i] = low;
        }
    }

    /// <summary>Fixed-cutoff resonant low-pass — a <see cref="SweepReson"/> that doesn't move.</summary>
    private static void ResonantLowPass(float[] buf, float cutoffHz, float q) => SweepReson(buf, cutoffHz, cutoffHz, q);

    /// <summary>High-pass = the signal minus its low-pass. Returns a new buffer; the input is untouched.</summary>
    private static float[] HighPass(float[] buf, float cutoffHz, int passes = 1)
    {
        var lp = (float[])buf.Clone();
        LowPass(lp, cutoffHz, passes);
        var o = new float[buf.Length];
        for (int i = 0; i < buf.Length; i++)
        {
            o[i] = buf[i] - lp[i];
        }

        return o;
    }

    /// <summary>Lo-fi: quantize to <paramref name="bits"/> and sample-and-hold every <paramref name="hold"/>
    /// samples — a digital / chiptune edge for the Engi-flavoured cues. In-place.</summary>
    private static void BitCrush(float[] buf, int bits, int hold = 1)
    {
        float lv = 1 << (bits - 1);
        float held = 0f;
        for (int i = 0; i < buf.Length; i++)
        {
            if (hold <= 1 || i % hold == 0)
            {
                held = MathF.Round(Math.Clamp(buf[i], -1f, 1f) * lv) / lv;
            }

            buf[i] = held;
        }
    }

    /// <summary>Band-limited saw from an accumulated phase (a sum of harmonics) — richer than a naive ramp and
    /// without its worst aliasing. The analog-subtractive workhorse: build these, then carve with a resonant filter.</summary>
    private static float SawBL(float phase, int harmonics)
    {
        float s = 0f;
        for (int k = 1; k <= harmonics; k++)
        {
            s += MathF.Sin(k * phase) / k;
        }

        return s * (2f / MathF.PI);
    }

    // ===== HYBRID WEAPON VOICES (our layered/produced character, pulled to FTL's brightness + length) =====

    /// <summary>A sharp transient: a high-passed noise burst + a high ping. Used as the attack "crack" layer.</summary>
    private static float[] Snap(float bright, float dur, float gain, int seed)
    {
        int m = (int)(SampleRate * dur); var s = new float[m];
        for (int i = 0; i < m; i++) { float t = i / (float)SampleRate; s[i] = Noise(t + seed * 0.013f) * MathF.Exp(-t / 0.0035f); }
        s = HighPass(s, bright * 0.6f);
        for (int i = 0; i < m; i++) { float t = i / (float)SampleRate; s[i] = (s[i] * 0.75f + MathF.Sin(MathF.Tau * bright * t) * MathF.Exp(-t / 0.004f) * 0.35f) * gain; }
        return s;
    }

    /// <summary>The LASER (player or enemy): detuned saws + soft square + sub through a resonant cutoff plunge,
    /// a bright top zap, a sub, a crisp snap. Short + bright (FTL), warm + layered (ours).</summary>
    private static float[] LaserShot(bool enemy, int v = 0)
    {
        int n = (int)(SampleRate * (enemy ? 0.24f : 0.22f));
        var body = new float[n]; var extra = new float[n];
        float p1 = 0f, p2 = 0f, ptop = 0f, psub = 0f;
        float fhi = enemy ? 1500f : 1900f, flo = enemy ? 230f : 320f, tau = enemy ? 0.018f : 0.016f, subBase = enemy ? 100f : 120f, sq = enemy ? 1.6f : 1.5f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = flo + fhi * MathF.Exp(-t / tau);
            p1 += MathF.Tau * f / SampleRate; p2 += MathF.Tau * f * 1.007f / SampleRate; ptop += MathF.Tau * f * 2f / SampleRate;
            float fsub = subBase + 80f * MathF.Exp(-t / 0.02f); psub += MathF.Tau * fsub / SampleRate;
            body[i] = 0.5f * SawBL(p1, 12) + 0.5f * SawBL(p2, 12) + 0.30f * MathF.Tanh(MathF.Sin(p1) * sq) + 0.18f * MathF.Sin(2f * p1);
            extra[i] = MathF.Sin(ptop) * MathF.Exp(-t / 0.04f) * (enemy ? 0.12f : 0.16f) + MathF.Tanh(MathF.Sin(psub) * 1.4f) * MathF.Exp(-t / 0.045f) * 0.35f;
        }
        SweepReson(body, enemy ? 6800f : 7800f, enemy ? 1100f : 1400f, enemy ? 3.4f : 3.2f, enemy ? 0.42f : 0.40f);
        SoftClip(body, enemy ? 1.9f : 1.8f);
        for (int i = 0; i < n; i++) body[i] = body[i] * MathF.Exp(-(i / (float)SampleRate) / (enemy ? 0.065f : 0.06f)) * 0.8f + extra[i];
        MixInto(body, Snap(enemy ? 5400f : 6800f, 0.014f, enemy ? 0.7f : 0.85f, (enemy ? 3 : 2) + v * 5), 0, 1f);
        SoftClip(body, 1.2f);
        float[] mix = Reverb(body, enemy ? 0.14f : 0.12f, enemy ? 0.22f : 0.20f, 1f); Limit(mix, 0.95f); return mix;
    }

    /// <summary>A long, bright, moving sustained sear (FTL beam ~1.6 s, very bright).</summary>
    private static float[] BeamShot(int v = 0)
    {
        int n = (int)(SampleRate * 1.6f); var buf = new float[n]; float p1 = 0f, p2 = 0f, p3 = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate; float f = 520f + 7f * MathF.Sin(MathF.Tau * 24f * t);
            p1 += MathF.Tau * f / SampleRate; p2 += MathF.Tau * f * 1.004f / SampleRate; p3 += MathF.Tau * f * 3f / SampleRate;
            buf[i] = 0.5f * SawBL(p1, 14) + 0.5f * SawBL(p2, 14) + 0.3f * MathF.Tanh(MathF.Sin(p1) * 1.4f) + MathF.Sin(p3) * 0.10f * (0.5f + 0.5f * MathF.Sin(MathF.Tau * 6f * t));
        }
        SweepReson(buf, 2600f, 5200f, 2.4f, 1.0f);
        var air = new float[n]; for (int i = 0; i < n; i++) air[i] = Noise(i / (float)SampleRate + 5f + v * 0.37f);
        LowPass(air, 6000f, 1); air = HighPass(air, 2500f);
        int a = (int)(0.04f * SampleRate), rel = (int)(0.12f * SampleRate);
        for (int i = 0; i < n; i++)
        {
            float env = 1f; if (i < a) env = MathF.Pow(i / (float)a, 0.6f); if (i > n - rel) env *= (n - i) / (float)rel;
            buf[i] = (buf[i] + air[i] * 0.05f) * env;
        }
        SoftClip(buf, 1.5f); float[] mix = Reverb(buf, 0.22f, 0.26f, 1f); Limit(mix, 0.95f); return mix;
    }

    /// <summary>An electric warble, bitcrushed, ~1 s (FTL ion).</summary>
    private static float[] IonShot(int v = 0)
    {
        int n = (int)(SampleRate * 1.0f); var buf = new float[n]; float p = 0f;
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; float f = 540f + 280f * MathF.Sin(MathF.Tau * 70f * t); p += MathF.Tau * f / SampleRate; buf[i] = MathF.Tanh(MathF.Sin(p) * 1.6f) + 0.4f * SawBL(p, 12); }
        SweepReson(buf, 3400f, 1400f, 3.6f, 0.7f); BitCrush(buf, 8);
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; buf[i] *= MathF.Exp(-t / 0.45f) * (0.7f + 0.3f * MathF.Sin(MathF.Tau * 180f * t)); }
        MixInto(buf, Snap(5600f, 0.015f, 0.4f, 4 + v * 5), 0, 1f); SoftClip(buf, 1.6f);
        float[] mix = Reverb(buf, 0.18f, 0.22f, 1f); Limit(mix, 0.95f); return mix;
    }

    /// <summary>An incendiary whoosh that opens up.</summary>
    private static float[] FireShot(int v = 0)
    {
        int n = (int)(SampleRate * 0.34f); var buf = new float[n];
        for (int i = 0; i < n; i++) buf[i] = Noise(i / (float)SampleRate + 6f + v * 0.37f);
        LowPass(buf, 2400f, 2);
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; buf[i] = buf[i] * 1.6f * (Math.Clamp(t / 0.05f, 0f, 1f) * MathF.Exp(-t / 0.30f)) + MathF.Sin(MathF.Tau * 110f * t) * 0.20f * MathF.Exp(-t / 0.28f); }
        SweepReson(buf, 800f, 3200f, 2.0f, 1.0f); SoftClip(buf, 1.2f);
        float[] mix = Reverb(buf, 0.16f, 0.18f, 1f); Limit(mix, 0.95f); return mix;
    }

    /// <summary>A sharp, bright scatter of pops (FTL flak/kernel).</summary>
    private static float[] FlakShot(int v = 0)
    {
        int n = (int)(SampleRate * 0.42f); var buf = new float[n];
        float[] pos = { 0.00f, 0.03f, 0.06f, 0.085f, 0.11f, 0.135f, 0.155f };
        float[] frq = { 1200f, 1700f, 950f, 1500f, 1100f, 1850f, 1350f };
        float[] gns = { 1.0f, 0.7f, 0.85f, 0.6f, 0.9f, 0.65f, 0.8f };
        int m = (int)(SampleRate * 0.03f);
        for (int k = 0; k < pos.Length; k++)
        {
            int start = (int)(pos[k] * SampleRate);
            for (int i = 0; i < m && start + i < n; i++) { float t = i / (float)SampleRate; buf[start + i] += MathF.Tanh((Noise(t + k + v * 0.5f) * 0.7f + MathF.Sin(MathF.Tau * frq[k] * t) * 0.4f) * MathF.Exp(-t / 0.012f) * 1.5f) * gns[k]; }
        }
        buf = HighPass(buf, 600f); SoftClip(buf, 1.3f);
        float[] mix = Reverb(buf, 0.14f, 0.22f, 1f); Limit(mix, 0.95f); return mix;
    }

    /// <summary>A heavy slug: a deep pitch-drop thump + a metallic crack + sub.</summary>
    private static float[] KineticShot(int v = 0)
    {
        int n = (int)(SampleRate * 0.20f); var buf = new float[n]; var ck = new float[n]; float p = 0f;
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; float f = 90f + 280f * MathF.Exp(-t / 0.02f); p += MathF.Tau * f / SampleRate; buf[i] = MathF.Sin(p) * MathF.Exp(-t / 0.09f); ck[i] = Noise(t + 11f + v * 0.37f) * MathF.Exp(-t / 0.004f); }
        ck = HighPass(ck, 3000f);
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; buf[i] = MathF.Tanh((buf[i] + ck[i] * 0.5f) * 2.0f) / MathF.Tanh(2.0f) + MathF.Sin(MathF.Tau * 55f * t) * MathF.Exp(-t / 0.07f) * 0.5f; }
        SoftClip(buf, 1.2f); float[] mix = Reverb(buf, 0.12f, 0.14f, 1f); Limit(mix, 0.97f); return mix;
    }

    /// <summary>A LOW, dark launch whoosh + rumble + a thump (FTL missile-small).</summary>
    private static float[] MissileShot(int v = 0)
    {
        int n = (int)(SampleRate * 0.9f); var nz = new float[n]; var rumble = new float[n]; var thump = new float[n]; float pr = 0f, pt = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate; nz[i] = Noise(t + 12f + v * 0.37f);
            float fr = 70f + 40f * Math.Clamp(t / 0.6f, 0f, 1f); pr += MathF.Tau * fr / SampleRate;
            float ft = 150f + 90f * MathF.Exp(-t / 0.02f); pt += MathF.Tau * ft / SampleRate;
            rumble[i] = MathF.Sin(pr) * MathF.Exp(-t / 0.5f) * 0.5f; thump[i] = MathF.Tanh(MathF.Sin(pt) * 1.6f) / MathF.Tanh(1.6f) * MathF.Exp(-t / 0.06f) * 0.4f;
        }
        LowPass(nz, 1100f, 2);
        var low = new float[n];
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; low[i] = nz[i] * Math.Clamp(t / 0.05f, 0f, 1f) * MathF.Exp(-t / 0.5f) * 0.55f + rumble[i]; }
        LowPass(low, 1400f, 1);
        for (int i = 0; i < n; i++) low[i] += thump[i];
        SoftClip(low, 1.2f); float[] mix = Reverb(low, 0.18f, 0.16f, 1f); Limit(mix, 0.95f); return mix;
    }

    /// <summary>A thin, bright pierce that descends.</summary>
    private static float[] PikeShot(int v = 0)
    {
        int n = (int)(SampleRate * 0.14f); var buf = new float[n]; float p = 0f;
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; float f = 560f + 1400f * MathF.Exp(-t / 0.05f); p += MathF.Tau * f / SampleRate; buf[i] = MathF.Tanh(MathF.Sin(p) * 1.5f) + 0.3f * SawBL(p, 12); }
        SweepReson(buf, 7000f, 1800f, 3.6f, 0.5f); SoftClip(buf, 1.7f);
        for (int i = 0; i < n; i++) buf[i] *= MathF.Exp(-(i / (float)SampleRate) / 0.05f);
        MixInto(buf, Snap(7400f, 0.01f, 0.5f, 5 + v * 5), 0, 1f);
        float[] mix = Reverb(buf, 0.12f, 0.24f, 1f); Limit(mix, 0.95f); return mix;
    }

    // ===== LAYERED IMPACTS (a sharp transient CRACK + a sub/low BOOM body + a broadband DEBRIS tail) =====

    /// <summary>LAYER 1 — a sharp transient: a high-passed noise burst + a short high ping.</summary>
    private static float[] Crack(int n, float bright, float dur, float gain, int seed)
    {
        int m = Math.Min((int)(SampleRate * dur), n);
        var burst = new float[m];
        for (int i = 0; i < m; i++) { float t = i / (float)SampleRate; burst[i] = Noise(t + seed * 0.013f) * MathF.Exp(-t / 0.0022f); }
        burst = HighPass(burst, bright * 0.6f);
        var outBuf = new float[n];
        for (int i = 0; i < m; i++) { float t = i / (float)SampleRate; outBuf[i] = burst[i] * gain + MathF.Sin(MathF.Tau * bright * t) * MathF.Exp(-t / 0.003f) * gain * 0.35f; }
        return outBuf;
    }

    /// <summary>LAYER 2 — the deep sub+low BOOM (the weight): a fast pitch plunge body + a sub sine, soft-clipped.</summary>
    private static float[] Boom(int n, float f0, float f1, float tau, float sub, float gain)
    {
        var outBuf = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = f1 + (f0 - f1) * MathF.Exp(-t / 0.02f); ph += MathF.Tau * f / SampleRate;
            float body = MathF.Sin(ph) * MathF.Exp(-t / tau);
            float subv = MathF.Sin(MathF.Tau * sub * t) * MathF.Exp(-t / (tau * 1.3f)) * 0.7f;
            outBuf[i] = SoftClipSample(body + subv, 1.8f) * gain;
        }

        return outBuf;
    }

    /// <summary>LAYER 3 — a band of DEBRIS/crackle ringing out (the tail): band-passed noise with a quick fade-in.</summary>
    private static float[] Debris(int n, float lo, float hi, float tau, float gain, int seed)
    {
        var nz = new float[n];
        for (int i = 0; i < n; i++) nz[i] = Noise(i / (float)SampleRate + seed * 0.013f);
        nz = HighPass(nz, lo); LowPass(nz, hi, 1);
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; nz[i] *= MathF.Exp(-t / tau) * gain * (0.35f + 0.65f * Math.Clamp(t / 0.02f, 0f, 1f)); }
        return nz;
    }

    /// <summary>A hull hit (FTL ~70% sub/low + a debris tail): a thud + a low body + some debris. seed varies the noise.</summary>
    private static float[] HullHit(int seed)
    {
        int n = (int)(SampleRate * 1.2f);
        var outBuf = Crack(n, 3000f, 0.012f, 0.35f, seed);
        MixInto(outBuf, Boom(n, 240f, 150f, 0.20f, 85f, 0.5f), 0, 1f);
        MixInto(outBuf, Debris(n, 200f, 2800f, 0.42f, 0.6f, seed + 1), 0, 1f);
        SoftClip(outBuf, 1.1f);
        float[] mix = Reverb(outBuf, 0.22f, 0.18f, 1f); Limit(mix, 0.97f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A shield layer popping: a low wobble swell (slow attack) + a light contact tick.</summary>
    private static float[] ShieldHit(int v = 0)
    {
        int n = (int)(SampleRate * 0.9f); var tone = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = 300f + 110f * MathF.Sin(MathF.Tau * 12f * t); ph += MathF.Tau * f / SampleRate;
            float env = Math.Clamp(t / 0.08f, 0f, 1f) * MathF.Exp(-t / 0.30f);
            tone[i] = MathF.Tanh(MathF.Sin(ph) * 1.4f) * env;   // soft_square (non-normalized, like the lab) under its swell envelope
        }

        ResonantLowPass(tone, 620f, 2.5f);
        var outBuf = new float[n];
        for (int i = 0; i < n; i++) outBuf[i] = tone[i] * 0.6f;
        MixInto(outBuf, Crack(n, 1600f, 0.008f, 0.12f, 30 + v * 5), 0, 1f);
        SoftClip(outBuf, 1.3f);
        float[] mix = Reverb(outBuf, 0.18f, 0.20f, 1f); Limit(mix, 0.95f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A heavy round (missile/bomb/kinetic) landing on the hull: a low-bright crack + a deep punchy boom +
    /// a short low debris tail. Layered, but kept short + sub-weighted so it lands per-hit (the long 2-s breakup
    /// boom is held for an actual kill).</summary>
    private static float[] HeavyBoom(int v = 0)
    {
        int n = (int)(SampleRate * 0.6f);
        var outBuf = Crack(n, 3000f, 0.014f, 0.6f, 40 + v * 5);                  // a present crack so it reads as an impact, not just a sub
        MixInto(outBuf, Boom(n, 240f, 95f, 0.30f, 55f, 0.5f), 0, 1f);    // a deep boom that still lands above the sub floor
        MixInto(outBuf, Debris(n, 180f, 2400f, 0.40f, 0.5f, 41 + v * 5), 0, 1f); // low-mid body so it has weight on small speakers too
        SoftClip(outBuf, 1.15f);
        float[] mix = Reverb(outBuf, 0.20f, 0.18f, 1f); Limit(mix, 0.97f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>An ion round landing: a bright electric crack + a bitcrushed warble zap decaying fast + a little debris.</summary>
    private static float[] IonHit(int v = 0)
    {
        int n = (int)(SampleRate * 0.3f); var z = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = 1300f + 200f * MathF.Sin(MathF.Tau * 90f * t); ph += MathF.Tau * f / SampleRate;
            z[i] = MathF.Tanh(MathF.Sin(ph) * 1.6f) + 0.3f * SawBL(ph, 10);
        }

        SweepReson(z, 3000f, 1200f, 3.2f, 0.7f); BitCrush(z, 8);
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; z[i] *= MathF.Exp(-t / 0.12f) * (0.7f + 0.3f * MathF.Sin(MathF.Tau * 160f * t)); }
        var outBuf = new float[n];
        for (int i = 0; i < n; i++) outBuf[i] = z[i] * 0.6f;
        MixInto(outBuf, Crack(n, 4000f, 0.010f, 0.35f, 50 + v * 5), 0, 1f);
        MixInto(outBuf, Debris(n, 600f, 4000f, 0.12f, 0.3f, 51 + v * 5), 0, 1f);
        SoftClip(outBuf, 1.4f);
        float[] mix = Reverb(outBuf, 0.14f, 0.20f, 1f); Limit(mix, 0.95f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A fire round igniting on the hull: a low whoosh + a small boom + a bright crackle tail.</summary>
    private static float[] FireHit(int v = 0)
    {
        int n = (int)(SampleRate * 0.32f);
        var whoosh = new float[n];
        for (int i = 0; i < n; i++) whoosh[i] = Noise(i / (float)SampleRate + 60f + v * 0.37f);
        LowPass(whoosh, 3200f, 2);                                       // a brighter whoosh — fire reads in the mids, not the sub
        var outBuf = new float[n];
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; outBuf[i] = whoosh[i] * 1.3f * (Math.Clamp(t / 0.02f, 0f, 1f) * MathF.Exp(-t / 0.16f)); }
        MixInto(outBuf, Boom(n, 150f, 95f, 0.10f, 55f, 0.18f), 0, 1f);   // just a small thump under the flames, not a sub bomb
        MixInto(outBuf, Debris(n, 1400f, 7000f, 0.18f, 0.6f, 61 + v * 5), 0, 1f); // the loud bright crackle is the body of the fire
        SoftClip(outBuf, 1.2f);
        float[] mix = Reverb(outBuf, 0.14f, 0.18f, 1f); Limit(mix, 0.95f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A flak/scatter round landing: a crack + a loud mid debris burst + a light boom (~0.6 s).</summary>
    private static float[] FlakImpact(int v = 0)
    {
        int n = (int)(SampleRate * 0.6f);
        var outBuf = Crack(n, 3500f, 0.012f, 0.5f, 25 + v * 5);
        MixInto(outBuf, Boom(n, 270f, 130f, 0.10f, 110f, 0.30f), 0, 1f);
        MixInto(outBuf, Debris(n, 350f, 3000f, 0.30f, 0.70f, 26 + v * 5), 0, 1f);
        SoftClip(outBuf, 1.1f);
        float[] mix = Reverb(outBuf, 0.16f, 0.22f, 1f); Limit(mix, 0.97f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>The big ship-breakup explosion: a small boom + a LOUD bright debris crackle + a low rumble (~2 s,
    /// debris-heavy like FTL). Held for an actual kill, not per-hit.</summary>
    private static float[] Explosion()
    {
        int n = (int)(SampleRate * 2.0f);
        var outBuf = Crack(n, 5200f, 0.016f, 0.5f, 22);
        MixInto(outBuf, Boom(n, 150f, 46f, 0.5f, 38f, 0.32f), 0, 1f);
        MixInto(outBuf, Debris(n, 450f, 7800f, 0.9f, 0.9f, 23), 0, 1f);
        MixInto(outBuf, Debris(n, 130f, 480f, 1.2f, 0.4f, 24), 0, 1f);
        SoftClip(outBuf, 1.1f);
        float[] mix = Reverb(outBuf, 0.30f, 0.20f, 1f); Limit(mix, 0.97f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>Shields fully COLLAPSING — a bright electric shimmer (fundamental + a fifth + an octave) that falls
    /// and dies + a crackle (FTL's shield_down1). A distinct STATE sting, separate from the per-hit ripple.</summary>
    private static float[] ShieldDown()
    {
        int n = (int)(SampleRate * 0.5f); var tone = new float[n]; float p1 = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = 180f + 880f * MathF.Exp(-t / 0.18f); p1 += MathF.Tau * f / SampleRate;
            float env = Math.Clamp(t / 0.005f, 0f, 1f) * MathF.Exp(-t / 0.22f);
            tone[i] = (MathF.Sin(p1) + 0.4f * MathF.Sin(1.5f * p1) + 0.2f * MathF.Sin(2f * p1)) * env * 0.5f;
        }

        var crackle = new float[n];
        for (int i = 0; i < n; i++) crackle[i] = Noise(i / (float)SampleRate + 80f);
        crackle = HighPass(crackle, 2500f);
        for (int i = 0; i < n; i++) tone[i] += crackle[i] * MathF.Exp(-(i / (float)SampleRate) / 0.08f) * 0.25f;
        ResonantLowPass(tone, 3000f, 1.5f); SoftClip(tone, 1.3f);
        float[] mix = Reverb(tone, 0.18f, 0.22f, 1f); Limit(mix, 0.9f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>Shields coming back ONLINE — a rising bloom (fundamental + octave + a twelfth) that settles, with a
    /// soft shimmer chime on top (FTL's shield_up1).</summary>
    private static float[] ShieldUp()
    {
        int n = (int)(SampleRate * 0.5f); var outBuf = new float[n]; float p1 = 0f, ps = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = 200f + 520f * Math.Clamp(t / 0.25f, 0f, 1f);
            p1 += MathF.Tau * f / SampleRate; ps += MathF.Tau * 1400f / SampleRate;
            float tone = MathF.Sin(p1) + 0.35f * MathF.Sin(2f * p1) + 0.15f * MathF.Sin(3f * p1);
            float shimmer = MathF.Sin(ps) * MathF.Exp(-MathF.Max(t - 0.2f, 0f) / 0.2f) * 0.12f;
            float env = Math.Clamp(t / 0.04f, 0f, 1f) * MathF.Exp(-MathF.Max(t - 0.22f, 0f) / 0.22f);
            outBuf[i] = (tone * 0.5f + shimmer) * env;
        }

        ResonantLowPass(outBuf, 3500f, 1.4f); SoftClip(outBuf, 1.2f);
        float[] mix = Reverb(outBuf, 0.2f, 0.24f, 1f); Limit(mix, 0.9f); Normalize(mix, 0.9f); return mix;
    }

    // ===== READY CUES (matched to FTL's measured references) =====

    /// <summary>The jump-cleared bell — matched to FTL's bell.ogg: one mellow strike ~474 Hz, instant attack, a long
    /// ring (a couple of fast-decaying overtones + a tiny noise strike for the mallet), gently resonant-filtered.</summary>
    private static float[] JumpChargedBell()
    {
        int n = (int)(SampleRate * 1.35f); const float f = 474f; var outBuf = new float[n];
        int a = Math.Max(1, (int)(0.0015f * SampleRate));
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float tone = MathF.Sin(MathF.Tau * f * t)
                + 0.28f * MathF.Sin(MathF.Tau * 2f * f * t) * MathF.Exp(-t / 0.25f)
                + 0.08f * MathF.Sin(MathF.Tau * 3.1f * f * t) * MathF.Exp(-t / 0.08f);
            float env = MathF.Exp(-t / 0.48f) * (i < a ? i / (float)a : 1f);
            outBuf[i] = tone * env * 0.42f;
        }

        int m = (int)(0.01f * SampleRate);
        var strike = new float[m];
        for (int i = 0; i < m; i++) { float t = i / (float)SampleRate; strike[i] = Noise(t + 3f) * MathF.Exp(-t / 0.003f); }
        strike = HighPass(strike, 3000f);
        for (int i = 0; i < m; i++) outBuf[i] += strike[i] * 0.15f;
        ResonantLowPass(outBuf, 3200f, 1.0f);
        float[] mix = Reverb(outBuf, 0.32f, 0.22f, 1f); Limit(mix, 0.9f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>The weapon-ready chime — matched to FTL's WeaponReady2: a short RISING chirp 366→754 Hz that swells
    /// to ~0.12 s then releases (+ an octave for sheen).</summary>
    private static float[] WeaponReadyChime()
    {
        int n = (int)(SampleRate * 0.42f); var outBuf = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = 366f + (754f - 366f) * Math.Clamp(t / 0.30f, 0f, 1f); ph += MathF.Tau * f / SampleRate;
            float tone = MathF.Sin(ph) + 0.3f * MathF.Sin(2f * ph);
            float env = Math.Clamp(t / 0.12f, 0f, 1f) * MathF.Exp(-MathF.Max(t - 0.12f, 0f) / 0.18f);
            outBuf[i] = tone * env * 0.4f;
        }

        ResonantLowPass(outBuf, 4000f, 1.5f);
        float[] mix = Reverb(outBuf, 0.18f, 0.22f, 1f); Limit(mix, 0.9f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>The looping engine rumble — richer now: a slow 0.5 Hz BEAT between two near sub-tones (55/55.5 Hz)
    /// for a living, breathing movement, with an octave + a fifth for warmth and a hair of upper body. A 2 s loop
    /// where every partial completes a whole number of cycles (and the swell LFO one full cycle), so the seam is
    /// mathematically click-free. No raw noise (it can't loop seamlessly) and nothing above 220 Hz — still
    /// deliberately LOW and felt, never a whine. tanh glues it; the limiter keeps the sub from clipping.</summary>
    private static float[] EngineBed()
    {
        float[] engine = Render(2.0f, t =>
            (Sine(t, 55f) * 0.55f + Sine(t, 55.5f) * 0.40f          // the slow beat = gentle movement
             + Sine(t, 110f) * 0.18f + Sine(t, 82.5f) * 0.10f       // octave + a fifth for warmth
             + Sine(t, 220f) * 0.04f)                               // a hair of upper body
            * (0.9f + 0.1f * Sine(t, 0.5f)));                       // a slow seamless swell
        SoftClip(engine, 1.2f);
        Limit(engine, 0.85f);
        return engine;
    }

    // ===== ALARMS + ATMOSPHERE (each alarm its own personality; the air whooshes voice a room venting vs. filling) =====

    /// <summary>Fire alarm: an urgent, bright, fast two-tone klaxon (9 Hz alternation) with a noise edge — hot + immediate.</summary>
    private static float[] AlarmFire()
    {
        int n = (int)(SampleRate * 1.0f); var tone = new float[n]; var amp = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = MathF.Sin(MathF.Tau * 9f * t) > 0f ? 1170f : 815f; ph += MathF.Tau * f / SampleRate;
            tone[i] = MathF.Tanh(MathF.Sin(ph) * 1.7f) * 0.5f + MathF.Sin(ph * 2f) * 0.08f;
            amp[i] = 0.55f + 0.45f * MathF.Abs(MathF.Sin(MathF.Tau * 9f * t));
        }

        var edge = new float[n];
        for (int i = 0; i < n; i++) edge[i] = Noise(i / (float)SampleRate + 70f);
        edge = HighPass(edge, 4000f);
        var outBuf = new float[n];
        for (int i = 0; i < n; i++) outBuf[i] = (tone[i] + edge[i] * 0.05f) * amp[i];
        ResonantLowPass(outBuf, 3200f, 1.6f); SoftClip(outBuf, 1.3f);
        float[] mix = Reverb(outBuf, 0.12f, 0.12f, 1f); Limit(mix, 0.9f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>Low-hull alarm: a deep, slow, ominous warble + a sub, swept resonant-low — the ship is failing.</summary>
    private static float[] AlarmLowHull()
    {
        int n = (int)(SampleRate * 1.4f); var buf = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = 138f + 16f * MathF.Sin(MathF.Tau * 5f * t); ph += MathF.Tau * f / SampleRate;
            float tone = MathF.Tanh(MathF.Sin(ph) * 1.3f) * 0.5f + MathF.Sin(MathF.Tau * 69f * t) * 0.32f;
            float amp = 0.45f + 0.55f * (0.5f + 0.5f * MathF.Sin(MathF.Tau * 1.7f * t));
            buf[i] = tone * amp;
        }

        SweepReson(buf, 900f, 520f, 2.0f, 1f); SoftClip(buf, 1.5f);
        float[] mix = Reverb(buf, 0.2f, 0.16f, 1f); Limit(mix, 0.9f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>Boarder alarm: a hostile, gritty (bitcrushed) mid tone that bites downward on each ~0.34 s pulse.</summary>
    private static float[] AlarmBoarders()
    {
        int n = (int)(SampleRate * 1.1f); var buf = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float pp = (t % 0.34f) / 0.34f; float f = 640f - 180f * pp; ph += MathF.Tau * f / SampleRate;
            buf[i] = SawBL(ph, 20) * 0.5f + MathF.Tanh(MathF.Sin(ph) * 1.6f) * 0.3f;
        }

        BitCrush(buf, 6);
        for (int i = 0; i < n; i++) { float pp = (i / (float)SampleRate % 0.34f) / 0.34f; buf[i] *= MathF.Pow(Math.Clamp(1f - pp * 1.1f, 0f, 1f), 0.6f); }
        ResonantLowPass(buf, 2200f, 2.2f); SoftClip(buf, 1.4f);
        float[] mix = Reverb(buf, 0.14f, 0.16f, 1f); Limit(mix, 0.9f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>Poison alarm: a sickly, queasy detuned beating pair (379/392 Hz) with a slow pitch wander + a toxic hiss.</summary>
    private static float[] AlarmPoison()
    {
        int n = (int)(SampleRate * 1.2f); var buf = new float[n]; float pa = 0f, pb = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float wob = 1f + 0.012f * MathF.Sin(MathF.Tau * 3.1f * t);
            pa += MathF.Tau * 379f * wob / SampleRate; pb += MathF.Tau * 392f * wob / SampleRate;
            buf[i] = MathF.Tanh((MathF.Sin(pa) + MathF.Sin(pb)) * 1.2f) * 0.4f;
        }

        var hiss = new float[n];
        for (int i = 0; i < n; i++) hiss[i] = Noise(i / (float)SampleRate + 71f);
        hiss = HighPass(hiss, 1800f); LowPass(hiss, 6000f, 1);
        var outBuf = new float[n];
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; float amp = 0.6f + 0.4f * (0.5f + 0.5f * MathF.Sin(MathF.Tau * 2.3f * t)); outBuf[i] = buf[i] * amp + hiss[i] * 0.06f; }
        ResonantLowPass(outBuf, 2400f, 1.8f); SoftClip(outBuf, 1.2f);
        float[] mix = Reverb(outBuf, 0.16f, 0.18f, 1f); Limit(mix, 0.9f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>Depressurize whoosh: noise whose resonant cutoff falls 9 k→500 Hz as the room evacuates, + a falling
    /// escape whistle, decaying — air rushing OUT to space.</summary>
    private static float[] AirVent()
    {
        int n = (int)(SampleRate * 0.8f);
        var body = new float[n];
        for (int i = 0; i < n; i++) body[i] = Noise(i / (float)SampleRate + 72f);
        SweepReson(body, 9000f, 500f, 1.2f, 0.7f);
        var outBuf = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float wf = 3000f - 2400f * Math.Clamp(t / 0.6f, 0f, 1f); ph += MathF.Tau * wf / SampleRate;
            float whistle = MathF.Sin(ph) * MathF.Exp(-t / 0.4f) * 0.08f;
            float amp = Math.Clamp(t / 0.02f, 0f, 1f) * MathF.Exp(-t / 0.45f);
            outBuf[i] = (body[i] + whistle) * amp;
        }

        float[] mix = Reverb(outBuf, 0.12f, 0.14f, 1f); Limit(mix, 0.9f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>Re-pressurize whoosh: noise whose resonant cutoff rises 500→6.5 k Hz (muffled→full), swelling then
    /// settling, capped by a soft low pressure thud — air rushing IN.</summary>
    private static float[] AirFill()
    {
        int n = (int)(SampleRate * 0.8f);
        var body = new float[n];
        for (int i = 0; i < n; i++) body[i] = Noise(i / (float)SampleRate + 73f);
        SweepReson(body, 500f, 6500f, 1.1f, 1.4f);
        var outBuf = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float amp = Math.Clamp(t / 0.18f, 0f, 1f) * MathF.Exp(-MathF.Max(t - 0.2f, 0f) / 0.4f);
            float tf = 120f - 40f * Math.Clamp(t / 0.1f, 0f, 1f); ph += MathF.Tau * tf / SampleRate;
            float thud = MathF.Sin(ph) * MathF.Exp(-t / 0.12f) * 0.25f;
            outBuf[i] = body[i] * amp * 0.9f + thud;
        }

        float[] mix = Reverb(outBuf, 0.12f, 0.14f, 1f); Limit(mix, 0.9f); Normalize(mix, 0.9f); return mix;
    }

    // ===== CREW VOICES (a glottal source through resonant FORMANTS = a stylized voice; matched to FTL's measured crew) =====

    /// <summary>A voiced glottal source at a (possibly gliding) pitch: a band-limited saw + a warm soft-square — the
    /// raw buzz the formants then shape into a vowel.</summary>
    private static float[] Glottal(Func<float, float> freq, int n)
    {
        var outBuf = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate; ph += MathF.Tau * MathF.Max(0f, freq(t)) / SampleRate;
            outBuf[i] = SawBL(ph, 20) * 0.7f + MathF.Tanh(MathF.Sin(ph) * 1.4f) * 0.3f;   // soft_square = non-normalized tanh, like the lab
        }

        return outBuf;
    }

    /// <summary>Sum a few resonant-lowpass peaks (center, amp, q) over a source = a crude but convincing vowel.</summary>
    private static float[] Formants(float[] src, (float f, float amp, float q)[] specs)
    {
        var outBuf = new float[src.Length];
        foreach ((float f, float amp, float q) in specs)
        {
            var band = (float[])src.Clone();
            ResonantLowPass(band, f, q);
            for (int i = 0; i < outBuf.Length; i++) outBuf[i] += band[i] * amp;
        }

        return outBuf;
    }

    /// <summary>A death cry: a descending "ah" vowel with a breath under it.</summary>
    private static float[] CrewDown()
    {
        int n = (int)(SampleRate * 0.5f);
        float[] voc = Formants(Glottal(t => 420f - 170f * Math.Clamp(t / 0.45f, 0f, 1f), n),
            new[] { (650f, 0.5f, 6f), (1080f, 0.35f, 6f), (2600f, 0.15f, 5f) });
        var breath = new float[n];
        for (int i = 0; i < n; i++) breath[i] = Noise(i / (float)SampleRate + 60f);
        breath = HighPass(breath, 2000f);
        var outBuf = new float[n];
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float env = Math.Clamp(t / 0.02f, 0f, 1f) * MathF.Exp(-t / 0.32f);
            outBuf[i] = SoftClipSample(voc[i] * env * 0.5f, 1.2f) + breath[i] * MathF.Exp(-t / 0.10f) * 0.05f;
        }

        float[] mix = Reverb(outBuf, 0.16f, 0.18f, 1f); Limit(mix, 0.9f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A quick wince "ungh".</summary>
    private static float[] CrewWound()
    {
        int n = (int)(SampleRate * 0.2f);
        float[] voc = Formants(Glottal(t => 380f - 120f * Math.Clamp(t / 0.18f, 0f, 1f), n),
            new[] { (700f, 0.5f, 6f), (1150f, 0.35f, 6f) });
        var outBuf = new float[n];
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; outBuf[i] = SoftClipSample(voc[i] * Math.Clamp(t / 0.012f, 0f, 1f) * MathF.Exp(-t / 0.10f) * 0.5f, 1.2f); }
        float[] mix = Reverb(outBuf, 0.12f, 0.14f, 1f); Limit(mix, 0.9f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A short neutral "uh".</summary>
    private static float[] BarkHuman()
    {
        int n = (int)(SampleRate * 0.13f);
        float[] voc = Formants(Glottal(t => 210f - 20f * Math.Clamp(t / 0.13f, 0f, 1f), n),
            new[] { (650f, 0.5f, 7f), (1100f, 0.4f, 7f) });
        var outBuf = new float[n];
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; outBuf[i] = SoftClipSample(voc[i] * Math.Clamp(t / 0.012f, 0f, 1f) * MathF.Exp(-t / 0.09f) * 0.5f, 1.2f); }
        float[] mix = Reverb(outBuf, 0.08f, 0.12f, 1f); Limit(mix, 0.85f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A robotic vocoded blip: brighter formants + bitcrush + a 2-step pitch.</summary>
    private static float[] BarkEngi()
    {
        int n = (int)(SampleRate * 0.15f);
        float[] voc = Formants(Glottal(t => 240f + 40f * (MathF.Sin(MathF.Tau * 40f * t) > 0f ? 1f : 0f), n),
            new[] { (900f, 0.5f, 8f), (1600f, 0.4f, 8f) });
        BitCrush(voc, 7);
        var outBuf = new float[n];
        for (int i = 0; i < n; i++) { float t = i / (float)SampleRate; outBuf[i] = SoftClipSample(voc[i] * Math.Clamp(t / 0.008f, 0f, 1f) * MathF.Exp(-t / 0.11f) * 0.45f, 1.2f); }
        float[] mix = Reverb(outBuf, 0.08f, 0.12f, 1f); Limit(mix, 0.85f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A clicky chitter: a vowel gated into rapid clicks + a hiss.</summary>
    private static float[] BarkMantis()
    {
        int n = (int)(SampleRate * 0.14f);
        float[] voc = Formants(Glottal(t => 320f - 40f * Math.Clamp(t / 0.14f, 0f, 1f), n),
            new[] { (800f, 0.5f, 7f), (1500f, 0.4f, 6f) });
        var hiss = new float[n];
        for (int i = 0; i < n; i++) hiss[i] = Noise(i / (float)SampleRate + 61f);
        hiss = HighPass(hiss, 3000f);
        var outBuf = new float[n];
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float gate = MathF.Sin(MathF.Tau * 55f * t) > 0f ? 1f : 0f;
            float v = voc[i] * gate + hiss[i] * gate * MathF.Exp(-t / 0.10f) * 0.15f;
            outBuf[i] = SoftClipSample(v * Math.Clamp(t / 0.008f, 0f, 1f) * MathF.Exp(-t / 0.10f) * 0.5f, 1.3f);
        }

        float[] mix = Reverb(outBuf, 0.08f, 0.12f, 1f); Limit(mix, 0.85f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A deep gravelly rumble.</summary>
    private static float[] BarkRock()
    {
        int n = (int)(SampleRate * 0.2f);
        float[] voc = Formants(Glottal(t => 120f - 25f * Math.Clamp(t / 0.2f, 0f, 1f), n),
            new[] { (400f, 0.6f, 5f), (800f, 0.3f, 5f) });
        var gravel = new float[n];
        for (int i = 0; i < n; i++) gravel[i] = Noise(i / (float)SampleRate + 62f);
        LowPass(gravel, 600f, 2);
        var outBuf = new float[n];
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float env = Math.Clamp(t / 0.02f, 0f, 1f) * MathF.Exp(-t / 0.15f);
            outBuf[i] = SoftClipSample(voc[i] * env * 0.5f + gravel[i] * MathF.Exp(-t / 0.14f) * 0.2f, 1.4f);
        }

        float[] mix = Reverb(outBuf, 0.12f, 0.16f, 1f); Limit(mix, 0.88f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>A bright energy vocal: rising, shimmery (an octave-triple sheen on top).</summary>
    private static float[] BarkZoltan()
    {
        int n = (int)(SampleRate * 0.16f);
        float[] voc = Formants(Glottal(t => 400f + 60f * Math.Clamp(t / 0.16f, 0f, 1f), n),
            new[] { (1400f, 0.5f, 6f), (2600f, 0.3f, 5f) });
        var outBuf = new float[n]; float ph = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)SampleRate;
            float f = 400f + 60f * Math.Clamp(t / 0.16f, 0f, 1f); ph += MathF.Tau * (f * 3f) / SampleRate;
            float shimmer = MathF.Sin(ph) * MathF.Exp(-t / 0.10f) * 0.1f;
            float env = Math.Clamp(t / 0.006f, 0f, 1f) * MathF.Exp(-t / 0.11f);
            outBuf[i] = SoftClipSample((voc[i] + shimmer) * env * 0.45f, 1.2f);
        }

        float[] mix = Reverb(outBuf, 0.12f, 0.20f, 1f); Limit(mix, 0.85f); Normalize(mix, 0.9f); return mix;
    }

    /// <summary>Scale a buffer so its peak sits exactly at <paramref name="peak"/> (up OR down) — the lab's per-file
    /// normalize, so the quieter voiced/impact cues land at a consistent level. (<see cref="Limit"/> only scales down.)</summary>
    private static void Normalize(float[] buf, float peak)
    {
        float pk = 0f;
        foreach (float v in buf) pk = MathF.Max(pk, MathF.Abs(v));
        if (pk > 1e-9f)
        {
            float g = peak / pk;
            for (int i = 0; i < buf.Length; i++) buf[i] *= g;
        }
    }

    /// <summary>Per-sample tanh soft-clip (normalized) — the scalar form of <see cref="SoftClip"/>.</summary>
    private static float SoftClipSample(float x, float drive) => MathF.Tanh(x * drive) / MathF.Tanh(drive);

    /// <summary>Headless DEBUG dump: render the new procedural weapon voices straight to 16-bit mono WAVs
    /// (no window / audio device needed), so the C# synthesis can be A/B'd against the Python lab versions.
    /// Invoked via the <c>--dump-sfx &lt;dir&gt;</c> command line.</summary>
    public static void DumpSfx(string dir)
    {
        System.IO.Directory.CreateDirectory(dir);
        (string name, float[] buf)[] items =
        {
            ("laser", LaserShot(false)), ("enemy-laser", LaserShot(true)), ("beam", BeamShot()),
            ("ion", IonShot()), ("fire", FireShot()), ("flak", FlakShot()),
            ("kinetic", KineticShot()), ("missile", MissileShot()), ("pike", PikeShot()),
            // layered impacts
            ("hull-hit", HullHit(20)), ("shield-hit", ShieldHit()), ("heavy-boom", HeavyBoom()),
            ("ion-hit", IonHit()), ("fire-hit", FireHit()), ("flak-impact", FlakImpact()), ("explosion", Explosion()),
            // crew voices
            ("crew-down", CrewDown()), ("crew-wound", CrewWound()), ("bark-human", BarkHuman()),
            ("bark-engi", BarkEngi()), ("bark-mantis", BarkMantis()), ("bark-rock", BarkRock()), ("bark-zoltan", BarkZoltan()),
            // ready cues
            ("jump-charged", JumpChargedBell()), ("weapon-ready", WeaponReadyChime()),
            // alarms + atmosphere
            ("alarm-fire", AlarmFire()), ("alarm-lowhull", AlarmLowHull()), ("alarm-boarders", AlarmBoarders()),
            ("alarm-poison", AlarmPoison()), ("air-vent", AirVent()), ("air-fill", AirFill()),
            ("engine-bed", EngineBed()),
            // shield state stings
            ("shield-down", ShieldDown()), ("shield-up", ShieldUp()),
            // variant-pool proof: three flak shots pulled from the pool must each differ
            ("flak-var0", FlakShot(0)), ("flak-var1", FlakShot(1)), ("flak-var2", FlakShot(2)),
        };
        foreach ((string name, float[] buf) in items)
        {
            WriteWav(System.IO.Path.Combine(dir, "cs-" + name + ".wav"), buf);
            System.Console.WriteLine($"cs-{name}: {buf.Length / (float)SampleRate:0.00}s");
        }
    }

    private static void WriteWav(string path, float[] buf)
    {
        int dataBytes = buf.Length * 2;
        using var w = new System.IO.BinaryWriter(System.IO.File.Create(path));
        w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + dataBytes);
        w.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
        w.Write(System.Text.Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(SampleRate); w.Write(SampleRate * 2); w.Write((short)2); w.Write((short)16);
        w.Write(System.Text.Encoding.ASCII.GetBytes("data")); w.Write(dataBytes);
        foreach (float v in buf) w.Write((short)(Math.Clamp(v, -1f, 1f) * 32767f));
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
