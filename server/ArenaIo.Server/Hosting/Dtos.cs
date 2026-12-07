using ArenaIo.Server.Sim;

namespace ArenaIo.Server.Hosting;

// Wire formats. Hot data (crafts, pickups) goes as plain number arrays to keep snapshots small.

public sealed record RosterEntry(int Id, string Name, int Hue, bool Bot);

public sealed record WelcomeDto(
    int TickRate,
    double ArenaRadius,
    int Round,
    IReadOnlyList<RosterEntry> Roster,
    double[][] Pellets,
    IReadOnlyList<BestEntry> Best,
    RoundEndDto? LastRound);

/// <param name="T">Tick number.</param>
/// <param name="Ph">Phase: 0 playing, 1 results.</param>
/// <param name="Rem">Seconds left in the phase.</param>
/// <param name="C">Crafts: [id, x, y, vx, vy, mass, flags, score, kos, lastSeq, dashTime, dashCooldown, respawnIn].
/// Flags: 1 surging, 2 knocked out, 4 shielded, 8 bot.</param>
/// <param name="Pa">Pickups added: [id, x, y, kind, hue].</param>
/// <param name="Pd">Pickup ids removed.</param>
/// <param name="Pr">All pickups were regenerated: drop every pickup you hold before applying Pa.</param>
/// <param name="Ev">Events: [kind, a, b, x, y, size]. Kind 0 knockout (a knocked out b), 1 ram, 2 core.</param>
public sealed record SnapshotDto(
    long T,
    int Ph,
    double Rem,
    int Round,
    double[][] C,
    double[][] Pa,
    int[] Pd,
    bool Pr,
    double[][] Ev);

public sealed record RoundEndDto(int Round, IReadOnlyList<Standing> Standings, IReadOnlyList<BestEntry> Best);

public static class Wire
{
    public static double R2(double v) => Math.Round(v, 2);

    public static double[] Craft(Craft c)
    {
        var flags = (c.Surging ? 1 : 0) | (c.Alive ? 0 : 2) | (c.Shield > 0 ? 4 : 0) | (c.IsBot ? 8 : 0);
        return
        [
            c.Id, R2(c.X), R2(c.Y), R2(c.Vx), R2(c.Vy), R2(c.Mass), flags, c.Score, c.Kos, c.LastSeq,
            R2(c.DashTime), R2(c.DashCooldown), R2(Math.Max(0, c.RespawnIn)),
        ];
    }

    public static double[] Pellet(Pellet p) => [p.Id, Math.Round(p.X), Math.Round(p.Y), (int)p.Kind, p.Hue];

    public static double[] Event(GameEvent e) => [(int)e.Kind, e.A, e.B, Math.Round(e.X), Math.Round(e.Y), R2(e.Size)];
}
