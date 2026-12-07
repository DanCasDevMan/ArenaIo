using ArenaIo.Server.Hubs;
using ArenaIo.Server.Sim;
using Microsoft.AspNetCore.SignalR;

namespace ArenaIo.Server.Hosting;

/// <summary>Ticks the arena at <see cref="Rules.TickRate"/> Hz (wall-clock paced) and broadcasts a snapshot every tick.</summary>
public sealed class GameLoop(ArenaHost host, IHubContext<ArenaHub> hub, ILogger<GameLoop> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Timers on Windows only fire every ~15.6 ms, so a 40 ms timer really ticks at ~47 ms.
        // Wake often and run however many ticks the wall clock says are due instead.
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(5));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long done = 0;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var due = (long)(clock.Elapsed.TotalSeconds * Rules.TickRate);
            if (due - done > Rules.TickRate) done = due - 1; // after a long stall, don't fast-forward
            if (done >= due) continue;
            done++;
            try
            {
                var output = host.Tick();
                if (output.Roster is not null) await hub.Clients.All.SendAsync("roster", output.Roster, stoppingToken);
                if (output.RoundEnd is not null) await hub.Clients.All.SendAsync("roundEnd", output.RoundEnd, stoppingToken);
                await hub.Clients.All.SendAsync("snap", output.Snapshot, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Arena tick failed");
            }
        }
    }
}
