/* Servers you play on: friends' servers, added by their address. Status comes from Minecraft's own server list ping. */
import { Button, Modal, Spinner, toast } from '@heroui/react';
import { Copy, LogIn, Trash2 } from 'lucide-react';
import { useEffect, useState } from 'react';
import { PixelIcon } from '../components/art';
import { Panel, cx } from '../components/ui';
import { host, joined, me, type Joined, type Ping } from './api';

const pings: Record<string, Ping | undefined> = {};

function usePing(address: string, every = 30000) {
  const [p, setP] = useState<Ping | undefined>(pings[address]);
  useEffect(() => {
    let live = true;
    const run = () => host.ping(address).then((r) => { pings[address] = r; if (live) setP(r); }).catch(() => {});
    run();
    const t = setInterval(run, every);
    return () => { live = false; clearInterval(t); };
  }, [address]);
  return p;
}

function Favicon({ p, size = 32 }: { p?: Ping; size?: number }) {
  return p?.icon
    ? <img src={p.icon} alt="" width={size} height={size} className="rounded-md shrink-0" style={{ imageRendering: 'pixelated' }} />
    : <PixelIcon kind="grass" size={size} />;
}

function Row({ j, onRemove }: { j: Joined; onRemove: () => void }) {
  const p = usePing(j.address);
  const copy = () => navigator.clipboard.writeText(j.address).then(() => toast.success('Address copied', { description: 'In Minecraft: Multiplayer → Add Server, then paste it' }));
  return (
    <li className="flex items-center gap-3 px-5 py-3">
      <Favicon p={p} />
      <div className="flex-1 min-w-0">
        <div className="text-sm font-medium truncate">{j.name}</div>
        <div className="text-xs text-muted truncate">{p?.motd && p.motd !== j.name ? `${p.motd.split('\n')[0]} · ` : ''}<span className="font-mono">{j.address}</span></div>
      </div>
      <div className="text-right text-xs w-44 shrink-0">
        {!p ? <Spinner size="sm" />
          : p.online ? <><div className="inline-flex items-center gap-1.5 text-foreground"><span className="size-2 rounded-full bg-success" />{p.players.toLocaleString()} of {p.max.toLocaleString()} playing</div><div className="text-muted truncate">{p.version}</div></>
          : <div className="inline-flex items-center gap-1.5 text-muted"><span className="size-2 rounded-full bg-default-foreground/30" />Offline</div>}
      </div>
      <Button isIconOnly size="sm" variant="ghost" aria-label={`Copy address of ${j.name}`} onPress={copy}><Copy className="size-4" /></Button>
      <Button isIconOnly size="sm" variant="ghost" aria-label={`Remove ${j.name}`} onPress={onRemove}><Trash2 className="size-4" /></Button>
    </li>
  );
}

/** "Servers you play on" panel; renders nothing when empty unless `always`. */
export function PlayOn({ always = false, compact = false }: { always?: boolean; compact?: boolean }) {
  const [list, setList] = useState<Joined[]>(joined.get());
  const [adding, setAdding] = useState(false);
  useEffect(() => { const f = () => setList(joined.get()); window.addEventListener('mcm-joined', f); return () => window.removeEventListener('mcm-joined', f); }, []);
  if (!list.length && !always) return null;
  const remove = (a: string) => { const l = joined.get().filter((x) => x.address !== a); joined.set(l); setList(l); };
  return (
    <Panel pad={false} className={cx(!compact && 'mt-6')} title="Servers you play on" sub={list.length ? 'Friends’ servers, added by their address' : undefined}
      action={<Button size="sm" variant="secondary" onPress={() => setAdding(true)}><LogIn className="size-4" />Add a friend’s server</Button>}>
      {list.length
        ? <ul className="divide-y divide-border">{list.map((j) => <Row key={j.address} j={j} onRemove={() => remove(j.address)} />)}</ul>
        : <p className="px-5 pb-5 text-sm text-muted">When a friend sends you their server address, add it here to see when it’s up and who’s playing</p>}
      <AddFriendServer isOpen={adding} onClose={() => setAdding(false)} />
    </Panel>
  );
}

export function AddFriendServer({ isOpen, onClose }: { isOpen: boolean; onClose: () => void }) {
  const [addr, setAddr] = useState('');
  const [p, setP] = useState<Ping | null>(null);
  const [busy, setBusy] = useState(false);
  const [name, setName] = useState('');
  useEffect(() => { if (!isOpen) { setAddr(''); setP(null); setName(''); } }, [isOpen]);
  const look = async () => {
    const a = addr.trim().replace(/^minecraft:\/\//, '').replace(/\/$/, '');
    if (!a) return;
    setBusy(true); setP(null);
    try { const r = await host.ping(a); setP(r); if (!name) setName((r.motd?.split('\n')[0] || a).slice(0, 40)); }
    catch (e) { setP({ online: false, address: a, players: 0, max: 0, sample: [], ms: 0, error: String(e) }); }
    setBusy(false);
  };
  const save = () => {
    if (!p) return;
    const l = joined.get().filter((x) => x.address !== p.address);
    l.push({ address: p.address, name: name.trim() || p.address, added: Date.now() });
    joined.set(l);
    window.dispatchEvent(new Event('mcm-joined'));
    toast.success(`Added ${name.trim() || p.address}`, { description: p.online ? 'In Minecraft: Multiplayer → Add Server, then paste the address' : 'It shows here when it comes online' });
    onClose();
  };
  const mine = me.get().mcName;
  return (
    <Modal>
      <Modal.Backdrop isOpen={isOpen} onOpenChange={(o) => { if (!o) onClose(); }}><Modal.Container size="sm"><Modal.Dialog>
        <Modal.Header><Modal.Heading className="text-base font-semibold">Add a friend’s server</Modal.Heading></Modal.Header>
        <Modal.Body className="space-y-4">
          <form className="flex gap-2 items-end" onSubmit={(e) => { e.preventDefault(); look(); }}>
            <label className="flex-1 text-sm">
              <span className="block font-medium mb-1.5">Server address</span>
              <input autoFocus value={addr} onChange={(e) => { setAddr(e.target.value); setP(null); }} placeholder="their-server.joinmc.link"
                className="w-full h-10 rounded-lg border border-[var(--field-border)] bg-surface px-2.5 text-sm font-mono outline-none focus-visible:ring-2 focus-visible:ring-focus" />
            </label>
            <Button type="submit" variant="secondary" isDisabled={!addr.trim() || busy}>{busy ? <Spinner size="sm" /> : 'Check'}</Button>
          </form>
          {p && (
            <div className="rounded-xl bg-default/60 px-3.5 py-3 text-sm flex gap-3 items-start">
              <Favicon p={p} size={40} />
              <div className="min-w-0 flex-1">
                {p.online
                  ? <><div className="font-medium truncate">{p.motd?.split('\n')[0] || p.address}</div><div className="text-muted">{p.players} of {p.max} playing · {p.version} · {p.ms} ms</div></>
                  : <><div className="font-medium">Not reachable right now</div><div className="text-muted">It may be off. You can still add it</div></>}
              </div>
            </div>
          )}
          {p && (
            <label className="block text-sm">
              <span className="block font-medium mb-1.5">Name it</span>
              <input value={name} maxLength={40} onChange={(e) => setName(e.target.value)}
                className="w-full h-10 rounded-lg border border-[var(--field-border)] bg-surface px-2.5 text-sm outline-none focus-visible:ring-2 focus-visible:ring-focus" />
            </label>
          )}
          {p && <p className="text-xs text-muted">Only people the owner added can join. {mine ? <>Send them your name: <span className="font-mono text-foreground">{mine}</span></> : 'Send them your Minecraft name'}</p>}
        </Modal.Body>
        <Modal.Footer>
          <Button variant="tertiary" onPress={onClose}>Cancel</Button>
          <Button variant="primary" isDisabled={!p} onPress={save}>Add</Button>
        </Modal.Footer>
      </Modal.Dialog></Modal.Container></Modal.Backdrop>
    </Modal>
  );
}
