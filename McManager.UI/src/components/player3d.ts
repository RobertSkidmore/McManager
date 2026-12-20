/* A Minecraft-style player model built from a real 64×64 skin (classic or slim arms), plus a generated
   stand-in skin for when there is no real one (mock mode, or a profile without a skin). */
import * as THREE from 'three';

type Face = 'top' | 'bottom' | 'right' | 'front' | 'left' | 'back';

/** Map a skin box (u, v, w, h, d in skin pixels) onto a BoxGeometry's six faces. */
function skinBox(w: number, h: number, d: number, u: number, v: number, inflate = 0, texH = 64) {
  const g = new THREE.BoxGeometry(w + inflate * 2, h + inflate * 2, d + inflate * 2);
  // BoxGeometry face order: +x, -x, +y, -y, +z, -z. The model faces +z, so +x is the player's left side.
  const regions: [number, number, number, number][] = [
    [u + d + w, v + d, d, h], // +x  left
    [u, v + d, d, h],         // -x  right
    [u + d, v, w, d],         // +y  top
    [u + d + w, v, w, d],     // -y  bottom
    [u + d, v + d, w, h],     // +z  front
    [u + d + w + d, v + d, w, h], // -z back
  ];
  const uv = g.attributes.uv as THREE.BufferAttribute;
  for (let f = 0; f < 6; f++) {
    const [rx, ry, rw, rh] = regions[f];
    for (let i = 0; i < 4; i++) {
      const k = f * 4 + i;
      const bu = uv.getX(k), bv = uv.getY(k);
      uv.setXY(k, (rx + bu * rw) / 64, 1 - (ry + (1 - bv) * rh) / texH);
    }
  }
  uv.needsUpdate = true;
  return g;
}

export interface PlayerModel {
  group: THREE.Group;
  head: THREE.Group; body: THREE.Group;
  armL: THREE.Group; armR: THREE.Group; legL: THREE.Group; legR: THREE.Group;
}

/** Build a player 2 blocks tall, feet at y=0, facing +z. `skin` null gives a pale stand-in silhouette. */
export function buildPlayer(skin: HTMLImageElement | HTMLCanvasElement | null, slim = false): PlayerModel {
  const legacy = !!skin && skin.height === 32;
  const texH = legacy ? 32 : 64;
  let base: THREE.Material, over: THREE.Material | null = null;
  if (skin) {
    const t = new THREE.Texture(skin);
    t.magFilter = THREE.NearestFilter; t.minFilter = THREE.NearestFilter; t.colorSpace = THREE.SRGBColorSpace;
    t.generateMipmaps = false; t.needsUpdate = true;
    base = new THREE.MeshLambertMaterial({ map: t, alphaTest: 0.5 });
    over = new THREE.MeshLambertMaterial({ map: t, transparent: true, alphaTest: 0.1, side: THREE.DoubleSide });
  } else {
    base = new THREE.MeshLambertMaterial({ color: '#d9e4ea' });
  }
  const px = 1 / 16;
  const group = new THREE.Group();
  const part = (pivot: [number, number, number], off: [number, number, number], w: number, h: number, d: number, uv: [number, number], ov?: [number, number], inflate = 0.25) => {
    const g = new THREE.Group(); g.position.set(pivot[0] * px, pivot[1] * px, pivot[2] * px);
    const m = new THREE.Mesh(skinBox(w, h, d, uv[0], uv[1], 0, texH), base); m.position.set(...off); g.add(m);
    if (over && ov) { const o = new THREE.Mesh(skinBox(w, h, d, ov[0], ov[1], inflate, texH), over); o.position.set(...off); g.add(o); }
    g.scale.setScalar(px); g.position.set(pivot[0] * px, pivot[1] * px, pivot[2] * px);
    group.add(g); return g;
  };
  const aw = slim ? 3 : 4, ax = slim ? 5.5 : 6;
  const head = part([0, 24, 0], [0, 4, 0], 8, 8, 8, [0, 0], [32, 0], 0.5);
  const body = part([0, 12, 0], [0, 6, 0], 8, 12, 4, [16, 16], legacy ? undefined : [16, 32]);
  const armR = part([-ax, 22, 0], [0, -4, 0], aw, 12, 4, [40, 16], legacy ? undefined : [40, 32]);
  const armL = part([ax, 22, 0], [0, -4, 0], aw, 12, 4, legacy ? [40, 16] : [32, 48], legacy ? undefined : [48, 48]);
  const legR = part([-2, 12, 0], [0, -6, 0], 4, 12, 4, [0, 16], legacy ? undefined : [0, 32]);
  const legL = part([2, 12, 0], [0, -6, 0], 4, 12, 4, legacy ? [0, 16] : [16, 48], legacy ? undefined : [0, 48]);
  return { group, head, body, armL, armR, legL, legR };
}

function hash(s: string) { let h = 2166136261; for (const c of s) { h ^= c.charCodeAt(0); h = Math.imul(h, 16777619); } return h >>> 0; }

/** An original stand-in skin, coloured from the name the same way as the 2D <Head>. */
export function genSkin(name: string, color?: string): HTMLCanvasElement {
  const h = hash(name);
  const hair = color ?? ['#5b3a1e', '#2d2d2d', '#c99a4a', '#7a3b1d'][h % 4];
  const skin = ['#f1c7a3', '#d9a27a', '#a8734f', '#e8b48e'][(h >>> 3) % 4];
  const eye = ['#3b6fd1', '#3d8a4a', '#5b3a1e', '#2d2d2d'][(h >>> 6) % 4];
  const shirt = ['#3f7fbf', '#b5453a', '#4f8a4a', '#7a5bb0', '#d08a2e'][(h >>> 9) % 5];
  const pants = ['#2f3a6b', '#3a3a3a', '#5a4632'][(h >>> 12) % 3];
  const c = document.createElement('canvas'); c.width = 64; c.height = 64;
  const g = c.getContext('2d')!;
  const fill = (x: number, y: number, w: number, hh: number, col: string) => { g.fillStyle = col; g.fillRect(x, y, w, hh); };
  // head: hair all round, face on the front
  fill(0, 0, 32, 16, hair);
  fill(16, 0, 8, 8, skin); // chin
  const face = ['hhhhhhhh', 'hhhhhhhh', 'hssssssh', 'ssssssss', 'swessews', 'ssssssss', 'ssmmmmss', 'ssssssss'];
  const side = ['hhhhhhhh', 'hhhhhhhh', 'hhhhhhss', 'hhhhssss', 'hhhsssss', 'hhssssss', 'hsssssss', 'ssssssss'];
  const pal: Record<string, string> = { h: hair, s: skin, w: '#ffffff', e: eye, m: '#7a4a32' };
  for (let y = 0; y < 8; y++) for (let x = 0; x < 8; x++) {
    fill(8 + x, 8 + y, 1, 1, pal[face[y][x]]);
    fill(x, 8 + y, 1, 1, pal[side[y][x]]);        // right side (front edge on the right)
    fill(16 + x, 8 + y, 1, 1, pal[side[y][7 - x]]); // left side (front edge on the left)
  }
  // body, arms (short sleeves), legs (shoes)
  fill(16, 16, 24, 16, shirt);
  for (const [u, v] of [[40, 16], [32, 48]]) { fill(u, v, 16, 16, skin); fill(u + 4, v, 4, 4, shirt); fill(u, v + 4, 16, 4, shirt); }
  for (const [u, v] of [[0, 16], [16, 48]]) { fill(u, v, 16, 16, pants); fill(u, v + 13, 16, 3, '#4a4a4a'); fill(u + 8, v, 4, 4, '#4a4a4a'); }
  return c;
}

export function loadImage(src: string): Promise<HTMLImageElement> {
  return new Promise((ok, bad) => { const i = new Image(); i.onload = () => ok(i); i.onerror = bad; i.src = src; });
}
