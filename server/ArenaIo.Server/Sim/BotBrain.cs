namespace ArenaIo.Server.Sim;

/// <summary>
/// A simple, readable opponent: flee what can eat you, chase what you can eat, otherwise graze.
/// Each bot gets its own temperament so the arena doesn't feel like clones.
/// </summary>
public sealed class BotBrain
{
    private readonly Random _rng;
    private readonly double _aggression; // 0..1: how far it will chase and how readily it surges
    private readonly double _reaction; // seconds between decisions
    private double _thinkIn;
    private double _angle;
    private double _throttle = 1;
    private bool _dashQueued;
    private double _wander;

    public BotBrain(Random rng)
    {
        _rng = rng;
        _aggression = 0.3 + rng.NextDouble() * 0.7;
        _reaction = 0.12 + rng.NextDouble() * 0.2;
        _wander = rng.NextDouble() * Math.PI * 2;
    }

    public InputCmd Think(Craft me, Arena arena, double dt)
    {
        _thinkIn -= dt;
        if (_thinkIn <= 0)
        {
            _thinkIn = _reaction;
            Decide(me, arena);
        }
        var dash = _dashQueued;
        _dashQueued = false;
        return new InputCmd(0, _angle, _throttle, dash, dt);
    }

    private void Decide(Craft me, Arena arena)
    {
        var r = me.Radius;
        Craft? threat = null;
        var threatDist = double.MaxValue;
        Craft? prey = null;
        var preyScore = double.MaxValue;
        var canSurge = me.DashCooldown <= 0;

        foreach (var o in arena.Crafts)
        {
            if (o == me || !o.Alive) continue;
            var d = Dist(me, o) - r - o.Radius;

            var dangerous = Rules.Outweighs(o.Mass, false, me.Mass)
                || (o.DashCooldown <= 0 && Rules.Outweighs(o.Mass, true, me.Mass) && d < 180);
            // Bots notice threats late (and the timid ones a bit earlier), so they can be caught.
            var noticeAt = 90 + 120 * (1 - _aggression) + o.Radius * 0.5;
            if (dangerous && me.Shield <= 0 && d < noticeAt && d < threatDist)
            {
                threat = o;
                threatDist = d;
            }

            var edible = o.Shield <= 0 && (Rules.Outweighs(me.Mass, false, o.Mass)
                || (canSurge && Rules.Outweighs(me.Mass, true, o.Mass)));
            if (edible && d < 350 + 450 * _aggression)
            {
                var value = d / Math.Sqrt(o.Mass); // prefer near and juicy
                if (value < preyScore) { prey = o; preyScore = value; }
            }
        }

        if (threat is not null)
        {
            var away = Math.Atan2(me.Y - threat.Y, me.X - threat.X);
            _angle = away + (_rng.NextDouble() - 0.5) * 1.1;
            _throttle = 1;
            if (canSurge && threatDist < 60 && _rng.NextDouble() < 0.5 + _aggression * 0.3) _dashQueued = true;
        }
        else if (prey is not null)
        {
            // Lead the target a little.
            var lead = 0.25;
            var tx = prey.X + prey.Vx * lead;
            var ty = prey.Y + prey.Vy * lead;
            _angle = Math.Atan2(ty - me.Y, tx - me.X);
            _throttle = 1;
            var gap = Dist(me, prey) - r - prey.Radius;
            var needsSurge = !Rules.Outweighs(me.Mass, false, prey.Mass);
            if (canSurge && gap < 70 + 60 * _aggression && (needsSurge || _rng.NextDouble() < _aggression * 0.4))
                _dashQueued = true;
        }
        else if (Cutoff(me, arena) is { } cut)
        {
            _angle = cut;
            _throttle = 1;
        }
        else
        {
            Graze(me, arena);
        }

        AvoidTails(me, arena);

        // Stay away from the rim.
        var fromCentre = Math.Sqrt(me.X * me.X + me.Y * me.Y);
        if (fromCentre > Rules.ArenaRadius - r - 120)
        {
            var inward = Math.Atan2(-me.Y, -me.X);
            _angle = Blend(_angle, inward, 0.6);
        }
    }

    /// <summary>Bold bots race ahead of a nearby craft so it runs into their tail.</summary>
    private double? Cutoff(Craft me, Arena arena)
    {
        if (_aggression < 0.55 || me.Shield > 0) return null;
        Craft? best = null;
        var bestDist = 450.0;
        foreach (var o in arena.Crafts)
        {
            if (o == me || !o.Alive || o.Shield > 0) continue;
            if (o.Mass >= me.Mass * Rules.TailPlowRatio) continue; // it would plough straight through
            var speed = Math.Sqrt(o.Vx * o.Vx + o.Vy * o.Vy);
            if (speed < 80) continue;
            var d = Dist(me, o);
            if (d < bestDist) { best = o; bestDist = d; }
        }
        if (best is null) return null;
        // Aim well ahead of it, offset to the side we're already on, so our tail ends up across its path.
        var lead = 0.9;
        var tx = best.X + best.Vx * lead;
        var ty = best.Y + best.Vy * lead;
        return Math.Atan2(ty - me.Y, tx - me.X);
    }

    /// <summary>Look a little ahead; if a foreign tail is there, veer to whichever side is clear.</summary>
    private void AvoidTails(Craft me, Arena arena)
    {
        if (me.Surging) return;
        var look = me.Radius + 70;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var angle = _angle + (attempt == 0 ? 0 : (attempt % 2 == 1 ? 1 : -1) * ((attempt + 1) / 2) * 0.7);
            var px = me.X + Math.Cos(angle) * look;
            var py = me.Y + Math.Sin(angle) * look;
            if (!TailNear(me, arena, px, py))
            {
                _angle = angle;
                return;
            }
        }
        // Boxed in: surge through if we can.
        if (me.DashCooldown <= 0) _dashQueued = true;
    }

    private static bool TailNear(Craft me, Arena arena, double x, double y)
    {
        foreach (var o in arena.Crafts)
        {
            if (o == me || !o.Alive || o.Shield > 0 || o.Tail.Count < 2) continue;
            if (me.Mass >= o.Mass * Rules.TailPlowRatio) continue; // harmless to us
            var reach = me.Radius * 0.8 + Rules.TailHalfWidth(o.Mass) + 10;
            if (Arena.FirstTailHit(o, x, y, reach) >= 0) return true;
        }
        return false;
    }

    private void Graze(Craft me, Arena arena)
    {
        Pellet? best = null;
        var bestValue = double.MaxValue;
        foreach (var p in arena.Pellets)
        {
            var dx = p.X - me.X;
            var dy = p.Y - me.Y;
            var d2 = dx * dx + dy * dy;
            if (d2 > 900 * 900) continue;
            var value = Math.Sqrt(d2) / p.Mass;
            if (value < bestValue) { bestValue = value; best = p; }
        }
        if (best is not null)
        {
            _angle = Math.Atan2(best.Y - me.Y, best.X - me.X);
        }
        else
        {
            _wander += (_rng.NextDouble() - 0.5) * 0.8;
            _angle = _wander;
        }
        _throttle = 0.85 + _rng.NextDouble() * 0.15;
    }

    private static double Dist(Craft a, Craft b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double Blend(double a, double b, double t)
    {
        var diff = Math.Atan2(Math.Sin(b - a), Math.Cos(b - a));
        return a + diff * t;
    }
}
