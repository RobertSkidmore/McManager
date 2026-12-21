/* Real mode: inside the McManager desktop app (Tauri). Everything here talks to the actual machine. */
import { invoke } from '@tauri-apps/api/core';
import { openUrl } from '@tauri-apps/plugin-opener';

export const isReal = typeof window !== 'undefined' && '__TAURI_INTERNALS__' in window;

export interface JobStep { key: string; label: string; state: 'todo' | 'now' | 'done' | 'error' | 'needs-user' | 'skipped'; detail?: string; progress: number; url?: string }
export interface Job { id: string; serverId: string; steps: JobStep[]; state: 'running' | 'done' | 'error'; error?: string; address?: string; lanAddress?: string }
export interface ServerSummary {
  id: string; name: string; icon: string; port: number; maxPlayers: number; memoryMb: number; minecraft: string; ready: boolean; mods: string[];
  state: string; address?: string; lanAddress: string; online: string[]; ownerName?: string; status?: Record<string, any>;
}
export interface Check { os: string; cores: number; memoryTotalMb: number; memoryFreeMb: number; diskFreeMb: number; suggestedMaxMemoryMb: number; warning?: string; blocker?: string }

const call = <T,>(method: string, path: string, body?: unknown) => invoke<T>('host_api', { method, path, body: body ?? null });

/** Servers on a paired computer have ids like "<machine>~<server>"; their requests go through /api/machines/<machine>. */
export const splitId = (id: string): [string | null, string] => { const i = id.indexOf('~'); return i < 0 ? [null, id] : [id.slice(0, i), id.slice(i + 1)]; };
export const joinId = (mid: string | null | undefined, sid: string) => (mid ? `${mid}~${sid}` : sid);
const at = (mid: string | null | undefined, path: string) => (mid ? `/api/machines/${mid}${path.slice(4)}` : path);
/** Host path of a server (local or on a paired computer). */
export const serverPath = (id: string) => { const [m, sid] = splitId(id); return at(m, `/api/servers/${sid}`); };

export interface Machine { id: string; name: string; address: string; os: string; online: boolean; check?: Check | null; friend?: boolean }
export interface PairStatus { open: boolean; code?: string | null; expiresAt?: string | null; claimedBy?: string | null; name: string; addresses: string[]; port: number; clients: { id: string; name: string; paired: string }[] }

export const host = {
  status: () => invoke<{ running: boolean; tokenReadable: boolean; outdated?: boolean }>('host_status'),
  install: () => invoke<void>('host_install'),
  check: (mid?: string | null) => call<Check>('GET', at(mid, '/api/check')),
  create: async (b: CreateBody, mid?: string | null) => {
    const r = await call<{ serverId: string; jobId: string }>('POST', at(mid, '/api/servers'), b);
    return { serverId: joinId(mid, r.serverId), jobId: joinId(mid, r.jobId) };
  },
  job: (id: string) => { const [m, j] = splitId(id); return call<Job>('GET', at(m, `/api/jobs/${j}`)).then((x) => ({ ...x, id, serverId: joinId(m, x.serverId) })); },
  lanOnly: (id: string) => { const [m, j] = splitId(id); return call<void>('POST', at(m, `/api/jobs/${j}/lan-only`)); },
  servers: () => call<ServerSummary[]>('GET', '/api/servers'),
  serversOn: (mid: string) => call<ServerSummary[]>('GET', at(mid, '/api/servers')).then((l) => l.map((x) => ({ ...x, id: joinId(mid, x.id) }))),
  server: (id: string) => call<ServerSummary>('GET', serverPath(id)).then((x) => ({ ...x, id })),
  edit: (id: string, b: { name?: string; memoryMb?: number; maxPlayers?: number }) => call<ServerSummary>('PUT', serverPath(id), b),
  remove: (id: string) => call<void>('DELETE', serverPath(id)),
  action: (id: string, a: 'start' | 'stop' | 'restart') => call<ServerSummary>('POST', `${serverPath(id)}/${a}`),
  whitelist: (id: string) => call<string[]>('GET', `${serverPath(id)}/whitelist`),
  allow: (id: string, name: string) => call<{ name: string }>('POST', `${serverPath(id)}/whitelist`, { name }),
  disallow: (id: string, name: string) => call<void>('DELETE', `${serverPath(id)}/whitelist/${encodeURIComponent(name)}`),
  /** Any host route (the dashboard uses /api/servers/{id}/agent/... for the server's agent). */
  raw: <T,>(method: 'GET' | 'POST' | 'PUT' | 'DELETE', path: string, body?: unknown) => call<T>(method, path, body),
  console: (id: string, tail = 200) => call<string[]>('GET', `${serverPath(id)}/console?tail=${tail}`),
  // other computers
  machines: () => call<Machine[]>('GET', '/api/machines'),
  pair: (code: string, address?: string) => call<{ id: string; name: string; address: string; os: string }>('POST', '/api/machines/pair', { code, address: address || null }),
  sshInstall: (b: { host: string; user: string; password?: string }) => call<SshJob>('POST', '/api/machines/ssh-install', b),
  sshJob: (id: string) => call<SshJob>('GET', `/api/machines/ssh-install/${id}`),
  forget: (mid: string) => call<void>('DELETE', `/api/machines/${mid}`),
  pairOpen: () => call<PairStatus>('POST', '/api/pair/open'),
  pairStatus: () => call<PairStatus>('GET', '/api/pair/status'),
  pairClose: () => call<void>('POST', '/api/pair/close'),
  // more ways to make a server
  versions: (mid?: string | null) => call<string[]>('GET', at(mid, '/api/versions')),
  scan: (path: string, mid?: string | null) => call<ImportScan>('GET', at(mid, `/api/import/scan?path=${encodeURIComponent(path)}`)),
  importFrom: async (b: { path: string; name: string; icon: string; ownerName: string; skipConnect?: boolean }, mid?: string | null) => {
    const r = await call<{ serverId: string; jobId: string }>('POST', at(mid, '/api/servers/import'), b);
    return { serverId: joinId(mid, r.serverId), jobId: joinId(mid, r.jobId) };
  },
  /** Free public address (playit.gg) for a server set up for the home network only. */
  makePublic: async (id: string) => { const [m] = splitId(id); const r = await call<{ jobId: string }>('POST', `${serverPath(id)}/public`); return joinId(m, r.jobId); },
  /** Server resource pack: the file goes through the host (base64) to the server's agent. */
  uploadPack: (id: string, name: string, data: string) => call<unknown>('POST', `${serverPath(id)}/resource-pack`, { name, data }),
  /** Files tab: upload / download as base64 (the app's bridge carries text). */
  uploadFile: (id: string, dir: string, name: string, data: string) => call<{ path: string }>('POST', `${serverPath(id)}/files/upload`, { dir, name, data }),
  fetchFile: (id: string, path: string) => call<{ name: string; data: string }>('GET', `${serverPath(id)}/files/fetch?path=${encodeURIComponent(path)}`),
  /** Bedrock players (Geyser + Floodgate). */
  bedrock: (id: string) => call<Bedrock>('GET', `${serverPath(id)}/bedrock`),
  setBedrock: (id: string, enabled: boolean) => call<Bedrock>('POST', `${serverPath(id)}/bedrock`, { enabled }),
  allowBedrock: (id: string, name: string) => call<{ name: string }>('POST', `${serverPath(id)}/bedrock/allow`, { name }),
  /** Host for friends: this PC's switch, limits, link and requests (owner side). */
  hosting: () => call<Hosting>('GET', '/api/hosting'),
  setHosting: (b: { enabled?: boolean; maxSize?: string; perFriend?: number; reserveMb?: number; name?: string }) => call<Hosting>('PUT', '/api/hosting', b),
  newHostLink: () => call<Hosting>('POST', '/api/hosting/link'),
  hostingPublic: () => call<Hosting['public']>('POST', '/api/hosting/public'),
  approve: (id: string, size?: string) => call<Hosting>('POST', `/api/hosting/requests/${id}/approve`, { size: size ?? null, reason: null }),
  decline: (id: string, reason?: string) => call<Hosting>('POST', `/api/hosting/requests/${id}/decline`, { size: null, reason: reason ?? null }),
  /** Asking a friend's computer for a server (friend side). */
  asks: () => call<Ask[]>('GET', '/api/asking'),
  lookHost: (link: string) => call<HostInfo>('POST', '/api/asking/look', { link }),
  ask: (b: { link: string; ownerName: string; name: string; icon: string; size: string; minecraft?: string; message?: string }) => call<Ask>('POST', '/api/asking', b),
  cancelAsk: (id: string) => call<void>('DELETE', `/api/asking/${id}`),
  /** Minecraft's server list ping (for friends' servers). */
  ping: (address: string) => call<Ping>('GET', `/api/ping?address=${encodeURIComponent(address)}`),
};

export interface CreateBody { name: string; icon: string; size: string; ownerName: string; minecraft?: string; seed?: string; gameMode?: string; difficulty?: string; hardcore?: boolean; speedMods?: boolean }
export interface ImportScan { kind: 'server' | 'world' | 'none'; minecraft?: string | null; loader: string; levelName: string; mods: number; sizeMb: number; problem?: string | null; notes: string[] }
export interface Ping { online: boolean; address: string; motd?: string | null; version?: string | null; players: number; max: number; sample: string[]; ms: number; icon?: string | null; error?: string }

/** Folder picker and single-player worlds on this PC (from the desktop app, which knows the signed-in user's folders). */
export const pickFolder = () => invoke<string | null>('pick_folder');
export interface LocalWorld { path: string; name: string; launcher: string; modified: number }
export const localWorlds = () => invoke<LocalWorld[]>('local_worlds');

/** Servers you play on (friends' servers), kept on this device. */
export interface Joined { address: string; name: string; added: number }
export const joined = {
  get: (): Joined[] => { try { return JSON.parse(localStorage.getItem('mcm-joined') ?? '[]'); } catch { return []; } },
  set: (l: Joined[]) => localStorage.setItem('mcm-joined', JSON.stringify(l)),
};

export interface Profile { id: string; name: string; skin?: string | null; slim?: boolean }
export const mcProfile = (name: string) => invoke<Profile>('mc_profile', { name });
export const msConfigured = () => invoke<boolean>('ms_configured');
export const msSignIn = () => invoke<{ email: string; name?: string; sub: string }>('ms_sign_in');
export const open = (url: string) => openUrl(url);

/** The face (8×8 + hat layer) cut out of a Minecraft skin, as a PNG data URL. */
export function faceFromSkin(skin: string): Promise<string> {
  return new Promise((resolve, reject) => {
    const img = new Image();
    img.onload = () => {
      const c = document.createElement('canvas'); c.width = c.height = 8;
      const g = c.getContext('2d')!;
      g.imageSmoothingEnabled = false;
      g.drawImage(img, 8, 8, 8, 8, 0, 0, 8, 8);
      g.drawImage(img, 40, 8, 8, 8, 0, 0, 8, 8);
      resolve(c.toDataURL());
    };
    img.onerror = reject;
    img.src = skin;
  });
}

/** Who is using this app (kept on this device). */
export interface Me { email?: string; msName?: string; mcName?: string; uuid?: string; face?: string; skin?: string; slim?: boolean }
export const me = {
  get: (): Me => { try { return JSON.parse(localStorage.getItem('mcm-me') ?? '{}'); } catch { return {}; } },
  set: (m: Me) => localStorage.setItem('mcm-me', JSON.stringify(m)),
};

export type Bedrock = { available: boolean; enabled: boolean; minecraft: string; port: number | null; lanAddress: string | null; publicAddress: string | null };

export type SshJob = {
  id: string; host: string; finished: boolean; error?: string | null; help?: string | null; warning?: string | null;
  machineId?: string | null; name?: string | null; os?: string | null;
  steps: { id: string; label: string; state: 'todo' | 'now' | 'done' | 'failed'; detail?: string | null }[];
};

export type HostRequest = { id: string; fromName: string; ownerName: string; name: string; icon: string; size: string; sizeMb: number; minecraft?: string | null; message?: string | null; created: string; state: 'waiting' | 'approved' | 'declined' | 'cancelled'; reason?: string | null; serverId?: string | null; decided?: string | null };
export type Hosting = {
  enabled: boolean; maxSize: string; perFriend: number; reserveMb: number; link: string | null; name: string;
  memory: { totalMb: number; mineMb: number; friendsMb: number; roomMb: number };
  public: { state: 'off' | 'needs-setup' | 'approve' | 'working' | 'ready' | 'error'; address?: string | null; approveUrl?: string | null; error?: string | null };
  requests: HostRequest[];
  friends: { id: string; name: string; icon: string; ownerName: string; hostedForName?: string | null; memoryMb: number }[];
};
export type HostInfo = { machineId: string; name: string; address: string; fromAnywhere?: boolean; viaPublic?: boolean; maxSize: string; perFriend: number; sizes: { id: string; mb: number; allowed: boolean; fits: boolean }[] };
export type Ask = { id: string; hostName: string; hostId: string; name: string; icon: string; size: string; state: 'waiting' | 'approved' | 'declined'; reason?: string | null; serverId?: string | null; ready: boolean; created: string; unreachable: boolean };
