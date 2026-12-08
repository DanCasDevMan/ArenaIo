namespace ArenaIo.Server.Sim;

public sealed class Craft(int id, string name, int hue, bool isBot)
{
    public int Id { get; } = id;
    public string Name { get; } = name;
    public int Hue { get; } = hue;
    public bool IsBot { get; } = isBot;

    public double X { get; set; }
    public double Y { get; set; }
    public double Vx { get; set; }
    public double Vy { get; set; }
    public double Mass { get; set; } = Rules.StartMass;

    public double DashTime { get; set; }
    public double DashCooldown { get; set; }
    public double Shield { get; set; }
    public double RamImmunity { get; set; }
    public double RespawnIn { get; set; }
    public bool Alive => RespawnIn <= 0;
    public bool Surging => DashTime > 0;

    public double PeakMass { get; set; } = Rules.StartMass;
    public int Kos { get; set; }
    public int Score => Rules.Score(PeakMass, Kos);

    /// <summary>Last client input applied; echoed so the client can replay newer ones.</summary>
    public int LastSeq { get; set; }
    public Queue<InputCmd> Inputs { get; } = new();
    public InputCmd LastInput { get; set; }

    public double Radius => Rules.Radius(Mass);

    /// <summary>Comet tail, newest point first. Built from where the head has been.</summary>
    public List<(double X, double Y)> Tail { get; } = new();

    /// <summary>Extend the tail to the head's new position and trim it to the length its mass allows.</summary>
    public void UpdateTail()
    {
        if (Tail.Count == 0)
        {
            Tail.Add((X, Y));
            return;
        }
        var (hx, hy) = Tail[0];
        var dx = X - hx;
        var dy = Y - hy;
        var d = Math.Sqrt(dx * dx + dy * dy);
        if (d > 400)
        {
            // Teleported (respawn): start over.
            Tail.Clear();
            Tail.Add((X, Y));
            return;
        }
        var steps = (int)(d / Rules.TailSpacing);
        for (var k = 1; k <= steps; k++)
        {
            var t = k * Rules.TailSpacing / d;
            Tail.Insert(0, (hx + dx * t, hy + dy * t));
        }

        var max = Rules.TailLength(Mass);
        var length = 0.0;
        for (var i = 1; i < Tail.Count; i++)
        {
            length += Math.Sqrt(Sq(Tail[i].X - Tail[i - 1].X) + Sq(Tail[i].Y - Tail[i - 1].Y));
            if (length > max || i >= Rules.MaxTailPoints)
            {
                Tail.RemoveRange(i, Tail.Count - i);
                break;
            }
        }
    }

    private static double Sq(double v) => v * v;

    public void ResetForRound()
    {
        Mass = Rules.StartMass;
        PeakMass = Rules.StartMass;
        Kos = 0;
        Vx = Vy = 0;
        DashTime = DashCooldown = RamImmunity = 0;
        RespawnIn = 0;
        Shield = Rules.SpawnShield;
        Tail.Clear();
    }
}

public enum PelletKind
{
    Mote = 0,
    Core = 1,
    Shard = 2,
}

public sealed record Pellet(int Id, double X, double Y, PelletKind Kind, int Hue, double Mass)
{
    public double Radius => Kind switch
    {
        PelletKind.Core => Rules.CoreRadius,
        _ => Rules.MoteRadius,
    };
}

public enum EventKind
{
    Knockout,
    Ram,
    Core,
    TailCut,
}

/// <summary>Something worth a flash on screen: the client turns these into particles and kill-feed lines.</summary>
public sealed record GameEvent(EventKind Kind, int A, int B, double X, double Y, double Size);
