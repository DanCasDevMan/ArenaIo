// Wire formats; see server/ArenaIo.Server/Hosting/Dtos.cs.

export interface RosterEntry {
  id: number;
  name: string;
  hue: number;
  bot: boolean;
}

export interface BestEntry {
  name: string;
  score: number;
  kos: number;
}

export interface Standing {
  id: number;
  name: string;
  hue: number;
  isBot: boolean;
  score: number;
  kos: number;
  peakMass: number;
}

export interface RoundEnd {
  round: number;
  standings: Standing[];
  best: BestEntry[];
}

/** [id, x, y, kind, hue] */
export type PelletTuple = [number, number, number, number, number];
/** [id, x, y, vx, vy, mass, flags, score, kos, lastSeq, dashTime, dashCooldown, respawnIn] */
export type CraftTuple = [number, number, number, number, number, number, number, number, number, number, number, number, number];
/** [kind, a, b, x, y, size] */
export type EventTuple = [number, number, number, number, number, number];

export interface Welcome {
  tickRate: number;
  arenaRadius: number;
  round: number;
  roster: RosterEntry[];
  pellets: PelletTuple[];
  best: BestEntry[];
  lastRound: RoundEnd | null;
}

export interface Snapshot {
  t: number;
  ph: number;
  rem: number;
  round: number;
  c: CraftTuple[];
  pa: PelletTuple[];
  pd: number[];
  pr: boolean;
  ev: EventTuple[];
}

export const Flag = { surging: 1, out: 2, shield: 4, bot: 8 } as const;
export const PelletKind = { mote: 0, core: 1, shard: 2 } as const;
export const EventKind = { knockout: 0, ram: 1, core: 2, tailCut: 3 } as const;

export const C = {
  id: 0, x: 1, y: 2, vx: 3, vy: 4, mass: 5, flags: 6, score: 7, kos: 8, seq: 9, dashTime: 10, dashCd: 11, respawn: 12,
} as const;
