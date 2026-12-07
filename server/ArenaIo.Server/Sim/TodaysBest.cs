namespace ArenaIo.Server.Sim;

public sealed record BestEntry(string Name, int Score, int Kos);

/// <summary>Best round score per player name for the current day. In memory only: a restart wipes it.</summary>
public sealed class TodaysBest(TimeProvider clock)
{
    private const int Size = 10;
    private readonly Dictionary<string, BestEntry> _best = new(StringComparer.OrdinalIgnoreCase);
    private DateOnly _day = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

    /// <summary>Records a finished round; returns true if the board changed.</summary>
    public bool Record(string name, int score, int kos)
    {
        RollOver();
        if (score <= 0) return false;
        if (_best.TryGetValue(name, out var existing) && existing.Score >= score) return false;
        _best[name] = new BestEntry(name, score, kos);
        return true;
    }

    public IReadOnlyList<BestEntry> Top()
    {
        RollOver();
        return _best.Values.OrderByDescending(e => e.Score).ThenByDescending(e => e.Kos).Take(Size).ToList();
    }

    private void RollOver()
    {
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        if (today == _day) return;
        _day = today;
        _best.Clear();
    }
}
