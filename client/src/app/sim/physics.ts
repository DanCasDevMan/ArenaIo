/**
 * Mirror of server/ArenaIo.Server/Sim/Rules.cs and Physics.cs, used to predict your own craft.
 * Keep the numbers and the step function in step with the server.
 */
export const Rules = {
  tickRate: 25,
  tickDt: 1 / 25,
  arenaRadius: 2000,
  startMass: 10,
  minMass: 10,
  baseSpeed: 330,
  speedFalloff: 0.2,
  steering: 6,
  dashSpeedFactor: 2.7,
  dashTime: 0.28,
  dashCooldown: 2.5,
  dashCost: 0.05,
  dashDrag: 1.5,
  dashMassBonus: 1.5,
  absorbRatio: 1.2,
  moteRadius: 6,
  coreRadius: 14,
  roundSeconds: 180,
  respawnDelay: 2.5,
} as const;

export const radius = (mass: number) => 4 + 5 * Math.sqrt(mass);

export const maxSpeed = (mass: number) =>
  Rules.baseSpeed * Math.pow(Math.max(mass, Rules.minMass) / Rules.minMass, -Rules.speedFalloff);

export const outweighs = (hunter: number, surging: boolean, prey: number) =>
  hunter * (surging ? Rules.dashMassBonus : 1) >= prey * Rules.absorbRatio;

export interface MoveState {
  x: number;
  y: number;
  vx: number;
  vy: number;
  mass: number;
  dashTime: number;
  dashCooldown: number;
}

export interface InputCmd {
  seq: number;
  angle: number;
  throttle: number;
  dash: boolean;
  dt: number;
}

export function step(c: MoveState, input: InputCmd, dt: number): void {
  c.dashCooldown = Math.max(0, c.dashCooldown - dt);
  const throttle = Math.min(1, Math.max(0, input.throttle));
  const cos = Math.cos(input.angle);
  const sin = Math.sin(input.angle);

  if (input.dash && c.dashCooldown <= 0) {
    c.mass = Math.max(Rules.minMass, c.mass * (1 - Rules.dashCost));
    c.dashTime = Rules.dashTime;
    c.dashCooldown = Rules.dashCooldown;
    const surge = maxSpeed(c.mass) * Rules.dashSpeedFactor;
    c.vx = cos * surge;
    c.vy = sin * surge;
  }

  if (c.dashTime > 0) {
    c.dashTime = Math.max(0, c.dashTime - dt);
    const drag = Math.max(0, 1 - Rules.dashDrag * dt);
    c.vx *= drag;
    c.vy *= drag;
  } else {
    const max = maxSpeed(c.mass) * throttle;
    const k = Math.min(1, Rules.steering * dt);
    c.vx += (cos * max - c.vx) * k;
    c.vy += (sin * max - c.vy) * k;
  }

  c.x += c.vx * dt;
  c.y += c.vy * dt;
  keepInside(c);
}

export function keepInside(c: MoveState): void {
  const limit = Rules.arenaRadius - radius(c.mass) * 0.5;
  const d = Math.sqrt(c.x * c.x + c.y * c.y);
  if (d <= limit || d === 0) return;
  const nx = c.x / d;
  const ny = c.y / d;
  c.x = nx * limit;
  c.y = ny * limit;
  const outward = c.vx * nx + c.vy * ny;
  if (outward > 0) {
    c.vx -= outward * nx;
    c.vy -= outward * ny;
  }
}
