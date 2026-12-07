namespace ArenaIo.Server.Sim;

/// <summary>One step of player intent: where to head, how hard, and whether to surge.</summary>
/// <param name="Seq">Client sequence number, echoed back so the client can reconcile.</param>
/// <param name="Angle">Heading in radians.</param>
/// <param name="Throttle">0..1 share of top speed.</param>
/// <param name="Dash">Surge pressed during this step.</param>
/// <param name="Dt">Seconds this input lasts.</param>
public readonly record struct InputCmd(int Seq, double Angle, double Throttle, bool Dash, double Dt);

/// <summary>
/// Movement of a single craft. Deterministic and free of collisions, so the client
/// (client/src/app/sim/physics.ts) runs the exact same code to predict its own craft.
/// </summary>
public static class Physics
{
    public static void Step(Craft c, in InputCmd input, double dt)
    {
        c.DashCooldown = Math.Max(0, c.DashCooldown - dt);
        var throttle = Math.Clamp(input.Throttle, 0, 1);
        var cos = Math.Cos(input.Angle);
        var sin = Math.Sin(input.Angle);

        if (input.Dash && c.DashCooldown <= 0)
        {
            c.Mass = Math.Max(Rules.MinMass, c.Mass * (1 - Rules.DashCost));
            c.DashTime = Rules.DashTime;
            c.DashCooldown = Rules.DashCooldown;
            var surge = Rules.MaxSpeed(c.Mass) * Rules.DashSpeedFactor;
            c.Vx = cos * surge;
            c.Vy = sin * surge;
        }

        if (c.DashTime > 0)
        {
            c.DashTime = Math.Max(0, c.DashTime - dt);
            var drag = Math.Max(0, 1 - Rules.DashDrag * dt);
            c.Vx *= drag;
            c.Vy *= drag;
        }
        else
        {
            var max = Rules.MaxSpeed(c.Mass) * throttle;
            var k = Math.Min(1, Rules.Steering * dt);
            c.Vx += (cos * max - c.Vx) * k;
            c.Vy += (sin * max - c.Vy) * k;
        }

        c.X += c.Vx * dt;
        c.Y += c.Vy * dt;
        KeepInside(c);
    }

    /// <summary>The arena is a disc: slide along its rim instead of leaving it.</summary>
    public static void KeepInside(Craft c)
    {
        var limit = Rules.ArenaRadius - Rules.Radius(c.Mass) * 0.5;
        var d = Math.Sqrt(c.X * c.X + c.Y * c.Y);
        if (d <= limit || d == 0) return;
        var nx = c.X / d;
        var ny = c.Y / d;
        c.X = nx * limit;
        c.Y = ny * limit;
        var outward = c.Vx * nx + c.Vy * ny;
        if (outward > 0)
        {
            c.Vx -= outward * nx;
            c.Vy -= outward * ny;
        }
    }
}
