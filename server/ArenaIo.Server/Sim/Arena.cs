namespace ArenaIo.Server.Sim;

public enum Phase
{
    Playing,
    Results,
}

public sealed record Standing(int Id, string Name, int Hue, bool IsBot, int Score, int Kos, int PeakMass);

/// <summary>
/// The whole game world and its rules. Pure simulation: no networking, no clocks, no threads.
/// The caller owns the lock and calls <see cref="Tick"/> at <see cref="Rules.TickRate"/>.
/// </summary>
public sealed class Arena
{
    private static readonly string[] BotNames =
    [
        "Nova", "Quill", "Ember", "Pixel", "Zephyr", "Bolt", "Mochi", "Rune", "Vex", "Pip",
        "Orbit", "Juno", "Kestrel", "Sable", "Tango", "Wren", "Comet", "Fizz", "Lumen", "Static",
    ];

    private readonly Random _rng;
    private readonly Dictionary<int, Craft> _crafts = new();
    private readonly Dictionary<int, Pellet> _pellets = new();
    private readonly Dictionary<int, BotBrain> _brains = new();
    private readonly List<Pellet> _pelletAdds = new();
    private readonly List<int> _pelletDels = new();
    private readonly List<GameEvent> _events = new();
    private int _nextCraftId = 1;
    private int _nextPelletId = 1;
    private double _botBalanceTimer;

    public Arena(Random? rng = null, bool withBots = true)
    {
        _rng = rng ?? new Random();
        WithBots = withBots;
        StartRound();
    }

    public bool WithBots { get; set; }

    /// <summary>Round length in seconds; configurable so a quick office session can use shorter rounds.</summary>
    public double RoundSeconds
    {
        get => _roundSeconds;
        set
        {
            _roundSeconds = value;
            if (Phase == Phase.Playing) Remaining = Math.Min(Remaining, value);
        }
    }

    private double _roundSeconds = Rules.RoundSeconds;
    public Phase Phase { get; private set; }
    /// <summary>Seconds left in the round, or in the results screen.</summary>
    public double Remaining { get; private set; }
    public int Round { get; private set; }
    public long TickCount { get; private set; }

    /// <summary>Bumped whenever the set of crafts (names, colours) changes.</summary>
    public int RosterVersion { get; private set; }

    /// <summary>True on the tick the pickups were all regenerated (clients drop theirs).</summary>
    public bool PelletsReset { get; private set; }

    /// <summary>Final table of the round that just ended; set on the tick the round ends.</summary>
    public IReadOnlyList<Standing>? RoundEnded { get; private set; }

    public IReadOnlyCollection<Craft> Crafts => _crafts.Values;
    public IReadOnlyCollection<Pellet> Pellets => _pellets.Values;
    public IReadOnlyList<Pellet> PelletAdds => _pelletAdds;
    public IReadOnlyList<int> PelletDels => _pelletDels;
    public IReadOnlyList<GameEvent> Events => _events;

    public int HumanCount => _crafts.Values.Count(c => !c.IsBot);
    public int BotCount => _crafts.Values.Count(c => c.IsBot);

    public Craft? Find(int id) => _crafts.GetValueOrDefault(id);

    public Craft AddCraft(string name, bool isBot = false)
    {
        var craft = new Craft(_nextCraftId++, name, PickHue(), isBot);
        craft.ResetForRound();
        Spawn(craft);
        _crafts[craft.Id] = craft;
        if (isBot) _brains[craft.Id] = new BotBrain(_rng);
        RosterVersion++;
        return craft;
    }

    public void RemoveCraft(int id)
    {
        if (_crafts.Remove(id)) RosterVersion++;
        _brains.Remove(id);
    }

    public void QueueInput(int craftId, InputCmd cmd)
    {
        if (!_crafts.TryGetValue(craftId, out var c) || c.IsBot) return;
        if (cmd.Seq <= c.LastSeq) return;
        var dt = double.IsFinite(cmd.Dt) ? Math.Clamp(cmd.Dt, 0, 0.1) : 0;
        var angle = double.IsFinite(cmd.Angle) ? cmd.Angle : 0;
        var throttle = double.IsFinite(cmd.Throttle) ? cmd.Throttle : 0;
        c.Inputs.Enqueue(cmd with { Dt = dt, Angle = angle, Throttle = throttle });
        while (c.Inputs.Count > 30) c.Inputs.Dequeue();
    }

    /// <summary>Adds a pickup directly (tests use this to set up a scene).</summary>
    public Pellet AddPellet(double x, double y, PelletKind kind, double mass, int hue = 0)
    {
        var p = new Pellet(_nextPelletId++, x, y, kind, hue, mass);
        _pellets[p.Id] = p;
        _pelletAdds.Add(p);
        return p;
    }

    public void ClearPellets()
    {
        foreach (var id in _pellets.Keys) _pelletDels.Add(id);
        _pellets.Clear();
    }

    public void Tick(double dt)
    {
        TickCount++;
        _pelletAdds.Clear();
        _pelletDels.Clear();
        _events.Clear();
        PelletsReset = false;
        RoundEnded = null;

        if (WithBots) BalanceBots(dt);

        if (Phase == Phase.Results)
        {
            Remaining -= dt;
            if (Remaining <= 0) StartRound();
            return;
        }

        Remaining -= dt;
        foreach (var c in _crafts.Values)
        {
            Move(c, dt);
            if (c.Alive) c.UpdateTail();
        }
        EatPellets();
        Collide();
        Pull(dt);
        TailHits();
        foreach (var c in _crafts.Values)
        {
            if (!c.Alive) continue;
            if (c.Mass > Rules.DecayStart) c.Mass -= (c.Mass - Rules.DecayStart) * Rules.DecayRate * dt;
            c.PeakMass = Math.Max(c.PeakMass, c.Mass);
        }
        Refill();

        if (Remaining <= 0) EndRound();
    }

    public IReadOnlyList<Standing> Standings() =>
        _crafts.Values
            .OrderByDescending(c => c.Score)
            .ThenByDescending(c => c.Kos)
            .Select(c => new Standing(c.Id, c.Name, c.Hue, c.IsBot, c.Score, c.Kos, (int)c.PeakMass))
            .ToList();

    private void Move(Craft c, double dt)
    {
        if (!c.Alive)
        {
            c.RespawnIn -= dt;
            if (c.Alive)
            {
                c.Mass = Rules.StartMass;
                c.Vx = c.Vy = 0;
                c.DashTime = c.DashCooldown = 0;
                c.Shield = Rules.SpawnShield;
                c.Tail.Clear();
                Spawn(c);
            }
            return;
        }

        c.Shield = Math.Max(0, c.Shield - dt);
        c.RamImmunity = Math.Max(0, c.RamImmunity - dt);

        if (c.IsBot)
        {
            var cmd = _brains[c.Id].Think(c, this, dt);
            Physics.Step(c, cmd, dt);
            return;
        }

        // Humans move exactly as far as the inputs they sent, so their own prediction matches.
        // Allow a little catch-up after a hiccup, but never more than a few ticks' worth at once.
        var budget = dt * 3;
        while (c.Inputs.Count > 0 && budget > 0)
        {
            var input = c.Inputs.Dequeue();
            Physics.Step(c, input, input.Dt);
            c.LastSeq = input.Seq;
            c.LastInput = input;
            budget -= input.Dt;
        }
    }

    private void EatPellets()
    {
        foreach (var c in _crafts.Values)
        {
            if (!c.Alive) continue;
            var r = c.Radius;
            foreach (var p in _pellets.Values)
            {
                var reach = r + p.Radius * 0.5 + Rules.Magnet(c.Mass);
                var dx = p.X - c.X;
                if (dx > reach || dx < -reach) continue;
                var dy = p.Y - c.Y;
                if (dx * dx + dy * dy > reach * reach) continue;
                _pelletDels.Add(p.Id);
                c.Mass += p.Mass;
                if (p.Kind == PelletKind.Core) _events.Add(new GameEvent(EventKind.Core, c.Id, 0, p.X, p.Y, p.Mass));
            }
            foreach (var id in _pelletDels) _pellets.Remove(id);
        }
    }

    private void Collide()
    {
        var list = _crafts.Values.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            for (var j = i + 1; j < list.Count; j++)
            {
                var a = list[i];
                var b = list[j];
                if (!a.Alive || !b.Alive) continue;
                var dx = b.X - a.X;
                var dy = b.Y - a.Y;
                var d = Math.Sqrt(dx * dx + dy * dy);
                var ra = a.Radius;
                var rb = b.Radius;
                if (d >= ra + rb) continue;

                if (a.Shield <= 0 && b.Shield <= 0)
                {
                    // A surge that outweighs the target knocks it out on contact.
                    if (a.Surging && Rules.Outweighs(a.Mass, true, b.Mass)) { Knockout(a, b); continue; }
                    if (b.Surging && Rules.Outweighs(b.Mass, true, a.Mass)) { Knockout(b, a); continue; }

                    // A clearly bigger craft swallows a smaller one once it covers it.
                    if (Rules.Outweighs(a.Mass, false, b.Mass))
                    {
                        if (d < ra - rb * Rules.EngulfDepth) Knockout(a, b);
                        else if (b.Surging) { Bounce(a, b, dx, dy, d, ra + rb - d); Ram(b, a); }
                        continue;
                    }
                    if (Rules.Outweighs(b.Mass, false, a.Mass))
                    {
                        if (d < rb - ra * Rules.EngulfDepth) Knockout(b, a);
                        else if (a.Surging) { Bounce(a, b, dx, dy, d, ra + rb - d); Ram(a, b); }
                        continue;
                    }
                }

                Bounce(a, b, dx, dy, d, ra + rb - d);
                if (a.Surging) Ram(a, b);
                if (b.Surging) Ram(b, a);
            }
        }
    }

    private static void Bounce(Craft a, Craft b, double dx, double dy, double d, double overlap)
    {
        double nx = 1, ny = 0;
        if (d > 1e-6)
        {
            nx = dx / d;
            ny = dy / d;
        }
        var total = a.Mass + b.Mass;
        var wa = b.Mass / total;
        var wb = a.Mass / total;
        a.X -= nx * overlap * wa;
        a.Y -= ny * overlap * wa;
        b.X += nx * overlap * wb;
        b.Y += ny * overlap * wb;

        var rv = (b.Vx - a.Vx) * nx + (b.Vy - a.Vy) * ny;
        if (rv < 0)
        {
            var j = -(1 + Rules.Restitution) * rv / (1 / a.Mass + 1 / b.Mass);
            a.Vx -= j / a.Mass * nx;
            a.Vy -= j / a.Mass * ny;
            b.Vx += j / b.Mass * nx;
            b.Vy += j / b.Mass * ny;
        }
        a.Vx -= nx * Rules.BounceKick * wa;
        a.Vy -= ny * Rules.BounceKick * wa;
        b.Vx += nx * Rules.BounceKick * wb;
        b.Vy += ny * Rules.BounceKick * wb;
        Physics.KeepInside(a);
        Physics.KeepInside(b);
    }

    /// <summary>A surge into something too big to absorb still knocks shards off it.</summary>
    private void Ram(Craft attacker, Craft target)
    {
        attacker.DashTime = 0;
        if (target.Shield > 0 || target.RamImmunity > 0) return;
        var spill = Math.Min(target.Mass * Rules.RamSpill, target.Mass - Rules.MinMass);
        target.RamImmunity = Rules.RamImmunity;
        if (spill < 1) return;
        target.Mass -= spill;
        Scatter(target.X, target.Y, target.Radius, spill, target.Hue);
        _events.Add(new GameEvent(EventKind.Ram, attacker.Id, target.Id, target.X, target.Y, spill));
    }

    private void Knockout(Craft killer, Craft victim)
    {
        killer.Kos++;
        killer.Mass += victim.Mass * Rules.KillerShare;
        killer.PeakMass = Math.Max(killer.PeakMass, killer.Mass);
        if (victim.Tail.Count >= 4) ScatterAlong(victim.Tail, victim.Mass * Rules.SpillShare, victim.Hue);
        else Scatter(victim.X, victim.Y, victim.Radius, victim.Mass * Rules.SpillShare, victim.Hue);
        victim.Tail.Clear();
        _events.Add(new GameEvent(EventKind.Knockout, killer.Id, victim.Id, victim.X, victim.Y, victim.Mass));
        victim.RespawnIn = Rules.RespawnDelay;
        victim.Mass = Rules.StartMass;
        victim.Vx = victim.Vy = 0;
        victim.DashTime = 0;
        victim.Inputs.Clear();
    }

    private void Scatter(double x, double y, double radius, double mass, int hue)
    {
        var count = Math.Clamp((int)(mass / 3), 3, Rules.MaxSpillShards);
        var each = mass / count;
        for (var k = 0; k < count; k++)
        {
            var a = _rng.NextDouble() * Math.PI * 2;
            var dist = radius * 0.8 + 30 + _rng.NextDouble() * (radius + 60);
            var (px, py) = ClampToArena(x + Math.Cos(a) * dist, y + Math.Sin(a) * dist, 20);
            AddPellet(px, py, PelletKind.Shard, each, hue);
        }
    }

    /// <summary>Big crafts tug at nearby crafts they could swallow, so being big helps you hunt.</summary>
    private void Pull(double dt)
    {
        foreach (var big in _crafts.Values)
        {
            if (!big.Alive) continue;
            foreach (var small in _crafts.Values)
            {
                if (small == big || !small.Alive || small.Shield > 0 || small.Surging) continue;
                if (!Rules.Outweighs(big.Mass, false, small.Mass)) continue;
                var dx = big.X - small.X;
                var dy = big.Y - small.Y;
                var d = Math.Sqrt(dx * dx + dy * dy);
                var gap = d - big.Radius - small.Radius;
                if (gap >= Rules.PullRange || d < 1e-6) continue;
                var k = Rules.PullAccel * (1 - Math.Max(0, gap) / Rules.PullRange) * dt;
                small.Vx += dx / d * k;
                small.Vy += dy / d * k;
            }
        }
    }

    /// <summary>
    /// Touching another craft's tail knocks you out, unless you are big enough to eat its owner (you
    /// plough through and shorten it) or you surge through it (you cut it and the owner drops shards).
    /// </summary>
    private void TailHits()
    {
        foreach (var hitter in _crafts.Values)
        {
            if (!hitter.Alive || hitter.Shield > 0) continue;
            foreach (var owner in _crafts.Values)
            {
                if (owner == hitter || !owner.Alive || owner.Shield > 0 || owner.Tail.Count < 2) continue;
                var hw = Rules.TailHalfWidth(owner.Mass);
                var reach = hitter.Radius + hw;
                // Cheap reject: the whole tail lies within its length of the owner's head.
                var far = Rules.TailLength(owner.Mass) + reach + owner.Radius;
                if (Math.Abs(hitter.X - owner.X) > far || Math.Abs(hitter.Y - owner.Y) > far) continue;

                var index = FirstTailHit(owner, hitter.X, hitter.Y, reach);
                if (index < 0) continue;
                if (hitter.Surging)
                {
                    CutTail(owner, index, hitter);
                }
                else if (hitter.Mass >= owner.Mass * Rules.TailPlowRatio)
                {
                    // Ploughing through only shortens the tail; it costs the owner no mass.
                    owner.Tail.RemoveRange(index + 1, owner.Tail.Count - index - 1);
                }
                else
                {
                    Knockout(owner, hitter);
                    break;
                }
            }
        }
    }

    /// <summary>Index of the first tail segment (from the head end) within reach of a point, or -1.
    /// The stretch still under the owner's own body doesn't count.</summary>
    public static int FirstTailHit(Craft owner, double x, double y, double reach)
    {
        var tail = owner.Tail;
        var bodySq = owner.Radius * owner.Radius;
        for (var i = 0; i < tail.Count - 1; i++)
        {
            var (ax, ay) = tail[i];
            var (bx, by) = tail[i + 1];
            if (Sq(bx - owner.X) + Sq(by - owner.Y) < bodySq) continue;
            if (SegmentDistSq(x, y, ax, ay, bx, by) < reach * reach) return i;
        }
        return -1;
    }

    private void CutTail(Craft owner, int index, Craft cutter)
    {
        // The surge carries on through (it may cut more than one tail), and the hit segment goes
        // with the cut, so the cutter isn't caught on the stub.
        if (owner.RamImmunity > 0) return; // just cut: give the tail a moment before it can be cut again
        owner.RamImmunity = Rules.RamImmunity;
        var cutFrom = Math.Max(1, index);
        var lostPoints = owner.Tail.GetRange(cutFrom, owner.Tail.Count - cutFrom);
        var loss = Math.Min(owner.Mass * Rules.TailCutLoss, owner.Mass - Rules.MinMass);
        var (cx, cy) = owner.Tail[index];
        owner.Tail.RemoveRange(cutFrom, owner.Tail.Count - cutFrom);
        if (loss >= 1)
        {
            owner.Mass -= loss;
            if (lostPoints.Count >= 2) ScatterAlong(lostPoints, loss, owner.Hue);
            else Scatter(cx, cy, 10, loss, owner.Hue);
        }
        _events.Add(new GameEvent(EventKind.TailCut, cutter.Id, owner.Id, cx, cy, loss));
    }

    private void ScatterAlong(List<(double X, double Y)> points, double mass, int hue)
    {
        var count = Math.Clamp((int)(mass / 2), 3, Math.Max(3, Math.Min(Rules.MaxSpillShards * 2, points.Count)));
        var each = mass / count;
        for (var k = 0; k < count; k++)
        {
            var (px, py) = points[(int)((k + 0.5) * points.Count / count)];
            var (x, y) = ClampToArena(px + (_rng.NextDouble() - 0.5) * 24, py + (_rng.NextDouble() - 0.5) * 24, 20);
            AddPellet(x, y, PelletKind.Shard, each, hue);
        }
    }

    private static double Sq(double v) => v * v;

    private static double SegmentDistSq(double px, double py, double ax, double ay, double bx, double by)
    {
        var vx = bx - ax;
        var vy = by - ay;
        var len = vx * vx + vy * vy;
        var t = len > 0 ? Math.Clamp(((px - ax) * vx + (py - ay) * vy) / len, 0, 1) : 0;
        return Sq(px - ax - vx * t) + Sq(py - ay - vy * t);
    }

    private void Refill()
    {
        int motes = 0, cores = 0;
        foreach (var p in _pellets.Values)
        {
            if (p.Kind == PelletKind.Mote) motes++;
            else if (p.Kind == PelletKind.Core) cores++;
        }
        for (var k = 0; k < 8 && motes < Rules.MoteTarget; k++, motes++) SpawnPellet(PelletKind.Mote);
        if (cores < Rules.CoreTarget && _rng.NextDouble() < 0.03) SpawnPellet(PelletKind.Core);
    }

    private void SpawnPellet(PelletKind kind)
    {
        var (x, y) = RandomPoint(Rules.ArenaRadius - 30);
        if (kind == PelletKind.Core) AddPellet(x, y, kind, Rules.CoreMass, 48);
        else AddPellet(x, y, kind, Rules.MoteMass, _rng.Next(360));
    }

    private void StartRound()
    {
        Round++;
        Phase = Phase.Playing;
        Remaining = RoundSeconds;
        ClearPellets();
        for (var k = 0; k < Rules.MoteTarget; k++) SpawnPellet(PelletKind.Mote);
        for (var k = 0; k < Rules.CoreTarget / 2; k++) SpawnPellet(PelletKind.Core);
        PelletsReset = true;
        foreach (var c in _crafts.Values)
        {
            c.ResetForRound();
            c.Inputs.Clear();
            Spawn(c);
        }
    }

    private void EndRound()
    {
        RoundEnded = Standings();
        Phase = Phase.Results;
        Remaining = Rules.ResultsSeconds;
        foreach (var c in _crafts.Values)
        {
            c.Vx = c.Vy = 0;
            c.DashTime = 0;
        }
    }

    /// <summary>Starts the next round right away (tests, and an admin escape hatch).</summary>
    public void ForceEndRound() => Remaining = 0;

    private void BalanceBots(double dt)
    {
        _botBalanceTimer -= dt;
        if (_botBalanceTimer > 0) return;
        _botBalanceTimer = 0.5;
        var want = Math.Max(Rules.MinBots, Rules.TargetCrafts - HumanCount);
        var bots = BotCount;
        if (bots < want)
        {
            var used = _crafts.Values.Select(c => c.Name).ToHashSet();
            var name = BotNames.FirstOrDefault(n => !used.Contains(n)) ?? $"Drone {_nextCraftId}";
            AddCraft(name, isBot: true);
        }
        else if (bots > want)
        {
            // Retire the bot with the least to lose (a knocked-out one if possible).
            var victim = _crafts.Values.Where(c => c.IsBot).OrderBy(c => c.Alive).ThenBy(c => c.Score).First();
            RemoveCraft(victim.Id);
        }
    }

    /// <summary>Settle the bot count now instead of over the next few seconds.</summary>
    public void BalanceBotsNow()
    {
        for (var k = 0; k < 64; k++)
        {
            var before = BotCount;
            _botBalanceTimer = 0;
            BalanceBots(0);
            if (BotCount == before) break;
        }
    }

    private void Spawn(Craft c)
    {
        (double x, double y) best = (0, 0);
        var bestGap = double.MinValue;
        for (var attempt = 0; attempt < 24; attempt++)
        {
            var p = RandomPoint(Rules.ArenaRadius * 0.9);
            var gap = double.MaxValue;
            foreach (var o in _crafts.Values)
            {
                if (o == c || !o.Alive) continue;
                var g = Math.Sqrt((o.X - p.x) * (o.X - p.x) + (o.Y - p.y) * (o.Y - p.y)) - o.Radius;
                gap = Math.Min(gap, g);
            }
            if (gap > bestGap) { bestGap = gap; best = p; }
            if (gap > 400) break;
        }
        c.X = best.x;
        c.Y = best.y;
    }

    private (double x, double y) RandomPoint(double maxRadius)
    {
        var a = _rng.NextDouble() * Math.PI * 2;
        var r = Math.Sqrt(_rng.NextDouble()) * maxRadius;
        return (Math.Cos(a) * r, Math.Sin(a) * r);
    }

    private static (double x, double y) ClampToArena(double x, double y, double margin)
    {
        var d = Math.Sqrt(x * x + y * y);
        var limit = Rules.ArenaRadius - margin;
        return d <= limit ? (x, y) : (x / d * limit, y / d * limit);
    }

    private int PickHue()
    {
        // Spread colours around the wheel, away from the ones in use.
        var used = _crafts.Values.Select(c => c.Hue).ToList();
        var best = 0;
        var bestGap = -1;
        for (var k = 0; k < 24; k++)
        {
            var h = (k * 15 + _rng.Next(15)) % 360;
            var gap = used.Count == 0 ? 180 : used.Min(u => Math.Min(Math.Abs(u - h), 360 - Math.Abs(u - h)));
            if (gap > bestGap) { bestGap = gap; best = h; }
        }
        return best;
    }
}
