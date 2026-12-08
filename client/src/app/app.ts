import { Component, DestroyRef, ElementRef, afterNextRender, computed, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Renderer } from './game/renderer';
import { ArenaService, ViewCraft } from './net/arena.service';
import { EventKind, Flag } from './net/protocol';
import { radius, Rules } from './sim/physics';

interface FeedLine {
  key: number;
  killer: string;
  killerHue: number;
  victim: string;
  victimHue: number;
  mine: boolean;
}

const EVENT_DELAY_MS = 100; // show events when the interpolated world reaches them

@Component({
  selector: 'app-root',
  imports: [FormsModule],
  templateUrl: './app.html',
  styleUrl: './app.scss',
})
export class App {
  protected readonly arena = inject(ArenaService);
  private readonly canvasRef = viewChild.required<ElementRef<HTMLCanvasElement>>('canvas');

  protected name = this.arena.savedName;
  protected readonly joining = signal(false);
  protected readonly joinError = signal<string | null>(null);
  protected readonly feed = signal<FeedLine[]>([]);
  protected readonly showHelp = signal(false);

  protected readonly joined = computed(() => this.arena.myId() !== null);
  protected readonly timer = computed(() => {
    const s = Math.max(0, Math.ceil(this.arena.remaining()));
    return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
  });
  protected readonly topRows = computed(() => {
    const rows = this.arena.board();
    const top = rows.slice(0, 8);
    const mine = rows.find((r) => r.me);
    if (mine && mine.rank > 8) top.push(mine);
    return top;
  });
  protected readonly myRank = computed(() => this.arena.board().find((r) => r.me)?.rank ?? null);
  protected readonly hud = signal<{ mass: number; score: number; kos: number; surge: number; out: boolean; respawn: number } | null>(null);
  protected readonly killedBy = signal<string | null>(null);

  private renderer?: Renderer;
  private mouse = { x: 0, y: 0, active: false };
  private readonly keys = new Set<string>();
  private aimAngle: number | null = null;
  private feedKey = 0;
  private lastHud = 0;

  constructor() {
    const destroyRef = inject(DestroyRef);
    afterNextRender(() => {
      const canvas = this.canvasRef().nativeElement;
      const ctx = canvas.getContext('2d', { alpha: false })!;
      this.renderer = new Renderer(ctx);
      const resize = () => {
        const dpr = window.devicePixelRatio || 1;
        canvas.width = Math.round(window.innerWidth * dpr);
        canvas.height = Math.round(window.innerHeight * dpr);
      };
      resize();
      window.addEventListener('resize', resize);

      let last = performance.now();
      let raf = 0;
      const tick = (now: number) => {
        const dt = Math.min(100, now - last);
        last = now;
        this.frame(dt);
      };
      const loop = (now: number) => {
        tick(now);
        raf = requestAnimationFrame(loop);
      };
      raf = requestAnimationFrame(loop);
      // Some embedded or occluded views throttle animation frames hard while timers keep running;
      // keep the simulation (and the inputs we send) flowing when frames stall.
      const fallback = setInterval(() => {
        const now = performance.now();
        if (now - last > 120) tick(now);
      }, 40);

      const onKeyDown = (e: KeyboardEvent) => this.onKey(e, true);
      const onKeyUp = (e: KeyboardEvent) => this.onKey(e, false);
      window.addEventListener('keydown', onKeyDown);
      window.addEventListener('keyup', onKeyUp);
      window.addEventListener('blur', () => this.keys.clear());
      destroyRef.onDestroy(() => {
        cancelAnimationFrame(raf);
        clearInterval(fallback);
        window.removeEventListener('resize', resize);
        window.removeEventListener('keydown', onKeyDown);
        window.removeEventListener('keyup', onKeyUp);
      });
    });
  }

  // ------------------------------------------------------------------ input

  protected onPointerMove(e: PointerEvent) {
    this.mouse = { x: e.clientX, y: e.clientY, active: true };
  }

  protected onPointerDown(e: PointerEvent) {
    this.mouse = { x: e.clientX, y: e.clientY, active: true };
    if (this.joined() && (e.button === 0 || e.pointerType === 'touch')) this.arena.surge();
  }

  private onKey(e: KeyboardEvent, down: boolean) {
    if (e.target instanceof HTMLInputElement) return;
    const k = e.key.toLowerCase();
    if (k === 'escape' && down && this.joined()) {
      void this.leave();
      return;
    }
    if (k === ' ' && down && this.joined()) {
      this.arena.surge();
      e.preventDefault();
      return;
    }
    if (['w', 'a', 's', 'd', 'arrowup', 'arrowdown', 'arrowleft', 'arrowright'].includes(k)) {
      if (down) this.keys.add(k);
      else this.keys.delete(k);
      e.preventDefault();
    }
  }

  private aim(me: ViewCraft | null): { angle: number; throttle: number } | null {
    if (!me || !this.renderer) return null;
    let dx = 0;
    let dy = 0;
    if (this.keys.has('w') || this.keys.has('arrowup')) dy -= 1;
    if (this.keys.has('s') || this.keys.has('arrowdown')) dy += 1;
    if (this.keys.has('a') || this.keys.has('arrowleft')) dx -= 1;
    if (this.keys.has('d') || this.keys.has('arrowright')) dx += 1;
    if (dx || dy) {
      this.mouse.active = false;
      return { angle: Math.atan2(dy, dx), throttle: 1 };
    }
    if (this.keys.size || !this.mouse.active) return { angle: this.aimAngle ?? 0, throttle: 0 };

    const p = this.renderer.toScreen(me.x, me.y);
    const mx = this.mouse.x - p.x;
    const my = this.mouse.y - p.y;
    const dist = Math.hypot(mx, my);
    const r = radius(me.mass) * this.renderer.scale();
    const throttle = Math.min(1, Math.max(0, (dist - r * 0.25) / Math.max(120, r * 1.5)));
    return { angle: Math.atan2(my, mx), throttle };
  }

  // ------------------------------------------------------------------ frame

  private frame(dtMs: number) {
    const renderer = this.renderer;
    if (!renderer) return;
    const prevMe = this.arena.me();
    const aim = this.arena.myId() !== null ? this.aim(prevMe) : null;
    if (aim && aim.throttle > 0) this.aimAngle = aim.angle;
    const crafts = this.arena.frame(dtMs, aim);
    const me = crafts.find((c) => c.me) ?? null;

    // Events, delayed to line up with the interpolated world.
    const now = performance.now();
    const byId = new Map(crafts.map((c) => [c.id, c]));
    const hueOf = (id: number) => this.arena.roster.get(id)?.hue ?? 200;
    while (this.arena.events.length && now - this.arena.events[0].at >= EVENT_DELAY_MS) {
      const { e } = this.arena.events.shift()!;
      renderer.applyEvent(e, byId, this.arena.myId(), hueOf);
      if (e[0] === EventKind.knockout) this.pushFeed(e[1], e[2]);
    }

    for (const p of this.arena.takeEaten(EVENT_DELAY_MS)) renderer.pickupEaten(p, crafts);

    renderer.draw(dtMs / 1000, crafts, this.arena.pellets, me, me ? this.aimAngle : null);

    if (now - this.lastHud > 100) {
      this.lastHud = now;
      this.hud.set(
        me
          ? {
              mass: Math.round(me.mass),
              score: me.score,
              kos: me.kos,
              surge: 1 - me.dashCooldown / Rules.dashCooldown,
              out: !!(me.flags & Flag.out),
              respawn: me.respawn,
            }
          : null,
      );
    }
  }

  private pushFeed(killerId: number, victimId: number) {
    const k = this.arena.roster.get(killerId);
    const v = this.arena.roster.get(victimId);
    const myId = this.arena.myId();
    if (victimId === myId) this.killedBy.set(k?.name ?? 'someone');
    const line: FeedLine = {
      key: ++this.feedKey,
      killer: k?.name ?? '?',
      killerHue: k?.hue ?? 200,
      victim: v?.name ?? '?',
      victimHue: v?.hue ?? 200,
      mine: killerId === myId || victimId === myId,
    };
    this.feed.update((f) => [line, ...f].slice(0, 5));
    setTimeout(() => this.feed.update((f) => f.filter((x) => x.key !== line.key)), 6000);
  }

  // ------------------------------------------------------------------ join

  protected async join() {
    if (this.joining()) return;
    this.joining.set(true);
    this.joinError.set(null);
    try {
      await this.arena.join(this.name || 'Pilot');
      this.killedBy.set(null);
      this.canvasRef().nativeElement.focus();
    } catch (err) {
      this.joinError.set(err instanceof Error ? err.message : 'Could not join');
    } finally {
      this.joining.set(false);
    }
  }

  protected async leave() {
    await this.arena.leave();
  }

  protected hsl(h: number, l = 65) {
    return `hsl(${h}, 95%, ${l}%)`;
  }
}
