/* The real versions of Building, Live and the server page (desktop app only). */
import { Alert, Button, Card, Chip, Description, FieldError, Form, InputGroup, Label, Spinner, TextField, toast } from '@heroui/react';
import { Check, Copy, ExternalLink, Play, Plus, RotateCw, Square, X } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { Face, Head, Logo, PixelIcon } from '../components/art';
import { cx } from '../components/ui';
import type { IconKind } from '../data/mock';
import { useNav } from '../lib/router';
import { host, me as meStore, open, type Job, type JobStep, type ServerSummary } from '../real/api';
import { startLive } from '../real/live';
import { LiveStage3D } from './hello-scenes';
import { Frame, Nameplate, TIPS, Title, World } from './hello';

const msg = (e: unknown) => String(e).replace(/^Error: /, '');

/* ---------- Building ---------- */

const PLACEHOLDER: JobStep[] = [
  { key: 'install', label: 'Setting up McManager on this PC', state: 'todo', progress: 0 },
  { key: 'check', label: 'Checking this PC', state: 'todo', progress: 0 },
  { key: 'java', label: 'Getting Java', state: 'todo', progress: 0 },
  { key: 'minecraft', label: 'Downloading Minecraft', state: 'todo', progress: 0 },
  { key: 'world', label: 'Making your world', state: 'todo', progress: 0 },
  { key: 'connect', label: 'Opening it to friends', state: 'todo', progress: 0 },
];

export function RealBuild() {
  const { go, route } = useNav();
  const name = route.q.get('name') ?? 'My server';
  const icon = route.q.get('icon') ?? 'grass';
  const size = route.q.get('size') ?? 'few';
  const on = route.q.get('on');
  const from = route.q.get('from');
  const [install, setInstall] = useState<JobStep>(PLACEHOLDER[0]);
  const [job, setJob] = useState<Job | null>(null);
  const [fatal, setFatal] = useState<string | null>(null);
  const [approving, setApproving] = useState(false);
  const [tip, setTip] = useState(0);
  const [attempt, setAttempt] = useState(0);
  const started = useRef<number>(-1);
  const mounted = useRef(true);
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; }; }, []);

  // 1) make sure the background service runs, 2) start the job, 3) poll it.
  useEffect(() => {
    if (started.current === attempt) return;
    started.current = attempt;
    (async () => {
      setFatal(null); setJob(null);
      try {
        const saved = sessionStorage.getItem('mcm-job');
        let jobId = attempt === 0 && saved ? saved : null;
        if (!jobId) {
          setInstall({ ...PLACEHOLDER[0], state: 'now' });
          const st = await host.status();
          if (!st.running || !st.tokenReadable || st.outdated) await host.install();
          setInstall({ ...PLACEHOLDER[0], state: 'done', progress: 1, detail: 'Runs in the background' });
          const owner = meStore.get().mcName ?? '';
          const q = route.q;
          const r = from
            ? await host.importFrom({ path: from, name, icon, ownerName: owner, skipConnect: false }, on)
            : await host.create({
              name, icon, size, ownerName: owner,
              minecraft: q.get('mc') || undefined, seed: q.get('seed') || undefined, gameMode: q.get('mode') || undefined,
              difficulty: q.get('diff') || undefined, hardcore: q.get('hc') === '1', speedMods: q.get('speed') !== '0',
            }, on);
          jobId = r.jobId;
          sessionStorage.setItem('mcm-job', jobId);
        } else setInstall({ ...PLACEHOLDER[0], state: 'done', progress: 1, detail: 'Runs in the background' });
        while (mounted.current) {
          const j = await host.job(jobId);
          if (!mounted.current) return;
          setJob(j);
          if (j.state === 'done') {
            sessionStorage.removeItem('mcm-job');
            setTimeout(() => go(`/hello/live?server=${j.serverId}`), 900);
            return;
          }
          if (j.state === 'error') { sessionStorage.removeItem('mcm-job'); return; }
          await new Promise((r) => setTimeout(r, 700));
        }
      } catch (e) {
        if (mounted.current) { setInstall((s) => (s.state === 'now' ? { ...s, state: 'error', detail: msg(e) } : s)); setFatal(msg(e)); }
      }
    })();
  }, [attempt]);
  useEffect(() => { const t = setInterval(() => setTip((x) => (x + 1) % TIPS.length), 4500); return () => clearInterval(t); }, []);

  const steps = [install, ...(job?.steps ?? PLACEHOLDER.slice(1))];
  const world = steps.find((s) => s.key === 'world')!;
  const reveal = world.state === 'done' ? 1 : world.state === 'now' ? 0.06 + world.progress * 0.94 : 0;
  const doneCount = steps.reduce((a, s) => a + (s.state === 'done' || s.state === 'skipped' ? 1 : s.state === 'now' ? s.progress : 0), 0);
  const overall = Math.round((doneCount / steps.length) * 100);
  const failed = fatal ?? (job?.state === 'error' ? job.error ?? 'Something went wrong' : null);
  const connect = steps.find((s) => s.key === 'connect')!;

  return (
    <Frame step={2} stage={
      <World seed={23} reveal={reveal}>
        {reveal === 0 && <div className="absolute inset-0 grid place-items-center text-white/50 text-sm font-mono">Your world appears here</div>}
        {reveal > 0 && <div className="absolute left-1/2 top-1/2 -translate-x-1/2 -translate-y-full flex flex-col items-center gap-1 pb-1"><Nameplate name="Spawn" /><span className="size-3 rounded-full bg-white ring-4 ring-white/30" /></div>}
      </World>
    }>
      <Title sub={<span className="tabular-nums">{failed ? 'Stopped' : job?.state === 'done' ? 'Done' : `${overall}%`}</span>}>{from ? 'Bringing in' : 'Building'} {name}</Title>
      <ol className="space-y-1">
        {steps.map((s) => (
          <li key={s.key}>
            <div className={cx('flex items-center gap-3 min-h-11 py-2 px-3 rounded-xl transition-colors', (s.state === 'now' || s.state === 'needs-user') && 'bg-default/60')}>
              <span className="size-5 grid place-items-center shrink-0">
                {s.state === 'done' ? <span className="size-5 rounded-full bg-accent text-accent-foreground grid place-items-center hello-pop"><Check className="size-3" strokeWidth={3} /></span>
                  : s.state === 'now' || s.state === 'needs-user' ? <Spinner size="sm" />
                  : s.state === 'error' ? <span className="size-5 rounded-full bg-danger text-white grid place-items-center"><X className="size-3" strokeWidth={3} /></span>
                  : s.state === 'skipped' ? <span className="size-5 rounded-full bg-default grid place-items-center text-muted"><Check className="size-3" /></span>
                  : <span className="size-2 rounded-full bg-border" />}
              </span>
              <span className={cx('text-[15px] flex-1', s.state === 'todo' && 'text-muted')}>{s.label}</span>
              {(s.state === 'done' || s.state === 'skipped') && s.detail && <span className="text-xs text-muted text-right max-w-[55%]">{s.detail}</span>}
              {s.state === 'now' && s.progress > 0 && <span className="text-xs text-muted tabular-nums">{Math.round(s.progress * 100)}%</span>}
              {s.state === 'now' && !s.progress && s.detail && <span className="text-xs text-muted">{s.detail}</span>}
            </div>
          </li>
        ))}
      </ol>

      {connect.state === 'needs-user' && connect.url && job && (
        <Card className="mt-4 hello-in">
          <Card.Header>
            <Card.Title>One click needed</Card.Title>
            <Card.Description>playit.gg gives your server a free address friends can reach. Approve it in your browser</Card.Description>
          </Card.Header>
          <Card.Footer className="gap-2">
            {approving
              ? <span className="inline-flex items-center gap-2 text-sm"><Spinner size="sm" /> {connect.detail ?? 'Waiting for your browser'}</span>
              : <Button variant="primary" onPress={() => { setApproving(true); open(connect.url!); }}>Approve in browser <ExternalLink className="size-3.5" /></Button>}
            <Button variant="ghost" onPress={() => host.lanOnly(job.id)}>Only my Wi-Fi for now</Button>
          </Card.Footer>
        </Card>
      )}

      {failed && (
        <Alert status="danger" className="mt-6">
          <Alert.Indicator />
          <Alert.Content>
            <Alert.Title>That didn’t work</Alert.Title>
            <Alert.Description>{failed}</Alert.Description>
          </Alert.Content>
          <Button size="sm" variant="secondary" onPress={() => setAttempt((a) => a + 1)}>Try again</Button>
        </Alert>
      )}
      {!failed && <p className="text-sm text-muted mt-8 min-h-[20px]" aria-live="polite"><span key={tip} className="hello-in inline-block">{TIPS[tip]}</span></p>}
    </Frame>
  );
}

/* ---------- Who can join (shared by Live and the server page) ---------- */

function useServer(id: string | null, every = 3000) {
  const [s, setS] = useState<ServerSummary | null>(null);
  const [err, setErr] = useState<string | null>(null);
  useEffect(() => {
    if (!id) return;
    let alive = true;
    const tick = () => host.server(id).then((x) => { if (alive) { setS(x); setErr(null); } }).catch((e) => alive && setErr(msg(e)));
    tick();
    const t = setInterval(tick, every);
    return () => { alive = false; clearInterval(t); };
  }, [id, every]);
  return { s, err, refresh: () => id && host.server(id).then(setS) };
}

function WhoCanJoin({ id, running, onChange }: { id: string; running: boolean; onChange?: (names: string[]) => void }) {
  const [names, setNames] = useState<string[]>([]);
  const [draft, setDraft] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const meName = meStore.get().mcName ?? '';
  const load = () => host.whitelist(id).then((n) => { setNames(n); onChange?.(n); }).catch(() => {});
  useEffect(() => { load(); }, [id]);
  const add = async () => {
    const n = draft.trim();
    if (!n) return;
    setBusy(true); setErr(null);
    try { await host.allow(id, n); setDraft(''); toast.success(`${n} can join now`); setTimeout(load, 600); }
    catch (e) { setErr(msg(e)); }
    finally { setBusy(false); }
  };
  const remove = async (n: string) => { try { await host.disallow(id, n); setTimeout(load, 600); } catch (e) { toast.danger(msg(e)); } };
  const others = names.filter((n) => n.toLowerCase() !== meName.toLowerCase());
  return (
    <div>
      <Form className="flex items-start gap-2" onSubmit={(e) => { e.preventDefault(); add(); }}>
        <TextField className="flex-1" value={draft} onChange={setDraft} isInvalid={!!err} isDisabled={!running} autoComplete="off">
          <Label>Who can join?</Label>
          <InputGroup>
            <InputGroup.Input placeholder="A friend’s Minecraft name" spellCheck={false} className="font-mono" />
          </InputGroup>
          {err ? <FieldError>{err}</FieldError> : <Description>{running ? 'Only people on this list can join' : 'Start the server to change this list'}</Description>}
        </TextField>
        <Button type="submit" variant="secondary" className="mt-[26px]" isDisabled={!draft.trim() || !running} isPending={busy}><Plus className="size-4" /> Add</Button>
      </Form>
      <div className="mt-3 flex flex-wrap gap-2">
        <Chip variant="secondary" size="lg" className="pl-1"><Face src={meStore.get().face} name={meName || 'you'} color="#f7a400" size={22} className="!rounded-[4px]" /> You</Chip>
        {others.map((f) => (
          <Chip key={f} variant="secondary" size="lg" className="pl-1 hello-pop">
            <Head name={f} size={22} className="!rounded-[4px]" /> <span className="font-mono text-[13px]">{f}</span>
            <button type="button" aria-label={`Remove ${f}`} className="size-5 grid place-items-center rounded-full hover:bg-background" onClick={() => remove(f)}><X className="size-3" /></button>
          </Chip>
        ))}
      </div>
    </div>
  );
}

function AddressBox({ s }: { s: ServerSummary }) {
  const addr = s.address ?? s.lanAddress;
  return (
    <div>
      <div className="flex items-center gap-2 h-14 pl-4 pr-2 rounded-xl border border-border bg-surface">
        <span className="font-mono text-[17px] flex-1 truncate select-all">{addr}</span>
        <Button variant="secondary" onPress={() => { navigator.clipboard.writeText(addr); toast.success('Address copied'); }}><Copy className="size-4" /> Copy</Button>
      </div>
      {!s.address && <p className="text-xs text-muted mt-2">This address works for people on your Wi-Fi. A public address needs one playit.gg approval</p>}
    </div>
  );
}

/* ---------- Live ---------- */

export function RealLive() {
  const { go, route } = useNav();
  const id = route.q.get('server');
  const { s, err } = useServer(id);
  const [friends, setFriends] = useState<string[]>([]);
  const meName = meStore.get().mcName ?? 'You';
  if (!s) return <Frame stage={<div className="absolute inset-0 bg-[#0d1430]" />}><Title>{err ?? 'Loading'}</Title></Frame>;
  const others = friends.filter((n) => n.toLowerCase() !== meName.toLowerCase());
  return (
    <Frame stage={<LiveStage3D name={s.name} icon={s.icon as IconKind} you={meName} friends={others} />}>
      <Title sub="Friends type this address in Minecraft → Multiplayer → Add Server">{s.name} is live</Title>
      <AddressBox s={s} />
      <div className="mt-8"><WhoCanJoin id={s.id} running={s.state === 'running'} onChange={setFriends} /></div>
      <div className="flex flex-wrap gap-2 mt-10">
        <Button variant="primary" size="lg" onPress={() => go(`/s/${s.id}/overview`)}>Open my server</Button>
        <Button variant="secondary" size="lg" onPress={() => { navigator.clipboard.writeText(`Join ${s.name} in Minecraft: Multiplayer → Add Server → ${s.address ?? s.lanAddress}`); toast.success('Message copied'); }}>Copy message for friends</Button>
      </div>
    </Frame>
  );
}

/* ---------- Server page (first real screen after setup) ---------- */

const STATE_LABEL: Record<ServerSummary['state'], string> = { running: 'Running', starting: 'Starting', stopping: 'Stopping', stopped: 'Stopped', crashed: 'Crashed' };

export function RealServer() {
  const { go, route } = useNav();
  const [list, setList] = useState<ServerSummary[] | null>(null);
  const id = route.q.get('id') ?? list?.[0]?.id ?? null;
  const { s, err } = useServer(id, 2000);
  const [log, setLog] = useState<string[]>([]);
  const [busy, setBusy] = useState<string | null>(null);
  useEffect(() => { host.servers().then(setList).catch(() => setList([])); }, []);
  useEffect(() => {
    if (!id) return;
    let alive = true;
    const t = setInterval(() => host.console(id, 60).then((l) => alive && setLog(l)).catch(() => {}), 2000);
    host.console(id, 60).then(setLog).catch(() => {});
    return () => { alive = false; clearInterval(t); };
  }, [id]);
  const act = async (a: 'start' | 'stop' | 'restart') => { setBusy(a); try { await host.action(id!, a); } catch (e) { toast.danger(msg(e)); } finally { setBusy(null); } };

  return (
    <div className="min-h-full bg-background">
      <header className="flex items-center justify-between h-16 px-6 border-b border-border">
        <div className="flex items-center gap-2.5"><Logo size={26} /><span className="text-[15px] font-semibold tracking-tight">McManager</span></div>
        <div className="flex items-center gap-2">
          <Button variant="ghost" size="sm" onPress={() => go('/hello/server')}><Plus className="size-4" /> New server</Button>
          <Button variant="ghost" size="sm" onPress={() => go('/home')}>Preview other screens</Button>
        </div>
      </header>
      {!s ? (
        <div className="p-10 text-muted">{err ?? (list && list.length === 0 ? 'No servers on this PC yet' : 'Loading')}</div>
      ) : (
        <main className="mx-auto max-w-[1100px] px-6 py-8 grid gap-6 lg:grid-cols-[minmax(0,1fr)_360px]">
          <section className="flex flex-col gap-6 min-w-0">
            <div className="flex items-center gap-4">
              <PixelIcon kind={s.icon as IconKind} size={56} />
              <div className="flex-1 min-w-0">
                <h1 className="text-2xl font-semibold tracking-tight truncate">{s.name}</h1>
                <div className="text-sm text-muted">Minecraft {s.minecraft} · Fabric · {Math.round(s.memoryMb / 1024)} GB memory</div>
              </div>
              <Chip color={s.state === 'running' ? 'success' : s.state === 'crashed' ? 'danger' : 'default'} variant="soft">
                <span className={cx('size-1.5 rounded-full', s.state === 'running' ? 'bg-success' : s.state === 'crashed' ? 'bg-danger' : 'bg-muted')} />{STATE_LABEL[s.state]}
              </Chip>
            </div>
            <AddressBox s={s} />
            <div className="flex flex-wrap gap-2">
              {s.state === 'stopped' || s.state === 'crashed'
                ? <Button variant="primary" onPress={() => act('start')} isPending={busy === 'start'}><Play className="size-4" /> Start</Button>
                : <>
                  <Button variant="secondary" onPress={() => act('restart')} isPending={busy === 'restart'} isDisabled={s.state !== 'running'}><RotateCw className="size-4" /> Restart</Button>
                  <Button variant="secondary" onPress={() => act('stop')} isPending={busy === 'stop'}><Square className="size-4" /> Stop</Button>
                </>}
            </div>
            <Card>
              <Card.Header><Card.Title>Server log</Card.Title><Card.Description>Last 60 lines</Card.Description></Card.Header>
              <Card.Content>
                <LogBox lines={log} />
              </Card.Content>
            </Card>
          </section>
          <aside className="flex flex-col gap-6">
            <Card>
              <Card.Header><Card.Title>Online now</Card.Title><Card.Description className="tabular-nums">{s.online.length} of {s.maxPlayers}</Card.Description></Card.Header>
              <Card.Content>
                {s.online.length === 0 ? <p className="text-sm text-muted">Nobody is playing</p> : (
                  <ul className="flex flex-col gap-2">{s.online.map((n) => <li key={n} className="flex items-center gap-2 text-sm"><Head name={n} size={22} /> <span className="font-mono">{n}</span></li>)}</ul>
                )}
              </Card.Content>
            </Card>
            <Card><Card.Content><WhoCanJoin id={s.id} running={s.state === 'running'} /></Card.Content></Card>
          </aside>
        </main>
      )}
    </div>
  );
}

/** Start page of the desktop app: onboarding first time, the server page after. */
export function RealBoot() {
  const { go } = useNav();
  const [note, setNote] = useState('');
  useEffect(() => {
    (async () => {
      try {
        const st = await host.status();
        // A newer app brings a newer background service: swap it in (one Windows permission prompt).
        if (st.running && st.outdated) { setNote('Updating McManager…'); await host.install().catch(() => {}); setNote(''); }
        if (st.running && st.tokenReadable) {
          let ready = (await host.servers()).find((x) => x.ready);
          if (!ready) for (const m of (await host.machines().catch(() => [])).filter((m) => m.online)) { ready = (await host.serversOn(m.id).catch(() => [])).find((x) => x.ready); if (ready) break; }
          if (location.hash.startsWith('#/hello/ask')) { await startLive(); return; } // opened by a friend's host link
          if (ready) { await startLive(); go(`/s/${ready.id}/overview`); return; }
        }
      } catch { /* not installed yet */ }
      if (location.hash.startsWith('#/hello/ask')) return;
      go(meStore.get().mcName ? '/hello/server' : '/hello');
    })();
  }, []);
  return <div className="h-full grid place-items-center"><div className="flex flex-col items-center gap-3"><Spinner />{note && <p className="text-sm text-muted">{note}</p>}</div></div>;
}

/** Log view that stays pinned to the newest line unless the user scrolled up to read. */
function LogBox({ lines }: { lines: string[] }) {
  const ref = useRef<HTMLPreElement>(null);
  const pinned = useRef(true);
  useEffect(() => {
    const el = ref.current;
    if (el && pinned.current) el.scrollTop = el.scrollHeight;
  }, [lines]);
  return (
    <pre ref={ref} onScroll={(e) => { const el = e.currentTarget; pinned.current = el.scrollHeight - el.scrollTop - el.clientHeight < 24; }}
      className="font-mono text-[12px] leading-relaxed max-h-[320px] overflow-auto whitespace-pre-wrap text-muted">{lines.join('\n') || 'Nothing yet'}</pre>
  );
}
