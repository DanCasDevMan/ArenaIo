import { Injectable, signal } from '@angular/core';
import { HubConnection, HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import { InputCmd, MoveState, Rules, step } from '../sim/physics';
import { BestEntry, C, CraftTuple, EventTuple, Flag, PelletTuple, RosterEntry, RoundEnd, Snapshot, Welcome } from './protocol';

export interface Pellet {
  id: number;
  x: number;
  y: number;
  kind: number;
  hue: number;
  born: number;
}

/** A craft as the renderer sees it this frame (interpolated, or predicted for your own). */
export interface ViewCraft {
  id: number;
  x: number;
  y: number;
  vx: number;
  vy: number;
  mass: number;
  flags: number;
  score: number;
  kos: number;
  respawn: number;
  dashCooldown: number;
  name: string;
  hue: number;
  bot: boolean;
  me: boolean;
}

export interface BoardRow {
  id: number;
  name: string;
  hue: number;
  score: number;
  kos: number;
  bot: boolean;
  me: boolean;
  rank: number;
}

type Status = 'connecting' | 'online' | 'reconnecting' | 'offline';

const NAME_KEY = 'arenaio.name';
const INTERP_TICKS = 2.5; // render others this far behind the newest snapshot
const TICK_MS = 1000 / Rules.tickRate;

/**
 * Connection to the arena server plus everything derived from it: the snapshot buffer others are
 * interpolated from, the pickups, and client-side prediction of your own craft.
 */
@Injectable({ providedIn: 'root' })
export class ArenaService {
  private readonly hub: HubConnection = new HubConnectionBuilder()
    .withUrl('/hubs/arena')
    .withAutomaticReconnect([0, 1000, 2000, 5000, 5000, 10000])
    .configureLogging(LogLevel.Warning)
    .build();

  // --- signals for the Angular overlay (updated a few times a second, not per frame)
  readonly status = signal<Status>('connecting');
  readonly myId = signal<number | null>(null);
  readonly board = signal<BoardRow[]>([]);
  readonly best = signal<BestEntry[]>([]);
  readonly lastRound = signal<RoundEnd | null>(null);
  readonly phase = signal<0 | 1>(0);
  readonly remaining = signal<number>(Rules.roundSeconds);
  readonly round = signal(1);
  readonly me = signal<ViewCraft | null>(null);
  readonly playersOnline = signal(0);

  // --- per-frame state for the renderer
  readonly roster = new Map<number, RosterEntry>();
  readonly pellets = new Map<number, Pellet>();
  private readonly snaps: Snapshot[] = [];
  /** local ms minus tick * TICK_MS: maps server ticks onto the local clock. */
  private tickOffset: number | null = null;
  readonly events: { e: EventTuple; at: number }[] = [];
  private readonly dying: { id: number; at: number }[] = [];

  // --- prediction
  private seq = 0;
  private readonly pending: InputCmd[] = [];
  private predicted: MoveState | null = null;
  private previous: MoveState | null = null;
  private accumulator = 0;
  /** Visual error left over from a correction; decays to zero so corrections never pop. */
  private correction = { x: 0, y: 0 };
  private myLatest: CraftTuple | null = null;
  private dashQueued = false;
  private playingAs: string | null = null;
  private lastOverlayUpdate = 0;

  constructor() {
    this.hub.on('snap', (s: Snapshot) => this.onSnapshot(s));
    this.hub.on('roster', (r: RosterEntry[]) => this.setRoster(r));
    this.hub.on('roundEnd', (r: RoundEnd) => {
      this.lastRound.set(r);
      this.best.set(r.best);
    });
    this.hub.onreconnecting(() => this.status.set('reconnecting'));
    this.hub.onreconnected(() => this.resync());
    this.hub.onclose(() => {
      this.status.set('offline');
      setTimeout(() => void this.start(), 2000);
    });
    void this.start();
  }

  get savedName(): string {
    return localStorage.getItem(NAME_KEY) ?? '';
  }

  private async start(): Promise<void> {
    if (this.hub.state !== HubConnectionState.Disconnected) return;
    try {
      this.status.set('connecting');
      await this.hub.start();
      await this.resync();
    } catch {
      this.status.set('offline');
      setTimeout(() => void this.start(), 2000);
    }
  }

  /** After (re)connecting: fetch the world, and put your craft back if you were playing. */
  private async resync(): Promise<void> {
    this.status.set('online');
    await this.watch();
    this.myId.set(null);
    if (this.playingAs !== null) await this.join(this.playingAs);
  }

  private async watch(): Promise<void> {
    const w = await this.hub.invoke<Welcome>('Watch');
    this.setRoster(w.roster);
    this.pellets.clear();
    for (const p of w.pellets) this.addPellet(p, 0);
    this.best.set(w.best);
    this.lastRound.set(w.lastRound);
    this.round.set(w.round);
  }

  async join(name: string): Promise<void> {
    const clean = name.trim().slice(0, 16);
    localStorage.setItem(NAME_KEY, clean);
    if (this.hub.state !== HubConnectionState.Connected) throw new Error('Not connected yet');
    const id = await this.hub.invoke<number>('Join', clean);
    this.playingAs = clean;
    this.pending.length = 0;
    this.predicted = null;
    this.previous = null;
    this.myLatest = null;
    this.seq = 0;
    this.myId.set(id);
  }

  async leave(): Promise<void> {
    this.playingAs = null;
    this.myId.set(null);
    this.me.set(null);
    this.predicted = null;
    if (this.hub.state === HubConnectionState.Connected) await this.hub.invoke('Leave');
  }

  surge(): void {
    this.dashQueued = true;
  }

  // ------------------------------------------------------------------ snapshots

  private setRoster(r: RosterEntry[]): void {
    this.roster.clear();
    for (const e of r) this.roster.set(e.id, e);
    this.playersOnline.set(r.filter((e) => !e.bot).length);
  }

  private addPellet(p: PelletTuple, born: number): void {
    this.pellets.set(p[0], { id: p[0], x: p[1], y: p[2], kind: p[3], hue: p[4], born });
  }

  private onSnapshot(s: Snapshot): void {
    const now = performance.now();
    // Clock sync: keep the smallest recent offset (least delayed packet), drifting slowly upward.
    const offset = now - s.t * TICK_MS;
    if (this.tickOffset === null || Math.abs(offset - this.tickOffset) > 1000) this.tickOffset = offset;
    else this.tickOffset = offset < this.tickOffset ? offset : this.tickOffset + (offset - this.tickOffset) * 0.02;

    if (s.pr) {
      this.pellets.clear();
      this.dying.length = 0;
    }
    // Keep collected pickups on screen until the interpolated world catches up with the collector.
    for (const id of s.pd) this.dying.push({ id, at: now });
    for (const p of s.pa) this.addPellet(p, s.pr ? 0 : now);
    for (const e of s.ev) this.events.push({ e, at: now });

    this.snaps.push(s);
    while (this.snaps.length > 30) this.snaps.shift();

    if (s.round !== this.round()) this.round.set(s.round);
    if (s.ph !== this.phase()) this.phase.set(s.ph as 0 | 1);

    this.reconcile(s);

    if (now - this.lastOverlayUpdate > 200) {
      this.lastOverlayUpdate = now;
      this.remaining.set(s.rem);
      this.updateBoard(s);
    }
  }

  /** Snap the prediction to the server's word, then replay the inputs it hasn't seen yet. */
  private reconcile(s: Snapshot): void {
    const id = this.myId();
    if (id === null) return;
    const mine = s.c.find((c) => c[C.id] === id) ?? null;
    this.myLatest = mine;
    if (!mine) return;

    if (mine[C.flags] & Flag.out || s.ph === 1) {
      this.predicted = null;
      this.previous = null;
      this.pending.length = 0;
      return;
    }

    const lastSeq = mine[C.seq];
    while (this.pending.length && this.pending[0].seq <= lastSeq) this.pending.shift();

    const server: MoveState = {
      x: mine[C.x], y: mine[C.y], vx: mine[C.vx], vy: mine[C.vy], mass: mine[C.mass],
      dashTime: mine[C.dashTime], dashCooldown: mine[C.dashCd],
    };
    for (const input of this.pending) step(server, input, input.dt);

    if (this.predicted) {
      const ex = this.predicted.x - server.x;
      const ey = this.predicted.y - server.y;
      if (ex * ex + ey * ey < 400 * 400) {
        this.correction.x += ex;
        this.correction.y += ey;
      } else {
        this.correction.x = this.correction.y = 0;
      }
      this.previous = { ...server, x: this.previous!.x - ex, y: this.previous!.y - ey };
    } else {
      this.previous = { ...server };
      this.correction.x = this.correction.y = 0;
    }
    this.predicted = server;
  }

  // ------------------------------------------------------------------ per frame

  /**
   * Advance prediction by the frame time in fixed steps (one input sent per step).
   * Returns the render-ready crafts.
   */
  frame(dtMs: number, aim: { angle: number; throttle: number } | null): ViewCraft[] {
    const now = performance.now();
    const playing = this.phase() === 0;

    if (this.predicted && aim && playing) {
      this.accumulator += Math.min(dtMs, 250) / 1000;
      while (this.accumulator >= Rules.tickDt) {
        this.accumulator -= Rules.tickDt;
        const input: InputCmd = {
          seq: ++this.seq, angle: aim.angle, throttle: aim.throttle, dash: this.dashQueued, dt: Rules.tickDt,
        };
        this.dashQueued = false;
        this.previous = { ...this.predicted };
        step(this.predicted, input, input.dt);
        this.pending.push(input);
        if (this.pending.length > 120) this.pending.shift();
        if (this.hub.state === HubConnectionState.Connected) {
          void this.hub.send('Input', input.seq, input.angle, input.throttle, input.dash, input.dt);
        }
      }
    } else {
      this.accumulator = 0;
      this.dashQueued = false;
    }

    const decay = Math.exp(-dtMs / 90);
    this.correction.x *= decay;
    this.correction.y *= decay;

    const out = this.interpolate(now);
    const myId = this.myId();
    if (myId !== null && this.predicted && this.previous && this.myLatest) {
      const a = this.accumulator / Rules.tickDt;
      const p = this.predicted;
      const q = this.previous;
      const t = this.myLatest;
      const mine = out.find((c) => c.id === myId);
      const view: ViewCraft = {
        ...(mine ?? this.toView(t, myId)),
        x: q.x + (p.x - q.x) * a + this.correction.x,
        y: q.y + (p.y - q.y) * a + this.correction.y,
        vx: p.vx,
        vy: p.vy,
        mass: t[C.mass],
        dashCooldown: p.dashCooldown,
        flags: (t[C.flags] & ~Flag.surging) | (p.dashTime > 0 ? Flag.surging : 0),
        me: true,
      };
      if (mine) Object.assign(mine, view);
      else out.push(view);
    }
    for (const c of out) if (c.id === myId) this.me.set(c);
    return out;
  }

  private toView(t: CraftTuple, myId: number | null): ViewCraft {
    const r = this.roster.get(t[C.id]);
    return {
      id: t[C.id], x: t[C.x], y: t[C.y], vx: t[C.vx], vy: t[C.vy], mass: t[C.mass], flags: t[C.flags],
      score: t[C.score], kos: t[C.kos], respawn: t[C.respawn], dashCooldown: t[C.dashCd],
      name: r?.name ?? '…', hue: r?.hue ?? 200, bot: r?.bot ?? false, me: t[C.id] === myId,
    };
  }

  private interpolate(now: number): ViewCraft[] {
    const myId = this.myId();
    if (!this.snaps.length || this.tickOffset === null) return [];
    const renderTick = (now - this.tickOffset) / TICK_MS - INTERP_TICKS;

    let a = this.snaps[0];
    let b = this.snaps[this.snaps.length - 1];
    for (let i = this.snaps.length - 1; i > 0; i--) {
      if (this.snaps[i - 1].t <= renderTick) {
        a = this.snaps[i - 1];
        b = this.snaps[i];
        break;
      }
    }
    if (renderTick >= b.t) a = b;
    const span = b.t - a.t;
    const k = span > 0 ? Math.min(1, Math.max(0, (renderTick - a.t) / span)) : 1;

    const before = new Map<number, CraftTuple>();
    for (const c of a.c) before.set(c[C.id], c);
    return b.c.map((tb) => {
      const v = this.toView(tb, myId);
      const ta = before.get(tb[C.id]);
      // Don't slide across the map on respawn.
      if (ta && !(ta[C.flags] & Flag.out) && !(tb[C.flags] & Flag.out)) {
        v.x = ta[C.x] + (tb[C.x] - ta[C.x]) * k;
        v.y = ta[C.y] + (tb[C.y] - ta[C.y]) * k;
        v.mass = ta[C.mass] + (tb[C.mass] - ta[C.mass]) * k;
      }
      return v;
    });
  }

  private updateBoard(s: Snapshot): void {
    const myId = this.myId();
    const rows = s.c
      .map((c) => {
        const r = this.roster.get(c[C.id]);
        return {
          id: c[C.id], name: r?.name ?? '…', hue: r?.hue ?? 200, score: c[C.score], kos: c[C.kos],
          bot: r?.bot ?? false, me: c[C.id] === myId, rank: 0,
        };
      })
      .sort((x, y) => y.score - x.score || y.kos - x.kos);
    rows.forEach((r, i) => (r.rank = i + 1));
    this.board.set(rows);
  }

  /** Pickups collected long enough ago that the drawn world has reached them; removes them. */
  takeEaten(delayMs: number): Pellet[] {
    const now = performance.now();
    const out: Pellet[] = [];
    while (this.dying.length && now - this.dying[0].at >= delayMs) {
      const { id } = this.dying.shift()!;
      const p = this.pellets.get(id);
      if (p) {
        this.pellets.delete(id);
        out.push(p);
      }
    }
    return out;
  }

  /** Server tick estimate for the moment being rendered (for effects timed to snapshots). */
  serverTimeNow(): number {
    return this.tickOffset === null ? 0 : (performance.now() - this.tickOffset) / TICK_MS;
  }
}
