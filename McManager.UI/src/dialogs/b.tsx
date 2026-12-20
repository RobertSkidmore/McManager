import { Button, Checkbox, Input, Label, SearchField, Tabs, TextArea, TextField, toast } from '@heroui/react';
import { useEffect, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { ArrowRight, Ban, Bell as BellIcon, ChevronRight, Home as HomeIcon, Map as MapIcon, Settings as SettingsIcon, Server as ServerSm, Shield, Bell, BellRing, Crown, DoorOpen, Download, Eraser, LogOut, MapPin, MessageSquare, MicOff, Play, Plus, RefreshCw, RotateCcw, Search, Server as ServerIcon, Shuffle, Star, Trash2, UserMinus, UserPlus, Users, LogIn, Smartphone, Link2, Info, LogIn as LogInIcon, Monitor as MonitorIcon, Cloud as CloudIcon, Laptop as LaptopIcon, Scissors } from 'lucide-react';
import { useNav } from '../lib/router';
import { machineById, players, roles, serverById, servers } from '../data/mock';
import { useMe } from '../lib/me';
import { roleFor, useMyServers } from '../screens/home';
import { can, roleLabel } from '../lib/perm';
import { Head, PixelIcon, QR } from '../components/art';
import { Callout, CloseBtn, Dlg, KV, Sel, Seg, Side, Steps, Sw, TypeToConfirm, cx } from '../components/ui';
import { RoleChip } from '../screens/server2';
import { fmt, statsOf } from '../data/stats';
import { isReal, me as realMe } from '../real/api';
import { RealPlayerSheet } from '../real/RealPlayerSheet';

/* D-110 Player drawer */
export function D110() {
  if (isReal) return <RealPlayerSheet />;
  const { route, role, openDialog, go } = useNav();
  const me = useMe();
  const raw = route.q.get('dx') ?? 'MossyMiner';
  const name = raw === 'self' ? me.java : raw;
  const p = players.find((x) => x.name === name) ?? players[2];
  const self = p.name === me.java;
  const mine = route.q.get('ds') === 'mydata' || self;
  const [tab, setTab] = useState(route.q.get('ds') === 'history' ? 'history' : route.q.get('ds') === 'mydata' ? 'mydata' : 'overview');
  const staff = can(role, 'history');
  const loading = route.q.get('v') === 'loading';
  const [follow, setFollow] = useState(p.name === 'MossyMiner');
  return (
    <Side title={p.name} width="w-[560px]"
      header={
        <div className="flex items-center gap-4 pr-8">
          <Head name={p.name} color={p.color} size={52} ring />
          <div className="min-w-0 flex-1">
            <div className="flex items-center gap-2"><h2 className="text-lg font-semibold truncate">{p.name}{self && <span className="text-muted font-normal"> (you)</span>}</h2></div>
            <div className="flex items-center gap-2 mt-1 text-sm text-muted flex-wrap">
              <RoleChip role={p.role} /><span>{p.edition}</span><span aria-hidden>·</span>
              <span className="inline-flex items-center gap-1.5"><span className={cx('size-2 rounded-full', p.online ? 'bg-success' : 'border border-muted')} aria-hidden />{p.online ? 'Playing now' : `Last seen ${p.lastSeen}`}</span>
            </div>
          </div>
          {!self && <Button size="sm" variant={follow ? 'secondary' : 'tertiary'} onPress={() => { setFollow(!follow); toast(follow ? `Stopped following ${p.name}` : `You’ll be told when ${p.name} comes online`); }} aria-pressed={follow}><Star className={cx('size-4', follow && 'fill-current text-warning')} aria-hidden /> {follow ? 'Following' : 'Follow'}</Button>}
        </div>
      }
      footer={!self && can(role, 'kick') ? (
        <div className="flex flex-wrap gap-2 w-full">
          <Button size="sm" variant="secondary"><MessageSquare className="size-4" /> Message</Button>
          {p.online && <Button size="sm" variant="secondary" onPress={() => openDialog('D-111', { dx: p.name })}><DoorOpen className="size-4" /> Kick</Button>}
          <Button size="sm" variant="secondary" onPress={() => openDialog('D-112', { dx: p.name })}><MicOff className="size-4" /> Mute</Button>
          <Button size="sm" variant="danger-soft" onPress={() => openDialog('D-113', { dx: p.name })}><Ban className="size-4" /> Ban…</Button>
          {can(role, 'members.remove') && <Button size="sm" variant="danger-soft" onPress={() => openDialog('D-114', { dx: p.name })}><UserMinus className="size-4" /> Remove…</Button>}
        </div>
      ) : mine && role !== 'owner' ? <div className="flex w-full"><Button size="sm" variant="danger-soft" onPress={() => openDialog('D-190', { dx: 'maple' })}><DoorOpen className="size-4" /> Leave server…</Button></div> : undefined}>
      {can(role, 'roles.change') && !self && p.role !== 'owner' && (
        <div className="mb-4 grid grid-cols-[auto_1fr] items-center gap-3"><Label className="text-sm text-muted">Role</Label><Sel label="Role" ariaOnly defaultKey={p.role === 'pending' ? 'player' : p.role} items={[{ id: 'moderator', label: 'Moderator' }, { id: 'builder', label: 'Builder' }, { id: 'player', label: 'Player' }, ...(role === 'owner' ? [{ id: 'admin', label: 'Admin' }] : [])]} /></div>
      )}
      <Tabs selectedKey={tab} onSelectionChange={(k) => setTab(String(k))}>
        <Tabs.ListContainer><Tabs.List aria-label="Player sections">
          <Tabs.Tab id="overview">Overview<Tabs.Indicator /></Tabs.Tab>
          {staff && !self ? <Tabs.Tab id="history">History<Tabs.Indicator /></Tabs.Tab> : null}
          {staff && !self ? <Tabs.Tab id="notes">Notes<Tabs.Indicator /></Tabs.Tab> : null}
          {self ? <Tabs.Tab id="mydata">My data<Tabs.Indicator /></Tabs.Tab> : null}
        </Tabs.List></Tabs.ListContainer>
        <Tabs.Panel id="overview" className="pt-4">
          {loading ? <div className="grid grid-cols-2 gap-3">{[0, 1, 2, 3].map((i) => <div key={i} className="h-16 rounded-xl bg-default animate-pulse" />)}</div> : <>
          <div className="grid grid-cols-2 gap-3 mb-4">
            {[['Playtime', p.playtime], ['Deaths', String(p.deaths)], ['Distance walked', `${p.distanceKm} km`], ['First joined', p.firstJoined]].map(([k, v]) => (
              <div key={k} className="rounded-xl bg-default/50 px-4 py-3"><div className="text-xs text-muted">{k}</div><div className="font-semibold mt-0.5">{v}</div></div>
            ))}
          </div>
          <KV k="Joined with" v={p.joinedVia} /><KV k="Plays on" v={p.edition === 'Bedrock' ? 'Bedrock (phone, console or Windows)' : 'Java (PC)'} /><KV k="Last seen" v={p.online ? 'Playing now' : p.lastSeen} />
          <div className="text-xs text-muted mt-5 mb-1">Recent</div>
          <ul className="text-sm space-y-1.5">
            <li className="flex gap-3"><span className="text-xs text-muted w-14 shrink-0 pt-0.5">9:40 pm</span>Took 12 iron ingots from a chest</li>
            <li className="flex gap-3"><span className="text-xs text-muted w-14 shrink-0 pt-0.5">9:31 pm</span>Broke 38 stone</li>
            <li className="flex gap-3"><span className="text-xs text-muted w-14 shrink-0 pt-0.5">9:02 pm</span>Died: fell from a high place</li>
          </ul>
          </>}
        </Tabs.Panel>
        <Tabs.Panel id="history" className="pt-4">
          <div className="flex flex-wrap gap-2 mb-3">
            <Seg label="Kind" items={[{ id: 'all', label: 'All' }, { id: 'chat', label: 'Chat' }, { id: 'blocks', label: 'Blocks' }, { id: 'items', label: 'Items' }, { id: 'deaths', label: 'Deaths' }, { id: 'mod', label: 'Moderation' }]} />
          </div>
          <div className="grid grid-cols-[1fr_150px] gap-2 mb-3">
            <SearchField aria-label="Search history"><SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Search, e.g. diamond" /></SearchField.Group></SearchField>
            <Sel label="When" ariaOnly defaultKey="today" items={[{ id: 'today', label: 'Today' }, { id: '7', label: 'Last 7 days' }, { id: '30', label: 'Last 30 days' }]} />
          </div>
          <ul className="space-y-0.5">
            {[['9:40 pm', 'Took 12 iron ingots from a chest', 'x 412 · z −120', 'items'], ['9:31 pm', 'Broke 38 stone', 'x 410 · z −118', 'blocks'], ['9:22 pm', '“anyone got spare iron?”', 'Public chat', 'chat'], ['9:02 pm', 'Died: fell from a high place', 'x 380 · z −90', 'death'], ['8:55 pm', 'Joined the game', '', 'join']].map(([t, w, d, k], i) => (
              <li key={i} className="flex items-start gap-3 px-2 py-2 rounded-lg hover:bg-default/50">
                <span className="text-xs text-muted w-14 shrink-0 pt-0.5">{t}</span>
                <div className="flex-1 min-w-0"><div className="text-sm">{w}</div>{d && <div className="text-xs text-muted">{d}</div>}</div>
                {k !== 'chat' && k !== 'join' && <Button size="sm" variant="ghost" onPress={() => go('/s/maple/map?v=rewind')} aria-label={`Show ${d} on the map`}><MapPin className="size-4" /> Map</Button>}
              </li>
            ))}
          </ul>
          <p className="text-xs text-muted mt-3">From Dec 1 · kept 30 days</p>
        </Tabs.Panel>
        <Tabs.Panel id="notes" className="pt-4">
          <TextField className="w-full"><Label>Staff notes</Label><TextArea rows={4} placeholder="Only staff see these." /></TextField>
          <div className="mt-3 rounded-xl bg-default/50 p-3 text-sm"><div className="text-xs text-muted mb-1">Steve_K · Dec 17</div>Kicked for being AFK at the iron farm. Was fine about it.</div>
        </Tabs.Panel>
        <Tabs.Panel id="mydata" className="pt-4 space-y-3">
          <p className="text-sm">What Maple Valley SMP has recorded about {me.java}:</p>
          <KV k="Chat messages" v="1,204" /><KV k="Block changes" v={fmt(Math.round((statsOf('maple', me.java)?.mined ?? 0) * 1.6))} /><KV k="Where you went" v="Your position every 5 seconds, kept 30 days" /><KV k="Private messages" v="Not recorded" />
          <Button variant="secondary" onPress={() => toast('Preparing your data…', { description: 'It downloads as a .zip in a minute.' })}><Download className="size-4" /> Download my data</Button>
        </Tabs.Panel>
      </Tabs>
    </Side>
  );
}

function Mod({ title, icon, children, action, tone = 'default' }: { title: string; icon: ReactNode; children: ReactNode; action: ReactNode; tone?: 'default' | 'danger' | 'warning' }) {
  return <Dlg title={title} icon={icon} iconTone={tone} footer={<><CloseBtn />{action}</>}>{children}</Dlg>;
}
const undo = (msg: string) => toast(msg, { actionProps: { children: 'Undo', variant: 'tertiary' } });

/* D-111 Kick */
export function D111() {
  const n = useNav().route.q.get('dx') ?? 'MossyMiner';
  return (
    <Mod title={`Kick ${n}?`} icon={<DoorOpen className="size-5" />} action={<Button variant="primary" slot="close" onPress={() => toast(`${n} was kicked`, { description: 'They can rejoin straight away.' })}>Kick</Button>}>
      <p>They’re disconnected now and can rejoin straight away.</p>
      <TextField className="w-full"><Label>Reason (shown to them)</Label><Input placeholder="e.g. AFK at the farm" /></TextField>
    </Mod>
  );
}
/* D-112 Mute */
export function D112() {
  const n = useNav().route.q.get('dx') ?? 'MossyMiner';
  return (
    <Mod title={`Mute ${n}?`} icon={<MicOff className="size-5" />} action={<Button variant="primary" slot="close" onPress={() => undo(`${n} is muted for 1 hour`)}>Mute</Button>}>
      <div><Label className="text-sm font-medium block mb-1.5">For</Label><Seg label="Mute length" value="1h" items={[{ id: '10m', label: '10 min' }, { id: '1h', label: '1 hour' }, { id: '1d', label: '1 day' }, { id: 'u', label: 'Until unmuted' }]} /></div>
      <TextField className="w-full"><Label>Reason (shown to them)</Label><Input placeholder="e.g. spamming chat" /></TextField>
    </Mod>
  );
}
/* D-113 Ban */
export function D113() {
  const { route, role } = useNav();
  const n = route.q.get('dx') ?? 'MossyMiner';
  const mod = role === 'moderator';
  const [why, setWhy] = useState('');
  return (
    <Mod title={`Ban ${n}?`} icon={<Ban className="size-5" />} tone="danger" action={<Button variant="danger" slot="close" isDisabled={!why.trim()} onPress={() => toast(`${n} is banned for 1 day`)}>Ban</Button>}>
      <div><Label className="text-sm font-medium block mb-1.5">For</Label>
        <Seg label="Ban length" value="1d" items={[{ id: '1d', label: '1 day' }, { id: '3d', label: '3 days' }, { id: '7d', label: '7 days' }, ...(mod ? [] : [{ id: '30d', label: '30 days' }, { id: 'f', label: 'Forever' }])]} />
        <p className="text-xs text-muted mt-1.5">{mod ? 'Moderators can ban for up to 7 days.' : 'Admins and the owner can ban for any length.'}</p>
      </div>
      <TextField className="w-full" isRequired value={why} onChange={setWhy}><Label>Reason</Label><Input placeholder="e.g. griefing near spawn" /><p className="text-xs text-muted mt-1">Shown in game</p></TextField>
      <Callout tone="info" title="What else happens">They lose access and their invites stop working.</Callout>
    </Mod>
  );
}
/* D-114 Remove */
export function D114() {
  const n = useNav().route.q.get('dx') ?? 'MossyMiner';
  const many = /^\d+$/.test(n);
  return (
    <Mod title={many ? `Remove ${n} people?` : `Remove ${n}?`} icon={<UserMinus className="size-5" />} tone="danger" action={<Button variant="danger" slot="close" onPress={() => toast(many ? `${n} people removed` : `${n} was removed`)}>Remove</Button>}>
      <p>They leave the members list and need a new invite to come back. History is kept 30 days.</p>
    </Mod>
  );
}

/* D-120 Role editor */
const PERMS: [string, [string, string][]][] = [
  ['Server', [['control', 'Start, stop and restart'], ['console.read', 'Read the console'], ['console.send', 'Send console commands'], ['pregen', 'Pre-generate the world']]],
  ['Settings', [['settings', 'Edit server settings'], ['connection', 'Edit how friends connect'], ['roles.manage', 'Manage roles below their own']]],
  ['Players', [['invite', 'Invite players'], ['invite.high', 'Invite with higher roles'], ['kick', 'Kick'], ['mute', 'Mute'], ['ban', 'Ban (up to 7 days)'], ['roles.change', 'Change roles below their own'], ['members.remove', 'Remove members']]],
  ['History & map', [['map.live', 'See the live map'], ['map.rewind', 'Rewind the map'], ['history', 'See player history'], ['chat', 'See public chat'], ['pm', 'See private messages (if recorded)']]],
  ['World', [['backup', 'Back up'], ['restore', 'Restore backups'], ['world.switch', 'Switch worlds'], ['prune', 'Prune'], ['gamerules', 'Edit game rules']]],
  ['Mods & versions', [['mods', 'Add and remove mods'], ['updates', 'Approve updates'], ['upgrade', 'Upgrade Minecraft']]],
];
export function D120() {
  const { route, openDialog } = useNav();
  const id = route.q.get('dx') ?? 'builder';
  const ro = roles.find((r) => r.id === id);
  const isNew = id === 'new';
  const base = new Set(id === 'moderator' ? ['console.read', 'invite', 'kick', 'mute', 'ban', 'map.live', 'map.rewind', 'history', 'chat'] : id === 'player' || isNew ? ['map.live'] : ['map.live', 'gamerules', 'world.switch', 'invite']);
  const [on, setOn] = useState<Set<string>>(base);
  const [color, setColor] = useState<string | null>(isNew ? null : ro?.color ?? '#2f8f9d');
  const [nm, setNm] = useState(isNew ? '' : ro?.name ?? '');
  const lowered = [...base].some((p) => !on.has(p));
  return (
    <Dlg title={isNew ? 'New role' : `Edit ${ro?.name}`} wide
      footer={<>{!isNew && !ro?.preset && <Button variant="danger-soft" className="mr-auto" onPress={() => openDialog('D-121', { dx: id })}><Trash2 className="size-4" /> Delete role…</Button>}{ro?.preset && <Button variant="ghost" className="mr-auto">Reset to default</Button>}<CloseBtn /><Button variant="primary" isDisabled={!nm.trim()} onPress={() => lowered ? openDialog('D-122', { dx: id }) : toast.success(isNew ? `${nm} role created` : 'Role saved')}>{isNew ? 'Create role' : 'Save'}</Button></>}>
      <div className="grid grid-cols-[1fr_auto] gap-4 items-end">
        <TextField className="w-full" value={nm} onChange={setNm}><Label>Name</Label><Input placeholder="e.g. Builder" /></TextField>
        <div><Label className="text-sm font-medium block mb-1.5">Color</Label>
          <div className="flex gap-1.5 h-10 items-center" role="radiogroup" aria-label="Color">
            {([['#5b9a32', 'Green'], ['#2f8f9d', 'Teal'], ['#7851b4', 'Purple'], ['#e0701e', 'Orange'], ['#e0a100', 'Yellow'], ['#c94a6b', 'Pink']] as const).map(([c, cn]) => <button key={c} type="button" role="radio" aria-checked={color === c} aria-label={cn} title={cn} onClick={() => setColor(c)} className={cx('size-6 rounded-full', color === c && 'ring-2 ring-offset-2 ring-offset-background ring-foreground')} style={{ background: c }} />)}
          </div>
        </div>
      </div>
      <div className="rounded-xl bg-default/50 px-4 py-3 text-sm"><span className="font-medium">{isNew ? 'This role' : ro?.name}</span> can {[...on].length ? [...on].slice(0, 4).map((p) => PERMS.flatMap(([, l]) => l).find(([k]) => k === p)?.[1].toLowerCase()).join(', ') : 'only play'}{on.size > 4 ? ` and ${on.size - 4} more` : ''}.</div>
      <div className="grid sm:grid-cols-2 gap-x-6 gap-y-4 max-h-[46vh] overflow-y-auto pr-1 [mask-image:linear-gradient(to_bottom,black_calc(100%-24px),transparent)] pb-4">
        {PERMS.map(([g, list]) => (
          <fieldset key={g}>
            <legend className="text-xs font-semibold text-muted mb-1.5">{g}</legend>
            {list.map(([k, l]) => (
              <Checkbox key={k} isSelected={on.has(k)} onChange={(v) => setOn((s) => { const n = new Set(s); if (v) n.add(k); else n.delete(k); return n; })} className="py-1">
                <Checkbox.Content className="flex items-center gap-2.5"><Checkbox.Control><Checkbox.Indicator /></Checkbox.Control><span className="text-sm">{l}</span></Checkbox.Content>
              </Checkbox>
            ))}
          </fieldset>
        ))}
        <fieldset>
          <legend className="text-xs font-semibold text-muted mb-1.5">Longest ban</legend>
          <Sel label="Longest ban" ariaOnly defaultKey="7" isDisabled={!on.has('ban')} items={[{ id: '1', label: '1 day' }, { id: '7', label: '7 days' }, { id: '30', label: '30 days' }, { id: 'f', label: 'Forever' }]} />
        </fieldset>
        <fieldset className="sm:col-span-2">
          <legend className="text-xs font-semibold text-muted mb-1.5">Notifications they may get</legend>
          <div className="grid sm:grid-cols-2 gap-x-6">
          {['Server stopped unexpectedly', 'Machine went offline', 'Server is back', 'Restart warnings', 'Minecraft version changed', 'People they follow come online', 'Anyone joins or leaves', 'Mod updates ready', 'Someone joined with an invite', 'Invite requests', 'Moderation actions', 'Backup failed or disk full', 'Server is struggling', 'Ownership transfer', 'McManager update ready', 'Pre-generating finished', 'Pruning finished'].map((l, i) => (
            <Checkbox key={l} defaultSelected={i < 6} className="py-1"><Checkbox.Content className="flex items-center gap-2.5"><Checkbox.Control><Checkbox.Indicator /></Checkbox.Control><span className="text-sm">{l}</span></Checkbox.Content></Checkbox>
          ))}
          </div>
        </fieldset>
      </div>
      <p className="text-xs text-muted">You can only give permissions you have yourself.</p>
    </Dlg>
  );
}
/* D-121 Delete role */
export function D121() {
  return (
    <Dlg title="Delete the Builder role?" icon={<Trash2 className="size-5" />} iconTone="danger"
      footer={<><CloseBtn /><Button variant="danger" slot="close">Delete and move 1 person</Button></>}>
      <p>TorchBearer has this role. Move them to:</p>
      <Sel label="Move them to" ariaOnly items={[{ id: 'player', label: 'Player' }, { id: 'moderator', label: 'Moderator' }]} />
    </Dlg>
  );
}
/* D-122 Lower permissions */
export function D122() {
  return (
    <Dlg title="Take away permissions?" icon={<Users className="size-5" />} iconTone="warning"
      footer={<><CloseBtn /><Button variant="danger" slot="close" onPress={() => toast.success('Role saved')}>Take away</Button></>}>
      <p><span className="font-medium">1 person</span> loses this right now:</p>
      <ul className="rounded-xl border border-border divide-y divide-border">
        <li className="flex items-center gap-3 px-4 py-2.5"><Head name="Steve_K" color="#4291a9" size={24} ring /><span className="flex-1 text-sm">Steve_K</span><span className="text-xs text-muted">Read the console</span></li>
      </ul>
    </Dlg>
  );
}

/* D-131 Pair a phone */
export function D131() {
  return (
    <Dlg title="Add your phone" icon={<Smartphone className="size-5" />} size="sm" footer={<CloseBtn>Done</CloseBtn>}>
      <p>Open McManager on your phone, tap <span className="font-medium">More → Add this phone</span> and scan:</p>
      <div className="flex justify-center"><QR size={180} seed="pair-jordan" /></div>
      <div className="rounded-xl bg-default/50 px-4 py-2.5"><div className="text-xs text-muted">Or type this code on the phone</div><div className="font-mono text-base tracking-widest">K7P-2WX</div></div>
      <p className="text-xs text-muted">Works for 10 minutes · same Microsoft account</p>
    </Dlg>
  );
}
/* D-132 Notifications primer */
export function D132() {
  const android = useNav().route.q.get('ds') !== 'desktop';
  return (
    <Dlg title="Get told when it matters" icon={<BellRing className="size-5" />} iconTone="accent"
      footer={<><CloseBtn>Cancel</CloseBtn><Button variant="primary" slot="close">Turn on notifications</Button></>}>
      <ul className="space-y-2">
        <li className="flex gap-2"><Bell className="size-4 mt-0.5 text-muted shrink-0" />Restart warnings and when the server is back</li>
        <li className="flex gap-2"><Star className="size-4 mt-0.5 text-muted shrink-0" />When people you follow come online</li>
        <li className="flex gap-2"><Info className="size-4 mt-0.5 text-muted shrink-0" />You choose which ones in Settings</li>
      </ul>
      {android && (
        <Callout tone="info" title="On Android you’ll see a quiet “Connected” notification">It keeps the live connection open. On Samsung phones, also put McManager in <span className="font-medium">Never sleeping apps</span>.</Callout>
      )}
      {android && <Button variant="secondary" size="sm">Open battery settings</Button>}
    </Dlg>
  );
}

/* D-150 Switch world */
export function D150() {
  const n = useNav().route.q.get('dx') ?? 'Event arena';
  return (
    <Dlg title={`Switch to ${n}?`} icon={<Shuffle className="size-5" />}
      footer={<><CloseBtn /><Button variant="primary" slot="close" onPress={() => toast(`Switching to ${n} in 60 seconds…`)}>Switch</Button></>}>
      <Steps items={[{ label: 'Back up the current world', state: 'todo' }, { label: 'Warn players (60 seconds)', state: 'todo' }, { label: `Restart with ${n}`, state: 'todo' }]} />
      <p className="text-muted">The current world is kept.</p>
    </Dlg>
  );
}
/* D-151 Confirm prune */
export function D151() {
  const { go, closeDialog, route } = useNav();
  const [ok, setOk] = useState(false);
  const dim = route.q.get('ds');
  if (dim === 'nether' || dim === 'end') {
    const nm = dim === 'nether' ? 'the Nether' : 'the End';
    return (
      <Dlg title={`Reset ${nm}?`} icon={<Eraser className="size-5" />} iconTone="danger"
        footer={<><CloseBtn /><Button variant="danger" isDisabled={!ok} slot="close" onPress={() => toast(`Resetting ${nm}…`)}>Reset</Button></>}>
        <p>All of {nm} is replaced with brand new land. Players there are moved to spawn. A backup is made first.</p>
        <TypeToConfirm word={dim === 'nether' ? 'Nether' : 'End'} onValid={setOk} />
      </Dlg>
    );
  }
  return (
    <Dlg title="Prune 4,812 areas?" icon={<Scissors className="size-5" />} iconTone="danger"
      footer={<><CloseBtn /><Button variant="danger" isDisabled={!ok} onPress={() => { closeDialog(); go('/s/maple/world/prune-done'); }}>Prune</Button></>}>
      <Steps items={[{ label: 'Stop the server', state: 'todo', detail: '3 people get a 60-second warning.' }, { label: 'Back up', state: 'todo', detail: 'The only way to undo this.' }, { label: 'Remove 1.9 GB of land', state: 'todo', detail: 'About 3 minutes.' }]} />
      <p className="text-muted">Removed land regrows when visited. Edges may look cut off.</p>
      <TypeToConfirm word="Main world" onValid={setOk} />
    </Dlg>
  );
}

/* D-160 Remove machine */
export function D160() {
  const ok = true;
  const m = machineById(useNav().route.q.get('dx') ?? 'laptop');
  const on = servers.filter((x) => x.machine === m.id);
  return (
    <Dlg title={`Remove ${m.name}?`} icon={<Trash2 className="size-5" />} iconTone="danger"
      footer={<><CloseBtn /><Button variant="danger" isDisabled={!ok} slot="close">Remove machine</Button></>}>
      <p>{on.length ? `${on.map((x) => x.name).join(' and ')} stay on its disk, but McManager stops managing them. Members see them as ` : 'McManager stops managing it. Nothing on its disk is deleted.'}{on.length ? <span className="font-medium">Unavailable</span> : null}{on.length ? '.' : ''}</p>
    </Dlg>
  );
}
/* D-161 Update McManager on a machine */
export function D161() {
  return (
    <Dlg title="Update McManager on Oracle Cloud?" icon={<RefreshCw className="size-5" />} stack
      footer={<><CloseBtn>Cancel</CloseBtn><Button variant="secondary" slot="close">Tonight at 4 am</Button><Button variant="primary" slot="close" onPress={() => toast('Updating Oracle Cloud…', { description: 'About 2 minutes.' })}>Update now</Button></>}>
      <KV k="Version" v="5.9.2 → 6.0.0" /><KV k="Takes" v="About 2 minutes" />
      <Callout tone="warning" title="2 people are playing on Skyblock with friends">The server restarts; they get a 60-second warning.</Callout>
      <p className="text-muted text-xs">New: rewinding the map, per-role notifications and faster backups.</p>
    </Dlg>
  );
}
/* D-162 Who can create servers here */
export function D162() {
  return (
    <Dlg title="Who can create servers on Jordan’s PC" size="lg" icon={<ServerIcon className="size-5" />}
      footer={<><CloseBtn /><Button variant="primary" slot="close">Save</Button></>}>
      <p className="text-muted">They own what they make here. You can always stop or remove it.</p>
      <ul className="rounded-xl border border-border divide-y divide-border">
        <li className="flex items-center gap-3 px-4 py-2.5"><Head name="Pi_Crafter" color="#e0701e" size={24} ring /><span className="flex-1 min-w-0 text-sm truncate">Pi_Crafter</span><Sel label="Memory limit" ariaOnly items={[{ id: '8', label: 'Up to 8 GB' }, { id: '4', label: 'Up to 4 GB' }]} className="w-36" /><Button size="sm" variant="ghost" onPress={() => toast('Pi_Crafter can no longer create servers here')}>Remove</Button></li>
      </ul>
      <Button size="sm" variant="secondary"><UserPlus className="size-4" /> Add person</Button>
    </Dlg>
  );
}
/* D-172 Relink playit */
export function D172() {
  return (
    <Dlg title="Relink playit.gg?" icon={<Link2 className="size-5" />}
      footer={<><CloseBtn /><Button variant="primary" slot="close">Open playit.gg</Button></>}>
      <p>Approve again in your browser. Same account keeps the addresses.</p>
      <Callout tone="warning" title="Use a different account?">The addresses change. The Play button updates by itself; anyone joining from plain Minecraft needs the new address.</Callout>
    </Dlg>
  );
}

/* D-180 Transfer ownership */
export function D180() {
  const ok = true;
  const { route, go } = useNav();
  const s = serverById(route.q.get('dx') ?? 'maple');
  const admins = players.filter((p) => p.servers.includes(s.id) && p.role === 'admin');
  if (!admins.length || route.q.get('ds') === 'noadmins') return (
    <Dlg title={`Transfer ${s.name}?`} icon={<Crown className="size-5" />} footer={<><CloseBtn /><Button variant="primary" slot="close" onPress={() => go(`/s/${s.id}/players`)}>Go to Players</Button></>}>
      <p>Only an Admin can become the new owner, and {s.name} has none yet. Make someone an Admin first.</p>
    </Dlg>
  );
  return (
    <Dlg title={`Transfer ${s.name}?`} icon={<Crown className="size-5" />} iconTone="warning"
      footer={<><CloseBtn /><Button variant="danger" isDisabled={!ok} slot="close" onPress={() => toast('Sent to Pi_Crafter', { description: 'They have 7 days to accept.' })}>Send transfer</Button></>}>
      <Sel label="New owner (must be an admin)" items={admins.map((a) => ({ id: a.name, label: a.name }))} />
      <ul className="list-disc pl-5 space-y-1 text-sm">
        <li>It stays on Jordan’s PC.</li>
        <li>You become an Admin.</li>
        <li>They have 7 days to accept.</li>
      </ul>
    </Dlg>
  );
}
/* D-181 Delete server */
export function D181() {
  const [ok, setOk] = useState(false);
  return (
    <Dlg title="Delete Maple Valley SMP?" icon={<Trash2 className="size-5" />} iconTone="danger"
      footer={<><CloseBtn /><Button variant="danger" isDisabled={!ok} slot="close">Delete server</Button></>}>
      <p>Gone for all 7 members, with its world, mods and history.</p>
      <Sw label="Keep the backups" desc="6 backups (40 GB) to bring it back later" defaultOn />
      <TypeToConfirm word="Maple Valley SMP" onValid={setOk} />
    </Dlg>
  );
}
/* D-182 Accept ownership */
export function D182() {
  const me = useMe();
  return (
    <Dlg title="Jordan wants to give you Maple Valley SMP" icon={<Crown className="size-5" />} iconTone="accent"
      footer={<><Button variant="tertiary" slot="close">Decline</Button><Button variant="primary" slot="close">Accept</Button></>}>
      <div className="flex items-center gap-3 rounded-xl bg-default/50 p-3"><PixelIcon kind="grass" size={36} /><div><div className="text-sm font-semibold">Maple Valley SMP</div><div className="text-xs text-muted">7 members · Minecraft 26.3 with mods</div></div></div>
      <ul className="list-disc pl-5 space-y-1 text-sm">
        <li>You ({me.java}) become the Owner: roles, privacy, moving and deleting.</li>
        <li>It stays on Jordan’s PC; Jordan stays an admin.</li>
        <li>Move it to your PC any time.</li>
      </ul>
      <p className="text-xs text-muted">Expires in 6 days.</p>
    </Dlg>
  );
}

/* D-190 Leave server */
export function D190() {
  const { route, role } = useNav();
  const s = serverById(route.q.get('dx') ?? 'maple');
  if (role === 'owner' && s.id !== 'sam') return (
    <Dlg title="You own this server" icon={<Crown className="size-5" />} footer={<CloseBtn>OK</CloseBtn>}>
      <p>Transfer or delete it before leaving.</p>
    </Dlg>
  );
  return (
    <Dlg title={`Leave ${s.name}?`} icon={<DoorOpen className="size-5" />} iconTone="danger"
      footer={<><CloseBtn /><Button variant="danger" slot="close">Leave</Button></>}>
      <p>You can’t join any more and your app disconnects from {machineById(s.machine).name}. To come back, you need a new invite.</p>
      <p className="text-muted">Your history is kept 30 days, then deleted.</p>
      <Checkbox><Checkbox.Content className="flex items-center gap-2.5"><Checkbox.Control><Checkbox.Indicator /></Checkbox.Control><span className="text-sm">Delete my history now</span></Checkbox.Content></Checkbox>
    </Dlg>
  );
}

/* D-201 Switch account */
export function D201() {
  if (isReal) return <RealAccount />;
  const { openDialog } = useNav();
  const me = useMe();
  return (
    <Dlg title="Accounts" icon={<Users className="size-5" />} size="sm" footer={<><Button variant="ghost" className="mr-auto" onPress={() => openDialog('D-202')}><LogOut className="size-4" /> Sign out</Button><CloseBtn>Close</CloseBtn></>}>
      <ul className="space-y-1.5">
        <li className="flex items-center gap-3 rounded-xl border-2 border-accent px-3 py-2.5"><Head name={me.java} color={me.color} size={28} ring /><div className="flex-1 min-w-0"><div className="text-sm font-medium truncate">{me.java}</div><div className="text-xs text-muted truncate">{me.email}</div></div><span className="text-xs text-accent font-medium">Signed in</span></li>
        <li><button type="button" className="w-full flex items-center gap-3 rounded-xl border border-border px-3 py-2.5 hover:bg-default/50 text-left"><Head name={`${me.name}Alt`} size={28} ring /><div className="flex-1"><div className="text-sm font-medium">{me.name}Alt</div><div className="text-xs text-muted">{me.email.replace('@', '.alt@')}</div></div><ArrowRight className="size-4 text-muted" /></button></li>
      </ul>
      <Button variant="secondary" fullWidth><Plus className="size-4" /> Add another account</Button>
    </Dlg>
  );
}
/* D-202 Sign out on a host PC */
export function D202() {
  if (isReal) return <RealAccount signOut />;
  return (
    <Dlg title="Sign out of McManager?" icon={<LogOut className="size-5" />} size="sm" footer={<><CloseBtn /><Button variant="primary" slot="close">Sign out</Button></>}>
      <p><span className="font-medium">Servers on this PC keep running</span> and friends can still play. You just can’t manage them from here until you sign in again.</p>
    </Dlg>
  );
}
/* D-203 What uninstalling does */
export function D203() {
  return (
    <Dlg title="What uninstalling does" icon={<Info className="size-5" />} footer={<CloseBtn>OK</CloseBtn>}>
      <ul className="list-disc pl-5 space-y-1.5">
        <li>Servers on this PC stop and can’t be reached.</li>
        <li>Worlds and backups stay in <span className="font-mono text-xs">D:\McManager</span> unless you tick “Delete my servers” in the uninstaller.</li>
        <li>Launcher profiles stay.</li>
        <li>Tailscale stays installed.</li>
      </ul>
    </Dlg>
  );
}

/* D-02 Command palette */
export function D02() {
  const { go, openDialog, closeDialog, role } = useNav();
  const mine = useMyServers();
  const [q, setQ] = useState('');
  const ref = useRef<HTMLInputElement>(null);
  useEffect(() => { ref.current?.focus(); }, []);
  // Desktop app: actions for each real server (the first few until you type).
  const realActions = !isReal ? [] : [
    ...mine.slice(0, q ? 9 : 1).flatMap((s) => [
      { g: 'Actions', t: `Join ${s.name}`, i: <Play className="size-4" />, on: () => openDialog('D-50', { dx: s.id }) },
      { g: 'Actions', t: `Restart ${s.name}…`, i: <RotateCcw className="size-4" />, on: () => openDialog('D-70', { dx: s.id, ds: 'restart' }) },
      { g: 'Actions', t: `Invite people to ${s.name}…`, i: <UserPlus className="size-4" />, on: () => openDialog('D-30', { dx: s.id }) },
    ]),
    { g: 'Actions', t: 'New server', i: <Plus className="size-4" />, on: () => { closeDialog(); go('/create'); } },
    { g: 'Actions', t: 'Bring in a world or server', i: <Download className="size-4" />, on: () => { closeDialog(); go('/hello/import'); } },
    { g: 'Actions', t: 'Add a friend’s server', i: <LogIn className="size-4" />, on: () => { closeDialog(); go('/servers'); } },
    { g: 'Actions', t: 'Settings', i: <SettingsIcon className="size-4" />, on: () => { closeDialog(); go('/settings'); } },
  ];
  const items: { g: string; t: string; i: ReactNode; on: () => void; hint?: string }[] = [
    ...mine.slice(0, q ? 9 : 2).map((s) => ({ g: 'Servers', t: s.name, i: <PixelIcon kind={s.icon} size={18} />, on: () => { closeDialog(); go(`/s/${s.id}/overview`); }, hint: s.state === 'running' ? `${s.players} playing` : 'Unavailable' })),
    ...players.filter((p) => p.role !== 'pending').slice(0, q ? 9 : 2).map((p) => ({ g: 'Players', t: p.name, i: <Head name={p.name} color={p.color} size={18} ring />, on: () => openDialog('D-110', { dx: p.name }) })),
    ...(isReal ? realActions : [
    { g: 'Actions', t: 'Play Maple Valley SMP', i: <Play className="size-4" />, on: () => openDialog('D-50', { dx: 'maple' }) },
    ...(can(role, 'control') ? [{ g: 'Actions', t: 'Restart Maple Valley SMP…', i: <RotateCcw className="size-4" />, on: () => openDialog('D-70', { dx: 'maple', ds: 'restart' }) }] : []),
    ...(can(role, 'invite') ? [{ g: 'Actions', t: 'Invite people to Maple Valley SMP…', i: <UserPlus className="size-4" />, on: () => openDialog('D-30', { dx: 'maple' }) }] : []),
    ...(role === 'owner' ? [{ g: 'Actions', t: 'New server', i: <Plus className="size-4" />, on: () => { closeDialog(); go('/create?step=1'); } }] : []),
    { g: 'Actions', t: 'Join with code', i: <LogIn className="size-4" />, on: () => { closeDialog(); go('/join/code'); } },
    { g: 'Actions', t: 'Switch account', i: <Users className="size-4" />, on: () => openDialog('D-201') }]),
  ];
  const f = items.filter((i) => i.t.toLowerCase().includes(q.toLowerCase()));
  const groups = [...new Set(f.map((i) => i.g))];
  return (
    <Dlg title="Search" size="md">
      <div>
        <div className="flex items-center gap-2 px-3 rounded-xl border border-border bg-default/40">
          <Search className="size-4 text-muted" aria-hidden />
          <input ref={ref} value={q} onChange={(e) => setQ(e.target.value)} placeholder="Search servers, players and actions" aria-label="Search servers, players and actions" className="flex-1 h-12 bg-transparent outline-none text-sm" />
        </div>
        <div className="max-h-[400px] overflow-y-auto py-2" role="listbox" aria-label="Results">
          {groups.length === 0 && <p className="text-sm text-muted text-center py-8">Nothing matches “{q}”</p>}
          {groups.map((g) => (
            <div key={g} className="mb-1">
              <div className="text-xs text-muted px-2 py-1.5">{g}</div>
              {f.filter((i) => i.g === g).map((i) => (
                <button key={i.t} type="button" role="option" aria-selected={false} onClick={i.on} className="w-full flex items-center gap-3 px-2 h-9 rounded-lg text-sm hover:bg-default text-left">
                  <span className="size-5 grid place-items-center shrink-0 text-muted">{i.i}</span><span className="flex-1 truncate">{i.t}</span>{i.hint && <span className="text-xs text-muted">{i.hint}</span>}
                </button>
              ))}
            </div>
          ))}
        </div>
        <div className="flex items-center gap-4 border-t border-border pt-3 text-xs text-muted" aria-hidden>
          <span><kbd className="font-sans px-1.5 py-0.5 rounded bg-default">↑</kbd> <kbd className="font-sans px-1.5 py-0.5 rounded bg-default">↓</kbd> to move</span>
          <span><kbd className="font-sans px-1.5 py-0.5 rounded bg-default">Enter</kbd> to open</span>
          <span><kbd className="font-sans px-1.5 py-0.5 rounded bg-default">Ctrl K</kbd> opens this anywhere</span>
        </div>
      </div>
    </Dlg>
  );
}

/* D-03 More (phone sheet) */
export function D03() {
  const { go, closeDialog, role } = useNav();
  const me = useMe();
  const items: [ReactNode, string, string][] = [
    [<ServerSm key="s" className="size-5" />, 'Servers', '/servers'],
    [<Users key="p" className="size-5" />, role === 'player' ? 'People' : 'All players', '/players'],
    [<LogInIcon key="j" className="size-5" />, 'Join with code', '/join/code'],
    ...(role === 'owner' ? [
      [<MonitorIcon key="m" className="size-5" />, 'Jordan’s PC', '/machines/jordan-pc'],
      [<CloudIcon key="o" className="size-5" />, 'Oracle Cloud', '/machines/oracle'],
      [<LaptopIcon key="l" className="size-5" />, 'Jordan’s laptop · off', '/machines/laptop'],
    ] as [ReactNode, string, string][] : []),
    [<SettingsIcon key="g" className="size-5" />, 'Settings', '/settings/account'],
  ];
  return (
    <Dlg title="More" size="sm">
      <div className="flex items-center gap-3 rounded-xl bg-default/50 px-3 py-2.5 mb-1"><Head name={me.java} color={me.color} size={32} ring /><div className="min-w-0"><div className="text-sm font-medium truncate">{me.java}</div><div className="text-xs text-muted truncate">{me.email}</div></div></div>
      <ul className="-mx-2">
        {items.map(([i, t, to]) => (
          <li key={t}><button type="button" onClick={() => { closeDialog(); go(to); }} className="w-full flex items-center gap-3 h-12 px-3 rounded-xl hover:bg-default text-left text-[15px]"><span className="text-muted">{i}</span><span className="flex-1">{t}</span><ChevronRight className="size-4 text-muted" aria-hidden /></button></li>
        ))}
      </ul>
    </Dlg>
  );
}

export const roleNames = roleLabel;


/** Desktop app: who is signed in on this device, change or sign out. */
function RealAccount({ signOut = false }: { signOut?: boolean }) {
  const { go, closeDialog } = useNav();
  const me = useMe();
  const [ask, setAsk] = useState(signOut);
  const out = () => { realMe.set({}); closeDialog(); go('/hello'); };
  if (ask) return (
    <Dlg title="Sign out of McManager?" icon={<LogOut className="size-5" />} size="sm" footer={<><Button variant="tertiary" onPress={() => (signOut ? closeDialog() : setAsk(false))}>Cancel</Button><Button variant="primary" onPress={out}>Sign out</Button></>}>
      <p><span className="font-medium">Your servers keep running</span> and friends can still play. You choose your Minecraft name again when you come back.</p>
    </Dlg>
  );
  return (
    <Dlg title="Account" icon={<Users className="size-5" />} size="sm" footer={<><Button variant="ghost" className="mr-auto" onPress={() => setAsk(true)}><LogOut className="size-4" /> Sign out</Button><CloseBtn>Close</CloseBtn></>}>
      <div className="flex items-center gap-3 rounded-xl border border-border px-3 py-2.5">
        <Head name={me.java} color={me.color} size={28} ring />
        <div className="flex-1 min-w-0"><div className="text-sm font-medium truncate">{me.java}</div>{me.email && <div className="text-xs text-muted truncate">{me.email}</div>}</div>
        <Button size="sm" variant="ghost" onPress={() => { closeDialog(); go('/hello/you?next=settings'); }}>Change</Button>
      </div>
    </Dlg>
  );
}
