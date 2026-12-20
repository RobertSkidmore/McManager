import { Accordion, Button, Chip, Input, Label, Tabs, TextArea, TextField, toast } from '@heroui/react';
import { useEffect, useState } from 'react';
import { AlertTriangle, Archive, Check, FolderSearch, RefreshCw, Shield, Copy, Download, ExternalLink, Gamepad2, Loader2, LogIn, Mail, MemoryStick, Package, Play, Power, QrCode, RotateCcw, Search, Share2, ShieldAlert, Sparkles, Trash2, UserPlus, X, Ban, Clock, HardDrive } from 'lucide-react';
import { useNav } from '../lib/router';
import { launchers, machineById, mods, serverById, servers } from '../data/mock';
import { can } from '../lib/perm';
import { Head, PixelIcon, QR } from '../components/art';
import { Callout, Choice, CloseBtn, CopyField, Dlg, KV, Sel, Seg, Side, Steps, Sw, Toggle, TypeToConfirm, cx } from '../components/ui';
import { roleFor, useMyServers } from '../screens/home';
import { host, isReal } from '../real/api';
import { agent, raw, refreshNow } from '../real/live';

/** Real restore: the agent stops the server, makes a safety backup, puts the old world back and starts it. */
function realRestore(id: string, name: string) {
  const t = toast('Restoring the backup…', { description: 'The server stops, then starts again', timeout: 0 });
  agent(id, 'POST', 'backups/restore', { name })
    .then(() => { toast.close(t); toast.success('Restore started', { description: 'Watch the Console tab for progress' }); refreshNow(); })
    .catch((e) => { toast.close(t); toast.danger('Couldn’t restore it', { description: String(e) }); });
}
import { ModTile } from '../screens/server2';

const srv = (dx: string | null) => serverById(dx ?? 'maple');

/* D-01 Signing in */
export function D01() {
  const { go, closeDialog } = useNav();
  return (
    <Dlg title="Continue in your browser" icon={<Loader2 className="size-5 animate-spin" />} size="sm"
      footer={<><Button variant="tertiary" onPress={() => go('/welcome?v=error')}>Cancel</Button><Button variant="primary" onPress={() => { closeDialog(); go('/start'); }}>I’ve signed in</Button></>}>
      <p>Finish in your browser. This moves on by itself.</p>
      <p className="text-muted text-xs">Didn’t open? <button className="underline">Open it again</button></p>
    </Dlg>
  );
}

/* D-10 Set up Tailscale */
export function D10() {
  const { route } = useNav();
  const help = route.q.get('ds') === 'help';
  return (
    <Dlg title="Set up Tailscale" icon={<ShieldAlert className="size-5" />} footer={<><CloseBtn>Cancel</CloseBtn><Button variant="primary" slot="close">Install Tailscale</Button></>}>
      <p>A free app that lets friends reach McManager here, nothing else.</p>
      <Steps items={[
        { label: 'Install', state: 'current', detail: 'Windows asks for permission. Choose Yes.' },
        { label: 'Sign in', state: 'todo', detail: 'Use jordan@example.com' },
      ]} />
      <Accordion className="-mx-1" defaultExpandedKeys={help ? ['t'] : []}>
        <Accordion.Item id="t">
          <Accordion.Heading><Accordion.Trigger className="text-sm">It won’t connect<Accordion.Indicator /></Accordion.Trigger></Accordion.Heading>
          <Accordion.Panel><Accordion.Body className="text-sm text-muted space-y-1.5">
            <p>Another VPN is on: turn it off, then try again.</p><p>School or work network? Try home or a phone hotspot.</p><p>Tailscale paused? Click its icon by the clock → Connect.</p>
          </Accordion.Body></Accordion.Panel>
        </Accordion.Item>
      </Accordion>
    </Dlg>
  );
}

/* D-12 Provider guide drawer */
export function D12() {
  const { route } = useNav();
  const p = route.q.get('dx') ?? 'Oracle Cloud (free)';
  return (
    <Side title={`Guide: ${p}`} footer={<><Button variant="secondary" onPress={() => toast.success('Setup text copied')}><Copy className="size-4" /> Copy setup text</Button><Button variant="secondary" slot="close">Done</Button></>}>
      <ol className="space-y-5">
        {[
          ['Make an account', 'Oracle asks for a card to verify you. Free tier isn’t charged.'],
          ['Create an instance', 'Compute → Instances → Create. Pick Ubuntu 24.04 and the “Ampere” shape with 4 cores and 24 GB (free).'],
          ['Paste the setup text', 'Show advanced options → Management → paste into “Cloud-init script”.'],
          ['Create, then come back', 'This screen moves on by itself in about 5 minutes.'],
        ].map(([t, d], i) => (
          <li key={t} className="flex gap-3"><span className="size-6 rounded-full bg-default grid place-items-center text-xs font-semibold shrink-0">{i + 1}</span><div><div className="text-sm font-medium">{t}</div><p className="text-sm text-muted mt-0.5">{d}</p></div></li>
        ))}
      </ol>
      <Callout tone="warning" className="mt-6" title="“Out of capacity”?">No free machines in that region. Try another or later.</Callout>
    </Side>
  );
}

/* D-13 Confirm machine */
export function D13() {
  const { go, closeDialog } = useNav();
  return (
    <Dlg title="Is this your machine?" footer={<><CloseBtn>Cancel</CloseBtn><Button variant="primary" onPress={() => { closeDialog(); go('/connect/added'); }}>Add machine</Button></>}>
      <KV k="Name" v="home-box" /><KV k="System" v="Ubuntu 26.04 · 6 cores" /><KV k="Memory" v="16 GB" />
      <div className="rounded-xl bg-default/60 p-4 text-center">
        <div className="text-xs text-muted">The terminal should show this code</div>
        <div className="font-mono text-3xl tracking-[0.3em] mt-1">482 915</div>
      </div>
      <p className="text-xs text-muted">Only add it if the codes match.</p>
    </Dlg>
  );
}

/* D-20x Discard wizard */
export function D20x() {
  const { go, closeDialog } = useNav();
  return (
    <Dlg title="Discard this server?" icon={<Trash2 className="size-5" />} iconTone="danger" size="sm"
      footer={<><CloseBtn>Cancel</CloseBtn><Button variant="danger" onPress={() => { closeDialog(); go('/servers'); }}>Discard</Button></>}>
      <p>Nothing was created. Your choices are lost.</p>
    </Dlg>
  );
}

/* D-30 Invite people */
export function D30() {
  const { route, role } = useNav();
  if (isReal) return <RealInvite />;
  const s = srv(route.q.get('dx'));
  const r = roleFor(s, role);
  const [tab, setTab] = useState(route.q.get('ds') === 'name' || route.q.get('ds') === 'unknown' ? 'name' : 'link');
  const [qr, setQr] = useState(false);
  const ds = route.q.get('ds');
  const lapsed = ds === 'lapsed';
  const pick = ds === 'pick';
  const unknown = ds === 'unknown';
  const mine = useMyServers().filter((x) => can(roleFor(x, role), 'invite'));
  const [inviteRole, setInviteRole] = useState(ds === 'moderator' ? 'moderator' : 'player');
  const high = inviteRole !== 'player';
  const names: [string, string, boolean][] = unknown ? [['Kat_builds', '#d75f27', true], ['Mosy_Miner', '#9a958c', false]] : [['MossyMiner2', '#7851b4', true], ['Kat_builds', '#d75f27', true]];
  const okNames = names.filter((n) => n[2]).length;
  return (
    <Dlg title={pick ? 'Invite people' : `Invite people to ${s.name}`} icon={<UserPlus className="size-5" />}
      footer={lapsed
        ? <><CloseBtn /><Button variant="primary" onPress={() => toast('Opening Tailscale in your browser…')}><RefreshCw className="size-4" /> Reconnect</Button></>
        : tab === 'link'
        ? <><Button variant="secondary" onPress={() => setQr(!qr)}><QrCode className="size-4" /> {qr ? 'Hide QR' : 'Show QR'}</Button><Button variant="secondary"><Share2 className="size-4" /> Share…</Button><Button variant="primary" onPress={() => toast.success('Invite link copied', { description: 'Works for 48 hours.' })}><Copy className="size-4" /> Copy link</Button></>
        : <Button variant="primary" isDisabled={okNames === 0} onPress={() => toast.success(`${okNames} invite${okNames > 1 ? 's' : ''} made`, { description: `${names.filter((n) => n[2]).map((n) => n[0]).join(' and ')} can already join from Minecraft.` })}>Invite {okNames} {okNames === 1 ? 'person' : 'people'}</Button>}>
      {pick && <Sel label="Server" defaultKey={s.id} items={mine.map((x) => ({ id: x.id, label: x.name }))} />}
      {lapsed && <Callout tone="warning" title="Reconnect Tailscale to make invite links">Approval ran out. Reconnect in one click.</Callout>}
      <Tabs selectedKey={tab} onSelectionChange={(k) => setTab(String(k))} isDisabled={lapsed}>
        <Tabs.ListContainer><Tabs.List aria-label="Invite kind"><Tabs.Tab id="link">Link<Tabs.Indicator /></Tabs.Tab><Tabs.Tab id="name">By name<Tabs.Indicator /></Tabs.Tab></Tabs.List></Tabs.ListContainer>
        <Tabs.Panel id="link" className="pt-4 space-y-4">
          <div className="grid grid-cols-2 gap-3">
            <div>
              <Label className="text-sm font-medium block mb-1.5">Joins as</Label>
              <Seg label="Joins as" value={inviteRole} onChange={setInviteRole} items={can(r, 'invite.high') ? [{ id: 'player', label: 'Player' }, { id: 'moderator', label: 'Moderator' }] : [{ id: 'player', label: 'Player' }]} />
              <p className="text-xs text-muted mt-1.5">{high ? 'Can kick, mute and read the console.' : 'Can play, see stats and the live map.'}</p>
            </div>
            <div>
              <Label className="text-sm font-medium block mb-1.5">Uses</Label>
              {high ? <div className="text-sm h-8 flex items-center">1 use <span className="text-muted ml-1">(for this role)</span></div> : <Seg label="Uses" value="5" items={[{ id: '1', label: '1' }, { id: '5', label: '5' }, { id: '10', label: '10' }, { id: 'u', label: 'No limit' }]} />}
            </div>
          </div>
          {high && <Callout tone="warning" title="Anyone with this link becomes a Moderator">Single use. Send it straight to them.</Callout>}
          {lapsed ? (
            <span />
          ) : <>
            <CopyField value="https://mcmanager.app/i/4F7Q2K#Rk9iZXJ0J3MgaW52aXRl" />
            {qr && <div className="flex justify-center"><QR size={168} seed="R8M-3TJ" /></div>}
            <div className="rounded-xl bg-default/50 px-4 py-2.5">
              <div className="text-xs text-muted">Invite code, for friends already connected to you</div>
              <div className="flex items-baseline justify-between gap-3 mt-0.5"><span className="font-mono text-base tracking-widest">R8M-3TJ</span><span className="text-xs text-muted whitespace-nowrap">Expires in 48 h</span></div>
            </div>
          </>}
        </Tabs.Panel>
        <Tabs.Panel id="name" className="pt-4 space-y-3">
          <TextField className="w-full"><Label>Minecraft names</Label><Input placeholder="Type a name and press Enter" /></TextField>
          <ul className="space-y-1.5">
            {names.map(([n, c, ok]) => (
              <li key={n} className={cx('flex items-center gap-3 rounded-xl border px-3 py-2', ok ? 'border-border' : 'border-danger/50')}>
                <Head name={n} color={c} size={24} ring />
                <div className="flex-1 min-w-0"><div className="text-sm">{n}</div>{!ok && <div className="text-xs text-danger">No Minecraft player has this name. Check the spelling.</div>}</div>
                {ok ? <Check className="size-4 text-success" aria-label="Found" /> : <AlertTriangle className="size-4 text-danger" aria-label="Not found" />}
                <Button size="sm" variant="ghost" isIconOnly aria-label={`Remove ${n}`}><X className="size-4" /></Button>
              </li>
            ))}
          </ul>
          <p className="text-xs text-muted">Each gets a one-time link. They’re allowed in right away, so they can also join from Minecraft: Multiplayer → Add server → <span className="font-mono">{s.address}</span></p>
        </Tabs.Panel>
      </Tabs>
    </Dlg>
  );
}

/* D-31 Revoke invite */
export function D31() {
  const { route } = useNav();
  const code = route.q.get('dx') ?? '4F7-Q2K';
  return (
    <Dlg title={`Revoke invite ${code}?`} size="sm" footer={<><CloseBtn /><Button variant="danger" slot="close" onPress={() => toast(`Invite ${code} revoked`)}>Revoke</Button></>}>
      <p>The link and code stop working. Members stay.</p>
    </Dlg>
  );
}

/* D-41 Invite problems (variants) */
export function D41() {
  const { route, go, closeDialog } = useNav();
  const v = route.q.get('ds') ?? 'account';
  const V: Record<string, { t: string; b: string; a: React.ReactNode; i: React.ReactNode }> = {
    account: { t: 'This invite is for Steve_K', b: 'You’re signed in as Alex_99.', a: <><CloseBtn>Cancel</CloseBtn><Button variant="primary" onPress={() => go('/welcome')}>Switch account</Button></>, i: <LogIn className="size-5" /> },
    member: { t: 'You’re already a member', b: 'You joined Maple Valley SMP on Nov 29.', a: <Button variant="primary" onPress={() => { closeDialog(); go('/s/maple/overview'); }}>Open server</Button>, i: <Check className="size-5" /> },
    banned: { t: 'You’re banned from Maple Valley SMP', b: 'Until Dec 22 · “Griefing near spawn”. Questions? Ask Jordan.', a: <><Button variant="secondary" onPress={() => toast('Opening a message to Jordan…')}><Mail className="size-4" /> Message Jordan</Button><CloseBtn>OK</CloseBtn></>, i: <Ban className="size-5" /> },
    expired: { t: 'This invite has expired', b: 'Invites work for 48 hours', a: <><Button variant="secondary"><Mail className="size-4" /> Message Jordan</Button><Button variant="primary" onPress={() => toast.success('Request sent to Jordan')}>Request a new invite</Button></>, i: <Clock className="size-5" /> },
    edition: { t: 'Skyblock with friends is Java only', b: 'You play Bedrock. Ask Jordan to allow Bedrock.', a: <CloseBtn>OK</CloseBtn>, i: <Gamepad2 className="size-5" /> },
    tries: { t: 'Too many tries', b: 'Wait 10 minutes or ask for the link.', a: <CloseBtn>OK</CloseBtn>, i: <AlertTriangle className="size-5" /> },
  };
  const x = V[v] ?? V.account;
  return (
    <Dlg title={x.t} icon={x.i} iconTone={v === 'banned' ? 'danger' : v === 'member' ? 'success' : 'warning'} size="sm" footer={x.a}>
      <p>{x.b}</p>
    </Dlg>
  );
}

/* D-50 How do you play? */
export function D50() {
  const { route, openDialog } = useNav();
  if (isReal) return <RealPlay />;
  const s = srv(route.q.get('dx'));
  const missing = route.q.get('ds') === 'missing';
  const [pick, setPick] = useState(missing ? 'prism' : 'official');
  const modded = s.type === 'Fabric';
  return (
    <Dlg title="How do you play?" icon={<Gamepad2 className="size-5" />} wide
      footer={<div className="flex flex-wrap items-center justify-between gap-3 w-full"><label className="flex items-center gap-2 text-sm"><Toggle label="Remember my choice" defaultOn />Remember my choice</label><div className="flex gap-2"><CloseBtn /><Button variant="primary" onPress={() => openDialog('D-51', { dx: s.id, ds: pick })}>Continue</Button></div></div>}>
      <p className="text-muted">McManager sets up {s.name} in your launcher and keeps it up to date.</p>
      {missing && <Callout tone="warning" title="Minecraft Launcher isn’t on this PC any more" action={<Button size="sm" variant="secondary"><FolderSearch className="size-4" /> Find it…</Button>}>Pick another, or show us where it is.</Callout>}
      <div className="grid sm:grid-cols-2 gap-2">
        {launchers.map((l) => {
          const lunarBlocked = l.id === 'lunar' && modded;
          const gone = missing && l.id === 'official';
          const found = l.found && !gone;
          return (
            <Choice key={l.id} title={l.name} selected={pick === l.id} onPress={() => setPick(l.id)} disabled={lunarBlocked || gone}
              desc={<span className="flex flex-col gap-0.5"><span className={found ? 'text-success' : undefined}>{found ? 'Found on this PC' : 'Not installed'}</span><span>{l.cap}</span></span>}
              disabledReason={lunarBlocked ? 'Can’t add this server’s mods' : gone ? 'Not found on this PC' : undefined} />
          );
        })}
        <Choice title="Minecraft for Windows (Bedrock)" desc={<span className="flex flex-col gap-0.5"><span className="text-success">Found on this PC</span><span>Adds the server and opens Minecraft</span></span>} selected={pick === 'bedrock'} onPress={() => setPick('bedrock')} />
      </div>
      <p className="text-xs text-muted">iPhone, iPad or console? Open the invite there.</p>
    </Dlg>
  );
}

/* D-51 Getting ready */
export function D51() {
  const { route } = useNav();
  const s = srv(route.q.get('dx'));
  const v = route.q.get('ds');
  const failed = v === 'failed';
  const updating = v === 'updating';
  const later = failed || updating;
  return (
    <Dlg title={failed ? `Couldn’t get ${s.name} ready` : updating ? 'Updating your game' : `Getting ${s.name} ready`} icon={failed ? <AlertTriangle className="size-5" /> : <Package className="size-5" />} iconTone={failed ? 'danger' : 'default'} dismissable={failed}
      footer={failed ? <><Button variant="secondary" onPress={() => toast('Details copied')}>Copy details</Button><CloseBtn /><Button variant="primary" onPress={() => toast('Trying again…')}>Try again</Button></>
        : <><CloseBtn /><Button variant="primary" isPending>Opening launcher…</Button></>}>
      {updating && <p className="text-muted">Jordan upgraded the server. About a minute, once.</p>}
      <Steps items={[
        { label: 'Profile “McManager · Maple Valley”', state: 'done', detail: 'Minecraft 26.3 with mods' },
        failed ? { label: 'Mods players need (2)', state: 'error', detail: 'The mod site didn’t answer. Your game wasn’t changed.' } : { label: 'Mods players need (2)', state: updating ? 'active' : 'done', detail: updating ? 'Mob Volume 1.1.0 · 2 of 2' : 'Mob Volume + 1 helper mod' },
        { label: 'Resource pack', state: later ? 'todo' : 'done' },
        { label: 'Add the server to your list', state: later ? 'todo' : 'done' },
        { label: 'Check the launcher account', state: later ? 'todo' : 'active' },
      ]} />
    </Dlg>
  );
}

/* D-52 Launcher account mismatch */
export function D52() {
  return (
    <Dlg title="Your launcher is signed in as Alex_99" icon={<AlertTriangle className="size-5" />} iconTone="warning"
      footer={<><Button variant="secondary" slot="close">Use Alex_99 instead</Button><Button variant="primary" slot="close">Switch in launcher</Button></>}>
      <p>You joined Maple Valley SMP as <span className="font-medium">Steve_K</span>. Only Steve_K is allowed to join.</p>
      <p className="text-muted">Alex_99 needs their own invite.</p>
    </Dlg>
  );
}

/* D-70 Restart / stop / start */
export function D70() {
  const { route } = useNav();
  if (isReal) return <RealPower />;
  const s = srv(route.q.get('dx'));
  const mode = route.q.get('ds') ?? 'restart';
  const verb = mode === 'stop' ? 'Stop' : mode === 'start' ? 'Start' : 'Restart';
  if (mode === 'start') return (
    <Dlg title={`Start ${s.name}?`} icon={<Power className="size-5" />} size="sm" footer={<><CloseBtn /><Button variant="primary" slot="close" onPress={() => toast(`Starting ${s.name}…`, { description: 'Usually takes under a minute.' })}>Start</Button></>}>
      <p>Uses {s.memGb} GB of memory on {machineById(s.machine).name}. 20.8 GB is free.</p>
    </Dlg>
  );
  return (
    <Dlg title={`${verb} ${s.name}?`} icon={mode === 'stop' ? <Power className="size-5" /> : <RotateCcw className="size-5" />} iconTone={mode === 'stop' ? 'danger' : 'default'}
      footer={<><CloseBtn /><Button variant={mode === 'stop' ? 'danger' : 'primary'} slot="close" onPress={() => toast(`${verb === 'Stop' ? 'Stopping' : 'Restarting'} in 30 seconds`, { description: 'Players were warned in game.', actionProps: { children: 'Cancel', variant: 'tertiary' } })}>{verb} in 30 s</Button></>}>
      {s.players > 0 && <Callout tone="warning" title={`${s.players} people are playing`}>They get a countdown in game, then are disconnected{mode === 'restart' ? ' and can rejoin in about a minute' : ''}.</Callout>}
      <div><Label className="text-sm font-medium block mb-1.5">Warn players for</Label><Seg label="Warn players for" value="30" items={[{ id: '10', label: '10 s' }, { id: '30', label: '30 s' }, { id: '60', label: '60 s' }, { id: '0', label: 'Now' }]} /></div>
      <TextField className="w-full"><Label>Reason (optional)</Label><Input placeholder="Shown to players, e.g. “installing a mod”" /></TextField>
    </Dlg>
  );
}

/* D-71 Log / crash report drawer */
export function D71() {
  if (isReal) return <RealLog />;
  const { route } = useNav();
  const crash = route.q.get('ds') === 'crash';
  return (
    <Side title={crash ? 'Crash report · 8:14 pm' : 'Server log'} width="w-[640px]"
      footer={<><Button variant="secondary" onPress={() => toast.success(crash ? 'Report copied' : 'Log copied')}><Copy className="size-4" /> {crash ? 'Copy report' : 'Copy log'}</Button><Button variant="secondary"><Download className="size-4" /> Save</Button></>}>
      {crash && <Callout tone="danger" className="mb-4" title="In plain words">Out of memory while loading new land. Starting again usually works; more memory or pre-generating prevents it.</Callout>}
      <pre className="rounded-xl bg-[#101114] text-[#d9dbe1] text-xs leading-5 p-4 overflow-x-auto font-mono whitespace-pre-wrap">{crash ? CRASH : LOGTXT}</pre>
    </Side>
  );
}

const LOGTXT = `[20:41:02] [Server thread/INFO]: Pi_Crafter joined the game
[20:44:09] [Server thread/WARN]: Mob Volume: missing sound event minecraft:entity.allay.hum
[20:44:10] [Server thread/INFO]: Saving chunks for level 'ServerLevel[world]'/minecraft:overworld
[20:45:55] [Server thread/INFO]: MossyMiner has made the advancement [Diamonds!]
[20:46:20] [Server thread/ERROR]: Mob Volume: could not read sounds.json, using defaults
[20:47:03] [Server thread/INFO]: [Ledger] Purged 1,203 old actions
[20:48:44] [Server thread/INFO]: TorchBearer lost connection: Disconnected
[20:49:12] [Server thread/INFO]: Done preparing level "world" (0.412s)`;

const CRASH = `---- Minecraft Crash Report ----
// Don't be sad, have a hug! <3

Time: 2026-12-19 20:14:02
Description: Exception in server tick loop

java.lang.OutOfMemoryError: Java heap space
    at net.minecraft.world.level.chunk.storage.RegionFile.read(RegionFile.java:142)
    at net.minecraft.server.level.ChunkMap.readChunk(ChunkMap.java:910)
    at c2me.threading.ChunkIoWorker.run(ChunkIoWorker.java:58)

-- System Details --
    Minecraft Version: 26.3
    Java Version: 25.0.1, Eclipse Adoptium
    Memory: 8 GB max, 7.96 GB used
    Fabric Mods: 10 loaded`;

/* D-72 Not enough memory */
export function D72() {
  return (
    <Dlg title="Not enough free memory" icon={<MemoryStick className="size-5" />} iconTone="warning" stack
      footer={<><CloseBtn /><Button variant="secondary" slot="close">Stop Maple Valley SMP and start</Button><Button variant="primary" slot="close">Start with 3 GB</Button></>}>
      <p>Creative Lab needs 4 GB. Jordan’s PC has 3.1 GB free.</p>
      <p className="text-muted">3 GB is fine for about 4 players.</p>
    </Dlg>
  );
}

/* D-152 Pre-generate world */
export function D152() {
  if (isReal) return <RealPregen />;
  return (
    <Dlg title="Pre-generate the world tonight?" icon={<Sparkles className="size-5" />}
      footer={<><CloseBtn /><Button variant="primary" slot="close" onPress={() => toast.success('Scheduled for tonight at 1:00 am')}>Schedule for tonight</Button></>}>
      <p>Builds land ahead so exploring stays smooth.</p>
      <div><Label className="text-sm font-medium block mb-1.5">How far from spawn</Label><Seg label="Radius" value="3000" items={[{ id: '2000', label: '2,000' }, { id: '3000', label: '3,000' }, { id: '5000', label: '5,000 blocks' }]} /></div>
      <div className="rounded-xl bg-default/50 p-4 grid grid-cols-3 gap-3 text-center">
        <div><div className="text-xs text-muted">Takes</div><div className="font-semibold mt-0.5">about 3 h</div></div>
        <div><div className="text-xs text-muted">Disk</div><div className="font-semibold mt-0.5">+2.4 GB</div></div>
        <div><div className="text-xs text-muted">Runs</div><div className="font-semibold mt-0.5">1 – 4 am</div></div>
      </div>
      <p className="text-xs text-muted">Pauses while people play</p>
    </Dlg>
  );
}

/* D-80 Review update */
export function D80() {
  if (isReal) return <RealApprove />;
  const ups = mods.filter((m) => m.update);
  return (
    <Dlg title="Approve 3 mod updates?" icon={<Package className="size-5" />} wide stack
      footer={<><Button variant="tertiary" slot="close">Cancel</Button><Button variant="secondary" slot="close" onPress={() => toast.success('Scheduled for 4:00 am', { description: 'Your time. A backup is made first.' })}>Approve for tonight at 4 am</Button><Button variant="primary" slot="close" onPress={() => toast('Updating Maple Valley SMP…', { description: 'Backup · install · restart', timeout: 0 })}>Approve and restart now</Button></>}>
      <Callout tone="success" title="Test start passed in 41 s">No errors</Callout>
      <ul className="divide-y divide-border rounded-xl border border-border">
        {ups.map((m) => (
          <li key={m.name} className="flex items-start gap-3 px-4 py-3">
            <ModTile color={m.color} />
            <div className="flex-1 min-w-0"><div className="text-sm font-medium">{m.name} <span className="text-muted font-normal">{m.v} → {m.update}</span></div><div className="text-xs text-muted mt-0.5">{m.name === 'Lithium' ? 'Fixes a rare crash with hoppers.' : m.name === 'C2ME' ? 'Faster loading of new land.' : 'Bug fixes.'}</div></div>
            <a href="#" className="text-xs text-muted hover:text-foreground inline-flex items-center gap-1">Changes<ExternalLink className="size-3" /></a>
          </li>
        ))}
      </ul>
      <Callout tone="warning" title="3 people are playing">“Restart now” gives them a 60-second warning.</Callout>
      <p className="text-muted text-xs">A backup is made first. If the start fails, it rolls back</p>
    </Dlg>
  );
}

/* D-81 New Minecraft version */
export function D81() {
  const { openDialog } = useNav();
  return (
    <Dlg title="Minecraft 26.4 is out" icon={<Sparkles className="size-5" />} stack
      footer={<><Button variant="tertiary" slot="close">Cancel</Button><Button variant="secondary" onPress={() => openDialog('D-82', { dx: 'maple' })}>Upgrade without them…</Button><Button variant="primary" slot="close" onPress={() => toast.success('We’ll tell you when all mods are ready')}>Wait and tell me</Button></>}>
      <div className="flex items-center justify-between rounded-xl bg-default/50 px-4 py-3"><span className="text-sm">Mods ready for 26.4</span><span className="text-sm font-semibold">8 of 10</span></div>
      <p>Not ready yet: <span className="font-medium">C2ME</span> and <span className="font-medium">Mob Volume</span>. Usually they catch up within a week.</p>
      <p className="text-muted">They’re left out until ready.</p>
    </Dlg>
  );
}

/* D-82 Upgrade confirm */
export function D82() {
  return (
    <Dlg title="Upgrade to 26.4?" icon={<AlertTriangle className="size-5" />} iconTone="warning" stack
      footer={<><CloseBtn /><Button variant="secondary" slot="close">Tonight at 4 am</Button><Button variant="primary" slot="close" onPress={() => toast('Upgrading Maple Valley SMP to 26.4…', { timeout: 0 })}>Upgrade now</Button></>}>
      <p><span className="font-medium">Worlds can’t go back to 26.3</span> except by restoring the backup made now.</p>
      <Callout tone="success" title="Test start passed on 26.4">Took 52 s. C2ME and Mob Volume were left out.</Callout>
      <ul className="text-sm list-disc pl-5 space-y-1 text-muted">
        <li>Players get a 60-second countdown.</li>
        <li>Play updates their game by itself.</li>
        <li>Bedrock players can’t join until Bedrock support catches up, usually within days.</li>
      </ul>
    </Dlg>
  );
}

/* D-91 Add mod */
export function D91() {
  const { route } = useNav();
  const ds = route.q.get('ds');
  const name = ds && !['conflict', 'version', 'rolledback'].includes(ds) ? ds : 'Simple Voice Chat';
  if (ds === 'conflict' || ds === 'version' || ds === 'rolledback') {
    const t = ds === 'conflict' ? ['Noisium clashes with C2ME', 'Both change land generation. Remove C2ME first.']
      : ds === 'version' ? ['Simple Voice Chat isn’t ready for 26.3', 'Newest version is for 26.2.']
      : ['The server didn’t start with Simple Voice Chat', 'It was removed and the server is back as before.'];
    return (
      <Dlg title={t[0]} icon={<AlertTriangle className="size-5" />} iconTone={ds === 'rolledback' ? 'danger' : 'warning'}
        footer={ds === 'rolledback' ? <><Button variant="secondary">Show the error</Button><CloseBtn>OK</CloseBtn></> : ds === 'version' ? <><CloseBtn /><Button variant="primary" slot="close" onPress={() => toast.success('We’ll tell you when it’s ready')}>Tell me when it’s ready</Button></> : <CloseBtn>OK</CloseBtn>}>
        <p>{t[1]}</p>
      </Dlg>
    );
  }
  return (
    <Dlg title={`Add ${name}?`} icon={<Package className="size-5" />}
      footer={<><CloseBtn /><Button variant="primary" slot="close" onPress={() => toast(`Adding ${name}…`, { description: 'Backup · test start · restart' })}>Add and restart</Button></>}>
      <KV k="Version" v="2.6.3 for Fabric 26.3" />
      <KV k="Also adds" v="Nothing else" />
      <Callout tone="info" title="Players need this too">The Play button installs it for them next time.</Callout>
      <p className="text-xs text-muted">Backup and test start first. If it fails, the mod is removed.</p>
    </Dlg>
  );
}

/* D-92 Remove mod */
export function D92() {
  const { route } = useNav();
  const name = route.q.get('dx') ?? 'Mob Volume';
  return (
    <Dlg title={`Remove ${name}?`} icon={<Trash2 className="size-5" />} iconTone="danger"
      footer={<><CloseBtn /><Button variant="danger" slot="close">Remove and restart</Button></>}>
      <Callout tone="warning" title={`214 blocks from ${name} will disappear`}>Only the backup made first can bring them back.</Callout>
    </Dlg>
  );
}

/* D-100 Restore backup */
export function D100() {
  const { route } = useNav();
  const when = route.q.get('dx') ?? 'Yesterday, 4:00 pm';
  const file = route.q.get('df'), sid = route.path[1];
  const online = isReal ? (raw[sid]?.status?.playersOnline ?? 0) : 3;
  const ok = true;
  return (
    <Dlg title={`Restore ${/^Today/.test(when) ? 'today’s ' + when.replace(/^Today, /, '') : /^Yesterday/.test(when) ? 'yesterday’s ' + when.replace(/^Yesterday, /, '') : 'the ' + when} backup?`} icon={<Archive className="size-5" />} iconTone="warning"
      footer={<><CloseBtn /><Button variant="danger" isDisabled={!ok} slot="close" onPress={() => isReal && file ? realRestore(sid, file) : toast('Restoring…', { timeout: 0 })}>Restore</Button></>}>
      <Steps items={[
        { label: 'Stop the server', state: 'todo', detail: online ? `${online} ${online === 1 ? 'person is' : 'people are'} playing; they get a warning first.` : undefined },
        { label: 'Save the world as it is now', state: 'todo', detail: 'A safety backup, for undo' },
        { label: `Put back the world from ${when.replace(/^Yesterday/, 'yesterday').replace(/^Today/, 'today')}`, state: 'todo' },
        { label: 'Start the server', state: 'todo' },
      ]} />
      <p className="text-muted">Anything since then is lost, unless you restore the safety backup.</p>
    </Dlg>
  );
}

/* D-101 Delete backup */
export function D101() {
  const { route } = useNav();
  const safety = route.q.get('ds') === 'Before update';
  return (
    <Dlg title={safety ? 'This backup is protected' : 'Delete this backup?'} icon={safety ? <Shield className="size-5" /> : <Trash2 className="size-5" />} iconTone={safety ? 'default' : 'danger'} size="sm"
      footer={safety ? <CloseBtn>OK</CloseBtn> : <><CloseBtn /><Button variant="danger" slot="close" onPress={() => { const f = route.q.get('df'); if (isReal && f) agent(route.path[1], 'POST', 'backups/delete', { name: f }).then(() => { toast.success('Backup deleted'); refreshNow(); }).catch((e) => toast.danger('Couldn’t delete it', { description: String(e) })); }}>Delete</Button></>}>
      <p>{safety ? (isReal ? 'Made automatically as an undo point. McManager keeps the last 3 and removes older ones itself.' : 'Made before the last update. Kept 7 days for undo.') : isReal ? `The backup from ${route.q.get('dx') ?? ''} is deleted from this PC.` : 'The backup from ' + (route.q.get('dx') ?? '') + ' is deleted here and on External drive (6.6 GB).'}</p>
    </Dlg>
  );
}


/* ---------- real-mode versions (desktop app) ---------- */

function RealInvite() {
  const { route } = useNav();
  const mine = useMyServers();
  const [sid, setSid] = useState(route.q.get('dx') || (route.path[0] === 's' ? route.path[1] : '') || mine[0]?.id || '');
  const s = srv(sid);
  const sum = raw[s.id]?.summary ?? {};
  const addr = (sum.address ?? sum.lanAddress ?? s.address) as string;
  const [name, setName] = useState('');
  const [err, setErr] = useState('');
  const [busy, setBusy] = useState(false);
  const [added, setAdded] = useState<string[]>([]);
  const message = `Join my Minecraft server "${s.name}"!\nIn Minecraft Java ${s.version}: Multiplayer → Add Server → ${addr}`;
  const add = async () => {
    const n = name.trim(); setErr('');
    if (!/^[A-Za-z0-9_]{3,16}$/.test(n)) { setErr('Java names are 3 to 16 letters, numbers or _'); return; }
    setBusy(true);
    try { const r = await host.allow(s.id, n); setAdded((a) => [...a, r.name]); setName(''); refreshNow(); }
    catch (e) { setErr(String(e).replace(/^Error: /, '')); }
    setBusy(false);
  };
  return (
    <Dlg title="Invite people" icon={<UserPlus className="size-5" />} footer={<CloseBtn>Done</CloseBtn>}>
      {mine.length > 1 && <Sel label="Server" items={mine.map((x) => ({ id: x.id, label: x.name }))} value={s.id} onChange={(v: string) => setSid(v)} />}
      <div>
        <div className="text-sm font-medium mb-1">1. Let them in</div>
        <p className="text-xs text-muted mb-2">Only people on the list can join. Ask for their Minecraft Java name</p>
        <form className="flex gap-2" onSubmit={(e) => { e.preventDefault(); add(); }}>
          <TextField aria-label="Their Java name" className="flex-1" isInvalid={!!err} value={name} onChange={setName}><Input placeholder="Their Java name" /></TextField>
          <Button type="submit" variant="secondary" isDisabled={busy || !name.trim()}>Add</Button>
        </form>
        {err && <p className="text-xs text-danger mt-1.5">{err}</p>}
        {added.length > 0 && <p className="text-xs text-muted mt-1.5"><Check className="size-3 inline mr-1" />{added.join(', ')} can join</p>}
      </div>
      <div>
        <div className="text-sm font-medium mb-1">2. Send them this</div>
        <CopyField value={message.replace('\n', ' ')} />
        {!sum.address && isReal && <p className="text-xs text-muted mt-1.5">This address only works on your home network. Get a free one in the server’s Settings › Connection</p>}
      </div>
    </Dlg>
  );
}

function RealPlay() {
  const { route } = useNav();
  const s = srv(route.q.get('dx'));
  const sum = raw[s.id]?.summary ?? {};
  const away = sum.address as string | undefined, home = (sum.lanAddress ?? s.address) as string;
  return (
    <Dlg title={`Join ${s.name}`} icon={<Gamepad2 className="size-5" />} footer={<CloseBtn>Done</CloseBtn>}>
      <ol className="space-y-2 list-decimal pl-5">
        <li>Open Minecraft Java Edition {s.version}</li>
        <li>Multiplayer → Add Server</li>
        <li>Paste the address and join</li>
      </ol>
      {away && <CopyField label="Address" value={away} />}
      <CopyField label={away ? 'On this home network (faster)' : 'Address'} value={home} />
    </Dlg>
  );
}

function RealPower() {
  const { route, closeDialog } = useNav();
  const s = srv(route.q.get('dx'));
  const mode = (route.q.get('ds') ?? 'restart') as 'start' | 'stop' | 'restart';
  const verb = mode === 'stop' ? 'Stop' : mode === 'start' ? 'Start' : 'Restart';
  const on = raw[s.id]?.status?.playersOnline ?? 0;
  const [busy, setBusy] = useState(false);
  const go = async () => {
    setBusy(true);
    try { await host.action(s.id, mode); toast.success(mode === 'stop' ? `${s.name} stopped` : mode === 'start' ? `${s.name} is starting` : `${s.name} is restarting`, { description: mode === 'stop' ? undefined : 'Usually under a minute' }); refreshNow(); closeDialog(); }
    catch (e) { toast.danger(`Couldn’t ${verb.toLowerCase()} it`, { description: String(e) }); setBusy(false); }
  };
  return (
    <Dlg title={`${verb} ${s.name}?`} icon={mode === 'restart' ? <RotateCcw className="size-5" /> : <Power className="size-5" />} iconTone={mode === 'stop' ? 'danger' : 'default'} size="sm"
      footer={<><CloseBtn /><Button variant={mode === 'stop' ? 'danger' : 'primary'} isPending={busy} onPress={go}>{verb}</Button></>}>
      {mode === 'start' ? <p>Uses up to {Math.round((raw[s.id]?.summary?.memoryMb ?? s.memGb * 1024) / 1024)} GB of memory on this PC.</p>
        : on > 0 ? <Callout tone="warning" title={`${on} ${on === 1 ? 'person is' : 'people are'} playing`}>The world is saved, then they are disconnected{mode === 'restart' ? '. They can rejoin in about a minute' : ''}.</Callout>
        : <p>Nobody is playing. The world is saved first.</p>}
    </Dlg>
  );
}


/* ---------- real versions (desktop app) ---------- */

/** A crash report (df = file name) or the newest server log. */
function RealLog() {
  const { route } = useNav();
  const s = srv(route.q.get('dx'));
  const isLog = route.q.get('dk') === 'log';
  const file = isLog ? null : route.q.get('df');
  const logName = isLog ? route.q.get('df') ?? 'latest.log' : 'latest.log';
  const [text, setText] = useState<string | null>(null);
  const crash = file ? raw[s.id]?.crashes?.find((c: any) => c.name === file) : undefined;
  useEffect(() => {
    const kind = file ? 'crash' : 'log';
    agent<string>(s.id, 'GET', `logs/read?kind=${kind}&name=${encodeURIComponent(file ?? logName)}`)
      .then((t) => setText(typeof t === 'string' ? t : JSON.stringify(t, null, 2)))
      .catch((e) => setText(`Couldn’t read it: ${String(e)}`));
  }, [file, logName]);
  const plain = crash?.summary ? String(crash.summary).split(' | ').map((x: string) => x.replace(/^Description: /, '')).join('. ') : null;
  return (
    <Side title={file ? `Crash report · ${new Date(crash?.modified ?? Date.now()).toLocaleString([], { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' })}` : isLog && logName !== 'latest.log' ? `Server log · ${logName.replace(/\.log(\.gz)?$/, '')}` : 'Server log'} width="w-[640px]"
      footer={<Button variant="secondary" isDisabled={!text} onPress={() => navigator.clipboard.writeText(text ?? '').then(() => toast.success(file ? 'Report copied' : 'Log copied', { description: 'Paste it when asking for help' }))}><Copy className="size-4" /> {file ? 'Copy report' : 'Copy log'}</Button>}>
      {plain && <Callout tone="danger" className="mb-4" title="What went wrong">{plain}</Callout>}
      {text === null ? <div className="h-40 grid place-items-center"><Loader2 className="size-5 animate-spin text-muted" /></div>
        : <pre className="rounded-xl bg-[#101114] text-[#d9dbe1] text-xs leading-5 p-4 overflow-x-auto font-mono whitespace-pre-wrap max-h-[70vh]">{text.length > 60000 ? text.slice(-60000) : text}</pre>}
    </Side>
  );
}

/** Make land ahead of time with Chunky (it ships with every McManager server). */
function RealPregen() {
  const { route, closeDialog } = useNav();
  const s = srv(route.q.get('dx'));
  const [radius, setRadius] = useState('2000');
  const st = raw[s.id]?.status ?? {};
  const busy = st.chunky?.running;
  const hasChunky = (raw[s.id]?.mods ?? []).some((m: any) => /chunky/i.test(m.name ?? m.fileName ?? ''));
  const r = +radius;
  const chunks = Math.round((2 * r / 16) ** 2);
  const start = async () => {
    try {
      await agent(s.id, 'POST', 'world/chunky', { action: 'start', world: 'minecraft:overworld', radius: r, shape: 'square', centerX: 0, centerZ: 0 });
      toast.success('Making land now', { description: 'Progress shows on the World tab. You can keep playing' });
      refreshNow(); closeDialog();
    } catch (e) { toast.danger('Couldn’t start it', { description: String(e).replace(/^Error: /, '') }); }
  };
  const stop = async () => { await agent(s.id, 'POST', 'world/chunky', { action: 'cancel', world: st.chunky?.world ?? 'minecraft:overworld' }).catch(() => {}); refreshNow(); closeDialog(); };
  return (
    <Dlg title={busy ? 'Making land' : 'Make land ahead of time?'} icon={<Sparkles className="size-5" />}
      footer={busy ? <><CloseBtn /><Button variant="danger" onPress={stop}>Stop</Button></> : <><CloseBtn /><Button variant="primary" isDisabled={!hasChunky || s.state !== 'running'} onPress={start}>Start now</Button></>}>
      {busy ? <p>{st.chunky?.percent != null ? `${Number(st.chunky.percent).toFixed(1)}% done` : 'Working'}{st.chunky?.eta ? ` · about ${st.chunky.eta} left` : ''}</p> : <>
        <p>Builds land around spawn now, so exploring stays smooth later.</p>
        <div><Label className="text-sm font-medium block mb-1.5">How far from spawn</Label><Seg label="Radius" value={radius} onChange={setRadius} items={[{ id: '1000', label: '1,000' }, { id: '2000', label: '2,000' }, { id: '4000', label: '4,000 blocks' }]} /></div>
        <div className="rounded-xl bg-default/50 p-4 grid grid-cols-2 gap-3 text-center">
          <div><div className="text-xs text-muted">Land pieces</div><div className="font-semibold mt-0.5 tabular-nums">{chunks.toLocaleString()}</div></div>
          <div><div className="text-xs text-muted">Disk, roughly</div><div className="font-semibold mt-0.5 tabular-nums">+{(chunks * 8 / 1024 / 1024).toFixed(1)} GB</div></div>
        </div>
        {!hasChunky && <p className="text-xs text-muted">Needs the Chunky mod. Add it in Mods</p>}
        {s.state !== 'running' && <p className="text-xs text-muted">Start the server first</p>}
        <p className="text-xs text-muted">Players may notice some lag while it runs</p>
      </>}
    </Dlg>
  );
}

/** Mod updates that passed a test start on a copy of the server. */
function RealApprove() {
  const { route, closeDialog } = useNav();
  const s = srv(route.q.get('dx'));
  const st = raw[s.id]?.status ?? {};
  const plan = st.pendingApprovalPlanId as string | undefined;
  const act = async (what: 'approve' | 'decline') => {
    try {
      await agent(s.id, 'POST', `updates/${what}`, { planId: plan });
      toast.success(what === 'approve' ? 'Updating' : 'Skipped', { description: what === 'approve' ? 'A backup is made first. If the server doesn’t start, it rolls back' : 'You’ll hear about newer versions' });
      refreshNow(); closeDialog();
    } catch (e) { toast.danger('That didn’t work', { description: String(e).replace(/^Error: /, '') }); }
  };
  return (
    <Dlg title={plan ? 'Approve the update?' : 'No update waiting'} icon={<Package className="size-5" />}
      footer={plan ? <><Button variant="tertiary" slot="close">Cancel</Button><Button variant="secondary" onPress={() => act('decline')}>Skip</Button><Button variant="primary" onPress={() => act('approve')}>Approve and restart</Button></> : <CloseBtn>Close</CloseBtn>}>
      {plan ? <>
        <p>{st.pendingApprovalSummary}</p>
        {s.players > 0 && <Callout tone="warning" title={`${s.players} ${s.players === 1 ? 'person is' : 'people are'} playing`}>They get a warning before the restart.</Callout>}
        <p className="text-muted text-xs">A backup is made first. If the start fails, it rolls back. Details are on the Mods tab</p>
      </> : <p>Everything on {s.name} is up to date.</p>}
    </Dlg>
  );
}
