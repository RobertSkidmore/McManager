import { Button, Checkbox, Chip, Dropdown, Label, NumberField, SearchField, Slider, Table, Tabs, Tooltip, toast } from '@heroui/react';
import { useState, type ReactNode } from 'react';
import { Archive, Box, CalendarDays, Check, ChevronDown, Scissors, ChevronLeft, Download, Eraser, FastForward, FolderInput, HardDrive, Layers, Lock, MoreHorizontal, Paintbrush, Pause, Play, Plus, Shield, Trash2, UserPlus, Users, Cloud, Server as ServerIcon, Usb, Copy, Globe } from 'lucide-react';
import { useNav, useHref } from '../lib/router';
import { backups, invites, machineById, membersOf, mods, players, type Role } from '../data/mock';
import { can, roleLabel } from '../lib/perm';
import { Head, MapView, Meter2 } from '../components/art';
import { Callout, Empty, KV, Panel, Sel, Seg, SettingRow, Sw, Toggle, cx } from '../components/ui';
import { MAP_PLAYERS } from './home';
import { ServerPage, useServer } from './server';
import { Shell } from '../components/Shell';
import { isReal } from '../real/api';
import { RealBackups, RealMapTab, RealWorld } from '../real/RealTabs';
import { RealMods } from '../real/RealMods';
import { RealPlayers } from '../real/RealPlayers';

export const ROLE_CHIP: Record<string, string> = { owner: '#e0a100', admin: '#e0701e', moderator: '#a8509a', player: '#5b9a32', builder: '#2f8f9d' };
export function RoleChip({ role }: { role: Role | 'pending' | string }) {
  if (role === 'pending') return <Chip size="sm" color="warning" variant="soft">Pending</Chip>;
  return (
    <Chip size="sm" variant="soft" className="gap-1.5">
      <span className="size-1.5 rounded-full" style={{ background: ROLE_CHIP[role] ?? '#999' }} aria-hidden />
      {roleLabel[role as Role] ?? role.charAt(0).toUpperCase() + role.slice(1)}
    </Chip>
  );
}

/* ---------- S-110 Players (+ S-31 Invites) ---------- */

export function PlayersScreen() {
  const { r, s } = useServer();
  if (isReal) return <ServerPage><RealPlayers s={s} /></ServerPage>;
  const { route, setQ, openDialog } = useNav();
  const view = route.q.get('v') ?? 'members';
  const list = membersOf(s.id);
  const [sel, setSel] = useState<Set<string>>(new Set());
  if (r === 'player') {
    return (
      <ServerPage>
        <div className="max-w-[760px]">
        <Panel title="Members" sub={`${list.filter((p) => p.role !== 'pending').length} people`} pad={false}>
          <ul className="divide-y divide-border">
            {list.filter((p) => p.role !== 'pending').map((p) => (
              <li key={p.name} className="flex items-center gap-3 px-5 py-2.5">
                <Head name={p.name} color={p.color} size={28} ring />
                <span className="flex-1 text-sm font-medium truncate">{p.name}</span>
                {p.online && p.server === s.id && <span className="text-xs inline-flex items-center gap-1.5"><span className="size-2 rounded-full bg-success" aria-hidden />Playing</span>}
                <RoleChip role={p.role} />
              </li>
            ))}
          </ul>
        </Panel>
        </div>
      </ServerPage>
    );
  }
  const shown = view === 'online' ? list.filter((p) => p.online && p.server === s.id) : list;
  const bulk = route.q.get('v') === 'bulk';
  const selected = bulk ? new Set(['MossyMiner', 'TorchBearer']) : sel;
  const pending = list.filter((p) => p.role === 'pending');
  const openInvites = invites.filter((i) => i.server === s.id);
  return (
    <ServerPage>
      <div className="flex flex-wrap items-center gap-3 mb-4">
        <Seg label="View" value={view} onChange={(v) => setQ('v', v === 'members' ? null : v)}
          items={[{ id: 'members', label: `Members ${list.length}` }, { id: 'online', label: `Online ${list.filter((p) => p.online && p.server === s.id).length}` }, { id: 'banned', label: 'Banned 1' }, { id: 'invites', label: route.q.get('empty') ? 'Invites' : `Invites ${openInvites.length}` }]} />
        <div className="flex-1" />
        {selected.size > 0 && view !== 'invites' ? (
          <div className="flex items-center gap-2 rounded-xl bg-default/70 pl-3 pr-1 h-10" role="toolbar" aria-label="Selected players">
            <span className="text-sm font-medium">{selected.size} selected</span>
            <Dropdown>
              <Button size="sm" variant="secondary">Change role <ChevronDown className="size-3.5" /></Button>
              <Dropdown.Popover><Dropdown.Menu onAction={(k) => toast.success(`${selected.size} people are now ${String(k)}s`, { actionProps: { children: 'Undo', variant: 'tertiary' } })}>
                {['Moderator', 'Builder', 'Player'].map((x) => <Dropdown.Item key={x} id={x} textValue={x}><Label>{x}</Label></Dropdown.Item>)}
              </Dropdown.Menu></Dropdown.Popover>
            </Dropdown>
            {can(r, 'members.remove') && <Button size="sm" variant="danger-soft" onPress={() => openDialog('D-114', { dx: `${selected.size}` })}>Remove {selected.size}…</Button>}
            <Button size="sm" variant="ghost" onPress={() => { setSel(new Set()); if (bulk) setQ('v', null); }}>Clear</Button>
          </div>
        ) : can(r, 'invite') ? <Button variant="primary" onPress={() => openDialog('D-30', { dx: s.id })}><UserPlus className="size-4" /> Invite people</Button> : null}
      </div>

      <div className="grid 2xl:grid-cols-[minmax(0,1fr)_380px] gap-6 items-start">
      <div className="min-w-0">
      {view === 'invites' ? <InvitesTable /> : view === 'banned' ? (
        <Table variant="secondary">
          <Table.ScrollContainer>
            <Table.Content aria-label="Banned players">
              <Table.Header><Table.Column isRowHeader>Player</Table.Column><Table.Column>Reason</Table.Column><Table.Column>By</Table.Column><Table.Column>Until</Table.Column><Table.Column><span className="sr-only">Actions</span></Table.Column></Table.Header>
              <Table.Body>
                <Table.Row>
                  <Table.Cell><div className="flex items-center gap-3"><Head name="GrieferGary" size={26} ring /><span className="font-medium">GrieferGary</span></div></Table.Cell>
                  <Table.Cell>Griefing near spawn</Table.Cell><Table.Cell className="text-muted">Steve_K</Table.Cell><Table.Cell>Dec 22</Table.Cell>
                  <Table.Cell><div className="flex justify-end"><Button size="sm" variant="secondary" onPress={() => toast.success('GrieferGary was unbanned', { description: 'They need a new invite to join again.' })}>Unban</Button></div></Table.Cell>
                </Table.Row>
              </Table.Body>
            </Table.Content>
          </Table.ScrollContainer>
        </Table>
      ) : (
        <Table variant="secondary">
          <Table.ScrollContainer>
            <Table.Content aria-label="Members" selectionMode={can(r, 'roles.change') ? 'multiple' : 'none'} selectedKeys={selected} onSelectionChange={(k) => setSel(k === 'all' ? new Set(shown.map((p) => p.name)) : new Set([...k].map(String)))} onRowAction={(k) => openDialog('D-110', { dx: String(k) })}>
              <Table.Header>
                {can(r, 'roles.change') ? <Table.Column className="w-10"><Checkbox aria-label="Select all" slot="selection"><Checkbox.Control><Checkbox.Indicator /></Checkbox.Control></Checkbox></Table.Column> : null}
                <Table.Column isRowHeader>Player</Table.Column>
                <Table.Column>Role</Table.Column>
                <Table.Column>Joined with</Table.Column>
                <Table.Column>Last seen</Table.Column>
                <Table.Column>Playtime</Table.Column>
              </Table.Header>
              <Table.Body>
                {shown.map((p) => (
                  <Table.Row key={p.name} id={p.name} className="cursor-pointer">
                    {can(r, 'roles.change') ? <Table.Cell><Checkbox aria-label={`Select ${p.name}`} slot="selection"><Checkbox.Control><Checkbox.Indicator /></Checkbox.Control></Checkbox></Table.Cell> : null}
                    <Table.Cell><div className="flex items-center gap-3"><Head name={p.name} color={p.color} size={26} ring /><span className="font-medium">{p.name}</span>{p.edition === 'Bedrock' && <Chip size="sm" variant="soft">Bedrock</Chip>}</div></Table.Cell>
                    <Table.Cell><RoleChip role={p.role} /></Table.Cell>
                    <Table.Cell className="text-muted">{p.joinedVia}</Table.Cell>
                    <Table.Cell className="whitespace-nowrap">{p.online && p.server === s.id ? <span className="inline-flex items-center gap-1.5"><span className="size-2 rounded-full bg-success" aria-hidden />Playing</span> : p.online ? <span className="text-muted">On another server</span> : <span className="text-muted">{p.lastSeen}</span>}</Table.Cell>
                    <Table.Cell>{p.playtime}</Table.Cell>
                  </Table.Row>
                ))}
              </Table.Body>
            </Table.Content>
          </Table.ScrollContainer>
        </Table>
      )}
      {(view === 'members' || bulk) && pending.length > 0 && (
        <div className="flex flex-wrap items-center gap-x-3 gap-y-1 mt-3">
          <p className="text-xs text-muted">Pending members came with the old server. They can still play; an invite link adds them to McManager.</p>
          {can(r, 'invite') && <Button size="sm" variant="ghost" onPress={() => toast.success(`Copied ${pending.length} invite link${pending.length > 1 ? 's' : ''}`, { description: 'Each works only for that person, for 48 hours.' })}><Copy className="size-4" /> Copy invite links ({pending.length})</Button>}
        </div>
      )}
      </div>
      <aside className="hidden 2xl:block space-y-4">
        <Panel title="Online now" sub={`${list.filter((p) => p.online && p.server === s.id).length} playing`} pad={false}>
          <ul className="pb-2">
            {list.filter((p) => p.online && p.server === s.id).map((p) => (
              <li key={p.name}><button type="button" onClick={() => openDialog('D-110', { dx: p.name })} className="w-full flex items-center gap-3 px-5 py-2 hover:bg-default/50 text-left">
                <Head name={p.name} color={p.color} size={24} ring /><span className="flex-1 text-sm truncate">{p.name}</span><RoleChip role={p.role} />
              </button></li>
            ))}
          </ul>
        </Panel>
        <Panel title="Open invites" sub={`${openInvites.length} active`} action={<button type="button" onClick={() => setQ('v', 'invites')} className="text-xs text-muted hover:text-foreground">See all</button>} pad={false}>
          <ul className="pb-2">
            {openInvites.map((v) => (
              <li key={v.code} className="flex items-center gap-3 px-5 py-2 text-sm"><span className="font-mono">{v.code}</span><span className="flex-1 truncate text-muted">{v.uses}</span><span className="text-xs text-muted whitespace-nowrap">{v.expires}</span></li>
            ))}
          </ul>
        </Panel>
      </aside>
      </div>
    </ServerPage>
  );
}

export function InvitesTable() {
  const { openDialog, route } = useNav();
  const { s } = useServer();
  const empty = route.q.get('empty');
  if (empty) return <Panel><Empty icon={<UserPlus className="size-6" />} title="No open invites" body="Invites last 48 hours" /></Panel>;
  return (
    <>
      <Table variant="secondary">
        <Table.ScrollContainer>
          <Table.Content aria-label="Open invites">
            <Table.Header><Table.Column isRowHeader>Invite</Table.Column><Table.Column>Kind</Table.Column><Table.Column>Made by</Table.Column><Table.Column>Role</Table.Column><Table.Column>Uses left</Table.Column><Table.Column>Expires</Table.Column><Table.Column><span className="sr-only">Actions</span></Table.Column></Table.Header>
            <Table.Body>
              {invites.filter((i) => i.server === s.id).map((i) => (
                <Table.Row key={i.code}>
                  <Table.Cell><span className="font-mono">{i.code}</span></Table.Cell>
                  <Table.Cell>{i.kind === 'Personal' ? 'Personal' : 'Link'}</Table.Cell><Table.Cell className="text-muted">{i.by}</Table.Cell><Table.Cell><RoleChip role="player" /></Table.Cell><Table.Cell className="whitespace-nowrap">{i.uses}</Table.Cell>
                  <Table.Cell><Tooltip delay={200}><Tooltip.Trigger><span className="underline decoration-dotted decoration-muted underline-offset-4 whitespace-nowrap" tabIndex={0}>{i.expires}</span></Tooltip.Trigger><Tooltip.Content>{i.at}</Tooltip.Content></Tooltip></Table.Cell>
                  <Table.Cell><div className="flex justify-end gap-1"><Button size="sm" variant="ghost" isIconOnly aria-label={`Copy link for ${i.code}`} onPress={() => toast.success('Invite link copied')}><Copy className="size-4" /></Button><Button size="sm" variant="danger-soft" onPress={() => openDialog('D-31', { dx: i.code })}>Revoke…</Button></div></Table.Cell>
                </Table.Row>
              ))}
            </Table.Body>
          </Table.Content>
        </Table.ScrollContainer>
      </Table>
      <button type="button" className="text-sm text-muted mt-3 hover:text-foreground">Show expired (4)</button>
      <Panel className="mt-6" title="Requests" sub="People whose invite ran out" pad={false}>
        <div className="flex items-center gap-3 px-5 py-3">
          <Head name="Kat_builds" color="#c06a9b" size={28} ring />
          <div className="flex-1 min-w-0"><div className="text-sm font-medium">Kat_builds</div><div className="text-xs text-muted">Asked today · their invite expired yesterday</div></div>
          <Button size="sm" variant="ghost">Ignore</Button>
          <Button size="sm" variant="secondary" onPress={() => toast.success('New invite sent to Kat_builds', { description: 'Valid for 48 hours.' })}>Send new invite</Button>
        </div>
      </Panel>
    </>
  );
}

/* ---------- S-90 Mods ---------- */

export function ModsScreen() {
  const { s } = useServer();
  if (isReal) return <ServerPage cap><RealMods s={s} /></ServerPage>;
  const { route, setQ, openDialog } = useNav();
  const view = route.q.get('v') ?? 'installed';
  const ups = mods.filter((m) => m.update);
  const regular = mods.filter((m) => !m.bedrock);
  const geyser = mods.filter((m) => m.bedrock);
  return (
    <ServerPage cap>
      <div className="flex flex-wrap items-center gap-3 mb-4">
        <Seg label="Mods view" value={view} onChange={(v) => setQ('v', v === 'installed' ? null : v)} items={[{ id: 'installed', label: `Installed ${mods.length}` }, { id: 'updates', label: `Updates ${ups.length}` }, { id: 'browse', label: 'Browse' }, { id: 'packs', label: 'Packs' }]} />
        <div className="flex-1" />
        {view !== 'browse' && <Button variant={view === 'updates' ? 'secondary' : 'primary'} onPress={() => openDialog('D-91', { dx: s.id })}><Plus className="size-4" /> {view === 'packs' ? 'Add pack' : 'Add mod'}</Button>}
      </div>
      {view === 'updates' ? (
        <div className="space-y-4">
          <Callout tone="success" title="3 updates passed a test start" action={<Button size="sm" variant="primary" onPress={() => openDialog('D-80', { dx: s.id })}>Review updates</Button>}>Passed in 41 s. A backup is made first.</Callout>
          <Callout tone="info" title="Minecraft 26.4 is out" action={<Button size="sm" variant="secondary" onPress={() => openDialog('D-81', { dx: s.id })}>See if we’re ready</Button>}>8 of 10 mods are ready for it.</Callout>
          <ModTable list={ups} showUpdate />
        </div>
      ) : view === 'browse' ? (
        <div>
          <SearchField aria-label="Search mods" className="max-w-md mb-4"><SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Search Modrinth for Fabric 26.3 mods" /><SearchField.ClearButton /></SearchField.Group></SearchField>
          <div className="grid md:grid-cols-2 gap-3">
            {[['Xaero’s Minimap', 'A minimap in the corner of your screen.', 'Both', '#5a8fd6'], ['Simple Voice Chat', 'Talk to people near you in game.', 'Both', '#3fa07a'], ['Distant Horizons', 'See much farther without lag.', 'Both', '#8a6cc8'], ['ServerCore', 'Makes busy servers faster.', 'Server', '#c47a3a']].map(([n, d, side, c]) => (
              <div key={n} className="rounded-2xl border border-border bg-surface p-4 flex gap-3">
                <ModTile color={c} size="lg" />
                <div className="flex-1 min-w-0"><div className="text-sm font-semibold">{n}</div><div className="text-xs text-muted mt-0.5">{d}</div><div className="text-xs text-muted mt-1">{side === 'Both' ? 'Players need it too · Play installs it' : 'Only the server'}</div></div>
                <Button size="sm" variant="secondary" onPress={() => openDialog('D-91', { dx: s.id, ds: n })}>Add</Button>
              </div>
            ))}
          </div>
        </div>
      ) : view === 'packs' ? (
        <div className="grid md:grid-cols-2 gap-3">
          <Panel title="Performance pack" sub={`Installed · ${mods.filter((m) => m.pack).length} mods that make the server faster`}><p className="text-sm text-muted">{mods.filter((m) => m.pack).map((m) => m.name).join(', ')}.</p></Panel>
          <Panel title="Resource packs" sub="Sent to players when they join">
            <KV k="Mob Volume (Java)" v="Required" /><KV k="Mob Volume (Bedrock)" v="Required" />
          </Panel>
        </div>
      ) : (
        <div className="space-y-6">
          <ModTable list={regular} />
          <div>
            <div className="flex items-center gap-2 mb-2"><Lock className="size-4 text-muted" aria-hidden /><h2 className="text-sm font-semibold">Part of: Let Bedrock players join</h2></div>
            <ModTable list={geyser} locked />
            <p className="text-xs text-muted mt-2">Managed by the Bedrock switch in Settings › Connection</p>
          </div>
        </div>
      )}
    </ServerPage>
  );
}

export function ModTile({ color, size = 'sm' }: { color: string; size?: 'sm' | 'lg' }) {
  return <div className={cx('grid place-items-center text-white shrink-0', size === 'lg' ? 'size-10 rounded-xl' : 'size-7 rounded-lg')} style={{ background: color }} aria-hidden><Box className={size === 'lg' ? 'size-5' : 'size-4'} /></div>;
}

function ModTable({ list, showUpdate, locked }: { list: typeof mods; showUpdate?: boolean; locked?: boolean }) {
  const { openDialog, go } = useNav();
  const { s } = useServer();
  return (
    <Table variant="secondary">
      <Table.ScrollContainer>
        <Table.Content aria-label="Mods">
          <Table.Header><Table.Column isRowHeader>Mod</Table.Column><Table.Column>Version</Table.Column><Table.Column>Who needs it</Table.Column><Table.Column><span className="sr-only">Actions</span></Table.Column></Table.Header>
          <Table.Body>
            {list.map((m) => (
              <Table.Row key={m.name}>
                <Table.Cell><div className="flex items-center gap-3"><ModTile color={m.color} /><span className="font-medium">{m.name}</span></div></Table.Cell>
                <Table.Cell className="whitespace-nowrap">{showUpdate ? <span>{m.v} <span className="text-muted">→ <span className="text-foreground">{m.update}</span></span></span> : <span className="inline-flex items-center gap-2">{m.v}{m.update && <Chip size="sm" variant="soft" color="success">Update ready</Chip>}</span>}</Table.Cell>
                <Table.Cell className="text-muted">{m.side === 'Both' ? 'Players need it too' : 'Only the server'}</Table.Cell>
                <Table.Cell>
                  <div className="flex justify-end">{locked ? <Button size="sm" variant="ghost" onPress={() => go(`/s/${s.id}/settings/connection`)}>Manage</Button> : (
                    <Dropdown>
                      <Button isIconOnly size="sm" variant="ghost" aria-label={`More for ${m.name}`}><MoreHorizontal className="size-4" /></Button>
                      <Dropdown.Popover placement="bottom end"><Dropdown.Menu onAction={(k) => k === 'rm' && openDialog('D-92', { dx: m.name })}>
                        <Dropdown.Item id="page" textValue="Mod page"><Globe className="size-4" /><Label>Mod page</Label></Dropdown.Item>
                        <Dropdown.Item id="rm" textValue="Remove" variant="danger"><Trash2 className="size-4" /><Label>Remove…</Label></Dropdown.Item>
                      </Dropdown.Menu></Dropdown.Popover>
                    </Dropdown>)}
                  </div>
                </Table.Cell>
              </Table.Row>
            ))}
          </Table.Body>
        </Table.Content>
      </Table.ScrollContainer>
    </Table>
  );
}

/* ---------- S-100 Backups / S-101 destinations ---------- */

export function BackupsScreen() {
  const { s } = useServer();
  if (isReal) return <ServerPage><RealBackups s={s} /></ServerPage>;
  const { route, openDialog, go } = useNav();
  const st = route.q.get('v');
  const offsite = s.id !== 'sky' && st !== 'nooffsite';
  const full = st === 'full';
  const empty = st === 'empty';
  const m = machineById(s.machine);
  return (
    <ServerPage>
      {full && <Callout tone="danger" className="mb-4" title="Backups paused: the disk is almost full (96%)" action={<Button size="sm" variant="primary">Free space…</Button>}>Thin out old backups: one a day for a week, then one a week.</Callout>}
      <div className="grid 2xl:grid-cols-[minmax(0,1fr)_380px] gap-6 items-start">
      <div className="grid md:grid-cols-2 2xl:grid-cols-1 gap-4 2xl:order-2">
        <Panel title="Schedule" action={<Button size="sm" variant="ghost" onPress={() => go(`/s/${s.id}/settings/schedule`)}>Edit</Button>}>
          <p className="text-sm">Daily at 4:00 am and before updates · kept 14 days</p>
          <p className={cx('text-xs mt-1', full ? 'text-danger' : 'text-muted')}>{full ? 'Paused until there’s space' : 'Next: tonight, 4:00 am'}</p>
        </Panel>
        {offsite ? (
          <Panel title="Copy outside this machine" action={<Button size="sm" variant="ghost" onPress={() => go(`/s/${s.id}/backups/destinations`)}>Change</Button>}>
            <p className="text-sm flex items-center gap-2"><Check className="size-4 text-success" aria-hidden />Copied to External drive (E:)</p>
            <p className="text-xs text-muted mt-1">{empty ? 'Nothing copied yet · 82 GB free there' : 'Last copy today at 4:06 am · 82 GB free there'}</p>
          </Panel>
        ) : (
          <Callout tone="warning" title={`No copy outside ${m.name}`} action={<Button size="sm" variant="secondary" onPress={() => go(`/s/${s.id}/backups/destinations`)}>Set up…</Button>}>If that machine is lost, so is the world.</Callout>
        )}
        {!empty && <Panel title="Space used" className="hidden 2xl:block">
          <p className="text-sm">{backups.length} backups · {s.id === 'sky' ? '5.4' : '40'} GB</p>
          <p className="text-xs text-muted mt-1">On {m.name} · {full ? '96% of the disk' : `${m.diskTotal - m.diskUsed} GB free there`}</p>
        </Panel>}
      </div>
      <div className="min-w-0 2xl:order-1">
      <div className="flex items-center justify-between mb-2">
        <h2 className="text-sm font-semibold">Backups</h2>
        {full ? (
          <Tooltip delay={0}><Tooltip.Trigger><span tabIndex={0}><Button variant="secondary" isDisabled><Archive className="size-4" /> Back up now</Button></span></Tooltip.Trigger><Tooltip.Content>Free some space first</Tooltip.Content></Tooltip>
        ) : <Button variant="primary" onPress={() => toast(`Backing up ${s.name}…`, { description: 'Players can keep playing. About 1 minute.' })}><Archive className="size-4" /> Back up now</Button>}
      </div>
      {empty ? <Panel><Empty icon={<Archive className="size-6" />} title="No backups yet" body="First one tonight at 4:00 am" /></Panel> : (
        <Table variant="secondary">
          <Table.ScrollContainer>
            <Table.Content aria-label="Backups">
              <Table.Header><Table.Column isRowHeader>When</Table.Column><Table.Column>Kind</Table.Column><Table.Column>Size</Table.Column><Table.Column>Copied to</Table.Column><Table.Column><span className="sr-only">Actions</span></Table.Column></Table.Header>
              <Table.Body>
                {backups.map((b) => (
                  <Table.Row key={b.t} className="group">
                    <Table.Cell className="font-medium">{b.t}</Table.Cell>
                    <Table.Cell>{b.kind === 'Before update' ? <Chip size="sm" variant="soft" className="gap-1"><Shield className="size-3" aria-hidden />Safety, before update</Chip> : <span className="text-muted">{b.kind}</span>}</Table.Cell>
                    <Table.Cell>{s.id === 'sky' ? `${(parseFloat(b.size) * 0.13).toFixed(1)} GB` : b.size}</Table.Cell>
                    <Table.Cell className="text-muted">{offsite ? b.copied : '—'}</Table.Cell>
                    <Table.Cell><div className="flex justify-end gap-1">
                      <span className={cx(b !== backups[0] && 'opacity-0 group-hover:opacity-100 focus-within:opacity-100 transition-opacity')}><Button size="sm" variant="danger-soft" onPress={() => openDialog('D-100', { dx: b.t })}>Restore…</Button></span>
                      <Dropdown>
                        <Button isIconOnly size="sm" variant="ghost" aria-label={`More for backup ${b.t}`}><MoreHorizontal className="size-4" /></Button>
                        <Dropdown.Popover placement="bottom end"><Dropdown.Menu onAction={(k) => k === 'del' && openDialog('D-101', { dx: b.t, ds: b.kind })}>
                          <Dropdown.Item id="dl" textValue="Download"><Download className="size-4" /><Label>Download</Label></Dropdown.Item>
                          <Dropdown.Item id="del" textValue="Delete" variant="danger"><Trash2 className="size-4" /><Label>Delete…</Label></Dropdown.Item>
                        </Dropdown.Menu></Dropdown.Popover>
                      </Dropdown>
                    </div></Table.Cell>
                  </Table.Row>
                ))}
              </Table.Body>
            </Table.Content>
          </Table.ScrollContainer>
        </Table>
      )}
      </div>
      </div>
    </ServerPage>
  );
}

export function DestinationsScreen() {
  const { s } = useServer();
  const href = useHref();
  const m = machineById(s.machine);
  return (
    <Shell>
      <div className="max-w-[760px] mx-auto">
      <a href={href(`/s/${s.id}/backups`)} className="inline-flex items-center gap-1 text-sm text-muted hover:text-foreground mb-4"><ChevronLeft className="size-4" /> {s.name} · Backups</a>
      <h1 className="text-2xl font-semibold tracking-tight">Where copies of {s.name} go</h1>
      <p className="text-sm text-muted mt-1 mb-6">Backups are made on {m.name}. A copy somewhere else keeps the world safe if that machine breaks.</p>
      <div className="max-w-2xl space-y-3">
        {[
          { i: <ServerIcon className="size-5" />, t: 'Another of your machines', d: s.id === 'sky' ? '588 GB free on Jordan’s PC' : '162 GB free on Oracle Cloud', on: s.id === 'sky' },
          { i: <Usb className="size-5" />, t: 'An external drive or folder', d: 'External drive (E:) on Jordan’s PC · 82 GB free', on: s.id !== 'sky' },
          { i: <Cloud className="size-5" />, t: 'A cloud folder', d: 'Google Drive, OneDrive or Dropbox', on: false },
        ].map((x) => (
          <div key={x.t} className="rounded-2xl border border-border bg-surface p-4 flex items-start gap-3">
            <div className="size-10 rounded-xl bg-default grid place-items-center shrink-0" aria-hidden>{x.i}</div>
            <div className="flex-1 min-w-0"><div className="text-sm font-semibold">{x.t}</div><div className="text-xs text-muted mt-0.5">{x.d}</div></div>
            <Toggle label={x.t} defaultOn={x.on} />
          </div>
        ))}
        <Panel title="Copy">
          <SettingRow title="Which backups" desc="Copying every backup uses more space there."><Seg label="Which backups" items={[{ id: 'daily', label: 'Daily ones' }, { id: 'all', label: 'All' }]} /></SettingRow>
          <SettingRow title="Keep there for"><Seg label="Keep for" items={[{ id: '30', label: '30 days' }, { id: '90', label: '90 days' }, { id: 'f', label: 'Forever' }]} /></SettingRow>
        </Panel>
        <div className="flex justify-end gap-2"><Button variant="primary" onPress={() => toast.success('Saved. First copy starts now.')}>Save</Button></div>
      </div>
      </div>
    </Shell>
  );
}

/* ---------- S-140 Map ---------- */

export function MapScreen() {
  const { r, s } = useServer();
  if (isReal) return <ServerPage><RealMapTab s={s} /></ServerPage>;
  const { route, setQ, openDialog, go } = useNav();
  const mode = route.q.get('v');
  const rewinding = mode === 'rewind';
  const rendering = mode === 'drawing';
  const canRewind = can(r, 'map.rewind');
  const [follow, setFollow] = useState<string | null>(null);
  const trails = rewinding ? MAP_PLAYERS : MAP_PLAYERS.map((p) => ({ ...p, trail: undefined }));
  const [listOpen, setListOpen] = useState(false);
  return (
    <ServerPage>
      {r === 'player' && <Callout className="mb-3" action={<Button size="sm" variant="ghost" onPress={() => go('/settings/privacy')}>Hide me…</Button>}>Players can hide from the map.</Callout>}
      <div className="relative rounded-2xl border border-border overflow-hidden h-[calc(100vh-300px)] min-h-[420px] max-md:h-[60vh] max-md:min-h-[360px] bg-default">
        {rendering ? (
          <div className="absolute inset-0 grid place-items-center">
            <div className="text-center w-64">
              <div className="text-sm font-medium">Drawing the map… 38%</div>
              <div className="h-1.5 rounded-full bg-background mt-3 overflow-hidden"><div className="h-full w-[38%] bg-accent rounded-full" /></div>
              <p className="text-xs text-muted mt-2">The area around spawn is drawn first.</p>
            </div>
          </div>
        ) : <MapView w={96} h={54} seed={7} players={trails} align={window.matchMedia('(max-width: 767px)').matches ? 'xMinYMid' : 'xMidYMid'} flipAfter={window.matchMedia('(max-width: 767px)').matches ? 20 : undefined} ariaLabel={rewinding ? 'Map on Dec 18 at 9:50 pm with player trails' : 'Live map of the Overworld'} />}
        {/* top-left controls */}
        <div className="absolute left-3 top-3 right-3 md:right-auto flex flex-wrap gap-2">
          <div className="rounded-xl bg-surface/95 backdrop-blur shadow p-1"><Seg label="Dimension" items={[{ id: 'o', label: 'Overworld' }, { id: 'n', label: 'Nether' }, { id: 'e', label: 'End' }]} /></div>
          <Dropdown>
            <Button variant="secondary" size="sm" className="shadow"><Layers className="size-4" /> Layers</Button>
            <Dropdown.Popover><Dropdown.Menu selectionMode="multiple" defaultSelectedKeys={['players', 'spawn', 'trails']}>
              <Dropdown.Item id="players" textValue="Players"><Label>Players</Label><Dropdown.ItemIndicator /></Dropdown.Item>
              {canRewind ? <Dropdown.Item id="trails" textValue="Trails"><Label>Trails</Label><Dropdown.ItemIndicator /></Dropdown.Item> : null}
              {canRewind ? <Dropdown.Item id="blocks" textValue="Block changes"><Label>Block changes</Label><Dropdown.ItemIndicator /></Dropdown.Item> : null}
              <Dropdown.Item id="protect" textValue="Protected areas"><Label>Protected areas</Label><Dropdown.ItemIndicator /></Dropdown.Item>
              <Dropdown.Item id="spawn" textValue="Spawn"><Label>Spawn</Label><Dropdown.ItemIndicator /></Dropdown.Item>
            </Dropdown.Menu></Dropdown.Popover>
          </Dropdown>
        </div>
        {rewinding && (
          <div className="absolute left-1/2 -translate-x-1/2 top-3 max-md:top-[60px] max-md:left-3 max-md:right-3 max-md:translate-x-0 max-md:justify-between rounded-full bg-[#1f2937] text-white text-sm pl-4 pr-1 h-9 flex items-center gap-3 shadow whitespace-nowrap" role="status">
            Viewing Dec 18, 9:50 pm
            <Button size="sm" variant="secondary" onPress={() => setQ('v', null)}>Back to live</Button>
          </div>
        )}
        {/* player list */}
        <button type="button" onClick={() => setListOpen(!listOpen)} aria-expanded={listOpen} className="md:hidden absolute left-3 bottom-3 rounded-full bg-surface/95 shadow h-9 px-3 text-sm inline-flex items-center gap-2"><span className="size-2 rounded-full bg-success" aria-hidden />3 online</button>
        <div className={cx('absolute right-3 top-3 w-56 rounded-2xl bg-surface/95 backdrop-blur shadow p-2', listOpen ? 'max-md:top-auto max-md:bottom-14 max-md:left-3 max-md:w-auto' : 'max-md:hidden')}>
          <div className="text-xs font-medium text-muted px-2 py-1">{rewinding ? 'On at 9:50 pm' : 'Online now'} · 3</div>
          {MAP_PLAYERS.map((p) => (
            <button key={p.name} type="button" onClick={() => setFollow(follow === p.name ? null : p.name)} aria-pressed={follow === p.name}
              className={cx('w-full flex items-center gap-2 px-2 h-8 rounded-lg text-sm text-left', follow === p.name ? 'bg-accent-soft text-accent-soft-foreground' : 'hover:bg-default')}>
              <Head name={p.name} color={p.color} size={18} ring /><span className="truncate flex-1">{p.name}</span>
              {follow === p.name && <span className="text-[11px]">Following</span>}
            </button>
          ))}
        </div>
        {/* zoom */}
        <div className="absolute right-3 bottom-3 flex flex-col rounded-xl bg-surface/95 shadow overflow-hidden">
          <button type="button" aria-label="Zoom in" className="size-9 grid place-items-center hover:bg-default text-lg">+</button>
          <div className="h-px bg-border" />
          <button type="button" aria-label="Zoom out" className="size-9 grid place-items-center hover:bg-default text-lg">−</button>
        </div>
        {rewinding && (
          <div className="absolute left-[44%] top-[40%] w-64 max-md:left-0 max-md:right-0 max-md:bottom-0 max-md:top-auto max-md:w-auto max-md:rounded-b-none rounded-2xl bg-surface shadow-lg p-4 text-sm">
            <div className="font-semibold">Changes here</div>
            <div className="text-xs text-muted mb-2">x 412 · z −120 · last 24 h</div>
            <ul className="space-y-1.5">
              <li><span className="font-medium">MossyMiner</span> broke 38 stone · 9:31 pm</li>
              <li><span className="font-medium">MossyMiner</span> took 12 iron from a chest · 9:40 pm</li>
              <li><span className="font-medium">Pi_Crafter</span> placed 4 torches · 9:12 pm</li>
            </ul>
            <Button size="sm" variant="secondary" className="mt-3" onPress={() => openDialog('D-110', { dx: 'MossyMiner', ds: 'history' })}>Open history</Button>
          </div>
        )}
      </div>
      {canRewind ? (
        <div className="mt-3 rounded-2xl border border-border bg-surface px-4 py-3 flex flex-wrap items-center gap-x-4 gap-y-2">
          <Button size="sm" variant={rewinding ? 'secondary' : 'tertiary'} onPress={() => setQ('v', rewinding ? null : 'rewind')} aria-label={rewinding ? 'Pause' : 'Play the past'}>{rewinding ? <Pause className="size-4" /> : <Play className="size-4" />}</Button>
          <Seg label="Speed" items={[{ id: '1', label: '1×' }, { id: '10', label: '10×' }, { id: '60', label: '60×' }]} />
          <div className="flex-1 min-w-[200px]">
            <Slider aria-label="Time" defaultValue={rewinding ? 0 : 100} minValue={0} maxValue={100}>
              <Slider.Track><Slider.Fill /><Slider.Thumb /></Slider.Track>
            </Slider>
            <div className="flex justify-between text-[11px] text-muted mt-1" aria-hidden><span>24 h ago</span><span>12 h ago</span><span>Now</span></div>
          </div>
          {rewinding && <div className="text-xs text-muted w-24 text-right">Dec 18, 9:50 pm</div>}
          <Button size="sm" variant="ghost" aria-label="Pick a date"><CalendarDays className="size-4" /></Button>
          {rewinding ? <Chip size="sm" variant="soft">Past</Chip> : <Chip size="sm" color="success" variant="soft" className="gap-1.5"><span className="size-1.5 rounded-full bg-success" aria-hidden />Live</Chip>}
          <span className="sr-only"><FastForward /></span>
        </div>
      ) : null}
      {canRewind && <p className="text-xs text-muted mt-2">Up to 30 days back · arrows 1 min, Page Up/Down 1 h</p>}
    </ServerPage>
  );
}

/* ---------- S-150 World ---------- */

const RULES = [
  ['Keep items when you die', 'keepInventory', false], ['Mobs break blocks', 'mobGriefing', true], ['Fire spreads', 'doFireTick', true],
  ['Day and night cycle', 'doDaylightCycle', true], ['Players needed to skip the night', 'playersSleepingPercentage', 'pct'], ['Show death messages', 'showDeathMessages', true],
] as const;

export function WorldScreen() {
  const { s } = useServer();
  if (isReal) return <ServerPage cap><RealWorld s={s} /></ServerPage>;
  const { openDialog, go } = useNav();
  return (
    <ServerPage cap>
      <div className="grid lg:grid-cols-[1fr_340px] gap-6">
        <div className="space-y-6 min-w-0">
          <Panel title={<span>Main world <span className="text-muted font-normal text-sm">(folder: world)</span></span>} sub="Created Nov 3 · 6.8 GB in all">
            <div className="grid sm:grid-cols-3 gap-3 mb-4">
              {[['Overworld', '5.2 GB', 82], ['Nether', '1.1 GB', 18], ['The End', '0.5 GB', 8]].map(([n, v, w]) => (
                <div key={n as string} className="rounded-xl bg-default/50 px-4 py-3"><div className="text-xs text-muted">{n}</div><div className="text-lg font-semibold mt-0.5">{v}</div><div className="h-1 rounded-full bg-background mt-2"><div className="h-full rounded-full bg-accent" style={{ width: `${w}%` }} /></div></div>
              ))}
            </div>
            <KV k="World seed" v={<span className="inline-flex items-center gap-2 font-mono text-[13px]">-4172238811902 <button aria-label="Copy world seed" className="text-muted hover:text-foreground"><Copy className="size-3.5" /></button></span>} />
            <KV k="Total size" v="6.8 GB" />
            <div className="flex gap-2 mt-4">
              <Button variant="danger-soft" onPress={() => go(`/s/${s.id}/world/prune`)}><Scissors className="size-4" /> Prune world…</Button>
              <Button variant="secondary" onPress={() => openDialog('D-152', { dx: s.id })}>Pre-generate…</Button>
            </div>
          </Panel>
          <Panel title="Game rules" action={<SearchField aria-label="Search game rules" className="w-56"><SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Search rules" /></SearchField.Group></SearchField>}>
            {RULES.map(([n, real, v]) => (
              <SettingRow key={real} title={n} desc={<span className="font-mono">{real}</span>}>
                {typeof v === 'boolean' ? <Toggle label={n} defaultOn={v} /> : <div className="w-28"><Sel label={n} ariaOnly defaultKey="50" items={[{ id: '1', label: 'Anyone (1)' }, { id: '50', label: 'Half' }, { id: '100', label: 'Everyone' }]} /></div>}
              </SettingRow>
            ))}
          </Panel>
        </div>
        <div className="space-y-4">
          <Panel title="Other worlds" action={<Dropdown><Button size="sm" variant="ghost"><Plus className="size-4" /> Add</Button><Dropdown.Popover placement="bottom end"><Dropdown.Menu onAction={(k) => k === 'new' ? toast('New world', { description: 'Opens the world step of the create wizard.' }) : toast('Import a world', { description: 'Pick a world folder or .zip.' })}><Dropdown.Item id="new" textValue="New world"><Paintbrush className="size-4" /><Label>New world</Label></Dropdown.Item><Dropdown.Item id="imp" textValue="Import"><FolderInput className="size-4" /><Label>Import a world…</Label></Dropdown.Item></Dropdown.Menu></Dropdown.Popover></Dropdown>} pad={false}>
            <ul className="divide-y divide-border">
              {[['Event arena', '420 MB · last used Dec 6'], ['Old world (2025)', '11.4 GB · last used Nov 2']].map(([n, d]) => (
                <li key={n} className="flex items-center gap-3 px-5 py-3"><div className="flex-1 min-w-0"><div className="text-sm font-medium">{n}</div><div className="text-xs text-muted">{d}</div></div><Button size="sm" variant="secondary" onPress={() => openDialog('D-150', { dx: n })}>Switch</Button></li>
              ))}
            </ul>
          </Panel>
          <Panel title="Protected areas" sub="Never pruned" pad={false}>
            <ul className="divide-y divide-border">
              {[['Spawn town', '192 × 192 blocks'], ['Mossy’s base', '96 × 64 blocks'], ['Nether hub', '128 × 128 blocks, Nether']].map(([n, d]) => (
                <li key={n} className="flex items-center gap-3 px-5 py-2.5"><Lock className="size-4 text-muted" aria-hidden /><div className="flex-1 text-sm">{n}</div><span className="text-xs text-muted">{d}</span></li>
              ))}
            </ul>
          </Panel>
        </div>
      </div>
    </ServerPage>
  );
}

/* ---------- S-151 Prune / S-152 Done ---------- */

export function PruneScreen() {
  const { s } = useServer();
  const { openDialog } = useNav();
  const href = useHref();
  const [rules, setRules] = useState({ never: true, next: false, unchanged: true, time: false, far: false, structures: false });
  const [mins, setMins] = useState(5);
  const [dist, setDist] = useState(3000);
  const [brush, setBrush] = useState<'prune' | 'protect' | 'erase'>('prune');
  const tog = (k: keyof typeof rules) => setRules((r) => ({ ...r, [k]: !r[k] }));
  const overlay = (x: number, y: number) => {
    const d = Math.hypot(x - 30, y - 20);
    if ((x >= 24 && x <= 34 && y >= 14 && y <= 24) || (x >= 52 && x <= 57 && y >= 30 && y <= 34)) return 'protect' as const;
    if (rules.never && d > 17 && ((x * 7 + y * 13) % 5 !== 0)) return 'remove' as const;
    if (rules.far && d > 26) return 'remove' as const;
    return null;
  };
  const num = (v: number, set: (n: number) => void, label: string, step: number, min: number, max: number) => (
    <NumberField aria-label={label} value={v} onChange={(n) => set(Number.isNaN(n) ? min : n)} minValue={min} maxValue={max} step={step} className="w-auto" onClick={(e) => e.stopPropagation()}>
      <NumberField.Group className="w-auto"><NumberField.DecrementButton /><NumberField.Input className="text-center tabular-nums" style={{ width: `${max.toLocaleString('en-US').length + 1.5}ch` }} /><NumberField.IncrementButton /></NumberField.Group>
    </NumberField>
  );
  const RULE_LIST: [keyof typeof rules, ReactNode, string, ReactNode?][] = [
    ['never', 'Nobody ever stood in it', '3,960 areas · 1.5 GB'],
    ['next', 'Nobody stood in it or right next to it', '3,102 areas · 1.2 GB'],
    ['unchanged', 'No player ever changed anything', '4,410 areas · 1.7 GB'],
    ['time', `Players spent less than ${mins} min there`, '4,620 areas · 1.8 GB', <span className="inline-flex items-center gap-2 text-sm text-muted">{num(mins, setMins, 'Minutes', 1, 1, 120)} minutes</span>],
    ['far', `Farther than ${dist.toLocaleString('en-US')} blocks from spawn`, '1,180 areas · 0.5 GB', <span className="inline-flex items-center gap-2 text-sm text-muted">{num(dist, setDist, 'Blocks from spawn', 500, 500, 30000)} blocks</span>],
    ['structures', 'Reset structures (End cities, bastions, ancient cities…)', '64 structures'],
  ];
  return (
    <Shell wide>
      <a href={href(`/s/${s.id}/world`)} className="inline-flex items-center gap-1 text-sm text-muted hover:text-foreground mb-3"><ChevronLeft className="size-4" /> World</a>
      <div className="flex flex-wrap items-end justify-between gap-4 mb-4">
        <div><h1 className="text-2xl font-semibold tracking-tight">Prune {s.name}</h1><p className="text-sm text-muted mt-1">Remove unused land. It regrows if someone goes there.</p></div>
        <Tabs variant="secondary" defaultSelectedKey="o" className="tabs-start"><Tabs.ListContainer><Tabs.List aria-label="Dimension"><Tabs.Tab id="o">Overworld · 5.2 GB<Tabs.Indicator /></Tabs.Tab><Tabs.Tab id="n">Nether · 1.1 GB<Tabs.Indicator /></Tabs.Tab><Tabs.Tab id="e">The End · 0.5 GB<Tabs.Indicator /></Tabs.Tab></Tabs.List></Tabs.ListContainer></Tabs>
      </div>
      <div className="grid lg:grid-cols-[1fr_380px] gap-4">
        <div className="relative rounded-2xl border border-border overflow-hidden h-[calc(100vh-250px)] min-h-[440px]">
          <MapView w={64} h={40} seed={7} overlay={overlay} grid ariaLabel="Map with areas to remove shown hatched red and protected areas outlined" />
          <div className="absolute left-3 top-3 rounded-xl bg-surface/95 shadow p-1 flex gap-1" role="group" aria-label="Brush">
            {([['prune', <Scissors key="a" className="size-4" />, 'Prune'], ['protect', <Lock key="b" className="size-4" />, 'Protect'], ['erase', <Eraser key="c" className="size-4" />, 'Erase']] as const).map(([id, ic, l]) => (
              <button key={id} type="button" aria-pressed={brush === id} onClick={() => setBrush(id)} className={cx('h-8 px-3 rounded-lg text-sm inline-flex items-center gap-1.5', brush === id ? 'bg-default text-foreground shadow-[inset_0_0_0_1px_var(--border)] font-medium' : 'text-muted hover:bg-default')}>{ic}{l}</button>
            ))}
          </div>
          <div className="absolute left-3 bottom-3 rounded-xl bg-surface/95 shadow px-3 py-2 text-xs flex gap-4">
            <span className="inline-flex items-center gap-1.5"><span className="size-3 rounded-sm hatch-remove" aria-hidden />Will be removed</span>
            <span className="inline-flex items-center gap-1.5"><span className="size-3 rounded-sm border-2 border-foreground" aria-hidden /><Lock className="size-3" aria-hidden />Protected</span>
          </div>
        </div>
        <div className="space-y-4 lg:max-h-[calc(100vh-250px)] lg:overflow-y-auto">
          <div className="rounded-2xl border border-border bg-surface p-4 lg:sticky lg:top-0 z-10">
            <div className="text-sm"><span className="font-semibold">4,812 areas</span> · 1.9 GB · about 3 min</div>
            <p className="text-xs text-muted mt-1">Server stops while pruning · backup first</p>
            <Button variant="danger-soft" fullWidth className="mt-3" onPress={() => openDialog('D-151', { dx: s.id })}><Scissors className="size-4" /> Prune 4,812 areas…</Button>
          </div>
          <Panel title="Remove areas where…" sub="Mix any; protected areas stay">
            <div className="space-y-1">
              {RULE_LIST.map(([k, l, c, extra]) => (
                <div key={k} className="py-1.5">
                  <Checkbox isSelected={rules[k]} onChange={() => tog(k)} className="w-full">
                    <Checkbox.Content className="flex items-start gap-3 w-full">
                      <Checkbox.Control className="mt-0.5"><Checkbox.Indicator /></Checkbox.Control>
                      <div className="flex-1"><div className="text-sm">{l}</div><div className="text-xs text-muted">{c}</div></div>
                    </Checkbox.Content>
                  </Checkbox>
                  {extra && <div className="pl-8 mt-1.5">{extra}</div>}
                </div>
              ))}
            </div>
            <p className="text-xs text-muted mt-3">Tracked since Dec 1; older areas use time spent.</p>
          </Panel>
          <Panel title="Protected areas (2)" sub="Never pruned · paint with Protect to add more" pad={false}>
            <ul className="divide-y divide-border">
              {[['Spawn town', '192 × 192 blocks'], ['Mossy’s base', '96 × 64 blocks']].map(([n, d]) => (
                <li key={n} className="flex items-center gap-3 px-5 py-2"><Lock className="size-4 text-muted" aria-hidden /><div className="flex-1 text-sm">{n}</div><span className="text-xs text-muted">{d}</span></li>
              ))}
            </ul>
          </Panel>
          <Panel title="Reset a whole dimension" sub="Brand new land; players there are moved to spawn."><div className="flex gap-2"><Button size="sm" variant="danger-soft" onPress={() => openDialog('D-151', { dx: s.id, ds: 'nether' })}>Reset the Nether…</Button><Button size="sm" variant="danger-soft" onPress={() => openDialog('D-151', { dx: s.id, ds: 'end' })}>Reset the End…</Button></div></Panel>

        </div>
      </div>
    </Shell>
  );
}

export function PruneDoneScreen() {
  const { s } = useServer();
  const { go } = useNav();
  return (
    <Shell>
      <div className="max-w-xl mx-auto text-center pt-10">
        <div className="size-12 rounded-2xl bg-success-soft text-success grid place-items-center mx-auto mb-4"><Check className="size-6" /></div>
        <h1 className="text-2xl font-semibold tracking-tight">Pruning finished</h1>
        <p className="text-sm text-muted mt-1">Removed 4,812 areas from the Overworld in 2 min 41 s.</p>
        <div className="grid grid-cols-2 gap-3 mt-6 text-left">
          <div className="rounded-2xl border border-border bg-surface px-5 py-4"><div className="text-xs text-muted">Before</div><div className="text-xl font-semibold mt-1">6.8 GB</div></div>
          <div className="rounded-2xl border border-border bg-surface px-5 py-4"><div className="text-xs text-muted">After</div><div className="text-xl font-semibold mt-1">4.9 GB</div></div>
        </div>
        <p className="text-xs text-muted mt-4">To undo, restore today’s 9:46 pm backup.</p>
        <div className="flex justify-center gap-2 mt-6"><Button variant="secondary" onPress={() => go(`/s/${s.id}/world`)}>Back to World</Button><Button variant="primary" onPress={() => go(`/s/${s.id}/overview`)}><Play className="size-4" /> Start server</Button></div>
      </div>
    </Shell>
  );
}


