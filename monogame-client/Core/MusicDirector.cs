using Microsoft.Xna.Framework.Media;

namespace LanternFlight.MonoGame.Core;

/// <summary>
/// Plays the user's own music from a local, gitignored <c>music/</c> folder next to the
/// exe (drop .ogg/.mp3 files in; nothing is bundled with the repo). Files whose names
/// contain "explore" and "battle" are treated as paired moods - the director keeps an
/// explore track running between fights and switches to a battle track when shooting
/// starts, FTL-style. No files, no music; the game never depends on it.
/// </summary>
public sealed class MusicDirector : IDisposable
{
    private readonly List<(Song Song, string Name)> _explore = [];
    private readonly List<(Song Song, string Name)> _battle = [];
    private readonly SimulationHost _host;
    private bool _inBattle;
    private int _slot = -1;
    private float _retry;
    private bool _enabled = true;

    /// <summary>Number of usable tracks found in the drop-in folder.</summary>
    public int TrackCount => _explore.Count + _battle.Count;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value)
            {
                try
                {
                    MediaPlayer.Stop();
                }
                catch
                {
                }

                _slot = -1;
            }
        }
    }

    public float Volume
    {
        get => MediaPlayer.Volume;
        set => MediaPlayer.Volume = Math.Clamp(value, 0f, 1f);
    }

    private MusicDirector(SimulationHost host)
    {
        _host = host;
    }

    /// <summary>
    /// Finds the drop-in folder wherever the game was launched from: walks up from
    /// both the exe directory and the working directory (a `dotnet run` from the repo
    /// root must still find monogame-client/music several levels away from the exe).
    /// </summary>
    private static string? FindMusicDir()
    {
        IEnumerable<string?> roots = [AppContext.BaseDirectory, Environment.CurrentDirectory];
        foreach (string? start in roots)
        {
            string? probe = start;
            for (int depth = 0; depth < 5 && probe is not null; depth++)
            {
                string candidate = Path.Combine(probe, "music");
                if (Directory.Exists(candidate) && Directory.EnumerateFiles(candidate)
                        .Any(f => Path.GetExtension(f).ToLowerInvariant() is ".ogg" or ".mp3" or ".wma"))
                {
                    return candidate;
                }

                // dotnet run roots us at the repo: the client folder is one hop down.
                string nested = Path.Combine(probe, "monogame-client", "music");
                if (Directory.Exists(nested) && Directory.EnumerateFiles(nested)
                        .Any(f => Path.GetExtension(f).ToLowerInvariant() is ".ogg" or ".mp3" or ".wma"))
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
                .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ogg" or ".mp3" or ".wma")
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                try
                {
                    Song song = Song.FromUri(name, new Uri(Path.GetFullPath(file)));
                    if (name.Contains("battle", StringComparison.OrdinalIgnoreCase))
                    {
                        director._battle.Add((song, name));
                    }
                    else
                    {
                        director._explore.Add((song, name));
                    }
                }
                catch
                {
                    // One bad file never silences the rest.
                }
            }

            if (director._explore.Count == 0 && director._battle.Count == 0)
            {
                return null;
            }

            MediaPlayer.Volume = 0.45f;
            MediaPlayer.IsRepeating = false;
            return director;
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

        _retry -= dt;
        if (_retry > 0f)
        {
            return;
        }

        _retry = 0.5f;
        bool battle = _host.State.Phase == GamePhase.Combat && _host.State.Enemy is not null;
        bool trackEnded = MediaPlayer.State != MediaState.Playing;

        if (battle == _inBattle && !trackEnded && _slot >= 0)
        {
            return;
        }

        // Pick the matching mood; prefer the paired variant of the current track
        // ("..._Explore" <-> "..._Battle") so a fight changes the arrangement, not the song.
        List<(Song Song, string Name)> pool = battle && _battle.Count > 0 ? _battle
            : _explore.Count > 0 ? _explore : _battle;
        if (pool.Count == 0)
        {
            return;
        }

        int pick;
        if (battle != _inBattle && _slot >= 0)
        {
            List<(Song Song, string Name)> from = _inBattle ? _battle : _explore;
            string baseName = PairKey(_slot < from.Count ? from[_slot].Name : "");
            pick = pool.FindIndex(t => PairKey(t.Name) == baseName);
            if (pick < 0)
            {
                pick = (_slot + 1) % pool.Count;
            }
        }
        else
        {
            pick = trackEnded || _slot < 0 ? Math.Abs(Environment.TickCount / 1000) % pool.Count : _slot;
        }

        try
        {
            MediaPlayer.Play(pool[pick].Song);
            _slot = pick;
            _inBattle = battle;
        }
        catch
        {
            _slot = -1;
        }
    }

    /// <summary>
    /// The mood-pair key: letters only, mood words removed - so "02. Foo (Battle)"
    /// and "06. Foo (Explore)" agree despite track numbers and punctuation.
    /// </summary>
    private static string PairKey(string name)
    {
        string stripped = name
            .Replace("explore", "", StringComparison.OrdinalIgnoreCase)
            .Replace("battle", "", StringComparison.OrdinalIgnoreCase);
        return new string(stripped.Where(char.IsLetter).ToArray()).ToLowerInvariant();
    }

    public void Dispose()
    {
        try
        {
            MediaPlayer.Stop();
        }
        catch
        {
        }

        foreach ((Song song, _) in _explore.Concat(_battle))
        {
            song.Dispose();
        }
    }
}
