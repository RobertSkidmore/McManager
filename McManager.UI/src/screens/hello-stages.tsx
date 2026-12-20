/* One original stage per onboarding step. Only "Building" uses the map. */
import type { ReactNode } from 'react';
import { useMemo } from 'react';
import { Check } from 'lucide-react';
import { Face, Head, PixelIcon } from '../components/art';
import { cx } from '../components/ui';
import type { IconKind } from '../data/mock';

function hash(s: string) { let h = 2166136261; for (const c of s) { h ^= c.charCodeAt(0); h = Math.imul(h, 16777619); } return h >>> 0; }
const shade = (hex: string, f: number) => {
  const n = parseInt(hex.slice(1), 16);
  const c = (v: number) => Math.max(0, Math.min(255, Math.round(v * f)));
  return `rgb(${c(n >> 16)},${c((n >> 8) & 255)},${c(n & 255)})`;
};

/* ---------- Welcome: a floating island with friends on it ---------- */

type Kind = 'grass' | 'dirt' | 'stone' | 'log' | 'leaf' | 'plank' | 'water';
const FACE: Record<Kind, { top: string; side: string; band?: string }> = {
  grass: { top: '#6db23f', side: '#8a5a32', band: '#5d9c35' },
  dirt: { top: '#8a5a32', side: '#8a5a32' },
  stone: { top: '#9a9a9a', side: '#8a8a8a' },
  log: { top: '#a8844f', side: '#6b4a2b' },
  leaf: { top: '#4b9a35', side: '#3f8a2f' },
  plank: { top: '#c19a5b', side: '#a8834a' },
  water: { top: '#4f9fd0', side: '#3d86b5' },
};

function Island({ people = [] }: { people?: { n: string; c: string; at: [number, number] }[] }) {
  const A = 16; // half tile width in svg units
  const blocks = useMemo(() => {
    const b: { x: number; y: number; z: number; k: Kind }[] = [];
    const add = (x: number, y: number, z: number, k: Kind) => b.push({ x, y, z, k });
    // surface 6×6 minus corners, a pond, a tree, a little hut
    for (let x = 0; x < 6; x++) for (let y = 0; y < 6; y++) {
      if ((x === 0 || x === 5) && (y === 0 || y === 5)) continue;
      add(x, y, 0, x === 4 && y === 1 ? 'water' : x === 4 && y === 2 ? 'water' : 'grass');
    }
    for (let x = 1; x < 5; x++) for (let y = 1; y < 5; y++) add(x, y, -1, (x + y) % 3 ? 'dirt' : 'stone');
    for (let x = 2; x < 4; x++) for (let y = 1; y < 4; y++) add(x, y, -2, (x * y) % 2 ? 'stone' : 'dirt');
    add(2, 2, -3, 'stone');
    // tree
    add(1, 1, 1, 'log'); add(1, 1, 2, 'log');
    for (const [dx, dy] of [[0, 0], [1, 0], [0, 1], [-1, 0], [0, -1]]) add(1 + dx, 1 + dy, 3, 'leaf');
    add(1, 1, 4, 'leaf');
    return b.sort((p, q) => p.x + p.y - (q.x + q.y) || p.z - q.z);
  }, []);
  const P = (x: number, y: number, z: number) => [(x - y) * A, (x + y) * (A / 2) - z * A] as const;
  const poly = (pts: (readonly [number, number])[]) => pts.map((p) => p.join(',')).join(' ');
  return (
    <svg viewBox="-96 -78 192 176" className="w-full h-full overflow-visible" aria-hidden>
      {blocks.map((b, i) => {
        const f = FACE[b.k];
        const v = 0.94 + (hash(`${b.x}${b.y}${b.z}`) % 12) / 100; // per-block texture variation
        const t0 = P(b.x, b.y, b.z + 1), t1 = P(b.x + 1, b.y, b.z + 1), t2 = P(b.x + 1, b.y + 1, b.z + 1), t3 = P(b.x, b.y + 1, b.z + 1);
        const b1 = P(b.x + 1, b.y, b.z), b2 = P(b.x + 1, b.y + 1, b.z), b3 = P(b.x, b.y + 1, b.z);
        const mid = (p: readonly [number, number], q: readonly [number, number], k: number) => [p[0] + (q[0] - p[0]) * k, p[1] + (q[1] - p[1]) * k] as const;
        return (
          <g key={i}>
            <polygon points={poly([t3, t2, b2, b3])} fill={shade(f.side, 0.82 * v)} />
            <polygon points={poly([t2, t1, b1, b2])} fill={shade(f.side, 0.66 * v)} />
            {f.band && <polygon points={poly([t3, t2, mid(t2, b2, 0.28), mid(t3, b3, 0.28)])} fill={shade(f.band, 0.86 * v)} />}
            {f.band && <polygon points={poly([t2, t1, mid(t1, b1, 0.28), mid(t2, b2, 0.28)])} fill={shade(f.band, 0.7 * v)} />}
            <polygon points={poly([t0, t1, t2, t3])} fill={shade(f.top, v)} />
          </g>
        );
      })}
      {people.map((p) => {
        const [sx, sy] = P(p.at[0] + 0.5, p.at[1] + 0.5, 1);
        return (
          <foreignObject key={p.n} x={sx - 40} y={sy - 30} width={80} height={32} className="overflow-visible">
            <div className="flex flex-col items-center gap-[2px]">
              <span className="px-1 rounded-[2px] bg-black/55 text-white text-[6px] leading-[9px] font-mono">{p.n}</span>
              <Head name={p.n} color={p.c} size={14} className="!rounded-[2px] ring-1 ring-white" />
            </div>
          </foreignObject>
        );
      })}
    </svg>
  );
}

function Cloud({ className }: { className: string }) {
  return (
    <svg viewBox="0 0 12 4" className={cx('absolute pixelated', className)} aria-hidden>
      <rect x="2" y="0" width="6" height="1" fill="#fff" /><rect x="0" y="1" width="12" height="2" fill="#fff" /><rect x="1" y="3" width="9" height="1" fill="#eef6fb" />
    </svg>
  );
}

export function WelcomeStage() {
  const friends: { n: string; c: string; at: [number, number] }[] = [
    { n: 'MossyMiner', c: '#7851b4', at: [3, 1] },
    { n: 'Steve_K', c: '#4291a9', at: [0, 3] },
    { n: 'LunaBlocks', c: '#ee864a', at: [3, 5] },
  ];
  return (
    <div className="absolute inset-0 bg-[#a9d8f0]">
      <Cloud className="w-40 left-[8%] top-[12%] opacity-90" />
      <Cloud className="w-24 right-[10%] top-[22%] opacity-80" />
      <Cloud className="w-32 left-[62%] bottom-[10%] opacity-70" />
      <div className="absolute inset-[10%] hello-float"><Island people={friends} /></div>
    </div>
  );
}

/* ---------- You: a player card that fills in ---------- */

export function PlayerCardStage({ email, name, found, face }: { email?: string; name: string; found: boolean; face?: string }) {
  const Row = ({ k, v }: { k: string; v: ReactNode }) => (
    <div className="flex items-center justify-between gap-4 py-2.5 border-t border-black/10 text-[13px]">
      <span className="text-black/50">{k}</span><span className="text-black/85 truncate">{v}</span>
    </div>
  );
  const Slot = ({ w }: { w: string }) => <span className={cx('inline-block h-3 rounded-sm bg-black/10', w)} />;
  return (
    <div className="absolute inset-0 bg-[#e9e3d8] grid place-items-center p-8">
      <div className="absolute inset-0 opacity-[0.35]" style={{ backgroundImage: 'radial-gradient(rgba(0,0,0,0.12) 1px, transparent 1px)', backgroundSize: '16px 16px' }} />
      <div className="relative w-[min(340px,86%)] rotate-[-2deg] rounded-2xl bg-[#fbf8f2] shadow-[0_24px_60px_rgba(60,40,20,0.25)] ring-1 ring-black/5 p-5">
        <div className="flex items-center justify-between text-[11px] font-mono text-black/45 ">
          <span>Player card</span><span>McManager</span>
        </div>
        <div className="mt-4 flex items-center gap-4">
          <div key={found ? name : 'none'} className={cx('size-[88px] rounded-lg grid place-items-center', found ? 'hello-pop' : 'border-2 border-dashed border-black/15')}>
            {found ? <Face src={face} name={name} color="#f7a400" size={88} className="!rounded-lg shadow-md" /> : <span className="text-black/30 text-2xl font-mono">?</span>}
          </div>
          <div className="min-w-0">
            {found ? <div className="font-mono text-[18px] text-black truncate">{name}</div> : <Slot w="w-32" />}
            <div className="mt-2 text-[12px] text-black/50">{found ? 'Java Edition' : <Slot w="w-20" />}</div>
          </div>
        </div>
        <div className="mt-5">
          <Row k="Microsoft" v={email ? <span className="inline-flex items-center gap-1.5"><Check className="size-3.5 text-[#2f8a4a]" strokeWidth={3} />{email}</span> : <Slot w="w-28" />} />
          <Row k="Servers" v={<span className="text-black/50">None yet</span>} />
          <Row k="Since" v="Dec 2026" />
        </div>
      </div>
    </div>
  );
}

/* ---------- Your server: Minecraft's multiplayer list ---------- */

function DirtBg() {
  return (
    <svg className="absolute inset-0 w-full h-full pixelated" aria-hidden>
      <defs>
        <pattern id="dirt" width="32" height="32" patternUnits="userSpaceOnUse">
          <rect width="32" height="32" fill="#3a2a1c" />
          {[[0, 0], [12, 4], [24, 0], [4, 12], [20, 16], [8, 24], [28, 24], [16, 28]].map(([x, y], i) => <rect key={i} x={x} y={y} width="4" height="4" fill={i % 2 ? '#2f2116' : '#45321f'} />)}
        </pattern>
      </defs>
      <rect width="100%" height="100%" fill="url(#dirt)" />
    </svg>
  );
}

export function ServerEntry({ name, icon, motd, players, max, live, selected }: { name: string; icon: IconKind; motd: string; players: number; max: number; live?: boolean; selected?: boolean }) {
  return (
    <div className={cx('w-full p-1.5 flex gap-3 text-white font-mono', selected ? 'ring-2 ring-white/80 bg-black/50' : 'bg-black/25')}>
      <PixelIcon kind={icon} size={56} className="!rounded-none !ring-0" />
      <div className="min-w-0 flex-1 py-0.5">
        <div className="flex items-start justify-between gap-3">
          <div className="text-[15px] truncate">{name || 'Your server'}</div>
          <div className="flex items-center gap-2 shrink-0 text-[13px] text-white/60 tabular-nums">
            {live ? `${players}/${max}` : `0/${max}`}
            <span className="flex items-end gap-px h-3" aria-hidden>{[2, 4, 6, 8, 10].map((h, i) => <span key={i} className={cx('w-[3px]', live ? 'bg-[#4ade4a]' : 'bg-white/25')} style={{ height: h + 2 }} />)}</span>
          </div>
        </div>
        <div className="text-[13px] text-white/55 mt-1 leading-snug truncate">{motd}</div>
      </div>
    </div>
  );
}

function McButton({ children, dim }: { children: ReactNode; dim?: boolean }) {
  return <div className={cx('h-8 grid place-items-center text-[13px] font-mono border-2 border-black/80 shadow-[inset_0_2px_0_rgba(255,255,255,0.25),inset_0_-3px_0_rgba(0,0,0,0.35)]', dim ? 'bg-[#4a4a4a] text-white/40' : 'bg-[#7a7a7a] text-white')}>{children}</div>;
}

export function MultiplayerStage({ name, icon, max }: { name: string; icon: IconKind; max: number }) {
  return (
    <div className="absolute inset-0">
      <DirtBg />
      <div className="relative h-full flex flex-col items-center justify-center gap-4 px-8">
        <div className="text-white/90 font-mono text-[15px]">Play Multiplayer</div>
        <div className="w-full max-w-[460px] bg-black/40 p-2 space-y-1.5">
          <ServerEntry name={name} icon={icon} motd="A Minecraft server" players={0} max={max} selected />
          {[0, 1].map((k) => (
            <div key={k} className="flex gap-3 p-1.5 opacity-40">
              <div className="size-14 bg-white/10" />
              <div className="flex-1 space-y-2 py-1.5"><div className="h-3 w-32 bg-white/20" /><div className="h-3 w-48 bg-white/10" /></div>
            </div>
          ))}
        </div>
        <div className="w-full max-w-[460px] grid grid-cols-3 gap-1.5"><McButton>Join Server</McButton><McButton dim>Direct</McButton><McButton dim>Add Server</McButton></div>
        <div className="text-white/55 text-xs font-mono mt-1">How friends will see it in Minecraft</div>
      </div>
    </div>
  );
}

/* ---------- Live: night sky, your server, a hotbar of friends ---------- */

export function LiveStage({ name, icon, you, friends }: { name: string; icon: IconKind; you: string; friends: string[] }) {
  const stars = useMemo(() => Array.from({ length: 46 }, (_, k) => ({ x: (hash(`x${k}`) % 1000) / 10, y: (hash(`y${k}`) % 1000) / 16, s: 2 + (k % 3) })), []);
  const burst = useMemo(() => Array.from({ length: 16 }, (_, k) => ({ a: (k / 16) * Math.PI * 2, d: 110 + (k % 3) * 40, c: ['#5fa83a', '#e7b416', '#4291a9', '#d64545'][k % 4] })), []);
  const slots = [you, ...friends].slice(0, 9);
  return (
    <div className="absolute inset-0 bg-[#141b33] overflow-hidden">
      <svg viewBox="0 0 40 10" preserveAspectRatio="none" className="absolute inset-x-0 bottom-0 w-full h-[22%] pixelated" aria-hidden>
        <path d="M0 4h4v-1h5v1h3v1h6v-2h4v1h5v-1h4v2h5v-1h4v6H0z" fill="#16301f" />
        <path d="M0 7h6v-1h7v1h5v-1h8v1h6v-1h8v4H0z" fill="#10241a" />
      </svg>
      {stars.map((s, k) => <span key={k} className="absolute bg-white/80" style={{ left: `${s.x}%`, top: `${s.y}%`, width: s.s, height: s.s, opacity: 0.35 + (k % 4) * 0.15 }} />)}
      <span className="absolute right-[14%] top-[10%] size-10 bg-[#f1eedc] shadow-[0_0_0_6px_rgba(241,238,220,0.08)]" aria-hidden />
      <div className="relative h-full flex flex-col items-center justify-center gap-6 px-8">
        <div className="relative">
          <div className="absolute left-1/2 top-1/2 pointer-events-none" aria-hidden>
            {burst.map((b, k) => <span key={k} className="hello-burst absolute size-2.5" style={{ background: b.c, ['--dx' as string]: `${Math.cos(b.a) * b.d}px`, ['--dy' as string]: `${Math.sin(b.a) * b.d}px` }} />)}
          </div>
          <PixelIcon kind={icon} size={120} className="!rounded-2xl !ring-4 !ring-white/90 shadow-[0_24px_60px_rgba(0,0,0,0.5)] hello-pop" />
          <span className="absolute -right-2 -top-2 inline-flex items-center gap-1.5 h-6 px-2 rounded-full bg-[#1f8a4c] text-white text-[11px] font-medium"><span className="size-1.5 rounded-full bg-white" />Live</span>
        </div>
        <div className="text-white text-xl font-semibold tracking-tight text-center">{name}</div>
        <div>
          <div className="flex gap-1 p-1 bg-black/55 ring-2 ring-black/60" aria-label="Who can join">
            {Array.from({ length: 9 }, (_, k) => (
              <div key={k} className={cx('size-11 grid place-items-center bg-white/[0.06] ring-1 ring-white/15', k === 0 && 'ring-2 ring-white/80')}>
                {slots[k] && <Head key={slots[k]} name={slots[k]} color={k === 0 ? '#f7a400' : undefined} size={32} className="!rounded-none hello-pop" />}
              </div>
            ))}
          </div>
          <div className="text-white/55 text-xs font-mono text-center mt-2 tabular-nums">{slots.length === 1 ? 'Just you so far' : `${slots.length} players can join`}</div>
        </div>
      </div>
    </div>
  );
}
