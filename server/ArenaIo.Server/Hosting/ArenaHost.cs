using ArenaIo.Server.Sim;

namespace ArenaIo.Server.Hosting;

public sealed record TickOutput(SnapshotDto Snapshot, IReadOnlyList<RosterEntry>? Roster, RoundEndDto? RoundEnd);

/// <summary>Owns the one shared arena and serialises every access to it.</summary>
public sealed class ArenaHost
{
    private readonly object _gate = new();
    private readonly Arena _arena = new();
    private readonly Dictionary<string, int> _crafts = new(); // connection id -> craft id
    private readonly TodaysBest _best;
    private int _sentRosterVersion = -1;
    private RoundEndDto? _lastRound;

    public ArenaHost(TodaysBest best, IConfiguration config)
    {
        _best = best;
        var seconds = config.GetValue<double?>("Arena:RoundSeconds");
        if (seconds is >= 15) _arena.RoundSeconds = seconds.Value;
    }

    public int Players
    {
        get { lock (_gate) return _arena.HumanCount; }
    }

    public WelcomeDto Welcome()
    {
        lock (_gate)
        {
            return new WelcomeDto(
                Rules.TickRate,
                Rules.ArenaRadius,
                _arena.Round,
                Roster(),
                _arena.Pellets.Select(Wire.Pellet).ToArray(),
                _best.Top(),
                _lastRound);
        }
    }

    public int Join(string connectionId, string name)
    {
        var clean = CleanName(name);
        lock (_gate)
        {
            if (_crafts.Remove(connectionId, out var old)) _arena.RemoveCraft(old);
            var craft = _arena.AddCraft(clean);
            _crafts[connectionId] = craft.Id;
            return craft.Id;
        }
    }

    public void Input(string connectionId, InputCmd cmd)
    {
        lock (_gate)
        {
            if (_crafts.TryGetValue(connectionId, out var id)) _arena.QueueInput(id, cmd);
        }
    }

    public void Leave(string connectionId)
    {
        lock (_gate)
        {
            if (_crafts.Remove(connectionId, out var id)) _arena.RemoveCraft(id);
        }
    }

    public TickOutput Tick()
    {
        lock (_gate)
        {
            _arena.Tick(Rules.TickDt);

            IReadOnlyList<RosterEntry>? roster = null;
            if (_arena.RosterVersion != _sentRosterVersion)
            {
                _sentRosterVersion = _arena.RosterVersion;
                roster = Roster();
            }

            RoundEndDto? roundEnd = null;
            if (_arena.RoundEnded is { } standings)
            {
                foreach (var s in standings.Where(s => !s.IsBot)) _best.Record(s.Name, s.Score, s.Kos);
                roundEnd = _lastRound = new RoundEndDto(_arena.Round, standings, _best.Top());
            }

            var snap = new SnapshotDto(
                _arena.TickCount,
                _arena.Phase == Phase.Playing ? 0 : 1,
                Wire.R2(Math.Max(0, _arena.Remaining)),
                _arena.Round,
                _arena.Crafts.Select(Wire.Craft).ToArray(),
                _arena.PelletAdds.Select(Wire.Pellet).ToArray(),
                _arena.PelletDels.ToArray(),
                _arena.PelletsReset,
                _arena.Events.Select(Wire.Event).ToArray());

            return new TickOutput(snap, roster, roundEnd);
        }
    }

    private List<RosterEntry> Roster() =>
        _arena.Crafts.Select(c => new RosterEntry(c.Id, c.Name, c.Hue, c.IsBot)).ToList();

    public static string CleanName(string? name)
    {
        var chars = (name ?? "").Where(ch => !char.IsControl(ch)).ToArray();
        var clean = new string(chars).Trim();
        if (clean.Length > 16) clean = clean[..16].Trim();
        return clean.Length == 0 ? "Pilot" : clean;
    }
}
