/** Per-player stats on each server. Home › Your stats and the Stats tab both read this. */
export type PlayerStats = { hours: number; mined: number; deaths: number; km: number; week: number[]; longest: string };

/** The last 7 days, ending today (Saturday Dec 19). */
export const WEEK_LABELS = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
export const WEEK_DAYS = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];

const P = (hours: number, mined: number, deaths: number, km: number, week: number[], longest: string): PlayerStats => ({ hours, mined, deaths, km, week, longest });

export const worldStats: Record<string, Record<string, PlayerStats>> = {
  maple: {
    'Jordan_Builds': P(212, 48210, 41, 380, [2.5, 1.0, 3.2, 2.8, 1.5, 4.0, 3.1], '6 h 40 min'),
    Pi_Crafter: P(187, 22050, 63, 296, [3.0, 2.2, 1.4, 3.6, 2.9, 4.4, 2.6], '7 h 05 min'),
    Steve_K: P(96, 18930, 25, 150, [0.8, 1.6, 0, 2.0, 1.1, 2.4, 0.9], '4 h 10 min'),
    MossyMiner: P(54, 21480, 12, 88, [1.2, 0, 2.5, 3.1, 1.8, 4.2, 2.2], '3 h 25 min'),
    LunaBlocks: P(31, 6120, 7, 40, [0, 1.1, 0.6, 0, 1.4, 2.0, 1.5], '2 h 50 min'),
    TorchBearer: P(12, 3050, 3, 19, [0.5, 0, 1.2, 0, 0.8, 1.0, 0], '1 h 55 min'),
  },
  sky: {
    Steve_K: P(58, 9840, 14, 9, [1.4, 2.0, 0.6, 1.8, 2.2, 1.1, 2.5], '5 h 20 min'),
    'Jordan_Builds': P(41, 8912, 9, 6, [0, 1.5, 0, 0.8, 2.1, 0, 1.1], '4 h 05 min'),
    LunaBlocks: P(31, 5260, 11, 5, [1.0, 0, 1.3, 0.7, 0, 1.6, 1.9], '3 h 30 min'),
  },
  lab: {
    Pi_Crafter: P(22, 1890, 0, 4, [0, 0.6, 1.1, 0, 0.9, 0, 0.4], '3 h 15 min'),
    'Jordan_Builds': P(18, 1204, 0, 3, [0.5, 0, 0, 1.2, 0, 0.4, 0], '2 h 40 min'),
    MossyMiner: P(9, 640, 0, 2, [0, 0, 0.8, 0, 0, 1.3, 0], '1 h 50 min'),
  },
  sam: {
    Sam_the_builder: P(64, 12400, 18, 51, [2.1, 1.8, 2.6, 0, 3.0, 2.4, 0], '5 h 45 min'),
    MossyMiner: P(12, 2480, 6, 9, [0, 0, 1.0, 0, 0.7, 0.9, 0], '2 h 10 min'),
    'Jordan_Builds': P(7, 3310, 5, 4, [0, 0, 0, 0, 0, 0, 0], '1 h 40 min'),
  },
};

export const ordinal = (n: number) => {
  const s = ['th', 'st', 'nd', 'rd'], v = n % 100;
  return n + (s[(v - 20) % 10] || s[v] || s[0]);
};

/** Players on a server, sorted by a stat (highest first). */
export function boardFor(sid: string, key: 'hours' | 'mined' = 'hours'): [string, number][] {
  return Object.entries(worldStats[sid] ?? {}).map(([n, s]) => [n, s[key]] as [string, number]).sort((a, b) => b[1] - a[1]);
}

/** 1-based rank of a player on a server, or 0 if not a member. */
export function rankOf(sid: string, name: string, key: 'hours' | 'mined' = 'hours') {
  return boardFor(sid, key).findIndex(([n]) => n === name) + 1;
}

export const statsOf = (sid: string, name: string): PlayerStats | undefined => worldStats[sid]?.[name];

export const fmt = (n: number) => n.toLocaleString('en-US');

/** Index of the busiest day, or -1 when nothing was played. */
export const busiestDay = (week: number[]) => (week.some((h) => h > 0) ? week.indexOf(Math.max(...week)) : -1);
