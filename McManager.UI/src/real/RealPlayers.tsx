/* Players in the desktop app: the server's whitelist, ops and bans, managed through its agent. */
import { Button, Dropdown, Form, Input, Label, SearchField, Table, TextField, toast } from '@heroui/react';
import { MoreHorizontal, UserPlus } from 'lucide-react';
import { useEffect, useState } from 'react';
import { Head } from '../components/art';
import { Empty, Panel, Seg } from '../components/ui';
import { type Server } from '../data/mock';
import { useNav } from '../lib/router';
import { host, mcProfile } from './api';
import { agent, raw, refreshNow } from './live';
import { Confirm } from './RealTabs';
import { RoleChip } from '../screens/server2';

type J = Record<string, any>;
const seen = (p: J) => {
  if (p.online) return null;
  if (!p.lastSeen) return 'Not yet';
  const d = new Date(p.lastSeen), s = (Date.now() - d.getTime()) / 1000;
  return s < 3600 ? `${Math.max(1, Math.round(s / 60))} min ago` : s < 86400 ? `${Math.round(s / 3600)} h ago` : d.toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
};
const hrs = (h: number) => (h >= 1 ? `${h.toFixed(h >= 10 ? 0 : 1)} h` : h > 0 ? `${Math.round(h * 60)} min` : '—');

export function RealPlayers({ s }: { s: Server }) {
  const { route, setQ, openDialog } = useNav();
  const view = route.q.get('v') ?? 'members';
  const [data, setData] = useState<J | null>(raw[s.id]?.players ?? null);
  const [name, setName] = useState('');
  const [adding, setAdding] = useState(false);
  const [err, setErr] = useState('');
  const [ask, setAsk] = useState<{ p: J; act: 'ban' | 'whitelist-remove' } | null>(null);
  const load = () => agent<J>(s.id, 'GET', 'players').then(setData).catch(() => {});
  useEffect(() => { load(); const t = setInterval(load, 5000); return () => clearInterval(t); }, [s.id]);
  const all: J[] = data?.players ?? [];
  const owner = (p: J) => p.name === s.owner || p.name === raw[s.id]?.summary?.ownerName;
  const role = (p: J) => (owner(p) ? 'owner' : p.opLevel >= 1 ? 'admin' : 'player');
  const members = all.filter((p) => (p.whitelisted || p.opLevel > 0) && !p.banned);
  const online = all.filter((p) => p.online);
  const banned = all.filter((p) => p.banned);
  const staff = members.filter((p) => p.opLevel > 0 || owner(p));
  const [find, setFind] = useState('');
  const [menu, setMenu] = useState<string | null>(null);
  const shown = (view === 'online' ? online : view === 'banned' ? banned : view === 'staff' ? staff : members)
    .filter((p) => !find || p.name.toLowerCase().includes(find.trim().toLowerCase()))
    .sort((a, b) => (+!!b.online - +!!a.online) || (new Date(b.lastSeen ?? 0).getTime() - new Date(a.lastSeen ?? 0).getTime()));
  const running = s.state === 'running';

  const run = async (action: string, p: string, done: string, arg?: string) => {
    try {
      const r = await agent<J>(s.id, 'POST', 'players/action', { action, name: p, arg });
      if (r && r.ok === false) throw new Error(r.error);
      toast.success(done); load(); refreshNow();
    } catch (e) { toast.danger('That didn’t work', { description: String(e).replace(/^Error: /, '') }); }
  };
  const add = async () => {
    const n = name.trim(); setErr('');
    if (!/^[A-Za-z0-9_]{3,16}$/.test(n)) { setErr('Java names are 3 to 16 letters, numbers or _'); return; }
    setAdding(true);
    const prof = await mcProfile(n).catch(() => null);
    if (!prof) { setErr(`No Minecraft Java player is called ${n}`); setAdding(false); return; }
    try { await host.allow(s.id, prof.name); toast.success(`${prof.name} can join now`); load(); refreshNow(); setName(''); }
    catch (e) { setErr(String(e).replace(/^Error: /, '')); }
    setAdding(false);
  };
  return (
    <div className="grid 2xl:grid-cols-[minmax(0,1fr)_380px] gap-6 items-start">
      <div className="min-w-0">
        <div className="flex flex-wrap items-center gap-3 mb-4">
          <Seg label="View" value={view} onChange={(v) => setQ('v', v === 'members' ? null : v)}
            items={[{ id: 'members', label: `Members ${members.length}` }, { id: 'online', label: `Online ${online.length}` }, ...(staff.length ? [{ id: 'staff', label: `Staff ${staff.length}` }] : []), ...(banned.length || view === 'banned' ? [{ id: 'banned', label: `Banned ${banned.length}` }] : [])]} />
          <SearchField aria-label="Find a player" className="w-56 max-md:w-full" value={find} onChange={setFind}><SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Find a player" /><SearchField.ClearButton /></SearchField.Group></SearchField>
          {find.trim() && /^[A-Za-z0-9_]{3,16}$/.test(find.trim()) && !all.some((p) => p.name.toLowerCase() === find.trim().toLowerCase()) && <Button size="sm" variant="ghost" onPress={() => openDialog('D-110', { dx: find.trim() })}>Look up {find.trim()}</Button>}
        </div>
        {shown.length === 0 ? <Panel><Empty title={find.trim() ? `Nobody called “${find.trim()}” here` : view === 'online' ? 'Nobody is playing' : view === 'banned' ? 'Nobody is banned' : 'No members yet'} /></Panel> : (
          <Table variant="secondary">
            <Table.ScrollContainer onContextMenu={(e) => {
              // Right-click a row: open the same menu as its ⋯ button.
              const name = (e.target as HTMLElement).closest('[role=row]')?.getAttribute('data-key');
              const p = name && shown.find((x) => x.name === name);
              if (p && running && !owner(p) && view !== 'banned') { e.preventDefault(); setMenu(p.name); }
            }}>
              <Table.Content aria-label="Players">
                <Table.Header>
                  <Table.Column isRowHeader>Player</Table.Column>
                  <Table.Column>{view === 'banned' ? 'Reason' : 'Role'}</Table.Column>
                  <Table.Column>Last seen</Table.Column>
                  <Table.Column>Playtime</Table.Column>
                  <Table.Column><span className="sr-only">Actions</span></Table.Column>
                </Table.Header>
                <Table.Body>
                  {shown.map((p) => (
                    <Table.Row key={p.name} id={p.name}>
                      <Table.Cell><button type="button" onClick={() => openDialog('D-110', { dx: p.name })} className="flex items-center gap-3 hover:underline underline-offset-4"><Head name={p.name} size={26} ring /><span className="font-medium">{p.name}</span></button></Table.Cell>
                      <Table.Cell>{view === 'banned' ? <span className="text-muted">{p.banReason || '—'}</span> : <RoleChip role={role(p)} />}</Table.Cell>
                      <Table.Cell className="whitespace-nowrap">{p.online ? <span className="inline-flex items-center gap-1.5"><span className="size-2 rounded-full bg-success" aria-hidden />Playing</span> : <span className="text-muted">{seen(p)}</span>}</Table.Cell>
                      <Table.Cell className="tabular-nums">{hrs(p.playtimeHours ?? 0)}</Table.Cell>
                      <Table.Cell><div className="flex justify-end">
                        {view === 'banned' ? <Button size="sm" variant="secondary" isDisabled={!running} onPress={() => run('pardon', p.name, `${p.name} was unbanned`)}>Unban</Button> : !owner(p) && (
                          <Dropdown isOpen={menu === p.name} onOpenChange={(o) => setMenu(o ? p.name : null)}>
                            <Button isIconOnly size="sm" variant="ghost" aria-label={`Actions for ${p.name}`} isDisabled={!running}><MoreHorizontal className="size-4" /></Button>
                            <Dropdown.Popover placement="bottom end"><Dropdown.Menu onAction={(k) => {
                              if (k === 'op') run('op', p.name, `${p.name} is now an admin`);
                              if (k === 'deop') run('deop', p.name, `${p.name} is now a player`);
                              if (k === 'kick') run('kick', p.name, `${p.name} was kicked`);
                              if (k === 'ban' || k === 'whitelist-remove') setAsk({ p, act: k });
                            }}>
                              {p.opLevel > 0 ? <Dropdown.Item id="deop" textValue="Make player"><Label>Make player</Label></Dropdown.Item> : <Dropdown.Item id="op" textValue="Make admin"><Label>Make admin (can use commands)</Label></Dropdown.Item>}
                              {p.online ? <Dropdown.Item id="kick" textValue="Kick"><Label>Kick</Label></Dropdown.Item> : null}
                              <Dropdown.Item id="whitelist-remove" textValue="Remove" variant="danger"><Label>Remove from server…</Label></Dropdown.Item>
                              <Dropdown.Item id="ban" textValue="Ban" variant="danger"><Label>Ban…</Label></Dropdown.Item>
                            </Dropdown.Menu></Dropdown.Popover>
                          </Dropdown>
                        )}
                      </div></Table.Cell>
                    </Table.Row>
                  ))}
                </Table.Body>
              </Table.Content>
            </Table.ScrollContainer>
          </Table>
        )}
        {!running && <p className="text-xs text-muted mt-3">Start the server to change roles or bans. You can still add people</p>}
      </div>
      <aside className="space-y-4">
        <Panel title="Let someone join" sub="Their Minecraft Java name">
          <Form className="flex items-start gap-2" onSubmit={(e) => { e.preventDefault(); add(); }}>
            <TextField className="flex-1" value={name} onChange={(v) => { setName(v); setErr(''); }} isInvalid={!!err} aria-label="Minecraft Java name">
              <Input placeholder="e.g. Steve_K" autoComplete="off" spellCheck={false} />
              {err && <p className="text-xs text-danger mt-1">{err}</p>}
            </TextField>
            <Button type="submit" variant="primary" isPending={adding} isDisabled={!name.trim()}><UserPlus className="size-4" /> Add</Button>
          </Form>
          <p className="text-xs text-muted mt-2">Then send them the address: <span className="font-mono">{raw[s.id]?.summary?.address ?? raw[s.id]?.summary?.lanAddress ?? s.address}</span></p>
        </Panel>
      </aside>
      {ask && <Confirm danger title={ask.act === 'ban' ? `Ban ${ask.p.name}?` : `Remove ${ask.p.name}?`} action={ask.act === 'ban' ? 'Ban' : 'Remove'}
        body={ask.act === 'ban' ? 'They are kicked and can’t come back until you unban them.' : 'They can’t join any more. Their builds stay in the world.'}
        onCancel={() => setAsk(null)} onConfirm={() => { const a = ask; setAsk(null); run(a.act, a.p.name, a.act === 'ban' ? `${a.p.name} was banned` : `${a.p.name} was removed`); }} />}
    </div>
  );
}
