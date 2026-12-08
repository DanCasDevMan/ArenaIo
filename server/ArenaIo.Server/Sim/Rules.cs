namespace ArenaIo.Server.Sim;

/// <summary>
/// Every tunable number of the game in one place. The movement constants are mirrored in
/// client/src/app/sim/physics.ts so the client can predict its own craft: keep them in step.
/// </summary>
public static class Rules
{
    public const int TickRate = 25;
    public const double TickDt = 1.0 / TickRate;

    public const double ArenaRadius = 2000;

    // Crafts
    public const double StartMass = 10;
    public const double MinMass = 10;
    public const double BaseSpeed = 330;
    public const double SpeedFalloff = 0.1; // mass 100 is ~20% slower than a fresh craft
    public const double Steering = 6; // how quickly velocity turns toward the wanted velocity, per second
    public const double DecayStart = 200; // above this mass a craft slowly bleeds mass
    public const double DecayRate = 0.01; // per second, of the mass above DecayStart

    // Dash ("Surge")
    public const double DashSpeedFactor = 2.7;
    public const double DashTime = 0.28;
    public const double DashCooldown = 2.5;
    public const double DashCost = 0.05; // fraction of mass spent on a surge
    public const double DashMassBonus = 1.5; // a surging craft hits as if it were this much heavier
    public const double DashDrag = 1.5;

    // Combat
    public const double AbsorbRatio = 1.2; // need this many times the target's mass to absorb it
    public const double EngulfDepth = 0; // swallowed once its centre is under you
    public const double KillerShare = 0.6; // of the victim's mass, to the killer
    public const double SpillShare = 0.25; // of the victim's mass, scattered as shards
    public const double RamSpill = 0.12; // of the target's mass, knocked loose by a surge that can't absorb
    public const double RamImmunity = 0.6;
    public const double BounceKick = 140;
    public const double Restitution = 0.6;
    public const double RespawnDelay = 2.5;
    public const double SpawnShield = 2.0;
    public const int KoPoints = 50;

    // Size pull: big crafts tug at nearby crafts they could swallow, and reach further for pickups.
    public const double PullRange = 140; // beyond touching
    public const double PullAccel = 260; // px/s² at contact, fading to 0 at PullRange
    public static double Magnet(double mass) => 6 + Radius(mass) * 0.15;

    // Comet tail: every craft drags a tail that knocks out whoever touches it (any size).
    // Mirrored in client/src/app/sim/physics.ts.
    public const double TailSpacing = 20;
    public const int MaxTailPoints = 30;
    public const double TailCutLoss = 0.08; // of the owner's mass, dropped when its tail is cut
    public const double TailPlowRatio = AbsorbRatio; // anyone big enough to eat the owner ploughs through its tail
    public static double TailLength(double mass) => Math.Min(120 + 30 * Math.Sqrt(mass), TailSpacing * MaxTailPoints);
    public static double TailHalfWidth(double mass) => 4 + Radius(mass) * 0.15;

    // Rounds
    public const double RoundSeconds = 180;
    public const double ResultsSeconds = 10;

    // Pickups
    public const int MoteTarget = 700;
    public const int CoreTarget = 12;
    public const double MoteMass = 1;
    public const double CoreMass = 12;
    public const double MoteRadius = 6;
    public const double CoreRadius = 14;
    public const int MaxSpillShards = 16;

    // Bots
    public const int TargetCrafts = 12; // bots fill up to this many crafts
    public const int MinBots = 3;

    public static double Radius(double mass) => 4 + 5 * Math.Sqrt(mass);

    public static double MaxSpeed(double mass) => BaseSpeed * Math.Pow(Math.Max(mass, MinMass) / MinMass, -SpeedFalloff);

    public static int Score(double peakMass, int kos) => (int)Math.Floor(peakMass) + kos * KoPoints;

    /// <summary>Can <paramref name="hunter"/> knock out <paramref name="prey"/> by size alone (or with a surge)?</summary>
    public static bool Outweighs(double hunterMass, bool hunterSurging, double preyMass) =>
        hunterMass * (hunterSurging ? DashMassBonus : 1) >= preyMass * AbsorbRatio;
}
