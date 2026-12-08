# Arena.io

A real-time browser arena for the office. Everyone shares one glowing disc-shaped arena; each pilot
flies a small neon orb trailing a **comet tail**. Collect sparks and gold cores to grow, engulf
smaller orbs, trap rivals with your tail, and use a **Surge** to strike above your weight. Rounds last 3 minutes, then a results screen shows the
standings and the next round starts by itself. AI bots keep the arena busy when you play alone and
step aside as coworkers join.

Open the link, type a name, press **Launch**. That's it.

## How to play

| | |
|---|---|
| **Steer** | Point the mouse (the further from your orb, the faster), or use WASD / arrow keys |
| **Surge** | Left click or Space. A short burst of speed that costs 5% of your mass and recharges in 2.5 s |
| **Grow** | Sparks are worth 1, gold cores 12, and the shards scattered by fights are worth what was lost |
| **Engulf** | A craft at least 20% heavier than another swallows it once its centre is under you |
| **Pull** | Big crafts tug nearby crafts they could swallow toward them, and reach further for pickups |
| **Comet tail** | Your tail grows with your mass. Anyone who touches it is knocked out, and you get the credit, unless they're big enough to eat you: then they plough through and shorten it. Race ahead of a rival and cut across its path |
| **Tail cut** | Surging through a tail slices it instead: the owner loses 8% of its mass as shards along the cut-off part |
| **Surge strike** | While surging you hit 1.5× as hard: touching anything up to 25% *bigger* than you knocks it out |
| **Ram** | A surge into something too big to knock out still chips 12% of its mass off as shards |
| **Respawn** | Knocked-out pilots return after 2.5 s with a 2 s shield |
| **Score** | Peak mass this round + 50 per knockout. The best round per name today is kept in "Today's best" |

Big crafts are a little slower and lose mass above 200 (1% of the excess per second), so nobody
stays on top for free. When you knock someone out, a quarter of its mass is scattered along its tail.

## How it works

```
client/   Angular 21 app: canvas renderer, HUD, SignalR client
server/   ASP.NET Core 10: SignalR hub, game loop, simulation, tests
```

- **Server-authoritative**: `GameLoop` ticks the `Arena` simulation at 25 Hz (paced by the wall
  clock, so Windows' coarse timers don't slow the game) and broadcasts a compact snapshot every tick.
  Pickups are sent as additions and removals only.
- **Interpolation**: other crafts are drawn 2.5 ticks (100 ms) in the past, blended between the two
  surrounding snapshots, so they move smoothly despite network jitter.
- **Client-side prediction**: your own craft runs the same movement code locally
  (`client/src/app/sim/physics.ts` mirrors `server/ArenaIo.Server/Sim/Physics.cs`). Each 40 ms
  input step is sent with a sequence number. When a snapshot arrives the client takes the server's
  state, replays the inputs the server hasn't processed yet, and fades any leftover difference out
  over about 100 ms instead of snapping.
- **Comet tails** are never sent over the network: server and client both rebuild them from where
  each head has been, with the same sampling (`Craft.UpdateTail` / `updateTail` in `physics.ts`).
  Tail cuts are announced as events so the client trims its copy at the same point.
- **Bots** (`BotBrain`) flee what can eat them (noticing a little late, so they can be caught),
  chase what they can eat (and surge to finish it), race ahead of rivals to cross their path,
  steer around tails that could knock them out, and otherwise graze the best nearby pickups. There are always at least 3; up to 12 crafts in total
  are filled with bots.
- **Today's best** is kept in memory and resets at midnight or when the server restarts.

All rule numbers live in `server/ArenaIo.Server/Sim/Rules.cs`. If you change a movement constant,
change it in `client/src/app/sim/physics.ts` too.

## Run locally

Prerequisites: .NET 10 SDK and Node 22+.

```powershell
cd server/ArenaIo.Server
dotnet run --launch-profile http        # http://localhost:5094
```

```powershell
cd client
npm install
npx ng serve --port 4700                # http://localhost:4700 (proxies /hubs and /api to :5094)
```

Open http://localhost:4700 in two tabs to play against yourself.

Shorter rounds for a quick session: set `Arena__RoundSeconds` (at least 15) before starting the server:

```powershell
$env:Arena__RoundSeconds = 60; dotnet run --launch-profile http
```

## Tests

```powershell
cd server
dotnet test
```

The tests cover the core rules: growth from pickups, engulfing, bouncing, surge knockouts and rams,
comet tails (growth, knockouts, surge cuts, ploughing through, shields), the size pull,
the surge cooldown, the arena edge, shields and respawn, round end and reset, bots making room for
humans, prediction matching the server, and today's best.

## Deploy

Live: https://arena-io-644i.onrender.com (code: https://github.com/DanCasDevMan/ArenaIo)

One container serves both the Angular build (as static files) and the game server.

```powershell
docker build -t arena-io .
docker run -p 8080:8080 arena-io
```

`render.yaml` is a Render Blueprint: in the Render dashboard choose **New > Blueprint** and pick
the repository. The free plan sleeps after 15 minutes without traffic, so the first visit after a
quiet spell takes a little while to wake it, and a restart clears today's best.
