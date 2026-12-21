/* Host for friends. Owner side: a switch, limits and a link in Machine → This PC, and request cards on Home.
   Friend side: "A friend's computer" in Where should it run? opens HelloAsk (paste the link, fill in, send),
   and Home shows the request until it's approved. Host: McManager.Host/FriendHost.cs. */
import { Button, Spinner, toast } from '@heroui/react';
import { useEffect, useRef, useState } from 'react';
import { invoke } from '@tauri-apps/api/core';
import { listen } from '@tauri-apps/api/event';
import { PixelIcon } from '../components/art';
import { CopyField, Panel, Sel, SettingRow, Toggle, cx } from '../components/ui';
import type { IconKind } from '../data/mock';
import { useNav } from '../lib/router';
import { Frame, ICONS, Title } from '../screens/hello';
import { MultiplayerStageMC } from '../screens/hello-scenes';
import { host, isReal, me as meStore, open, type Ask, type HostInfo, type HostRequest, type Hosting } from './api';
import { refreshNow } from './live';

/** Set while this PC has a request out, so an app with no servers yet stays on Home instead of the setup screens. */
export const asking = {
  get: () => { try { return localStorage.getItem('mcm-asking') === '1'; } catch { return false; } },
  set: (on: boolean) => { try { if (on) localStorage.setItem('mcm-asking', '1'); else localStorage.removeItem('mcm-asking'); } catch { /* ignore */ } },
};

/** A host link clicked in the browser opens McManager (mcmanager://host/...): go straight to the request form. */
export function useHostLinks() {
  useEffect(() => {
    if (!isReal) return;
    const take = () => invoke<string | null>('take_link').then((l) => { if (l) window.location.hash = `#/hello/ask?link=${encodeURIComponent(l)}`; }).catch(() => {});
    take();
    const off = listen('mcm-link', take);
    return () => { off.then((f) => f()).catch(() => {}); };
  }, []);
}

/** The web version of a host link: a page that opens McManager (or offers the download). The part after # never leaves the browser. */
export const WEB_LINK = 'https://robertskidmore.github.io/McManager/join/#';
export const webLink = (link: string) => WEB_LINK + link.replace(/^mcmanager:\/\/host\//, '');

export const SIZE_NAMES: Record<string, { t: string; d: string; gb: number }> = {
  few: { t: 'A few', d: '2–5 players', gb: 4 },
  some: { t: 'A group', d: '6–12 players', gb: 6 },
  lots: { t: 'Lots', d: '13+ players', gb: 10 },
};
const gb = (mb: number) => `${Math.round(mb / 1024)} GB`;
const err = (e: unknown) => String(e).replace(/^Error: /, '');
const ago = (iso: string) => { const m = Math.round((Date.now() - new Date(iso).getTime()) / 60000); return m < 1 ? 'just now' : m < 60 ? `${m} min ago` : m < 1440 ? `${Math.round(m / 60)} h ago` : new Date(iso).toLocaleDateString(undefined, { month: 'short', day: 'numeric' }); };

/** Polls the owner's hosting state (every 10 s while shown). */
function useHosting() {
  const [h, setH] = useState<Hosting | null>(null);
  useEffect(() => {
    if (!isReal) return;
    let live = true;
    const load = () => host.hosting().then((x) => live && setH(x)).catch(() => {});
    load(); const t = setInterval(load, 10000);
    return () => { live = false; clearInterval(t); };
  }, []);
  return [h, setH] as const;
}

/* ---------- Owner: Machine → This PC → Host for friends ---------- */

/** What friends see this PC as: "Jordan's PC" from the signed-in name. */
const shownName = () => { const m = meStore.get(); const n = m.msName?.split(' ')[0] || m.mcName; return n ? `${n}’s PC` : undefined; };

export function HostForFriends() {
  const [h, setH] = useHosting();
  if (!h) return null;
  const set = (b: Parameters<typeof host.setHosting>[0]) => host.setHosting(b).then(setH).catch((e) => toast.danger('Couldn’t save', { description: err(e) }));
  const totalGb = Math.floor(h.memory.totalMb / 1024);
  const reserve = [4, 6, 8, 10, 12, 16, 20, 24, 32, 48].filter((g) => g < totalGb);
  return (
    <Panel title="Host for friends" sub={h.enabled ? `Friends ask for a server here and see it as “${h.name}”. Nothing is made until you approve` : 'Friends ask for a server here. Nothing is made until you approve'}>
      <SettingRow title="Accept requests" desc={h.enabled ? undefined : 'Off: links you sent stop working'}><Toggle label="Accept requests" isSelected={h.enabled} onChange={(v) => set({ enabled: v, name: v ? shownName() : undefined })} /></SettingRow>
      {h.enabled && <>
        <SettingRow title="Biggest server a friend can ask for">
          <div className="w-44"><Sel label="Biggest server" ariaOnly value={h.maxSize} onChange={(v) => set({ maxSize: v })} items={Object.entries(SIZE_NAMES).map(([id, s]) => ({ id, label: `${s.t}, ${s.gb} GB`, text: `${s.t}, ${s.gb} GB` }))} /></div>
        </SettingRow>
        <SettingRow title="Servers per friend">
          <div className="w-44"><Sel label="Servers per friend" ariaOnly value={String(h.perFriend)} onChange={(v) => set({ perFriend: Number(v) })} items={[1, 2, 3, 5].map((n) => ({ id: String(n), label: String(n) }))} /></div>
        </SettingRow>
        <SettingRow title="Memory kept for your own servers" desc={`This PC has ${totalGb} GB. Friends' servers: ${gb(h.memory.friendsMb)}, room for ${gb(h.memory.roomMb)} more`}>
          <div className="w-44"><Sel label="Memory kept for you" ariaOnly value={String(Math.round(h.reserveMb / 1024))} onChange={(v) => set({ reserveMb: Number(v) * 1024 })}
            items={[...new Set([...reserve, Math.round(h.reserveMb / 1024)])].sort((a, b) => a - b).map((g) => ({ id: String(g), label: `${g} GB` }))} /></div>
        </SettingRow>
        <Anywhere h={h} onChange={() => host.hosting().then(setH)} />
        {h.link && <div className="pt-4">
          <div className="text-sm font-medium mb-1.5">Send this link to a friend</div>
          <CopyField value={webLink(h.link)} mono={false} />
          <div className="flex items-center justify-between gap-3 mt-2">
            <p className="text-xs text-muted">{h.public.state === 'ready' ? 'Works from anywhere.' : 'Works on your home network or Tailscale for now.'} Clicking it opens McManager, or offers the download. It only lets them ask. A new link stops the old one.</p>
            <Button size="sm" variant="secondary" onPress={() => host.newHostLink().then((x) => { setH(x); toast.success('New link made', { description: 'The old one stopped working' }); })}>New link</Button>
          </div>
        </div>}
        {h.friends.length > 0 && <div className="pt-5">
          <div className="text-sm font-medium mb-1">Friends' servers here</div>
          <ul className="divide-y divide-border">
            {h.friends.map((f) => (
              <li key={f.id} className="flex items-center gap-3 py-2.5"><PixelIcon kind={f.icon as IconKind} size={24} />
                <span className="flex-1 min-w-0 text-sm"><span className="font-medium">{f.name}</span> <span className="text-muted">· {f.ownerName}{f.hostedForName ? ` on ${f.hostedForName}` : ''}</span></span>
                <span className="text-xs text-muted">{gb(f.memoryMb)}</span></li>
            ))}
          </ul>
        </div>}
      </>}
    </Panel>
  );
}

/** Can friends outside the home reach this PC? One-time playit.gg approval, then automatic. */
function Anywhere({ h, onChange }: { h: Hosting; onChange: () => void }) {
  const p = h.public;
  const setup = () => host.hostingPublic().then((s) => { if (s.approveUrl) open(s.approveUrl); onChange(); }).catch((e) => toast.danger('Couldn’t start', { description: err(e) }));
  const dot = (c: string) => <span className="size-2 rounded-full shrink-0" style={{ background: c }} aria-hidden />;
  return (
    <SettingRow title="Friends anywhere can reach this PC"
      desc={p.state === 'ready' ? 'Through a free playit.gg address, encrypted. No setup on their side'
        : p.state === 'approve' ? 'Approve McManager in the playit.gg page that opened, then come back'
        : p.state === 'working' ? 'Making the address…'
        : p.state === 'error' ? p.error ?? 'Something went wrong'
        : 'Needs a free playit.gg account, approved once. Until then only friends on your network or Tailscale can ask'}>
      {p.state === 'ready' ? <span className="inline-flex items-center gap-2 text-sm">{dot('var(--success-fg)')}On</span>
        : p.state === 'working' ? <Spinner size="sm" />
        : p.state === 'approve' ? <Button size="sm" variant="secondary" onPress={() => p.approveUrl && open(p.approveUrl)}>Open page again</Button>
        : <Button size="sm" variant="primary" onPress={setup}>{p.state === 'error' ? 'Try again' : 'Set up'}</Button>}
    </SettingRow>
  );
}

/* ---------- Owner: Home → server requests ---------- */

export function HostRequests() {
  const [h, setH] = useHosting();
  const [busy, setBusy] = useState<string | null>(null);
  const [resize, setResize] = useState<string | null>(null);
  const [declining, setDeclining] = useState<string | null>(null);
  const [reason, setReason] = useState('');
  const { go } = useNav();
  const waiting = h?.requests.filter((r) => r.state === 'waiting') ?? [];
  if (!waiting.length) return null;
  const run = async (id: string, f: () => Promise<Hosting>, ok: string) => {
    setBusy(id);
    try { setH(await f()); toast.success(ok); refreshNow(); } catch (e) { toast.danger('That didn’t work', { description: err(e) }); }
    setBusy(null); setResize(null); setDeclining(null); setReason('');
  };
  return (
    <Panel className="mb-6" title={<span className="flex items-center gap-2"><span className="size-2 rounded-full" style={{ background: 'var(--warning-fg)' }} aria-hidden />{waiting.length === 1 ? '1 server request' : `${waiting.length} server requests`}</span>}
      action={<Button size="sm" variant="tertiary" onPress={() => go('/machines/this-pc')}>Settings</Button>} pad={false}>
      <ul className="divide-y divide-border">
        {waiting.map((r) => <RequestRow key={r.id} r={r} h={h!} busy={busy === r.id} resizing={resize === r.id} declining={declining === r.id} reason={reason}
          onReason={setReason} onResize={() => setResize(resize === r.id ? null : r.id)} onDeclineAsk={() => setDeclining(r.id)} onCancelDecline={() => setDeclining(null)}
          onApprove={(size) => run(r.id, () => host.approve(r.id, size), `Making ${r.name} for ${r.ownerName}`)}
          onDecline={() => run(r.id, () => host.decline(r.id, reason.trim() || undefined), 'Request declined')} />)}
      </ul>
    </Panel>
  );
}

function RequestRow({ r, h, busy, resizing, declining, reason, onReason, onResize, onDeclineAsk, onCancelDecline, onApprove, onDecline }: {
  r: HostRequest; h: Hosting; busy: boolean; resizing: boolean; declining: boolean; reason: string; onReason: (v: string) => void;
  onResize: () => void; onDeclineAsk: () => void; onCancelDecline: () => void; onApprove: (size?: string) => void; onDecline: () => void;
}) {
  const [size, setSize] = useState(r.size);
  const want = SIZE_NAMES[size]?.gb ?? 4;
  const total = h.memory.totalMb / 1024, mine = h.memory.mineMb / 1024, friends = h.memory.friendsMb / 1024;
  const left = total - mine - friends - want;
  const pct = (v: number) => `${Math.max(0, Math.min(100, (v / total) * 100))}%`;
  return (
    <li className="px-5 py-4">
      <div className="flex items-center gap-3">
        <PixelIcon kind={r.icon as IconKind} size={36} />
        <div className="min-w-0 flex-1"><div className="text-sm font-medium truncate">{r.name}</div><div className="text-xs text-muted">from {r.ownerName} · {r.fromName} · {ago(r.created)}</div></div>
      </div>
      <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-sm mt-3">
        <dt className="text-muted">Size</dt><dd>{SIZE_NAMES[size]?.t ?? size}, {want} GB{size !== r.size && <span className="text-muted"> (asked for {SIZE_NAMES[r.size]?.t.toLowerCase()})</span>}</dd>
        <dt className="text-muted">Version</dt><dd>{r.minecraft ?? 'Newest'}</dd>
        {r.message && <><dt className="text-muted">Message</dt><dd className="break-words">“{r.message}”</dd></>}
      </dl>
      <div className="mt-3 max-w-md">
        <div className="text-xs text-muted">Memory on this PC after this</div>
        <div className="h-2 rounded-full bg-default overflow-hidden flex my-1.5" role="img" aria-label={`Your servers ${Math.round(mine)} GB, friends ${Math.round(friends)} GB, this one ${want} GB, of ${Math.round(total)} GB`}>
          <i className="block bg-[var(--muted)]" style={{ width: pct(mine) }} /><i className="block bg-[var(--muted)] opacity-50" style={{ width: pct(friends) }} />
          <i className="block" style={{ width: pct(want), background: left < 0 ? 'var(--danger-fg)' : 'var(--accent)' }} />
        </div>
        <div className={cx('text-xs', left < 0 ? 'text-[var(--danger-fg)]' : 'text-muted')}>
          Your servers {Math.round(mine)} GB{friends > 0 ? ` · friends ${Math.round(friends)} GB` : ''} · this one {want} GB · {left < 0 ? `${Math.round(-left)} GB more than this PC has` : `${Math.round(left)} GB left`}
        </div>
      </div>
      {resizing && <div className="mt-3 flex flex-wrap gap-2" role="radiogroup" aria-label="Size">
        {Object.entries(SIZE_NAMES).map(([id, s]) => (
          <button key={id} type="button" role="radio" aria-checked={size === id} onClick={() => setSize(id)}
            className={cx('rounded-xl border px-3 py-2 text-left text-sm', size === id ? 'border-foreground bg-surface' : 'border-border hover:bg-default/40')}>
            <div className="font-medium">{s.t}</div><div className="text-xs text-muted">{s.gb} GB</div>
          </button>))}
      </div>}
      {declining ? (
        <div className="mt-3 flex flex-wrap items-center gap-2">
          <input value={reason} onChange={(e) => onReason(e.target.value)} maxLength={200} placeholder="Reason (optional, they see it)" aria-label="Reason"
            className="flex-1 min-w-48 h-9 rounded-lg border border-[var(--field-border)] bg-surface px-2.5 text-sm outline-none focus-visible:ring-2 focus-visible:ring-focus" />
          <Button size="sm" variant="tertiary" onPress={onCancelDecline}>Cancel</Button>
          <Button size="sm" variant="danger" isPending={busy} onPress={onDecline}>Decline</Button>
        </div>
      ) : (
        <div className="mt-3 flex flex-wrap justify-end gap-2">
          <Button size="sm" variant="danger-soft" isDisabled={busy} onPress={onDeclineAsk}>Decline…</Button>
          <Button size="sm" variant="secondary" isDisabled={busy} onPress={onResize}>{resizing ? 'Done' : 'Change size'}</Button>
          <Button size="sm" variant="primary" isPending={busy} onPress={() => onApprove(size !== r.size ? size : undefined)}>Approve</Button>
        </div>
      )}
    </li>
  );
}

/* ---------- Friend: Home → requests I sent ---------- */

export function MyAsks() {
  const [asks, setAsks] = useState<Ask[]>([]);
  const { go } = useNav();
  useEffect(() => {
    if (!isReal) return;
    let live = true;
    const load = () => host.asks().then((x) => { if (!live) return; asking.set(x.length > 0); setAsks((old) => { if (x.some((a) => a.state === 'approved' && a.ready && !old.find((o) => o.id === a.id)?.ready)) refreshNow(); return x; }); }).catch(() => {});
    load(); const t = setInterval(load, 10000);
    return () => { live = false; clearInterval(t); };
  }, []);
  const shown = asks.filter((a) => !(a.state === 'approved' && a.ready && Date.now() - new Date(a.created).getTime() > 7 * 86400000));
  if (!shown.length) return null;
  const cancel = (a: Ask) => host.cancelAsk(a.id).then(() => setAsks((l) => l.filter((x) => x.id !== a.id))).catch((e) => toast.danger('Couldn’t cancel', { description: err(e) }));
  return (
    <Panel className="mb-6" title="Servers you asked for" pad={false}>
      <ul className="divide-y divide-border">
        {shown.map((a) => (
          <li key={a.id} className="flex items-center gap-3 px-5 py-3">
            <PixelIcon kind={a.icon as IconKind} size={32} />
            <div className="min-w-0 flex-1">
              <div className="text-sm font-medium truncate">{a.name}</div>
              <div className="text-xs" style={{ color: a.state === 'approved' ? 'var(--success-fg)' : a.state === 'declined' ? 'var(--danger-fg)' : 'var(--warning-fg)' }}>
                {a.state === 'waiting' ? `Waiting for ${a.hostName} to approve${a.unreachable ? ' · can’t reach it right now' : ''}`
                  : a.state === 'declined' ? `Declined${a.reason ? `: “${a.reason}”` : ''}`
                  : a.ready ? `Running on ${a.hostName} · you own it` : `Approved · ${a.hostName} is setting it up`}
              </div>
            </div>
            {a.state === 'waiting' && <Button size="sm" variant="secondary" onPress={() => cancel(a)}>Cancel request</Button>}
            {a.state === 'declined' && <Button size="sm" variant="tertiary" onPress={() => cancel(a)}>Dismiss</Button>}
            {a.state === 'approved' && !a.ready && <Spinner size="sm" />}
            {a.state === 'approved' && a.ready && <>
              <Button size="sm" variant="secondary" onPress={() => go(`/s/${a.hostId}~${a.serverId}`)}>Open</Button>
              <Button size="sm" variant="tertiary" onPress={() => cancel(a)}>Hide</Button>
            </>}
          </li>
        ))}
      </ul>
    </Panel>
  );
}

/* ---------- Friend: Where should it run? → A friend's computer ---------- */

export function HelloAsk() {
  const { go, route } = useNav();
  const [link, setLink] = useState(route.q.get('link') ?? '');
  const [note, setNote] = useState('');
  const [info, setInfo] = useState<HostInfo | null>(null);
  const [looking, setLooking] = useState(false);
  const [problem, setProblem] = useState('');
  const [name, setName] = useState(route.q.get('name') ?? 'My server');
  const [icon, setIcon] = useState<IconKind>((route.q.get('icon') as IconKind) ?? 'grass');
  const [size, setSize] = useState(route.q.get('size') ?? 'few');
  const [mcName, setMcName] = useState(meStore.get().mcName ?? '');
  const [message, setMessage] = useState('');
  const [versions, setVersions] = useState<string[]>([]);
  const [mc, setMc] = useState('');
  const [sending, setSending] = useState(false);
  useEffect(() => { if (isReal) host.versions().then(setVersions).catch(() => {}); }, []);
  const field = 'w-full h-10 rounded-lg border border-[var(--field-border)] bg-surface px-2.5 text-sm outline-none focus-visible:ring-2 focus-visible:ring-focus';
  const look = async () => {
    setLooking(true); setProblem('');
    try {
      // First time on this PC: McManager's background service isn't installed yet (Windows asks once).
      const st = await host.status().catch(() => null);
      if (!st || !st.running || !st.tokenReadable || st.outdated) { setNote('Getting McManager ready on this PC…'); await host.install(); }
      setNote('Finding your friend’s computer…');
      const i = await host.lookHost(link.trim());
      setInfo(i);
      const ok = i.sizes.filter((s) => s.allowed);
      if (!ok.some((s) => s.id === size)) setSize(ok.at(-1)?.id ?? 'few');
      setNote('');
    } catch (e) { setProblem(err(e)); setNote(''); }
    setLooking(false);
  };
  // Opened from a clicked link: look it up right away.
  const auto = useRef(false);
  useEffect(() => { if (isReal && !auto.current && route.q.get('link')) { auto.current = true; void look(); } }, []);
  const send = async () => {
    setSending(true); setProblem('');
    try {
      await host.ask({ link: link.trim(), ownerName: mcName.trim(), name: name.trim(), icon, size, minecraft: mc || undefined, message: message.trim() || undefined });
      asking.set(true);
      toast.success(`Request sent to ${info!.name}`, { description: 'You’ll see it on Home. It shows up as your server once they approve' });
      go('/home');
    } catch (e) { setProblem(err(e)); }
    setSending(false);
  };
  const max = size === 'few' ? 5 : size === 'some' ? 12 : 20;
  const okName = /^[A-Za-z0-9_]{3,16}$/.test(mcName.trim());
  return (
    <Frame back={`/hello/server?name=${encodeURIComponent(name)}&icon=${icon}&size=${size}`} stage={<MultiplayerStageMC name={name} icon={icon} max={max} />}>
      {!info ? <>
        <Title sub="Your friend finds it in McManager: Machines → This PC → Host for friends">Paste your friend’s host link</Title>
        <div className="space-y-3">
          <label htmlFor="hlink" className="sr-only">Host link</label>
          <input id="hlink" value={link} onChange={(e) => { setLink(e.target.value); setProblem(''); }} placeholder="Paste the link here" autoFocus
            className="w-full h-12 rounded-xl border border-[var(--field-border)] bg-surface px-3 font-mono text-sm outline-none focus-visible:ring-2 focus-visible:ring-focus" />
          {problem && <p className="text-sm text-[var(--danger-fg)]" role="alert">{problem}</p>}
          {note && <p className="text-sm text-muted">{note}</p>}
          <p className="text-xs text-muted">Their computer needs to be on. Nothing to set up on yours.</p>
        </div>
        <div className="mt-8"><Button variant="primary" size="lg" isDisabled={!link.trim()} isPending={looking} onPress={look}>Next</Button></div>
      </> : <>
        <Title sub={<>{info.name} · online</>}>Ask {info.name} for a server</Title>
        <div className="space-y-5">
          <label className="block text-sm"><span className="block font-medium mb-1.5">Server name</span>
            <input className={field} value={name} maxLength={32} onChange={(e) => setName(e.target.value)} /></label>
          <div>
            <div className="text-sm font-medium mb-2" id="aicon-l">Icon</div>
            <div className="flex gap-2" role="radiogroup" aria-labelledby="aicon-l">
              {ICONS.map((k) => (
                <button key={k} type="button" role="radio" aria-checked={icon === k} aria-label={k} onClick={() => setIcon(k)}
                  className={cx('rounded-xl p-1 outline-none focus-visible:ring-2 focus-visible:ring-focus', icon === k ? 'ring-2 ring-foreground' : 'ring-1 ring-transparent hover:ring-border')}>
                  <PixelIcon kind={k} size={36} />
                </button>))}
            </div>
          </div>
          <div>
            <div className="text-sm font-medium mb-2" id="asize-l">Size</div>
            <div className="grid grid-cols-3 gap-2" role="radiogroup" aria-labelledby="asize-l">
              {info.sizes.map((s) => (
                <button key={s.id} type="button" role="radio" aria-checked={size === s.id} disabled={!s.allowed} onClick={() => setSize(s.id)}
                  className={cx('rounded-xl border px-3 py-2.5 text-left transition-colors outline-none focus-visible:ring-2 focus-visible:ring-focus disabled:opacity-40', size === s.id ? 'border-foreground bg-surface' : 'border-border hover:bg-default/40')}>
                  <div className="text-sm font-medium">{SIZE_NAMES[s.id]?.t ?? s.id}</div>
                  <div className="text-xs text-muted">{s.allowed ? `${SIZE_NAMES[s.id]?.d} · ${Math.round(s.mb / 1024)} GB` : `Over ${info.name}'s limit`}</div>
                </button>))}
            </div>
          </div>
          <div className="grid grid-cols-2 gap-3">
            <label className="text-sm"><span className="block font-medium mb-1.5">Minecraft version</span>
              <select className={field} value={mc} onChange={(e) => setMc(e.target.value)}>
                <option value="">Latest{versions[0] ? ` (${versions[0]})` : ''}</option>
                {versions.slice(1).map((v) => <option key={v} value={v}>{v}</option>)}
              </select></label>
            <label className="text-sm"><span className="block font-medium mb-1.5">Your Minecraft name</span>
              <input className={field} value={mcName} maxLength={16} onChange={(e) => setMcName(e.target.value)} /></label>
          </div>
          <label className="block text-sm"><span className="block font-medium mb-1.5">Message to {info.name} <span className="text-muted font-normal">(optional)</span></span>
            <input className={field} value={message} maxLength={300} onChange={(e) => setMessage(e.target.value)} placeholder="Who it's for, what you'll play" /></label>
          {problem && <p className="text-sm text-[var(--danger-fg)]" role="alert">{problem}</p>}
        </div>
        <div className="mt-8 flex items-center gap-3">
          <Button variant="primary" size="lg" isPending={sending} isDisabled={name.trim().length < 3 || !okName} onPress={send}>Send request</Button>
        </div>
      </>}
    </Frame>
  );
}
