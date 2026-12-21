/* Real data for the dashboard. In the desktop app (Tauri) the screens' data arrays (src/data/mock.ts) start
   empty and are filled here from the McManager host and each server's agent, every few seconds. Every screen
   keeps its look; it just reads real values. In the browser prototype nothing here runs. */
import { useSyncExternalStore } from 'react';
import * as M from '../data/mock';
import { host, isReal, me as meStore, serverPath, type Machine } from './api';

type J = Record<string, any>; // agent JSON (shapes from McManager.Shared Dtos)

let version = 0;
const subs = new Set<() => void>();
const bump = () => { version++; subs.forEach((f) => f()); };
/** Re-render on every refresh (App root uses it, so every screen sees fresh arrays). */
export function useLive() { return useSyncExternalStore((f) => { subs.add(f); return () => subs.delete(f); }, () => version); }

/** Per-server raw agent data, for screens that need more than the mock shapes carry. */
export const raw: Record<string, { summary: J; status?: J; day?: J[]; players?: J; metrics?: J[]; activity?: J[]; mods?: J[]; backups?: J[]; worlds?: J; world?: J; notes?: J; props?: J; crashes?: J[] }> = {};
export let check: J | undefined;
let checkAt = 0;
let ready = false;
export const liveReady = () => ready;

/** Memory in use on this PC over the last day (GB), from the first server's 1-minute samples. */
export function pcMemoryDay(n = 48, machine = 'this-pc'): { data: number[]; from: number } {
  const day = Object.values(raw).filter((r) => (r.summary?.machine ?? 'this-pc') === machine).map((r) => r.day ?? []).find((d) => d.length) ?? [];
  if (!day.length) return { data: [], from: Date.now() };
  const from = new Date(day[0].t).getTime(), to = Date.now(), out: number[] = [];
  for (let i = 0; i < n; i++) {
    const a = from + ((to - from) * i) / n, b = from + ((to - from) * (i + 1)) / n;
    const xs = day.filter((m) => { const t = new Date(m.t).getTime(); return t >= a && t < b && m.sysMemUsedMb; });
    out.push(xs.length ? xs.reduce((t, m) => t + m.sysMemUsedMb, 0) / xs.length / 1024 : out.at(-1) ?? 0);
  }
  return { data: out.map((v) => +v.toFixed(1)), from };
}

/** Call an agent route for one server through the host (e.g. agent('maple', 'GET', 'players')). */
export function agent<T = any>(id: string, method: 'GET' | 'POST' | 'PUT' | 'DELETE', path: string, body?: unknown) {
  return host.raw<T>(method, `${serverPath(id)}/agent/${path}`, body);
}

const ago = (iso?: string | null) => {
  if (!iso) return '—';
  const s = (Date.now() - new Date(iso).getTime()) / 1000;
  if (s < 60) return 'Just now';
  if (s < 3600) return `${Math.round(s / 60)} min ago`;
  if (s < 86400) return `${Math.round(s / 3600)} h ago`;
  if (s < 172800) return 'Yesterday';
  return new Date(iso).toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
};
const upFor = (sec: number) => { const h = Math.floor(sec / 3600); return h >= 48 ? `${Math.floor(h / 24)} days` : h >= 1 ? `${h} h ${Math.floor((sec % 3600) / 60)} min` : `${Math.floor(sec / 60)} min`; };
const dur = (iso?: string | null) => {
  if (!iso) return undefined;
  const m = Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 60000));
  if (m < 60) return `${m} min`;
  if (m < 1440) return `${Math.floor(m / 60)} h ${m % 60} min`;
  return `${Math.floor(m / 1440)} days`;
};
const day = (iso?: string | null) => (iso ? new Date(iso).toLocaleDateString(undefined, { month: 'short', day: 'numeric' }) : '—');
function hue(name: string) { let h = 0; for (const c of name) h = (h * 31 + c.charCodeAt(0)) >>> 0; return ['#f7a400', '#d75f27', '#4291a9', '#7851b4', '#ee864a', '#6ea93c', '#c0577a'][h % 7]; }
const STATE: Record<string, M.ServerState> = { running: 'running', paused: 'running', starting: 'starting', stopping: 'stopped', stopped: 'stopped', crashed: 'crashed', unknown: 'unknown' };
const KIND: Record<string, string> = { backup: 'backup', server: 'restart', player: 'member', update: 'update', crash: 'restart', world: 'member', mod: 'update' };

function replace<T>(arr: T[], items: T[]) { arr.splice(0, arr.length, ...items); }

/** Paired computers (refreshed every 15 s; each check has a short timeout). */
export let remotes: Machine[] = [];
let remotesAt = 0;

/** SH-STATUS: when the background service last answered, or why it didn't. */
export const conn: { ok: boolean; at: number; why?: string } = { ok: false, at: 0 };

async function refresh() {
  const local = await host.servers().catch((e) => { conn.ok = false; conn.why = String(e).replace(/^Error: /, ''); return null; });
  if (!local) return;
  conn.ok = true; conn.at = Date.now(); conn.why = undefined;
  if (Date.now() - remotesAt > 15000) { remotesAt = Date.now(); remotes = await host.machines().catch(() => remotes); }
  const away = await Promise.all(remotes.filter((m) => m.online).map((m) => host.serversOn(m.id).then((l) => l.map((x) => ({ ...x, machine: m.id }))).catch(() => [] as J[])));
  const list: J[] = [...local.map((x) => ({ ...x, machine: 'this-pc' })), ...away.flat()];
  if (!check) { check = await host.check().catch(() => undefined); checkAt = Date.now(); }
  const mine = meStore.get();
  Object.assign(M.personas.owner, { name: mine.msName?.split(' ')[0] || mine.mcName || 'You', java: mine.mcName || 'You', bedrock: '', email: mine.email || '' });

  const ready = list.filter((s: J) => s.ready);
  const dayDue = Date.now() - lastDay > 30000;
  if (dayDue) lastDay = Date.now();
  await Promise.all(ready.map(async (s: J) => {
    const r = (raw[s.id] ??= { summary: s }); r.summary = s; r.status = s.status;
    if (dayDue || !r.day) r.day = await agent(s.id, 'GET', 'metrics?minutes=1440').catch(() => r.day);
    const get = (p: string) => agent(s.id, 'GET', p).catch(() => undefined);
    const crashy = (s.status?.crashesLast24h ?? 0) > 0 || /crash/i.test(String(s.status?.state ?? s.state));
    const [players, metrics, activity, mods, backups, notes, crashes] = await Promise.all([get('players'), get('metrics'), get('activity'), get('mods'), get('backups'), get('notifications'), crashy ? get('crashes') : Promise.resolve(undefined)]);
    Object.assign(r, { players, metrics, activity, mods, backups, notes, crashes });
  }));
  for (const id of Object.keys(raw)) if (!ready.some((s: J) => s.id === id)) delete raw[id];

  // ---- this PC
  const last = (id: string) => raw[id]?.metrics?.at(-1);
  const anyM = ready.filter((s: J) => s.machine === 'this-pc').map((s: J) => last(s.id)).find(Boolean);
  const remoteRows = remotes.map((m): M.Machine => {
    const mm = ready.filter((s: J) => s.machine === m.id).map((s: J) => last(s.id)).find(Boolean);
    const c: J = m.check ?? {};
    return {
      id: m.id, name: m.name, kind: /windows/i.test(m.os || c.os || '') ? 'windows' : 'linux', os: m.os || c.os || '', online: m.online, mine: !m.friend,
      cpu: Math.round(mm?.sysCpu ?? 0), memUsed: +((mm?.sysMemUsedMb ?? (c.memoryTotalMb && c.memoryFreeMb ? c.memoryTotalMb - c.memoryFreeMb : 0)) / 1024).toFixed(1), memTotal: Math.round((c.memoryTotalMb ?? 0) / 1024),
      diskUsed: c.diskTotalMb > 0 ? Math.round((c.diskTotalMb - c.diskFreeMb) / 1024) : 0, diskTotal: Math.round(((c.diskTotalMb > 0 ? c.diskTotalMb : c.diskFreeMb) ?? 0) / 1024),
      uptime: c.uptimeSec ? upFor(c.uptimeSec) : '—', owner: m.friend ? m.name : M.personas.owner.name, version: ready.find((s: J) => s.machine === m.id)?.status?.agentVersion ?? '', lastSeen: m.online ? undefined : 'a while ago', address: m.address,
    } as M.Machine;
  });
  replace(M.machines, [...[{
    id: 'this-pc', name: 'This PC', kind: /windows/i.test(check?.os ?? '') ? 'windows' : 'linux', os: check?.os ?? '', online: true, mine: true,
    cpu: Math.round(anyM?.sysCpu ?? 0), memUsed: +((anyM?.sysMemUsedMb ?? 0) / 1024).toFixed(1), memTotal: Math.round((check?.memoryTotalMb ?? anyM?.sysMemTotalMb ?? 0) / 1024),
    diskUsed: check?.diskTotalMb > 0 ? Math.round((check!.diskTotalMb - check!.diskFreeMb) / 1024) : 0, diskTotal: Math.round(((check?.diskTotalMb > 0 ? check!.diskTotalMb : check?.diskFreeMb) ?? 0) / 1024),
    uptime: check?.uptimeSec ? upFor(check.uptimeSec + (Date.now() - checkAt) / 1000) : '—', owner: M.personas.owner.name, version: ready[0]?.status?.agentVersion ?? '',
  } as M.Machine], ...remoteRows]);

  // ---- servers
  replace(M.servers, ready.map((s: J): M.Server => {
    const st = s.status ?? {};
    const pl: J[] = raw[s.id]?.players?.players ?? [];
    const mspt = st.mspt as number | undefined;
    return {
      id: s.id, name: s.name, icon: s.icon, machine: s.machine, type: 'Fabric', version: st.mcVersion || s.minecraft,
      state: STATE[s.state] ?? 'unknown', players: (st.onlinePlayers ?? []).length, max: st.maxPlayers || s.maxPlayers,
      address: s.address ?? s.lanAddress, myRole: 'owner', owner: s.hostedForFriend ? s.ownerName : M.personas.owner.name, uptime: dur(st.startedAt),
      speed: mspt == null || mspt < 40 ? 'Smooth' : mspt < 50 ? 'Slow' : 'Struggling', memGb: Math.round(s.memoryMb / 1024),
      bedrock: false, members: pl.filter((p) => p.whitelisted).length, connection: s.address ? 'playit' : 'lan',
    };
  }));

  // ---- players (one row per person, across servers)
  const byName = new Map<string, M.Player>();
  for (const s of ready) {
    for (const p of (raw[s.id]?.players?.players ?? []) as J[]) {
      if (!p.whitelisted && !p.online && !(p.opLevel > 0)) continue;
      const owner = p.name === s.ownerName || p.name === mine.mcName;
      const role: M.Player['role'] = owner ? 'owner' : p.opLevel >= 3 ? 'admin' : p.opLevel >= 2 ? 'moderator' : 'player';
      const prev = byName.get(p.name);
      const row: M.Player = prev ?? {
        name: p.name, role, online: false, servers: [], playtime: '0 h', lastSeen: '—', joinedVia: owner ? 'Created the server' : 'Added by name',
        edition: p.isBedrock ? 'Bedrock' : 'Java', color: hue(p.name), deaths: 0, distanceKm: 0, firstJoined: day(p.firstSeen),
      };
      row.servers.push(s.id);
      if (p.online) { row.online = true; row.server = s.id; row.lastSeen = 'Now'; }
      else if (row.lastSeen !== 'Now' && p.lastSeen) row.lastSeen = ago(p.lastSeen);
      row.playtime = `${Math.round((parseFloat(row.playtime) || 0) + (p.playtimeHours ?? 0))} h`;
      byName.set(p.name, row);
    }
  }
  replace(M.players, [...byName.values()].sort((a, b) => Number(b.online) - Number(a.online) || (a.role === 'owner' ? -1 : 1)));

  // ---- activity (per server and across servers)
  const acts = ready.flatMap((s: J) => ((raw[s.id]?.activity ?? []) as J[]).map((a): J => ({ ...a, server: s.id })))
    .sort((a, b) => +new Date(b.at) - +new Date(a.at));
  const nameOf = (id: string) => list.find((x: J) => x.id === id)?.name ?? id;
  const rows = acts.flatMap((a: J) => { const w = sentence(a, nameOf(a.server)); return w ? [{ t: ago(a.at), who: w.who, text: w.text, kind: KIND[a.kind] ?? 'member', server: a.server }] : []; })
    // the same thing twice in a row (several starts while testing) reads as noise
    .filter((r, i, all) => i === 0 || r.text !== all[i - 1].text || r.who !== all[i - 1].who);
  replace(M.activity, rows.slice(0, 40));
  replace(M.lately, rows.slice(0, 8));

  // ---- notifications
  const notes = ready.flatMap((s: J) => ((raw[s.id]?.notes?.items ?? []) as J[]).map((n) => ({
    id: `${s.id}-${n.id}`, kind: n.kind ?? 'host', server: s.id, title: n.title, body: n.message ?? n.body ?? n.detail ?? '', t: ago(n.at ?? n.time), at: n.at ?? n.time, unread: !n.read,
  })));
  replace(M.notifications as any[], notes);
  popNew(notes, nameOf);

  // ---- mods and backups (of the server being looked at, else the first)
  const focus = (location.hash.match(/#\/s\/([^/?]+)/)?.[1]) ?? ready[0]?.id;
  const f = focus ? raw[focus] : undefined;
  replace(M.mods as any[], ((f?.mods ?? []) as J[]).map((m) => ({ name: m.name, v: m.version, side: 'Server', color: hue(m.name), enabled: m.enabled, fileName: m.fileName })));
  replace(M.backups as any[], ((f?.backups ?? []) as J[]).map((b) => ({
    t: new Date(b.createdAt).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' }),
    size: `${(b.sizeBytes / 1073741824 >= 1 ? (b.sizeBytes / 1073741824).toFixed(1) + ' GB' : Math.max(1, Math.round(b.sizeBytes / 1048576)) + ' MB')}`,
    kind: b.kind === 'auto' ? 'Automatic' : b.kind === 'manual' ? 'Manual' : 'Before update', copied: '—', file: b.name,
  })));
  replace(M.invites as any[], []);
}

let lastDay = 0;

/** One plain sentence for an agent activity entry (player actions come in as "ban Notch"). */
const PLAYER_ACT: Record<string, string> = { 'whitelist-add': 'let {n} join', 'whitelist-remove': 'removed {n}', op: 'made {n} an admin', deop: 'made {n} a player', ban: 'banned {n}', pardon: 'unbanned {n}', kick: 'kicked {n}', gamemode: 'changed {n}’s game mode' };
export function friendly(a: J) {
  if (a.kind === 'player') {
    const [act, n] = String(a.title).split(' ');
    if (PLAYER_ACT[act]) return PLAYER_ACT[act].replace('{n}', n ?? '');
  }
  const detail = a.detail && a.detail.length < 60 && !/\.(tar\.gz|jar)$/.test(a.detail) ? ` (${a.detail})` : '';
  return lower(a.title) + detail;
}

const BY: Record<string, string> = { app: '', schedule: ' for the daily restart', update: ' for an update', restore: ' for a restore', crash: ' after a crash', watchdog: ' after it stopped responding' };
const BACKUP: Record<string, string> = { auto: 'Backed up', manual: 'Backed up', 'pre-restore': 'Backed up before a restore', 'pre-update': 'Backed up before an update', 'pre-switch': 'Backed up before switching worlds' };
/** Who did it and what happened, in plain words, for activity lists. Null hides routine noise. */
export function sentence(a: J, server: string): { who: string; text: string } | null {
  const t = String(a.title ?? ''), d = String(a.detail ?? '');
  let m: RegExpMatchArray | null;
  if (/^Manager agent .* started$/.test(t)) return null;
  if ((m = t.match(/^(\w{3,16}) joined$/))) return { who: m[1], text: `joined ${server}` };
  if ((m = t.match(/^(\w{3,16}) left( after (.+))?$/))) return { who: m[1], text: m[3] ? `left after ${m[3]}` : 'left' };
  if (a.kind === 'player') return { who: 'You', text: friendly(a) };
  if (/^Server online/.test(t)) return { who: server, text: 'is up' };
  if ((m = t.match(/^Server (starting|restarting|stopped) \((\w+)\)$/))) return { who: server, text: `${m[1] === 'stopped' ? 'stopped' : m[1] === 'starting' ? 'is starting' : 'is restarting'}${BY[m[2]] ?? ''}` };
  if (t === 'Server crashed') return { who: server, text: 'crashed' };
  if ((m = t.match(/^Backup created \(([\w-]+)\)$/))) return { who: server, text: (BACKUP[m[1]] ?? 'Backed up').replace(/^B/, 'b') };
  if ((m = t.match(/^Backup failed/))) return { who: server, text: 'couldn’t be backed up' };
  if (t === 'Backup deleted') return { who: 'You', text: `deleted a backup of ${server}` };
  if (t === 'World restored from backup') return { who: server, text: 'was restored from a backup' };
  if (t === 'server.properties changed') return { who: 'You', text: `changed settings on ${server}` };
  if ((m = t.match(/^Game rule (\w+) set to (\S+)$/))) return { who: 'You', text: `set ${m[1].replace(/_/g, ' ').replace(/([a-z])([A-Z])/g, '$1 $2').toLowerCase()} to ${m[2]}` };
  if ((m = t.match(/^Installed (.+)$/))) return { who: 'You', text: `added ${m[1]}${d === 'Required dependency' ? ' (needed by another mod)' : ''}` };
  if ((m = t.match(/^(Enabled|Disabled) mod (.+?)(\.jar)?$/))) return { who: 'You', text: `turned ${m[1] === 'Enabled' ? 'on' : 'off'} ${m[2].replace(/[-_][\d.+]+.*$/, '')}` };
  if (/^Update ready for approval/.test(t)) return { who: server, text: 'has mod updates ready for you' };
  if ((m = t.match(/^Update (\w+)/))) return { who: server, text: `update ${m[1]}` };
  if (/^Chunky pre-generation started/.test(t)) return { who: server, text: 'started making land ahead' };
  if (/^Chunky finished/.test(t)) return { who: server, text: 'finished making land ahead' };
  if ((m = t.match(/^Switched world to '(.+)'$/))) return { who: server, text: `switched to the world ${m[1]}` };
  if (/^Sustained lag/.test(t)) return { who: server, text: 'was slow for a while' };
  return { who: server, text: lower(t) };
}

/* ---------- derived values the screens show ---------- */

const hourLabel = (h: number) => (h === 0 ? '12 am' : h < 12 ? `${h} am` : h === 12 ? '12 pm' : `${h - 12} pm`);

/** Players online per hour today (max of each hour, summed over the given servers), plus the peak. */
export function peopleToday(ids?: string[]) {
  const now = new Date();
  const start = new Date(now); start.setHours(0, 0, 0, 0);
  const hours = now.getHours() + 1;
  const data = Array(hours).fill(0) as number[];
  for (const [id, r] of Object.entries(raw)) {
    if (ids && !ids.includes(id)) continue;
    const per = Array(hours).fill(0) as number[];
    for (const m of r.day ?? []) {
      const t = new Date(m.t); if (t < start) continue;
      const h = t.getHours(); per[h] = Math.max(per[h], m.players ?? 0);
    }
    const nowPlaying = (r.status?.onlinePlayers ?? []).length;
    per[hours - 1] = Math.max(per[hours - 1], nowPlaying);
    per.forEach((v, i) => (data[i] += v));
  }
  const peak = Math.max(0, ...data);
  const at = data.lastIndexOf(peak);
  return { data, peak, peakText: peak ? `Peak ${peak} at ${hourLabel(at)}` : 'Nobody yet today' };
}

/** Newest backup across the given servers. */
export function lastBackup(ids?: string[]) {
  let best: Date | undefined;
  for (const [id, r] of Object.entries(raw)) {
    if (ids && !ids.includes(id)) continue;
    const b = r.status?.lastBackup ? new Date(r.status.lastBackup) : undefined;
    if (b && (!best || b > best)) best = b;
  }
  if (!best) return { v: 'None yet', d: 'Daily backups start tonight' };
  const today = new Date().toDateString() === best.toDateString();
  return { v: best.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' }), d: today ? 'Today, on this PC' : best.toLocaleDateString(undefined, { month: 'short', day: 'numeric' }) + ', on this PC' };
}

/** "Always on · restarts 4:00 am" from the agent's schedule. */
export function restartText(id: string) {
  const st = raw[id]?.status;
  if (!st?.nextRestart) return 'Always on';
  const t = new Date(st.nextRestart).toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
  return st.restartSkipped ? 'Always on · tonight’s restart skipped' : `Always on · restarts ${t}`;
}

/** Busiest server right now (most players, then running), for Home's spotlight. */
export function featured(): string | undefined {
  return [...M.servers].sort((a, b) => b.players - a.players || Number(b.state === 'running') - Number(a.state === 'running'))[0]?.id;
}

/** Things that need the owner, from what the agents report. */
export function needsYou() {
  const out: { t: string; s: string; a: string; server: string; kind: 'update' | 'crash' | 'disk' | 'note'; id?: string }[] = [];
  for (const s of M.servers) {
    const st = raw[s.id]?.status ?? {};
    if (st.pendingApprovalSummary) out.push({ t: st.pendingApprovalSummary, s: s.name, a: 'Review', server: s.id, kind: 'update', id: st.pendingApprovalPlanId });
    if (st.crashesLast24h > 0) out.push({ t: `${s.name} crashed ${st.crashesLast24h === 1 ? 'once' : `${st.crashesLast24h} times`} today`, s: 'McManager started it again', a: 'See why', server: s.id, kind: 'crash' });
    if (st.diskFreeGb != null && st.diskFreeGb < 5) out.push({ t: 'This PC is almost out of space', s: `${st.diskFreeGb} GB left · backups need room`, a: 'Backups', server: s.id, kind: 'disk' });
  }
  return out;
}

const lower = (t: string) => (t ? t[0].toLowerCase() + t.slice(1) : t);

let started = false;
/** Start polling (desktop app only). Resolves after the first load. */
export function startLive(): Promise<void> {
  if (!isReal || started) return Promise.resolve();
  started = true;
  // Empty the sample data right away so nothing fake shows while the first load runs.
  for (const a of [M.servers, M.machines, M.players, M.activity, M.lately, M.notifications, M.mods, M.backups, M.invites] as unknown[][]) a.length = 0;
  const tick = async () => { try { await refresh(); ready = true; bump(); } catch (e) { console.error('live refresh', e); } };
  const first = tick();
  setInterval(tick, 3000);
  return first;
}
export const refreshNow = async () => { await refresh(); bump(); };

// ---- system pop-ups (Windows notifications) for notifications that arrive while the app is open
const seenNotes = new Set<string>();
const appStart = Date.now() - 60000;
function popNew(notes: { id: string; title: string; body: string; unread: boolean; server: string; at?: string }[], nameOf: (id: string) => string) {
  const fresh = notes.filter((n) => n.unread && !seenNotes.has(n.id) && n.at && new Date(n.at).getTime() > appStart);
  for (const n of notes) seenNotes.add(n.id);
  if (!fresh.length) return;
  const one = fresh.length === 1 ? fresh[0] : null;
  const title = one ? `${nameOf(one.server)}: ${one.title}` : `${fresh.length} new notifications`;
  const body = one ? one.body : fresh.slice(0, 3).map((n) => `${nameOf(n.server)}: ${n.title}`).join('\n');
  import('@tauri-apps/plugin-notification').then(async ({ isPermissionGranted, requestPermission, sendNotification }) => {
    let ok = await isPermissionGranted();
    if (!ok) ok = (await requestPermission()) === 'granted';
    if (ok) sendNotification({ title, body });
  }).catch(() => {});
}
