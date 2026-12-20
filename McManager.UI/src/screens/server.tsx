import { Button, Disclosure, Dropdown, Input, Label, SearchField, Skeleton, Table, Tabs, toast } from '@heroui/react';
import { useEffect, useState, type ReactNode } from 'react';
import { Archive, Bell, ChevronDown, Copy, DoorOpen, FileText, Gauge, MoreHorizontal, Pause, Play, Power, RotateCcw, Send, Settings, Shield, UserPlus, Zap } from 'lucide-react';
import { useNav, useHref } from '../lib/router';
import { activity, machineById, players, serverById, type Role, type Server } from '../data/mock';
import { can } from '../lib/perm';
import { useMe } from '../lib/me';
import { AreaChart, Bars, Head, MapView, Meter2, PixelIcon } from '../components/art';
import { Callout, CopyField, Empty, Panel, Sel, Seg, StateChip, cx } from '../components/ui';
import { Shell } from '../components/Shell';
import { roleFor, MAP_PLAYERS, PEOPLE_TODAY } from './home';
import { isReal } from '../real/api';
import { RealFiles } from '../real/RealFiles';
import { RealTests } from '../real/RealTests';
import { agent, lastBackup, peopleToday, raw, refreshNow, restartText } from '../real/live';
import { RealMap } from '../real/RealMap';
import { RealConsole } from '../real/RealConsole';
import { RealPerformance } from '../real/RealPerformance';
import { RealActivity, RealStats } from '../real/RealTabs';
import { GoPublic } from '../real/RealPublic';
import { RoleChip } from './server2';
import { HostAsleep, Denied, ServerGone } from './states';
import { WEEK_LABELS, WEEK_DAYS, boardFor, busiestDay, fmt, ordinal, rankOf, statsOf, worldStats } from '../data/stats';
import { SHORT } from './homestats';
const worldStatsFor = (sid: string) => worldStats[sid] ?? {};

export type Tab = 'overview' | 'map' | 'stats' | 'players' | 'console' | 'world' | 'mods' | 'backups' | 'performance' | 'activity' | 'files' | 'settings';

export function tabsFor(r: Role): { id: Tab; label: string }[] {
  const t: { id: Tab; label: string }[] = [
    { id: 'overview', label: 'Overview' },
    { id: 'map', label: 'Map' },
    { id: 'stats', label: 'Stats' },
    { id: 'players', label: r === 'player' ? 'Members' : 'Players' },
  ];
  if (can(r, 'console.read')) t.push({ id: 'console', label: 'Console' });
  if (can(r, 'world.switch')) t.push({ id: 'world', label: 'World' });
  if (can(r, 'mods')) t.push({ id: 'mods', label: 'Mods' });
  if (can(r, 'backup')) t.push({ id: 'backups', label: 'Backups' });
  if (can(r, 'settings')) t.push({ id: 'performance', label: 'Performance' });
  if (can(r, 'console.read')) t.push({ id: 'activity', label: 'Activity' });
  if (isReal && can(r, 'settings')) t.push({ id: 'files', label: 'Files' });
  if (can(r, 'settings')) t.push({ id: 'settings', label: 'Settings' });
  return t;
}

export function useServer() {
  const { route, role } = useNav();
  const s = serverById(route.path[1] ?? 'maple');
  const r = roleFor(s, role);
  const st = route.q.get('state');
  const state: Server['state'] = st === 'crashed' ? 'crashed' : st === 'stopped' ? 'stopped' : st === 'asleep' ? 'unavailable' : st === 'disconnected' ? 'unknown' : s.state;
  const speed: Server['speed'] = st === 'slow' ? 'Slow' : st === 'struggling' ? 'Struggling' : s.speed;
  return { s: { ...s, state, speed, players: state === 'running' ? s.players : 0 }, r, st };
}

/** The version as each person should read it. Friends never see the loader name. */
export function versionLabel(s: Server, r: Role) {
  if (r === 'player') return `Minecraft ${s.version}${s.type !== 'Vanilla' ? ' · with mods' : ''}`;
  return `${s.type === 'Vanilla' ? 'Minecraft' : s.type} ${s.version}`;
}

function TellMe() {
  return <Button size="sm" variant="primary" onPress={() => toast('We’ll tell you when it’s up', { description: 'You’ll get a notification on this device.' })}><Bell className="size-4" /> Tell me when it’s up</Button>;
}

async function realBackup(id: string, name: string) {
  const t = toast(`Backing up ${name}…`, { description: 'Players can keep playing', timeout: 0 });
  try { await agent(id, 'POST', 'backups', {}); toast.close(t); toast.success('Backup made and checked'); refreshNow(); }
  catch (e) { toast.close(t); toast.danger('Backup failed', { description: String(e) }); }
}

function copyAddress(a: string) {
  navigator.clipboard?.writeText(a).catch(() => {});
  toast.success('Address copied', { description: a });
}

function ServerHeader() {
  const { s, r } = useServer();
  const { route, go, openDialog } = useNav();
  const tab = (route.path[2] ?? 'overview') as Tab;
  const tabs = tabsFor(r);
  // Ctrl+1…9 jumps to a tab (only on the server pages, where this header shows).
  useEffect(() => {
    const on = (e: KeyboardEvent) => {
      if (!(e.ctrlKey || e.metaKey) || e.altKey || e.shiftKey || !/^[1-9]$/.test(e.key)) return;
      const t = tabs[+e.key - 1];
      if (t) { e.preventDefault(); go(`/s/${s.id}/${t.id}`); }
    };
    window.addEventListener('keydown', on);
    return () => window.removeEventListener('keydown', on);
  }, [s.id, tabs.length, go]);
  const m = machineById(s.machine);
  const control = can(r, 'control');
  const running = s.state === 'running';
  const stopped = s.state === 'stopped' || s.state === 'crashed';
  // One blue action per screen. Players: Play. Staff: Start, only when stopped. Restart is never blue.
  return (
    <div className="mb-6">
      <div className="flex flex-col md:flex-row md:items-center gap-3 md:gap-4">
        <div className="flex items-center gap-3 md:gap-4 min-w-0 flex-1">
          <PixelIcon kind={s.icon} size={48} className="shrink-0" />
          <div className="min-w-0 flex-1">
            <div className="flex items-center gap-x-2.5 gap-y-1 flex-wrap">
              <h1 className="text-xl md:text-2xl font-semibold tracking-tight">{s.name}</h1>
              <StateChip state={s.state} />
            </div>
            <div className="flex items-center gap-x-2 gap-y-0.5 text-sm text-muted mt-1 flex-wrap">
              <span className="whitespace-nowrap">{versionLabel(s, r)}</span>
              <span aria-hidden>·</span>
              <span className="whitespace-nowrap">{`On ${m.name}`}</span>
              <span aria-hidden className="max-md:hidden">·</span>
              <button type="button" className="max-md:hidden font-mono text-[12.5px] hover:text-foreground inline-flex items-center gap-1 whitespace-nowrap" onClick={() => copyAddress(s.address)} aria-label={`Copy address ${s.address}`}>
                {s.address} <Copy className="size-3" aria-hidden />
              </button>
            </div>
          </div>
        </div>
        <div className="flex items-center gap-2">
          {(!control || !stopped) && (
            <Button variant={running && tab === 'overview' ? 'primary' : 'secondary'} className="max-md:flex-1" isDisabled={!running} onPress={() => openDialog('D-50', { dx: s.id })}><Play className="size-4" /> Play</Button>
          )}
          {control && running && (
            <Button variant="secondary" className="max-md:hidden" onPress={() => openDialog('D-70', { dx: s.id, ds: 'restart' })}><RotateCcw className="size-4" /> Restart</Button>
          )}
          {control && stopped && (
            <Button variant="primary" className="max-md:flex-1" onPress={() => openDialog(s.id === 'lab' ? 'D-72' : 'D-70', { dx: s.id, ds: 'start' })}><Power className="size-4" /> {s.state === 'crashed' ? 'Start again' : 'Start'}</Button>
          )}
          <Dropdown>
            <Button isIconOnly variant="secondary" aria-label="More actions"><MoreHorizontal className="size-4" /></Button>
            <Dropdown.Popover placement="bottom end">
              <Dropdown.Menu onAction={(k) => {
                if (k === 'invite') openDialog('D-30', { dx: s.id });
                if (k === 'copy') copyAddress(s.address);
                if (k === 'notif') go('/settings/notifications');
                if (k === 'restart') openDialog('D-70', { dx: s.id, ds: 'restart' });
                if (k === 'stop') openDialog('D-70', { dx: s.id, ds: 'stop' });
                if (k === 'leave') openDialog('D-190', { dx: s.id });
                if (k === 'settings') go(`/s/${s.id}/settings/general`);
                if (k === 'data') openDialog('D-110', { dx: 'self', ds: 'mydata' });
              }}>
                {can(r, 'invite') ? <Dropdown.Item id="invite" textValue="Invite"><UserPlus className="size-4" /><Label>Invite people</Label></Dropdown.Item> : null}
                <Dropdown.Item id="copy" textValue="Copy address"><Copy className="size-4" /><Label>Copy address</Label></Dropdown.Item>
                <Dropdown.Item id="notif" textValue="Notification settings"><Bell className="size-4" /><Label>Notification settings</Label></Dropdown.Item>
                {!isReal ? <Dropdown.Item id="data" textValue="My data"><FileText className="size-4" /><Label>My data</Label></Dropdown.Item> : null}
                {control && running ? <Dropdown.Item id="restart" textValue="Restart" className="md:hidden"><RotateCcw className="size-4" /><Label>Restart…</Label></Dropdown.Item> : null}
                {control && running ? <Dropdown.Item id="stop" textValue="Stop"><Power className="size-4" /><Label>Stop server…</Label></Dropdown.Item> : null}
                {can(r, 'settings') ? <Dropdown.Item id="settings" textValue="Settings"><Settings className="size-4" /><Label>Settings</Label></Dropdown.Item> : null}
                {r !== 'owner' ? <Dropdown.Item id="leave" textValue="Leave" variant="danger"><DoorOpen className="size-4" /><Label>Leave server…</Label></Dropdown.Item> : null}
              </Dropdown.Menu>
            </Dropdown.Popover>
          </Dropdown>
        </div>
      </div>
      <Tabs variant="secondary" selectedKey={tab} onSelectionChange={(k) => go(`/s/${s.id}/${k}`)} className="mt-5 tabs-start">
        <Tabs.ListContainer className="overflow-x-auto [scrollbar-width:none] -mx-4 px-4 md:mx-0 md:px-0">
          <Tabs.List aria-label="Server sections">
            {tabs.map((t) => (
              <Tabs.Tab key={t.id} id={t.id}>{t.label}{isReal && tabDot(s.id, t.id) && <><span className="ml-1.5 size-1.5 rounded-full bg-warning inline-block align-middle" aria-hidden /><span className="sr-only"> ({tabDot(s.id, t.id)})</span></>}<Tabs.Indicator /></Tabs.Tab>
            ))}
          </Tabs.List>
        </Tabs.ListContainer>
      </Tabs>
    </div>
  );
}

/** `cap` limits the content to 1200 px for table-only tabs. */
export function ServerPage({ children, cap = false }: { children: ReactNode; cap?: boolean }) {
  const { route } = useNav();
  const { s, r } = useServer();
  const tab = (route.path[2] ?? 'overview') as Tab;
  const allowed = tabsFor(r).some((t) => t.id === tab);
  return (
    <Shell>
      <ServerHeader />
      {s.machine === 'oracle' && r === 'player' && (
        <Callout tone="info" className="mb-4" title="Oracle Cloud runs an older McManager">Some features are off until Jordan updates it.</Callout>
      )}
      {allowed ? (cap ? <div className="max-w-[1200px]">{children}</div> : children) : <Denied tab={tab} />}
    </Shell>
  );
}

/* ---------- S-70 Overview ---------- */

const SPEED_DOT = { Smooth: 'bg-success', Slow: 'bg-warning', Struggling: 'bg-danger' } as const;
const SPEED_TEXT = {
  Smooth: 'Everything runs at full speed',
  Slow: 'A little laggy. Lots of new land is loading',
  Struggling: 'Players notice lag. Performance shows why',
} as const;

function OverviewSkeleton() {
  return (
    <div className="grid lg:grid-cols-[1fr_340px] 2xl:grid-cols-[1fr_380px] gap-6" aria-busy="true" aria-label="Loading">
      <div className="space-y-6">
        <div className="grid grid-cols-2 sm:grid-cols-3 2xl:grid-cols-4 gap-3">{[0, 1, 2, 3].map((i) => <Skeleton key={i} className={cx('h-24 rounded-2xl', i === 3 && 'hidden 2xl:block')} />)}</div>
        <Skeleton className="h-56 rounded-2xl" />
        <Skeleton className="h-44 rounded-2xl" />
      </div>
      <div className="space-y-4"><Skeleton className="h-40 rounded-2xl" /><Skeleton className="h-48 rounded-2xl" /></div>
    </div>
  );
}

export function JoinCard({ s }: { s: Server }) {
  return (
    <Panel title="How to join">
      <div className="space-y-3">
        <div><div className="text-xs text-muted mb-1">Java Edition (PC)</div><CopyField value={s.address} /></div>
        {s.bedrock && s.bedrockAddress && (
          <div>
            <div className="text-xs text-muted mb-1">Bedrock (phones, consoles, Windows)</div>
            <div className="space-y-2"><CopyField label="Address" value={s.bedrockAddress} /><CopyField label="Port" value={s.bedrockPort ?? '19132'} /></div>
          </div>
        )}
      </div>
      {isReal ? <><p className="text-xs text-muted mt-3">In Minecraft: Multiplayer → Add Server, then paste this</p>{!raw[s.id]?.summary?.address && <div className="mt-4 pt-4 border-t border-border"><p className="text-xs text-muted mb-2">This address only works on your home network</p><GoPublic id={s.id} size="sm" /></div>}</> : <p className="text-xs text-muted mt-3">Easiest on PC: press <span className="font-medium text-foreground">Play</span> and McManager sets up your game.</p>}
    </Panel>
  );
}

const SESSION: Record<string, string> = { 'Jordan_Builds': '2 h 05 min', Pi_Crafter: '1 h 12 min', MossyMiner: '48 min', Steve_K: '1 h 30 min', LunaBlocks: '20 min' };

export function OverviewScreen() {
  const { s, r, st } = useServer();
  const me = useMe();
  const { openDialog, route, go } = useNav();
  const href = useHref();
  const online = players.filter((p) => p.online && p.server === s.id);
  const staff = can(r, 'console.read');
  const control = can(r, 'control');
  const running = s.state === 'running';
  const m = machineById(s.machine);
  const feed0 = activity.filter((a) => a.server === s.id);
  const feed = s.state === 'stopped' && !isReal ? [{ who: 'Pi_Crafter', text: 'stopped the server', t: '5:15 pm' }, ...feed0] : feed0;
  const rs = isReal ? raw[s.id]?.status : undefined;
  const crash = isReal ? raw[s.id]?.crashes?.[0] : undefined;
  const since = (name: string) => {
    if (!isReal) return SESSION[name] ?? '25 min';
    const at = (raw[s.id]?.players?.players ?? []).find((x: any) => x.name === name)?.sessionStart;
    if (!at) return 'just now';
    const m = Math.max(0, Math.round((Date.now() - new Date(at).getTime()) / 60000));
    return m < 60 ? `${m} min` : `${Math.floor(m / 60)} h ${String(m % 60).padStart(2, '0')} min`;
  };

  if (st === 'removed' || st === 'banned' || st === 'deleted') return <ServerGone s={s} k={st} />;
  if (s.state === 'unavailable') {
    return <ServerPage><HostAsleep owner={s.owner} machine={m.name} hours={s.usualHours ?? m.usualHours} server={s.name} lastSeen={m.lastSeen} /></ServerPage>;
  }
  if (route.q.get('v') === 'loading') return <ServerPage><OverviewSkeleton /></ServerPage>;

  return (
    <ServerPage>
      {s.state === 'crashed' && (
        isReal ? (
          <Callout tone="danger" className="mb-6" title={`${s.name} stopped unexpectedly${crash ? ` at ${new Date(crash.modified).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })}` : ''}`}
            action={<div className="flex gap-2">{crash && <Button size="sm" variant="secondary" onPress={() => openDialog('D-71', { dx: s.id, df: crash.name })}>View crash report</Button>}<Button size="sm" variant="primary" onPress={() => openDialog('D-70', { dx: s.id, ds: 'start' })}>Start</Button></div>}>
            {crash?.summary ? `${String(crash.summary).split(' | ')[0].replace(/^Description: /, '')}. Starting again usually works. If it keeps happening, check Mods for a recent change or add memory in Settings › General.` : 'Starting again usually works. If it keeps happening, look at the Console for the last lines before it stopped.'}
          </Callout>
        ) : (
        <Callout tone="danger" className="mb-6" title={`${s.name} crashed at 8:14 pm`}
          action={control ? <Button size="sm" variant="secondary" onPress={() => openDialog('D-71', { dx: s.id, ds: 'crash' })}>View crash report</Button> : <TellMe />}>
          {control ? 'Ran out of memory loading new land. Starting again usually works. If it keeps happening, add memory in Settings › General.' : 'Ran out of memory loading new land. Jordan or an admin can start it again.'}
        </Callout>)
      )}
      {isReal && raw[s.id]?.status?.chunky?.running && (() => {
        const c = raw[s.id]!.status!.chunky;
        return (
          <Callout tone="info" className="mb-6" title={`Making land ahead of time${c.percent != null ? ` · ${Number(c.percent).toFixed(1)}%` : ''}`}
            action={control ? <Button size="sm" variant="secondary" onPress={async () => { await agent(s.id, 'POST', 'world/chunky', { action: 'cancel', world: c.world ?? 'minecraft:overworld' }).catch(() => {}); toast('Stopped making land'); refreshNow(); }}>Stop</Button> : undefined}>
            {c.eta ? `About ${etaWords(c.eta)} left. ` : ''}Players can keep playing; exploring that area will be smoother afterwards.
          </Callout>
        );
      })()}
      {s.state === 'stopped' && (
        <Callout tone="info" className="mb-6" title="The server is stopped" action={control ? undefined : <TellMe />}>
          {isReal ? 'Nobody can join until it’s started again.' : control ? 'Stopped by Pi_Crafter at 5:15 pm.' : 'Jordan or an admin can start it again.'}
        </Callout>
      )}
      {running && s.speed !== 'Smooth' && staff && (
        <Callout tone="warning" className="mb-6" title={`The server is ${s.speed.toLowerCase()} right now`} action={can(r, 'settings') ? <Button size="sm" variant="secondary" onPress={() => openDialog('D-152', { dx: s.id })}>Pre-generate…</Button> : undefined}>
          {isReal ? 'Usually new land loading as someone explores, or a busy farm. It often settles in a few minutes. Pre-generating land ahead of time helps.' : 'MossyMiner is exploring far from spawn, so lots of new land is loading. It usually settles in a few minutes.'}
        </Callout>
      )}
      <div className="grid lg:grid-cols-[1fr_340px] 2xl:grid-cols-[1fr_380px] gap-6">
        <div className="space-y-6 min-w-0">
          {running && (
            <div className="grid grid-cols-2 sm:grid-cols-3 2xl:grid-cols-4 gap-3">
              <div className="rounded-2xl border border-border bg-surface px-5 py-4">
                <div className="text-xs text-muted">Server speed</div>
                <div className="text-xl font-semibold mt-1 flex items-center gap-2"><span className={cx('size-2.5 rounded-full', SPEED_DOT[s.speed])} aria-hidden />{s.speed}</div>
                <div className="text-xs text-muted mt-1">{SPEED_TEXT[s.speed]}</div>
                {staff && (
                  <Disclosure className="mt-1" defaultExpanded={s.speed !== 'Smooth'}>
                    <Disclosure.Heading><button slot="trigger" className="text-xs text-muted hover:text-foreground inline-flex items-center gap-1">Details <ChevronDown className="size-3" aria-hidden /></button></Disclosure.Heading>
                    <Disclosure.Content><Disclosure.Body className="text-xs text-muted pt-1 space-y-0.5">
                      {isReal ? <><div>{Number(rs?.tps ?? 20).toFixed(1)} ticks a second (20 is perfect)</div><div>{Math.round(Number(rs?.mspt ?? 0))} ms of work per tick (under 50 keeps up)</div></>
                        : s.speed === 'Smooth' ? <><div>20.0 ticks a second (20 is perfect)</div><div>18 ms of work per tick</div></> : <><div>17.2 ticks a second (20 is perfect)</div><div>58 ms of work per tick</div></>}
                    </Disclosure.Body></Disclosure.Content>
                  </Disclosure>
                )}
              </div>
              <div className="rounded-2xl border border-border bg-surface px-5 py-4">
                <div className="text-xs text-muted">Playing</div>
                <div className="text-xl font-semibold mt-1">{s.players} <span className="text-muted font-normal text-base">of {s.max}</span></div>
                <div className="text-xs text-muted mt-1">{isReal ? (peopleToday([s.id]).peak ? `Peak ${peopleToday([s.id]).peak} today` : 'Nobody yet today') : 'Peak 7 today'} · {(() => { const n = staff ? s.members : players.filter((x) => x.servers.includes(s.id) && x.role !== 'pending').length; return `${n} ${n === 1 ? 'member' : 'members'}`; })()}</div>
              </div>
              <div className="rounded-2xl border border-border bg-surface px-5 py-4 max-sm:col-span-2">
                <div className="text-xs text-muted">{staff ? 'Running for' : 'Usually on'}</div>
                <div className="text-xl font-semibold mt-1">{staff ? s.uptime : 'Always'}</div>
                <div className="text-xs text-muted mt-1">{isReal ? restartText(s.id) : staff ? 'Always on · restarts 4:00 am' : 'Restarts each night at 4:00 am'}</div>
              </div>
              <div className="hidden 2xl:block rounded-2xl border border-border bg-surface px-5 py-4">
                <div className="text-xs text-muted">{staff ? 'Last backup' : 'Your time here'}</div>
                <div className="text-xl font-semibold mt-1">{isReal ? lastBackup([s.id]).v : staff ? '4:00 am' : `${statsOf(s.id, me.java)?.hours ?? 0} h`}</div>
                <div className="text-xs text-muted mt-1">{isReal ? lastBackup([s.id]).d : staff ? 'Copied to External drive' : rankOf(s.id, me.java) ? `${ordinal(rankOf(s.id, me.java))} on the server` : 'Not played yet'}</div>
              </div>
            </div>
          )}

          {running && (
            <Panel pad={false}>
              <div className="grid md:grid-cols-[1.4fr_1fr]">
                <div className="p-5 flex flex-col">
                  <div className="flex items-baseline justify-between"><span className="text-sm font-semibold">Players today</span><span className="text-xs text-muted">{isReal ? peopleToday([s.id]).peakText : 'Peak 7 at 8 pm'}</span></div>
                  {isReal
                    ? <AreaChart data={(() => { const d = peopleToday([s.id]).data; return d.length > 1 ? d : [0, ...d]; })()} height={110} fill labels={['12 am', 'Now']} ariaLabel={`Players today, ${peopleToday([s.id]).peakText.toLowerCase()}`} />
                    : <AreaChart data={PEOPLE_TODAY} height={110} fill labels={['12 am', '6 am', '12 pm', '6 pm', 'Now']} ariaLabel="Players today, peak 7 at 8 pm" />}
                </div>
                <a href={href(`/s/${s.id}/map`)} className="relative block min-h-[180px] overflow-hidden md:rounded-r-2xl max-md:rounded-b-2xl" aria-label={`Open the map of ${s.name}`}>
                  {isReal ? <RealMap id={s.id} names={false} className="absolute inset-0" /> : <MapView w={48} h={30} seed={7} players={MAP_PLAYERS.map((p) => ({ ...p, trail: undefined }))} showLabels={false} ariaLabel="Map preview" />}
                  <span className="absolute left-3 top-3 inline-flex items-center gap-1.5 rounded-full bg-black/70 text-white text-xs px-2.5 h-6"><span className="size-1.5 rounded-full bg-[#4ade80]" aria-hidden />Live map</span>
                </a>
              </div>
            </Panel>
          )}

          <div className={cx('grid gap-6', running && '2xl:grid-cols-2')}>

          {running && <Panel title="Who’s on" sub={running ? `${online.length} playing now` : 'Nobody can play until the server is running'} action={can(r, 'kick') ? <a className="text-xs text-muted hover:text-foreground" href={href(`/s/${s.id}/players`)}>All players</a> : undefined} pad={false}>
            {running && online.length > 0 ? (
              <ul className="divide-y divide-border">
                {online.map((p) => (
                  <li key={p.name}>
                    <button type="button" onClick={() => openDialog('D-110', { dx: p.name })} className="w-full flex items-center gap-3 px-5 py-2.5 hover:bg-default/40 text-left">
                      <Head name={p.name} color={p.color} size={28} ring />
                      <div className="min-w-0 flex-1">
                        <div className="text-sm font-medium truncate">{p.name}</div>
                        <div className="text-xs text-muted">{p.edition} · playing {since(p.name)}</div>
                      </div>
                      <RoleChip role={p.role} />
                    </button>
                  </li>
                ))}
              </ul>
            ) : <Empty title="Nobody’s playing right now" />}
            {isReal && online.length > 0 && can(r, 'kick') && <Broadcast id={s.id} />}
          </Panel>}

          {isReal && staff && <TodayCard id={s.id} />}

          {r === 'player' ? (
            <Panel title="Welcome">
              <p className="text-sm text-foreground/90 leading-relaxed">Our survival world since November. Build anywhere outside spawn town, keep farms running, no griefing. Questions? Ask Jordan or pi.</p>
              <h3 className="text-sm font-semibold mt-5 mb-2">Rules</h3>
              <ol className="list-decimal pl-5 text-sm space-y-1 text-foreground/90">
                <li>Be kind. No griefing or stealing.</li>
                <li>Ask before building next to someone.</li>
                <li>Keep redstone clocks off when you log out.</li>
              </ol>
            </Panel>
          ) : (
            <Panel title="Recent activity" action={staff ? <a className="text-xs text-muted hover:text-foreground" href={href(`/s/${s.id}/activity`)}>All activity</a> : undefined} pad={false}>
              {feed.length ? (
                <ul className="px-5 pb-4 pt-1 space-y-3">
                  {feed.slice(0, 4).map((a, i) => (
                    <li key={i} className="text-sm"><span className="font-medium">{a.who}</span> <span className="text-foreground/80">{a.text}</span><div className="text-xs text-muted mt-0.5">{a.t}</div></li>
                  ))}
                </ul>
              ) : <Empty title={s.state === 'stopped' ? 'Nothing happened this week' : 'Nothing new this week'} />}
            </Panel>
          )}
          </div>
        </div>

        <div className="space-y-4">
          <JoinCard s={s} />
          {control && (
            <Panel title="Quick actions" pad={false}>
              <div className="p-2">
                {[
                  { i: <Copy className="size-4" />, t: 'Copy address', on: () => copyAddress(s.address) },
                  { i: <Archive className="size-4" />, t: 'Back up now', on: () => isReal ? realBackup(s.id, s.name) : toast(`Backing up ${s.name}…`, { description: running ? 'Players can keep playing.' : 'About a minute.' }) },
                  { i: <UserPlus className="size-4" />, t: isReal ? 'Add players' : 'Invite people', on: () => isReal ? go(`/s/${s.id}/players`) : openDialog('D-30', { dx: s.id }) },
                  { i: <FileText className="size-4" />, t: isReal ? 'Open console' : 'View log', on: () => isReal ? go(`/s/${s.id}/console`) : openDialog('D-71', { dx: s.id }) },
                  isReal && raw[s.id]?.status?.nextRestart ? { i: <RotateCcw className="size-4" />, t: raw[s.id]?.status?.restartSkipped ? 'Restart tonight after all' : 'Skip tonight’s restart', on: () => skipRestart(s.id, !raw[s.id]?.status?.restartSkipped) } : null,
                ].filter((a): a is NonNullable<typeof a> => !!a).map((a) => (
                  <button key={a.t} type="button" onClick={a.on} className="w-full flex items-center gap-3 h-9 px-3 rounded-lg text-sm hover:bg-default/60 text-left">{a.i}{a.t}</button>
                ))}
              </div>
            </Panel>
          )}
          {can(r, 'settings') && running && (
            <Panel title="Memory">
              {(() => {
                const st = raw[s.id]?.status;
                const used = isReal ? +(((st?.heapUsedMb ?? 0) / 1024).toFixed(1)) : 5.1;
                const max = isReal && st?.heapMaxMb ? Math.round(st.heapMaxMb / 1024) : s.memGb;
                return <>
                  <Meter2 value={used} max={max} label="Used now" detail={`${used} of ${max} GB`} />
                  <p className="text-xs text-muted mt-3">{used / max < 0.8 ? `Plenty of room for ${s.max} players.` : 'Getting full. More memory helps (Performance).'}</p>
                </>;
              })()}
            </Panel>
          )}
          {r === 'player' && (
            <Panel title="What this server records" sub={`${s.owner} chose this. It’s the same for everyone.`}>
              <ul className="text-sm space-y-1.5 text-foreground/90">
                <li>Public chat: yes</li><li>Private messages: no</li><li>Where you go, every 5 seconds</li><li>Blocks and items you change</li>
              </ul>
              <p className="text-xs text-muted mt-3">Kept 30 days. Seen by staff.</p>
            </Panel>
          )}
        </div>
      </div>
    </ServerPage>
  );
}

/* ---------- S-71 Console ---------- */

const LOG: [string, string, string][] = [
  ['20:41:02', 'INFO', 'Pi_Crafter joined the game'],
  ['20:41:02', 'INFO', 'Pi_Crafter[{ip}] logged in with entity id 412 at (102.5, 71.0, -340.2)'],
  ['20:42:17', 'CHAT', '<MossyMiner> anyone got spare iron?'],
  ['20:42:31', 'CHAT', '<Jordan_Builds> chest at spawn, take what you need'],
  ['20:44:09', 'WARN', 'Mob Volume: missing sound event minecraft:entity.allay.hum'],
  ['20:44:10', 'INFO', 'Saving chunks for level \u2018ServerLevel[world]\u2019/minecraft:overworld'],
  ['20:45:55', 'INFO', 'MossyMiner has made the advancement [Diamonds!]'],
  ['20:46:20', 'ERROR', 'Mob Volume: could not read sounds.json, using defaults'],
  ['20:47:03', 'INFO', '[Ledger] Purged 1,203 old actions'],
  ['20:48:44', 'INFO', 'TorchBearer lost connection: Disconnected'],
  ['20:49:12', 'INFO', 'Done preparing level "world" (0.412s)'],
];

export function ConsoleScreen() {
  const { s, r, st } = useServer();
  const ro = !can(r, 'console.send');
  const off = st === 'disconnected';
  const m = machineById(s.machine);
  if (isReal) return <ServerPage><RealConsoleTabs id={s.id} readOnly={ro} /></ServerPage>;
  return (
    <ServerPage>
      {ro && <Callout className="mb-4" title="Read only">Commands need Admin. Addresses are hidden.</Callout>}
      {off && <Callout tone="warning" className="mb-4" title={`Lost connection to ${m.name}`} action={<Button size="sm" variant="secondary">Try again</Button>}>Retrying every 10 s · last 200 lines shown</Callout>}
      <div className="flex flex-wrap items-center gap-3 mb-3">
        <Seg label="Show" items={[{ id: 'all', label: 'All' }, { id: 'warn', label: 'Warnings' }, { id: 'error', label: 'Errors' }, { id: 'chat', label: 'Chat' }]} />
        <SearchField aria-label="Search the console" className="w-64 max-md:w-full">
          <SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Search the console" /><SearchField.ClearButton /></SearchField.Group>
        </SearchField>
        <div className="flex-1" />
        <Button variant="secondary" size="sm" isDisabled={off}><Pause className="size-4" /> Pause</Button>
      </div>
      <div className={cx('rounded-2xl border border-border bg-[#101114] text-[#d9dbe1] font-mono text-[12.5px] leading-6 overflow-hidden', off && 'opacity-75')}>
        <div className="h-[420px] overflow-y-auto px-4 py-3" role="log" aria-label="Server console" aria-live="polite">
          {LOG.map(([t, lvl, msg], i) => (
            <div key={i} className="flex gap-3 whitespace-pre-wrap">
              <span className="text-[#8a8f9c] shrink-0">{t}</span>
              <span className={cx('shrink-0 w-12', lvl === 'WARN' ? 'text-[#f5c451]' : lvl === 'ERROR' ? 'text-[#ff8a8a]' : lvl === 'CHAT' ? 'text-[#e8e6e1]' : 'text-[#8a8f9c]')}>{lvl}</span>
              <span className={cx(lvl === 'ERROR' && 'text-[#ffc0c0]')}>{msg.replace('{ip}', '[hidden address]')}</span>
            </div>
          ))}
        </div>
        {!ro && (
          <div className="border-t border-white/10 flex items-center gap-2 px-3 py-2">
            <span className="text-[#8a8f9c]" aria-hidden>›</span>
            <Input aria-label="Command" disabled={off} placeholder={off ? 'Reconnecting…' : 'Type a command, like say Restarting in 5 minutes'} className="flex-1 bg-transparent border-0 text-[#eceef2] font-mono shadow-none" />
            <Button size="sm" variant="secondary" isDisabled={off}><Send className="size-4" /> Send</Button>
          </div>
        )}
      </div>
      {!ro && (
        <div className="mt-2 flex flex-wrap items-center gap-1.5 text-xs">
          <span className="text-muted mr-1">Common commands:</span>
          {['say', 'whitelist add', 'tp', 'time set day', 'weather clear', 'gamerule'].map((c) => (
            <button key={c} type="button" disabled={off} className="font-mono px-2 h-6 rounded-md bg-default text-foreground/90 hover:bg-default/70 disabled:opacity-50">{c}</button>
          ))}
        </div>
      )}
    </ServerPage>
  );
}

/* ---------- S-75 Performance ---------- */

/** 24 hourly points from 9 pm yesterday to now. Slow moments at 6 am (index 9) and 2 pm (index 17). */
const SPEED_DAY = [20, 20, 20, 19.9, 20, 20, 19.8, 20, 19.5, 17.6, 19.7, 20, 20, 19.9, 20, 19.8, 19.6, 17.2, 19.7, 20, 19.8, 20, 20, 20];
const MEM_DAY = [4.2, 4.1, 4.0, 3.9, 3.9, 3.8, 3.6, 3.9, 4.2, 4.6, 4.4, 4.5, 4.6, 4.8, 4.9, 5.0, 5.1, 5.4, 5.2, 5.0, 5.2, 5.3, 5.2, 5.1];
const CPU_DAY = [22, 20, 18, 15, 14, 12, 10, 14, 20, 35, 24, 21, 22, 24, 26, 25, 28, 48, 30, 26, 27, 25, 24, 23];
const LAND_DAY = [1400, 1300, 900, 700, 600, 600, 600, 700, 1100, 1650, 1200, 1000, 1100, 1250, 1300, 1400, 1600, 2100, 1800, 1700, 1850, 1950, 1900, 1912];
const DAY_LABELS = ['9 pm', '3 am', '9 am', '3 pm', 'Now'];
const DAY_AT = [0, 6, 12, 18, 23];

const PERF_TILES: [string, string, string][] = [
  ['Speed now', 'Smooth', 'Full speed'],
  ['Slow moments', '2 today', 'Both while loading new land'],
  ['Loaded land', '1,912 areas', 'Around the 3 players online'],
  ['Mobs and animals', '2,340', '412 in one mob farm'],
  ['Connection', '38 ms', 'Average for players now'],
];
const SLOW = [
  { t: '2:14 pm', len: '40 s', why: 'New land around MossyMiner', low: 86 },
  { t: '6:02 am', len: '25 s', why: 'New land around Pi_Crafter', low: 88 },
];
const PINGS: [string, number][] = [['Jordan_Builds', 12], ['Pi_Crafter', 41], ['MossyMiner', 61]];
const DISK: [string, number, string][] = [['Backups', 40, '#9a958c'], ['Overworld', 5.2, '#5b9a32'], ['Nether', 1.1, '#c0577a'], ['Mods and logs', 0.9, '#3a7fa3'], ['The End', 0.5, '#7851b4']];

export function PerformanceScreen() {
  const { openDialog } = useNav();
  const { s } = useServer();
  const m = machineById(s.machine);
  const diskTotal = DISK.reduce((t, d) => t + d[1], 0);
  if (isReal) return <ServerPage><RealPerfTabs s={s} /></ServerPage>;
  return (
    <ServerPage>
      <div className="grid grid-cols-2 md:grid-cols-3 2xl:grid-cols-5 gap-3 mb-6">
        {PERF_TILES.map(([k, v, d], i) => (
          <div key={k} className={cx('rounded-2xl border border-border bg-surface px-5 py-4', i > 2 && 'max-2xl:hidden')}>
            <div className="text-xs text-muted">{k}</div>
            <div className="text-xl font-semibold mt-1 flex items-center gap-2">{i === 0 && <span className="size-2.5 rounded-full bg-success" aria-hidden />}{v}</div>
            <div className="text-xs text-muted mt-1">{d}</div>
          </div>
        ))}
      </div>
      <div className="grid lg:grid-cols-[1fr_340px] 2xl:grid-cols-[1fr_380px] gap-6">
        <div className="space-y-6 min-w-0">
          <Panel title="Server speed" sub="Smooth, with 2 slow moments" action={<Seg label="Range" items={[{ id: 'd', label: '24 h' }, { id: 'w', label: '7 days' }, { id: 'm', label: '30 days' }]} />}>
            <AreaChart data={SPEED_DAY} min={15} max={20.6} height={160} labels={DAY_LABELS} labelAt={DAY_AT} ariaLabel="Server speed over 24 hours, smooth except two short slow moments around 6 am and 2 pm" threshold={{ v: 18, label: 'Slow below here' }} />
            <div className="flex flex-wrap gap-x-4 gap-y-1 mt-3 text-xs text-muted">
              <span className="inline-flex items-center gap-1.5"><span className="w-3 h-0.5 bg-accent" aria-hidden />Server speed</span>
              <span className="inline-flex items-center gap-1.5"><span className="w-3 border-t border-dashed" style={{ borderColor: 'var(--warning)' }} aria-hidden />Lag line</span>
            </div>
          </Panel>
          <div className="grid sm:grid-cols-2 gap-6">
            <Panel title="Memory" sub="Last 24 hours"><AreaChart data={MEM_DAY} max={8} height={110} labels={DAY_LABELS} labelAt={DAY_AT} ariaLabel="Memory use over 24 hours, between 3.6 and 5.4 of 8 GB" /><p className="text-xs text-muted mt-2">5.1 of 8 GB now · peak 5.4 GB at 2 pm</p></Panel>
            <Panel title="Processor" sub="Last 24 hours"><AreaChart data={CPU_DAY} max={100} height={110} labels={DAY_LABELS} labelAt={DAY_AT} ariaLabel="Processor use over 24 hours, peak 48 percent at 2:14 pm" /><p className="text-xs text-muted mt-2">23% now · peak 48% at 2:14 pm</p></Panel>
            <Panel title="Players online" sub="This evening, each hour"><Bars data={[1, 2, 3, 5, 6, 7, 3]} labels={['3 pm', '4 pm', '5 pm', '6 pm', '7 pm', '8 pm', '9 pm']} highlight={5} ariaLabel="Players online each hour this evening, busiest at 8 pm with 7 players" height={110} /><p className="text-xs text-muted mt-2">Smooth even at the 8 pm peak</p></Panel>
            <Panel title="Loaded land" sub="Last 24 hours"><AreaChart data={LAND_DAY} height={110} labels={DAY_LABELS} labelAt={DAY_AT} ariaLabel="Loaded areas over 24 hours, peak 2,100 at 2 pm" /><p className="text-xs text-muted mt-2">1,912 areas now · peak 2,100 at 2 pm</p></Panel>
          </div>
          <Panel title="What takes the most work" sub="Last hour" pad={false}>
            <Table variant="secondary">
              <Table.ScrollContainer>
                <Table.Content aria-label="What takes the most work">
                  <Table.Header><Table.Column isRowHeader>What</Table.Column><Table.Column>Where</Table.Column><Table.Column>Share of the work</Table.Column></Table.Header>
                  <Table.Body>
                    <Table.Row><Table.Cell>Mob farm (412 animals and mobs)</Table.Cell><Table.Cell className="font-mono text-xs whitespace-nowrap">x 1,204 · z −388</Table.Cell><Table.Cell>18%</Table.Cell></Table.Row>
                    <Table.Row><Table.Cell>Loading new land</Table.Cell><Table.Cell className="text-muted">Around MossyMiner</Table.Cell><Table.Cell>11%</Table.Cell></Table.Row>
                    <Table.Row><Table.Cell>Hoppers (96)</Table.Cell><Table.Cell className="font-mono text-xs whitespace-nowrap">x 88 · z 140</Table.Cell><Table.Cell>6%</Table.Cell></Table.Row>
                    <Table.Row><Table.Cell>Redstone clock</Table.Cell><Table.Cell className="font-mono text-xs whitespace-nowrap">x −412 · z 77</Table.Cell><Table.Cell>4%</Table.Cell></Table.Row>
                  </Table.Body>
                </Table.Content>
              </Table.ScrollContainer>
            </Table>
          </Panel>
          <Panel title="Slow moments" sub="Today" pad={false}>
            <ul className="divide-y divide-border">
              {SLOW.map((x) => (
                <li key={x.t} className="flex items-center gap-4 px-5 py-3 text-sm">
                  <span className="w-16 text-muted tabular">{x.t}</span>
                  <span className="flex-1 min-w-0">{x.why}<span className="text-muted"> · {x.len}</span></span>
                  <span className="text-xs text-muted tabular whitespace-nowrap">Slowed to {x.low}%</span>
                </li>
              ))}
            </ul>
          </Panel>
        </div>
        <div className="space-y-4">
          <Panel title="Suggestions">
            <div className="space-y-4">
              <div>
                <div className="text-sm font-medium flex items-center gap-2"><Zap className="size-4 text-accent" aria-hidden />Pre-generate the world</div>
                <p className="text-xs text-muted mt-1">Most lag comes from new land. Build it overnight instead.</p>
                <Button size="sm" variant="secondary" className="mt-2" onPress={() => openDialog('D-152', { dx: s.id })}>Set up…</Button>
              </div>
              <div className="border-t border-border pt-4">
                <div className="text-sm font-medium flex items-center gap-2"><Gauge className="size-4 text-accent" aria-hidden />See a little less far</div>
                <p className="text-xs text-muted mt-1">12 → 10 areas. Barely noticeable, 30% less work.</p>
                <Button size="sm" variant="secondary" className="mt-2" onPress={() => toast.success('How far players can see is now 10', { description: 'Takes effect for new joins.', actionProps: { children: 'Undo', variant: 'tertiary' } })}>Apply</Button>
              </div>
            </div>
          </Panel>
          <Panel title={m.name} sub="Runs this server"><div className="space-y-3"><Meter2 value={m.cpu} max={100} label="Processor" detail={`${m.cpu}%`} /><Meter2 value={m.memUsed} max={m.memTotal} label="Memory" detail={`${m.memUsed} of ${m.memTotal} GB`} /><Meter2 value={m.diskUsed} max={m.diskTotal} label="Disk" detail={`${m.diskUsed} GB of ${m.diskTotal >= 1000 ? `${m.diskTotal / 1000} TB` : `${m.diskTotal} GB`}`} /></div></Panel>
          <Panel title="Connection" sub="Players online now" pad={false}>
            <ul className="pb-2">
              {PINGS.map(([n, ms]) => {
                const p = players.find((x) => x.name === n);
                return (
                  <li key={n} className="flex items-center gap-3 px-5 py-2 text-sm">
                    <Head name={n} color={p?.color ?? '#999'} size={22} ring />
                    <span className="flex-1 truncate">{n}</span>
                    <span className="tabular text-muted">{ms} ms</span>
                    <span className={cx('text-xs w-10 text-right', ms < 50 ? 'text-success' : 'text-warning')}>{ms < 50 ? 'Good' : 'Fair'}</span>
                  </li>
                );
              })}
            </ul>
          </Panel>
          <Panel title="Disk space" sub={`${diskTotal.toFixed(1)} GB for this server`}>
            <div className="flex h-2.5 rounded-full overflow-hidden" role="img" aria-label={DISK.map(([k, v]) => `${k} ${v} GB`).join(', ')}>
              {DISK.map(([k, v, c]) => <span key={k} style={{ width: `${(v / diskTotal) * 100}%`, background: c }} />)}
            </div>
            <ul className="mt-3 space-y-1.5 text-sm">
              {DISK.map(([k, v, c]) => <li key={k} className="flex items-center gap-2"><span className="size-2 rounded-full" style={{ background: c }} aria-hidden /><span className="flex-1">{k}</span><span className="tabular text-muted">{v} GB</span></li>)}
            </ul>
          </Panel>
          <Panel title="Last 7 days" pad={false}>
            <ul className="px-5 pb-4 space-y-2 text-sm">
              <li className="flex justify-between"><span>Restarts</span><span className="tabular text-muted">8 (7 nightly)</span></li>
              <li className="flex justify-between"><span>Crashes</span><span className="tabular text-muted">0</span></li>
              <li className="flex justify-between"><span>Start time</span><span className="tabular text-muted">52 s</span></li>
              <li className="flex justify-between"><span>Time running</span><span className="tabular text-muted">99.9%</span></li>
            </ul>
          </Panel>
        </div>
      </div>
    </ServerPage>
  );
}

/* ---------- S-76 Activity ---------- */

const AUDIT = [
  { t: 'Today 6:02 pm', who: 'Pi_Crafter', kind: 'Server', what: 'Restarted the server', why: '“lag after the update”' },
  { t: 'Today 4:00 am', who: 'McManager', kind: 'Backup', what: 'Automatic backup, 6.8 GB, copied to External drive', why: '' },
  { t: 'Yesterday 8:12 pm', who: 'Steve_K', kind: 'Moderation', what: 'Muted TorchBearer for 1 hour', why: '“spamming chat”' },
  { t: 'Yesterday 11:14 am', who: 'Jordan_Builds', kind: 'Mods', what: 'Approved 2 mod updates (Lithium, C2ME)', why: '' },
  { t: 'Yesterday 9:30 am', who: 'Jordan_Builds', kind: 'World', what: 'Pruned the Nether: 1,204 areas, 0.4 GB', why: '' },
  { t: 'Dec 17 10:41 pm', who: 'Steve_K', kind: 'Moderation', what: 'Kicked TorchBearer', why: '“AFK at the farm”' },
  { t: 'Dec 17 3:12 pm', who: 'Jordan_Builds', kind: 'Members', what: 'Made Steve_K a Moderator (was Player)', why: '' },
];

export function ActivityScreen() {
  const { r, s } = useServer();
  if (isReal) return <ServerPage cap><RealActivity s={s} /></ServerPage>;
  const me = useMe();
  const mine = r === 'moderator';
  const rows = mine ? AUDIT.filter((a) => a.who === me.java) : AUDIT;
  return (
    <ServerPage cap>
      {mine && <Callout className="mb-4">Only your actions. Admins see everyone’s.</Callout>}
      <div className="flex flex-wrap items-center gap-3 mb-4">
        <Seg label="Kind" items={[{ id: 'all', label: 'All' }, { id: 'm', label: 'Moderation' }, { id: 's', label: 'Server' }, { id: 'w', label: 'World' }, { id: 'p', label: 'Mods' }]} />
        {!mine && <div className="w-48"><Sel label="Person" ariaOnly items={[{ id: 'all', label: 'Everyone' }, { id: 'icy', label: 'Jordan_Builds' }, { id: 'pi', label: 'Pi_Crafter' }, { id: 'steve', label: 'Steve_K' }, { id: 'mcm', label: 'McManager' }]} /></div>}
        <div className="w-40"><Sel label="When" ariaOnly items={[{ id: '7', label: 'Last 7 days' }, { id: '30', label: 'Last 30 days' }, { id: 'all', label: 'All time' }]} /></div>
        <SearchField aria-label="Search activity" className="w-56 max-md:w-full"><SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Search actions" /><SearchField.ClearButton /></SearchField.Group></SearchField>
      </div>
      <Table variant="secondary">
        <Table.ScrollContainer>
          <Table.Content aria-label="Activity log">
            <Table.Header><Table.Column isRowHeader>What happened</Table.Column><Table.Column>Who</Table.Column><Table.Column>Kind</Table.Column><Table.Column>When</Table.Column></Table.Header>
            <Table.Body>
              {rows.map((a, i) => (
                <Table.Row key={i}>
                  <Table.Cell><div>{a.what}</div>{a.why && <div className="text-xs text-muted">{a.why}</div>}</Table.Cell>
                  <Table.Cell><div className="flex items-center gap-2 whitespace-nowrap">{a.who === 'McManager' ? <Shield className="size-4 text-muted" aria-hidden /> : <Head name={a.who} size={20} ring />}{a.who}</div></Table.Cell>
                  <Table.Cell className="text-muted">{a.kind}</Table.Cell>
                  <Table.Cell className="text-muted whitespace-nowrap">{a.t}</Table.Cell>
                </Table.Row>
              ))}
            </Table.Body>
          </Table.Content>
        </Table.ScrollContainer>
      </Table>
    </ServerPage>
  );
}

/* ---------- S-180 Stats ---------- */

export function StatsScreen() {
  const { route } = useNav();
  const { s } = useServer();
  const me = useMe();
  if (isReal) return <ServerPage><RealStats s={s} me={me.java} /></ServerPage>;
  const solo = !!route.q.get('empty');
  const sid = statsOf(s.id, me.java) ? s.id : 'maple';
  const real = statsOf(sid, me.java) ?? statsOf('maple', 'Jordan_Builds')!;
  const st = solo ? { hours: 2, mined: 140, deaths: 0, km: 1, week: [0, 0, 0, 0, 0, 0, 2], longest: '2 h' } : real;
  const board = boardFor(sid);
  const all = Object.values(worldStatsFor(sid));
  const avg = (k: 'hours' | 'deaths') => Math.round(all.reduce((t, x) => t + x[k], 0) / all.length);
  const minedRank = rankOf(sid, me.java, 'mined');
  const busiest = busiestDay(st.week);
  const cards: [string, string, string][] = solo
    ? [['Your playtime', '2 h', 'Since today'], ['Deaths', '0', ''], ['Distance walked', '1 km', ''], ['Blocks mined', '140', '']]
    : [['Your playtime', `${st.hours} h`, `Server average ${avg('hours')} h`], ['Deaths', String(st.deaths), `Server average ${avg('deaths')}`], ['Distance walked', `${st.km} km`, 'Mostly on foot'], ['Blocks mined', fmt(st.mined), `${ordinal(minedRank)} on the server`]];
  const mineAll = Object.keys(SHORT).filter((x) => statsOf(x, me.java));
  return (
    <ServerPage>
      <div className="grid grid-cols-2 sm:grid-cols-4 gap-3 mb-6">
        {cards.map(([k, v, d]) => (
          <div key={k} className="rounded-2xl border border-border bg-surface px-5 py-4"><div className="text-xs text-muted">{k}</div><div className="text-xl font-semibold mt-1 tabular">{v}</div>{d && <div className="text-xs text-muted mt-1">{d}</div>}</div>
        ))}
      </div>
      <div className="grid xl:grid-cols-[1fr_1fr_340px] 2xl:grid-cols-[1fr_1fr_380px] lg:grid-cols-2 gap-6 items-start">
        <Panel title="Your week" sub={busiest >= 0 ? `Hours played each day · most on ${WEEK_DAYS[busiest]}` : 'Not played this week'}>
          <Bars data={st.week} labels={WEEK_LABELS} highlight={busiest >= 0 ? busiest : undefined} ariaLabel={busiest >= 0 ? `Hours played each day this week, most on ${WEEK_DAYS[busiest]} with ${st.week[busiest]} hours` : 'Not played this week'} />
        </Panel>
        <Panel title="Leaderboard" sub={solo ? undefined : 'Time played'} action={solo ? undefined : <Seg label="Period" items={[{ id: 'a', label: 'All time' }, { id: 'w', label: 'This week' }]} />} pad={false}>
          {solo ? <Empty title="No leaderboard yet" body="It appears once friends have played." /> : (
            <ol className="px-2 pb-3">
              {board.slice(0, 6).map(([n, h], i) => {
                const b = players.find((x) => x.name === n);
                return (
                  <li key={n} className={cx('flex items-center gap-3 px-3 py-2 rounded-lg', n === me.java && 'bg-default/70')}>
                    <span className="w-5 text-sm text-muted text-right">{i + 1}</span>
                    <Head name={n} color={b?.color ?? '#8a8378'} size={24} ring />
                    <span className="flex-1 text-sm truncate">{n}{n === me.java && <span className="text-muted"> (you)</span>}</span>
                    <span className="text-sm tabular-nums">{h} h</span>
                  </li>
                );
              })}
            </ol>
          )}
        </Panel>
        <div className="space-y-4 lg:col-span-2 xl:col-span-1">
          <Panel title="Your records">
            <ul className="space-y-2 text-sm">
              <li className="flex justify-between gap-3"><span>Longest session</span><span className="tabular text-muted">{st.longest}</span></li>
              <li className="flex justify-between gap-3"><span>Most in one day</span><span className="tabular text-muted">{Math.max(...st.week)} h this week</span></li>
              <li className="flex justify-between gap-3"><span>Deaths by falling</span><span className="tabular text-muted">{Math.round(st.deaths * 0.4)}</span></li>
              <li className="flex justify-between gap-3"><span>Deaths by mobs</span><span className="tabular text-muted">{st.deaths - Math.round(st.deaths * 0.4)}</span></li>
            </ul>
          </Panel>
          {mineAll.length > 1 && !solo && (
            <Panel title="All your servers" sub="Time played" pad={false}>
              <ul className="pb-2">
                {mineAll.map((x) => (
                  <li key={x} className={cx('flex items-center gap-3 px-5 py-2 text-sm', x === sid && 'font-medium')}>
                    <PixelIcon kind={serverById(x).icon} size={18} />
                    <span className="flex-1 truncate">{SHORT[x]}</span>
                    <span className="tabular text-muted">{statsOf(x, me.java)!.hours} h · {ordinal(rankOf(x, me.java))}</span>
                  </li>
                ))}
              </ul>
            </Panel>
          )}
        </div>
      </div>
    </ServerPage>
  );
}

/* ---------- S-155 Files (desktop app only) ---------- */
export function FilesScreen() {
  const { s } = useServer();
  return <ServerPage cap><RealFiles s={s} /></ServerPage>;
}

async function skipRestart(id: string, skip: boolean) {
  try {
    await agent(id, 'POST', 'schedule/skip-restart', { countdownSeconds: skip ? 1 : 0 });
    toast.success(skip ? 'Tonight’s restart skipped' : 'It restarts tonight as usual', { description: skip ? 'It restarts as usual the night after' : undefined });
    refreshNow();
  } catch (e) { toast.danger('That didn’t work', { description: String(e) }); }
}

/* OV-BROADCAST: one line to everyone playing, in yellow as "[Server] …" (say would show [Rcon]). */
function Broadcast({ id }: { id: string }) {
  const [msg, setMsg] = useState('');
  const [busy, setBusy] = useState(false);
  const send = async () => {
    const m = msg.replace(/[\r\n]+/g, ' ').trim();
    if (!m) return;
    setBusy(true);
    try { await agent(id, 'POST', 'console', { command: `tellraw @a {text:"[Server] ${m.replace(/\\/g, '\\\\').replace(/"/g, '\\"')}",color:"yellow"}` }); toast.success('Sent to everyone online'); setMsg(''); }
    catch (e) { toast.danger('Couldn’t send it', { description: String(e) }); }
    setBusy(false);
  };
  return (
    <form className="flex gap-2 px-5 py-3 border-t border-border" onSubmit={(e) => { e.preventDefault(); send(); }}>
      <Input aria-label="Message everyone online" className="flex-1" placeholder="Message everyone online" maxLength={240} value={msg} onChange={(e) => setMsg(e.target.value)} />
      <Button type="submit" size="sm" variant="secondary" isPending={busy} isDisabled={!msg.trim()}><Send className="size-4" /> Send</Button>
    </form>
  );
}

/* Performance in the desktop app: Live charts | Tests (the agent's test lab). */
function RealPerfTabs({ s }: { s: Server }) {
  const { route, go } = useNav();
  const v = route.q.get('v') ?? 'live';
  return <>
    <div className="mb-4"><Seg label="Performance view" value={v} onChange={(x) => go(`/s/${s.id}/performance${x === 'live' ? '' : `?v=${x}`}`)} items={[{ id: 'live', label: 'Live' }, { id: 'tests', label: 'Tests' }]} /></div>
    {v === 'tests' ? <RealTests s={s} /> : <RealPerformance s={s} />}
  </>;
}

/* Console in the desktop app: Live | Logs (CON-LOGS: older logs and crash reports, opened in D-71). */
function RealConsoleTabs({ id, readOnly }: { id: string; readOnly: boolean }) {
  const { route, go, openDialog } = useNav();
  const v = route.q.get('v') ?? 'live';
  const [files, setFiles] = useState<{ logs: any[]; crashes: any[] } | null>(null);
  useEffect(() => {
    if (v !== 'logs') return;
    Promise.all([agent<any[]>(id, 'GET', 'logs').catch(() => []), agent<any[]>(id, 'GET', 'crashes').catch(() => [])]).then(([logs, crashes]) => setFiles({ logs, crashes }));
  }, [v, id]);
  const when = (d: string) => new Date(d).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' });
  const list = (title: string, items: any[], kind: 'log' | 'crash') => (
    <Panel title={title} pad={false}>
      {items.length === 0 ? <p className="px-5 pb-4 text-sm text-muted">None</p> : (
        <ul className="divide-y divide-border">{items.slice(0, 40).map((f) => (
          <li key={f.name}><button className="w-full text-left px-5 py-2.5 hover:bg-default/40 flex items-center gap-3" onClick={() => openDialog('D-71', kind === 'log' ? { dx: id, df: f.name, dk: 'log' } : { dx: id, df: f.name })}>
            <span className="flex-1 min-w-0 text-sm truncate">{f.name === 'latest.log' ? 'Current log' : when(f.modified)}{f.summary ? <span className="block text-xs text-muted truncate">{String(f.summary).split(' | ')[0].replace(/^Description: /, '')}</span> : null}</span>
            <span className="text-xs text-muted tabular-nums">{f.size >= 1048576 ? `${(f.size / 1048576).toFixed(1)} MB` : `${Math.max(1, Math.round(f.size / 1024))} KB`}</span>
          </button></li>
        ))}</ul>
      )}
    </Panel>
  );
  return <>
    <div className="mb-4"><Seg label="Console view" value={v} onChange={(x) => go(`/s/${id}/console${x === 'live' ? '' : `?v=${x}`}`)} items={[{ id: 'live', label: 'Live' }, { id: 'logs', label: 'Logs' }]} /></div>
    {v === 'logs' ? (files && <div className="grid lg:grid-cols-2 gap-4 items-start">{list('Server logs', files.logs, 'log')}{list('Crash reports', files.crashes, 'crash')}</div>) : <RealConsole id={id} readOnly={readOnly} />}
  </>;
}

/* OV-DOTS: a quiet dot on a tab that has something waiting. */
function tabDot(id: string, tab: string): string | null {
  const st = raw[id]?.status;
  if (tab === 'mods' && st?.pendingApprovalPlanId) return 'an update is waiting';
  if (tab === 'console' && (st?.crashesLast24h ?? 0) > 0) return 'crashed in the last day';
  if (tab === 'performance' && st?.labRunning) return 'a test is running';
  return null;
}

/** Chunky's "1:02:03" (or "12:54") as words: "1 h 2 min", "13 min". */
function etaWords(e: string) {
  const p = String(e).split(':').map(Number);
  if (p.some(isNaN)) return e;
  const sec = p.reduce((a, n) => a * 60 + n, 0);
  const h = Math.floor(sec / 3600), m = Math.max(1, Math.round((sec % 3600) / 60));
  return h ? `${h} h ${m} min` : `${m} min`;
}

/** OV-TODAY: what happened since midnight. Cells with nothing to say are left out. */
function TodayCard({ id }: { id: string }) {
  const { openDialog } = useNav();
  const href = useHref();
  const d = raw[id];
  const midnight = new Date(); midnight.setHours(0, 0, 0, 0);
  const today = (t?: string | null) => !!t && new Date(t) >= midnight;
  const peak = Math.max(0, ...((d?.day ?? []) as { t: string; players: number }[]).filter((m) => today(m.t)).map((m) => m.players ?? 0));
  const acts = ((d?.activity ?? []) as { kind: string; title: string; severity: string; at: string }[]).filter((a) => today(a.at));
  const joins = acts.filter((a) => a.kind === 'player' && / joined$/.test(a.title)).length;
  const problems = acts.filter((a) => a.severity === 'bad').length;
  const played = ((d?.players?.players ?? []) as { name: string; online: boolean; lastSeen?: string }[]).filter((p) => p.online || today(p.lastSeen));
  const cells: [string, ReactNode][] = [];
  if (peak > 0) cells.push(['Most at once', <span className="tabular-nums">{peak}</span>]);
  if (joins > 0) cells.push(['Joins', <span className="tabular-nums">{joins}</span>]);
  if (!peak && !joins && !problems && !played.length) return null;
  cells.push(['Problems', problems ? <a href={href(`/s/${id}/activity`)} className="text-danger tabular-nums hover:underline">{problems} {problems === 1 ? 'problem' : 'problems'}</a> : <span className="text-success">None</span>]);
  return (
    <Panel title="Today">
      <div className="grid grid-cols-[repeat(auto-fit,minmax(120px,1fr))] gap-3">
        {cells.map(([k, v]) => <div key={k} className="rounded-xl bg-default/50 px-4 py-3"><div className="text-xs text-muted">{k}</div><div className="text-lg font-semibold mt-0.5">{v}</div></div>)}
      </div>
      {played.length > 0 ? (
        <div className="mt-4">
          <div className="text-xs text-muted mb-2">Played today</div>
          <div className="flex flex-wrap gap-2">
            {played.slice(0, 12).map((p) => (
              <button key={p.name} type="button" onClick={() => openDialog('D-110', { dx: p.name })} className="inline-flex items-center gap-2 rounded-full bg-default/50 pl-1 pr-3 py-1 text-sm hover:bg-default transition-colors">
                <Head name={p.name} size={22} ring />{p.name}
              </button>
            ))}
            {played.length > 12 && <span className="text-sm text-muted self-center">and {played.length - 12} more</span>}
          </div>
        </div>
      ) : null}
    </Panel>
  );
}
