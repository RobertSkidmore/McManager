/* Real 3D block scenes (three.js). Pixel textures are drawn in code, 4×4 (chunky on purpose), nearest filtering. */
import { useEffect, useRef } from 'react';
import * as THREE from 'three';

/* ---------- textures ---------- */

function rng(seed: number) { let s = seed >>> 0; return () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; }; }
const hex = (c: string) => [parseInt(c.slice(1, 3), 16), parseInt(c.slice(3, 5), 16), parseInt(c.slice(5, 7), 16)];

type Painter = (x: number, y: number, r: () => number) => string | [number, number, number, number];

function tex(paint: Painter, seed: number, size = 4) {
  const c = document.createElement('canvas'); c.width = c.height = size;
  const g = c.getContext('2d')!; const r = rng(seed);
  const img = g.createImageData(size, size);
  for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) {
    const v = paint(x, y, r); const [R, G, B, A] = typeof v === 'string' ? [...hex(v), 255] : v;
    const i = (y * size + x) * 4; img.data[i] = R; img.data[i + 1] = G; img.data[i + 2] = B; img.data[i + 3] = A;
  }
  g.putImageData(img, 0, 0);
  const t = new THREE.CanvasTexture(c);
  t.magFilter = THREE.NearestFilter; t.minFilter = THREE.NearestFilter; t.generateMipmaps = false; t.colorSpace = THREE.SRGBColorSpace;
  return t;
}
const pick = (r: () => number, cols: string[]) => cols[Math.floor(r() * cols.length)];

const GRASS = ['#5d9b38', '#67a83f', '#548f31', '#71b247', '#5a9636'];
const DIRT = ['#866043', '#79553a', '#96704f', '#6c4b33', '#8c6646'];
const STONE = ['#7f7f7f', '#747474', '#8a8a8a', '#6b6b6b', '#868686'];

function makeTextures() {
  return {
    grassTop: tex((_x, _y, r) => pick(r, GRASS), 1),
    grassSide: tex((x, y, r) => {
      const edge = 1 + (x % 3 === 1 ? 1 : 0);
      return y < edge ? pick(r, GRASS) : pick(r, DIRT);
    }, 2),
    dirt: tex((_x, _y, r) => pick(r, DIRT), 3),
    stone: tex((_x, _y, r) => (r() < 0.1 ? '#5c5c5c' : pick(r, STONE)), 4),
    logSide: tex((x, _y, r) => (x === 0 ? '#4e3a22' : pick(r, ['#6b5132', '#735738', '#5f4829'])), 5),
    logTop: tex((x, y, r) => {
      const d = Math.max(Math.abs(x - 1.5), Math.abs(y - 1.5));
      return d > 1 ? '#5f4829' : pick(r, Math.round(d) % 2 ? ['#b08f5a', '#a68553'] : ['#9a7a48', '#93733f']);
    }, 6),
    leaves: tex((_x, _y, r) => (r() < 0.12 ? '#24561b' : pick(r, ['#3e8a2c', '#357a25', '#4a9a36', '#2f6e22'])), 7),
    water: tex((_x, y, r) => [...hex(pick(r, y % 2 ? ['#3a6fd8', '#3f78e0', '#3567cc'] : ['#5a8ef0', '#4d84ea'])), 220] as [number, number, number, number], 8),
    sand: tex((_x, _y, r) => pick(r, ['#dbcf9f', '#d6c993', '#e2d6a8']), 10), // unused on the island; kept for terrain shores
    torch: tex((x, y) => (y < 4 && x > 5 && x < 10 ? (y < 2 ? '#ffe27a' : '#ffb13b') : x > 6 && x < 9 ? '#6b5132' : [0, 0, 0, 0] as [number, number, number, number]), 9, 16),
  };
}
type Tex = ReturnType<typeof makeTextures>;

/* ---------- blocks ---------- */

export type Block = 'grass' | 'dirt' | 'stone' | 'log' | 'leaves' | 'water' | 'sand';
export interface Vox { x: number; y: number; z: number; k: Block }   // y is up

function materials(t: Tex) {
  const lam = (map: THREE.Texture, extra: THREE.MeshLambertMaterialParameters = {}) => new THREE.MeshLambertMaterial({ map, ...extra });
  const side = lam(t.grassSide), top = lam(t.grassTop), dirt = lam(t.dirt);
  const logS = lam(t.logSide), logT = lam(t.logTop);
  // BoxGeometry face order: +x, -x, +y, -y, +z, -z
  return {
    grass: [side, side, top, dirt, side, side],
    dirt: dirt, stone: lam(t.stone), sand: lam(t.sand),
    log: [logS, logS, logT, logT, logS, logS],
    leaves: lam(t.leaves),
    water: lam(t.water, { transparent: true, opacity: 0.85, depthWrite: false }),
  } as Record<Block, THREE.Material | THREE.Material[]>;
}

/** Adds blocks as one InstancedMesh per kind; hides faces covered by a neighbour by skipping fully-buried blocks. */
function addBlocks(scene: THREE.Scene, vox: Vox[], mats: Record<Block, THREE.Material | THREE.Material[]>) {
  const key = (x: number, y: number, z: number) => `${x},${y},${z}`;
  const solid = new Set(vox.filter((v) => v.k !== 'water' && v.k !== 'leaves').map((v) => key(v.x, v.y, v.z)));
  const visible = vox.filter((v) => !(solid.has(key(v.x + 1, v.y, v.z)) && solid.has(key(v.x - 1, v.y, v.z)) && solid.has(key(v.x, v.y + 1, v.z))
    && solid.has(key(v.x, v.y - 1, v.z)) && solid.has(key(v.x, v.y, v.z + 1)) && solid.has(key(v.x, v.y, v.z - 1))));
  const geo = new THREE.BoxGeometry(1, 1, 1);
  const waterGeo = new THREE.BoxGeometry(1, 0.88, 1); waterGeo.translate(0, -0.06, 0);
  const m = new THREE.Matrix4();
  for (const k of Object.keys(mats) as Block[]) {
    const list = visible.filter((v) => v.k === k);
    if (!list.length) continue;
    const mesh = new THREE.InstancedMesh(k === 'water' ? waterGeo : geo, mats[k], list.length);
    list.forEach((v, i) => { m.makeTranslation(v.x, v.y, v.z); mesh.setMatrixAt(i, m); });
    mesh.renderOrder = k === 'water' ? 1 : 0;
    scene.add(mesh);
  }
}

/* ---------- heads and nameplates ---------- */

function hash(s: string) { let h = 2166136261; for (const c of s) { h ^= c.charCodeAt(0); h = Math.imul(h, 16777619); } return h >>> 0; }

/** Same face as the 2D <Head>, as a real cube. */
function headMesh(name: string, color?: string) {
  const h = hash(name);
  const hair = color ?? ['#5b3a1e', '#2d2d2d', '#c99a4a', '#7a3b1d'][h % 4];
  const skin = ['#f1c7a3', '#d9a27a', '#a8734f', '#e8b48e'][(h >>> 3) % 4];
  const eye = ['#3b6fd1', '#3d8a4a', '#5b3a1e', '#2d2d2d'][(h >>> 6) % 4];
  const face = ['hhhhhhhh', 'hhhhhhhh', 'hssssssh', 'ssssssss', 'swessews', 'ssssssss', 'ssmmmmss', 'ssssssss'];
  const sideRows = ['hhhhhhhh', 'hhhhhhhh', 'hhhhhhss', 'hhhhssss', 'hhhsssss', 'hhssssss', 'hsssssss', 'ssssssss'];
  const back = Array(8).fill('hhhhhhhh'); back[7] = 'hhhhhhhh';
  const pal: Record<string, string> = { h: hair, s: skin, w: '#ffffff', e: eye, m: '#7a4a32' };
  const paint = (rows: string[], flip = false) => tex((x, y) => pal[rows[y][flip ? 7 - x : x]] ?? skin, 1, 8);
  const top = tex(() => hair, 1, 8), bottom = tex(() => skin, 1, 8);
  const L = (t: THREE.Texture) => new THREE.MeshLambertMaterial({ map: t });
  // +x (right side), -x (left side), +y, -y, +z (front, faces camera start), -z (back)
  const mesh = new THREE.Mesh(new THREE.BoxGeometry(0.72, 0.72, 0.72), [L(paint(sideRows, true)), L(paint(sideRows)), L(top), L(bottom), L(paint(face)), L(paint(back))]);
  return mesh;
}

function nameplate(text: string) {
  const c = document.createElement('canvas');
  const fs = 40, pad = 14;
  const g = c.getContext('2d')!; g.font = `${fs}px Monocraft, monospace`;
  const w = Math.ceil(g.measureText(text).width) + pad * 2, hgt = fs + pad;
  c.width = w; c.height = hgt;
  g.font = `${fs}px Monocraft, monospace`;
  g.fillStyle = 'rgba(0,0,0,0.45)'; g.fillRect(0, 0, w, hgt);
  g.fillStyle = '#ffffff'; g.textBaseline = 'middle'; g.fillText(text, pad, hgt / 2 + 2);
  const t = new THREE.CanvasTexture(c); t.colorSpace = THREE.SRGBColorSpace; t.minFilter = THREE.LinearFilter;
  const s = new THREE.Sprite(new THREE.SpriteMaterial({ map: t, depthTest: false, transparent: true }));
  const scale = 0.0058; s.scale.set(w * scale, hgt * scale, 1); s.renderOrder = 10;
  return s;
}

/* ---------- scene host ---------- */

export interface SceneSpec {
  build: (scene: THREE.Scene, h: { addBlocks: (v: Vox[]) => void; head: typeof headMesh; nameplate: typeof nameplate; tex: Tex }) => void;
  background: string;
  fog?: [string, number, number];
  light: { ambient: [string, number]; sun: [string, number, [number, number, number]]; hemi?: [string, string, number] };
  camera: { target: [number, number, number]; radius: number; height: number; fov?: number; angle?: number };
  spin?: number; // radians per second
  animate?: boolean; // keep drawing frames even without spin (for tick animations)
  tick?: (t: number, scene: THREE.Scene, cam: THREE.Camera) => void;
}

export function hasWebGL() {
  try { const c = document.createElement('canvas'); return !!(c.getContext('webgl2') || c.getContext('webgl')); } catch { return false; }
}

export function VoxelScene({ spec, className, label }: { spec: SceneSpec; className?: string; label: string }) {
  const host = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const el = host.current; if (!el) return;
    let disposed = false;
    let cleanup = () => {};
    // Nameplates are painted with Monocraft, so wait for it (max 1.5 s) before building.
    const ready = Promise.race([document.fonts?.load('40px Monocraft') ?? Promise.resolve(), new Promise((r) => setTimeout(r, 1500))]).catch(() => {});
    ready.then(() => { if (!disposed) cleanup = init(el); });
    return () => { disposed = true; cleanup(); };

    function init(el: HTMLDivElement) {
    const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: false, preserveDrawingBuffer: true });
    renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
    renderer.outputColorSpace = THREE.SRGBColorSpace;
    el.appendChild(renderer.domElement);
    renderer.domElement.style.display = 'block';
    const scene = new THREE.Scene();
    scene.background = new THREE.Color(spec.background);
    if (spec.fog) scene.fog = new THREE.Fog(spec.fog[0], spec.fog[1], spec.fog[2]);
    scene.add(new THREE.AmbientLight(spec.light.ambient[0], spec.light.ambient[1]));
    if (spec.light.hemi) scene.add(new THREE.HemisphereLight(spec.light.hemi[0], spec.light.hemi[1], spec.light.hemi[2]));
    const sun = new THREE.DirectionalLight(spec.light.sun[0], spec.light.sun[1]); sun.position.set(...spec.light.sun[2]); scene.add(sun);
    const t = makeTextures();
    const mats = materials(t);
    spec.build(scene, { addBlocks: (v) => addBlocks(scene, v, mats), head: headMesh, nameplate, tex: t });

    const cam = new THREE.PerspectiveCamera(spec.camera.fov ?? 32, 1, 0.1, 400);
    const target = new THREE.Vector3(...spec.camera.target);
    const place = (a: number) => { cam.position.set(target.x + Math.sin(a) * spec.camera.radius, target.y + spec.camera.height, target.z + Math.cos(a) * spec.camera.radius); cam.lookAt(target); };
    const size = () => { const w = el.clientWidth || 1, h = el.clientHeight || 1; renderer.setSize(w, h, false); renderer.domElement.style.width = '100%'; renderer.domElement.style.height = '100%'; cam.aspect = w / h; cam.updateProjectionMatrix(); };
    size();
    const ro = new ResizeObserver(() => { size(); if (still) draw(0); }); ro.observe(el);
    const still = window.matchMedia('(prefers-reduced-motion: reduce)').matches || (!spec.spin && !spec.animate);
    const a0 = spec.camera.angle ?? Math.PI / 4;
    const draw = (sec: number) => { place(a0 + sec * (spec.spin ?? 0)); spec.tick?.(sec, scene, cam); renderer.render(scene, cam); };
    let raf = 0; const start = performance.now();
    const loop = () => { if (disposed) return; draw((performance.now() - start) / 1000); raf = requestAnimationFrame(loop); };
    // Monocraft must be loaded before nameplates are painted; repaint once fonts are ready.
    if (still) draw(0); else loop();
    return () => {
      cancelAnimationFrame(raf); ro.disconnect();
      scene.traverse((o) => {
        const m = o as THREE.Mesh; m.geometry?.dispose();
        const mat = m.material as THREE.Material | THREE.Material[] | undefined;
        (Array.isArray(mat) ? mat : mat ? [mat] : []).forEach((x) => { (x as THREE.MeshLambertMaterial).map?.dispose(); x.dispose(); });
      });
      renderer.dispose(); renderer.domElement.remove();
    };
    }
  }, [spec]);
  return <div ref={host} className={className} role="img" aria-label={label} />;
}
