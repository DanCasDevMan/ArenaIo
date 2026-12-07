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

    public void ResetForRound()
    {
        Mass = Rules.StartMass;
        PeakMass = Rules.StartMass;
        Kos = 0;
        Vx = Vy = 0;
        DashTime = DashCooldown = RamImmunity = 0;
        RespawnIn = 0;
        Shield = Rules.SpawnShield;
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
}

/// <summary>Something worth a flash on screen: the client turns these into particles and kill-feed lines.</summary>
public sealed record GameEvent(EventKind Kind, int A, int B, double X, double Y, double Size);
