using ArenaIo.Server.Hosting;
using ArenaIo.Server.Sim;
using Microsoft.AspNetCore.SignalR;

namespace ArenaIo.Server.Hubs;

/// <summary>
/// Every connection receives snapshots (the title screen shows the live arena behind it);
/// <see cref="Join"/> puts a craft in the arena for this connection.
/// </summary>
public sealed class ArenaHub(ArenaHost host) : Hub
{
    public WelcomeDto Watch() => host.Welcome();

    public int Join(string name) => host.Join(Context.ConnectionId, name);

    public void Input(int seq, double angle, double throttle, bool dash, double dt) =>
        host.Input(Context.ConnectionId, new InputCmd(seq, angle, throttle, dash, dt));

    public void Leave() => host.Leave(Context.ConnectionId);

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        host.Leave(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
