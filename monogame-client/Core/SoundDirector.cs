using Microsoft.Xna.Framework.Audio;

namespace LanternFlight.MonoGame.Core;

/// <summary>
/// Mixes the authored flight bank with procedural controls and system feedback.
/// Watches the simulation each frame and voices weapon fire,
/// impacts, the firing-solution alarm, pause ticks, jumps, and run outcomes.
/// Construction is fail-soft: with no audio device the game stays silent and alive.
/// Sample recipes live in SoundSynthesis; offline studies and exports live in SoundAuditions.
/// </summary>
public sealed partial class SoundDirector
{
    internal readonly SimulationHost _host;

    // Weapon + impact voices are POOLS of 3 variants each, picked at random per shot — exactly how FTL works,
    // where every category ships 3 samples (laser_3/3b/3c, kernel_launch1/2/3, IonHitShip1/2/3) so a volley
    // never machine-guns the same sample. Variants differ in their noise/transient SEED; a small per-shot pitch
    // jitter rides on top. Laser (and any non-weapon pulse) falls back to the generic _playerFire/_enemyFire pool.
    internal readonly SoundEffect[] _playerFire;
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
    private readonly FlightSoundBank _flightSounds = new();
    private readonly SoundEffect[] _fireBomb, _impactBoomFar, _impactIonShield;
    private readonly SoundEffect _contactJump;
    private readonly SoundEffect _jump;
    private readonly SoundEffect _jumpPull;
    private readonly SoundEffect _jumpReady;     // the FTL "you're cleared to jump" bell (matched to FTL's bell.ogg)
    private readonly SoundEffect _salvage;
    private readonly SoundEffect _victory;
    private readonly SoundEffect _defeat;
    private readonly SoundEffect _retune;
    private readonly SoundEffect _hailSting;
    private readonly SoundEffect _teletype;
    private readonly SoundEffect _commSquawk;
    private readonly SoundEffect[] _crewWound;
    private readonly SoundEffect[] _crewDown;
    internal readonly SoundEffect _o2Alarm;       // life-support warning when air runs low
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
    internal readonly SoundEffectInstance? _engineHum;
    private bool _bedStarted;
    internal float _engineVol;

    private GamePhase _previousPhase;
    private bool _previousPaused;
    private float _previousCharge;
    private int _previousBeaconIndex;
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
    private int _previousShieldLayers = -1;              // full player shield layers last frame (-1 = uninitialised); rings the down/up stings on a change to/from zero

    private SoundDirector(SimulationHost host)
    {
        _host = host;
        _previousPhase = host.State.Phase;
        _previousBeaconIndex = host.State.BeaconIndex;
        _previousScrap = host.State.Ship?.Scrap ?? 0;

        _playerFire = _flightSounds.Variants("laser");
        _enemyFire = _flightSounds.Variants("enemy-laser");
        _impactEnemy = _flightSounds.Variants("hull-hit-far");
        _impactShip = _flightSounds.Variants("hull-hit");
        _fireBeam = _flightSounds.Variants("beam");
        _fireIon = _flightSounds.Variants("ion");
        _fireFire = _flightSounds.Variants("fire");
        _fireFlak = _flightSounds.Variants("flak");
        _fireKinetic = _flightSounds.Variants("kinetic");
        _fireMissile = _flightSounds.Variants("missile");
        _fireBomb = _flightSounds.Variants("bomb");
        _firePike = _flightSounds.Variants("pike");
        _impactShield = _flightSounds.Variants("shield-hit");
        _impactBoom = _flightSounds.Variants("heavy-boom");
        _impactBoomFar = _flightSounds.Variants("heavy-boom-far");
        _impactIonShield = _flightSounds.Variants("ion-shield-hit");
        _impactIonHit = _flightSounds.Variants("ion-hit");
        _impactFireHit = _flightSounds.Variants("fire-hit");
        _impactFlak = _flightSounds.Variants("flak-impact");
        _crewWound = _flightSounds.Variants("crew-wound");
        _crewDown = _flightSounds.Variants("crew-down");

        _shipExplode = _flightSounds.Load("explosion");
        _shieldDown = _flightSounds.Load("shield-down");
        _shieldUp = _flightSounds.Load("shield-up");
        _lockAlarm = _flightSounds.Load("lock-alarm");
        _pauseTick = _flightSounds.Load("pause-tick");
        _jump = _flightSounds.Load("jump");
        _contactJump = _flightSounds.Load("contact-jump");
        _jumpPull = _flightSounds.Load("jump-pull");
        _jumpReady = _flightSounds.Load("jump-ready");
        _salvage = _flightSounds.Load("salvage");
        _victory = _flightSounds.Load("victory");
        _defeat = _flightSounds.Load("defeat");
        _retune = _flightSounds.Load("retune");
        _hailSting = _flightSounds.Load("hail");
        _teletype = _flightSounds.Load("teletype");
        _commSquawk = _flightSounds.Load("comm-squawk");
        _o2Alarm = _flightSounds.Load("alarm-oxygen");
        _alarmFire = _flightSounds.Load("alarm-fire");
        _alarmLowHull = _flightSounds.Load("alarm-lowhull");
        _alarmBoarders = _flightSounds.Load("alarm-boarders");
        _alarmPoison = _flightSounds.Load("alarm-poison");
        _airVent = _flightSounds.Load("air-vent");
        _airFill = _flightSounds.Load("air-fill");
        _buy = _flightSounds.Load("purchase");
        _upgrade = _flightSounds.Load("upgrade");
        _barkHuman = _flightSounds.Load("bark-human");
        _barkEngi = _flightSounds.Load("bark-engi");
        _barkMantis = _flightSounds.Load("bark-mantis");
        _barkRock = _flightSounds.Load("bark-rock");
        _barkZoltan = _flightSounds.Load("bark-zoltan");
        _engineHum = TryLoop(_flightSounds.Load("loop-engine-bed"));
        InitializeMechanisms();
        InitializeCabinAudio();
        InitializeDroneDeck();
        InitializeFrontierAudio();
        InitializeSignalAudio();
        InitializeCloakAudio();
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
        PlayControl(_panelKeys, SoundMixLevels.PanelKeyGain);
    }

    /// <summary>A physical key or paddle on the desk being thrown.</summary>
    public void PlayHeavySwitch()
    {
        PlayControl(_switchKeys, SoundMixLevels.IronKeyGain, -.025f);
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

    public void Update(float dt = 1f / 60f, bool cabinActive = true, bool concealWager = false, bool controlForeground = true)
    {
        UpdateEffectVoices(controlForeground);
        UpdateControlAudio(dt, controlForeground);
        UpdatePowerAudio(dt, cabinActive && controlForeground);
        RunState state = _host.State;
        UpdateContactOutcomeSound(dt, cabinActive);
        UpdateCloakAudio(dt, cabinActive && controlForeground && !concealWager);
        UpdateCabinAudio(state, dt, cabinActive);
        UpdateBed(state, dt, cabinActive);
        UpdateFrontierAudio(state, cabinActive);
        if (!cabinActive) { UpdateBridgeSignals(dt, false); return; }
        if (concealWager)
        {
            // The sealed cartridge owns the outcome beat; hull alarms and the defeat sting must not spoil it.
            _previousPhase = state.Phase; _previousScrap = state.Ship?.Scrap ?? 0;
            _previousLowHull = state.Ship is { HullMax: > 0 } s && s.Hull <= s.HullMax * .3f;
            UpdateBridgeSignals(dt, false);
            return;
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
                    PlayPool(_crewWound, 0.28f);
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
            PlayPool(_crewDown, 0.5f);
        }

        _livingCrew = living;
        _lowCrew = lowNow;

        foreach (CombatPulse pulse in _host.Pulses)
        {
            if (PlayContactDeparture(pulse)) continue;
            CombatSoundPlan plan = CombatPresentation.Read(pulse, _host.Sim);
            if (!pulse.FirePlayed && pulse.LocalAge >= 0f)
            {
                pulse.FirePlayed = true;
                // A small per-shot detune spreads a volley; enemy fire sits a touch lower than yours.
                float pitch = (pulse.Shot % 3 - 1) * 0.06f + (pulse.FromEnemy ? -0.18f : 0.04f);
                if (plan.Weapon)
                {
                    PlayBattleCue(FireVoice(pulse.Kind, pulse.FromEnemy), "fire:" + pulse.Kind, .28f * plan.FireGain,
                        Math.Clamp(pitch, -1f, 1f), plan.Pan);
                    if (plan.LocalMount) PlayMountCoupling(pulse.Kind, plan.Pan);
                }
            }

            if (!pulse.ImpactPlayed && pulse.LocalAge >= CombatPulse.TravelSeconds)
            {
                pulse.ImpactPlayed = true;
                if (pulse.Hit)
                {
                    (SoundEffect[] pool, float vol) = ImpactVoice(pulse.Kind, pulse.TargetKey, pulse.FromEnemy);
                    PlayBattleCue(pool, "hit:" + pulse.Kind, vol * plan.ImpactGain, pulse.FromEnemy ? -.12f : 0, plan.ImpactPan);
                    if (pulse.FromEnemy && pulse.TargetKey != "shield-bubble") PlayHullCoupling(plan.ImpactPan);
                }
                else if (pulse.FromEnemy && plan.Weapon) PlayNearMiss(plan.ImpactPan);
            }
        }

        if (state.Phase != _previousPhase)
        {
            switch (state.Phase)
            {
                case GamePhase.Combat:
                    PlayWarning(_lockAlarm, 0.30f);
                    break;
                case GamePhase.Reward when _previousPhase == GamePhase.Combat:
                    if (CombatPresentation.Destroyed(state))
                    {
                        QueueContactBreakupSound();
                    }
                    else
                    {
                        Play(_salvage, 0.40f);
                        Play(_jumpReady, 0.42f);
                    }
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
            PlayWarning(_lockAlarm, 0.28f);
        }

        _previousCharge = charge;

        bool hail = _host.Sim.HasActiveSurrenderOffer() || _host.Sim.PursuitSignal || _host.Sim.HasOpenPursuitHail;
        if (hail && !_previousHail)
        {
            PlayWarning(_hailSting, 0.5f);
        }

        _previousHail = hail;

        int intruders = state.Intruders.Count;
        if (intruders > _previousIntruders)
        {
            PlayWarning(_alarmBoarders, 0.42f);   // a dedicated hostile-boarder klaxon (was the generic lock alarm)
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
            PlayWarning(_o2Alarm, 0.4f);
        }

        _previousLowO2 = lowO2;

        // Hazards aboard, each its own alarm the first frame it crosses into danger (mirrors the dash lamps).
        ShipRuntime? ship = state.Ship;
        bool fire = ship != null && AnyRoomOnFire(ship);
        if (fire && !_previousFire)
        {
            PlayWarning(_alarmFire, 0.4f);
        }

        _previousFire = fire;

        bool poison = ship != null && AnyRoomPoisoned(ship);
        if (poison && !_previousPoison)
        {
            PlayWarning(_alarmPoison, 0.4f);
        }

        _previousPoison = poison;

        bool lowHull = ship is { HullMax: > 0 } && ship.Hull <= ship.HullMax * 0.3f;
        if (lowHull && !_previousLowHull)
        {
            PlayWarning(_alarmLowHull, 0.45f);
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
        int shieldLayers = ship != null ? _host.Sim.PlayerShieldLayersUp : _previousShieldLayers;
        if (_previousShieldLayers < 0)
        {
            _previousShieldLayers = Math.Max(0, shieldLayers);
        }
        else if (ship != null)
        {
            if (shieldLayers == 0 && _previousShieldLayers > 0)
            {
                _shieldDownPending = true;
            }
            else if (shieldLayers > 0 && _previousShieldLayers == 0)
            {
                _shieldDownPending = false;
                Play(_shieldUp, 0.38f);
            }

            _previousShieldLayers = shieldLayers;
        }
        if (_shieldDownPending && !_host.Pulses.Any(p => CombatPresentation.ShieldShot(p) && p.LocalAge < CombatPulse.TravelSeconds))
        { _shieldDownPending = false; Play(_shieldDown, .42f); }

        // A store purchase: scrap dropping while docked at a supplier rings the buy confirm.
        int scrap = state.Ship?.Scrap ?? 0;
        if (scrap < _previousScrap && _host.Sim.IsAtStore)
        {
            Play(_buy, 0.5f);
        }

        _previousScrap = scrap;
        UpdateBridgeSignals(dt, controlForeground);
    }

    /// <summary>
    /// The ambient bed under the desk: a low engine rumble that swells a little in a
    /// fight and a hard burn. Silent in the yard and on the end cards. Volumes are
    /// eased so nothing snaps on or off. Kept quiet and low - presence, not noise.
    /// </summary>
    private void UpdateBed(RunState state, float dt, bool cabinActive)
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
        if (state.LocalTransit is { } transit)
            engineTarget = .035f * MathF.Sin(MathF.PI * Math.Clamp(transit.Elapsed / GameSimulation.LocalTravelSeconds, 0, 1));
        if (state.Phase == GamePhase.Combat)
        {
            engineTarget = _manoeuvreEffort is { } effort ? ManoeuvreEngineGain(effort, _manoeuvrePower) : .055f;
        }

        if (_host.Sim.HardBurnActive)
        {
            engineTarget += 0.04f;
        }

        if (state.FuelDumpRangeTimer > 0f)
        {
            engineTarget += 0.03f;
        }

        if (!cabinActive || state.Paused) engineTarget = 0;
        _engineVol += (engineTarget - _engineVol) * PresentationTiming.Blend(.05f, dt);
        SetLoopVolume(_engineHum, _engineVol * _cloakAcoustics.EngineScale);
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

    private void SetLoopVolume(SoundEffectInstance? instance, float volume)
    {
        if (instance is null)
        {
            return;
        }

        try
        {
            instance.Volume = EffectGain(volume);
        }
        catch
        {
            // Ignore: volume control is best-effort.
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

    /// <summary>The existing weapon-family bank. The caller excludes non-weapon telemetry.</summary>
    private SoundEffect[] FireVoice(string kind, bool fromEnemy) => kind switch
    {
        "beam" => _fireBeam,
        "ion" => _fireIon,
        "fire" => _fireFire,
        "flak" => _fireFlak,
        "kinetic" => _fireKinetic,
        "pike" => _firePike,
        "bomb" => _fireBomb,
        "missile" => _fireMissile,
        _ => fromEnemy ? _enemyFire : _playerFire,
    };

    /// <summary>The impact voice. A shield layer popping rings the same whatever struck it; on a
    /// hull/room the weapon family colours the hit (heavy boom, ion zap, fire crackle, else a thud).</summary>
    private (SoundEffect[] pool, float vol) ImpactVoice(string kind, string targetKey, bool fromEnemy)
    {
        if (targetKey == "shield-bubble")
        {
            return (kind == "ion" ? _impactIonShield : _impactShield, 0.30f);
        }

        return kind switch
        {
            "missile" or "bomb" or "kinetic" or "flashover" => (fromEnemy ? _impactBoom : _impactBoomFar, 0.42f),
            "ion" => (_impactIonHit, 0.30f),
            "fire" => (_impactFireHit, 0.34f),
            "flak" => (_impactFlak, 0.40f),
            _ => (fromEnemy ? _impactShip : _impactEnemy, 0.38f),
        };
    }

    /// <summary>Quantise a float buffer to 16-bit PCM (with a touch of headroom) and wrap it as a SoundEffect.</summary>
    internal static SoundEffect ToEffect(float[] buf)
    {
        var data = new byte[buf.Length * 2];
        for (int i = 0; i < buf.Length; i++)
        {
            short pcm = (short)(Math.Clamp(buf[i], -1f, 1f) * short.MaxValue * 0.92f);
            data[i * 2] = (byte)(pcm & 0xFF);
            data[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
        }

        return new SoundEffect(data, SoundSynthesis.SampleRate, AudioChannels.Mono);
    }
}
