/* Mods in the desktop app: what's installed (on/off), updates McManager found and tested, and Modrinth search. */
import { Button, Chip, Dropdown, Label, SearchField, Table, toast } from '@heroui/react';
import { Download, MoreHorizontal, RefreshCw, Trash2, Upload } from 'lucide-react';
import { useEffect, useState } from 'react';
import { Callout, Empty, Panel, Seg, Toggle, cx } from '../components/ui';
import { type Server } from '../data/mock';
import { useHref, useNav } from '../lib/router';
import { agent, refreshNow } from './live';
import { host, open as openWeb } from './api';
import { Confirm, size } from './RealTabs';

type J = Record<string, any>;
const tile = (m: J) => m.iconUrl ? <img src={m.iconUrl} alt="" className="size-8 rounded-lg shrink-0 object-cover" /> : <div className="size-8 rounded-lg bg-default shrink-0" aria-hidden />;
const BUSY = ['Checking', 'Testing', 'Applying', 'WaitingForEmpty'];

export function RealMods({ s }: { s: Server }) {
  const { route, setQ } = useNav();
  const href = useHref();
  const view = route.q.get('v') ?? 'installed';
  const [mods, setMods] = useState<J[] | null>(null);
  const [modQ, setModQ] = useState("");
  const [up, setUp] = useState<J | null>(null);
  const [q, setQuery] = useState('');
  const [hits, setHits] = useState<J[] | null>(null);
  const [searching, setSearching] = useState(false);
  const [adding, setAdding] = useState<string | null>(null);
  const [undo, setUndo] = useState(false);
  const [rmMod, setRemoveMod] = useState<J | null>(null);
  const loadMods = () => agent<J[]>(s.id, 'GET', 'mods').then(setMods).catch(() => setMods([]));
  const loadUp = () => agent<J>(s.id, 'GET', 'updates').then(setUp).catch(() => {});
  useEffect(() => { loadMods(); loadUp(); }, [s.id]);
  // PERF-MODCOST: each mod's share of tick time from the newest mod cost report, if there is one.
  const [cost, setCost] = useState<{ report: string; at: string; share: Record<string, string> } | null>(null);
  useEffect(() => {
    agent<J>(s.id, 'GET', 'lab').then(async (lab) => {
      const last = (lab?.history ?? []).find((h: J) => h.testId === 'mod-cost' && h.outcome !== 'failed');
      if (!last) return;
      const rep = await agent<J>(s.id, 'GET', `lab/reports/${encodeURIComponent(last.id)}`);
      const t = (rep?.tables ?? []).find((x: J) => x.columns?.[1] === 'Share of tick time');
      if (!t) return;
      setCost({ report: last.id, at: last.finishedAt ?? last.startedAt, share: Object.fromEntries(t.rows.map((row: J[]) => [String(row[0]?.text ?? '').toLowerCase(), String(row[1]?.text ?? '')])) });
    }).catch(() => {});
  }, [s.id]);
  const costOf = (m: J) => cost?.share[String(m.name ?? '').toLowerCase()] ?? cost?.share[String(m.modrinthTitle ?? '').toLowerCase()];
  useEffect(() => { if (!up || !BUSY.includes(up.phase)) return; const t = setInterval(loadUp, 3000); return () => clearInterval(t); }, [up?.phase]);
  const plan: J | undefined = (up?.plans ?? []).find((p: J) => p.id === up?.activePlanId) ?? (up?.plans ?? []).find((p: J) => p.changes?.some((c: J) => c.status === 'update') || p.fromMc !== p.toMc);
  const changes: J[] = (plan?.changes ?? []).filter((c: J) => c.status === 'update');
  const toggle = async (m: J, on: boolean) => {
    try { await agent(s.id, 'POST', 'mods/toggle', { fileName: m.fileName, enabled: on }); toast.success(`${m.name} ${on ? 'turned on' : 'turned off'}`, { description: 'Restart the server to apply' }); loadMods(); refreshNow(); }
    catch (e) { toast.danger('Couldn’t change it', { description: String(e) }); }
  };
  const pin = async (m: J, on: boolean) => {
    try { await agent(s.id, 'POST', 'mods/settings', { modId: m.modId, pinned: on }); toast.success(on ? `${m.name} stays on this version` : `McManager updates ${m.name} again`); loadMods(); }
    catch (e) { toast.danger('Couldn’t change it', { description: String(e) }); }
  };
  const removeMod = async (m: J) => {
    try { await agent(s.id, 'POST', 'files/delete', { path: `mods/${m.fileName}` }); toast.success(`${m.name} removed`, { description: 'Restart the server to unload it. The file is in the trash for 7 days' }); loadMods(); refreshNow(); }
    catch (e) { toast.danger('Couldn’t remove it', { description: String(e) }); }
  };
  const search = async (text: string) => {
    if (!text.trim()) { setHits(null); return; }
    setSearching(true);
    setHits(await agent<J[]>(s.id, 'GET', `mods/search?q=${encodeURIComponent(text.trim())}`).catch(() => []));
    setSearching(false);
  };
  const add = async (h: J) => {
    setAdding(h.projectId);
    try { await agent(s.id, 'POST', 'mods/install', { project: h.slug || h.projectId }); toast.success(`${h.title} added`, { description: 'Restart the server to load it' }); loadMods(); refreshNow(); }
    catch (e) { toast.danger(`Couldn’t add ${h.title}`, { description: String(e) }); }
    setAdding(null);
  };
  const act = async (what: 'check' | 'approve' | 'decline' | 'test') => {
    try {
      await agent(s.id, 'POST', `updates/${what}`, what === 'check' ? {} : { planId: plan?.id });
      toast.success(what === 'check' ? 'Checking for updates' : what === 'approve' ? 'Updating' : what === 'test' ? 'Testing the updates' : 'Skipped these updates', { description: what === 'approve' ? 'A backup is made first. The server restarts when nobody is playing' : undefined });
      setTimeout(loadUp, 800);
    } catch (e) { toast.danger('That didn’t work', { description: String(e) }); }
  };
  const installed = new Set((mods ?? []).map((m) => m.modrinthProjectId).filter(Boolean));
  return (
    <>
      <div className="flex flex-wrap items-center gap-3 mb-4">
        <Seg label="Mods view" value={view} onChange={(v) => setQ('v', v === 'installed' ? null : v)} items={[{ id: 'installed', label: `Installed ${mods?.length ?? ''}`.trim() }, { id: 'updates', label: changes.length ? `Updates ${changes.length}` : 'Updates' }, { id: 'browse', label: 'Add mods' }, { id: 'packs', label: 'Data packs' }, { id: 'resource', label: 'Resource packs' }]} />
      </div>
      {view === 'installed' && mods && mods.length > 0 && (
        <div className="flex flex-wrap items-center gap-3 mb-3">
          <SearchField aria-label="Find a mod" className="w-56 max-md:w-full" value={modQ} onChange={setModQ}><SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Find a mod" /><SearchField.ClearButton /></SearchField.Group></SearchField>
          <span className="text-xs text-muted tabular-nums">{(() => {
            const on = mods.filter((m) => m.enabled).length, off = mods.length - on, mb = mods.reduce((t, m) => t + (m.sizeBytes ?? 0), 0), notMr = mods.filter((m) => !m.modrinthProjectId).length;
            return [`${on} on`, off && `${off} off`, size(mb), notMr && `${notMr} not on Modrinth`].filter(Boolean).join(' · ');
          })()}</span>
        </div>
      )}
      {view === 'installed' && (!mods ? null : mods.length === 0 ? <Panel><Empty title="No mods yet" body="Add mods from Modrinth" action={<Button variant="primary" onPress={() => setQ('v', 'browse')}>Add mods</Button>} /></Panel> : (
        <Table variant="secondary">
          <Table.ScrollContainer>
            <Table.Content aria-label="Installed mods">
              <Table.Header><Table.Column isRowHeader>Mod</Table.Column><Table.Column>Version</Table.Column><Table.Column><span className="sr-only">On</span></Table.Column></Table.Header>
              <Table.Body>
                {mods.filter((m) => !modQ.trim() || `${m.modrinthTitle ?? ''} ${m.name} ${m.fileName}`.toLowerCase().includes(modQ.trim().toLowerCase())).map((m) => (
                  <Table.Row key={m.fileName}>
                    <Table.Cell><div className={cx('flex items-center gap-3', !m.enabled && 'opacity-60')}>{tile(m)}<div className="min-w-0"><div className="font-medium">{m.modrinthTitle || m.name}</div><div className="text-xs text-muted truncate max-w-[520px]">{m.description}</div></div></div></Table.Cell>
                    <Table.Cell className="whitespace-nowrap"><div className="text-muted font-mono text-[12.5px]">{m.version}</div>{costOf(m) && <a href={href(`/s/${s.id}/performance?v=tests&report=${encodeURIComponent(cost!.report)}`)} className="text-xs text-muted hover:text-foreground hover:underline" title={`From the mod cost test, ${new Date(cost!.at).toLocaleDateString()}`}>{costOf(m)} of tick time</a>}</Table.Cell>
                    <Table.Cell><div className="flex items-center justify-end gap-1">
                      {m.pinned && <span className="text-xs text-muted mr-1">Not updated</span>}
                      <Dropdown>
                        <Button isIconOnly size="sm" variant="ghost" aria-label={`More for ${m.name}`}><MoreHorizontal className="size-4" /></Button>
                        <Dropdown.Popover placement="bottom end"><Dropdown.Menu aria-label={`${m.name} actions`} onAction={(k) => {
                          if (k === 'pin') pin(m, !m.pinned);
                          else if (k === 'web') openWeb(`https://modrinth.com/mod/${m.modrinthSlug || m.modrinthProjectId}`);
                          else if (k === 'remove') setRemoveMod(m);
                        }}>
                          <Dropdown.Item id="pin" textValue="pin"><Label>{m.pinned ? 'Let McManager update it' : 'Don’t update this mod'}</Label></Dropdown.Item>
                          {m.modrinthProjectId ? <Dropdown.Item id="web" textValue="web"><Label>Open on Modrinth</Label></Dropdown.Item> : null}
                          <Dropdown.Item id="remove" textValue="remove" variant="danger"><Label>Remove…</Label></Dropdown.Item>
                        </Dropdown.Menu></Dropdown.Popover>
                      </Dropdown>
                      <Toggle label={`${m.name} on`} isSelected={m.enabled} onChange={(v) => toggle(m, v)} />
                    </div></Table.Cell>
                  </Table.Row>
                ))}
              </Table.Body>
            </Table.Content>
          </Table.ScrollContainer>
        </Table>
      ))}
      {view === 'updates' && (
        <div className="space-y-4">
          {up && (up.phase === 'AwaitingApproval' && plan ? (
            <Callout tone={plan.test?.passed ? 'success' : 'info'} title={plan.summary || `${changes.length} updates ready`}
              action={<div className="flex gap-2"><Button size="sm" variant="tertiary" onPress={() => act('decline')}>Skip</Button><Button size="sm" variant="primary" onPress={() => act('approve')}>Update</Button></div>}>
              {plan.test ? (plan.test.passed ? `Passed a test start in ${Math.round(plan.test.bootSeconds)} s. A backup is made first.` : `The test start found problems: ${plan.test.problems?.[0] ?? 'see the console'}`) : 'A backup is made first.'}
            </Callout>
          ) : (
            <Panel title={BUSY.includes(up.phase) ? `${up.phase === 'WaitingForEmpty' ? 'Waiting for everyone to leave' : up.phase}…` : 'Updates'} sub={up.lastCheck ? `Last checked ${new Date(up.lastCheck).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' })}` : undefined}
              action={<Button size="sm" variant="secondary" isDisabled={BUSY.includes(up.phase)} onPress={() => act('check')}><RefreshCw className="size-4" /> Check now</Button>}>
              <p className="text-sm">{up.message || 'Everything is up to date.'}</p>
              {up.latestStableMc && up.latestStableMc !== up.currentMc && <p className="text-xs text-muted mt-1">Minecraft {up.latestStableMc} is out. McManager moves to it once every mod is ready.</p>}
            </Panel>
          ))}
          {(up?.history ?? []).length > 0 && (
            <Panel title="Recent updates" action={<Button size="sm" variant="tertiary" onPress={() => setUndo(true)}>Undo the last update</Button>}>
              <ul className="space-y-2">{(up!.history as J[]).slice(0, 6).map((h, i) => (
                <li key={i} className="flex gap-3 text-sm"><span className="text-xs text-muted w-28 shrink-0 pt-0.5">{new Date(h.at).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' })}</span><span className="flex-1">{h.summary}</span><span className="text-xs text-muted">{h.outcome}</span></li>
              ))}</ul>
            </Panel>
          )}
          {undo && <Confirm title="Undo the last update?" body="The mods and Minecraft version go back to how they were before it. The server restarts." action="Undo it" onCancel={() => setUndo(false)} onConfirm={async () => {
            setUndo(false);
            try { await agent(s.id, 'POST', 'updates/rollback', {}); toast.success('Undoing the last update', { description: 'The server restarts when it’s done' }); setTimeout(loadUp, 1500); }
            catch (e) { toast.danger('Can’t undo it', { description: String(e).includes('snapshot') ? 'There’s no saved copy from before that update' : String(e) }); }
          }} />}
          {changes.length > 0 && (
            <Table variant="secondary">
              <Table.ScrollContainer>
                <Table.Content aria-label="Updates">
                  <Table.Header><Table.Column isRowHeader>Mod</Table.Column><Table.Column>From</Table.Column><Table.Column>To</Table.Column></Table.Header>
                  <Table.Body>
                    {changes.map((c) => (
                      <Table.Row key={c.fileName}><Table.Cell className="font-medium">{c.name}</Table.Cell><Table.Cell className="text-muted font-mono text-[12.5px]">{c.fromVersion}</Table.Cell><Table.Cell className="font-mono text-[12.5px]">{c.toVersion}</Table.Cell></Table.Row>
                    ))}
                  </Table.Body>
                </Table.Content>
              </Table.ScrollContainer>
            </Table>
          )}
        </div>
      )}
      {view === 'packs' && <DataPacks s={s} />}
      {view === 'resource' && <ResourcePacks s={s} />}
      {view === 'browse' && (
        <div>
          <form onSubmit={(e) => { e.preventDefault(); search(q); }} className="flex gap-2 max-w-xl mb-4">
            <SearchField aria-label="Search mods" className="flex-1" value={q} onChange={setQuery}><SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder={`Search Modrinth for Fabric ${s.version} mods`} /><SearchField.ClearButton /></SearchField.Group></SearchField>
            <Button type="submit" variant="secondary" isPending={searching}>Search</Button>
          </form>
          {hits === null ? <p className="text-sm text-muted">Only mods that work on Fabric {s.version} servers are shown</p> : hits.length === 0 ? <Panel><Empty title="Nothing found" /></Panel> : (
            <div className="grid md:grid-cols-2 gap-3">
              {hits.map((h) => {
                const have = installed.has(h.projectId);
                return (
                  <div key={h.projectId} className="rounded-2xl border border-border bg-surface p-4 flex gap-3">
                    {tile(h)}
                    <div className="flex-1 min-w-0">
                      <div className="text-sm font-semibold">{h.title}</div>
                      <div className="text-xs text-muted mt-0.5 line-clamp-2">{h.description}</div>
                      <div className="text-xs text-muted mt-1 flex items-center gap-2">
                        <span className="inline-flex items-center gap-1"><Download className="size-3" aria-hidden />{Intl.NumberFormat(undefined, { notation: 'compact' }).format(h.downloads)}</span>
                        {h.serverSide === 'unsupported' && <Chip size="sm" variant="soft">Players only</Chip>}
                        {!h.compatibleWithCurrent && <Chip size="sm" variant="soft">Not for {s.version} yet</Chip>}
                      </div>
                    </div>
                    <Button size="sm" variant="secondary" isDisabled={have || !h.compatibleWithCurrent || h.serverSide === 'unsupported'} isPending={adding === h.projectId} onPress={() => add(h)}>{have ? 'Added' : 'Add'}</Button>
                  </div>
                );
              })}
            </div>
          )}
        </div>
      )}
      {rmMod && <Confirm danger title={`Remove ${rmMod.name}?`} body="It’s taken out of the server after the next restart. The file is kept in the trash for 7 days." action="Remove" onCancel={() => setRemoveMod(null)} onConfirm={() => { removeMod(rmMod); setRemoveMod(null); }} />}
    </>
  );
}

/* Data packs live inside the world. Turning one on or off runs /datapack, so the server has to be running. */
function DataPacks({ s }: { s: Server }) {
  const [info, setInfo] = useState<J | null>(null);
  const [q, setQuery] = useState('');
  const [hits, setHits] = useState<J[] | null>(null);
  const [searching, setSearching] = useState(false);
  const [adding, setAdding] = useState<string | null>(null);
  const [removing, setRemoving] = useState<J | null>(null);
  const load = () => agent<J>(s.id, 'GET', 'packs').then(setInfo).catch(() => setInfo({ datapacks: [] }));
  useEffect(() => { load(); }, [s.id]);
  const packs: J[] = info?.datapacks ?? [];
  const running = !!info?.serverRunning;
  const toggle = async (p: J, on: boolean) => {
    try { await agent(s.id, 'POST', 'packs/datapack/toggle', { fileName: p.fileName, enabled: on }); toast.success(`${p.name} ${on ? 'turned on' : 'turned off'}`); load(); }
    catch (e) { toast.danger('Couldn’t change it', { description: String(e) }); }
  };
  const remove = async (p: J) => {
    try { await agent(s.id, 'POST', 'packs/datapack/delete', { fileName: p.fileName }); toast.success(`${p.name} removed`, { description: 'Kept in the trash for 7 days' }); load(); }
    catch (e) { toast.danger('Couldn’t remove it', { description: String(e) }); }
  };
  const search = async (text: string) => {
    if (!text.trim()) { setHits(null); return; }
    setSearching(true);
    setHits(await agent<J[]>(s.id, 'GET', `packs/datapack/search?q=${encodeURIComponent(text.trim())}`).catch(() => []));
    setSearching(false);
  };
  const add = async (h: J) => {
    setAdding(h.projectId);
    try {
      await agent(s.id, 'POST', 'packs/datapack/install', { project: String(h.projectId).startsWith('vt:') ? h.projectId : h.slug || h.projectId });
      toast.success(`${h.title} added`, { description: running ? 'It’s on now' : 'It turns on when the server starts' }); load();
    } catch (e) { toast.danger(`Couldn’t add ${h.title}`, { description: String(e) }); }
    setAdding(null);
  };
  const have = new Set(packs.map((p) => p.modrinthProjectId).filter(Boolean));
  return (
    <div className="space-y-6">
      {info && (packs.length === 0 ? <Panel><Empty title="No data packs" body="Data packs change recipes, loot and world generation without mods. Search below to add one" /></Panel> : (
        <div>
          {!running && <p className="text-xs text-muted mb-2">Start the server to turn packs on or off</p>}
          <Table variant="secondary">
            <Table.ScrollContainer>
              <Table.Content aria-label="Data packs">
                <Table.Header><Table.Column isRowHeader>Data pack</Table.Column><Table.Column>Version</Table.Column><Table.Column><span className="sr-only">Actions</span></Table.Column></Table.Header>
                <Table.Body>
                  {packs.map((p) => (
                    <Table.Row key={p.fileName}>
                      <Table.Cell><div className={cx('flex items-center gap-3', !p.enabled && 'opacity-60')}>{tile(p)}<div className="min-w-0"><div className="font-medium">{p.name}</div><div className="text-xs text-muted truncate max-w-[520px]">{p.description || p.fileName}</div></div></div></Table.Cell>
                      <Table.Cell className="text-muted font-mono text-[12.5px] whitespace-nowrap">{p.version ?? ''}</Table.Cell>
                      <Table.Cell><div className="flex items-center justify-end gap-2">
                        <Button isIconOnly size="sm" variant="ghost" aria-label={`Remove ${p.name}`} onPress={() => setRemoving(p)}><Trash2 className="size-4" /></Button>
                        <Toggle label={`${p.name} on`} isSelected={p.enabled} isDisabled={!running} onChange={(v) => toggle(p, v)} />
                      </div></Table.Cell>
                    </Table.Row>
                  ))}
                </Table.Body>
              </Table.Content>
            </Table.ScrollContainer>
          </Table>
        </div>
      ))}
      <div>
        <h2 className="text-sm font-semibold mb-2">Add a data pack</h2>
        <form onSubmit={(e) => { e.preventDefault(); search(q); }} className="flex gap-2 max-w-xl mb-4">
          <SearchField aria-label="Search data packs" className="flex-1" value={q} onChange={setQuery}><SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Search Modrinth and Vanilla Tweaks" /><SearchField.ClearButton /></SearchField.Group></SearchField>
          <Button type="submit" variant="secondary" isPending={searching}>Search</Button>
        </form>
        {hits !== null && (hits.length === 0 ? <Panel><Empty title="Nothing found" /></Panel> : (
          <div className="grid md:grid-cols-2 gap-3">
            {hits.map((h) => {
              const got = have.has(h.projectId);
              return (
                <div key={h.projectId} className="rounded-2xl border border-border bg-surface p-4 flex gap-3">
                  {tile(h)}
                  <div className="flex-1 min-w-0">
                    <div className="text-sm font-semibold">{h.title}</div>
                    <div className="text-xs text-muted mt-0.5 line-clamp-2">{h.description}</div>
                    <div className="text-xs text-muted mt-1 flex items-center gap-2">
                      {h.downloads > 0 && <span className="inline-flex items-center gap-1"><Download className="size-3" aria-hidden />{Intl.NumberFormat(undefined, { notation: 'compact' }).format(h.downloads)}</span>}
                      {!h.compatibleWithCurrent && <Chip size="sm" variant="soft">Not for {s.version} yet</Chip>}
                    </div>
                  </div>
                  <Button size="sm" variant="secondary" isDisabled={got || !h.compatibleWithCurrent} isPending={adding === h.projectId} onPress={() => add(h)}>{got ? 'Added' : 'Add'}</Button>
                </div>
              );
            })}
          </div>
        ))}
      </div>
      {removing && <Confirm danger title={`Remove ${removing.name}?`} body="It’s kept in the trash for 7 days." action="Remove" onCancel={() => setRemoving(null)} onConfirm={() => { remove(removing); setRemoving(null); }} />}
    </div>
  );
}

/* The server resource pack: packs are combined into one (top of the list wins) and offered to players when they join. */
function ResourcePacks({ s }: { s: Server }) {
  const [rp, setRp] = useState<J | null>(null);
  const [uploading, setUploading] = useState(false);
  const [removing, setRemoving] = useState<J | null>(null);
  const load = () => agent<J>(s.id, 'GET', 'packs').then((d) => setRp(d.resourcePack ?? {})).catch(() => setRp({}));
  useEffect(() => { load(); }, [s.id]);
  const packs: J[] = rp?.packs ?? [];
  const saveList = async (list: J[], done: string) => {
    try { const r = await agent<J>(s.id, 'POST', 'packs/resource/stack', { packs: list.map((p) => ({ fileName: p.fileName, enabled: p.enabled })) }); setRp(r); toast.success(done, { description: 'Players get it after the next restart' }); }
    catch (e) { toast.danger('Couldn’t change it', { description: String(e) }); }
  };
  const upload = async (f: File) => {
    if (!f.name.toLowerCase().endsWith('.zip')) { toast.danger('Resource packs are .zip files'); return; }
    setUploading(true);
    try {
      const data = await new Promise<string>((res, rej) => { const r = new FileReader(); r.onload = () => res(String(r.result).split(',')[1] ?? ''); r.onerror = () => rej(r.error); r.readAsDataURL(f); });
      await host.uploadPack(s.id, f.name, data);
      toast.success(`${f.name} added`, { description: 'Players get it after the next restart' }); load();
    } catch (e) { toast.danger(`Couldn’t add ${f.name}`, { description: String(e) }); }
    setUploading(false);
  };
  const setRequired = async (v: boolean) => {
    try { setRp(await agent<J>(s.id, 'POST', 'packs/resource/settings', { required: v })); }
    catch (e) { toast.danger('Couldn’t change it', { description: String(e) }); }
  };
  if (!rp) return null;
  return (
    <div className="space-y-4">
      {rp.restartNeeded && <Callout tone="info" title="Restart to send the new pack">Players get the change after the next restart</Callout>}
      <Panel title="Resource packs" sub="Sent to players when they join. Higher in the list wins when two packs change the same thing"
        action={<label className={cx('inline-flex items-center gap-2 h-9 px-3 rounded-full text-sm font-medium cursor-pointer bg-default hover:bg-default-hover', uploading && 'opacity-60 pointer-events-none')}>
          <Upload className="size-4" aria-hidden />{uploading ? 'Adding…' : 'Add a pack'}
          <input type="file" accept=".zip" className="sr-only" onChange={(e) => { const f = e.target.files?.[0]; e.target.value = ''; if (f) upload(f); }} />
        </label>}>
        {packs.length === 0 ? <Empty title="No resource packs" body="Add a .zip resource pack to change textures, sounds or models for everyone" /> : (
          <ul className="divide-y divide-border">
            {packs.map((p, i) => (
              <li key={p.fileName} className={cx('flex items-center gap-3 py-3', !p.enabled && 'opacity-60')}>
                <div className="min-w-0 flex-1"><div className="text-sm font-medium">{p.name}</div><div className="text-xs text-muted truncate">{p.description || p.fileName} · {size(p.sizeBytes)}</div></div>
                {packs.length > 1 && (i === 0 ? <span className="w-[84px]" aria-hidden /> : <Button size="sm" variant="ghost" onPress={() => { const l = [...packs]; [l[i - 1], l[i]] = [l[i], l[i - 1]]; saveList(l, 'Order changed'); }}>Move up</Button>)}
                <Button isIconOnly size="sm" variant="ghost" aria-label={`Remove ${p.name}`} onPress={() => setRemoving(p)}><Trash2 className="size-4" /></Button>
                <Toggle label={`${p.name} on`} isSelected={p.enabled} onChange={(v) => saveList(packs.map((x) => x === p ? { ...x, enabled: v } : x), v ? `${p.name} turned on` : `${p.name} turned off`)} />
              </li>
            ))}
          </ul>
        )}
      </Panel>
      {packs.length > 0 && (
        <Panel>
          <div className="flex items-center gap-4">
            <div className="flex-1"><div className="text-sm font-medium">Players must use it</div><div className="text-xs text-muted">People who say no can’t join</div></div>
            <Toggle label="Players must use it" isSelected={!!rp.required} onChange={setRequired} />
          </div>
        </Panel>
      )}
      {removing && <Confirm danger title={`Remove ${removing.name}?`} body="Players stop getting it after the next restart." action="Remove" onCancel={() => setRemoving(null)} onConfirm={() => { saveList(packs.filter((x) => x !== removing), `${removing.name} removed`); setRemoving(null); }} />}
    </div>
  );
}
