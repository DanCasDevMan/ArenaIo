using ArenaIo.Server.Sim;

namespace ArenaIo.Server.Tests;

public class ArenaTests
{
    private const double Dt = Rules.TickDt;

    private static Arena EmptyArena()
    {
        var arena = new Arena(new Random(7), withBots: false);
        arena.ClearPellets();
        return arena;
    }

    private static Craft Place(Arena arena, string name, double x, double y, double mass)
    {
        var c = arena.AddCraft(name);
        c.X = x;
        c.Y = y;
        c.Mass = mass;
        c.Shield = 0;
        return c;
    }

    /// <summary>Ticks without moving the crafts (no queued input) so only the rules act.</summary>
    private static void TickOnce(Arena arena) => arena.Tick(Dt);

    [Fact]
    public void Bigger_crafts_are_larger_and_slower()
    {
        Assert.True(Rules.Radius(100) > Rules.Radius(10));
        Assert.True(Rules.MaxSpeed(100) < Rules.MaxSpeed(10));
        Assert.Equal(Rules.BaseSpeed, Rules.MaxSpeed(Rules.StartMass), 6);
    }

    [Fact]
    public void Collecting_a_mote_adds_its_mass()
    {
        var arena = EmptyArena();
        var c = Place(arena, "A", 0, 0, 10);
        arena.AddPellet(5, 0, PelletKind.Mote, Rules.MoteMass);
        arena.AddPellet(900, 0, PelletKind.Mote, Rules.MoteMass);

        TickOnce(arena);

        Assert.Equal(11, c.Mass, 6);
        Assert.Single(arena.Pellets, p => p.Kind == PelletKind.Mote && p.X == 900);
    }

    [Fact]
    public void A_clearly_bigger_craft_engulfs_a_smaller_one()
    {
        var arena = EmptyArena();
        var big = Place(arena, "Big", 0, 0, 100);
        var small = Place(arena, "Small", 10, 0, 20);

        TickOnce(arena);

        Assert.False(small.Alive);
        Assert.Equal(1, big.Kos);
        Assert.Equal(100 + 20 * Rules.KillerShare, big.Mass, 6);
        Assert.Contains(arena.Events, e => e.Kind == EventKind.Knockout && e.A == big.Id && e.B == small.Id);
        // Part of the victim is scattered as shards for others to grab.
        Assert.Contains(arena.Pellets, p => p.Kind == PelletKind.Shard);
    }

    [Fact]
    public void Similar_sized_crafts_bounce_instead_of_absorbing()
    {
        var arena = EmptyArena();
        var a = Place(arena, "A", 0, 0, 50);
        var b = Place(arena, "B", 20, 0, 55);

        TickOnce(arena);

        Assert.True(a.Alive);
        Assert.True(b.Alive);
        var d = Math.Abs(b.X - a.X);
        Assert.True(d >= a.Radius + b.Radius - 0.01, $"still overlapping: {d}");
        Assert.True(a.Vx < 0 && b.Vx > 0, "they should be pushed apart");
    }

    [Fact]
    public void A_surge_lets_a_slightly_smaller_craft_knock_out_a_bigger_one()
    {
        var arena = EmptyArena();
        var hunter = Place(arena, "Hunter", 0, 0, 90);
        var target = Place(arena, "Target", Rules.Radius(90) + Rules.Radius(100) + 5, 0, 100);

        arena.QueueInput(hunter.Id, new InputCmd(1, 0, 1, Dash: true, Dt));
        TickOnce(arena);

        Assert.False(target.Alive);
        Assert.Equal(1, hunter.Kos);
    }

    [Fact]
    public void A_surge_into_a_much_bigger_craft_only_knocks_shards_off_it()
    {
        var arena = EmptyArena();
        var hunter = Place(arena, "Hunter", 0, 0, 20);
        var wall = Place(arena, "Wall", Rules.Radius(20) + Rules.Radius(200) + 20, 0, 200);
        hunter.Vx = 400;

        arena.QueueInput(hunter.Id, new InputCmd(1, 0, 1, Dash: true, Dt));
        TickOnce(arena);

        Assert.True(wall.Alive);
        Assert.True(hunter.Alive);
        Assert.Equal(200 * (1 - Rules.RamSpill), wall.Mass, 3);
        Assert.Contains(arena.Events, e => e.Kind == EventKind.Ram && e.B == wall.Id);
    }

    [Fact]
    public void Surge_has_a_cooldown_and_costs_mass()
    {
        var c = new Craft(1, "A", 0, false) { Mass = 100 };
        Physics.Step(c, new InputCmd(1, 0, 1, true, Dt), Dt);
        Assert.True(c.Surging);
        Assert.Equal(100 * (1 - Rules.DashCost), c.Mass, 6);

        var massAfterFirst = c.Mass;
        Physics.Step(c, new InputCmd(2, 0, 1, true, Dt), Dt);
        Assert.Equal(massAfterFirst, c.Mass, 6); // second press ignored while cooling down
    }

    [Fact]
    public void Crafts_cannot_leave_the_arena()
    {
        var c = new Craft(1, "A", 0, false) { X = Rules.ArenaRadius - 5, Y = 0, Vx = 500 };
        for (var k = 0; k < 50; k++) Physics.Step(c, new InputCmd(k, 0, 1, false, Dt), Dt);
        Assert.True(Math.Sqrt(c.X * c.X + c.Y * c.Y) <= Rules.ArenaRadius);
    }

    [Fact]
    public void Shielded_crafts_cannot_be_knocked_out()
    {
        var arena = EmptyArena();
        var big = Place(arena, "Big", 0, 0, 100);
        var fresh = Place(arena, "Fresh", 5, 0, 10);
        fresh.Shield = 1;

        TickOnce(arena);

        Assert.True(fresh.Alive);
        Assert.Equal(0, big.Kos);
    }

    [Fact]
    public void A_knocked_out_craft_respawns_small_after_a_delay()
    {
        var arena = EmptyArena();
        Place(arena, "Big", 0, 0, 100);
        var small = Place(arena, "Small", 10, 0, 20);
        TickOnce(arena);
        Assert.False(small.Alive);

        for (var t = 0.0; t < Rules.RespawnDelay + Dt; t += Dt) TickOnce(arena);

        Assert.True(small.Alive);
        Assert.Equal(Rules.StartMass, small.Mass);
        Assert.True(small.Shield > 0);
    }

    [Fact]
    public void Round_ends_with_standings_then_the_next_round_resets_scores()
    {
        var arena = EmptyArena();
        var winner = Place(arena, "Winner", 0, 0, 100);
        Place(arena, "Loser", 10, 0, 20);
        TickOnce(arena);
        Assert.Equal(1, winner.Kos);

        arena.ForceEndRound();
        TickOnce(arena);

        Assert.Equal(Phase.Results, arena.Phase);
        Assert.NotNull(arena.RoundEnded);
        Assert.Equal("Winner", arena.RoundEnded![0].Name);
        Assert.Equal(Rules.Score(winner.PeakMass, 1), arena.RoundEnded[0].Score);

        var round = arena.Round;
        for (var t = 0.0; t < Rules.ResultsSeconds + Dt; t += Dt) TickOnce(arena);

        Assert.Equal(Phase.Playing, arena.Phase);
        Assert.Equal(round + 1, arena.Round);
        Assert.Equal(0, winner.Kos);
        Assert.Equal(Rules.StartMass, winner.Mass);
        Assert.Equal(Rules.MoteTarget, arena.Pellets.Count(p => p.Kind == PelletKind.Mote));
    }

    [Fact]
    public void Bots_make_room_as_humans_join()
    {
        var arena = new Arena(new Random(1));
        arena.BalanceBotsNow();
        Assert.Equal(Rules.TargetCrafts, arena.BotCount);

        for (var k = 0; k < 4; k++) arena.AddCraft($"Human {k}");
        arena.BalanceBotsNow();
        Assert.Equal(Rules.TargetCrafts - 4, arena.BotCount);

        for (var k = 0; k < 20; k++) arena.AddCraft($"Crowd {k}");
        arena.BalanceBotsNow();
        Assert.Equal(Rules.MinBots, arena.BotCount);
    }

    [Fact]
    public void Bots_play_a_round_without_crashing_and_someone_scores()
    {
        var arena = new Arena(new Random(3));
        arena.BalanceBotsNow();
        for (var t = 0; t < Rules.TickRate * 60; t++) arena.Tick(Dt);

        Assert.All(arena.Crafts, c => Assert.True(Math.Sqrt(c.X * c.X + c.Y * c.Y) <= Rules.ArenaRadius));
        Assert.Contains(arena.Crafts, c => c.Mass > Rules.StartMass * 2 || c.Kos > 0);
    }

    [Fact]
    public void Human_crafts_move_only_by_the_inputs_they_send()
    {
        var arena = EmptyArena();
        var c = Place(arena, "A", 0, 0, 10);
        TickOnce(arena);
        Assert.Equal(0, c.X, 6);

        arena.QueueInput(c.Id, new InputCmd(1, 0, 1, false, Dt));
        arena.QueueInput(c.Id, new InputCmd(2, 0, 1, false, Dt));
        TickOnce(arena);

        // Replaying the same inputs locally (as the client does) lands in the same place.
        var predicted = new Craft(99, "P", 0, false) { Mass = 10 };
        Physics.Step(predicted, new InputCmd(1, 0, 1, false, Dt), Dt);
        Physics.Step(predicted, new InputCmd(2, 0, 1, false, Dt), Dt);
        Assert.Equal(predicted.X, c.X, 9);
        Assert.Equal(2, c.LastSeq);
    }
}

public class CometTailTests
{
    private const double Dt = Rules.TickDt;

    private static Arena EmptyArena()
    {
        var arena = new Arena(new Random(11), withBots: false);
        arena.ClearPellets();
        return arena;
    }

    private static Craft Place(Arena arena, string name, double x, double y, double mass)
    {
        var c = arena.AddCraft(name);
        c.X = x;
        c.Y = y;
        c.Mass = mass;
        c.Shield = 0;
        return c;
    }

    /// <summary>Lays a straight tail behind a craft heading +x, as if it had flown there.</summary>
    private static void LayTail(Craft c, double length)
    {
        c.Tail.Clear();
        for (var d = 0.0; d <= length; d += Rules.TailSpacing) c.Tail.Add((c.X - d, c.Y));
    }

    [Fact]
    public void Tail_follows_the_head_and_is_capped_by_mass()
    {
        var c = new Craft(1, "A", 0, false) { Mass = 10 };
        for (var k = 0; k < 200; k++)
        {
            c.X += 15;
            c.UpdateTail();
        }

        var length = 0.0;
        for (var i = 1; i < c.Tail.Count; i++) length += Math.Abs(c.Tail[i].X - c.Tail[i - 1].X);
        Assert.InRange(length, Rules.TailLength(10) - Rules.TailSpacing, Rules.TailLength(10));
        Assert.True(c.Tail[0].X > c.Tail[^1].X, "newest point first");

        c.Mass = 200;
        for (var k = 0; k < 200; k++)
        {
            c.X += 15;
            c.UpdateTail();
        }
        Assert.True(c.Tail.Count > 20, "bigger crafts grow longer tails");
    }

    [Fact]
    public void Touching_a_tail_knocks_you_out_and_credits_its_owner()
    {
        var arena = EmptyArena();
        var owner = Place(arena, "Owner", 0, 0, 40);
        LayTail(owner, 300);
        var victim = Place(arena, "Victim", -200, 15, 40); // same size, brushing the tail

        arena.Tick(Dt);

        Assert.False(victim.Alive);
        Assert.Equal(1, owner.Kos);
        Assert.Contains(arena.Events, e => e.Kind == EventKind.Knockout && e.A == owner.Id && e.B == victim.Id);
    }

    [Fact]
    public void Even_a_giant_is_knocked_out_by_a_small_crafts_body()
    {
        var arena = EmptyArena();
        var small = Place(arena, "Small", 0, 0, 12);
        LayTail(small, 300);
        var giant = Place(arena, "Giant", -150, Rules.Radius(300) + 2, 300); // its edge just over the body

        arena.Tick(Dt);

        Assert.False(giant.Alive);
        Assert.Equal(1, small.Kos);
        Assert.True(small.Mass > 12 + 300 * Rules.KillerShare * 0.9, "the small craft takes the giant's mass");
    }

    [Fact]
    public void Surging_into_a_body_does_not_save_you()
    {
        var arena = EmptyArena();
        var owner = Place(arena, "Owner", 0, 0, 40);
        LayTail(owner, 300);
        var surger = Place(arena, "Surger", -200, 60, 20);

        arena.QueueInput(surger.Id, new InputCmd(1, -Math.PI / 2, 1, Dash: true, Dt));
        arena.Tick(Dt);

        Assert.False(surger.Alive);
        Assert.Equal(1, owner.Kos);
    }

    [Fact]
    public void Small_crafts_have_a_body_long_enough_to_wrap_a_bigger_one()
    {
        var bigRadius = Rules.Radius(100);
        var smallMass = 25.0;
        var loop = 2 * Math.PI * (bigRadius + Rules.TailHalfWidth(smallMass) + Rules.Radius(smallMass));
        Assert.True(Rules.TailLength(smallMass) > loop, $"{Rules.TailLength(smallMass)} < {loop}");
    }

    [Fact]
    public void Your_own_tail_is_harmless_and_shielded_owners_tails_are_too()
    {
        var arena = EmptyArena();
        var a = Place(arena, "A", 0, 0, 40);
        LayTail(a, 300);
        arena.Tick(Dt);
        Assert.True(a.Alive);

        var fresh = Place(arena, "Fresh", 600, 0, 40);
        LayTail(fresh, 300);
        fresh.Shield = 1;
        var passer = Place(arena, "Passer", 450, 10, 40);
        arena.Tick(Dt);
        Assert.True(passer.Alive);
    }

    [Fact]
    public void Big_crafts_pull_smaller_ones_in()
    {
        var arena = EmptyArena();
        var big = Place(arena, "Big", 0, 0, 200);
        var small = Place(arena, "Small", big.Radius + Rules.Radius(10) + 40, 0, 10);

        arena.Tick(Dt);

        Assert.True(small.Vx < 0, "small craft drifts toward the big one");
        Assert.Equal(0, big.Vx, 6);
    }

    [Fact]
    public void A_knocked_out_craft_spills_its_tail_as_shards()
    {
        var arena = EmptyArena();
        var big = Place(arena, "Big", 0, 0, 100);
        var small = Place(arena, "Small", 10, 0, 20);
        LayTail(small, 200);

        arena.Tick(Dt);

        Assert.False(small.Alive);
        Assert.Empty(small.Tail);
        Assert.Contains(arena.Pellets, p => p.Kind == PelletKind.Shard && p.X < -100);
    }
}

public class TodaysBestTests
{
    [Fact]
    public void Keeps_each_players_best_round_only()
    {
        var best = new TodaysBest(TimeProvider.System);
        best.Record("Ana", 120, 1);
        best.Record("ana", 90, 0);
        best.Record("Bo", 300, 4);
        best.Record("ANA", 150, 2);

        var top = best.Top();
        Assert.Equal(["Bo", "ANA"], top.Select(e => e.Name));
        Assert.Equal(150, top[1].Score);
    }
}

public class NameTests
{
    [Theory]
    [InlineData("  Zed  ", "Zed")]
    [InlineData("", "Pilot")]
    [InlineData("A very long name indeed", "A very long name")]
    public void Names_are_trimmed_and_capped(string input, string expected) =>
        Assert.Equal(expected, ArenaIo.Server.Hosting.ArenaHost.CleanName(input));
}
