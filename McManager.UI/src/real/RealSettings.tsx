/* Server settings in the desktop app. Name, memory and player limit are kept by the host; game settings live in
   server.properties and McManager's own schedule in the agent's settings. Every value shown is the saved one. */
import { Trash2 } from 'lucide-react';
import { GoPublic } from './RealPublic';
import { BedrockPanel } from './RealBedrock';
import { Button, Input, Label, SearchField, TextArea, TextField, toast } from '@heroui/react';
import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { Callout, CopyField, KV, Num, Panel, Seg, SettingRow, Toggle, TypeToConfirm, cx } from '../components/ui';
import { PixelIcon } from '../components/art';
import { machines, type Server } from '../data/mock';
import { useNav, useHref } from '../lib/router';
import { host } from './api';
import { agent, check, raw, refreshNow } from './live';
import { Confirm, size } from './RealTabs';

type J = Record<string, any>;
type Props = Record<string, string>;

function Section({ title, desc, children, danger }: { title: string; desc?: ReactNode; children: ReactNode; danger?: boolean }) {
  return (
    <section className="mb-8">
      <div className="mb-3"><h2 className={cx('text-base font-semibold', danger && 'text-danger')}>{title}</h2>{desc && <p className="text-sm text-muted mt-0.5">{desc}</p>}</div>
      <Panel pad={false} className={danger ? 'border-danger/40' : undefined}><div className="px-5">{children}</div></Panel>
    </section>
  );
}

const parse = (rawText: string): Props => Object.fromEntries(rawText.split('\n').filter((l) => l.includes('=') && !l.startsWith('#')).map((l) => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1).trim()]));
/** Keys McManager manages itself: changing them by hand would break the connection to the server. */
const MANAGED = ['server-port', 'enable-rcon', 'rcon.port', 'rcon.password', 'white-list', 'enforce-whitelist', 'online-mode', 'query.port', 'enable-query', 'management-server-enabled', 'management-server-port', 'management-server-secret', 'management-server-host', 'management-server-tls-enabled', 'management-server-tls-keystore', 'management-server-tls-keystore-password'];
const PROP_HELP: Record<string, string> = {
  'allow-flight': 'Don’t kick players for flying (some mods need it)', 'simulation-distance': 'How far from players things keep running',
  'view-distance': 'How far players can see', 'spawn-protection': 'Only staff can build this close to spawn', 'max-world-size': 'How far the world goes from the center',
  'network-compression-threshold': 'Lower uses less internet, more processor', 'enforce-secure-profile': 'Requires signed chat messages', 'motd': 'Shown under the name in the server list',
  'difficulty': 'peaceful, easy, normal or hard', 'gamemode': 'For new players', 'pvp': 'Players can hurt each other', 'hardcore': 'One life only', 'level-seed': 'Used only when a new world is made',
};

export function RealSettings({ s, cur }: { s: Server; cur: string }) {
  const { go } = useNav();
  const href = useHref();
  const [props, setProps] = useState<Props | null>(null);
  const [cfg, setCfg] = useState<J | null>(null);
  const [edit, setEdit] = useState<Props>({});
  const [cfgEdit, setCfgEdit] = useState<J>({});
  const [hostEdit, setHostEdit] = useState<{ name?: string; memoryMb?: number; maxPlayers?: number }>({});
  const [saving, setSaving] = useState(false);
  const [needsRestart, setNeedsRestart] = useState(false);
  const [q, setQ] = useState('');
  const [del, setDel] = useState(false);
  const [delOk, setDelOk] = useState(false);
  const [restartAsk, setRestartAsk] = useState(false);
  const [changes, setChanges] = useState<J[]>([]);
  const sum = raw[s.id]?.summary ?? {};
  const st = raw[s.id]?.status ?? {};
  const load = async () => {
    const [p, c, a] = await Promise.all([
      agent<{ raw: string }>(s.id, 'GET', 'config/properties').catch(() => null),
      agent<J>(s.id, 'GET', 'settings').catch(() => null),
      agent<J[]>(s.id, 'GET', 'activity?max=300').catch(() => []),
    ]);
    if (p) setProps(parse(p.raw)); if (c) setCfg(c);
    setChanges(a.filter((x) => x.kind === 'config').slice(0, 4));
  };
  useEffect(() => { load(); setEdit({}); setCfgEdit({}); setHostEdit({}); }, [s.id]);

  const prop = (k: string) => edit[k] ?? props?.[k] ?? '';
  const setProp = (k: string, v: string) => setEdit((e) => ({ ...e, [k]: v }));
  const conf = (k: string) => cfgEdit[k] ?? cfg?.[k];
  const setConf = (k: string, v: unknown) => setCfgEdit((e) => ({ ...e, [k]: v }));
  const dirty = Object.keys(edit).some((k) => edit[k] !== props?.[k]) || Object.keys(cfgEdit).length > 0 || Object.keys(hostEdit).length > 0;
  const memMb = hostEdit.memoryMb ?? sum.memoryMb ?? 4096;
  const mach = machines.find((m) => m.id === s.machine);
  const totalGb = s.machine === 'this-pc' ? Math.floor((check?.memoryTotalMb ?? 0) / 1024) : mach?.memTotal ?? 0;

  const save = async () => {
    setSaving(true);
    try {
      const values = Object.fromEntries(Object.entries(edit).filter(([k, v]) => v !== props?.[k]));
      if (Object.keys(hostEdit).length) await host.edit(s.id, hostEdit);
      if (Object.keys(values).length) await agent(s.id, 'PUT', 'config/properties', { values });
      if (Object.keys(cfgEdit).length) await agent(s.id, 'PUT', 'settings', { ...cfg, ...cfgEdit });
      const restart = Object.keys(values).length > 0 || hostEdit.memoryMb != null;
      setEdit({}); setCfgEdit({}); setHostEdit({});
      await load(); refreshNow();
      if (restart && s.state === 'running') { setNeedsRestart(true); toast.success('Saved', { description: 'Restart the server to use the new settings' }); }
      else toast.success('Saved');
    } catch (e) { toast.danger('Couldn’t save', { description: String(e) }); }
    setSaving(false);
  };
  const restart = async () => {
    setRestartAsk(false);
    try { await host.action(s.id, 'restart'); setNeedsRestart(false); toast.success('Restarting', { description: 'Back in about a minute' }); refreshNow(); }
    catch (e) { toast.danger('Couldn’t restart', { description: String(e) }); }
  };
  const remove = async () => {
    setDel(false);
    const t = toast(`Deleting ${s.name}…`, { timeout: 0 });
    try { await host.remove(s.id); toast.close(t); toast.success(`${s.name} deleted`, { description: 'Its files were moved to McManager’s “deleted” folder' }); refreshNow(); go('/'); }
    catch (e) { toast.close(t); toast.danger('Couldn’t delete it', { description: String(e) }); }
  };

  const items = [
    { id: 'general', label: 'General' }, { id: 'gameplay', label: 'Gameplay' }, { id: 'connection', label: 'Connection' },
    { id: 'schedule', label: 'Schedule' }, { id: 'updates', label: 'Updates' }, { id: 'advanced', label: 'Advanced' }, { id: 'danger', label: 'Danger zone', danger: true },
  ];
  const page = items.some((i) => i.id === cur) ? cur : 'general';
  const allProps = useMemo(() => Object.keys(props ?? {}).filter((k) => !MANAGED.includes(k)).sort(), [props]);
  const shownProps = allProps.filter((k) => !q || `${k} ${PROP_HELP[k] ?? ''}`.toLowerCase().includes(q.toLowerCase()));
  const saveBar = (
    <div className="flex justify-end gap-2 mt-2">
      {dirty && <Button variant="tertiary" onPress={() => { setEdit({}); setCfgEdit({}); setHostEdit({}); }}>Undo changes</Button>}
      <Button variant="primary" isDisabled={!dirty} isPending={saving} onPress={save}>Save changes</Button>
    </div>
  );
  const interval = conf('backupIntervalHours') ?? 12;
  const restartTime: string = conf('dailyRestartTime') ?? '';

  return (
    <div className="flex flex-col md:flex-row gap-8">
      <nav aria-label="Settings sections" className="md:w-48 shrink-0 flex md:flex-col gap-0.5 overflow-x-auto">
        {items.map((i) => (
          <a key={i.id} href={href(`/s/${s.id}/settings/${i.id}`)} aria-current={page === i.id ? 'page' : undefined}
            className={cx('px-3 h-8 rounded-lg text-sm flex items-center whitespace-nowrap', page === i.id ? 'bg-default font-medium text-foreground' : 'text-foreground/75 hover:bg-default/60', i.danger && page !== i.id && 'text-danger')}>{i.label}</a>
        ))}
      </nav>
      <div className="flex-1 min-w-0 max-w-[760px]">
        {needsRestart && <Callout className="mb-4" title="Restart to use the new settings" action={<Button size="sm" variant="secondary" onPress={() => setRestartAsk(true)}>Restart now</Button>}>{st.playersOnline ? `${st.playersOnline} playing right now` : 'Nobody is playing right now'}</Callout>}
        {page === 'general' && <>
          <Section title="General">
            <div className="py-4 grid sm:grid-cols-[1fr_auto] gap-4 items-end">
              <TextField className="w-full" value={hostEdit.name ?? s.name} onChange={(v) => setHostEdit((h) => ({ ...h, name: v }))} isInvalid={(hostEdit.name ?? s.name).trim().length < 3 || (hostEdit.name ?? s.name).trim().length > 32}>
                <Label>Server name</Label><Input />
              </TextField>
              <div><div className="text-sm font-medium mb-1.5">Icon</div><PixelIcon kind={s.icon} size={40} /></div>
            </div>
            <div className="pb-4">
              <TextField className="w-full" value={prop('motd')} onChange={(v) => setProp('motd', v.replace(/\n/g, ' '))}><Label>Server list message</Label><TextArea rows={2} /></TextField>
              <p className="text-xs text-muted mt-1">Shown under the name in Minecraft’s server list</p>
            </div>
            <SettingRow title="Players online at once"><Num key={`mp-${sum.maxPlayers}`} label="Players online at once" defaultValue={sum.maxPlayers ?? s.max} min={1} max={200} onChange={(v) => setHostEdit((h) => ({ ...h, maxPlayers: v }))} /></SettingRow>
            <SettingRow title="Memory" desc={`${st.heapUsedMb ? `${size(st.heapUsedMb * 1048576)} in use now · ` : ''}${mach?.name ?? 'This PC'} has ${totalGb} GB${hostEdit.memoryMb ? ' · applies at the next restart' : ''}`}>
              <Num key={`mem-${sum.memoryMb}`} label="Memory in GB" defaultValue={Math.round(memMb / 1024)} min={1} max={Math.max(2, totalGb - 1)} unit="GB" onChange={(v) => setHostEdit((h) => ({ ...h, memoryMb: v * 1024 }))} />
            </SettingRow>
          </Section>{saveBar}</>}
        {page === 'gameplay' && <>
          <Section title="Gameplay">
            <SettingRow title="Difficulty"><Seg label="Difficulty" value={prop('difficulty') || 'easy'} onChange={(v) => setProp('difficulty', v)} items={[{ id: 'peaceful', label: 'Peaceful' }, { id: 'easy', label: 'Easy' }, { id: 'normal', label: 'Normal' }, { id: 'hard', label: 'Hard' }]} /></SettingRow>
            <SettingRow title="Game mode for new players"><Seg label="Game mode" value={prop('gamemode') || 'survival'} onChange={(v) => setProp('gamemode', v)} items={[{ id: 'survival', label: 'Survival' }, { id: 'creative', label: 'Creative' }, { id: 'adventure', label: 'Adventure' }]} /></SettingRow>
            <SettingRow title="Players can hurt each other"><Toggle label="PvP" isSelected={prop('pvp') !== 'false'} onChange={(v) => setProp('pvp', String(v))} /></SettingRow>
            <SettingRow title="How far players can see" desc="In chunks of 16 blocks. 10 to 12 is a good balance; higher needs more memory"><Num key={`vd-${props?.['view-distance']}`} label="View distance" defaultValue={+(props?.['view-distance'] ?? 10)} min={3} max={32} unit="chunks" onChange={(v) => setProp('view-distance', String(v))} /></SettingRow>
            <SettingRow title="How far things keep running" desc="Farms and mobs work this far from players"><Num key={`sd-${props?.['simulation-distance']}`} label="Simulation distance" defaultValue={+(props?.['simulation-distance'] ?? 10)} min={3} max={32} unit="chunks" onChange={(v) => setProp('simulation-distance', String(v))} /></SettingRow>
            <SettingRow title="Spawn protection" desc="Only staff can build this close to spawn"><Num key={`sp-${props?.['spawn-protection']}`} label="Spawn protection in blocks" defaultValue={+(props?.['spawn-protection'] ?? 16)} min={0} max={256} unit="blocks" onChange={(v) => setProp('spawn-protection', String(v))} /></SettingRow>
          </Section>{saveBar}</>}
        {page === 'connection' && <>
          <Section title="Addresses">
            <div className="py-4 space-y-2">
              {sum.address && <CopyField label="For friends (anywhere)" value={sum.address} />}
              <CopyField label="On your home network" value={sum.lanAddress ?? s.address} />
            </div>
          </Section>
          {!sum.address && <Callout title="Only people on your home network can join"><div className="space-y-3"><p>Friends elsewhere need an address that works over the internet.</p><GoPublic id={s.id} size="sm" /></div></Callout>}
          <div className="mt-6"><Panel title="Can friends connect?" sub="Checks ports, the firewall and your router, then says what to fix" action={<Button size="sm" variant="secondary" isDisabled={s.state !== 'running'} onPress={() => go(`/s/${s.id}/performance?v=tests&run=connectivity`)}>Check connection</Button>} pad={false} className="pb-3" /></div>
          <div className="mt-6"><BedrockPanel id={s.id} running={s.state === 'running'} /></div>
        </>}
        {page === 'schedule' && <>
          <Section title="Backups">
            <SettingRow title="Automatic backups"><Seg label="Backup schedule" value={String(interval)} onChange={(v) => setConf('backupIntervalHours', +v)} items={[{ id: '0', label: 'Off' }, { id: '24', label: 'Daily' }, { id: '12', label: 'Every 12 h' }, { id: '6', label: 'Every 6 h' }]} /></SettingRow>
            <SettingRow title="How many to keep" desc="Older ones are removed. Safety backups before updates are kept separately"><Num key={`bk-${cfg?.backupKeep}`} label="Backups to keep" defaultValue={cfg?.backupKeep ?? 10} min={1} max={100} onChange={(v) => setConf('backupKeep', v)} /></SettingRow>
          </Section>
          <Section title="Restarts">
            <SettingRow title="Daily restart" desc={restartTime ? `Players get a ${conf('restartWarningSeconds') ?? 60}-second warning` : 'Off'}><Toggle label="Daily restart" isSelected={!!restartTime} onChange={(v) => setConf('dailyRestartTime', v ? '05:00' : '')} /></SettingRow>
            {restartTime && <SettingRow title="Time"><input type="time" aria-label="Restart time" value={restartTime} onChange={(e) => setConf('dailyRestartTime', e.target.value)} className="h-9 rounded-lg border border-border bg-field px-2 text-sm" /></SettingRow>}
          </Section>
          <TimedCommands list={(conf('scheduledCommands') as Timed[] | undefined) ?? []} onChange={(v) => setConf('scheduledCommands', v)} />
          {saveBar}</>}
        {page === 'updates' && <>
          <Section title="Mod and Minecraft updates">
            <SettingRow title="Look for updates" desc="McManager checks Modrinth and Fabric"><Seg label="How often to look" value={String(conf('updateCheckHours') ?? 6)} onChange={(v) => setConf('updateCheckHours', +v)} items={[{ id: '0', label: 'Never' }, { id: '24', label: 'Daily' }, { id: '6', label: 'Every 6 h' }, { id: '1', label: 'Hourly' }]} /></SettingRow>
            <SettingRow title="Test updates first" desc="Starts a copy of the server with the updates before asking you"><Toggle label="Test updates first" isSelected={!!conf('autoTestUpdates')} onChange={(v) => setConf('autoTestUpdates', v)} /></SettingRow>
            <SettingRow title="Move to new Minecraft versions" desc="Once every mod is ready for it. You still approve it"><Toggle label="Move to new Minecraft versions" isSelected={!!conf('allowVersionUpgrades')} onChange={(v) => setConf('allowVersionUpgrades', v)} /></SettingRow>
            <SettingRow title="Only update when nobody’s on" desc={`Waits up to ${conf('maxWaitForEmptyHours') ?? 12} h for everyone to leave`}><Toggle label="Only update when nobody’s on" isSelected={!!conf('applyOnlyWhenEmpty')} onChange={(v) => setConf('applyOnlyWhenEmpty', v)} /></SettingRow>
            <SettingRow title="Include beta mods" desc="Newer, less tested versions"><Toggle label="Include beta mods" isSelected={!!conf('includeBetaMods')} onChange={(v) => setConf('includeBetaMods', v)} /></SettingRow>
          </Section>{saveBar}</>}
        {page === 'advanced' && <>
          <SearchField aria-label="Search settings" className="max-w-sm mb-4" value={q} onChange={setQ}><SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Search server.properties" /><SearchField.ClearButton /></SearchField.Group></SearchField>
          <Section title="All server settings" desc="Every line of server.properties. Settings McManager manages itself (ports, whitelist, remote console) are left out">
            {shownProps.map((k) => {
              const v = prop(k); const isBool = v === 'true' || v === 'false';
              return (
                <SettingRow key={k} title={<span className="font-mono text-[13px]">{k}</span>} desc={PROP_HELP[k]}>
                  {isBool ? <Toggle label={k} isSelected={v === 'true'} onChange={(x) => setProp(k, String(x))} />
                    : <input aria-label={k} value={v} onChange={(e) => setProp(k, e.target.value)} className={cx('h-8 rounded-lg border bg-field px-2 text-sm w-56 max-w-full', edit[k] != null && edit[k] !== props?.[k] ? 'border-accent' : 'border-border')} />}
                </SettingRow>
              );
            })}
          </Section>
          <div className="sticky bottom-4">{saveBar}</div></>}
        {page === 'danger' && <>
          <Section title="Danger zone" danger>
            <SettingRow title="Delete server" desc="Stops it and removes it from McManager. Its files are kept in McManager’s “deleted” folder"><Button size="sm" variant="danger-soft" onPress={() => { setDelOk(false); setDel(true); }}>Delete…</Button></SettingRow>
          </Section></>}
      </div>
      <aside className="hidden 2xl:block w-[340px] shrink-0 space-y-4">
        <Panel title="At a glance">
          <KV k="Version" v={`${s.type} ${s.version}`} /><KV k="Memory" v={`${Math.round((sum.memoryMb ?? 0) / 1024)} GB`} /><KV k="Players at once" v={String(sum.maxPlayers ?? s.max)} />
          <KV k="Address" v={<span className="font-mono text-[12.5px] whitespace-nowrap">{sum.address ?? sum.lanAddress}</span>} />
          <KV k="Backups" v={cfg ? (cfg.backupIntervalHours ? `Every ${cfg.backupIntervalHours === 24 ? 'day' : `${cfg.backupIntervalHours} h`}` : 'Off') : '…'} />
          <KV k="Daily restart" v={cfg ? (cfg.dailyRestartTime || 'Off') : '…'} />
        </Panel>
        {changes.length > 0 && (
          <Panel title="Last changed" pad={false}>
            <ul className="px-5 pb-4 space-y-2 text-sm">
              {changes.map((c) => <li key={c.id}>{c.title}{c.detail && <span className="text-muted">: {c.detail}</span>}<div className="text-xs text-muted">{new Date(c.at).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' })}</div></li>)}
            </ul>
          </Panel>
        )}
      </aside>
      {restartAsk && <Confirm title={`Restart ${s.name}?`} body={st.playersOnline ? `${st.playersOnline} ${st.playersOnline === 1 ? 'person is' : 'people are'} playing. The server is back in about a minute.` : 'Nobody is playing. The server is back in about a minute.'} action="Restart" onCancel={() => setRestartAsk(false)} onConfirm={restart} />}
      {del && (
        <Confirm title={`Delete ${s.name}?`} danger action="Delete" body="Friends can no longer join. The world and backups are moved to McManager’s “deleted” folder, not erased."
          extra={<TypeToConfirm word={s.name} onValid={setDelOk} />} disabled={!delOk} onCancel={() => setDel(false)} onConfirm={remove} />
      )}
    </div>
  );
}

type Timed = { enabled: boolean; time: string; command: string };
function TimedCommands({ list, onChange }: { list: Timed[]; onChange: (v: Timed[]) => void }) {
  const set = (i: number, p: Partial<Timed>) => onChange(list.map((c, j) => (j === i ? { ...c, ...p } : c)));
  return (
    <Section title="Timed commands" desc={<>A console command that runs every day, like <span className="font-mono">say Good morning</span></>}>
      <div className="space-y-2">
        {list.map((c, i) => (
          <div key={i} className="flex items-center gap-3">
            <Toggle label={`Timed command ${i + 1} on`} isSelected={c.enabled} onChange={(v) => set(i, { enabled: v })} />
            <input type="time" aria-label="Time" value={c.time} onChange={(e) => set(i, { time: e.target.value })} className="h-9 rounded-lg border border-border bg-field px-2 text-sm tabular-nums" />
            <input aria-label="Command" value={c.command} placeholder="say Good morning" onChange={(e) => set(i, { command: e.target.value.replace(/^\//, '') })} className="h-9 min-w-0 flex-1 rounded-lg border border-border bg-field px-3 font-mono text-sm" />
            <Button isIconOnly size="sm" variant="ghost" aria-label={`Remove timed command ${i + 1}`} onPress={() => onChange(list.filter((_, j) => j !== i))}><Trash2 className="size-4" /></Button>
          </div>
        ))}
      </div>
      <Button size="sm" variant="secondary" className="mt-3" onPress={() => onChange([...list, { enabled: true, time: '08:00', command: '' }])}>Add a timed command</Button>
    </Section>
  );
}
