/* The real map of a server's overworld (rendered by its agent from the save files) with online players on it. */
import { useEffect, useState } from 'react';
import { Head } from '../components/art';
import { cx } from '../components/ui';
import { agent } from './live';

interface MapImg { png: string; x0: number; z0: number; width: number; height: number; chunks: number }
interface Pos { name: string; x: number; z: number; dimension: string }
const cache = new Map<string, { at: number; img: MapImg }>();

export function useRealMap(id: string, radius = 320) {
  const key = `${id}:${radius}`;
  const [img, setImg] = useState<MapImg | null>(cache.get(key)?.img ?? null);
  const [players, setPlayers] = useState<Pos[]>([]);
  useEffect(() => {
    let on = true;
    const load = async () => {
      const c = cache.get(key);
      if (c && on) setImg(c.img);
      if (!c || Date.now() - c.at > 60000) {
        const m = await agent<MapImg>(id, 'GET', `map?radius=${radius}`).catch(() => null);
        if (m) { cache.set(key, { at: Date.now(), img: m }); if (on) setImg(m); }
      }
      const p = await agent<Pos[]>(id, 'GET', 'map/players').catch(() => []);
      if (on) setPlayers(p.filter((x) => x.dimension === 'overworld'));
    };
    load();
    const t = setInterval(load, 5000);
    return () => { on = false; clearInterval(t); };
  }, [id, radius, key]);
  return { img, players };
}

/** Fills its box (cover). Players show as their head with a name tag. */
export function RealMap({ id, className, names = true, radius = 320, fit = 'slice' }: { id: string; className?: string; names?: boolean; radius?: number; fit?: 'slice' | 'meet' }) {
  const { img, players } = useRealMap(id, radius);
  if (!img) return <div className={cx(className, 'bg-[#1d2a1f]')} />;
  if (!img.width) return <div className={cx(className, 'bg-[#1d2a1f] grid place-items-center text-xs text-white/70')}>The map appears once the world is saved</div>;
  return (
    <div className={cx(className, 'overflow-hidden bg-[#1d2a1f]')}>
      <svg viewBox={`0 0 ${img.width} ${img.height}`} preserveAspectRatio={`xMidYMid ${fit}`} className="w-full h-full block" role="img" aria-label={`Map, ${players.length} ${players.length === 1 ? 'player' : 'players'} shown`}>
        <image href={`data:image/png;base64,${img.png}`} width={img.width} height={img.height} style={{ imageRendering: 'pixelated' }} />
        {players.map((p) => {
          const x = p.x - img.x0, y = p.z - img.z0;
          if (x < 0 || y < 0 || x > img.width || y > img.height) return null;
          return (
            <foreignObject key={p.name} x={x - 60} y={y - 14} width={120} height={28} style={{ overflow: 'visible' }}>
              <div className="flex flex-col items-center" style={{ transform: `scale(${img.width / 400})`, transformOrigin: 'center top' }}>
                <Head name={p.name} size={14} ring />
                {names && <span className="mt-0.5 rounded bg-black/70 px-1 text-[9px] leading-[13px] text-white font-mono whitespace-nowrap">{p.name}</span>}
              </div>
            </foreignObject>
          );
        })}
      </svg>
    </div>
  );
}
