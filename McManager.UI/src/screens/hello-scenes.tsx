/* Onboarding stages with real 3D blocks (Welcome, Live) and Minecraft-style menu components (Your server). */
import type { ReactNode } from 'react';
import { useEffect, useMemo, useRef, useState } from 'react';
import * as THREE from 'three';
import { Head, PixelIcon } from '../components/art';
import { cx } from '../components/ui';
import { buildPlayer, genSkin, loadImage } from '../components/player3d';
import { hasWebGL, VoxelScene, type SceneSpec, type Vox } from '../components/voxel';
import type { IconKind } from '../data/mock';
import { LiveStage as LiveFlat, WelcomeStage as WelcomeFlat } from './hello-stages';

function rng(seed: number) { let s = seed >>> 0; return () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; }; }
function noise2(x: number, y: number, seed: number) {
  const n = (a: number, b: number) => { const s = Math.sin(a * 12.9898 + b * 78.233 + seed * 37.719) * 43758.5453; return s - Math.floor(s); };
  const xi = Math.floor(x), yi = Math.floor(y), xf = x - xi, yf = y - yi;
  const u = xf * xf * (3 - 2 * xf), v = yf * yf * (3 - 2 * yf);
  const a = n(xi, yi), b = n(xi + 1, yi), c = n(xi, yi + 1), d = n(xi + 1, yi + 1);
  return a + (b - a) * u + (c - a) * v + (a - b - c + d) * u * v;
}

function tree(v: Vox[], x: number, y: number, z: number, h = 3) {
  for (let i = 0; i < h; i++) v.push({ x, y: y + i, z, k: 'log' });
  const top = y + h;
  for (let dx = -2; dx <= 2; dx++) for (let dz = -2; dz <= 2; dz++) {
    if (Math.abs(dx) === 2 && Math.abs(dz) === 2) continue;
    v.push({ x: x + dx, y: top - 1, z: z + dz, k: 'leaves' });
    if (Math.abs(dx) < 2 && Math.abs(dz) < 2) v.push({ x: x + dx, y: top, z: z + dz, k: 'leaves' });
  }
  v.push({ x, y: top + 1, z, k: 'leaves' });
}

/* ---------- Welcome: a floating island in 3D ---------- */

const FRIENDS = [
  { n: 'MossyMiner', c: '#7851b4', at: [1, 2] as [number, number] },
  { n: 'Steve_K', c: '#4291a9', at: [-2, 2] as [number, number] },
  { n: 'LunaBlocks', c: '#ee864a', at: [2, -1] as [number, number] },
];

function islandSpec(): SceneSpec {
  const heads: THREE.Object3D[] = [];
  return {
    background: '#a9d8f0',
    light: { ambient: ['#ffffff', 0.55], hemi: ['#dff1ff', '#6b8f4a', 0.55], sun: ['#fff6e0', 1.6, [6, 12, 8]] },
    camera: { target: [0, -0.4, 0], radius: 25, height: 11, fov: 32, angle: 0.75 },
    spin: 0.12,
    build(scene, h) {
      const v: Vox[] = [];
      const r = rng(7);
      // surface: a rough disc, radius 4.2
      for (let x = -4; x <= 4; x++) for (let z = -4; z <= 4; z++) {
        const d = Math.hypot(x, z);
        if (d > 4.3) continue;
        const pond = (x === 2 || x === 3) && (z === 1 || z === 2) || (x === 2 && z === 3);
        v.push({ x, y: 0, z, k: pond ? 'water' : 'grass' });
        // underside tapers to a point, with a few hanging blocks
        const depth = Math.max(1, Math.round(4.6 - d + r() * 1.2));
        for (let y = 1; y <= depth; y++) v.push({ x, y: -y, z, k: y > 2 || r() < 0.25 ? 'stone' : 'dirt' });
      }
      tree(v, -2, 1, -2, 3);
      h.addBlocks(v);

      // flowers: tiny cubes on the grass
      const flower = (x: number, z: number, c: string) => {
        const stem = new THREE.Mesh(new THREE.BoxGeometry(0.08, 0.3, 0.08), new THREE.MeshLambertMaterial({ color: '#3f8a2f' }));
        stem.position.set(x, 0.65, z); scene.add(stem);
        const bloom = new THREE.Mesh(new THREE.BoxGeometry(0.2, 0.2, 0.2), new THREE.MeshLambertMaterial({ color: c }));
        bloom.position.set(x, 0.85, z); scene.add(bloom);
      };
      flower(0.3, -2.7, '#e5482f'); flower(-3.2, 0.4, '#f3d33a'); flower(3.3, -1.8, '#e5482f'); flower(-0.6, 3.2, '#f3d33a'); flower(0.6, 0.2, '#f0f0f0');

      for (const f of FRIENDS) {
        const g = new THREE.Group();
        const head = h.head(f.n, f.c); head.position.y = 0.86; g.add(head);
        const tag = h.nameplate(f.n); tag.position.y = 1.62; g.add(tag);
        g.position.set(f.at[0], 0, f.at[1]); scene.add(g); heads.push(head);
      }
    },
    tick(t, _scene, cam) {
      // heads turn to look at the camera, with a small bob
      heads.forEach((hd, i) => {
        const wp = new THREE.Vector3(); hd.getWorldPosition(wp);
        hd.rotation.y = Math.atan2(cam.position.x - wp.x, cam.position.z - wp.z);
        hd.position.y = 0.86 + Math.max(0, Math.sin(t * 2.2 + i * 2.1)) * 0.12;
      });
    },
  };
}

export function WelcomeStage3D() {
  const spec = useMemo(islandSpec, []);
  if (!hasWebGL()) return <WelcomeFlat />;
  return <VoxelScene spec={spec} className="absolute inset-0" label="A floating island with three friends standing on it" />;
}

/* ---------- You: your own player, in your real skin ---------- */

interface PlayerLive { name: string; found: boolean; px: number; py: number }

function playerSpec(skin: HTMLImageElement | HTMLCanvasElement | null, slim: boolean, live: { current: PlayerLive }): SceneSpec {
  let model: ReturnType<typeof buildPlayer>;
  let tag: THREE.Sprite | null = null, tagText = '', tagFound = false;
  let make: (t: string) => THREE.Sprite;
  let root: THREE.Scene;
  const look = { y: 0, x: 0 };
  let flipped = false;
  return {
    background: '#a9d8f0',
    light: { ambient: ['#ffffff', 0.6], hemi: ['#dff1ff', '#6b8f4a', 0.5], sun: ['#fff6e0', 1.5, [4, 10, 9]] },
    camera: { target: [0, 0.15, 0], radius: 14.5, height: 4, fov: 26, angle: 0.5 },
    animate: true,
    build(scene, h) {
      root = scene; make = h.nameplate;
      // a 3×3 grass island, dirt and a little stone under it
      const v: Vox[] = [];
      const r = rng(11);
      for (let x = -1; x <= 1; x++) for (let z = -1; z <= 1; z++) {
        v.push({ x, y: -0.5, z, k: 'grass' });
        const edge = Math.abs(x) === 1 || Math.abs(z) === 1;
        const depth = edge ? 1 + Math.round(r() * 0.7) : 2;
        for (let y = 1; y <= depth; y++) v.push({ x, y: -0.5 - y, z, k: y > 1 ? 'stone' : 'dirt' });
      }
      h.addBlocks(v);
      const flower = (x: number, z: number, c: string) => {
        const stem = new THREE.Mesh(new THREE.BoxGeometry(0.08, 0.3, 0.08), new THREE.MeshLambertMaterial({ color: '#3f8a2f' }));
        stem.position.set(x, 0.15, z); scene.add(stem);
        const bloom = new THREE.Mesh(new THREE.BoxGeometry(0.2, 0.2, 0.2), new THREE.MeshLambertMaterial({ color: c }));
        bloom.position.set(x, 0.35, z); scene.add(bloom);
      };
      flower(0.9, 0.8, '#e5482f'); flower(-0.95, -0.7, '#f3d33a');
      model = buildPlayer(skin, slim);
      // like the game: Dinnerbone and Grumm stand on their heads
      if (skin && /^(dinnerbone|grumm)$/i.test(live.current.name)) { model.group.rotation.z = Math.PI; model.group.position.y = 2; flipped = true; }
      scene.add(model.group);
    },
    tick(t, _scene, cam) {
      const L = live.current;
      // nameplate follows what's typed; dimmed until Mojang knows the name
      const want = L.name || 'Your name';
      if (want !== tagText || L.found !== tagFound) {
        if (tag) { root.remove(tag); tag.material.map?.dispose(); tag.material.dispose(); }
        tag = make(want); tag.position.set(0, 2.42, 0); tag.material.opacity = L.found ? 1 : 0.55;
        root.add(tag); tagText = want; tagFound = L.found;
      }
      // pop in when the real skin arrives
      const pop = Math.min(1, t / 0.35);
      model.group.position.y = (flipped ? 2 : 0) + (skin ? Math.sin(pop * Math.PI) * 0.18 : 0);
      // the head follows the pointer, the body follows a little; idle breathing and arm sway
      const wantY = THREE.MathUtils.clamp(L.px * 0.9, -0.9, 0.9) + Math.atan2(cam.position.x, cam.position.z) * 0.6;
      const wantX = THREE.MathUtils.clamp(L.py * 0.45, -0.45, 0.45);
      look.y += (wantY - look.y) * 0.08; look.x += (wantX - look.x) * 0.08;
      model.group.rotation.y = (flipped ? -1 : 1) * look.y * 0.25;
      model.head.rotation.set(look.x, (flipped ? -1 : 1) * look.y * 0.75, 0);
      const sway = Math.sin(t * 1.6);
      model.armR.rotation.set(sway * 0.05, 0, -0.06 - Math.cos(t * 1.1) * 0.03);
      model.armL.rotation.set(-sway * 0.05, 0, 0.06 + Math.cos(t * 1.1) * 0.03);
    },
  };
}

/** You, standing on a block in your real skin. The head follows the pointer. */
export function PlayerStage3D({ name, found, skin, slim }: { name: string; found: boolean; skin?: string; slim?: boolean }) {
  const live = useRef<PlayerLive>({ name, found, px: 0, py: 0 });
  live.current.name = name; live.current.found = found;
  const [img, setImg] = useState<HTMLImageElement | HTMLCanvasElement | null>(null);
  const reduced = typeof window !== 'undefined' && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  useEffect(() => {
    let ok = true;
    if (!found) { setImg(null); return; }
    if (skin) loadImage(skin).then((i) => ok && setImg(i), () => ok && setImg(genSkin(name)));
    else setImg(genSkin(name));
    return () => { ok = false; };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [found, skin]);
  useEffect(() => {
    const move = (e: PointerEvent) => {
      live.current.px = (e.clientX / window.innerWidth - 0.6) * 2;
      live.current.py = (e.clientY / window.innerHeight - 0.4) * 2;
    };
    window.addEventListener('pointermove', move);
    return () => window.removeEventListener('pointermove', move);
  }, []);
  const spec = useMemo(() => playerSpec(img, !!slim, live), [img, slim, reduced ? `${name}|${found}` : '']);
  if (!hasWebGL()) return <div className="absolute inset-0 bg-[#a9d8f0] grid place-items-center"><Head name={name || '?'} size={120} /></div>;
  return <VoxelScene spec={spec} className="absolute inset-0 bg-[#a9d8f0]" label={found ? `${name}, in their Minecraft skin` : 'Your player, waiting for a name'} />;
}

/* ---------- Your server: Minecraft multiplayer screen ---------- */

/** Classic menu background: dirt texture, darkened. */
function useDirt(bright: number) {
  return useMemo(() => {
    const c = document.createElement('canvas'); c.width = c.height = 16;
    const g = c.getContext('2d')!; const r = rng(3);
    const cols = ['#866043', '#79553a', '#96704f', '#6c4b33', '#8c6646'];
    for (let y = 0; y < 16; y++) for (let x = 0; x < 16; x++) { g.fillStyle = cols[Math.floor(r() * cols.length)]; g.fillRect(x, y, 1, 1); }
    g.fillStyle = `rgba(0,0,0,${1 - bright})`; g.fillRect(0, 0, 16, 16);
    return c.toDataURL();
  }, [bright]);
}

const U = 2; // Minecraft GUI scale: 1 GUI pixel = 2 css px

/** Minecraft-style button, drawn as pixel art: black outline, light top-left edge, dark bottom edge, stone-grey fill.
    Hover turns it blue with a white outline, like the game. */
function buttonArt(w: number, hover: boolean) {
  const c = document.createElement('canvas'); c.width = w; c.height = 20;
  const g = c.getContext('2d')!; const r = rng(w * 7 + (hover ? 1 : 0));
  const fill = hover ? ['#7d87bf', '#7a84bb', '#8089c2', '#7680b6'] : ['#6f6f6f', '#727272', '#6b6b6b', '#767676', '#6d6d6d'];
  for (let y = 0; y < 20; y++) for (let x = 0; x < w; x++) { g.fillStyle = fill[Math.floor(r() * fill.length)]; g.fillRect(x, y, 1, 1); }
  g.fillStyle = hover ? '#bdc6ff' : '#aaaaaa'; g.fillRect(1, 1, w - 2, 1); g.fillRect(1, 1, 1, 17);       // highlight
  g.fillStyle = hover ? '#5a63a0' : '#565656'; g.fillRect(1, 17, w - 2, 1); g.fillRect(w - 2, 2, 1, 16);  // shade
  g.fillStyle = hover ? '#3c4373' : '#3f3f3f'; g.fillRect(1, 18, w - 2, 1);
  g.fillStyle = hover ? '#ffffff' : '#000000'; g.strokeStyle = g.fillStyle;
  g.fillRect(0, 0, w, 1); g.fillRect(0, 19, w, 1); g.fillRect(0, 0, 1, 20); g.fillRect(w - 1, 0, 1, 20);  // outline
  return c.toDataURL();
}

function McButton({ children, w }: { children: ReactNode; w: number }) {
  const [hover, setHover] = useState(false);
  const art = useMemo(() => ({ n: buttonArt(w, false), h: buttonArt(w, true) }), [w]);
  return (
    <div onMouseEnter={() => setHover(true)} onMouseLeave={() => setHover(false)}
      style={{ width: w * U, height: 20 * U, backgroundImage: `url(${hover ? art.h : art.n})`, backgroundSize: '100% 100%', imageRendering: 'pixelated' }}
      className={cx('font-mc grid place-items-center text-[14px] leading-none select-none pb-[3px] mc-shadow', hover ? 'text-[#ffffa0]' : 'text-white')}>
      {children}
    </div>
  );
}

function PingBars({ on }: { on: boolean }) {
  return (
    <span className="inline-flex items-end gap-[2px]" aria-hidden>
      {[2, 3, 4, 5, 6].map((h, i) => <span key={i} className={cx('w-[2px] shadow-[1px_1px_0_#1d1d1d]', on ? 'bg-[#2ee52e]' : 'bg-[#555]')} style={{ height: h * 2 }} />)}
    </span>
  );
}

export function McServerEntry({ name, icon, motd, players, max, live, selected }: { name: string; icon: IconKind; motd: string; players: number; max: number; live?: boolean; selected?: boolean }) {
  return (
    <div className={cx('relative flex gap-[6px] p-[4px] font-mc text-[16px] leading-[18px]', selected && 'outline-2 outline-[#808080] bg-black')}>
      <PixelIcon kind={icon} size={64} className="!rounded-none !ring-0 !bg-transparent" />
      <div className="min-w-0 flex-1 pt-[2px]">
        <div className="flex items-start justify-between gap-3">
          <span className="text-white mc-shadow truncate">{name || 'Minecraft Server'}</span>
          <span className="flex items-center gap-[6px] shrink-0 text-[#aaaaaa] mc-shadow-gray tabular-nums">{players}<span className="text-[#555]">/</span>{max}<PingBars on={!!live} /></span>
        </div>
        <div className="text-[#aaaaaa] mc-shadow-gray truncate mt-[2px]">{motd}</div>
      </div>
    </div>
  );
}

export function MultiplayerStageMC({ name, icon, max }: { name: string; icon: IconKind; max: number }) {
  const outer = useDirt(0.3), inner = useDirt(0.14);
  const tile = { backgroundSize: '64px 64px', imageRendering: 'pixelated' as const };
  return (
    <div className="absolute inset-0" style={{ backgroundImage: `url(${outer})`, ...tile }}>
      <div className="relative h-full flex flex-col items-center justify-center gap-4 px-8 font-mc">
        <div className="text-white text-[16px] mc-shadow">Play Multiplayer</div>
        <div className="w-full max-w-[520px] p-2 space-y-1 shadow-[inset_0_2px_0_rgba(0,0,0,0.6),inset_0_-2px_0_rgba(255,255,255,0.08)]" style={{ backgroundImage: `url(${inner})`, ...tile }}>
          <McServerEntry name={name} icon={icon} motd="A Minecraft Server" players={0} max={max} selected />
          {['Minecraft Server', 'Minecraft Server'].map((n, k) => (
            <div key={k} className="flex gap-[6px] p-[4px] text-[16px] leading-[18px] opacity-60">
              <div className="size-16 bg-[#3a3a3a] shadow-[inset_2px_2px_0_#555,inset_-2px_-2px_0_#222]" />
              <div className="min-w-0 flex-1 pt-[2px]">
                <div className="flex items-start justify-between gap-3"><span className="text-white mc-shadow">{n}</span><PingBars on={false} /></div>
                <div className="text-[#808080] mc-shadow-gray mt-[2px]">Pinging...</div>
              </div>
            </div>
          ))}
        </div>
        <div className="hidden sm:flex gap-[8px]"><McButton w={100}>Join Server</McButton><McButton w={100}>Direct Connection</McButton><McButton w={100}>Add Server</McButton></div>
        <div className="text-white/60 text-[13px] font-sans mt-1">How friends will see it in Minecraft</div>
      </div>
    </div>
  );
}

/* ---------- Live: a block world at night ---------- */

function nightSpec(): SceneSpec {
  return {
    background: '#0d1430',
    fog: ['#0d1430', 24, 70],
    light: { ambient: ['#7d8fd0', 0.55], hemi: ['#3b4f9a', '#0b1020', 0.5], sun: ['#c9d6ff', 0.75, [-10, 14, -6]] },
    camera: { target: [0, 4, 0], radius: 30, height: 7, fov: 42, angle: 0.4 },
    spin: 0.035,
    build(scene, h) {
      const v: Vox[] = [];
      const R = 46, sea = 1;
      const r = rng(11);
      const height = (x: number, z: number) => Math.round(noise2(x / 9, z / 9, 4) * 6 + noise2(x / 4, z / 4, 5) * 2) - 1;
      for (let x = -R; x <= R; x++) for (let z = -R; z <= R; z++) {
        if (Math.hypot(x, z) > R + 0.5) continue;
        const top = height(x, z);
        for (let y = top - 3; y <= top; y++) {
          const k = y === top ? (top <= sea ? 'sand' : 'grass') : y > top - 3 ? 'dirt' : 'stone';
          v.push({ x, y, z, k });
        }
        for (let y = top + 1; y <= sea; y++) v.push({ x, y, z, k: 'water' });
        if (top > sea + 1 && r() < 0.03 && Math.hypot(x, z) < R - 3 && Math.hypot(x, z) > 8 && Math.abs(Math.hypot(x, z) - 30) > 6) tree(v, x, top + 1, z, 3 + Math.floor(r() * 2));
      }
      h.addBlocks(v);
      // torches with warm light
      const torchMat = new THREE.MeshLambertMaterial({ color: '#6b5132' });
      const flameMat = new THREE.MeshBasicMaterial({ color: '#ffcc55' });
      for (const [x, z] of [[-4, 3], [5, -2], [1, 7], [-8, -5]]) {
        const top = height(x, z) + 0.5;
        if (top < sea) continue;
        const stick = new THREE.Mesh(new THREE.BoxGeometry(0.14, 0.6, 0.14), torchMat); stick.position.set(x, top + 0.3, z); scene.add(stick);
        const flame = new THREE.Mesh(new THREE.BoxGeometry(0.16, 0.16, 0.16), flameMat); flame.position.set(x, top + 0.66, z); scene.add(flame);
        const l = new THREE.PointLight('#ffb54a', 6, 8, 1.6); l.position.set(x, top + 1, z); scene.add(l);
      }
      // square moon and stars
      const moon = new THREE.Mesh(new THREE.PlaneGeometry(5, 5), new THREE.MeshBasicMaterial({ color: '#f1eedc', fog: false }));
      moon.position.set(-30, 30, -60); moon.lookAt(0, 0, 0); scene.add(moon);
      const sp: number[] = []; const sr = rng(5);
      for (let i = 0; i < 500; i++) {
        const th = sr() * Math.PI * 2, ph = sr() * 0.45 * Math.PI, d = 90;
        sp.push(Math.cos(th) * Math.sin(ph) * d, Math.cos(ph) * d * 0.7 + 8, Math.sin(th) * Math.sin(ph) * d);
      }
      const sg = new THREE.BufferGeometry(); sg.setAttribute('position', new THREE.Float32BufferAttribute(sp, 3));
      scene.add(new THREE.Points(sg, new THREE.PointsMaterial({ color: '#ffffff', size: 2, sizeAttenuation: false, fog: false })));
    },
  };
}

export function LiveStage3D({ name, icon, you, friends }: { name: string; icon: IconKind; you: string; friends: string[] }) {
  const spec = useMemo(nightSpec, []);
  const burst = useMemo(() => Array.from({ length: 16 }, (_, k) => ({ a: (k / 16) * Math.PI * 2, d: 110 + (k % 3) * 40, c: ['#5fa83a', '#e7b416', '#4291a9', '#d64545'][k % 4] })), []);
  if (!hasWebGL()) return <LiveFlat name={name} icon={icon} you={you} friends={friends} />;
  const slots = [you, ...friends].slice(0, 9);
  return (
    <div className="absolute inset-0 overflow-hidden">
      <VoxelScene spec={spec} className="absolute inset-0" label="A block world at night" />
      <div className="relative h-full flex flex-col items-center justify-between py-[9%] px-8 pointer-events-none">
        <div className="flex flex-col items-center gap-4">
          <div className="relative">
            <div className="absolute left-1/2 top-1/2" aria-hidden>
              {burst.map((b, k) => <span key={k} className="hello-burst absolute size-2.5" style={{ background: b.c, ['--dx' as string]: `${Math.cos(b.a) * b.d}px`, ['--dy' as string]: `${Math.sin(b.a) * b.d}px` }} />)}
            </div>
            <PixelIcon kind={icon} size={104} className="!rounded-none !ring-4 !ring-black/70 shadow-[0_20px_50px_rgba(0,0,0,0.55)] hello-pop" />
            <span className="absolute -right-3 -top-3 inline-flex items-center gap-1.5 h-6 px-2 bg-[#1f8a4c] text-white text-[12px] font-mc ring-2 ring-black/70"><span className="size-1.5 bg-white" />Live</span>
          </div>
          <div className="font-mc text-white text-[22px] mc-shadow text-center">{name}</div>
        </div>
        <div>
          <div className="flex gap-0 p-[3px] bg-black/60 ring-2 ring-black/80" aria-label="Who can join">
            {Array.from({ length: 9 }, (_, k) => (
              <div key={k} className={cx('size-12 grid place-items-center bg-[#8b8b8b]/25 shadow-[inset_2px_2px_0_rgba(0,0,0,0.5),inset_-2px_-2px_0_rgba(255,255,255,0.12)]', k === 0 && 'outline-[3px] outline-white -outline-offset-1 z-10')}>
                {slots[k] && <Head key={slots[k]} name={slots[k]} color={k === 0 ? '#f7a400' : undefined} size={32} className="!rounded-none hello-pop" />}
              </div>
            ))}
          </div>
          <div className="font-mc text-white/80 text-[14px] mc-shadow text-center mt-2">{slots.length === 1 ? 'Just you so far' : `${slots.length} players can join`}</div>
        </div>
      </div>
    </div>
  );
}
