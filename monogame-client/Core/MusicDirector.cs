using Microsoft.Xna.Framework.Audio;
using NAudio.Wave;

namespace LanternFlight.MonoGame.Core;

/// <summary>
/// Plays the user's own music from a local, gitignored <c>music/</c> folder — the FTL way.
///
/// Each track is one composition in two SYNCHRONISED layers. An <c>explore</c> loop plays
/// continuously; when a fight starts, a battle layer fades IN on top at the SAME playback position,
/// so the music blooms into combat seamlessly and settles back when the fight ends — no hard cut, no
/// restart. The layer is, in order of preference:
///   • a <c>combat-stem</c> (ADDITIVE: explore stays full, the stem fades in — explore+stem == battle), or
///   • a full <c>battle</c> loop (CROSSFADE: explore fades down as battle fades up).
/// The two instances are started in the same frame and (for correctly-rendered, equal-length pairs)
/// share the device clock, so the layer stays sample-locked to explore across loops.
///
/// A track holds across a whole SECTOR (beacon jumps within a sector do NOT change it); crossing into
/// a new sector crossfades to the next track. A file whose name contains "title" or "theme" is the
/// MENU theme — it plays on the ship-select screen and is held back from being the FIRST in-game track
/// (so the menu theme and the opening sector differ), though its explore/battle still rotate in later.
///
/// Files are matched by name: "title"/"theme" = menu theme, "battle"/"explore" set the role,
/// "combat"+"stem" is the additive layer, and the "tension"/"overlay"/"full" working stems are ignored.
/// The folder is scanned RECURSIVELY (so organised subfolders work) and de-duplicated by filename.
/// Decoding goes through NAudio/MediaFoundation into a SoundEffect, because MonoGame's Song pipeline
/// cannot read loose files reliably on DesktopGL.
/// </summary>
public sealed partial class MusicDirector : IDisposable
{
    private const float FadeSeconds = 1.2f;       // mood bloom + track crossfade time
    private const float SelectInterval = 0.25f;   // how often desired track/mood is re-evaluated

    private enum Mood { None, Title, Explore, Battle }

    /// <summary>One composition: an explore loop + an optional battle layer (a combat-stem to add, or a
    /// full battle loop to crossfade to). Title and standalone (e.g. Victory) tracks carry no layer.</summary>
    internal sealed class Track
    {
        public required string Key;
        public required string Explore;
        public string? Layer;        // combat-stem (additive) or battle loop (crossfade); null = none
        public bool LayerAdditive;   // true = combat-stem layered over explore; false = explore<->battle crossfade
        public bool IsTitle;
    }

    /// <summary>An old instance crossfading out after a track switch (stopped + disposed when silent).</summary>
    private sealed class Fade
    {
        public required SoundEffectInstance Inst;
        public SoundEffect? Fx;
        public float Gain;
    }

    /// <summary>A track whose files are decoding off-thread; swapped in when both are ready.</summary>
    private sealed class Pending
    {
        public required Track Track;
        public required Task<SoundEffect?> Explore;
        public Task<SoundEffect?>? Layer;
    }

    private static readonly string[] AudioExt = [".ogg", ".mp3", ".wma", ".wav"];

    internal readonly List<Track> _tracks = [];   // game tracks (explore / battle / standalone)
    internal readonly List<Track> _titles = [];   // title-screen / main-theme tracks
    private readonly HashSet<string> _themeKeys = new(StringComparer.OrdinalIgnoreCase);  // songs used as the menu theme
    private readonly List<Fade> _fades = [];     // instances crossfading out
    private readonly SimulationHost _host;

    // The live track: explore always looping, the layer looping under it (additive or crossfade).
    private Track? _track;
    private SoundEffect? _exploreFx;
    private SoundEffect? _layerFx;
    private SoundEffectInstance? _explore;
    private SoundEffectInstance? _layer;
    private float _exploreGain, _exploreTarget;
    private float _layerGain, _layerTarget;

    private Pending? _pending;
    private Mood _mood = Mood.None;
    private int _gameIndex = -1;
    private int _lastSector = int.MinValue;
    private float _select;
    private bool _enabled = true;
    private float _volume = 0.45f;
    private float _transientDuck;

    internal MusicDirector(SimulationHost host) => _host = host;

    public int TrackCount => _tracks.Count + _titles.Count;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
            {
                return;
            }

            _enabled = value;
            if (!value)
            {
                StopAll();
            }
        }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            ApplyVolumes();
        }
    }

    // ----- discovery -----

    private static bool IsAudio(string file) => AudioExt.Contains(Path.GetExtension(file).ToLowerInvariant());

    /// <summary>Finds the drop-in folder by walking up from both the exe dir and the working dir; scans
    /// RECURSIVELY so a folder of organised subfolders (e.g. <c>01-lumentide/…</c>) is found.</summary>
    internal static string? FindMusicDir()
    {
        string? configured = LocalAudioLibrary.FindConfiguredMusic([AppContext.BaseDirectory, Environment.CurrentDirectory]);
        if (configured != null) return configured;
        static bool HasAudio(string dir) =>
            Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(IsAudio);

        foreach (string? start in (string?[])[AppContext.BaseDirectory, Environment.CurrentDirectory])
        {
            string? probe = start;
            for (int depth = 0; depth < 5 && probe is not null; depth++)
            {
                string candidate = Path.Combine(probe, "music");
                if (HasAudio(candidate))
                {
                    return candidate;
                }

                string nested = Path.Combine(probe, "monogame-client", "music");
                if (HasAudio(nested))
                {
                    return nested;
                }

                probe = Path.GetDirectoryName(probe);
            }
        }

        return null;
    }

    public static MusicDirector? TryCreate(SimulationHost host)
    {
        try
        {
            string? dir = FindMusicDir();
            if (dir is null)
            {
                return null;
            }

            var director = new MusicDirector(host);
            director.Scan(dir);
            Console.WriteLine($"[music] {director._tracks.Count} sector tracks / {director._titles.Count} title tracks from {dir}");
            return director.TrackCount == 0 ? null : director;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Scans recursively, de-dupes by filename (a loose copy and a subfolder copy collapse to one),
    /// and groups files into tracks by their letters-only key.</summary>
    internal void Scan(string dir)
    {
        var groups = new Dictionary<string, (string? explore, string? battle, string? combat, string? solo)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(IsAudio)
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
        {
            if (!seen.Add(Path.GetFileName(file)))
            {
                continue;   // de-dupe loose-vs-subfolder copies of the same render
            }

            string name = Path.GetFileNameWithoutExtension(file);
            bool Has(string w) => name.Contains(w, StringComparison.OrdinalIgnoreCase);

            // The menu theme (also kept out of the opening in-game slot, by key, for separation).
            if (Has("title") || Has("theme"))
            {
                string tkey = Key(name);
                _titles.Add(new Track { Key = tkey, Explore = file, IsTitle = true });
                _themeKeys.Add(tkey);
                continue;
            }

            // Working stems that must never play on their own (the combat-stem is kept, below, as a layer).
            if (!Has("combat") && (Has("tension") || Has("overlay") || Has("full")))
            {
                continue;
            }

            string key = Key(name);
            groups.TryGetValue(key, out var g);
            if (Has("combat"))
            {
                g.combat = file;
            }
            else if (Has("battle"))
            {
                g.battle = file;
            }
            else if (Has("explore"))
            {
                g.explore = file;
            }
            else
            {
                g.solo = file;   // a standalone track with no mood word (e.g. "Last Stand", "Victory")
            }

            groups[key] = g;
        }

        foreach ((string key, var g) in groups)
        {
            string? explore = g.explore ?? g.solo ?? g.battle ?? g.combat;
            if (explore is null)
            {
                continue;
            }

            var track = new Track { Key = key, Explore = explore };
            if (g.combat is not null && g.explore is not null)
            {
                track.Layer = g.combat;       // additive: explore + combat-stem == battle
                track.LayerAdditive = true;
            }
            else if (g.battle is not null && g.battle != explore)
            {
                track.Layer = g.battle;       // crossfade: explore <-> full battle loop
                track.LayerAdditive = false;
            }

            _tracks.Add(track);
        }
    }

    /// <summary>Letters-only key with role words stripped, so a track's explore/battle/combat/theme share it:
    /// "lodemark-v1-explore-loop" and "…-battle-loop" and "…-theme-loop" all key to "lodemarkv".</summary>
    private static string Key(string name)
    {
        foreach (string word in (string[])["explore", "battle", "combat", "title", "theme", "stem", "loop", "overlay", "mix", "tension"])
        {
            name = name.Replace(word, "", StringComparison.OrdinalIgnoreCase);
        }

        return new string(name.Where(char.IsLetter).ToArray()).ToLowerInvariant();
    }

    // ----- per-frame drive -----

    public void Update(float dt, float transientDuck = 0)
    {
        _transientDuck += (Math.Clamp(transientDuck, 0, .25f) - _transientDuck) * (1 - MathF.Exp(-dt * 18));
        if (!_enabled)
        {
            return;
        }

        // 1) A finished decode becomes the live track. Explore + its layer start in the same frame, so the
        //    layer stays sample-locked under explore.
        if (_pending is { } p && p.Explore.IsCompleted && (p.Layer is null || p.Layer.IsCompleted))
        {
            SoundEffect? exp = p.Explore.IsCompletedSuccessfully ? p.Explore.Result : null;
            SoundEffect? lay = p.Layer is { IsCompletedSuccessfully: true } ? p.Layer.Result : null;
            _pending = null;
            if (exp is not null)
            {
                StartTrack(p.Track, exp, lay);
            }
            else
            {
                lay?.Dispose();
            }
        }

        // 2) Crossfade out any retired instances; dispose when silent.
        for (int i = _fades.Count - 1; i >= 0; i--)
        {
            Fade f = _fades[i];
            f.Gain = Math.Max(0f, f.Gain - dt / FadeSeconds);
            SetVol(f.Inst, f.Gain);
            if (f.Gain <= 0f)
            {
                Stop(f.Inst);
                f.Fx?.Dispose();
                _fades.RemoveAt(i);
            }
        }

        // 3) Ramp the live track's gains toward their mood targets (the bloom/settle), every frame for smoothness.
        _exploreGain = Approach(_exploreGain, _exploreTarget, dt / FadeSeconds);
        _layerGain = Approach(_layerGain, _layerTarget, dt / FadeSeconds);
        SetVol(_explore, _exploreGain);
        SetVol(_layer, _layerGain);

        // 4) Re-evaluate the desired track + mood a few times a second (cheap; only a SECTOR change or a
        //    title<->game flip triggers a decode — a fight is just a volume ramp on the current track).
        _select -= dt;
        if (_select > 0f)
        {
            return;
        }

        _select = SelectInterval;

        var state = _host.State;
        Mood want = state.Phase == GamePhase.ShipSelect && _titles.Count > 0 ? Mood.Title
            : state.Phase == GamePhase.Combat && state.Enemy is not null ? Mood.Battle
            : Mood.Explore;

        // A track holds for the whole sector; jumping between beacons inside a sector keeps it looping.
        bool sectorChanged = state.SectorNumber != _lastSector;
        _lastSector = state.SectorNumber;

        Track? next = null;
        if (want == Mood.Title)
        {
            if (_track is null || !_track.IsTitle)
            {
                next = _titles[0];
            }
        }
        else if (_tracks.Count == 0)
        {
            if (_track is null && _titles.Count > 0)
            {
                next = _titles[0];   // degenerate library: only title/theme tracks exist
            }
        }
        else if (_track is null || _track.IsTitle)
        {
            next = OpeningTrack();
        }
        else if (sectorChanged)
        {
            // One song per sector for now; a new sector advances to the next. (To get 2-3 per sector later,
            // rotate here on a within-sector counter too, e.g. every N beacons.)
            next = NextGameTrack();
        }

        if (next is not null && next != _track && _pending?.Track != next)
        {
            BeginSwitch(next);
        }

        _mood = want;
        SetTargets(want == Mood.Battle);
    }

    /// <summary>The opening in-game song: a NON-theme track so it differs from the menu theme (separation).
    /// Prefers the lost-ship flagship, else the first track that owns a battle/combat layer.</summary>
    private Track OpeningTrack()
    {
        bool Ok(Track t) => !_themeKeys.Contains(t.Key);
        int idx = _tracks.FindIndex(t => Ok(t) && t.Key.Contains("lostship"));
        if (idx < 0)
        {
            idx = _tracks.FindIndex(t => Ok(t) && t.Layer is not null);
        }

        if (idx < 0)
        {
            idx = _tracks.FindIndex(Ok);
        }

        if (idx < 0)
        {
            idx = 0;   // every track is also a theme — just take the first
        }

        _gameIndex = idx;
        return _tracks[idx];
    }

    /// <summary>The next sector's song. Plain rotation — the theme song is NOT skipped here, so it still comes
    /// round in a later sector (it's only held back from the very first in-game slot).</summary>
    private Track NextGameTrack()
    {
        _gameIndex = (_gameIndex + 1) % _tracks.Count;
        return _tracks[_gameIndex];
    }

    /// <summary>Aim the explore/layer gains where this mood wants them. Title &amp; standalone tracks have no
    /// layer; additive tracks keep explore full and ride the stem; crossfade tracks swap explore for battle.</summary>
    private void SetTargets(bool battle)
    {
        if (_track is null || _track.Layer is null || _track.IsTitle)
        {
            _exploreTarget = _track is null ? 0f : 1f;
            _layerTarget = 0f;
        }
        else if (_track.LayerAdditive)
        {
            _exploreTarget = 1f;
            _layerTarget = battle ? 1f : 0f;
        }
        else
        {
            _exploreTarget = battle ? 0f : 1f;
            _layerTarget = battle ? 1f : 0f;
        }
    }

    private void BeginSwitch(Track track)
    {
        DisposePending();
        _pending = new Pending
        {
            Track = track,
            Explore = Task.Run(() => Decode(track.Explore)),
            Layer = track.Layer is null ? null : Task.Run(() => Decode(track.Layer)),
        };
    }

    private void StartTrack(Track track, SoundEffect explore, SoundEffect? layer)
    {
        Console.WriteLine($"[music] playing {Path.GetFileName(track.Explore)} / {(layer == null ? "solo" : track.LayerAdditive ? "additive layer" : "battle crossfade")}");
        RetireCurrent();   // the old song keeps playing as it fades out under the new one

        _track = track;
        _exploreFx = explore;
        _explore = explore.CreateInstance();
        _explore.IsLooped = true;
        _exploreGain = 0f;   // the new song fades in
        SetVol(_explore, 0f);

        _layerFx = layer;
        if (layer is not null)
        {
            _layer = layer.CreateInstance();
            _layer.IsLooped = true;
            _layerGain = 0f;
            SetVol(_layer, 0f);
        }

        SetTargets(_mood == Mood.Battle);

        try
        {
            _explore.Play();
            _layer?.Play();   // same frame as explore => sample-locked
        }
        catch
        {
            // A backend that refuses playback just stays silent.
        }
    }

    private void RetireCurrent()
    {
        if (_explore is not null)
        {
            _fades.Add(new Fade { Inst = _explore, Fx = _exploreFx, Gain = _exploreGain });
        }

        if (_layer is not null)
        {
            _fades.Add(new Fade { Inst = _layer, Fx = _layerFx, Gain = _layerGain });
        }

        _explore = null;
        _layer = null;
        _exploreFx = null;
        _layerFx = null;
        _exploreGain = 0f;
        _layerGain = 0f;
    }

    private void StopAll()
    {
        Stop(_explore);
        Stop(_layer);
        _exploreFx?.Dispose();
        _layerFx?.Dispose();
        _explore = null;
        _layer = null;
        _exploreFx = null;
        _layerFx = null;

        foreach (Fade f in _fades)
        {
            Stop(f.Inst);
            f.Fx?.Dispose();
        }

        _fades.Clear();
        _track = null;
        _mood = Mood.None;
        DisposePending();
        _exploreGain = _layerGain = _exploreTarget = _layerTarget = 0f;
    }

    private void DisposePending()
    {
        if (_pending is not { } pending) return;
        _pending = null;
        static void Release(Task<SoundEffect?> task) => _ = task.ContinueWith(done =>
        {
            if (done.IsCompletedSuccessfully) done.Result?.Dispose();
            else _ = done.Exception;
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        Release(pending.Explore);
        if (pending.Layer != null) Release(pending.Layer);
    }

    private void ApplyVolumes()
    {
        SetVol(_explore, _exploreGain);
        SetVol(_layer, _layerGain);
        foreach (Fade f in _fades)
        {
            SetVol(f.Inst, f.Gain);
        }
    }

    private void SetVol(SoundEffectInstance? inst, float gain)
    {
        if (inst is null)
        {
            return;
        }

        try
        {
            inst.Volume = Math.Clamp(gain * _volume * (1 - _transientDuck), 0f, 1f);
        }
        catch
        {
            // Volume control is best-effort.
        }
    }

    private static void Stop(SoundEffectInstance? inst)
    {
        try
        {
            inst?.Stop();
        }
        catch
        {
        }

        inst?.Dispose();
    }

    private static float Approach(float value, float target, float step) =>
        value < target ? Math.Min(target, value + step) : Math.Max(target, value - step);

    /// <summary>Decodes a file to an in-memory PCM SoundEffect off the game thread.</summary>
    private static SoundEffect? Decode(string path)
    {
        try
        {
            using WaveStream reader = Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase)
                ? new WaveFileReader(path) : new MediaFoundationReader(path);
            using var ms = new MemoryStream();
            WaveFileWriter.WriteWavFileToStream(ms, reader);
            ms.Position = 0;
            return SoundEffect.FromStream(ms);
        }
        catch
        {
            return null;
        }
    }

    public void Dispose() => StopAll();
}
