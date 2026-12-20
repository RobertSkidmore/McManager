/* One player, from the server's own records (desktop app). Opens from player names anywhere in the dashboard. */
import { Button, Input, toast } from '@heroui/react';
import { Ban, Copy, DoorOpen, Home, Send, Shield, UserMinus, UserPlus } from 'lucide-react';
import { useEffect, useState } from 'react';
import { Head } from '../components/art';
import { KV, Side, cx } from '../components/ui';
import { servers } from '../data/mock';
import { useNav } from '../lib/router';
import { RoleChip } from '../screens/server2';
import { host } from './api';
import { agent, raw, refreshNow } from './live';
import { Confirm } from './RealTabs';

type J = Record<string, any>;
const DIM: Record<string, string> = { 'minecraft:overworld': 'Overworld', 'minecraft:the_nether': 'The Nether', 'minecraft:the_end': 'The End' };
const when = (t?: string | null) => (t ? new Date(t).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' }) : '—');
const hrs = (h: number) => (h >= 1 ? `${h.toFixed(h >= 10 ? 0 : 1)} h` : h > 0 ? `${Math.round(h * 60)} min` : '—');

export function RealPlayerSheet() {
  const { route, go, closeDialog } = useNav();
  const name = route.q.get('dx') ?? '';
  // The server in view, or the first one that knows this player.
  const inView = route.path[0] === 's' ? route.path[1] : undefined;
  const sid = inView ?? servers.find((x) => (raw[x.id]?.players?.players ?? []).some((p: J) => p.name === name))?.id ?? servers[0]?.id;
  const s = servers.find((x) => x.id === sid);
  const [p, setP] = useState<J | undefined>((raw[sid]?.players?.players ?? []).find((x: J) => x.name === name));
  const [ask, setAsk] = useState<'ban' | 'whitelist-remove' | null>(null);
  const [d, setD] = useState<J | null>(null);
  const [msg, setMsg] = useState('');
  const load = () => agent<J>(sid, 'GET', 'players').then((d) => setP((d?.players ?? []).find((x: J) => x.name === name))).catch(() => {});
  useEffect(() => { load(); setD(null); agent<J>(sid, 'GET', `players/details?name=${encodeURIComponent(name)}`).then(setD).catch(() => {}); }, [sid, name]);
  if (!s) return null;
  const owner = name === raw[sid]?.summary?.ownerName;
  const role = owner ? 'owner' : p?.opLevel >= 1 ? 'admin' : 'player';
  const running = s.state === 'running';
  const run = async (action: string, done: string, arg?: string) => {
    try {
      const r = await agent<J>(sid, 'POST', 'players/action', { action, name, arg });
      if (r && r.ok === false) throw new Error(r.error);
      toast.success(done); load(); refreshNow();
    } catch (e) { toast.danger('That didn’t work', { description: String(e).replace(/^Error: /, '') }); }
  };
  return (
    <Side title={name} width="w-[480px]"
      header={
        <div className="flex items-center gap-4 pr-8">
          <Head name={name} size={52} ring />
          <div className="min-w-0 flex-1">
            <h2 className="text-lg font-semibold truncate">{name}</h2>
            <div className="flex items-center gap-2 mt-1 text-sm text-muted flex-wrap">
              {p && <RoleChip role={role} />}<span>{s.name}</span><span aria-hidden>·</span>
              <span className="inline-flex items-center gap-1.5"><span className={cx('size-2 rounded-full', p?.online ? 'bg-success' : 'border border-muted')} aria-hidden />{p?.online ? 'Playing now' : p?.lastSeen ? `Last seen ${when(p.lastSeen)}` : 'Hasn’t joined yet'}</span>
            </div>
          </div>
        </div>
      }
      footer={!owner && p ? (
        <div className="flex flex-wrap gap-2 w-full">
          {p.online && <Button size="sm" variant="secondary" isDisabled={!running} onPress={() => run('kick', `${name} was kicked`)}><DoorOpen className="size-4" /> Kick</Button>}
          {p.opLevel > 0
            ? <Button size="sm" variant="secondary" isDisabled={!running} onPress={() => run('deop', `${name} is now a player`)}><Shield className="size-4" /> Make player</Button>
            : <Button size="sm" variant="secondary" isDisabled={!running} onPress={() => run('op', `${name} is now an admin`)}><Shield className="size-4" /> Make admin</Button>}
          {p.banned
            ? <Button size="sm" variant="secondary" isDisabled={!running} onPress={() => run('pardon', `${name} was unbanned`)}>Unban</Button>
            : <Button size="sm" variant="danger-soft" isDisabled={!running} onPress={() => setAsk('ban')}><Ban className="size-4" /> Ban…</Button>}
          {p.whitelisted && <Button size="sm" variant="danger-soft" isDisabled={!running} onPress={() => setAsk('whitelist-remove')}><UserMinus className="size-4" /> Remove…</Button>}
          {!running && <p className="w-full text-xs text-muted">Start the server to change this</p>}
        </div>
      ) : undefined}>
      {!p ? <div className="space-y-3">
        <p className="text-sm text-muted">{name} has never joined {s.name}</p>
        <div className="flex flex-wrap gap-2">
          <Button size="sm" variant="primary" onPress={async () => { try { await host.allow(sid, name); toast.success(`${name} can join now`); load(); refreshNow(); } catch (e) { toast.danger('That didn’t work', { description: String(e).replace(/^Error: /, '') }); } }}><UserPlus className="size-4" /> Let them join</Button>
          <Button size="sm" variant="danger-soft" isDisabled={!running} onPress={() => setAsk('ban')}><Ban className="size-4" /> Ban…</Button>
        </div>
        {!running && <p className="text-xs text-muted">Start the server to ban someone</p>}
      </div> : <>
        <div className="grid grid-cols-2 gap-3 mb-4">
          {[['Time played', hrs(p.playtimeHours ?? 0)], ['Times joined', String(p.sessions ?? 0)], ['First joined', when(p.firstSeen)], ['Last seen', p.online ? 'Now' : when(p.lastSeen)]].map(([k, v]) => (
            <div key={k} className="rounded-xl bg-default/50 px-4 py-3"><div className="text-xs text-muted">{k}</div><div className="font-semibold mt-0.5 tabular-nums">{v}</div></div>
          ))}
        </div>
        {d && (d.position || d.health != null || d.xpLevel != null) && (
          <div className="rounded-xl border border-border px-4 py-3 mb-4">
            <div className="flex items-center gap-2"><div className="text-sm font-semibold flex-1">{p.online ? 'Right now' : 'Where they left off'}</div>{d.dataSavedAt && !p.online && <span className="text-xs text-muted">as of {when(d.dataSavedAt)}</span>}</div>
{d.position &&             <div className="text-sm mt-1"><span className="text-muted">{DIM[d.dimension ?? 'minecraft:overworld'] ?? String(d.dimension).replace(/^.*:/, '')}</span> · <span className="font-mono tabular-nums">{d.position.map((n: number) => Math.round(n)).join(' ')}</span>
              <button className="ml-2 align-middle text-muted hover:text-foreground" aria-label="Copy a teleport command" onClick={() => navigator.clipboard.writeText(`/tp @s ${d.position.map((n: number) => Math.round(n)).join(' ')}`).then(() => toast.success('Teleport command copied'))}><Copy className="size-3.5 inline" /></button></div>}
            <div className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted mt-2">
              {d.health != null && <span>Health {Math.round(d.health) / 2} ♥</span>}{d.foodLevel != null && <span>Food {d.foodLevel}/20</span>}{d.xpLevel != null && <span>Level {d.xpLevel}</span>}{d.gameMode && <span className="capitalize">{d.gameMode}</span>}
            </div>
          </div>
        )}
        {p.online && running && (
          <form className="flex gap-2 mb-4" onSubmit={(e) => { e.preventDefault(); if (msg.trim()) { run('msg', `Sent to ${name}`, msg.trim()); setMsg(''); } }}>
            <Input aria-label={`Message ${name}`} className="flex-1" placeholder={`Message ${name}`} value={msg} onChange={(e) => setMsg(e.target.value)} />
            <Button type="submit" size="sm" variant="secondary" isDisabled={!msg.trim()}><Send className="size-4" /> Send</Button>
            <Button size="sm" variant="ghost" onPress={() => run('tp-spawn', `${name} is back at spawn`)}><Home className="size-4" /> To spawn</Button>
          </form>
        )}
        {d?.hasStats && (
          <div className="grid grid-cols-3 gap-2 mb-4 text-center">
            {[['Deaths', d.deaths], ['Mobs killed', d.mobKills], ['Blocks mined', d.blocksMined], ['Walked', `${(d.distanceKm ?? 0).toFixed(1)} km`], ['Crafted', d.itemsCrafted], ['Advancements', d.advancements]].map(([k, v]) => (
              <div key={k as string} className="rounded-lg bg-default/40 py-2"><div className="font-semibold tabular-nums text-sm">{typeof v === 'number' ? v.toLocaleString() : v}</div><div className="text-[11px] text-muted">{k}</div></div>
            ))}
          </div>
        )}
        <KV k="Can join" v={p.banned ? `Banned${p.banReason ? `: ${p.banReason}` : ''}` : p.whitelisted || owner ? 'Yes' : 'No (not on the list)'} />
        <KV k="Commands" v={p.opLevel > 0 ? 'Yes, admin' : 'No'} />
        <KV k="Plays on" v={p.isBedrock ? 'Bedrock' : 'Java (PC)'} />
        {d?.uuid && <KV k="Player ID" v={<button className="font-mono text-xs hover:text-accent" onClick={() => navigator.clipboard.writeText(d.uuid).then(() => toast.success('Player ID copied'))}>{d.uuid}</button>} />}
        <Button className="mt-4" size="sm" variant="ghost" onPress={() => { closeDialog(); go(`/s/${sid}/activity?q=${encodeURIComponent(name)}`); }}>See their activity</Button>
      </>}
      {ask && <Confirm danger title={ask === 'ban' ? `Ban ${name}?` : `Remove ${name}?`} action={ask === 'ban' ? 'Ban' : 'Remove'}
        body={ask === 'ban' ? 'They are kicked and can’t come back until you unban them.' : 'They can’t join any more. Their builds stay in the world.'}
        onCancel={() => setAsk(null)} onConfirm={() => { const a = ask; setAsk(null); run(a, a === 'ban' ? `${name} was banned` : `${name} was removed`); }} />}
    </Side>
  );
}
