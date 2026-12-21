import { Button, Chip, Input, Label, SearchField, Slider, TextArea, TextField, toast } from '@heroui/react';
import type { ReactNode } from 'react';
import { ArrowDown, ArrowUp, Check, ChevronLeft, Cpu, Gamepad2, GripVertical, HardDrive, Monitor, Moon, Plus, Power, RefreshCw, Smartphone, Sun, Laptop, Trash2, Zap, FolderOpen, Cloud, Usb, Upload } from 'lucide-react';
import { useNav, useHref } from '../lib/router';
import { machineById, machines, roles, servers } from '../data/mock';
import { useMe } from '../lib/me';
import { can } from '../lib/perm';
import { AreaChart, Head, Meter2, PixelIcon } from '../components/art';
import { Callout, Choice, CopyField, Empty, Field, KV, Num, PageHeader, Panel, Sel, Seg, SettingRow, Steps, Toggle, cx } from '../components/ui';
import { Onboard, Shell } from '../components/Shell';
import { ServerPage, useServer } from './server';
import { useState } from 'react';
import { host, isReal } from '../real/api';
import { RealSettings } from '../real/RealSettings';
import { pcMemoryDay, refreshNow } from '../real/live';
import { RealAppSettings } from '../real/RealAppSettings';
import { HostForFriends } from '../real/RealHosting';

function SubNav({ items, base, cur }: { items: { id: string; label: string; danger?: boolean }[]; base: string; cur: string }) {
  const href = useHref();
  return (
    <nav aria-label="Settings sections" className="md:w-48 shrink-0 flex md:flex-col gap-0.5 overflow-x-auto">
      {items.map((i) => (
        <a key={i.id} href={href(`${base}/${i.id}`)} aria-current={cur === i.id ? 'page' : undefined}
          className={cx('px-3 h-8 rounded-lg text-sm flex items-center whitespace-nowrap', cur === i.id ? 'bg-default font-medium text-foreground' : 'text-foreground/75 hover:bg-default/60', i.danger && cur !== i.id && 'text-danger')}>{i.label}</a>
      ))}
    </nav>
  );
}

function Section({ title, desc, children, action, danger, className }: { title: string; desc?: ReactNode; children: ReactNode; action?: ReactNode; danger?: boolean; className?: string }) {
  return (
    <section className={cx('mb-8', className)}>
      <div className="flex items-center justify-between gap-3 mb-3 min-h-8">
        <div><h2 className={cx('text-base font-semibold', danger && 'text-danger')}>{title}</h2>{desc && <p className="text-sm text-muted mt-0.5">{desc}</p>}</div>
        {action}
      </div>
      <Panel pad={false} className={danger ? 'border-danger/40' : undefined}><div className="px-5">{children}</div></Panel>
    </section>
  );
}

/* ---------- S-170 Server settings ---------- */

export function ServerSettingsScreen() {
  const { s, r } = useServer();
  const { route, openDialog, go } = useNav();
  const cur = route.path[3] ?? 'general';
  const owner = r === 'owner';
  if (isReal) return <ServerPage><RealSettings s={s} cur={cur} /></ServerPage>;
  const items = [
    { id: 'general', label: 'General' }, { id: 'gameplay', label: 'Gameplay' }, { id: 'roles', label: 'Members & roles' },
    { id: 'connection', label: 'Connection' }, { id: 'schedule', label: 'Schedule' },
    ...(owner ? [{ id: 'privacy', label: 'Privacy' }] : []), { id: 'advanced', label: 'Advanced' },
    ...(owner ? [{ id: 'danger', label: 'Danger zone', danger: true }] : []),
  ];
  const save = <div className="flex justify-end gap-2 mt-2"><Button variant="primary" onPress={() => toast.success('Settings saved', { description: 'Changes take effect at the next restart.' })}>Save changes</Button></div>;
  return (
    <ServerPage>
      <div className="flex flex-col md:flex-row gap-8">
        <SubNav items={items} base={`/s/${s.id}/settings`} cur={cur} />
        <div className="flex-1 min-w-0 max-w-[760px]">
          {cur === 'general' && <>
            <Section title="General">
              <div className="py-4 grid sm:grid-cols-[1fr_auto] gap-4 items-end">
                <Field label="Server name" defaultValue={s.name} desc="3 to 32 characters" />
                <div><Label className="text-sm font-medium block mb-1.5">Icon</Label><div className="flex items-center gap-2"><PixelIcon kind={s.icon} size={40} /><Button size="sm" variant="secondary">Change</Button></div></div>
              </div>
              <div className="pb-4"><TextField className="w-full" defaultValue="Our survival world since November. Build anywhere outside spawn town, keep farms running, no griefing."><Label>Welcome message</Label><TextArea rows={3} /></TextField></div>
              <div className="pb-4"><TextField className="w-full" defaultValue={'Be kind. No griefing or stealing.\nAsk before building next to someone.\nKeep redstone clocks off when you log out.'}><Label>Rules for new members</Label><TextArea rows={3} /></TextField></div>
              <SettingRow title="Players online at once" desc="20 players need about 8 GB"><Num label="Players online at once" defaultValue={s.max} min={1} max={100} /></SettingRow>
              <SettingRow title="Memory" desc={`5.1 GB used · ${machineById(s.machine).name} has 20.8 GB free`}><Num label="Memory in GB" defaultValue={s.memGb} min={2} max={24} unit="GB" /></SettingRow>
              <SettingRow title="Usual hours" desc="Shown to players, e.g. “Usually on 4 pm – 11 pm”."><Seg label="Usual hours" items={[{ id: 'a', label: 'Always on' }, { id: 's', label: 'Set hours' }]} /></SettingRow>
            </Section>{save}</>}
          {cur === 'gameplay' && <>
            <Section title="Gameplay">
              <SettingRow title="Difficulty"><Seg label="Difficulty" value="normal" items={[{ id: 'peaceful', label: 'Peaceful' }, { id: 'easy', label: 'Easy' }, { id: 'normal', label: 'Normal' }, { id: 'hard', label: 'Hard' }]} /></SettingRow>
              <SettingRow title="Game mode for new players"><Seg label="Game mode" items={[{ id: 's', label: 'Survival' }, { id: 'c', label: 'Creative' }, { id: 'a', label: 'Adventure' }]} /></SettingRow>
              <SettingRow title="Players can hurt each other"><Toggle label="PvP" defaultOn /></SettingRow>
              <SettingRow title="How far players can see" desc="12 is a good balance. Higher needs more memory."><div className="w-48"><Slider aria-label="How far players can see" defaultValue={12} minValue={4} maxValue={32}><Slider.Output>{({ state }) => `${state.values[0]} areas`}</Slider.Output><Slider.Track><Slider.Fill /><Slider.Thumb /></Slider.Track></Slider></div></SettingRow>
              <SettingRow title="Spawn protection" desc="Only staff can build this close to spawn."><Num label="Spawn protection in blocks" defaultValue={16} min={0} max={256} unit="blocks" /></SettingRow>
            </Section>{save}</>}
          {cur === 'roles' && <RolesSection />}
          {cur === 'connection' && <>
            <Section title="Addresses">
              <div className="py-4 space-y-2"><CopyField label="Java" value={s.address} />{s.bedrockAddress && <><CopyField label="Bedrock address" value={s.bedrockAddress} /><CopyField label="Bedrock port" value={s.bedrockPort ?? '19132'} /></>}</div>
            </Section>
            <Section title="How friends connect">
              <SettingRow title="playit.gg" desc={<span className="inline-flex items-center gap-1.5 flex-wrap"><span className="size-2 rounded-full bg-success" aria-hidden />Working · linked to jordan@example.com</span>}><Button size="sm" variant="secondary" onPress={() => openDialog('D-172', { dx: s.id })}>Relink</Button></SettingRow>
              <SettingRow title="Test the connection" desc="Checks that friends outside your home can join"><Button size="sm" variant="secondary" onPress={() => toast.success('Reachable from outside', { description: 'Java and Bedrock both answered in 48 ms.' })}>Run test</Button></SettingRow>
              <SettingRow title="Let Bedrock players join" desc="Phones, consoles and Windows Bedrock"><Toggle label="Let Bedrock players join" defaultOn={s.bedrock} /></SettingRow>
              <SettingRow title="Let console players join" desc="Xbox, PlayStation, Switch. Needs a few extra steps."><Button size="sm" variant="secondary" onPress={() => go(`/s/${s.id}/settings/console-players`)}>Set up…</Button></SettingRow>
            </Section></>}
          {cur === 'schedule' && <>
            <Section title="Backups"><SettingRow title="Automatic backups"><Seg label="Backup schedule" items={[{ id: 'd', label: 'Daily' }, { id: '12', label: 'Every 12 h' }, { id: '6', label: 'Every 6 h' }]} /></SettingRow><SettingRow title="Time" desc="Before Windows updates (4–6 am)"><div className="w-32"><Sel label="Backup time" ariaOnly defaultKey="400" items={[{ id: '230', label: '2:30 am' }, { id: '330', label: '3:30 am' }, { id: '400', label: '4:00 am' }]} /></div></SettingRow><SettingRow title="Keep for"><Num label="Keep backups for days" defaultValue={14} min={1} max={365} unit="days" /></SettingRow></Section>
            <Section title="Restarts"><SettingRow title="Daily restart" desc="Keeps it smooth · 60-second warning"><Toggle label="Daily restart" defaultOn /></SettingRow><SettingRow title="Update window" desc="“Tonight” updates install then, after the backup"><div className="w-40"><Sel label="Update window" ariaOnly defaultKey="4" items={[{ id: '3', label: '3:00 – 4:00 am' }, { id: '4', label: '4:00 – 5:00 am' }, { id: '5', label: '5:00 – 6:00 am' }]} /></div></SettingRow></Section>{save}</>}
          {cur === 'privacy' && owner && <>
            <Callout className="mb-4" title="Players see these settings">Shown before and after they join</Callout>
            <Section title="Privacy">
              <SettingRow title="Keep history for" desc="Chat, blocks, items and movement."><Seg label="Keep history for" value="30" items={[{ id: '7', label: '7 days' }, { id: '30', label: '30 days' }, { id: '90', label: '90 days' }]} /></SettingRow>
              <SettingRow title="Record private messages" desc="Off: private messages are never stored."><Toggle label="Record private messages" /></SettingRow>
              <SettingRow title="Show IP addresses in the console" desc="Only you, the owner, ever see them."><Toggle label="Show IP addresses" /></SettingRow>
              <SettingRow title="Players can hide from the map"><Toggle label="Players can hide from the map" defaultOn /></SettingRow>
              <SettingRow title="Players can see the live map"><Toggle label="Players can see the live map" defaultOn /></SettingRow>
              <SettingRow title="History storage used"><span className="text-sm">1.4 GB</span></SettingRow>
            </Section>{save}</>}
          {cur === 'advanced' && <>
            <SearchField aria-label="Search settings" className="max-w-sm mb-4"><SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Search all server settings" /></SearchField.Group></SearchField>
            <Section title="All server settings" desc="Every server.properties setting, explained">
              {([['Allow flight', 'allow-flight', 'Don’t kick for flying (some mods need it)', false], ['Simulation distance', 'simulation-distance', 'How far from players things keep running.', [10, 'chunks', 3, 32]], ['Max world size', 'max-world-size', 'How far the world goes from the center.', [29999984, 'blocks', 1, 29999984]], ['Network compression', 'network-compression-threshold', 'Lower uses less internet, more processor.', [256, 'bytes', 0, 4096]], ['Enforce secure chat', 'enforce-secure-profile', 'Requires signed chat messages.', true]] as [string, string, string, boolean | [number, string, number, number]][]).map(([n, k, d, v]) => (
                <SettingRow key={k} title={n} desc={<>{d}<span className="block font-mono text-xs mt-0.5">{k}</span></>}>{typeof v === 'boolean' ? <Toggle label={n} defaultOn={v} /> : <Num label={n} defaultValue={v[0]} unit={v[1]} min={v[2]} max={v[3]} width={v[0] > 99999 ? 'w-[150px]' : 'w-[120px]'} />}</SettingRow>
              ))}
            </Section>{save}</>}
          {cur === 'danger' && owner && <>
            <Section title="Danger zone" danger>
              <SettingRow title="Move to another machine" desc="Copies everything and starts it there. Play buttons update."><Button size="sm" variant="secondary" onPress={() => go(`/move/pick?s=${s.id}`)}>Move…</Button></SettingRow>
              <SettingRow title="Transfer ownership" desc="Give the server to an admin. You become an admin."><Button size="sm" variant="danger-soft" onPress={() => openDialog('D-180', { dx: s.id })}>Transfer…</Button></SettingRow>
              <SettingRow title="Delete server" desc="Removes the server for everyone."><Button size="sm" variant="danger-soft" onPress={() => openDialog('D-181', { dx: s.id })}>Delete…</Button></SettingRow>
            </Section></>}
          {(cur === 'privacy' || cur === 'danger') && !owner && <Callout title="Only the owner can change this">Ask Jordan.</Callout>}
        </div>
        <aside className="hidden 2xl:block w-[340px] shrink-0 space-y-4">
          <Panel title="At a glance">
            <KV k="Version" v={`${s.type} ${s.version}`} /><KV k="Memory" v={`${s.memGb} GB`} /><KV k="Players at once" v={String(s.max)} />
            <KV k="Address" v={<span className="font-mono text-[12.5px] whitespace-nowrap">{s.address}</span>} /><KV k="Bedrock" v={s.bedrock ? 'On' : 'Off'} /><KV k="Backups" v="Daily, 4:00 am" />
          </Panel>
          <Panel title="Last changed" pad={false}>
            <ul className="px-5 pb-4 space-y-2 text-sm">
              <li>Memory 6 → 8 GB<div className="text-xs text-muted">Jordan_Builds · Dec 12</div></li>
              <li>Welcome message<div className="text-xs text-muted">Pi_Crafter · Dec 8</div></li>
            </ul>
          </Panel>
        </aside>
      </div>
    </ServerPage>
  );
}

/* ---------- S-120 Roles ---------- */

function RolesSection() {
  const { openDialog } = useNav();
  const { r } = useServer();
  return (
    <>
      <Section title="Roles" desc="Higher first. People manage only roles below theirs." action={can(r, 'roles.manage') ? <Button size="sm" variant="primary" onPress={() => openDialog('D-120', { dx: 'new' })}><Plus className="size-4" /> New role</Button> : undefined}>
        <ul className="divide-y divide-border">
          {roles.map((ro, i) => (
            <li key={ro.id} className="flex items-center gap-3 py-3">
              <GripVertical className={cx('size-4 text-muted shrink-0', ro.id === 'owner' && 'invisible')} aria-hidden />
              <span className="size-3 rounded-full shrink-0" style={{ background: ro.color }} aria-hidden />
              <div className="flex-1 min-w-0">
                <div className="text-sm font-medium flex items-center gap-2">{ro.name}{ro.preset ? <span className="text-xs text-muted font-normal">Preset</span> : <Chip size="sm" variant="soft">Custom</Chip>}</div>
                <div className="text-xs text-muted truncate">{ro.summary}</div>
              </div>
              <span className="text-xs text-muted w-20 text-right">{ro.members} {ro.members === 1 ? 'person' : 'people'}</span>
              {ro.id !== 'owner' && can(r, 'roles.manage') && (
                <div className="flex gap-0.5">
                  <Button size="sm" variant="ghost" isIconOnly aria-label={`Move ${ro.name} up`} isDisabled={i <= 1 || ro.id === 'admin'}><ArrowUp className="size-4" /></Button>
                  <Button size="sm" variant="ghost" isIconOnly aria-label={`Move ${ro.name} down`} isDisabled={i === roles.length - 1 || ro.id === 'admin'}><ArrowDown className="size-4" /></Button>
                  <Button size="sm" variant="secondary" onPress={() => openDialog('D-120', { dx: ro.id })} isDisabled={r === 'admin' && ro.id === 'admin'}>Edit</Button>
                </div>
              )}
            </li>
          ))}
        </ul>
      </Section>
      <Section title="Who can invite">
        <SettingRow title="Invite links and codes" desc="People with these roles can invite new players."><div className="w-48"><Sel label="Who can invite" ariaOnly defaultKey="mod" items={[{ id: 'owner', label: 'Only me' }, { id: 'admin', label: 'Admin and above' }, { id: 'mod', label: 'Moderator and above' }]} /></div></SettingRow>
        <SettingRow title="New members join as"><div className="w-48"><Sel label="New members join as" ariaOnly defaultKey="player" items={[{ id: 'player', label: 'Player' }, { id: 'builder', label: 'Builder' }]} /></div></SettingRow>
      </Section>
    </>
  );
}

/* ---------- S-171 Console players ---------- */

export function ConsolePlayersScreen() {
  const { s } = useServer();
  const href = useHref();
  return (
    <Shell>
      <a href={href(`/s/${s.id}/settings/connection`)} className="inline-flex items-center gap-1 text-sm text-muted hover:text-foreground mb-4"><ChevronLeft className="size-4" /> Connection</a>
      <PageHeader title="Let console players join" sub="Consoles can’t type an address. A helper lets them find it." />
      <div className="max-w-2xl space-y-4">
        <Panel title="How it works">
          <Steps items={[
            { label: 'Turn on Bedrock players', state: 'done', detail: 'Already on for this server.' },
            { label: 'Turn on the console helper', state: 'current', detail: 'A friend account consoles join through' },
            { label: 'Players add the helper as a friend', state: 'todo', detail: 'Players add HFTServer as a friend once.' },
          ]} />
        </Panel>
        <Panel title="Helper account">
          <SettingRow title="Sign in a spare Microsoft account" desc="Don’t use your own; it shows as online all the time."><Button size="sm" variant="primary">Sign in…</Button></SettingRow>
        </Panel>
        <Callout tone="info">Depends on Microsoft and can break after console updates. We’ll tell you.</Callout>
      </div>
    </Shell>
  );
}

/* ---------- S-160 Machine ---------- */

export function MachineScreen() {
  const { route, openDialog, go } = useNav();
  const m = machineById(route.path[1] ?? 'jordan-pc');
  const on = servers.filter((s) => s.machine === m.id);
  const mine = m.mine;
  const off = !m.online;
  const lock = off ? `Turn on ${m.name} to change these` : undefined;
  return (
    <Shell>
      <PageHeader
        title={<span className="flex items-center gap-3">{m.name}<Chip size="sm" variant="soft" color={m.online ? 'success' : 'default'} className="gap-1.5"><span className={cx('size-1.5 rounded-full', m.online ? 'bg-success' : 'bg-muted')} aria-hidden />{m.online ? 'Online' : `Offline · last seen ${m.lastSeen}`}</Chip></span>}
        sub={`${m.os} · owned by ${m.owner}`}
        actions={<>
          {off && mine && (m.canWake
            ? <Button variant="primary" onPress={() => toast('Waking Jordan’s laptop…', { description: 'Usually under a minute.' })}><Power className="size-4" /> Wake</Button>
            : <Button variant="secondary" isDisabled><Power className="size-4" /> Wake</Button>)}
          {m.outdated && <Button variant="primary" onPress={() => openDialog('D-161', { dx: m.id })}><RefreshCw className="size-4" /> Update McManager</Button>}
        </>} />
      {m.outdated && <Callout tone="warning" className="mb-6" title={`McManager ${m.version} is out of date`}>6.0.0 is out. About 2 minutes; restarts this machine’s servers.</Callout>}
      {off && !mine && <Callout tone="info" className="mb-6" title={`Only ${m.owner} can turn it on`}>Nothing nearby can wake it.{m.usualHours ? ` ${m.owner} usually has it on ${m.usualHours}.` : ''}</Callout>}
      {off && mine && <Callout tone="info" className="mb-6" title={`${m.name} is off or asleep`}>{m.canWake ? 'Jordan’s PC is on the same network and can wake it.' : 'Nothing nearby can wake it. Turn it on by hand.'}</Callout>}
      <div className="grid gap-6 lg:grid-cols-[1fr_340px] 2xl:grid-cols-[1fr_380px]">
        <div className="space-y-6 min-w-0">
          {!m.online && <Panel title="Last 24 hours" sub="Memory in use"><Empty title={`No data while ${m.name} is off`} body={`Last seen ${m.lastSeen}`} /></Panel>}
          {m.online && <Panel title="Right now"><div className="grid sm:grid-cols-3 gap-6"><Meter2 value={m.cpu} max={100} label="Processor" detail={`${m.cpu}%`} /><Meter2 value={m.memUsed} max={m.memTotal} label="Memory" detail={`${m.memUsed} of ${m.memTotal} GB`} /><Meter2 value={m.diskUsed} max={m.diskTotal} label="Disk" detail={`${m.diskUsed} of ${m.diskTotal >= 1000 ? `${m.diskTotal / 1000} TB` : `${m.diskTotal} GB`}`} /></div></Panel>}
          {m.online && isReal && (() => { const d = pcMemoryDay(48, m.id); const hm = (t: number) => new Date(t).toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' }); return d.data.length > 1 ? <Panel title={Date.now() - d.from > 20 * 3600000 ? 'Last 24 hours' : `Since ${hm(d.from)}`} sub="Memory in use"><AreaChart data={d.data} max={m.memTotal} height={100} labels={[hm(d.from), 'Now']} ariaLabel={`Memory in use, now ${m.memUsed} of ${m.memTotal} GB`} /></Panel> : null; })()}
          {m.online && !isReal && <Panel title="Last 24 hours" sub="Memory in use"><AreaChart data={[8.2, 8.0, 7.9, 9.4, 10.8, 11.6, 12.4, 11.9, 11.2, 11.2].map((v) => +(v * m.memUsed / 11.2).toFixed(1))} max={m.memTotal} height={100} labels={['9 pm', '3 am', '9 am', '3 pm', 'Now']} ariaLabel={`Memory in use over 24 hours, now ${m.memUsed} of ${m.memTotal} GB`} /></Panel>}
          
          {m.online && isReal && (() => { const first = servers.find((x) => x.machine === m.id); return first ? <Panel title="Speed check" sub="Measures processor, memory and disk speed and compares with last time" action={<Button size="sm" variant="secondary" onPress={() => go(`/s/${first.id}/performance?v=tests&run=hardware`)}>Run speed check</Button>} pad={false} className="pb-3" /> : null; })()}
          {mine && !isReal && <Section title="Settings" desc={lock} className="max-w-[760px]">
            <div>
            <div className="py-4 max-w-md"><Field label="Name" defaultValue={m.name} desc={`What friends see, like “${m.name}”`} isDisabled={!!lock} /></div>
            {m.kind !== 'cloud' && <SettingRow title="Keep awake while people play" disabledReason={lock}><Toggle label="Keep awake" defaultOn isDisabled={!!lock} /></SettingRow>}
            <SettingRow title="Usual hours" disabledReason={lock}><div className="w-44"><Sel label="Usual hours" ariaOnly isDisabled={!!lock} defaultKey={m.usualHours ? 'set' : 'always'} items={[{ id: 'always', label: 'Always on' }, { id: 'set', label: m.usualHours ?? '4 pm – 11 pm' }]} /></div></SettingRow>
            <SettingRow title="People who can create servers here" disabledReason={lock}><Button size="sm" variant="secondary" isDisabled={!!lock} onPress={() => openDialog('D-162', { dx: m.id })}>Manage…</Button></SettingRow>
            </div>
          </Section>}
          {isReal && m.id === 'this-pc' && <HostForFriends />}
          {isReal && m.id !== 'this-pc' && <Section title="Danger zone" danger className="max-w-[760px]"><div><SettingRow title="Unpair this computer" desc={mine ? 'Its servers keep running there. This PC stops showing them until you pair again' : `Your servers keep running on ${m.name}. This PC stops showing them`}><Button size="sm" variant="danger-soft" onPress={() => host.forget(m.id).then(() => { toast.success(`${m.name} unpaired`); refreshNow(); go('/'); }).catch((e) => toast.danger('Couldn’t unpair', { description: String(e) }))}>Unpair…</Button></SettingRow></div></Section>}
          {mine && !isReal && <Section title="Danger zone" danger className="max-w-[760px]"><div><SettingRow title="Remove this machine" desc="Servers stay on its disk, shown as Unavailable"><Button size="sm" variant="danger-soft" onPress={() => openDialog('D-160', { dx: m.id })}>Remove…</Button></SettingRow></div></Section>}
        </div>
        <div className="space-y-4">
          <Panel title="Details">
            <KV k="System" v={m.os} /><KV k="Running for" v={m.uptime} /><KV k="McManager" v={m.version} />
            {isReal ? <KV k="Reachable from outside" v={on.some((x) => x.connection === 'playit') ? <span className="inline-flex items-center gap-1.5"><span className="size-2 rounded-full bg-success" aria-hidden />playit.gg</span> : 'Home network only'} /> : <>
            <KV k="Tailscale" v={m.online ? <span className="inline-flex items-center gap-1.5"><span className="size-2 rounded-full bg-success" aria-hidden />Connected</span> : 'Not reachable'} />
            <KV k="playit.gg" v={m.online ? <span className="inline-flex items-center gap-1.5"><span className="size-2 rounded-full bg-success" aria-hidden />Working</span> : '—'} /></>}
            {!mine && <KV k="Owner" v={m.owner} />}
          </Panel>
          <Panel title={`Servers on ${m.name}`} pad={false}>
            {on.length === 0 ? <div className="px-5 pb-4 text-sm text-muted">No servers here yet</div> : <ul className="divide-y divide-border">
              {on.map((s) => (
                <li key={s.id} className="flex items-center gap-3 px-5 py-3"><PixelIcon kind={s.icon} size={24} /><span className="flex-1 text-sm font-medium truncate">{s.name}</span><span className="text-xs text-muted whitespace-nowrap">{s.memGb} GB</span></li>
              ))}
            </ul>}
          </Panel>
        </div>
      </div>
    </Shell>
  );
}

/* ---------- S-200 App settings (+ S-131) ---------- */

export function AppSettingsScreen() {
  const { route, openDialog, theme, setTheme } = useNav();
  const me = useMe();
  const ownsServers = servers.filter((x) => x.myRole === 'owner').length;
  const isOwner = me.java === 'Jordan_Builds';
  const cur = route.path[1] ?? 'account';
  const items = [
    { id: 'account', label: 'Account' }, { id: 'appearance', label: 'Appearance' }, { id: 'notifications', label: 'Notifications' },
    { id: 'launchers', label: 'Launchers' }, { id: 'devices', label: 'Devices' }, { id: 'host', label: 'This PC as host' }, { id: 'privacy', label: 'Privacy' }, { id: 'about', label: 'About' },
  ];
  if (isReal) return <Shell><PageHeader title="Settings" /><RealAppSettings /></Shell>;
  return (
    <Shell>
      <PageHeader title="Settings" />
      <div className="flex flex-col md:flex-row gap-8">
        <SubNav items={items} base="/settings" cur={cur} />
        <div className="flex-1 min-w-0 max-w-[760px]">
          {cur === 'account' && <>
            <Section title="Microsoft account">
              <div className="flex items-center gap-4 py-4 border-b border-border"><Head name={me.java} color={me.color} size={48} ring /><div className="flex-1"><div className="font-semibold">{me.name}</div><div className="text-sm text-muted">{me.email}</div></div><Button size="sm" variant="secondary" onPress={() => openDialog('D-201')}>Switch account</Button></div>
              <SettingRow title="Java name"><span className="text-sm font-mono">{me.java}</span></SettingRow>
              <SettingRow title="Bedrock name (Xbox)"><span className="text-sm font-mono">{me.bedrock}</span></SettingRow>
              <SettingRow title="Sign out" desc="Servers on this PC keep running."><Button size="sm" variant="secondary" onPress={() => openDialog('D-202')}>Sign out…</Button></SettingRow>
            </Section></>}
          {cur === 'appearance' && <Section title="Appearance">
            <div className="py-4 grid grid-cols-3 gap-3">
              {([['system', 'System', <Laptop key="s" className="size-4" />], ['light', 'Light', <Sun key="l" className="size-4" />], ['dark', 'Dark', <Moon key="d" className="size-4" />]] as const).map(([id, l, ic]) => (
                <Choice key={id} title={<span className="inline-flex items-center gap-2">{ic}{l}</span>} selected={id === theme} onPress={() => id !== 'system' && setTheme(id)} />
              ))}
            </div>
            <SettingRow title="Language"><div className="w-44"><Sel label="Language" ariaOnly items={[{ id: 'en', label: 'English' }, { id: 'es', label: 'Español' }, { id: 'de', label: 'Deutsch' }]} /></div></SettingRow>
          </Section>}
          {cur === 'notifications' && <NotifSettings />}
          {cur === 'launchers' && <Section title="Launchers">
            <SettingRow title="Launcher" desc="Used when you press Play."><span className="inline-flex items-center gap-3"><span className="text-sm">Minecraft Launcher</span><Button size="sm" variant="secondary" onPress={() => openDialog('D-50', { dx: 'maple', ds: 'change' })}>Change…</Button></span></SettingRow>
            <SettingRow title="Game folder" desc="Minecraft’s usual folder."><Button size="sm" variant="secondary">Change…</Button></SettingRow>
            <SettingRow title="Memory for the game" desc="For McManager’s setups · 4 GB suits most mods"><Num label="Memory for the game in GB" defaultValue={4} min={2} max={16} unit="GB" /></SettingRow>
          </Section>}
          {cur === 'devices' && <Section title="Your devices" action={<Button size="sm" variant="secondary" onPress={() => openDialog('D-131')}><Plus className="size-4" /> Add phone</Button>}>
            <SettingRow title={<span className="inline-flex items-center gap-2"><Monitor className="size-4" aria-hidden />This PC <span className="text-muted font-normal">(this device)</span></span>} desc="Windows 11 · in use now"><span /></SettingRow>
            <SettingRow title={<span className="inline-flex items-center gap-2"><Smartphone className="size-4" aria-hidden />Galaxy A13</span>} desc="Android · 2 h ago"><Button size="sm" variant="danger-soft" onPress={() => toast('Galaxy A13 was signed out', { actionProps: { children: 'Undo', variant: 'tertiary' } })}>Remove…</Button></SettingRow>
          </Section>}
          {cur === 'host' && <Section title="This PC as host">
            <SettingRow title="Host servers on this PC" desc="Starts with Windows. Turning it off stops this PC’s servers."><Toggle label="Host servers on this PC" defaultOn /></SettingRow>
            <SettingRow title="Where servers are kept" desc="D:\McManager · 588 GB free"><Button size="sm" variant="secondary">Change…</Button></SettingRow>
            <SettingRow title="Keep PC awake while people play"><Toggle label="Keep awake" defaultOn /></SettingRow>
            <SettingRow title="Restart for Windows updates only 4–6 am"><Toggle label="Restart window" defaultOn /></SettingRow>
          </Section>}
          {cur === 'privacy' && <Section title="Your data">
            <SettingRow title="Download my data" desc="Everything McManager stored about you on every server."><Button size="sm" variant="secondary">Download</Button></SettingRow>
            <SettingRow title="Delete my McManager account" desc={isOwner ? `Transfer or delete your ${ownsServers} servers first` : 'Leaves every server and deletes your data'} disabledReason={isOwner ? 'Transfer or delete your servers first' : undefined}><Button size="sm" variant="danger-soft" isDisabled={isOwner}>Delete…</Button></SettingRow>
          </Section>}
          {cur === 'about' && <Section title="About McManager">
            <SettingRow title="Version"><span className="text-sm">6.0.0</span></SettingRow>
            <SettingRow title="Updates"><span className="text-sm inline-flex items-center gap-1.5"><Check className="size-4 text-success" aria-hidden />Up to date</span></SettingRow>
            <SettingRow title="Open-source licenses"><Button size="sm" variant="ghost">View</Button></SettingRow>
            <SettingRow title="What uninstalling does"><Button size="sm" variant="ghost" onPress={() => openDialog('D-203')}>Read</Button></SettingRow>
          </Section>}
        </div>
        <aside className="hidden 2xl:block w-[340px] shrink-0 space-y-4">
          <Panel title="Your account">
            <div className="flex items-center gap-3"><Head name={me.java} color={me.color} size={36} ring /><div className="min-w-0"><div className="text-sm font-medium truncate">{me.java}</div><div className="text-xs text-muted">Java · signed in with Microsoft</div></div></div>
          </Panel>
          <Panel title="Signed in on" pad={false}>
            <ul className="pb-2 text-sm">
              <li className="flex items-center justify-between px-5 py-2"><span>This PC</span><span className="text-xs text-muted">Now</span></li>
              {isOwner ? <li className="flex items-center justify-between px-5 py-2"><span>Galaxy A13</span><span className="text-xs text-muted">Today, 6:40 pm</span></li> : <li className="flex items-center justify-between px-5 py-2 text-muted"><span>Phone</span><span className="text-xs">Not added</span></li>}
            </ul>
          </Panel>
          <Panel title="McManager"><KV k="Version" v="6.0.0 · up to date" /><KV k="Notifications" v="On for this PC" /></Panel>
        </aside>
      </div>
    </Shell>
  );
}

const KINDS: { id: string; t: string; d: string; staff?: boolean; def?: boolean }[] = [
  { id: 'down', t: 'Server stopped unexpectedly', d: 'Crashes and unexpected stops', def: true },
  { id: 'offline', t: 'Machine went offline', d: 'Off for more than 10 minutes', def: true },
  { id: 'up', t: 'Server is back', d: 'When something you were told about recovers', def: true },
  { id: 'restart', t: 'Restart warnings', d: 'Before a planned restart', def: true },
  { id: 'upgraded', t: 'Minecraft version changed', d: 'Press Play and McManager updates your game', def: true },
  { id: 'follow', t: 'People I follow come online', d: 'Star someone on their profile', def: true },
  { id: 'joinleft', t: 'Anyone joins or leaves', d: 'Can be a lot on busy servers' },
  { id: 'update', t: 'Mod updates ready', d: 'Needs your approval', staff: true, def: true },
  { id: 'member', t: 'Someone joined with an invite', d: 'Includes invite requests', staff: true, def: true },
  { id: 'mod', t: 'Moderation actions', d: 'Kicks, mutes and bans by others', staff: true },
  { id: 'backup', t: 'Backup failed or disk full', d: '', staff: true, def: true },
  { id: 'slow', t: 'Server is struggling', d: 'Speed stayed low for 5 minutes', staff: true },
];

export function NotifSettings() {
  const { role, route, openDialog } = useNav();
  const sys = route.q.get('v') === 'off';
  const [srv] = useState('maple');
  const r = srv === 'sam' ? 'player' : role;
  return (
    <>
      {sys && <Callout tone="warning" className="mb-4" title="Windows is hiding notifications" action={<Button size="sm" variant="secondary">Open settings</Button>}>Focus is on, so McManager notifications won’t pop up.</Callout>}
      <Section title="What to tell me about" desc="Per server, within what the owner allows" action={<div className="w-60"><Sel label="Server" ariaOnly defaultKey={srv} items={servers.map((s) => ({ id: s.id, label: s.name, text: s.name }))} /></div>}>
        {KINDS.filter((k) => !(k.staff && r === 'player')).map((k) => (
          <SettingRow key={k.id} title={k.t} desc={k.d || undefined}>
            <Toggle label={k.t} defaultOn={k.def} />
          </SettingRow>
        ))}
        {r === 'player' && <>
          <div className="text-xs text-muted pt-5 pb-1">Moderators and above get these</div>
          {KINDS.filter((k) => k.staff).map((k) => (
            <SettingRow key={k.id} title={k.t} disabledReason="Moderators and above get these"><Toggle label={k.t} isDisabled /></SettingRow>
          ))}
        </>}
      </Section>
      <Section title="Quiet hours" desc="Still listed in Notifications">
        <SettingRow title="Quiet hours"><Toggle label="Quiet hours" defaultOn /></SettingRow>
        <SettingRow title="Hours"><span className="inline-flex items-center gap-2"><div className="w-28"><Sel label="Quiet from" ariaOnly defaultKey="23" items={[{ id: '21', label: '9:00 pm' }, { id: '22', label: '10:00 pm' }, { id: '23', label: '11:00 pm' }]} /></div><span className="text-sm text-muted">to</span><div className="w-28"><Sel label="Quiet until" ariaOnly defaultKey="8" items={[{ id: '6', label: '6:00 am' }, { id: '7', label: '7:00 am' }, { id: '8', label: '8:00 am' }]} /></div></span></SettingRow>
      </Section>
      <Section title="Devices that get notifications" action={<Button size="sm" variant="secondary" onPress={() => openDialog('D-131')}><Plus className="size-4" /> Add phone</Button>}>
        <SettingRow title="This PC (this device)" desc="Windows 11"><Toggle label="This PC" defaultOn /></SettingRow>
        <SettingRow title="Galaxy A13" desc="Android · connected"><Toggle label="Galaxy A13" defaultOn /></SettingRow>
        <SettingRow title="iPhone" desc="Notifications on iPhone aren’t available yet."><Toggle label="iPhone" isDisabled /></SettingRow>
      </Section>
    </>
  );
}

/* ---------- F22 Move (S-210/211/212) ---------- */

export function MoveScreen() {
  const { route, go } = useNav();
  const step = route.path[1] ?? 'pick';
  const [pick, setPick] = useState('oracle');
  if (step === 'progress' && route.q.get('v') === 'fail') return (
    <Onboard>
      <h1 className="text-2xl font-semibold tracking-tight">Couldn’t move Maple Valley SMP</h1>
      <p className="text-sm text-muted mt-1 mb-6">It didn’t start on Oracle Cloud, so it’s back on Jordan’s PC, unchanged.</p>
      <Panel><Steps items={[
        { label: 'Backup made', state: 'done', detail: '6.8 GB · 9:46 pm' }, { label: 'Copied to Oracle Cloud', state: 'done' },
        { label: 'Start on Oracle Cloud', state: 'error', detail: 'Java 25 is missing. Update McManager on Oracle Cloud.' },
        { label: 'Back on Jordan’s PC', state: 'done', detail: 'Players can join again.' },
      ]} /></Panel>
      <div className="flex gap-2 mt-6"><Button variant="primary" onPress={() => go('/machines/oracle?d=D-161&dx=oracle')}>Update Oracle Cloud…</Button><Button variant="secondary" onPress={() => go('/s/maple/overview')}>Go to server</Button></div>
    </Onboard>
  );
  if (step === 'progress') return (
    <Onboard>
      <h1 className="text-2xl font-semibold tracking-tight">Moving Maple Valley SMP</h1>
      <p className="text-sm text-muted mt-1 mb-6">Jordan’s PC → Oracle Cloud</p>
      <Panel><Steps items={[
        { label: 'Backup made', state: 'done', detail: '6.8 GB · 9:46 pm' }, { label: 'Server stopped', state: 'done' },
        { label: 'Copying', state: 'active', detail: '4.1 of 6.8 GB · about 3 min left' }, { label: 'Start on Oracle Cloud', state: 'todo' },
        { label: 'Connection test', state: 'todo' }, { label: 'Update addresses and players’ Play setups', state: 'todo' },
      ]} /></Panel>
      <p className="text-xs text-muted mt-4">You can close this. We’ll tell you when it’s done.</p>
      <Button variant="secondary" className="mt-4" onPress={() => go('/home')}>Go to Home</Button>
    </Onboard>
  );
  if (step === 'done') return (
    <Onboard>
      <div className="size-12 rounded-2xl bg-success-soft text-success grid place-items-center mb-4"><Check className="size-6" /></div>
      <h1 className="text-2xl font-semibold tracking-tight">Moved to Oracle Cloud</h1>
      <p className="text-sm text-muted mt-1 mb-6">Running there. Play buttons already point to it.</p>
      <Panel><KV k="New address" v={<span className="font-mono text-[13px]">bright-moss.joinmc.link</span>} /><KV k="Old copy" v="Kept on Jordan’s PC · 6.8 GB" /></Panel>
      <p className="text-xs text-muted mt-3">Members got the new address for plain Minecraft.</p>
      <div className="flex gap-2 mt-6"><Button variant="danger-soft" onPress={() => toast.success('Old copy deleted', { description: '6.8 GB freed on Jordan’s PC.' })}><Trash2 className="size-4" /> Delete old copy…</Button><Button variant="primary" onPress={() => go('/s/maple/overview')}>Go to server</Button></div>
    </Onboard>
  );
  return (
    <Onboard>
      <h1 className="text-2xl font-semibold tracking-tight">Move Maple Valley SMP</h1>
      <p className="text-sm text-muted mt-1 mb-6">Needs 8 GB memory and 14 GB disk</p>
      <div className="space-y-3">
        <Choice title="Oracle Cloud" desc="17.9 GB memory free · 162 GB disk free · always on" selected={pick === 'oracle'} onPress={() => setPick('oracle')} icon={<Cloud className="size-5 text-muted" />} />
        <Choice title="Jordan’s laptop" desc="Off · last seen Dec 17, 6:10 pm" disabled disabledReason="Off · turn it on first" icon={<Laptop className="size-5 text-muted" />} />
      </div>
      <Callout className="mt-6" tone="info">About 6 minutes offline. Players get a 60‑second warning.</Callout>
      <div className="flex justify-end gap-2 mt-6"><Button variant="tertiary" onPress={() => go('/s/maple/settings/danger')}>Cancel</Button><Button variant="primary" onPress={() => go('/move/progress')}>Move now</Button></div>
    </Onboard>
  );
}

/* ---------- S-220 Bring back from backup ---------- */

export function RestoreFromBackupScreen() {
  const { go } = useNav();
  const [src, setSrc] = useState('drive');
  return (
    <Onboard back="/start">
      <h1 className="text-2xl font-semibold tracking-tight">Bring back a server from a backup</h1>
      <p className="text-sm text-muted mt-1 mb-6">After a broken machine or a new PC. Members and roles come back.</p>
      <div className="space-y-3">
        <Choice icon={<Usb className="size-5 text-muted" />} title="External drive or folder" desc="Found 2 McManager backups on E:\McManager Backups" selected={src === 'drive'} onPress={() => setSrc('drive')} />
        <Choice icon={<Cloud className="size-5 text-muted" />} title="Cloud folder" desc="A Google Drive, OneDrive or Dropbox folder on this PC" selected={src === 'cloud'} onPress={() => setSrc('cloud')} />
        <Choice icon={<Upload className="size-5 text-muted" />} title="A backup file" desc=".mcbackup or .zip" selected={src === 'file'} onPress={() => setSrc('file')} />
      </div>
      {src === 'drive' && (
        <Panel className="mt-6" title="Backups found" pad={false}>
          <ul className="divide-y divide-border">
            {[['Maple Valley SMP', 'Today, 4:00 am · 6.8 GB · 7 members', 'grass'], ['Creative Lab', 'Today, 4:00 am · 1.2 GB · 3 members', 'creative']].map(([n, d, ic], i) => (
              <li key={n}><label className="flex items-center gap-3 px-5 py-3 cursor-pointer"><PixelIcon kind={ic as 'grass'} size={28} /><div className="flex-1"><div className="text-sm font-medium">{n}</div><div className="text-xs text-muted">{d}</div></div><input type="radio" name="bk" defaultChecked={i === 0} className="size-4 accent-[var(--accent)]" /></label></li>
            ))}
          </ul>
        </Panel>
      )}
      <div className="mt-6"><Sel label="Put it on" items={[{ id: 'this', label: 'This PC (Jordan’s new PC) · 24 GB free' }, { id: 'oracle', label: 'Oracle Cloud · 17.9 GB free' }]} /></div>
      <p className="text-xs text-muted mt-3">Members are told when their app next connects.</p>
      <div className="flex justify-end gap-2 mt-6"><Button variant="primary" onPress={() => go('/create/progress?restore=1')}>Bring it back</Button></div>
    </Onboard>
  );
}

