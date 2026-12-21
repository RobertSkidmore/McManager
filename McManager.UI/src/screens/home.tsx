import { useState } from 'react';
import { Button, Chip, Dropdown, Label, Skeleton, Table, toast } from '@heroui/react';
import { ArrowRight, Bell, CheckCheck, CloudUpload, Copy, Download, HardDrive, LayoutGrid, LogIn, MoreHorizontal, Play, Plus, Power, Server as ServerIcon, UserPlus } from 'lucide-react';
import { useNav, useHref } from '../lib/router';
import { lately, machineById, notifications, players, servers, type Server } from '../data/mock';
import { can, isStaff } from '../lib/perm';
import { useMe } from '../lib/me';
import { AreaChart, Head, MapView, PixelIcon } from '../components/art';
import { Callout, Empty, PageHeader, Panel, Seg, StateChip, cx } from '../components/ui';
import { Shell } from '../components/Shell';
import { RoleChip } from './server2';
import { HomeStats, SHORT } from './homestats';
import { statsOf } from '../data/stats';
import { isReal } from '../real/api';
import { agent, featured, lastBackup, needsYou, peopleToday, refreshNow } from '../real/live';
import { RealMap } from '../real/RealMap';
import { Confirm, RealAlerts, markAllRead } from '../real/RealTabs';
import { PlayOn } from '../real/RealJoined';
import { HostRequests, MyAsks } from '../real/RealHosting';

export const roleFor = (s: Server, role: string) => (s.id === 'sam' ? 'player' : role) as Server['myRole'];

/** Servers the current persona belongs to. */
export function useMyServers() {
  const { role } = useNav();
  const me = useMe();
  if (role === 'owner') return servers;
  return servers.filter((s) => players.find((p) => p.name === me.java)?.servers.includes(s.id));
}

export const PEOPLE_TODAY = [0, 0, 0, 0, 0, 0, 0, 1, 1, 2, 2, 1, 2, 3, 4, 4, 5, 5, 6, 6, 7, 5, 4, 3];
export const MAP_PLAYERS = [
  { name: 'Jordan_Builds', x: 22, y: 17, color: '#f7a400', trail: [[14, 22], [17, 20], [20, 19], [22, 17]] as [number, number][] },
  { name: 'Pi_Crafter', x: 40, y: 12, color: '#d75f27', trail: [[46, 18], [44, 15], [40, 12]] as [number, number][] },
  { name: 'MossyMiner', x: 31, y: 27, color: '#7851b4', trail: [[36, 31], [34, 29], [31, 27]] as [number, number][] },
];

const machineLabel = (s: Server) => machineById(s.machine).name;

function ServerMenu({ s }: { s: Server }) {
  const { role, go, openDialog } = useNav();
  const r = roleFor(s, role);
  return (
    <Dropdown>
      <Button isIconOnly size="sm" variant="ghost" aria-label={`More for ${s.name}`}><MoreHorizontal className="size-4" /></Button>
      <Dropdown.Popover placement="bottom end">
        <Dropdown.Menu onAction={(k) => {
          if (k === 'play') openDialog('D-50', { dx: s.id });
          if (k === 'open') go(`/s/${s.id}/overview`);
          if (k === 'copy') { navigator.clipboard?.writeText(s.address).catch(() => {}); toast.success('Address copied', { description: s.address }); }
          if (k === 'invite') openDialog('D-30', { dx: s.id });
          if (k === 'stop') openDialog('D-70', { dx: s.id, ds: 'stop' });
          if (k === 'start') openDialog('D-70', { dx: s.id, ds: 'start' });
        }}>
          {s.state === 'running' ? <Dropdown.Item id="play" textValue="Play"><Play className="size-4" /><Label>Play</Label></Dropdown.Item> : null}
          <Dropdown.Item id="open" textValue="Open"><ArrowRight className="size-4" /><Label>Open</Label></Dropdown.Item>
          <Dropdown.Item id="copy" textValue="Copy address"><Copy className="size-4" /><Label>Copy address</Label></Dropdown.Item>
          {can(r, 'invite') ? <Dropdown.Item id="invite" textValue="Invite"><UserPlus className="size-4" /><Label>Invite people</Label></Dropdown.Item> : null}
          {can(r, 'control') && s.state === 'running' ? <Dropdown.Item id="stop" textValue="Stop"><Power className="size-4" /><Label>Stop…</Label></Dropdown.Item> : null}
          {can(r, 'control') && s.state === 'stopped' ? <Dropdown.Item id="start" textValue="Start"><Power className="size-4" /><Label>Start</Label></Dropdown.Item> : null}
        </Dropdown.Menu>
      </Dropdown.Popover>
    </Dropdown>
  );
}

export function ServersTable({ list, address = true }: { list: Server[]; address?: boolean }) {
  const { role, go } = useNav();
  const staff = isStaff(role);
  return (
    <Table variant="secondary" className="hidden md:block">
      <Table.ScrollContainer>
        <Table.Content aria-label="Servers" onRowAction={(k) => go(`/s/${k}/overview`)}>
          <Table.Header>
            <Table.Column isRowHeader>Server</Table.Column>
            <Table.Column>Status</Table.Column>
            {staff ? <Table.Column>Machine</Table.Column> : <Table.Column>Owner</Table.Column>}
            <Table.Column>Playing</Table.Column>
            <Table.Column>Version</Table.Column>
            {address ? <Table.Column>Address</Table.Column> : null}
            <Table.Column><span className="sr-only">Actions</span></Table.Column>
          </Table.Header>
          <Table.Body>
            {list.map((s) => (
              <Table.Row key={s.id} id={s.id} className="cursor-pointer">
                <Table.Cell>
                  <div className="flex items-center gap-3">
                    <PixelIcon kind={s.icon} size={28} />
                    <div className="min-w-0">
                      <div className="font-medium text-foreground truncate">{s.name}</div>
                      <div className="text-xs text-muted">{roleFor(s, role) === 'player' || !staff ? `${s.members} members` : s.type}</div>
                    </div>
                  </div>
                </Table.Cell>
                <Table.Cell><StateChip state={s.state} /></Table.Cell>
                <Table.Cell className="text-muted whitespace-nowrap">{staff ? machineLabel(s) : s.owner}</Table.Cell>
                <Table.Cell className="whitespace-nowrap">{s.state !== 'running' ? <span className="text-muted">—</span> : <span><span className="text-foreground">{s.players}</span><span className="text-muted"> of {s.max}</span></span>}</Table.Cell>
                <Table.Cell className="text-muted">{s.version}</Table.Cell>
                {address ? <Table.Cell><span className="font-mono text-[12.5px] text-muted whitespace-nowrap">{s.address}</span></Table.Cell> : null}
                <Table.Cell><div className="flex justify-end"><ServerMenu s={s} /></div></Table.Cell>
              </Table.Row>
            ))}
          </Table.Body>
        </Table.Content>
      </Table.ScrollContainer>
    </Table>
  );
}

export function ServerCards({ list }: { list: Server[] }) {
  const href = useHref();
  return (
    <div className="md:hidden space-y-2">
      {list.map((s) => (
        <a key={s.id} href={href(`/s/${s.id}/overview`)} className="flex items-center gap-3 rounded-2xl border border-border bg-surface p-3">
          <PixelIcon kind={s.icon} size={36} />
          <div className="min-w-0 flex-1">
            <div className="font-medium text-sm truncate">{s.name}</div>
            <div className="text-xs text-muted">{s.state === 'unavailable' ? `${machineLabel(s)} is off` : `${s.players} of ${s.max} playing`}</div>
          </div>
          <StateChip state={s.state} />
        </a>
      ))}
    </div>
  );
}

function StatStrip({ list }: { list: Server[] }) {
  const me = useMe();
  const run = list.filter((s) => s.state === 'running');
  const off = list.find((s) => s.state === 'unavailable');
  const playing = run.reduce((n, s) => n + s.players, 0);
  const ids = list.map((s) => s.id);
  const inMine = players.filter((p) => p.servers.some((x) => ids.includes(x)));
  const run2 = list.filter((s) => s.myRole !== 'player').map((s) => s.id);
  const people = players.filter((p) => p.name !== me.java && p.role !== 'pending' && p.servers.some((x) => run2.includes(x))).length;
  const pending = inMine.filter((p) => p.role === 'pending').length;
  const items = [
    { k: 'Playing now', v: String(playing), d: isReal ? (peopleToday(ids).peak ? `${peopleToday(ids).peakText.replace(' at', ' today, at')}` : 'Nobody has played yet today') : 'Peak 7 today, 2 more than yesterday' },
    { k: 'Running', v: `${run.length} of ${list.length}`, d: off ? `${off.name}: ${machineLabel(off)} is off` : run.length < list.length ? `${list.length - run.length} stopped` : list.length === 1 ? 'Running' : list.length === 2 ? 'Both running' : 'All running' },
    isReal ? { k: 'Last backup', ...lastBackup(ids) } : { k: 'Last backup', v: '4:00 am', d: list.some((s) => s.id === 'sky') ? 'Copied off the machine for 2 of 3 servers' : 'Copied to External drive' },
    { k: 'Members', v: String(people), d: pending ? `${pending} still ${pending === 1 ? 'needs' : 'need'} an invite` : isReal ? 'Besides you' : 'Across your servers' },
  ];
  return (
    <div className="grid grid-cols-3 xl:grid-cols-4 gap-2 md:gap-3 mb-6">
      {items.map((i, n) => (
        <div key={i.k} className={cx(n === 3 && 'hidden xl:block', 'rounded-2xl border border-border bg-surface px-3 py-3 md:px-5 md:py-4 min-w-0')}>
          <div className="text-xs text-muted truncate">{i.k}</div>
          <div className="text-lg md:text-2xl font-semibold tracking-tight mt-1 text-foreground">{i.v}</div>
          <div className="text-xs text-muted mt-1 hidden md:block">{i.d}</div>
        </div>
      ))}
    </div>
  );
}

function NeedsYou() {
  const { openDialog, go, role } = useNav();
  if (isReal) return <RealNeedsYou />;
  const all = [
    { t: '3 mod updates passed a test start', s: 'Maple Valley SMP', a: 'Review', on: () => openDialog('D-80', { dx: 'maple' }) },
    { t: 'McManager on Oracle Cloud is out of date', s: '5.9.2 → 6.0.0 · about 2 min', a: 'Update', on: () => openDialog('D-161', { dx: 'oracle' }), owner: true },
    { t: 'Kat_builds asked for a new invite', s: 'Invite expired yesterday · Maple Valley', a: 'Send invite', on: () => openDialog('D-30', { dx: 'maple', ds: 'name' }) },
    { t: 'Skyblock has no copy outside Oracle Cloud', s: 'If that machine is lost, so is the world', a: 'Set up', on: () => go('/s/sky/backups/destinations'), owner: true },
  ];
  const items = all.filter((i) => role === 'owner' || !('owner' in i));
  return (
    <Panel title={<span className="flex items-center gap-2">Needs you <span className="min-w-5 h-5 px-1.5 rounded-full text-[11px] font-semibold grid place-items-center text-white" style={{ background: 'var(--notif)' }}>{items.length}</span></span>} pad={false}>
      <ul className="divide-y divide-border">
        {items.map((i) => (
          <li key={i.t} className="flex items-center gap-3 px-5 py-3">
            <div className="min-w-0 flex-1">
              <div className="text-sm text-foreground">{i.t}</div>
              <div className="text-xs text-muted mt-0.5">{i.s}</div>
            </div>
            <Button size="sm" variant="secondary" onPress={i.on}>{i.a}</Button>
          </li>
        ))}
      </ul>
    </Panel>
  );
}

function OnlineNow({ list }: { list: Server[] }) {
  const { openDialog } = useNav();
  const ids = list.map((s) => s.id);
  const on = players.filter((p) => p.online && p.server && ids.includes(p.server));
  const n = new Set(on.map((p) => p.server)).size;
  return (
    <Panel title="Online now" sub={`${on.length} ${on.length === 1 ? 'person' : 'people'} on ${n} ${n === 1 ? 'server' : 'servers'}`} pad={false}>
      <ul className="pb-2">
        {on.map((p) => (
          <li key={p.name}>
            <button type="button" onClick={() => openDialog('D-110', { dx: p.name })} className="w-full flex items-center gap-3 px-5 py-2 hover:bg-default/50 text-left">
              <Head name={p.name} color={p.color} size={24} ring />
              <span className="flex-1 min-w-0 text-sm truncate">{p.name}</span>
              <span className="text-xs text-muted whitespace-nowrap">{SHORT[p.server!] ?? servers.find((s) => s.id === p.server)?.name}</span>
            </button>
          </li>
        ))}
      </ul>
    </Panel>
  );
}

function Lately({ list }: { list: Server[] }) {
  const me = useMe();
  const ids = list.map((s) => s.id);
  return (
    <Panel title="Lately" pad={false}>
      <ul className="px-5 pb-4 space-y-3">
        {lately.filter((a) => ids.includes(a.server)).map((a, i) => (
          <li key={i} className="text-sm">
            <span className="font-medium text-foreground">{a.who === me.java ? 'You' : a.who}</span> <span className="text-foreground/80">{a.text}</span>
            <div className="text-xs text-muted mt-0.5">{a.t}</div>
          </li>
        ))}
      </ul>
    </Panel>
  );
}

/** Home's big card in the desktop app: the busiest server, its real map and today's players. */
function RealSpotlight() {
  const { openDialog, go } = useNav();
  const id = featured();
  const s = servers.find((x) => x.id === id);
  if (!s) return null;
  const pt = peopleToday([s.id]);
  return (
    <Panel className="mb-6" pad={false}>
      <div className="grid md:grid-cols-[1.25fr_1fr]">
        <a href="#" onClick={(e) => { e.preventDefault(); go(`/s/${s.id}/map`); }} className="relative block h-[220px] md:h-auto md:min-h-[240px] overflow-hidden bg-[#1d2a1f]" aria-label={`Open the map of ${s.name}`}>
          <RealMap id={s.id} className="absolute inset-0" />
          <span className="absolute left-3 top-3 inline-flex items-center gap-1.5 rounded-full bg-black/70 text-white text-xs px-2.5 h-6">
            {s.state === 'running' && <span className="size-1.5 rounded-full bg-[#4ade80]" aria-hidden />} {s.state === 'running' ? 'Live · Overworld' : 'Overworld'}
          </span>
        </a>
        <div className="p-5 flex flex-col">
          <div className="flex items-center gap-3">
            <PixelIcon kind={s.icon} size={36} />
            <div className="min-w-0 flex-1">
              <div className="font-semibold text-foreground truncate">{s.name}</div>
              <div className="text-xs text-muted">{servers.length > 1 ? 'Busiest now · ' : ''}{s.players} of {s.max} playing</div>
            </div>
            <StateChip state={s.state} />
          </div>
          <div className="mt-5 flex-1 flex flex-col min-h-[120px]">
            <div className="flex items-baseline justify-between">
              <span className="text-xs text-muted">Players today</span>
              <span className="text-xs text-muted">{pt.peakText}</span>
            </div>
            <AreaChart data={pt.data.length > 1 ? pt.data : [0, ...pt.data]} height={96} fill labels={['12 am', 'Now']} ariaLabel={`Players today, ${pt.peakText.toLowerCase()}`} />
          </div>
          <div className="flex gap-2 pt-4">
            {s.state === 'running' && <Button variant="secondary" onPress={() => openDialog('D-50', { dx: s.id })}><Play className="size-4" /> Play</Button>}
            <Button variant="tertiary" onPress={() => go(`/s/${s.id}/map`)}>Open map</Button>
          </div>
        </div>
      </div>
    </Panel>
  );
}

function RealNeedsYou() {
  const { openDialog, go } = useNav();
  const items = needsYou();
  if (!items.length) return null;
  const act = (i: (typeof items)[number]) => {
    if (i.kind === 'update') openDialog('D-80', { dx: i.server });
    else if (i.kind === 'crash') go(`/s/${i.server}/activity`);
    else go(`/s/${i.server}/backups`);
  };
  return (
    <Panel title={<span className="flex items-center gap-2">Needs you <span className="min-w-5 h-5 px-1.5 rounded-full text-[11px] font-semibold grid place-items-center text-white" style={{ background: 'var(--notif)' }}>{items.length}</span></span>} pad={false}>
      <ul className="divide-y divide-border">
        {items.map((i) => (
          <li key={i.t} className="flex items-center gap-3 px-5 py-3">
            <div className="min-w-0 flex-1"><div className="text-sm text-foreground">{i.t}</div><div className="text-xs text-muted mt-0.5">{i.s}</div></div>
            <Button size="sm" variant="secondary" onPress={() => act(i)}>{i.a}</Button>
          </li>
        ))}
      </ul>
    </Panel>
  );
}

function Spotlight() {
  const { openDialog, go } = useNav();
  if (isReal) return <RealSpotlight />;
  return (
    <Panel className="mb-6" pad={false}>
      <div className="grid md:grid-cols-[1.25fr_1fr]">
        <a href="#" onClick={(e) => { e.preventDefault(); go('/s/maple/map'); }} className="relative block h-[220px] md:h-auto md:min-h-[240px] overflow-hidden" aria-label="Open the live map of Maple Valley SMP">
          <MapView w={64} h={36} seed={7} players={MAP_PLAYERS.map((p) => ({ ...p, trail: undefined }))} ariaLabel="Live map: 3 players near spawn" />
          <span className="absolute left-3 top-3 inline-flex items-center gap-1.5 rounded-full bg-black/70 text-white text-xs px-2.5 h-6">
            <span className="size-1.5 rounded-full bg-[#4ade80]" aria-hidden /> Live · Overworld
          </span>
        </a>
        <div className="p-5 flex flex-col">
          <div className="flex items-center gap-3">
            <PixelIcon kind="grass" size={36} />
            <div className="min-w-0 flex-1">
              <div className="font-semibold text-foreground">Maple Valley SMP</div>
              <div className="text-xs text-muted">Busiest today · 3 of 20 playing</div>
            </div>
            <StateChip state="running" />
          </div>
          <div className="mt-5 flex-1 flex flex-col min-h-[120px]">
            <div className="flex items-baseline justify-between">
              <span className="text-xs text-muted">Players today</span>
              <span className="text-xs text-muted">Peak 7 at 8 pm</span>
            </div>
            <AreaChart data={PEOPLE_TODAY} height={96} fill labels={['12 am', '6 am', '12 pm', '6 pm', 'Now']} ariaLabel="Players today, peak 7 at 8 pm" />
          </div>
          <div className="flex gap-2 pt-4">
            <Button variant="secondary" onPress={() => openDialog('D-50', { dx: 'maple' })}><Play className="size-4" /> Play</Button>
            <Button variant="tertiary" onPress={() => go('/s/maple/map')}>Open map</Button>
          </div>
        </div>
      </div>
    </Panel>
  );
}

function HomeSkeleton() {
  return (
    <Shell>
      <Skeleton className="h-8 w-40 rounded-lg" /><Skeleton className="h-4 w-72 rounded-lg mt-2 mb-6" />
      <div className="grid grid-cols-3 xl:grid-cols-4 gap-3 mb-6">{[0, 1, 2, 3].map((i) => <Skeleton key={i} className={cx('h-24 rounded-2xl', i === 3 && 'hidden xl:block')} />)}</div>
      <div className="grid lg:grid-cols-[1fr_320px] 2xl:grid-cols-[1fr_380px] gap-6">
        <div className="space-y-4">
          <div className="grid md:grid-cols-[1.25fr_1fr] gap-4"><Skeleton className="h-60 rounded-2xl" /><Skeleton className="h-60 rounded-2xl hidden md:block" /></div>
          {[0, 1, 2, 3].map((i) => <Skeleton key={i} className="h-12 rounded-xl" />)}
          <Skeleton className="h-52 rounded-2xl" />
        </div>
        <div className="space-y-4"><Skeleton className="h-56 rounded-2xl" /><Skeleton className="h-48 rounded-2xl" /></div>
      </div>
    </Shell>
  );
}

const neutralIcon = 'size-10 rounded-xl grid place-items-center mb-4 bg-default text-foreground';

export function HomeScreen() {
  const { role, route, go, openDialog } = useNav();
  const me = useMe();
  const mine = useMyServers();
  const empty = route.q.get('empty');
  const staff = isStaff(role);
  const today = isReal ? new Date().toLocaleDateString(undefined, { weekday: 'long', month: 'long', day: 'numeric' }) : 'Saturday, December 19';

  if (route.q.get('v') === 'loading') return <HomeSkeleton />;

  if (empty === 'new') {
    return (
      <Shell>
        <PageHeader title={`Welcome, ${me.name}`} sub="Pick one. You can do the rest later" />
        <div className="grid md:grid-cols-3 gap-3">
          {[
            { i: <HardDrive className="size-5" />, t: 'Host a server on this PC', d: 'Friends join from anywhere. No router setup.', to: '/host/check', rec: true },
            { i: <LogIn className="size-5" />, t: 'Join a friend’s server', d: 'Got an invite link or code? Start here.', to: '/join/code' },
            { i: <ServerIcon className="size-5" />, t: 'Connect a machine I already run', d: 'A spare PC or a cloud machine that stays on', to: '/connect/where' },
          ].map((c) => (
            <button key={c.t} type="button" onClick={() => go(c.to)} className="text-left rounded-2xl border border-border bg-surface p-5 hover:bg-default/40 outline-none focus-visible:ring-2 focus-visible:ring-focus flex flex-col items-start">
              <div className={neutralIcon}>{c.i}</div>
              <div className="font-semibold text-foreground flex items-center gap-2 flex-wrap">{c.t}{c.rec && <Chip size="sm" color="success" variant="soft">Most people start here</Chip>}</div>
              <div className="text-sm text-muted mt-1">{c.d}</div>
              {c.rec && <span className="mt-4 inline-flex items-center gap-1.5 h-9 px-4 rounded-full text-sm font-medium text-white" style={{ background: 'var(--brand)' }}>Get started <ArrowRight className="size-4" aria-hidden /></span>}
            </button>
          ))}
        </div>
      </Shell>
    );
  }
  if (empty === 'player') {
    return (
      <Shell>
        <PageHeader title="Home" sub={today} />
        <Panel><Empty icon={<LayoutGrid className="size-6" />} title="Servers you join show up here" body="Ask a friend for an invite link or code." action={<Button variant="primary" onPress={() => go('/join/code')}>Join with code</Button>} /></Panel>
      </Shell>
    );
  }
  if (empty === 'off') {
    return (
      <Shell>
        <PageHeader title="Home" sub={today} />
        <Callout tone="warning" title="Your machines are off" className="mb-6">Jordan’s PC (9:42 pm) and Oracle Cloud (9:40 pm) are offline. Sam’s PC is off too. Nothing is lost.</Callout>
        <ServersTable list={servers.map((s) => ({ ...s, state: 'unavailable', players: 0 }))} address={false} />
        <ServerCards list={servers.map((s) => ({ ...s, state: 'unavailable', players: 0 }))} />
      </Shell>
    );
  }

  if (role === 'player') {
    return (
      <Shell>
        <PageHeader title={`Hi, ${me.name}`} sub={`${today} · 2 friends are playing`} actions={<Button variant="secondary" onPress={() => go('/join/code')}><LogIn className="size-4" /> Join with code</Button>} />
        <Callout tone="info" title="Maple Valley SMP restarts at 4:00 am for updates" className="mb-6">About a minute, with a warning in game.</Callout>
        <div className="grid md:grid-cols-2 xl:grid-cols-3 gap-3 mb-6">
          {mine.map((s, i) => (
            <Panel key={s.id} pad={false}>
              <div className="flex items-center gap-3 p-5">
                <PixelIcon kind={s.icon} size={44} />
                <div className="min-w-0 flex-1">
                  <div className="font-semibold text-foreground truncate">{s.name}</div>
                  <div className="text-xs text-muted mt-0.5">{s.state === 'unavailable' ? `${machineLabel(s)} is off · usually on ${s.usualHours}` : `${s.players} playing · on ${machineLabel(s)}`}</div>
                </div>
                <StateChip state={s.state} />
              </div>
              <div className="flex gap-2 px-5 pb-5">
                {s.state === 'running'
                  ? <Button variant={i === 0 ? 'primary' : 'secondary'} onPress={() => openDialog('D-50', { dx: s.id })}><Play className="size-4" /> Play</Button>
                  : <Button variant="secondary" onPress={() => toast('We’ll tell you when Sam’s Survival is up', { description: 'This device checks every few minutes.' })}><Bell className="size-4" /> Tell me when it’s up</Button>}
                <Button variant="tertiary" onPress={() => go(`/s/${s.id}/overview`)}>Open</Button>
              </div>
            </Panel>
          ))}
        </div>
        <div className="grid xl:grid-cols-[1fr_380px] gap-6 items-start">
          <HomeStats list={mine} />
          <div className="space-y-3">
          <Panel title="People you follow" pad={false}>
            <ul className="pb-2">
              {players.filter((p) => ['Pi_Crafter', 'Jordan_Builds'].includes(p.name)).map((p) => (
                <li key={p.name} className="flex items-center gap-3 px-5 py-2">
                  <Head name={p.name} color={p.color} size={24} ring />
                  <span className="flex-1 text-sm truncate">{p.name}</span>
                  <span className="text-xs text-muted">Playing on Maple Valley</span>
                </li>
              ))}
            </ul>
          </Panel>
          <Panel title="Coming up" pad={false}>
            <ul className="px-5 pb-4 space-y-3 text-sm">
              <li>Restart at 4:00 am<div className="text-xs text-muted">Maple Valley SMP · about 1 min</div></li>
              <li>Sam’s PC usually on at 4 pm<div className="text-xs text-muted">Sam’s Survival</div></li>
            </ul>
          </Panel>
          <Panel title="Lately" pad={false}>
            <ul className="px-5 pb-4 space-y-3 text-sm">
              <li>You played <span className="font-medium">{(() => { const h = statsOf('maple', me.java)?.week[5] ?? 0; return `${Math.floor(h)} h ${Math.round((h % 1) * 60)} min`; })()}</span> yesterday<div className="text-xs text-muted">Maple Valley SMP</div></li>
              <li>Pi_Crafter passed you in blocks mined this week<div className="text-xs text-muted">Leaderboard · 2 h ago</div></li>
            </ul>
          </Panel>
          </div>
        </div>
      </Shell>
    );
  }

  return (
    <Shell>
      <PageHeader title="Home" sub={role === 'owner' || role === 'admin' ? today : (() => { const r = mine.filter((x) => x.state === 'running' && x.players > 0); const n = r.reduce((t, x) => t + x.players, 0); return `${today} · ${n} ${n === 1 ? 'person' : 'people'} playing on ${r.length} ${r.length === 1 ? 'server' : 'servers'}`; })()}
        actions={role === 'owner' || role === 'admin' ? <Button variant="primary" onPress={() => go('/create?step=1')}><Plus className="size-4" /> New server</Button> : undefined} />
      {staff && role !== 'moderator' && <StatStrip list={mine} />}
      <div className="grid lg:grid-cols-[1fr_320px] 2xl:grid-cols-[1fr_380px] gap-6">
        <div className="min-w-0">
          {isReal && <><HostRequests /><MyAsks /></>}
          <Spotlight />
          <div className="flex items-center justify-between mb-2">
            <h2 className="text-sm font-semibold">Your servers</h2>
            <a href="#/servers" onClick={(e) => { e.preventDefault(); go('/servers'); }} className="text-xs text-muted hover:text-foreground">See all</a>
          </div>
          <ServersTable list={mine} address={false} />
          <ServerCards list={mine} />
          <HomeStats list={mine} compact className="mt-6" />
        </div>
        <div className="space-y-4">
          {(role === 'owner' || role === 'admin') && <NeedsYou />}
          <OnlineNow list={mine} />
          <Lately list={mine} />
        </div>
      </div>
    </Shell>
  );
}

export function ServersScreen() {
  const { role, go } = useNav();
  const mine = useMyServers();
  return (
    <Shell>
      <PageHeader title="Servers" sub={`${mine.length} ${mine.length === 1 ? 'server' : 'servers'} · ${mine.filter((s) => s.state === 'running').length} running`}
        actions={<>
          {!isReal && <Button variant="secondary" onPress={() => go('/join/code')}><LogIn className="size-4" /> Join with code</Button>}
          {role === 'owner' && <Button variant="primary" onPress={() => go('/create?step=1')}><Plus className="size-4" /> New server</Button>}
        </>} />
      <ServersTable list={mine} />
      <ServerCards list={mine} />
      {role === 'owner' && (
        <div className="mt-4 flex flex-wrap gap-2 text-sm">
          <Button variant="ghost" size="sm" onPress={() => go('/import/folder')}><Download className="size-4" /> Bring in a world or server I already have</Button>
          {!isReal && <Button variant="ghost" size="sm" onPress={() => go('/restore-backup')}><CloudUpload className="size-4" /> Bring back a server from a backup</Button>}
        </div>
      )}
      {isReal && <PlayOn always />}
    </Shell>
  );
}

export function GlobalPlayersScreen() {
  const { openDialog } = useNav();
  return (
    <Shell>
      <PageHeader title="Players" sub={`Everyone on servers you run · ${players.length} people`} actions={<Button variant="secondary" onPress={() => openDialog('D-30', { ds: 'pick' })}><UserPlus className="size-4" /> Invite people…</Button>} />
      <div className="max-w-[1200px]"><Table variant="secondary">
        <Table.ScrollContainer>
          <Table.Content aria-label="All players" onRowAction={(k) => openDialog('D-110', { dx: String(k) })}>
            <Table.Header>
              <Table.Column isRowHeader>Player</Table.Column>
              <Table.Column>Servers</Table.Column>
              <Table.Column>{isReal ? (servers.length === 1 ? `Role on ${servers[0].name}` : 'Role') : 'Role on Maple Valley'}</Table.Column>
              <Table.Column>Status</Table.Column>
              <Table.Column>Playtime</Table.Column>
            </Table.Header>
            <Table.Body>
              {players.map((p) => (
                <Table.Row key={p.name} id={p.name} className="cursor-pointer">
                  <Table.Cell><div className="flex items-center gap-3"><Head name={p.name} color={p.color} size={26} ring /><span className="font-medium">{p.name}</span>{p.edition === 'Bedrock' && <Chip size="sm" variant="soft">Bedrock</Chip>}</div></Table.Cell>
                  <Table.Cell className="text-muted">{p.servers.filter((x) => x !== 'sam').map((x) => servers.find((s) => s.id === x)?.name).join(', ')}</Table.Cell>
                  <Table.Cell><RoleChip role={p.role} /></Table.Cell>
                  <Table.Cell><span className="inline-flex items-center gap-1.5 text-sm"><span className={cx('size-2 rounded-full', p.online ? 'bg-success' : 'border border-muted')} aria-hidden />{p.online ? 'Playing' : `Last seen ${p.lastSeen}`}</span></Table.Cell>
                  <Table.Cell>{p.playtime}</Table.Cell>
                </Table.Row>
              ))}
            </Table.Body>
          </Table.Content>
        </Table.ScrollContainer>
      </Table></div>
    </Shell>
  );
}

const isOlder = (t: string) => (isReal ? !/ago$|^Just now$/.test(t) : t === 'Yesterday');

export function NotificationsScreen() {
  const { role, route, setQ, openDialog, go } = useNav();
  const filter = route.q.get('f') ?? 'all';
  const empty = route.q.get('empty');
  const loading = route.q.get('v') === 'loading';
  const list = notifications.filter((n) => (role === 'owner' ? true : !['update', 'host'].includes(n.kind))).filter((n) => filter === 'all' || n.action);
  const act = (id: string) => {
    if (id === 'n1') openDialog('D-80', { dx: 'maple' });
    if (id === 'n2') openDialog('D-161', { dx: 'oracle' });
  };
  const none = !!empty || list.length === 0;
  const [clearAsk, setClearAsk] = useState(false);
  return (
    <Shell>
      {clearAsk && <Confirm title="Clear all notifications?" body="They’re removed from the list on every server. Problems that still need you show up again." action="Clear all" onCancel={() => setClearAsk(false)}
        onConfirm={async () => { setClearAsk(false); await Promise.all(servers.map((x) => agent(x.id, 'POST', 'notifications/clear', {}).catch(() => {}))); refreshNow(); toast.success('Cleared'); }} />}
      <PageHeader title="Notifications"
        actions={<>
          <Button variant="ghost" onPress={() => go('/settings/notifications')}><Bell className="size-4" /> Settings</Button>
          <Button variant="secondary" isDisabled={none || (isReal && !list.some((n) => n.unread))} onPress={() => isReal ? markAllRead(servers.map((x) => x.id)) : toast.success('All caught up')}><CheckCheck className="size-4" /> Mark all read</Button>
          {isReal && <Button variant="tertiary" isDisabled={none} onPress={() => setClearAsk(true)}>Clear all</Button>}
        </>} />
      <div className="grid xl:grid-cols-[minmax(0,860px)_340px] 2xl:grid-cols-[minmax(0,860px)_380px] gap-6 items-start">
      <div className="min-w-0">
        <div className="mb-4">
          <Seg label="Filter" value={filter} onChange={(v) => setQ('f', v === 'all' ? null : v)} items={[{ id: 'all', label: 'All' }, { id: 'action', label: 'Needs action' }]} />
        </div>
        {loading ? <div className="space-y-2">{[0, 1, 2, 3].map((i) => <Skeleton key={i} className="h-20 rounded-2xl" />)}</div> : none ? (
          <Panel><Empty icon={<CheckCheck className="size-6" />} title="You’re all caught up" body="New things from your servers show up here" /></Panel>
        ) : (
          <div className="space-y-6">
            {([['Today', list.filter((n) => !isOlder(n.t))], ['Earlier', list.filter((n) => isOlder(n.t))]] as const).map(([label, items]) => items.length > 0 && (
              <section key={label}>
                <h2 className="text-xs font-medium text-muted mb-2">{label}</h2>
                <Panel pad={false}>
                  <ul className="divide-y divide-border">
                    {items.map((n) => {
                      const s = servers.find((x) => x.id === n.server)!;
                      return (
                        <li key={n.id} className="flex flex-wrap sm:flex-nowrap items-start gap-3 px-5 py-4">
                          <PixelIcon kind={s.icon} size={28} className="mt-0.5" />
                          <div className="min-w-0 flex-1">
                            <div className="flex items-center gap-2">
                              {n.unread && <span className="size-2 rounded-full shrink-0" style={{ background: 'var(--notif)' }} aria-hidden />}
                              <span className={cx('text-sm', n.unread ? 'font-semibold text-foreground' : 'text-foreground')}>{n.unread && <span className="sr-only">Unread: </span>}{n.title}</span>
                            </div>
                            <div className="text-sm text-muted mt-0.5">{n.body}</div>
                            <div className="text-xs text-muted mt-1">{s.name} · {n.t}</div>
                          </div>
                          {n.action && <div className="max-sm:basis-full max-sm:pl-10 shrink-0"><Button size="sm" variant="secondary" onPress={() => act(n.id)}>{n.action}</Button></div>}
                        </li>
                      );
                    })}
                  </ul>
                </Panel>
              </section>
            ))}
          </div>
        )}
      </div>
      {isReal ? <div className="hidden xl:block space-y-4"><RealAlerts ids={servers.map((x) => x.id)} /></div> : <div className="hidden xl:block space-y-4">
        <Panel title="You get" action={<a href="#/settings/notifications" onClick={(e) => { e.preventDefault(); go('/settings/notifications'); }} className="text-xs text-muted hover:text-foreground">Change</a>}>
          <ul className="space-y-2 text-sm">
            {(role === 'owner' ? [['Crashes and problems', 'All servers'], ['Updates to approve', 'All servers'], ['New members', 'All servers'], ['Backups', 'Only failures'], ['People you follow', 'On']] : [['Restarts and downtime', 'Your servers'], ['People you follow', 'pi, Jordan'], ['Leaderboard changes', 'Weekly']]).map(([k, v]) => (
              <li key={k} className="flex justify-between gap-3"><span>{k}</span><span className="text-muted text-right">{v}</span></li>
            ))}
          </ul>
        </Panel>
        <Panel title="Quiet hours">
          <div className="text-sm">11 pm – 8 am</div>
          <p className="text-xs text-muted mt-1">Only crashes come through</p>
        </Panel>
        <Panel title="Devices" pad={false}>
          <ul className="px-5 pb-4 space-y-2 text-sm">
            <li className="flex justify-between"><span>This PC</span><span className="text-muted">On</span></li>
            <li className="flex justify-between"><span>{role === 'owner' ? 'Galaxy A13' : 'Phone'}</span><span className="text-muted">{role === 'owner' ? 'On' : 'Not added'}</span></li>
          </ul>
        </Panel>
      </div>}
      </div>
    </Shell>
  );
}
