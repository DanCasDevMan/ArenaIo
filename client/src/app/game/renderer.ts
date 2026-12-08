import { Pellet, ViewCraft } from '../net/arena.service';
import { EventKind, EventTuple, Flag, PelletKind } from '../net/protocol';
import { radius, Rules, TailPoint, tailHalfWidth, updateTail } from '../sim/physics';

interface Particle {
  x: number;
  y: number;
  vx: number;
  vy: number;
  life: number;
  max: number;
  size: number;
  hue: number;
  light: number;
}

interface Ring {
  x: number;
  y: number;
  r: number;
  grow: number;
  life: number;
  max: number;
  hue: number;
}

interface FloatText {
  x: number;
  y: number;
  text: string;
  life: number;
  hue: number;
}

interface Star {
  x: number;
  y: number;
  depth: number;
  size: number;
  twinkle: number;
}

const TAU = Math.PI * 2;

/** Draws the world onto a canvas: background, pickups, crafts, effects, minimap. */
export class Renderer {
  readonly camera = { x: 0, y: 0, zoom: 0.8 };
  private shake = 0;
  private flash = 0;
  private time = 0;
  private readonly particles: Particle[] = [];
  private readonly rings: Ring[] = [];
  private readonly texts: FloatText[] = [];
  private readonly tails = new Map<number, TailPoint[]>();
  private readonly sucked: { x: number; y: number; hue: number; core: boolean; t: number; to: number }[] = [];
  private readonly glow = new Map<number, HTMLCanvasElement>();
  private readonly stars: Star[] = [];
  private readonly smoothMass = new Map<number, number>();
  private spectateTarget = 0;

  constructor(private readonly ctx: CanvasRenderingContext2D) {
    for (let i = 0; i < 220; i++) {
      this.stars.push({
        x: Math.random() * 4000,
        y: Math.random() * 4000,
        depth: 0.15 + Math.random() * 0.45,
        size: Math.random() < 0.1 ? 2 : 1,
        twinkle: Math.random() * TAU,
      });
    }
  }

  /** Screen point to world point (for aiming). */
  toWorld(sx: number, sy: number): { x: number; y: number } {
    const { width, height } = this.size();
    const z = this.scale();
    return { x: this.camera.x + (sx - width / 2) / z, y: this.camera.y + (sy - height / 2) / z };
  }

  toScreen(wx: number, wy: number): { x: number; y: number } {
    const { width, height } = this.size();
    const z = this.scale();
    return { x: (wx - this.camera.x) * z + width / 2, y: (wy - this.camera.y) * z + height / 2 };
  }

  private size() {
    const dpr = window.devicePixelRatio || 1;
    return { width: this.ctx.canvas.width / dpr, height: this.ctx.canvas.height / dpr, dpr };
  }

  /** World-to-CSS-pixel scale: zoom times a factor so small screens see about the same area. */
  scale(): number {
    const { width, height } = this.size();
    return this.camera.zoom * Math.max(0.55, Math.min(width, height) / 900);
  }

  /** Effects for snapshot events. Returns knockouts so the page can show a kill feed. */
  applyEvent(e: EventTuple, crafts: Map<number, ViewCraft>, myId: number | null, hueOf: (id: number) => number) {
    const [kind, a, b, x, y, size] = e;
    if (kind === EventKind.knockout) {
      const hue = hueOf(b);
      const r = radius(size);
      this.burst(x, y, hue, Math.min(90, 30 + size * 0.6), 220 + r * 2, 1.1, 65);
      this.burst(x, y, hue, 18, 120, 0.6, 92);
      this.rings.push({ x, y, r: r * 0.8, grow: 380 + r * 3, life: 0.6, max: 0.6, hue });
      this.rings.push({ x, y, r: r * 0.5, grow: 200 + r * 2, life: 0.45, max: 0.45, hue: 0 });
      if (a === myId) {
        this.texts.push({ x, y: y - r, text: 'KNOCKOUT!', life: 1.4, hue: 50 });
        this.shake = Math.max(this.shake, 10);
      }
      if (b === myId) {
        this.shake = Math.max(this.shake, 22);
        this.flash = 0.5;
      }
    } else if (kind === EventKind.ram) {
      const hue = hueOf(b);
      this.burst(x, y, hue, 22, 260, 0.6, 75);
      this.rings.push({ x, y, r: 10, grow: 260, life: 0.35, max: 0.35, hue: 0 });
      if (a === myId) this.texts.push({ x, y, text: `-${Math.round(size)}`, life: 0.9, hue });
      if (a === myId || b === myId) this.shake = Math.max(this.shake, 7);
    } else if (kind === EventKind.tailCut) {
      const tail = this.tails.get(b);
      if (tail?.length) {
        let best = -1;
        let bestD = 90 * 90;
        tail.forEach((p, i) => {
          const d = (p.x - x) ** 2 + (p.y - y) ** 2;
          if (d < bestD) {
            bestD = d;
            best = i;
          }
        });
        if (best >= 0) tail.length = Math.max(1, best);
      }
      const hue = hueOf(b);
      this.burst(x, y, hue, 26, 300, 0.6, 80);
      this.rings.push({ x, y, r: 6, grow: 220, life: 0.35, max: 0.35, hue: 0 });
      if (a === myId) this.texts.push({ x, y, text: 'SNIP!', life: 1, hue: 180 });
      if (b === myId) {
        this.texts.push({ x, y, text: `-${Math.round(size)}`, life: 1, hue });
        this.shake = Math.max(this.shake, 8);
      }
    } else if (kind === EventKind.core) {
      this.burst(x, y, 48, 26, 180, 0.7, 70);
      this.rings.push({ x, y, r: 8, grow: 160, life: 0.4, max: 0.4, hue: 48 });
      if (a === myId) this.texts.push({ x, y, text: `+${Math.round(size)}`, life: 1, hue: 48 });
    }
    void crafts;
  }

  private burst(x: number, y: number, hue: number, count: number, speed: number, life: number, light: number) {
    for (let i = 0; i < count; i++) {
      const a = Math.random() * TAU;
      const s = speed * (0.25 + Math.random() * 0.75);
      this.particles.push({
        x, y, vx: Math.cos(a) * s, vy: Math.sin(a) * s,
        life: life * (0.6 + Math.random() * 0.4), max: life, size: 2 + Math.random() * 4, hue, light,
      });
    }
  }

  draw(dt: number, crafts: ViewCraft[], pellets: Map<number, Pellet>, me: ViewCraft | null, aimAngle: number | null) {
    this.time += dt;
    const ctx = this.ctx;
    const { width, height, dpr } = this.size();

    this.updateCamera(dt, crafts, me);
    const z = this.scale();
    const shakeX = (Math.random() - 0.5) * this.shake;
    const shakeY = (Math.random() - 0.5) * this.shake;
    this.shake = Math.max(0, this.shake - dt * 40);

    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    this.drawBackdrop(width, height);

    ctx.save();
    ctx.translate(width / 2 + shakeX, height / 2 + shakeY);
    ctx.scale(z, z);
    ctx.translate(-this.camera.x, -this.camera.y);

    const view = {
      l: this.camera.x - width / 2 / z - 60, r: this.camera.x + width / 2 / z + 60,
      t: this.camera.y - height / 2 / z - 60, b: this.camera.y + height / 2 / z + 60,
    };
    this.drawArena(view, z);
    this.drawPellets(pellets, view);

    const visible = crafts
      .filter((c) => !(c.flags & Flag.out))
      .sort((a, b) => a.mass - b.mass);
    for (const c of visible) this.massOf(c);
    this.updateTails(crafts);
    for (const c of visible) this.drawTail(c, me);
    this.drawSucked(dt, crafts);
    for (const c of visible) this.drawCraft(c, c.me ? aimAngle : null);
    this.drawEffects(dt);
    for (const c of visible) this.drawLabel(c, z);
    ctx.restore();

    if (this.flash > 0) {
      ctx.fillStyle = `rgba(255, 60, 90, ${this.flash * 0.5})`;
      ctx.fillRect(0, 0, width, height);
      this.flash = Math.max(0, this.flash - dt);
    }
    this.drawMinimap(crafts, pellets, me, width, height);
  }

  /** A pickup was collected: fly it into whoever is closest, so the magnet reach reads on screen. */
  pickupEaten(p: Pellet, crafts: ViewCraft[]) {
    let best: ViewCraft | null = null;
    let bestD = 300 * 300;
    for (const c of crafts) {
      if (c.flags & Flag.out) continue;
      const d = (c.x - p.x) ** 2 + (c.y - p.y) ** 2;
      if (d < bestD) {
        bestD = d;
        best = c;
      }
    }
    if (!best) return;
    if (this.sucked.length > 200) this.sucked.shift();
    this.sucked.push({ x: p.x, y: p.y, hue: p.hue, core: p.kind === PelletKind.core, t: 0, to: best.id });
  }

  private drawSucked(dt: number, crafts: ViewCraft[]) {
    const ctx = this.ctx;
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    for (let i = this.sucked.length - 1; i >= 0; i--) {
      const s = this.sucked[i];
      s.t += dt / 0.16;
      const target = crafts.find((c) => c.id === s.to);
      if (s.t >= 1 || !target) {
        this.sucked.splice(i, 1);
        continue;
      }
      const e = s.t * s.t;
      const x = s.x + (target.x - s.x) * e;
      const y = s.y + (target.y - s.y) * e;
      const r = (s.core ? 12 : 4) * (1 - s.t * 0.7);
      ctx.drawImage(this.glowSprite(s.core ? 48 : s.hue), x - r * 2.5, y - r * 2.5, r * 5, r * 5);
    }
    ctx.restore();
  }

  private updateCamera(dt: number, crafts: ViewCraft[], me: ViewCraft | null) {
    let tx = this.camera.x;
    let ty = this.camera.y;
    let targetZoom = 0.55;
    if (me && !(me.flags & Flag.out)) {
      tx = me.x;
      ty = me.y;
      const r = radius(me.mass);
      targetZoom = Math.min(1.15, 1.05 * Math.pow(22 / r, 0.42));
    } else if (me) {
      // Knocked out: hold where it happened, pulled back a little.
      targetZoom = 0.6;
    } else {
      // Spectating: drift after the leader.
      const alive = crafts.filter((c) => !(c.flags & Flag.out));
      if (alive.length) {
        let lead = alive.find((c) => c.id === this.spectateTarget);
        const top = alive.reduce((x, y) => (y.score > x.score ? y : x));
        if (!lead || top.score > lead.score + 40) lead = top;
        this.spectateTarget = lead.id;
        tx = lead.x;
        ty = lead.y;
      }
      targetZoom = 0.5;
    }
    const k = 1 - Math.exp(-dt * (me ? 9 : 1.5));
    this.camera.x += (tx - this.camera.x) * k;
    this.camera.y += (ty - this.camera.y) * k;
    this.camera.zoom += (targetZoom - this.camera.zoom) * (1 - Math.exp(-dt * 2.5));
  }

  private drawBackdrop(width: number, height: number) {
    const ctx = this.ctx;
    const g = ctx.createRadialGradient(width / 2, height / 2, 0, width / 2, height / 2, Math.max(width, height) * 0.75);
    g.addColorStop(0, '#0d1430');
    g.addColorStop(1, '#04060f');
    ctx.fillStyle = g;
    ctx.fillRect(0, 0, width, height);

    // Parallax stars
    for (const s of this.stars) {
      const x = (((s.x - this.camera.x * s.depth) % width) + width) % width;
      const y = (((s.y - this.camera.y * s.depth) % height) + height) % height;
      const tw = 0.45 + 0.35 * Math.sin(this.time * 1.7 + s.twinkle);
      ctx.fillStyle = `rgba(190, 210, 255, ${tw * s.depth * 1.4})`;
      ctx.fillRect(x, y, s.size, s.size);
    }
  }

  private drawArena(view: { l: number; r: number; t: number; b: number }, z: number) {
    const ctx = this.ctx;
    const R = Rules.arenaRadius;

    ctx.save();
    ctx.beginPath();
    ctx.arc(0, 0, R, 0, TAU);
    ctx.fillStyle = 'rgba(20, 30, 70, 0.35)';
    ctx.fill();
    ctx.clip();

    // Grid
    const step = 100;
    ctx.lineWidth = 1 / z;
    ctx.strokeStyle = 'rgba(110, 140, 255, 0.09)';
    ctx.beginPath();
    for (let x = Math.floor(view.l / step) * step; x <= view.r; x += step) {
      ctx.moveTo(x, view.t);
      ctx.lineTo(x, view.b);
    }
    for (let y = Math.floor(view.t / step) * step; y <= view.b; y += step) {
      ctx.moveTo(view.l, y);
      ctx.lineTo(view.r, y);
    }
    ctx.stroke();

    // Concentric guide rings
    ctx.strokeStyle = 'rgba(140, 120, 255, 0.08)';
    ctx.lineWidth = 3;
    for (let r = 500; r < R; r += 500) {
      ctx.beginPath();
      ctx.arc(0, 0, r, 0, TAU);
      ctx.stroke();
    }
    ctx.restore();

    // Glowing rim
    const pulse = 0.6 + 0.4 * Math.sin(this.time * 2);
    ctx.lineWidth = 26;
    ctx.strokeStyle = `rgba(255, 70, 160, ${0.12 + 0.08 * pulse})`;
    ctx.beginPath();
    ctx.arc(0, 0, R + 10, 0, TAU);
    ctx.stroke();
    ctx.lineWidth = 6;
    ctx.strokeStyle = `rgba(255, 120, 200, ${0.7 + 0.3 * pulse})`;
    ctx.beginPath();
    ctx.arc(0, 0, R, 0, TAU);
    ctx.stroke();
  }

  private glowSprite(hue: number): HTMLCanvasElement {
    const key = Math.round(hue / 10) * 10;
    let c = this.glow.get(key);
    if (!c) {
      c = document.createElement('canvas');
      c.width = c.height = 64;
      const g = c.getContext('2d')!;
      const grad = g.createRadialGradient(32, 32, 0, 32, 32, 32);
      grad.addColorStop(0, `hsla(${key}, 100%, 75%, 0.9)`);
      grad.addColorStop(0.25, `hsla(${key}, 100%, 60%, 0.45)`);
      grad.addColorStop(1, `hsla(${key}, 100%, 50%, 0)`);
      g.fillStyle = grad;
      g.fillRect(0, 0, 64, 64);
      this.glow.set(key, c);
    }
    return c;
  }

  private drawPellets(pellets: Map<number, Pellet>, view: { l: number; r: number; t: number; b: number }) {
    const ctx = this.ctx;
    const now = performance.now();
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    for (const p of pellets.values()) {
      if (p.x < view.l || p.x > view.r || p.y < view.t || p.y > view.b) continue;
      const pop = p.born ? Math.min(1, (now - p.born) / 300) : 1;
      const ease = 1 - Math.pow(1 - pop, 3);
      const wobble = 1 + 0.15 * Math.sin(this.time * 3 + p.id);
      if (p.kind === PelletKind.core) {
        const r = Rules.coreRadius * ease * (1 + 0.12 * Math.sin(this.time * 5 + p.id));
        ctx.drawImage(this.glowSprite(48), p.x - r * 3, p.y - r * 3, r * 6, r * 6);
        ctx.save();
        ctx.translate(p.x, p.y);
        ctx.rotate(this.time * 1.5 + p.id);
        ctx.fillStyle = '#fff3b0';
        star(ctx, 0, 0, r, r * 0.45, 5);
        ctx.restore();
      } else {
        const base = p.kind === PelletKind.shard ? 7 : 5;
        const r = base * ease * wobble;
        ctx.drawImage(this.glowSprite(p.hue), p.x - r * 2.2, p.y - r * 2.2, r * 4.4, r * 4.4);
        ctx.fillStyle = `hsl(${p.hue}, 100%, 80%)`;
        if (p.kind === PelletKind.shard) {
          ctx.save();
          ctx.translate(p.x, p.y);
          ctx.rotate(this.time * 2 + p.id);
          ctx.fillRect(-r * 0.5, -r * 0.5, r, r);
          ctx.restore();
        } else {
          ctx.beginPath();
          ctx.arc(p.x, p.y, r * 0.5, 0, TAU);
          ctx.fill();
        }
      }
    }
    ctx.restore();
  }

  /** Rebuild every comet tail from where its head is drawn, with the server's sampling rules. */
  private updateTails(crafts: ViewCraft[]) {
    const seen = new Set<number>();
    for (const c of crafts) {
      seen.add(c.id);
      let t = this.tails.get(c.id);
      if (!t) this.tails.set(c.id, (t = []));
      if (c.flags & Flag.out) {
        t.length = 0;
        continue;
      }
      updateTail(t, c.x, c.y, this.smoothMass.get(c.id) ?? c.mass);
    }
    for (const id of this.tails.keys()) if (!seen.has(id)) this.tails.delete(id);
  }

  private drawTail(c: ViewCraft, me: ViewCraft | null) {
    const t = this.tails.get(c.id);
    if (!t || t.length < 2) return;
    const ctx = this.ctx;
    const mass = this.smoothMass.get(c.id) ?? c.mass;
    const hw = tailHalfWidth(mass);
    const shielded = !!(c.flags & Flag.shield);
    // Is this tail a threat to me? Then make it loud; if I could plough through it, keep it quiet.
    const harmless =
      shielded || (!c.me && me !== null && !(me.flags & Flag.out) && me.mass >= c.mass * Rules.tailPlowRatio);
    const n = t.length;

    ctx.save();
    ctx.lineCap = 'round';
    ctx.lineJoin = 'round';
    ctx.globalCompositeOperation = 'lighter';

    // Soft glow under the whole tail
    ctx.strokeStyle = `hsla(${c.hue}, 100%, 60%, ${harmless ? 0.08 : 0.18})`;
    ctx.lineWidth = hw * 2 + 14;
    ctx.beginPath();
    ctx.moveTo(c.x, c.y);
    for (const p of t) ctx.lineTo(p.x, p.y);
    ctx.stroke();

    // Tapering body, brightest near the head: a few overlapping strokes of the same path,
    // each covering less of the tail and drawn wider, so the ribbon narrows without beading.
    ctx.globalCompositeOperation = 'source-over';
    const bands = 4;
    for (let b = 0; b < bands; b++) {
      const upto = Math.max(2, Math.ceil((n * (bands - b)) / bands));
      const k = b / (bands - 1);
      ctx.strokeStyle = `hsla(${c.hue}, 100%, ${harmless ? 40 + 10 * k : 52 + 14 * k}%, ${harmless ? 0.35 : 0.9})`;
      ctx.lineWidth = hw * 2 * (0.45 + 0.55 * k);
      ctx.beginPath();
      ctx.moveTo(c.x, c.y);
      for (let i = 0; i < upto; i++) ctx.lineTo(t[i].x, t[i].y);
      ctx.stroke();
    }
    ctx.restore();

    if (!harmless && !c.me) {
      // A bright hot core line so tails that can knock you out read at a glance
      ctx.save();
      ctx.strokeStyle = `hsla(${c.hue}, 100%, 92%, 0.75)`;
      ctx.lineWidth = Math.max(1.5, hw * 0.35);
      ctx.lineCap = 'round';
      ctx.setLineDash([10, 8]);
      ctx.lineDashOffset = -this.time * 60;
      ctx.beginPath();
      ctx.moveTo(t[0].x, t[0].y);
      for (const p of t) ctx.lineTo(p.x, p.y);
      ctx.stroke();
      ctx.restore();
    }
  }

  /** Mass eases toward the real value so growth swells instead of jumping. */
  private massOf(c: ViewCraft): number {
    const prev = this.smoothMass.get(c.id) ?? c.mass;
    const m = Math.abs(prev - c.mass) > c.mass * 0.6 ? c.mass : prev + (c.mass - prev) * 0.15;
    this.smoothMass.set(c.id, m);
    return m;
  }

  private drawCraft(c: ViewCraft, aimAngle: number | null) {
    const ctx = this.ctx;
    const r = radius(this.smoothMass.get(c.id) ?? c.mass);
    const surging = !!(c.flags & Flag.surging);
    const shielded = !!(c.flags & Flag.shield);
    const speed = Math.hypot(c.vx, c.vy);
    const heading = speed > 5 ? Math.atan2(c.vy, c.vx) : (aimAngle ?? 0);

    // Glow
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    const gl = r * (surging ? 4 : 3);
    ctx.drawImage(this.glowSprite(c.hue), c.x - gl, c.y - gl, gl * 2, gl * 2);
    ctx.restore();

    // Body: squash a little along the direction of travel.
    const stretch = 1 + Math.min(0.18, speed / 2500);
    ctx.save();
    ctx.translate(c.x, c.y);
    ctx.rotate(heading);
    ctx.scale(stretch, 1 / stretch);
    const body = ctx.createRadialGradient(-r * 0.3, -r * 0.3, r * 0.1, 0, 0, r);
    body.addColorStop(0, `hsl(${c.hue}, 95%, 78%)`);
    body.addColorStop(0.7, `hsl(${c.hue}, 85%, 52%)`);
    body.addColorStop(1, `hsl(${c.hue}, 90%, 38%)`);
    ctx.fillStyle = body;
    ctx.beginPath();
    ctx.arc(0, 0, r, 0, TAU);
    ctx.fill();
    ctx.lineWidth = Math.max(2, r * 0.09);
    ctx.strokeStyle = surging ? '#ffffff' : `hsl(${c.hue}, 100%, 82%)`;
    ctx.stroke();

    // Core "eye", looking where it's heading
    ctx.fillStyle = 'rgba(255,255,255,0.92)';
    ctx.beginPath();
    ctx.arc(r * 0.38, 0, r * 0.24, 0, TAU);
    ctx.fill();
    ctx.fillStyle = `hsl(${c.hue}, 80%, 18%)`;
    ctx.beginPath();
    ctx.arc(r * 0.45, 0, r * 0.12, 0, TAU);
    ctx.fill();
    ctx.restore();

    // Orbiting ring
    ctx.save();
    ctx.translate(c.x, c.y);
    ctx.rotate(this.time * (surging ? 6 : 1.2) * (c.id % 2 ? 1 : -1));
    ctx.strokeStyle = `hsla(${c.hue}, 100%, 80%, ${surging ? 0.9 : 0.45})`;
    ctx.lineWidth = Math.max(1.5, r * 0.05);
    ctx.setLineDash([r * 0.35, r * 0.25]);
    ctx.beginPath();
    ctx.arc(0, 0, r * 1.22, 0, TAU);
    ctx.stroke();
    ctx.restore();

    if (shielded) {
      const p = 0.5 + 0.5 * Math.sin(this.time * 10);
      ctx.strokeStyle = `rgba(140, 240, 255, ${0.4 + 0.4 * p})`;
      ctx.fillStyle = 'rgba(140, 240, 255, 0.08)';
      ctx.lineWidth = 3;
      ctx.beginPath();
      ctx.arc(c.x, c.y, r * 1.45, 0, TAU);
      ctx.fill();
      ctx.stroke();
    }

    if (surging) {
      // Speed lines streaming off the back
      ctx.save();
      ctx.globalCompositeOperation = 'lighter';
      ctx.strokeStyle = `hsla(${c.hue}, 100%, 85%, 0.6)`;
      ctx.lineWidth = 2;
      for (let i = 0; i < 5; i++) {
        const off = (i - 2) * r * 0.35;
        const sx = c.x - Math.cos(heading) * r + Math.cos(heading + Math.PI / 2) * off;
        const sy = c.y - Math.sin(heading) * r + Math.sin(heading + Math.PI / 2) * off;
        const len = r * (1.2 + Math.random());
        ctx.beginPath();
        ctx.moveTo(sx, sy);
        ctx.lineTo(sx - Math.cos(heading) * len, sy - Math.sin(heading) * len);
        ctx.stroke();
      }
      ctx.restore();
      if (Math.random() < 0.6) this.burst(c.x, c.y, c.hue, 1, 60, 0.4, 80);
    }

    // Your aim pointer
    if (c.me && aimAngle !== null) {
      const d = r * 1.55 + 10;
      ctx.save();
      ctx.translate(c.x + Math.cos(aimAngle) * d, c.y + Math.sin(aimAngle) * d);
      ctx.rotate(aimAngle);
      ctx.fillStyle = 'rgba(255,255,255,0.75)';
      ctx.beginPath();
      ctx.moveTo(8, 0);
      ctx.lineTo(-5, -6);
      ctx.lineTo(-2, 0);
      ctx.lineTo(-5, 6);
      ctx.closePath();
      ctx.fill();
      ctx.restore();
    }
  }

  private drawLabel(c: ViewCraft, z: number) {
    const ctx = this.ctx;
    const r = radius(this.smoothMass.get(c.id) ?? c.mass);
    const px = Math.max(12, Math.min(26, r * z * 0.45)) / z;
    ctx.font = `700 ${px}px "Segoe UI", system-ui, sans-serif`;
    ctx.textAlign = 'center';
    ctx.textBaseline = 'bottom';
    ctx.lineWidth = 3 / z;
    ctx.strokeStyle = 'rgba(4, 6, 15, 0.85)';
    ctx.fillStyle = c.me ? '#ffffff' : `hsl(${c.hue}, 100%, 88%)`;
    const y = c.y - r * 1.3 - 4 / z;
    ctx.strokeText(c.name, c.x, y);
    ctx.fillText(c.name, c.x, y);
    if (r * z > 26) {
      ctx.font = `600 ${px * 0.8}px "Segoe UI", system-ui, sans-serif`;
      ctx.textBaseline = 'top';
      ctx.fillStyle = 'rgba(255,255,255,0.8)';
      const my = c.y + r * 1.3 + 4 / z;
      ctx.strokeText(String(Math.round(c.mass)), c.x, my);
      ctx.fillText(String(Math.round(c.mass)), c.x, my);
    }
  }

  private drawEffects(dt: number) {
    const ctx = this.ctx;
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    for (let i = this.particles.length - 1; i >= 0; i--) {
      const p = this.particles[i];
      p.life -= dt;
      if (p.life <= 0) {
        this.particles.splice(i, 1);
        continue;
      }
      p.x += p.vx * dt;
      p.y += p.vy * dt;
      const drag = Math.exp(-dt * 3);
      p.vx *= drag;
      p.vy *= drag;
      const k = p.life / p.max;
      ctx.fillStyle = `hsla(${p.hue}, 100%, ${p.light}%, ${k})`;
      ctx.beginPath();
      ctx.arc(p.x, p.y, p.size * (0.4 + k), 0, TAU);
      ctx.fill();
    }
    for (let i = this.rings.length - 1; i >= 0; i--) {
      const g = this.rings[i];
      g.life -= dt;
      if (g.life <= 0) {
        this.rings.splice(i, 1);
        continue;
      }
      g.r += g.grow * dt;
      const k = g.life / g.max;
      ctx.strokeStyle = g.hue ? `hsla(${g.hue}, 100%, 70%, ${k})` : `rgba(255,255,255,${k * 0.8})`;
      ctx.lineWidth = 2 + 8 * k;
      ctx.beginPath();
      ctx.arc(g.x, g.y, g.r, 0, TAU);
      ctx.stroke();
    }
    ctx.restore();

    for (let i = this.texts.length - 1; i >= 0; i--) {
      const t = this.texts[i];
      t.life -= dt;
      if (t.life <= 0) {
        this.texts.splice(i, 1);
        continue;
      }
      t.y -= 50 * dt;
      const z = this.scale();
      const pop = Math.min(1, (1.4 - t.life) * 8);
      ctx.font = `900 ${(30 * (0.6 + 0.4 * pop)) / z}px "Segoe UI", system-ui, sans-serif`;
      ctx.textAlign = 'center';
      ctx.textBaseline = 'middle';
      ctx.lineWidth = 5 / z;
      ctx.strokeStyle = `rgba(4,6,15,${Math.min(1, t.life)})`;
      ctx.fillStyle = `hsla(${t.hue}, 100%, 70%, ${Math.min(1, t.life)})`;
      ctx.strokeText(t.text, t.x, t.y);
      ctx.fillText(t.text, t.x, t.y);
    }
    if (this.particles.length > 1500) this.particles.splice(0, this.particles.length - 1500);
  }

  private drawMinimap(crafts: ViewCraft[], pellets: Map<number, Pellet>, me: ViewCraft | null, width: number, height: number) {
    const ctx = this.ctx;
    const size = Math.min(160, Math.max(110, width * 0.12));
    const cx = 18 + size / 2;
    const cy = height - 18 - size / 2;
    const k = size / 2 / Rules.arenaRadius;

    ctx.save();
    ctx.fillStyle = 'rgba(8, 12, 30, 0.72)';
    ctx.strokeStyle = 'rgba(255, 120, 200, 0.6)';
    ctx.lineWidth = 2;
    ctx.beginPath();
    ctx.arc(cx, cy, size / 2, 0, TAU);
    ctx.fill();
    ctx.stroke();

    // View rectangle
    const z = this.scale();
    const vw = (width / z) * k;
    const vh = (height / z) * k;
    ctx.strokeStyle = 'rgba(255,255,255,0.25)';
    ctx.lineWidth = 1;
    ctx.strokeRect(cx + this.camera.x * k - vw / 2, cy + this.camera.y * k - vh / 2, vw, vh);

    for (const p of pellets.values()) {
      if (p.kind !== PelletKind.core) continue;
      ctx.fillStyle = '#ffe680';
      ctx.fillRect(cx + p.x * k - 1.5, cy + p.y * k - 1.5, 3, 3);
    }
    for (const c of crafts) {
      if (c.flags & Flag.out) continue;
      const r = Math.max(2, radius(c.mass) * k * 1.2);
      ctx.fillStyle = c.me ? '#ffffff' : `hsl(${c.hue}, 90%, 62%)`;
      ctx.beginPath();
      ctx.arc(cx + c.x * k, cy + c.y * k, c.me ? r + 1.5 : r, 0, TAU);
      ctx.fill();
    }
    if (me && !(me.flags & Flag.out)) {
      ctx.strokeStyle = '#fff';
      ctx.lineWidth = 1.5;
      ctx.beginPath();
      ctx.arc(cx + me.x * k, cy + me.y * k, Math.max(5, radius(me.mass) * k * 1.2 + 4), 0, TAU);
      ctx.stroke();
    }
    ctx.restore();
  }
}

function star(ctx: CanvasRenderingContext2D, x: number, y: number, outer: number, inner: number, points: number) {
  ctx.beginPath();
  for (let i = 0; i < points * 2; i++) {
    const r = i % 2 ? inner : outer;
    const a = (i / (points * 2)) * TAU - Math.PI / 2;
    ctx.lineTo(x + Math.cos(a) * r, y + Math.sin(a) * r);
  }
  ctx.closePath();
  ctx.fill();
}
