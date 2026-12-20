/* Real versions of the Map, Activity and Backups tabs (desktop app). Data comes from the server's agent. */
import { Button, Chip, Dropdown, Input, Label, Modal, SearchField, Table, toast } from '@heroui/react';
import { Archive, Copy, HardDrive, Minus, MoreHorizontal, Plus, Shield, ShieldCheck, Trash2 } from 'lucide-react';
import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { Bars, Head } from '../components/art';
import { Empty, Panel, Seg, SettingRow, Sw, Toggle, cx } from '../components/ui';
import { machines, type Server } from '../data/mock';
import { useNav } from '../lib/router';
import { agent, raw, refreshNow, sentence } from './live';
const cap = (t: string) => t.charAt(0).toUpperCase() + t.slice(1);
import { RealMap, useRealMap } from './RealMap';

type J = Record<string, any>;
const when = (iso: string) => {
  const d = new Date(iso), now = new Date();
  const day = d.toDateString() === now.toDateString() ? 'Today' : d.toDateString() === new Date(now.getTime() - 86400000).toDateString() ? 'Yesterday' : d.toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
  return `${day} ${d.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' })}`;
};
export const size = (b: number) => (b >= 1073741824 ? `${(b / 1073741824).toFixed(1)} GB` : b >= 1048576 ? `${Math.round(b / 1048576)} MB` : `${Math.max(1, Math.round(b / 1024))} KB`);

/* ---------- Map ---------- */

const ZOOMS = [128, 256, 512, 1024];
export function RealMapTab({ s }: { s: Server }) {
  const [z, setZ] = useState(1);
  const { players } = useRealMap(s.id, ZOOMS[z]);
  return (
    <>
      <div className="relative rounded-2xl border border-border overflow-hidden h-[calc(100vh-240px)] min-h-[420px] max-md:h-[60vh] bg-[#1d2a1f]">
        <RealMap id={s.id} radius={ZOOMS[z]} className="absolute inset-0" />
        <div className="absolute right-3 top-3 w-56 rounded-2xl bg-surface/95 backdrop-blur shadow p-2">
          <div className="text-xs font-medium text-muted px-2 py-1">Online now · {players.length}</div>
          {players.length === 0 && <div className="px-2 pb-1 text-sm text-muted">Nobody</div>}
          {players.map((p) => (
            <div key={p.name} className="flex items-center gap-2 px-2 h-8 text-sm">
              <Head name={p.name} size={18} ring /><span className="truncate flex-1">{p.name}</span>
              <span className="text-[11px] text-muted font-mono tabular-nums">{Math.round(p.x)}, {Math.round(p.z)}</span>
            </div>
          ))}
        </div>
        <div className="absolute right-3 bottom-3 flex flex-col rounded-xl bg-surface/95 shadow overflow-hidden">
          <button type="button" aria-label="Zoom in" disabled={z === 0} onClick={() => setZ(z - 1)} className="size-9 grid place-items-center hover:bg-default disabled:opacity-40"><Plus className="size-4" /></button>
          <div className="h-px bg-border" />
          <button type="button" aria-label="Zoom out" disabled={z === ZOOMS.length - 1} onClick={() => setZ(z + 1)} className="size-9 grid place-items-center hover:bg-default disabled:opacity-40"><Minus className="size-4" /></button>
        </div>
      </div>
      <p className="text-xs text-muted mt-2">Overworld, {ZOOMS[z] * 2} × {ZOOMS[z] * 2} blocks around spawn · updates every minute</p>
    </>
  );
}

/* ---------- Activity ---------- */

const KINDS: Record<string, string> = { server: 'Server', backup: 'Backup', update: 'Mods', mod: 'Mods', player: 'Members', world: 'World', files: 'Files', crash: 'Server', alert: 'Server', config: 'Settings' };
export function RealActivity({ s }: { s: Server }) {
  const { route } = useNav();
  const [rows, setRows] = useState<J[]>([]);
  const [kind, setKind] = useState('all');
  const [q, setQ] = useState(route.q.get('q') ?? '');
  useEffect(() => {
    let on = true;
    const load = () => agent<J[]>(s.id, 'GET', 'activity?max=500').then((r) => on && setRows(r)).catch(() => {});
    load(); const t = setInterval(load, 10000);
    return () => { on = false; clearInterval(t); };
  }, [s.id]);
  const shown = rows.filter((a) => sentence(a, s.name) && (kind === 'all' || (KINDS[a.kind] ?? 'Server') === kind) && (!q || `${a.title} ${a.detail ?? ''}`.toLowerCase().includes(q.toLowerCase())));
  const kinds = ['all', ...new Set(rows.map((a) => KINDS[a.kind] ?? 'Server'))];
  return (
    <>
      <div className="flex flex-wrap items-center gap-3 mb-4">
        <Seg label="Kind" value={kind} onChange={setKind} items={kinds.map((k) => ({ id: k, label: k === 'all' ? 'All' : k }))} />
        <SearchField aria-label="Search activity" className="w-56 max-md:w-full" value={q} onChange={setQ}><SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Search" /><SearchField.ClearButton /></SearchField.Group></SearchField>
      </div>
      {shown.length === 0 ? <Panel><Empty title={rows.length ? 'Nothing matches' : 'Nothing yet'} /></Panel> : (
        <Table variant="secondary">
          <Table.ScrollContainer>
            <Table.Content aria-label="Activity log">
              <Table.Header><Table.Column isRowHeader>What happened</Table.Column><Table.Column>Kind</Table.Column><Table.Column>When</Table.Column></Table.Header>
              <Table.Body>
                {shown.map((a) => (
                  <Table.Row key={a.id}>
                    <Table.Cell><div className="flex items-start gap-2">
                      <span className={cx('size-1.5 rounded-full mt-2 shrink-0', a.severity === 'bad' ? 'bg-danger' : a.severity === 'warn' ? 'bg-warning' : a.severity === 'good' ? 'bg-success' : 'bg-default-foreground/30')} aria-hidden />
                      <div className="min-w-0"><div>{(() => { const w = sentence(a, s.name); return w ? cap(`${w.who === s.name ? 'The server' : w.who} ${w.text}`) : a.title; })()}</div>{a.detail && a.kind !== 'player' && <div className="text-xs text-muted break-all">{a.detail}</div>}</div>
                    </div></Table.Cell>
                    <Table.Cell className="text-muted">{KINDS[a.kind] ?? 'Server'}</Table.Cell>
                    <Table.Cell className="text-muted whitespace-nowrap">{when(a.at)}</Table.Cell>
                  </Table.Row>
                ))}
              </Table.Body>
            </Table.Content>
          </Table.ScrollContainer>
        </Table>
      )}
    </>
  );
}

/* ---------- Backups ---------- */

const backupLabel = (name: string) => /^mcm-[a-z-]+-\d{8}-\d{6}-(.+)\.(tar\.gz|zip)$/.exec(name)?.[1].replace(/_/g, ' ') ?? '';
const KIND: Record<string, string> = { auto: 'Automatic', manual: 'Manual', 'pre-update': 'Before update', 'pre-restore': 'Before restore', 'pre-switch': 'Before world switch' };
export function RealBackups({ s }: { s: Server }) {
  const { openDialog } = useNav();
  const [list, setList] = useState<J[]>(raw[s.id]?.backups ?? []);
  const [cfg, setCfg] = useState<J | null>(null);
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState('');
  const load = () => agent<J[]>(s.id, 'GET', 'backups').then(setList).catch(() => {});
  useEffect(() => {
    load(); agent(s.id, 'GET', 'settings').then(setCfg).catch(() => {});
    const t = setInterval(load, 15000);
    return () => clearInterval(t);
  }, [s.id]);
  const st = raw[s.id]?.status ?? {};
  const total = list.reduce((t, b) => t + b.sizeBytes, 0);
  const lastAuto = list.find((b) => b.kind === 'auto');
  const every = cfg?.backupIntervalHours ?? 0;
  const next = useMemo(() => {
    if (!every) return 'Automatic backups are off';
    const at = lastAuto ? new Date(lastAuto.createdAt).getTime() + every * 3600000 : Date.now();
    return at <= Date.now() + 60000 ? 'Next: in a few minutes' : `Next: ${when(new Date(at).toISOString())}`;
  }, [every, lastAuto]);
  const backUp = async () => {
    setBusy(true);
    const t = toast(`Backing up ${s.name}…`, { description: 'Players can keep playing', timeout: 0 });
    try { await agent(s.id, 'POST', 'backups', note.trim() ? { label: note.trim() } : {}); setNote(''); toast.close(t); toast.success('Backup made and checked'); load(); refreshNow(); }
    catch (e) { toast.close(t); toast.danger('Backup failed', { description: String(e) }); }
    setBusy(false);
  };
  const checkOne = async (name: string, label: string) => {
    const t = toast(`Checking the backup from ${label}…`, { timeout: 0 });
    try {
      const r = await agent<J>(s.id, 'POST', 'backups/check', { name });
      toast.close(t);
      if (r.ok) toast.success('This backup is fine', { description: r.message });
      else toast.danger('This backup has a problem', { description: r.message, timeout: 0 });
    } catch (e) { toast.close(t); toast.danger('Couldn’t check it', { description: String(e) }); }
  };
  return (
    <div className="grid 2xl:grid-cols-[minmax(0,1fr)_380px] gap-6 items-start">
      <div className="grid md:grid-cols-2 2xl:grid-cols-1 gap-4 2xl:order-2">
        <Panel title="Schedule">
          <p className="text-sm">{every ? `Every ${every === 24 ? 'day' : `${every} hours`} and before updates · keeps the last ${cfg?.backupKeep ?? 10}` : 'Before updates only'}</p>
          <p className="text-xs text-muted mt-1">{next}</p>
        </Panel>
        <Panel title="Where they’re kept">
          <p className="text-sm flex items-center gap-2"><HardDrive className="size-4 text-muted" aria-hidden />On {machines.find((m) => m.id === s.machine)?.name ?? 'this PC'} · {list.length} {list.length === 1 ? 'backup' : 'backups'}, {size(total)}</p>
          <p className="text-xs text-muted mt-1">{st.diskFreeGb != null ? `${st.diskFreeGb} GB free on that drive` : ' '}</p>
        </Panel>
      </div>
      <div className="min-w-0 2xl:order-1">
        <div className="flex items-center justify-between mb-2">
          <h2 className="text-sm font-semibold">Backups</h2>
          <form className="flex items-center gap-2" onSubmit={(e) => { e.preventDefault(); if (!busy) backUp(); }}>
            <input aria-label="Backup label (optional)" placeholder="Label (optional)" maxLength={40} value={note} onChange={(e) => setNote(e.target.value)} className="h-9 w-44 rounded-lg border border-border bg-field px-3 text-sm max-sm:hidden" />
            <Button type="submit" variant="primary" isPending={busy}><Archive className="size-4" /> Back up now</Button>
          </form>
        </div>
        {list.length === 0 ? <Panel><Empty icon={<Archive className="size-6" />} title="No backups yet" body={every ? next : undefined} /></Panel> : (
          <Table variant="secondary">
            <Table.ScrollContainer>
              <Table.Content aria-label="Backups">
                <Table.Header><Table.Column isRowHeader>When</Table.Column><Table.Column>Kind</Table.Column><Table.Column>Size</Table.Column><Table.Column><span className="sr-only">Actions</span></Table.Column></Table.Header>
                <Table.Body>
                  {list.map((b, i) => {
                    const label = when(b.createdAt), safety = b.kind.startsWith('pre-');
                    return (
                      <Table.Row key={b.name} className="group">
                        <Table.Cell><div className="font-medium whitespace-nowrap">{label}</div>{backupLabel(b.name) && <div className="text-xs text-muted">{backupLabel(b.name)}</div>}</Table.Cell>
                        <Table.Cell>{safety ? <Chip size="sm" variant="soft" className="gap-1"><Shield className="size-3" aria-hidden />{KIND[b.kind] ?? b.kind}</Chip> : <span className="text-muted">{KIND[b.kind] ?? 'Older'}</span>}</Table.Cell>
                        <Table.Cell className="tabular-nums">{size(b.sizeBytes)}</Table.Cell>
                        <Table.Cell><div className="flex justify-end gap-1">
                          <span className={cx(i !== 0 && 'opacity-0 group-hover:opacity-100 focus-within:opacity-100 transition-opacity')}><Button size="sm" variant="danger-soft" onPress={() => openDialog('D-100', { dx: label, df: b.name })}>Restore…</Button></span>
                          <Dropdown>
                            <Button isIconOnly size="sm" variant="ghost" aria-label={`More for backup ${label}`}><MoreHorizontal className="size-4" /></Button>
                            <Dropdown.Popover placement="bottom end"><Dropdown.Menu onAction={(k) => k === 'check' ? checkOne(b.name, label) : k === 'del' && openDialog('D-101', { dx: label, df: b.name, ds: safety ? 'Before update' : 'x' })}>
                              <Dropdown.Item id="check" textValue="Check this backup"><ShieldCheck className="size-4" /><Label>Check this backup</Label></Dropdown.Item>
                              <Dropdown.Item id="del" textValue="Delete" variant="danger"><Trash2 className="size-4" /><Label>Delete…</Label></Dropdown.Item>
                            </Dropdown.Menu></Dropdown.Popover>
                          </Dropdown>
                        </div></Table.Cell>
                      </Table.Row>
                    );
                  })}
                </Table.Body>
              </Table.Content>
            </Table.ScrollContainer>
          </Table>
        )}
        {list.length > 0 && <p className="text-xs text-muted mt-3">Every backup is read back and checked after it’s made</p>}
      </div>
    </div>
  );
}

/* ---------- World ---------- */

const RULE_NAMES: Record<string, string> = {
  keep_inventory: 'Keep items when you die', mob_griefing: 'Mobs break blocks', advance_time: 'Day and night cycle', advance_weather: 'Weather changes',
  players_sleeping_percentage: 'Players needed to skip the night (%)', show_death_messages: 'Show death messages', pvp: 'Players can hurt each other',
  spawn_phantoms: 'Phantoms', immediate_respawn: 'Respawn right away', fall_damage: 'Fall damage', fire_damage: 'Fire damage', spawn_monsters: 'Monsters spawn',
  tnt_explodes: 'TNT explodes', locator_bar: 'Locator bar', show_advancement_messages: 'Show advancement messages', random_tick_speed: 'Crop and plant growth speed',
  natural_health_regeneration: 'Health comes back over time', raids: 'Raids', spawn_wandering_traders: 'Wandering traders', respawn_radius: 'Spawn area radius (blocks)',
};
const COMMON = Object.keys(RULE_NAMES);
const DIM: Record<string, string> = { 'minecraft:overworld': 'Overworld', 'minecraft:the_nether': 'Nether', 'minecraft:the_end': 'The End' };

export function RealWorld({ s }: { s: Server }) {
  const { go: navTo } = useNav();
  const [w, setW] = useState<J | null>(null);
  const [worlds, setWorlds] = useState<J | null>(null);
  const [rules, setRules] = useState<J[] | null>(null);
  const [rulesErr, setRulesErr] = useState('');
  const [q, setQ] = useState('');
  const [all, setAll] = useState(false);
  const [sw, setSw] = useState<string | null>(null);
  const running = s.state === 'running';
  useEffect(() => {
    agent(s.id, 'GET', 'world').then(setW).catch(() => {});
    agent(s.id, 'GET', 'worlds').then(setWorlds).catch(() => {});
  }, [s.id]);
  useEffect(() => {
    if (!running) { setRules(null); setRulesErr('Start the server to change game rules'); return; }
    setRulesErr('');
    agent<J[]>(s.id, 'GET', 'world/gamerules').then(setRules).catch((e) => setRulesErr(String(e)));
  }, [s.id, running]);
  const setRule = async (name: string, value: string) => {
    setRules((r) => r?.map((x) => (x.name === name ? { ...x, value } : x)) ?? r);
    try { await agent(s.id, 'POST', 'world/gamerules', { name, value }); toast.success(`${RULE_NAMES[name] ?? name}: ${value === 'true' ? 'on' : value === 'false' ? 'off' : value}`); }
    catch (e) { toast.danger('Couldn’t change it', { description: String(e) }); }
    agent<J[]>(s.id, 'GET', 'world/gamerules').then(setRules).catch(() => {});
  };
  const changed = (rules ?? []).filter((x) => x.original != null);
  const putBackAll = async () => {
    for (const x of changed) await agent(s.id, 'POST', 'world/gamerules', { name: x.name, value: x.original }).catch(() => {});
    toast.success(`Put back ${changed.length} ${changed.length === 1 ? 'rule' : 'rules'}`);
    agent<J[]>(s.id, 'GET', 'world/gamerules').then(setRules).catch(() => {});
  };
  const dims = (w?.dimensions ?? []) as J[];
  const max = Math.max(1, ...dims.map((d) => d.sizeBytes));
  const [make, setMake] = useState<NewWorld | null>(null);
  const [del, setDel] = useState<{ name: string; typed: string } | null>(null);
  const reloadWorlds = () => agent(s.id, 'GET', 'worlds?fresh=true').then(setWorlds).catch(() => {});
  const newWorld = async (w: NewWorld) => {
    setMake(null);
    try {
      // Flat worlds need layers: Minecraft's own "Classic Flat".
      const flat = w.type === 'minecraft:flat' ? (await agent<J>(s.id, 'GET', 'worlds/options')).flatPresets?.[0] : undefined;
      await agent(s.id, 'POST', 'worlds/create', { name: w.name.trim(), seed: w.seed.trim(), levelType: w.type, flat, gameMode: w.mode, difficulty: w.diff, generateStructures: w.structures, bonusChest: w.chest });
      toast.success(`${w.name.trim()} is ready`, { description: 'Switch to it from Other worlds' }); reloadWorlds();
    } catch (e) { toast.danger('Couldn’t make the world', { description: String(e) }); }
  };
  const deleteWorld = async (name: string) => {
    setDel(null);
    try { await agent(s.id, 'POST', 'worlds/delete', { name, confirm: name }); toast.success(`${name} deleted`); reloadWorlds(); }
    catch (e) { toast.danger('Couldn’t delete it', { description: String(e) }); }
  };
  const active = (worlds?.worlds ?? []).find((x: J) => x.active);
  const others = (worlds?.worlds ?? []).filter((x: J) => !x.active);
  const shown = (rules ?? []).filter((r) => (q ? `${r.name} ${RULE_NAMES[r.name] ?? ''}`.toLowerCase().includes(q.toLowerCase()) : all || COMMON.includes(r.name) || r.original != null))
    .sort((a, b) => (COMMON.indexOf(a.name) + 1 || 999) - (COMMON.indexOf(b.name) + 1 || 999) || a.name.localeCompare(b.name));
  const doSwitch = async (name: string) => {
    setSw(null);
    try { await agent(s.id, 'POST', 'worlds/switch', { name, backupFirst: true, countdownSeconds: 10 }); toast('Switching worlds…', { description: 'A backup is made first. The server restarts in about 10 seconds.' }); }
    catch (e) { toast.danger('Couldn’t switch', { description: String(e) }); }
  };
  return (
    <div className="grid lg:grid-cols-[1fr_340px] gap-6">
      <div className="space-y-6 min-w-0">
        <Panel title={<span>Main world <span className="text-muted font-normal text-sm">(folder: {w?.levelName ?? '…'})</span></span>} sub={w ? `${active?.mcVersion ? `Minecraft ${active.mcVersion} · ` : ''}${size(w.totalSizeBytes)} in all${active?.gameMode ? ` · ${active.gameMode}, ${active.difficulty}` : ''}` : ' '}>
          <div className="grid sm:grid-cols-3 gap-3 mb-4">
            {dims.map((d) => (
              <div key={d.id} className="rounded-xl bg-default/50 px-4 py-3"><div className="text-xs text-muted">{DIM[d.id] ?? d.id.replace(/^minecraft:/, '')}</div><div className="text-lg font-semibold mt-0.5 tabular-nums">{size(d.sizeBytes)}</div><div className="h-1 rounded-full bg-background mt-2"><div className="h-full rounded-full bg-accent" style={{ width: `${Math.max(2, (d.sizeBytes / max) * 100)}%` }} /></div></div>
            ))}
          </div>
          <div className="flex items-center justify-between gap-4 py-2.5 border-t border-border text-sm">
            <span>World seed</span>
            <span className="inline-flex items-center gap-2 font-mono text-[13px]">{w?.seed ?? '…'} <button aria-label="Copy world seed" className="text-muted hover:text-foreground" onClick={() => { navigator.clipboard?.writeText(w?.seed ?? ''); toast.success('Seed copied'); }}><Copy className="size-3.5" /></button></span>
          </div>
          {active?.lastPlayed && <div className="flex items-center justify-between gap-4 py-2.5 border-t border-border text-sm"><span>Last saved</span><span className="text-muted">{when(active.lastPlayed)}</span></div>}
          <div className="flex items-center justify-between gap-4 pt-2.5 border-t border-border text-sm">
            <span>World health<span className="block text-xs text-muted">Looks for broken chunks and files</span></span>
            <Button size="sm" variant="secondary" onPress={() => navTo(`/s/${s.id}/performance?v=tests&run=world-scan`)}>Check for damage</Button>
          </div>
        </Panel>
        <Panel title="Game rules" action={rules ? <SearchField aria-label="Search game rules" className="w-56" value={q} onChange={setQ}><SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Search rules" /><SearchField.ClearButton /></SearchField.Group></SearchField> : undefined}>
          {!rules ? <p className="text-sm text-muted">{rulesErr || 'Reading the rules from the server…'}</p> : (
            <>
              {changed.length > 0 && <div className="flex items-center justify-between gap-3 mb-2 text-sm"><span className="text-muted">{changed.length} changed with McManager</span><Button size="sm" variant="ghost" onPress={putBackAll}>Put them all back</Button></div>}
              {shown.map((r) => (
                <SettingRow key={r.name} title={<span className={cx(r.original != null && 'font-semibold')}>{RULE_NAMES[r.name] ?? r.name.replace(/_/g, ' ').replace(/^./, (c: string) => c.toUpperCase())}</span>}
                  desc={<><span className="font-mono">{r.name}</span>{r.original != null && <> · was {r.original === 'true' ? 'on' : r.original === 'false' ? 'off' : r.original} <button className="text-accent hover:underline" onClick={() => setRule(r.name, r.original)}>Put back</button></>}</>}>
                  {r.isBool ? <Toggle label={RULE_NAMES[r.name] ?? r.name} isSelected={r.value === 'true'} onChange={(v) => setRule(r.name, v ? 'true' : 'false')} />
                    : <RuleNumber value={r.value} label={r.name} onSave={(v) => setRule(r.name, v)} />}
                </SettingRow>
              ))}
              {!q && <Button size="sm" variant="ghost" className="mt-3" onPress={() => setAll(!all)}>{all ? 'Show fewer' : `Show all ${rules.length} rules`}</Button>}
            </>
          )}
        </Panel>
      </div>
      <div className="space-y-4">
        {s.state === 'running' && <RightNow id={s.id} />}
        <Panel title="Other worlds" pad={false} action={<Button size="sm" variant="secondary" onPress={() => setMake({ name: '', seed: '', type: 'minecraft:normal', mode: 'survival', diff: 'normal', structures: true, chest: false })}><Plus className="size-4" /> New world</Button>}>
          {others.length === 0 ? <p className="px-5 pb-4 text-sm text-muted">This server has one world</p> : (
            <ul className="divide-y divide-border">
              {others.map((x: J) => (
                <li key={x.name} className="flex items-center gap-3 px-5 py-3"><div className="flex-1 min-w-0"><div className="text-sm font-medium truncate">{x.name}</div><div className="text-xs text-muted">{size(x.sizeBytes)}{x.lastPlayed ? ` · last used ${when(x.lastPlayed)}` : ''}</div></div><Button isIconOnly size="sm" variant="ghost" aria-label={`Delete ${x.name}`} onPress={() => setDel({ name: x.name, typed: '' })}><Trash2 className="size-4" /></Button><Button size="sm" variant="secondary" onPress={() => setSw(x.name)}>Switch</Button></li>
              ))}
            </ul>
          )}
        </Panel>
      </div>
      {make && <Confirm title="Make a new world?" body="It’s added to this server’s worlds. Switch to it when you’re ready" action="Make it" disabled={!/^[A-Za-z0-9 _-]{1,32}$/.test(make.name.trim())}
        onCancel={() => setMake(null)} onConfirm={() => newWorld(make)}
        extra={<div className="space-y-3">
          <label className="block"><span className="font-medium">Name</span><Input className="mt-1 w-full" autoFocus value={make.name} onChange={(e) => setMake({ ...make, name: e.target.value })} /></label>
          <label className="block"><span className="font-medium">Seed</span><Input className="mt-1 w-full" placeholder="Random" value={make.seed} onChange={(e) => setMake({ ...make, seed: e.target.value })} /></label>
          <div className="grid grid-cols-3 gap-2">
            {([['type', 'Land', [['minecraft:normal', 'Normal'], ['minecraft:large_biomes', 'Large biomes'], ['minecraft:amplified', 'Amplified'], ['minecraft:flat', 'Flat']]], ['mode', 'Game mode', [['survival', 'Survival'], ['creative', 'Creative'], ['hardcore', 'Hardcore'], ['adventure', 'Adventure']]], ['diff', 'Difficulty', [['peaceful', 'Peaceful'], ['easy', 'Easy'], ['normal', 'Normal'], ['hard', 'Hard']]]] as [keyof NewWorld, string, string[][]][]).map(([k, l, opts]) => (
              <label key={k} className="block"><span className="font-medium">{l}</span>
                <select className="mt-1 block w-full h-9 rounded-lg border border-border bg-field px-2" value={String(make[k])} onChange={(e) => setMake({ ...make, [k]: e.target.value })}>{opts.map(([v, n]) => <option key={v} value={v}>{n}</option>)}</select></label>
            ))}
          </div>
          <Sw label="Villages and other structures" isSelected={make.structures} onChange={(v) => setMake({ ...make, structures: v })} />
          <Sw label="Bonus chest" isSelected={make.chest} onChange={(v) => setMake({ ...make, chest: v })} />
        </div>} />}
      {del && <Confirm danger title={`Delete ${del.name}?`} body="The world folder is deleted for good. Backups of it stay. Type its name to confirm" action="Delete" disabled={del.typed !== del.name}
        onCancel={() => setDel(null)} onConfirm={() => deleteWorld(del.name)}
        extra={<Input aria-label="World name" className="w-full" placeholder={del.name} value={del.typed} onChange={(e) => setDel({ ...del, typed: e.target.value })} />} />}
      {sw && <Confirm title={`Switch to ${sw}?`} body="Players get a 10-second warning. A backup of the current world is made first, then the server restarts on the other world." action="Switch" onCancel={() => setSw(null)} onConfirm={() => doSwitch(sw)} />}
    </div>
  );
}

function RuleNumber({ value, label, onSave }: { value: string; label: string; onSave: (v: string) => void }) {
  const [v, setV] = useState(value);
  useEffect(() => setV(value), [value]);
  return (
    <form className="flex items-center gap-2" onSubmit={(e) => { e.preventDefault(); if (v !== value && /^-?\d+$/.test(v)) onSave(v); }}>
      <input aria-label={label} value={v} onChange={(e) => setV(e.target.value)} inputMode="numeric" className="w-24 h-8 rounded-lg border border-border bg-field px-2 text-sm tabular-nums text-right" />
      {v !== value && <Button type="submit" size="sm" variant="secondary">Set</Button>}
    </form>
  );
}

/** A small yes/no dialog owned by the screen (the routed dialogs belong to the prototype). */
export function Confirm({ title, body, action, danger, onCancel, onConfirm, extra, disabled }: { title: string; body: string; action: string; danger?: boolean; onCancel: () => void; onConfirm: () => void; extra?: ReactNode; disabled?: boolean }) {
  return (
    <Modal>
      <Modal.Backdrop isOpen onOpenChange={(o) => !o && onCancel()}>
        <Modal.Container size="sm">
          <Modal.Dialog>
            <Modal.Header><Modal.Heading className="text-base font-semibold">{title}</Modal.Heading></Modal.Header>
            <Modal.Body className="text-sm text-foreground/90 space-y-4">{body && <p>{body}</p>}{extra}</Modal.Body>
            <Modal.Footer><Button variant="tertiary" onPress={onCancel}>Cancel</Button><Button variant={danger ? 'danger' : 'primary'} isDisabled={disabled} onPress={onConfirm}>{action}</Button></Modal.Footer>
          </Modal.Dialog>
        </Modal.Container>
      </Modal.Backdrop>
    </Modal>
  );
}

/* ---------- Stats ---------- */

const ord = (n: number) => `${n}${['th', 'st', 'nd', 'rd'][(n % 100 >= 11 && n % 100 <= 13) || n % 10 > 3 ? 0 : n % 10]}`;
const hrs = (h: number) => (h >= 10 ? `${Math.round(h)} h` : h >= 1 ? `${h.toFixed(1)} h` : `${Math.round(h * 60)} min`);
const DAYS = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
const nice = (id: string) => id.replace(/^minecraft:/, '').replace(/_/g, ' ').replace(/^./, (c) => c.toUpperCase());

export function RealStats({ s, me }: { s: Server; me: string }) {
  const [list, setList] = useState<J[]>([]);
  const [details, setDetails] = useState<Record<string, J>>({});
  const [week, setWeek] = useState<number[]>(Array(7).fill(0));
  useEffect(() => {
    let on = true;
    (async () => {
      const p = await agent<J>(s.id, 'GET', 'players').catch(() => null);
      const ps: J[] = p?.players ?? [];
      if (!on) return; setList(ps);
      const ds = await Promise.all(ps.slice(0, 40).map((x) => agent<J>(s.id, 'GET', `players/details?name=${encodeURIComponent(x.name)}`).catch(() => null)));
      if (on) setDetails(Object.fromEntries(ds.filter(Boolean).map((d) => [d!.name, d!])));
      // Player-hours per day for the last 7 days, from the 1-minute player counts.
      const m = await agent<J[]>(s.id, 'GET', 'metrics?minutes=10080').catch(() => []);
      const days = Array(7).fill(0); const today = new Date(); today.setHours(0, 0, 0, 0);
      for (const x of m) { const t = new Date(x.t); const back = Math.floor((today.getTime() - new Date(t).setHours(0, 0, 0, 0)) / 86400000); if (back >= 0 && back < 7) days[6 - back] += (x.players ?? 0) / 60; }
      if (on) setWeek(days);
    })();
    return () => { on = false; };
  }, [s.id]);
  const hoursOf = (n: string) => Math.max(details[n]?.playHours ?? 0, list.find((x) => x.name === n)?.playtimeHours ?? 0);
  const board = list.map((x) => [x.name, hoursOf(x.name)] as [string, number]).filter(([, h]) => h > 0).sort((a, b) => b[1] - a[1]);
  const d = details[me];
  const known = Object.values(details).filter((x) => x.hasStats);
  const avg = (k: string) => (known.length ? known.reduce((t, x) => t + (x[k] ?? 0), 0) / known.length : 0);
  const minedRank = d?.hasStats ? [...known].sort((a, b) => b.blocksMined - a.blocksMined).findIndex((x) => x.name === me) + 1 : 0;
  const cards: [string, string, string][] = d?.hasStats
    ? [['Your playtime', hrs(hoursOf(me)), known.length > 1 ? `Server average ${hrs(avg('playHours'))}` : ''], ['Deaths', fmtN(d.deaths), known.length > 1 ? `Server average ${Math.round(avg('deaths'))}` : ''],
       ['Distance travelled', `${d.distanceKm >= 10 ? Math.round(d.distanceKm) : d.distanceKm.toFixed(1)} km`, ''], ['Blocks mined', fmtN(d.blocksMined), known.length > 1 ? `${ord(minedRank)} on the server` : '']]
    : [['Your playtime', '—', 'Not played here yet'], ['Deaths', '—', ''], ['Distance travelled', '—', ''], ['Blocks mined', '—', '']];
  const dayLabels = Array.from({ length: 7 }, (_, i) => DAYS[(new Date().getDay() + 1 + i) % 7]);
  const busiest = week.some((h) => h > 0) ? week.indexOf(Math.max(...week)) : -1;
  return (
    <>
      <div className="grid grid-cols-2 sm:grid-cols-4 gap-3 mb-6">
        {cards.map(([k, v, x]) => (
          <div key={k} className="rounded-2xl border border-border bg-surface px-5 py-4"><div className="text-xs text-muted">{k}</div><div className="text-xl font-semibold mt-1 tabular-nums">{v}</div>{x && <div className="text-xs text-muted mt-1">{x}</div>}</div>
        ))}
      </div>
      <div className="grid xl:grid-cols-[1fr_1fr_340px] 2xl:grid-cols-[1fr_1fr_380px] lg:grid-cols-2 gap-6 items-start">
        <Panel title="This week on the server" sub={busiest >= 0 ? `Hours played by everyone, each day · most on ${dayLabels[busiest] === DAYS[new Date().getDay()] ? 'today' : dayLabels[busiest]}` : 'Nobody has played this week'}>
          <Bars data={week.map((h) => +h.toFixed(1))} labels={dayLabels} highlight={busiest >= 0 ? busiest : undefined} ariaLabel="Hours played on the server each day, last 7 days" />
        </Panel>
        <Panel title="Leaderboard" sub="Time played" pad={false}>
          {board.length === 0 ? <Empty title="Nobody has played yet" /> : (
            <ol className="px-2 pb-3">
              {board.slice(0, 8).map(([n, h], i) => (
                <li key={n} className={cx('flex items-center gap-3 px-3 py-2 rounded-lg', n === me && 'bg-default/70')}>
                  <span className="w-5 text-sm text-muted text-right">{i + 1}</span>
                  <Head name={n} size={24} ring />
                  <span className="flex-1 text-sm truncate">{n}{n === me && <span className="text-muted"> (you)</span>}</span>
                  <span className="text-sm tabular-nums">{hrs(h)}</span>
                </li>
              ))}
            </ol>
          )}
        </Panel>
        <div className="space-y-4 lg:col-span-2 xl:col-span-1">
          <Panel title="Your records">
            {!d?.hasStats ? <p className="text-sm text-muted">They appear after your first time on the server</p> : (
              <ul className="space-y-2 text-sm">
                {([['Mobs defeated', fmtN(d.mobKills)], ['Items crafted', fmtN(d.itemsCrafted)], ['Jumps', fmtN(d.jumps)], ['Advancements', String(d.advancements)],
                  ...(d.killedBy?.[0] ? [['Most deaths by', `${nice(d.killedBy[0].name)} (${d.killedBy[0].count})`]] : []),
                  ...(d.topMined?.[0] ? [['Mined most', `${nice(d.topMined[0].name)} (${fmtN(d.topMined[0].count)})`]] : [])] as [string, string][]).map(([k, v]) => (
                  <li key={k} className="flex justify-between gap-3"><span>{k}</span><span className="tabular-nums text-muted">{v}</span></li>
                ))}
              </ul>
            )}
          </Panel>
        </div>
      </div>
    </>
  );
}
const fmtN = (n: number) => Math.round(n ?? 0).toLocaleString();

/* ---------- Notifications: what each server tells you about ---------- */

const ALERTS: [string, string][] = [['notifyOnCrash', 'Crashes'], ['notifyOnLowTps', 'Server running slow'], ['notifyOnJoin', 'Someone joins']];
export function RealAlerts({ ids }: { ids: string[] }) {
  const [cfg, setCfg] = useState<Record<string, J>>({});
  useEffect(() => { Promise.all(ids.map((id) => agent<J>(id, 'GET', 'settings').then((c) => [id, c] as const).catch(() => null))).then((r) => setCfg(Object.fromEntries(r.filter(Boolean) as [string, J][]))); }, [ids.join()]);
  const on = (k: string) => Object.values(cfg).some((c) => c[k]);
  const set = async (k: string, v: boolean) => {
    const next = Object.fromEntries(Object.entries(cfg).map(([id, c]) => [id, { ...c, [k]: v }]));
    setCfg(next);
    try { await Promise.all(Object.entries(next).map(([id, c]) => agent(id, 'PUT', 'settings', c))); }
    catch (e) { toast.danger('Couldn’t save', { description: String(e) }); }
  };
  return (
    <Panel title="Tell me about" sub={ids.length > 1 ? 'On all your servers' : undefined}>
      {ALERTS.map(([k, label]) => (
        <div key={k} className="flex items-center justify-between gap-3 py-1.5 text-sm"><span>{label}</span><Toggle label={label} isSelected={on(k)} isDisabled={!Object.keys(cfg).length} onChange={(v) => set(k, v)} /></div>
      ))}
      <p className="text-xs text-muted mt-2">Updates to approve and failed backups always show here</p>
      {ids[0] && <Button size="sm" variant="secondary" className="mt-3" onPress={async () => {
        try { await agent(ids[0], 'POST', 'notify/test'); await refreshNow(); toast.success('Test sent', { description: 'It shows in Notifications, and as a pop-up on this computer' }); }
        catch (e) { toast.danger('Couldn’t send it', { description: String(e) }); }
      }}>Send a test</Button>}
    </Panel>
  );
}

export async function markAllRead(ids: string[]) {
  await Promise.all(ids.map((id) => agent(id, 'POST', 'notifications/read', { ids: [] }).catch(() => {})));
  refreshNow();
}

type NewWorld = { name: string; seed: string; type: string; mode: string; diff: string; structures: boolean; chest: boolean };

/** WO-NOW: what's loaded in the world right now, and a way to clear dropped items. */
function RightNow({ id }: { id: string }) {
  const [m, setM] = useState<{ entities?: number; items?: number } | null>(null);
  const [ask, setAsk] = useState(false);
  const load = () => agent<J[]>(id, 'GET', 'metrics?minutes=30').then((h) => {
    const last = (k: string) => [...h].reverse().find((x) => x[k] != null)?.[k] as number | undefined;
    setM({ entities: last('entities'), items: last('itemEntities') });
  }).catch(() => {});
  useEffect(() => { load(); const t = setInterval(load, 30000); return () => clearInterval(t); }, [id]);
  const items = m?.items ?? 0;
  const clear = async () => {
    setAsk(false);
    try {
      const r = await agent<J>(id, 'POST', 'console', { command: 'kill @e[type=minecraft:item]' });
      if (!r.ok) throw new Error(r.error);
      const out = String(r.output ?? '');
      const n = /^Killed (\d+) /.exec(out)?.[1] ?? (/^Killed /.test(out) ? '1' : null);
      toast.success(n ? `Removed ${n} dropped ${n === '1' ? 'item' : 'items'}` : 'No dropped items to remove'); load();
    } catch (e) { toast.danger('Couldn’t remove them', { description: String(e).replace(/^Error: /, '') }); }
  };
  if (!m || (m.entities == null && m.items == null)) return null;
  return (
    <Panel title="Right now" sub="Loaded around players">
      <div className="grid grid-cols-2 gap-3">
        <div className="rounded-xl bg-default/50 px-4 py-3"><div className="text-xs text-muted">Mobs and things</div><div className="text-lg font-semibold mt-0.5 tabular-nums">{(m.entities ?? 0).toLocaleString()}</div></div>
        <div className="rounded-xl bg-default/50 px-4 py-3"><div className="text-xs text-muted">Dropped items</div><div className={cx('text-lg font-semibold mt-0.5 tabular-nums', items > 1000 ? 'text-danger' : items > 300 && 'text-warning')}>{items.toLocaleString()}</div>{items > 300 && <div className="text-xs text-muted">{items > 1000 ? 'A lot, can cause lag' : 'More than usual'}</div>}</div>
      </div>
      <Button size="sm" variant="secondary" className="mt-3" isDisabled={!items} onPress={() => setAsk(true)}>Remove dropped items…</Button>
      {ask && <Confirm danger title={`Remove ${items.toLocaleString()} dropped ${items === 1 ? 'item' : 'items'}?`} body="Items lying on the ground disappear. Nothing in chests or inventories is touched." action="Remove them" onCancel={() => setAsk(false)} onConfirm={clear} />}
    </Panel>
  );
}
