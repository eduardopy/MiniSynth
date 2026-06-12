using Microsoft.Xna.Framework.Audio;
using NAudio.Wave;

namespace LanternFlight.MonoGame.Core;

/// <summary>
/// Plays the user's own music from a local, gitignored <c>music/</c> folder (drop
/// .ogg/.mp3/.wma/.wav files in; nothing is bundled with the repo). Files whose names
/// contain "explore" and "battle" pair as moods - fights switch to the battle
/// arrangement of the same track. Decoding goes through NAudio/MediaFoundation into a
/// SoundEffect, because MonoGame's Song pipeline cannot read loose files reliably on
/// DesktopGL - which is why the drop-in used to say "no music" while staring at it.
/// </summary>
public sealed class MusicDirector : IDisposable
{
    private enum Mood
    {
        None,
        Title,
        Explore,
        Battle
    }

    private readonly List<string> _explore = [];
    private readonly List<string> _battle = [];
    private readonly List<string> _title = [];
    private readonly SimulationHost _host;

    private SoundEffect? _currentEffect;
    private SoundEffectInstance? _current;
    private Task<SoundEffect?>? _decoding;
    private Mood _mood = Mood.None;
    private Mood _decodingMood;
    private bool _decodingLoop;
    private int _slot = -1;
    private bool _enabled = true;
    private float _volume = 0.45f;
    private float _retry;

    private MusicDirector(SimulationHost host)
    {
        _host = host;
    }

    public int TrackCount => _explore.Count + _battle.Count + _title.Count;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value)
            {
                StopCurrent();
                _slot = -1;
            }
        }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            if (_current is not null)
            {
                _current.Volume = _volume;
            }
        }
    }

    /// <summary>
    /// Finds the drop-in folder wherever the game was launched from: walks up from
    /// both the exe directory and the working directory (a `dotnet run` from the repo
    /// root must still find monogame-client/music several levels from the exe).
    /// </summary>
    private static string? FindMusicDir()
    {
        static bool HasAudio(string dir)
        {
            return Directory.Exists(dir) && Directory.EnumerateFiles(dir)
                .Any(f => Path.GetExtension(f).ToLowerInvariant() is ".ogg" or ".mp3" or ".wma" or ".wav");
        }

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
            foreach (string file in Directory.EnumerateFiles(dir)
                .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ogg" or ".mp3" or ".wma" or ".wav")
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (name.Contains("title", StringComparison.OrdinalIgnoreCase))
                {
                    director._title.Add(file);
                }
                else if (name.Contains("battle", StringComparison.OrdinalIgnoreCase))
                {
                    director._battle.Add(file);
                }
                else
                {
                    director._explore.Add(file);
                }
            }

            return director.TrackCount == 0 ? null : director;
        }
        catch
        {
            return null;
        }
    }

    public void Update(float dt)
    {
        if (!_enabled)
        {
            return;
        }

        // A finished background decode becomes the live instance.
        if (_decoding is { IsCompleted: true })
        {
            SoundEffect? effect = _decoding.IsCompletedSuccessfully ? _decoding.Result : null;
            _decoding = null;
            if (effect is not null)
            {
                StopCurrent();
                _currentEffect = effect;
                _current = effect.CreateInstance();
                _current.Volume = _volume;
                _current.IsLooped = _decodingLoop;
                _current.Play();
                _mood = _decodingMood;
            }
        }

        _retry -= dt;
        if (_retry > 0f || _decoding is not null)
        {
            return;
        }

        _retry = 0.5f;
        Mood want = _host.State.Phase == GamePhase.ShipSelect && _title.Count > 0 ? Mood.Title
            : _host.State.Phase == GamePhase.Combat && _host.State.Enemy is not null && _battle.Count > 0
                ? Mood.Battle
                : Mood.Explore;
        bool ended = _current is null || _current.State == SoundState.Stopped;
        if (want == _mood && !ended)
        {
            return;
        }

        List<string> pool = want switch
        {
            Mood.Title => _title,
            Mood.Battle => _battle,
            _ => _explore
        };
        if (pool.Count == 0)
        {
            pool = _explore.Count > 0 ? _explore : _battle.Count > 0 ? _battle : _title;
        }

        if (pool.Count == 0)
        {
            return;
        }

        int pick;
        if (want == Mood.Title)
        {
            pick = 0;
        }
        else if (_mood is Mood.Title or Mood.None)
        {
            // The run opens on the flagship pair: lost ship if the library has it,
            // else the first track that owns a battle arrangement.
            pick = pool.FindIndex(p => PairKey(p).Contains("lostship"));
            if (pick < 0)
            {
                pick = pool.FindIndex(p => _battle.Any(b => PairKey(b) == PairKey(p)));
            }

            if (pick < 0)
            {
                pick = 0;
            }
        }
        else if (want != _mood && _slot >= 0)
        {
            // Mood flips keep the song and change the arrangement when a pair exists.
            List<string> from = _mood == Mood.Battle ? _battle : _explore;
            string key = PairKey(_slot < from.Count ? from[_slot] : "");
            pick = pool.FindIndex(p => PairKey(p) == key);
            if (pick < 0)
            {
                pick = (_slot + 1) % pool.Count;
            }
        }
        else
        {
            pick = _slot < 0 ? 0 : (_slot + 1) % pool.Count;
        }

        _slot = pick;
        _decodingMood = want;
        _decodingLoop = want == Mood.Title;
        string path = pool[pick];
        _decoding = Task.Run(() => Decode(path));
    }

    /// <summary>Decodes a file to an in-memory PCM SoundEffect off the game thread.</summary>
    private static SoundEffect? Decode(string path)
    {
        try
        {
            using var reader = new MediaFoundationReader(path);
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

    /// <summary>Letters-only pair key, mood words removed: "02. Foo (Battle)" pairs "06. Foo (Explore)".</summary>
    private static string PairKey(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path)
            .Replace("explore", "", StringComparison.OrdinalIgnoreCase)
            .Replace("battle", "", StringComparison.OrdinalIgnoreCase);
        return new string(name.Where(char.IsLetter).ToArray()).ToLowerInvariant();
    }

    private void StopCurrent()
    {
        try
        {
            _current?.Stop();
        }
        catch
        {
        }

        _current?.Dispose();
        _currentEffect?.Dispose();
        _current = null;
        _currentEffect = null;
    }

    public void Dispose()
    {
        StopCurrent();
    }
}
