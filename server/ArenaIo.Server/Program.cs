using ArenaIo.Server.Hosting;
using ArenaIo.Server.Hubs;
using ArenaIo.Server.Sim;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSignalR();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<TodaysBest>();
builder.Services.AddSingleton<ArenaHost>();
builder.Services.AddHostedService<GameLoop>();

var app = builder.Build();

// In production the Angular build is copied into wwwroot, so one process serves both.
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapHub<ArenaHub>("/hubs/arena");
app.MapGet("/api/health", (ArenaHost host) => Results.Ok(new { status = "ok", players = host.Players }));
app.MapFallbackToFile("index.html");

app.Run();
