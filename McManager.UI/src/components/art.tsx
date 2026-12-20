import { useMemo } from 'react';
import type { IconKind } from '../data/mock';
import { cx } from './ui';

/* Pixel server icons: 8×8 grids, our signature visual. */
const ICONS: Record<IconKind, { rows: string[]; pal: Record<string, string> }> = {
  grass: {
    rows: ['gggggggg', 'gGgggGgg', 'ggdgggdg', 'dddddddd', 'dDddDddd', 'ddsdddDd', 'dDdddsdd', 'dddDdddd'],
    pal: { g: '#5fa83a', G: '#7cc152', d: '#8a5a32', D: '#6e4424', s: '#9a9a9a' },
  },
  island: {
    rows: ['........', '...ll...', '..lLll..', '.gggggg.', '.dddddd.', '..dDdd..', '...dd...', '....w...'],
    pal: { l: '#3e8a2e', L: '#57a83f', g: '#5fa83a', d: '#8a5a32', D: '#6e4424', w: '#4291a9', '.': 'transparent' },
  },
  creative: {
    rows: ['yyyyrrrr', 'yYyyrRrr', 'yyyyrrrr', 'yyyYrrRr', 'bbbbpppp', 'bBbbpPpp', 'bbbbpppp', 'bbBbppPp'],
    pal: { y: '#e7b416', Y: '#f4cd4a', r: '#d64545', R: '#e66a6a', b: '#3b7dd8', B: '#5e98e6', p: '#4caf6a', P: '#6cc487' },
  },
  stone: {
    rows: ['ssssssss', 'sSsssSss', 'sssdssss', 'ssSssscs', 'ssssSsss', 'scssssSs', 'sssSssss', 'ssssssss'],
    pal: { s: '#8e8e8e', S: '#a6a6a6', d: '#6f6f6f', c: '#3d3d3d' },
  },
  nether: {
    rows: ['nnnnnnnn', 'nNnnnNnn', 'nnnlnnnn', 'nnlllnNn', 'nNnlnnnn', 'nnnnnNnn', 'Nnnnnnnn', 'nnnNnnnn'],
    pal: { n: '#7a2b2b', N: '#9c3a3a', l: '#f08a24' },
  },
  snow: {
    rows: ['wwwwwwww', 'wWwwwWww', 'wwwwwwww', 'dddddddd', 'dDddDddd', 'dddddDdd', 'dDdddddd', 'ddddDddd'],
    pal: { w: '#f4f6f8', W: '#dfe6ee', d: '#8a5a32', D: '#6e4424' },
  },
};

export function PixelIcon({ kind, size = 32, className }: { kind: IconKind; size?: number; className?: string }) {
  const ic = ICONS[kind];
  return (
    <svg viewBox="0 0 8 8" width={size} height={size} className={cx('pixelated shrink-0 rounded-[22%] ring-1 ring-black/10 dark:ring-white/10 bg-default', className)} aria-hidden>
      {ic.rows.flatMap((r, y) => [...r].map((c, x) => (
        ic.pal[c] && ic.pal[c] !== 'transparent' ? <rect key={`${x}-${y}`} x={x} y={y} width={1.02} height={1.02} fill={ic.pal[c]} /> : null
      )))}
    </svg>
  );
}

/* Player heads: generated 8×8 faces (stand-ins for real skins). */
function hash(s: string) { let h = 2166136261; for (const c of s) { h ^= c.charCodeAt(0); h = Math.imul(h, 16777619); } return h >>> 0; }

export function Head({ name, color, size = 28, className, ring }: { name: string; color?: string; size?: number; className?: string; ring?: boolean }) {
  const h = hash(name);
  const hair = color ?? ['#5b3a1e', '#2d2d2d', '#c99a4a', '#7a3b1d'][h % 4];
  const skin = ['#f1c7a3', '#d9a27a', '#a8734f', '#e8b48e'][(h >>> 3) % 4];
  const eye = ['#3b6fd1', '#3d8a4a', '#5b3a1e', '#2d2d2d'][(h >>> 6) % 4];
  const rows = ['hhhhhhhh', 'hhhhhhhh', 'hssssssh', 'ssssssss', 'swessews', 'ssssssss', 'ssmmmmss', 'ssssssss'];
  const pal: Record<string, string> = { h: hair, s: skin, w: '#ffffff', e: eye, m: '#7a4a32' };
  return (
    <svg viewBox="0 0 8 8" width={size} height={size} className={cx('pixelated shrink-0 rounded-md', ring && 'ring-2 ring-background', className)} aria-hidden>
      {rows.flatMap((r, y) => [...r].slice(0, 8).map((c, x) => <rect key={`${x}-${y}`} x={x} y={y} width={1.02} height={1.02} fill={pal[c] ?? skin} />))}
    </svg>
  );
}

/** A real skin face (data URL) when we have one, otherwise the generated head. */
export function Face({ src, name, color, size = 28, className, ring }: { src?: string; name: string; color?: string; size?: number; className?: string; ring?: boolean }) {
  if (!src) return <Head name={name} color={color} size={size} className={className} ring={ring} />;
  return <img src={src} alt="" width={size} height={size} className={cx('pixelated shrink-0 rounded-md', ring && 'ring-2 ring-background', className)} style={{ imageRendering: 'pixelated' }} />;
}

export function Logo({ size = 28 }: { size?: number }) {
  return (
    <svg viewBox="0 0 8 8" width={size} height={size} className="pixelated rounded-[24%]" aria-hidden>
      <rect width="8" height="8" fill="var(--brand)" />
      {['........', '.w....w.', '.ww..ww.', '.w.ww.w.', '.w....w.', '.w....w.', '........', '........'].flatMap((r, y) =>
        [...r].map((c, x) => (c === 'w' ? <rect key={`${x}-${y}`} x={x} y={y + 0.5} width={1.02} height={1.02} fill="#fff" /> : null)))}
    </svg>
  );
}

/* ---------- Map ---------- */

function noise(x: number, y: number, seed: number) {
  const s = Math.sin(x * 12.9898 + y * 78.233 + seed * 37.719) * 43758.5453;
  return s - Math.floor(s);
}
function smooth(x: number, y: number, seed: number) {
  const xi = Math.floor(x), yi = Math.floor(y), xf = x - xi, yf = y - yi;
  const u = xf * xf * (3 - 2 * xf), v = yf * yf * (3 - 2 * yf);
  const a = noise(xi, yi, seed), b = noise(xi + 1, yi, seed), c = noise(xi, yi + 1, seed), d = noise(xi + 1, yi + 1, seed);
  return a + (b - a) * u + (c - a) * v + (a - b - c + d) * u * v;
}
function terrain(x: number, y: number, seed: number) {
  return smooth(x / 9, y / 9, seed) * 0.6 + smooth(x / 4, y / 4, seed + 1) * 0.3 + smooth(x / 2, y / 2, seed + 2) * 0.1;
}
const BIOME = (h: number, dim: string) => {
  if (dim === 'nether') return h < 0.35 ? '#e0741c' : h < 0.6 ? '#7a2b2b' : h < 0.75 ? '#5a1f22' : '#4a3a2e';
  if (dim === 'end') return h < 0.4 ? '#0c0c14' : '#d8d6a0';
  return h < 0.36 ? '#3f86a8' : h < 0.4 ? '#d9c98c' : h < 0.58 ? '#6aa84f' : h < 0.7 ? '#4d8a3a' : h < 0.8 ? '#3a6e2e' : '#8e8e8e';
};

export interface MapPlayer { name: string; x: number; y: number; color: string; trail?: [number, number][] }

export function MapView({ w = 64, h = 40, seed = 3, dim = 'overworld', players = [], className, showLabels = true, overlay, cell = 1, children, grid, ariaLabel = 'Map of the world', align = 'xMidYMid', flipAfter, undrawn = '#c9c6bf' }: {
  w?: number; h?: number; seed?: number; dim?: string; players?: MapPlayer[]; className?: string; showLabels?: boolean; overlay?: (x: number, y: number) => 'remove' | 'protect' | 'undrawn' | null;
  cell?: number; children?: React.ReactNode; grid?: boolean; ariaLabel?: string; align?: string; flipAfter?: number; undrawn?: string;
}) {
  const tiles = useMemo(() => {
    const out: { x: number; y: number; c: string }[] = [];
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
      const t = terrain(x, y, seed);
      const edge = dim === 'end' ? Math.hypot(x - w / 2, y - h / 2) / (Math.min(w, h) / 2) : 0;
      out.push({ x, y, c: BIOME(dim === 'end' ? (edge < 0.7 ? 0.8 : 0.1) * (t > 0.2 ? 1 : 0) : t, dim) });
    }
    return out;
  }, [w, h, seed, dim]);
  return (
    <svg viewBox={`0 0 ${w * cell} ${h * cell}`} preserveAspectRatio={`${align} slice`} className={cx('pixelated map-canvas block w-full h-full', className)} role="img" aria-label={ariaLabel}>
      {tiles.map((t) => <rect key={`${t.x}-${t.y}`} x={t.x * cell} y={t.y * cell} width={cell + 0.02} height={cell + 0.02} fill={t.c} />)}
      {overlay && tiles.map((t) => {
        const o = overlay(t.x, t.y);
        if (o === 'remove') return <rect key={`o${t.x}-${t.y}`} x={t.x * cell} y={t.y * cell} width={cell} height={cell} fill="url(#hatch)" />;
        if (o === 'undrawn') return <rect key={`o${t.x}-${t.y}`} x={t.x * cell} y={t.y * cell} width={cell + 0.02} height={cell + 0.02} fill={undrawn} />;
        if (o === 'protect') return <rect key={`o${t.x}-${t.y}`} x={t.x * cell + 0.08} y={t.y * cell + 0.08} width={cell - 0.16} height={cell - 0.16} fill="rgba(255,255,255,0.18)" stroke="#fff" strokeWidth={0.12} />;
        return null;
      })}
      {grid && Array.from({ length: w + 1 }, (_, i) => <line key={`gx${i}`} x1={i * cell} y1={0} x2={i * cell} y2={h * cell} stroke="rgba(0,0,0,0.12)" strokeWidth={0.04} />)}
      {grid && Array.from({ length: h + 1 }, (_, i) => <line key={`gy${i}`} x1={0} y1={i * cell} x2={w * cell} y2={i * cell} stroke="rgba(0,0,0,0.12)" strokeWidth={0.04} />)}
      <defs>
        <pattern id="hatch" width="0.7" height="0.7" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">
          <rect width="0.7" height="0.7" fill="rgba(220,38,38,0.35)" />
          <rect width="0.3" height="0.7" fill="rgba(220,38,38,0.85)" />
        </pattern>
      </defs>
      {players.map((p) => (
        <g key={p.name}>
          {p.trail && <polyline points={p.trail.map(([x, y]) => `${x * cell},${y * cell}`).join(' ')} fill="none" stroke={p.color} strokeWidth={0.35 * cell} strokeLinejoin="round" strokeLinecap="round" opacity={0.9} strokeDasharray={`${0.6 * cell} ${0.4 * cell}`} />}
          <circle cx={p.x * cell} cy={p.y * cell} r={1.05 * cell} fill="#fff" />
          <circle cx={p.x * cell} cy={p.y * cell} r={0.75 * cell} fill={p.color} />
          {showLabels && (() => {
            const lw = (p.name.length * 0.74 + 0.9) * cell;
            const left = flipAfter !== undefined ? p.x > flipAfter : p.x * cell + 1.6 * cell + lw > w * cell;
            const ty = Math.max(0.2 * cell, p.y * cell - 1.1 * cell);
            return (
            <g transform={`translate(${left ? p.x * cell - 1.6 * cell - lw + 0.4 * cell : p.x * cell + 1.6 * cell} ${ty})`}>
              <rect x={-0.4 * cell} y={-0.1 * cell} width={(p.name.length * 0.74 + 0.9) * cell} height={1.9 * cell} rx={0.4 * cell} fill="rgba(0,0,0,0.72)" />
              <text x={0} y={1.35 * cell} fontSize={1.25 * cell} fill="#fff" fontFamily="Inter Variable, sans-serif" fontWeight={600}>{p.name}</text>
            </g>
            );
          })()}
        </g>
      ))}
      {children}
    </svg>
  );
}

/* ---------- Charts ---------- */

export function AreaChart({ data, height = 120, labels, labelAt, max, min = 0, color = 'var(--accent)', ariaLabel, threshold, fill = false }: {
  data: number[]; height?: number; labels?: string[]; max?: number; color?: string; ariaLabel: string; threshold?: { v: number; label: string };
  /** Stretch to fill a flex column (min height = height). */
  fill?: boolean;
  /** Data index of each label, for labels that sit on real points. */
  labelAt?: number[];
  /** Bottom of the y axis. */
  min?: number;
}) {
  const W = 600, H = height, pad = 4;
  const m = max ?? Math.max(...data, 1) * 1.15;
  const y = (v: number) => H - 18 - (Math.max(0, v - min) / (m - min)) * (H - 30);
  const pts = data.map((v, i) => [pad + (i / (data.length - 1)) * (W - pad * 2), y(v)] as const);
  const line = pts.map((p, i) => `${i ? 'L' : 'M'}${p[0].toFixed(1)},${p[1].toFixed(1)}`).join(' ');
  const area = `${line} L${pts[pts.length - 1][0]},${H - 18} L${pts[0][0]},${H - 18} Z`;
  const gid = useMemo(() => 'g' + Math.random().toString(36).slice(2, 8), []);
  return (
    <figure className={cx('w-full', fill && 'flex-1 flex flex-col')} aria-label={ariaLabel} role="img">
      <svg viewBox={`0 0 ${W} ${H}`} className={cx('w-full', fill && 'flex-1')} style={fill ? { minHeight: height } : { height }} preserveAspectRatio="none">
        <defs>
          <linearGradient id={gid} x1="0" x2="0" y1="0" y2="1">
            <stop offset="0" stopColor={color} stopOpacity="0.28" />
            <stop offset="1" stopColor={color} stopOpacity="0" />
          </linearGradient>
        </defs>
        {[0.25, 0.5, 0.75].map((f) => <line key={f} x1={0} x2={W} y1={(H - 18) * f + 6} y2={(H - 18) * f + 6} stroke="var(--border)" strokeWidth={1} vectorEffect="non-scaling-stroke" />)}
        {threshold && <line x1={0} x2={W} y1={y(threshold.v)} y2={y(threshold.v)} stroke="var(--warning)" strokeWidth={1.5} strokeDasharray="5 4" vectorEffect="non-scaling-stroke" />}
        <path d={area} fill={`url(#${gid})`} />
        <path d={line} fill="none" stroke={color} strokeWidth={2} vectorEffect="non-scaling-stroke" strokeLinejoin="round" />
      </svg>
      {labels && labelAt ? (
        <div className="relative h-4 text-[11px] text-muted -mt-3">
          {labels.map((l, i) => {
            const x = (labelAt[i] / (data.length - 1)) * 100;
            return <span key={l} className="absolute whitespace-nowrap" style={x > 95 ? { right: 0 } : x < 5 ? { left: 0 } : { left: `${x}%`, transform: 'translateX(-50%)' }}>{l}</span>;
          })}
        </div>
      ) : labels && (
        <div className="flex justify-between text-[11px] text-muted -mt-3 px-0.5">
          {labels.map((l) => <span key={l}>{l}</span>)}
        </div>
      )}
    </figure>
  );
}

export function Bars({ data, labels, ariaLabel, height = 110, highlight }: { data: number[]; labels: string[]; ariaLabel: string; height?: number; highlight?: number }) {
  const m = Math.max(...data, 1);
  return (
    <figure role="img" aria-label={`${ariaLabel}: ${data.map((v, i) => `${labels[i]} ${v}`).join(', ')}`} className="w-full">
      <div className="flex items-end gap-1.5" style={{ height }}>
        {data.map((v, i) => (
          <div key={i} className="flex-1 flex flex-col justify-end h-full" title={`${labels[i]}: ${v}`}>
            <div className={cx('rounded-t-[4px]', i === highlight ? 'bg-accent' : 'bg-accent/35')} style={{ height: `${(v / m) * 100}%`, minHeight: 2 }} />
          </div>
        ))}
      </div>
      <div className="flex gap-1.5 mt-1.5">
        {labels.map((l, i) => <span key={i} className="flex-1 text-center text-[11px] text-muted">{l}</span>)}
      </div>
    </figure>
  );
}

export function Meter2({ value, max, label, detail, tone }: { value: number; max: number; label: string; detail?: string; tone?: 'ok' | 'warn' | 'bad' }) {
  const pct = Math.min(100, (value / max) * 100);
  const t = tone ?? (pct > 90 ? 'bad' : pct > 75 ? 'warn' : 'ok');
  return (
    <div>
      <div className="flex justify-between text-xs mb-1.5">
        <span className="text-muted">{label}</span>
        <span className="text-foreground">{detail ?? `${Math.round(pct)}%`}</span>
      </div>
      <div className="h-1.5 rounded-full bg-default overflow-hidden" role="meter" aria-valuenow={Math.round(pct)} aria-valuemin={0} aria-valuemax={100} aria-label={label}>
        <div className={cx('h-full rounded-full', t === 'ok' ? 'bg-accent' : t === 'warn' ? 'bg-warning' : 'bg-danger')} style={{ width: `${pct}%` }} />
      </div>
    </div>
  );
}

export function QR({ size = 160, seed = 'mcm' }: { size?: number; seed?: string }) {
  const n = 25, h = hash(seed);
  const cells: [number, number][] = [];
  for (let y = 0; y < n; y++) for (let x = 0; x < n; x++) {
    const finder = (x < 7 && y < 7) || (x >= n - 7 && y < 7) || (x < 7 && y >= n - 7);
    if (finder) {
      const fx = x >= n - 7 ? x - (n - 7) : x, fy = y >= n - 7 ? y - (n - 7) : y;
      if (fx === 0 || fx === 6 || fy === 0 || fy === 6 || (fx >= 2 && fx <= 4 && fy >= 2 && fy <= 4)) cells.push([x, y]);
    } else if (noise(x, y, h % 1000) > 0.52) cells.push([x, y]);
  }
  return (
    <svg viewBox={`-2 -2 ${n + 4} ${n + 4}`} width={size} height={size} className="pixelated rounded-lg bg-white" role="img" aria-label="QR code">
      {cells.map(([x, y]) => <rect key={`${x}-${y}`} x={x} y={y} width={1.02} height={1.02} fill="#111" />)}
    </svg>
  );
}
