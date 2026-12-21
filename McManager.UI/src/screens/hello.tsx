/* New onboarding ("hello" flow): Welcome → You → Your server → Building → Live.
   One idea runs through it: the stage on the right shows your server coming to life. */
import { Alert, Button, Card, Chip, Description, FieldError, Form, InputGroup, Label, Spinner, Tabs, TextField, toast } from '@heroui/react';
import { ArrowRight, Check, ChevronLeft, Copy, ExternalLink, Loader2, Plus, X } from 'lucide-react';
import type { CSSProperties, ReactNode } from 'react';
import { useEffect, useMemo, useRef, useState } from 'react';
import { Face, Head, Logo, MapView, PixelIcon } from '../components/art';
import { cx } from '../components/ui';
import { servers, type IconKind } from '../data/mock';
import { useNav } from '../lib/router';
import { faceFromSkin, host, isReal, mcProfile, me as meStore, msConfigured, msSignIn, type Machine, type PairStatus, type SshJob } from '../real/api';
import { LiveStage3D, MultiplayerStageMC, PlayerStage3D, WelcomeStage3D } from './hello-scenes';
import { RealBuild, RealLive } from './hello-real';
import { refreshNow } from '../real/live';

export const ICONS: IconKind[] = ['grass', 'island', 'snow', 'stone', 'nether', 'creative'];
const SIZES = [
  { k: 'few', t: 'A few', d: '2–5', mem: 4 },
  { k: 'some', t: 'A group', d: '6–12', mem: 6 },
  { k: 'lots', t: 'Lots', d: '13+', mem: 10 },
] as const;

function MsLogo() {
  return <svg viewBox="0 0 21 21" width="16" height="16" aria-hidden><rect width="10" height="10" fill="#f25022" /><rect x="11" width="10" height="10" fill="#7fba00" /><rect y="11" width="10" height="10" fill="#00a4ef" /><rect x="11" y="11" width="10" height="10" fill="#ffb900" /></svg>;
}

/* ---------- Frame: content column + stage ---------- */

const STEPS = ['You', 'Your server', 'Go live'];

export function Frame({ step, back, stage, children }: { step?: number; back?: string; stage: ReactNode; children: ReactNode }) {
  const { go } = useNav();
  return (
    <div className="min-h-full bg-background grid lg:grid-cols-[minmax(0,1fr)_minmax(0,1.1fr)]">
      <div className="flex flex-col px-6 sm:px-10 xl:px-16 py-6 min-h-full order-2 lg:order-1">
        <header className="flex items-center justify-between h-10">
          <div className="flex items-center gap-2.5"><Logo size={26} /><span className="text-[15px] font-semibold tracking-tight">McManager</span></div>
          {step !== undefined && (
            <ol className="flex items-center gap-1.5 text-xs" aria-label={`Step ${step + 1} of 3`}>
              {STEPS.map((s, i) => (
                <li key={s} className={cx('flex items-center gap-1.5 h-7 px-2.5 rounded-full', i === step ? 'bg-default text-foreground font-medium' : 'text-muted')}>
                  <span className={cx('size-4 rounded-full grid place-items-center text-[10px] tabular-nums', i < step ? 'bg-accent text-accent-foreground' : i === step ? 'bg-foreground text-background' : 'ring-1 ring-border')}>
                    {i < step ? <Check className="size-2.5" strokeWidth={3} /> : i + 1}
                  </span>
                  <span className="hidden sm:inline">{s}</span>
                </li>
              ))}
            </ol>
          )}
        </header>
        <div className="flex-1 flex flex-col justify-center w-full max-w-[460px] mx-auto lg:mx-0 lg:ml-[max(0px,calc(100%-560px))] py-10">
          {back && <button type="button" onClick={() => go(back)} className="self-start inline-flex items-center text-sm text-muted hover:text-foreground mb-8 gap-1 transition-colors"><ChevronLeft className="size-4" aria-hidden />Back</button>}
          <div key={step} className="hello-in">{children}</div>
        </div>
      </div>
      <div className="relative order-1 lg:order-2 h-[260px] sm:h-[320px] lg:h-auto lg:min-h-full overflow-hidden bg-[#1d2a1f]">{stage}</div>
    </div>
  );
}

export function Title({ children, sub }: { children: ReactNode; sub?: ReactNode }) {
  return <div className="mb-8"><h1 className="text-[32px] leading-[1.1] font-semibold tracking-tight text-balance">{children}</h1>{sub && <p className="text-[15px] text-muted mt-3">{sub}</p>}</div>;
}

/* ---------- Stage pieces ---------- */

/** The world map, generating from spawn (Building only). */
export function World({ reveal = 1, seed = 11, children }: { reveal?: number; seed?: number; children?: ReactNode }) {
  const W = 112, H = 84, cx0 = 56, cy0 = 42, max = Math.hypot(cx0, cy0);
  const overlay = reveal >= 1 ? undefined : (x: number, y: number) => {
    // chunks of 4×4 tiles, generated in rings from spawn
    const gx = Math.floor(x / 4) * 4 + 2, gy = Math.floor(y / 4) * 4 + 2;
    return Math.hypot(gx - cx0, gy - cy0) / max > reveal ? 'undrawn' as const : null;
  };
  return (
    <div className="absolute inset-0">
      <div className="absolute inset-0">
        <MapView w={W} h={H} seed={seed} overlay={overlay} undrawn="#1d2a1f" grid={reveal < 1} ariaLabel="Your world" />
      </div>
      {children}
    </div>
  );
}

/** Minecraft-style nameplate. */
export function Nameplate({ name }: { name: string }) {
  return <div className="px-2 py-0.5 rounded-sm bg-black/60 text-white text-[13px] font-medium tracking-wide font-mono">{name || ' '}</div>;
}

/* ---------- O1 Welcome ---------- */

export function HelloWelcome() {
  const { go } = useNav();
  return (
    <Frame stage={<WelcomeStage3D />}>
      <Title sub="Play with friends. No router settings, no commands.">Your own Minecraft server, ready in a few minutes</Title>
      <div className="flex flex-col sm:flex-row gap-2">
        <Button variant="primary" size="lg" onPress={() => go('/hello/you?next=server')}>Start a server <ArrowRight className="size-4" /></Button>
        <Button variant="secondary" size="lg" onPress={() => go('/hello/you?next=join')}>Join a friend</Button>
      </div>
      {isReal
        ? <p className="text-sm text-muted mt-6">Setting up a computer to run servers for another PC? <button type="button" onClick={() => go('/hello/host')} className="text-foreground underline underline-offset-4 decoration-border hover:decoration-foreground">Show a pairing code</button></p>
        : <p className="text-sm text-muted mt-6">Already run a server? <button type="button" onClick={() => go('/import')} className="text-foreground underline underline-offset-4 decoration-border hover:decoration-foreground">Bring it in</button></p>}
    </Frame>
  );
}

/* ---------- O2 You (sign in + Minecraft name) ---------- */

type SignIn = 'idle' | 'waiting' | 'done' | 'off';
type Found = 'none' | 'looking' | 'yes' | 'no' | 'error';

export function HelloYou() {
  const { go, route } = useNav();
  const next = route.q.get('next') ?? 'server';
  const saved = isReal ? meStore.get() : {};
  const [sign, setSign] = useState<SignIn>(isReal ? (saved.email ? 'done' : 'idle') : ((route.q.get('s') as SignIn) ?? 'idle'));
  const [email, setEmail] = useState(isReal ? saved.email ?? '' : 'jordan@example.com');
  const [signErr, setSignErr] = useState<string | null>(null);
  const [name, setName] = useState(isReal ? saved.mcName ?? '' : route.q.get('name') ?? (sign === 'done' ? 'Jordan_Builds' : ''));
  const [found, setFound] = useState<Found>(name ? 'yes' : 'none');
  const [face, setFace] = useState<string | undefined>(isReal ? saved.face : undefined);
  const [skin, setSkin] = useState<{ src?: string; slim?: boolean }>(isReal ? { src: saved.skin, slim: saved.slim } : {});
  const [exact, setExact] = useState(name);
  const first = useRef(true);

  // Microsoft sign-in isn't registered yet: let the person carry on (says so plainly).
  useEffect(() => { if (isReal) msConfigured().then((ok) => { if (!ok && sign === 'idle') setSign('off'); }); }, []);

  // Mock: pretend the browser came back.
  useEffect(() => {
    if (isReal || sign !== 'waiting') return;
    const t = setTimeout(() => setSign('done'), 1600);
    return () => clearTimeout(t);
  }, [sign]);

  // Look the name up as the person types (real: Mojang; mock: shape check).
  useEffect(() => {
    if (first.current) { first.current = false; if (found === 'yes') return; }
    if (name && name === exact && found === 'yes') return;
    if (!name) { setFound('none'); setFace(undefined); setSkin({}); return; }
    if (!/^[A-Za-z0-9_]{3,16}$/.test(name) && !(!isReal && name.startsWith('.'))) { setFound('no'); return; }
    setFound('looking');
    let live = true;
    const t = setTimeout(async () => {
      if (!isReal) { if (live) { setFound('yes'); setExact(name); } return; }
      try {
        const p = await mcProfile(name);
        const f = p.skin ? await faceFromSkin(p.skin).catch(() => undefined) : undefined;
        if (!live) return;
        setExact(p.name); setFace(f); setSkin({ src: p.skin ?? undefined, slim: p.slim }); setFound('yes');
        meStore.set({ ...meStore.get(), mcName: p.name, uuid: p.id, face: f, skin: p.skin ?? undefined, slim: p.slim });
      } catch (e) { if (live) setFound(String(e).includes('NOT_FOUND') ? 'no' : 'error'); }
    }, 500);
    return () => { live = false; clearTimeout(t); };
  }, [name]);

  const signIn = async () => {
    setSignErr(null);
    if (!isReal) { setSign('waiting'); return; }
    setSign('waiting');
    try {
      const r = await msSignIn();
      setEmail(r.email); setSign('done');
      meStore.set({ ...meStore.get(), email: r.email, msName: r.name ?? undefined });
    } catch (e) {
      const m = String(e);
      if (m.includes('NOT_CONFIGURED')) setSign('off');
      else { setSign('idle'); setSignErr(m.replace(/^Error: /, '')); }
    }
  };

  const signedIn = sign === 'done' || sign === 'off';
  const ok = signedIn && found === 'yes';
  const nameText = found === 'no' ? 'No Minecraft player has that name' : found === 'error' ? 'Couldn’t reach Mojang to check. Try again' : undefined;
  return (
    <Frame step={0} back="/hello" stage={<PlayerStage3D name={exact && found === 'yes' ? exact : name} found={found === 'yes'} skin={skin.src} slim={skin.slim} />}>
      <Title sub="So friends know it’s you">First, who are you?</Title>

      <Form className="flex flex-col gap-6" onSubmit={(e) => { e.preventDefault(); if (ok) go(next === 'join' ? '/join/code?who=new' : next === 'settings' ? '/settings/account' : isReal && servers.length ? '/' : '/hello/server'); }}>
        {sign === 'done' ? (
          <div className="flex items-center gap-3 h-10 -my-1">
            <MsLogo />
            <span className="text-sm flex-1 truncate">{email}</span>
            <Button variant="ghost" size="sm" onPress={() => { setSign('idle'); if (isReal) meStore.set({ ...meStore.get(), email: undefined }); }}>Change</Button>
          </div>
        ) : sign === 'waiting' ? (
          <div className="flex items-center gap-3 h-10 -my-1 text-sm text-muted">
            <Spinner size="sm" /> <span className="flex-1">Finish signing in in your browser</span>
            {!isReal && <Button variant="ghost" size="sm" onPress={() => setSign('idle')}>Cancel</Button>}
          </div>
        ) : sign === 'idle' ? (
          <div className="flex flex-col gap-2">
            <Button variant="secondary" size="lg" fullWidth onPress={signIn}><MsLogo /> Sign in with Microsoft</Button>
            {signErr ? <p className="text-sm text-danger">{signErr}</p> : <p className="text-xs text-muted">Opens your browser. McManager never sees your password</p>}
          </div>
        ) : null}

        <TextField value={name} onChange={(v) => setName(v.trim())} isDisabled={!signedIn} isInvalid={found === 'no' || found === 'error'} autoComplete="off">
          <Label>Minecraft name</Label>
          <InputGroup style={found === 'no' || found === 'error' ? ({ '--focus': 'var(--danger)' } as CSSProperties) : undefined}>
            <InputGroup.Input placeholder="The name above your head in game" spellCheck={false} />
            <InputGroup.Suffix>
              {found === 'looking' && <Spinner size="sm" aria-label="Looking up" />}
              {found === 'yes' && <Check className="size-4 text-muted" aria-label="Found" />}
            </InputGroup.Suffix>
          </InputGroup>
          {nameText ? <FieldError>{nameText}</FieldError> : <Description>Java Edition</Description>}
        </TextField>

        <div className="flex flex-col items-start gap-3">
          <Button type="submit" variant="primary" size="lg" isDisabled={!ok}>Continue</Button>
        </div>
      </Form>
    </Frame>
  );
}

/* ---------- O3 Your server ---------- */

export function HelloServer() {
  const { go } = useNav();
  const [name, setName] = useState('Maple Valley');
  const [icon, setIcon] = useState<IconKind>('grass');
  const [size, setSize] = useState<(typeof SIZES)[number]['k']>('few');
  const sz = SIZES.find((s) => s.k === size)!;
  const max = size === 'few' ? 5 : size === 'some' ? 12 : 20;
  const { route } = useNav();
  const [on, setOn] = useState<string>(route.q.get('on') ?? 'this-pc');
  const [others, setOthers] = useState<Machine[]>([]);
  useEffect(() => { if (isReal) host.machines().then(setOthers).catch(() => {}); }, []);
  // "Change": the few choices people actually ask for. Empty means the friendly default.
  const [more, setMore] = useState(false);
  const [versions, setVersions] = useState<string[]>([]);
  const [mc, setMc] = useState('');
  const [seed, setSeed] = useState('');
  const [mode, setMode] = useState('survival');
  const [diff, setDiff] = useState('normal');
  const [hc, setHc] = useState(false);
  useEffect(() => { if (isReal && more && !versions.length) host.versions(on === 'this-pc' ? null : on).then(setVersions).catch(() => {}); }, [more, on]);
  const extras = `${mc ? `&mc=${mc}` : ''}${seed.trim() ? `&seed=${encodeURIComponent(seed.trim())}` : ''}${mode !== 'survival' ? `&mode=${mode}` : ''}${diff !== 'normal' ? `&diff=${diff}` : ''}${hc ? '&hc=1' : ''}`;
  const field = 'w-full h-10 rounded-lg border border-[var(--field-border)] bg-surface px-2.5 text-sm outline-none focus-visible:ring-2 focus-visible:ring-focus';
  return (
    <Frame step={1} back="/hello/you?s=done" stage={<MultiplayerStageMC name={name} icon={icon} max={max} />}>
      <Title>Name your server</Title>
      <div className="space-y-6">
        <div>
          <label htmlFor="sname" className="sr-only">Server name</label>
          <input id="sname" value={name} maxLength={32} onChange={(e) => setName(e.target.value)} placeholder="Server name"
            className="w-full h-12 rounded-xl border border-[var(--field-border)] bg-surface px-3 text-[17px] outline-none focus-visible:ring-2 focus-visible:ring-focus" />
        </div>
        <div>
          <div className="text-sm font-medium mb-2" id="icon-l">Icon</div>
          <div className="flex gap-2" role="radiogroup" aria-labelledby="icon-l">
            {ICONS.map((k) => (
              <button key={k} type="button" role="radio" aria-checked={icon === k} aria-label={k} onClick={() => setIcon(k)}
                className={cx('rounded-xl p-1 transition-[box-shadow,transform] active:scale-95 outline-none focus-visible:ring-2 focus-visible:ring-focus', icon === k ? 'ring-2 ring-foreground' : 'ring-1 ring-transparent hover:ring-border')}>
                <PixelIcon kind={k} size={40} />
              </button>
            ))}
          </div>
        </div>
        <div>
          <div className="text-sm font-medium mb-2" id="size-l">How many friends at once?</div>
          <div className="grid grid-cols-3 gap-2" role="radiogroup" aria-labelledby="size-l">
            {SIZES.map((s) => (
              <button key={s.k} type="button" role="radio" aria-checked={size === s.k} onClick={() => setSize(s.k)}
                className={cx('rounded-xl border px-3 py-2.5 text-left transition-colors outline-none focus-visible:ring-2 focus-visible:ring-focus', size === s.k ? 'border-foreground bg-surface' : 'border-border hover:bg-default/40')}>
                <div className="text-sm font-medium">{s.t}</div>
                <div className="text-xs text-muted tabular-nums">{s.d} players</div>
              </button>
            ))}
          </div>
        </div>
        <div>
          <div className="text-sm font-medium mb-2" id="where-l">Where should it run?</div>
          <div className="grid grid-cols-2 sm:grid-cols-3 gap-2" role="radiogroup" aria-labelledby="where-l">
            {[{ id: 'this-pc', name: 'This PC', d: 'Runs while it’s on', ok: true }, ...others.filter((m) => !m.friend).map((m) => ({ id: m.id, name: m.name, d: m.online ? 'Paired computer' : 'Not reachable now', ok: m.online }))].map((m) => (
              <button key={m.id} type="button" role="radio" aria-checked={on === m.id} disabled={!m.ok} onClick={() => setOn(m.id)}
                className={cx('rounded-xl border px-3 py-2.5 text-left transition-colors outline-none focus-visible:ring-2 focus-visible:ring-focus disabled:opacity-50', on === m.id ? 'border-foreground bg-surface' : 'border-border hover:bg-default/40')}>
                <div className="text-sm font-medium truncate">{m.name}</div>
                <div className="text-xs text-muted truncate">{m.d}</div>
              </button>
            ))}
            <button type="button" onClick={() => go(`/hello/pair?name=${encodeURIComponent(name)}&icon=${icon}&size=${size}`)}
              className="rounded-xl border border-dashed border-border px-3 py-2.5 text-left hover:bg-default/40 outline-none focus-visible:ring-2 focus-visible:ring-focus">
              <div className="text-sm font-medium inline-flex items-center gap-1.5"><Plus className="size-3.5" />Another computer</div>
              <div className="text-xs text-muted">One that stays on</div>
            </button>
            {isReal && <button type="button" onClick={() => go(`/hello/ask?name=${encodeURIComponent(name)}&icon=${icon}&size=${size}`)}
              className="rounded-xl border border-dashed border-border px-3 py-2.5 text-left hover:bg-default/40 outline-none focus-visible:ring-2 focus-visible:ring-focus">
              <div className="text-sm font-medium inline-flex items-center gap-1.5"><Plus className="size-3.5" />A friend’s computer</div>
              <div className="text-xs text-muted">Ask them to host it</div>
            </button>}
          </div>
        </div>
        <div className="rounded-xl bg-default/60 px-3.5 py-3 text-sm flex items-start gap-3">
          <div className="flex-1 text-muted leading-relaxed">
            <span className="text-foreground">{isReal ? (mc ? `Minecraft ${mc}` : 'Latest Minecraft') : 'Minecraft 26.3'}</span> · Fabric with speed mods · {sz.mem} GB memory{isReal && (mode !== 'survival' || hc) ? ` · ${hc ? 'hardcore' : mode}` : ''} · friends join from anywhere
          </div>
          <button type="button" aria-expanded={isReal ? more : undefined} className="text-sm font-medium shrink-0 hover:underline underline-offset-4" onClick={() => (isReal ? setMore(!more) : go('/create'))}>{isReal && more ? 'Done' : 'Change'}</button>
        </div>
        {isReal && more && (
          <div className="grid grid-cols-2 gap-3 -mt-2">
            <label className="text-sm">
              <span className="block font-medium mb-1.5">Minecraft version</span>
              <select className={field} value={mc} onChange={(e) => setMc(e.target.value)}>
                <option value="">Latest{versions[0] ? ` (${versions[0]})` : ''}</option>
                {versions.slice(1).map((v) => <option key={v} value={v}>{v}</option>)}
              </select>
            </label>
            <label className="text-sm">
              <span className="block font-medium mb-1.5">World seed</span>
              <input className={field} value={seed} maxLength={32} onChange={(e) => setSeed(e.target.value)} placeholder="Random" />
            </label>
            <label className="text-sm">
              <span className="block font-medium mb-1.5">Game mode</span>
              <select className={field} value={mode} disabled={hc} onChange={(e) => setMode(e.target.value)}>
                <option value="survival">Survival</option><option value="creative">Creative</option><option value="adventure">Adventure</option>
              </select>
            </label>
            <label className="text-sm">
              <span className="block font-medium mb-1.5">Difficulty</span>
              <select className={field} value={hc ? 'hard' : diff} disabled={hc} onChange={(e) => setDiff(e.target.value)}>
                <option value="peaceful">Peaceful</option><option value="easy">Easy</option><option value="normal">Normal</option><option value="hard">Hard</option>
              </select>
            </label>
            <label className="col-span-2 flex items-center gap-2.5 text-sm cursor-pointer">
              <input type="checkbox" className="size-4 accent-[var(--accent)]" checked={hc} onChange={(e) => { setHc(e.target.checked); if (e.target.checked) setMode('survival'); }} />
              <span><span className="font-medium">Hardcore</span> <span className="text-muted">· one life, hard difficulty</span></span>
            </label>
          </div>
        )}
      </div>
      <div className="mt-8 flex flex-col items-start gap-4">
        <Button variant="primary" size="lg" isDisabled={name.trim().length < 3} onPress={() => go(`/hello/build?name=${encodeURIComponent(name.trim())}&icon=${icon}&size=${size}${on !== 'this-pc' ? `&on=${on}` : ''}${isReal ? extras : ''}`)}>Build my server</Button>
        {isReal && <button type="button" onClick={() => go('/hello/import')} className="text-sm text-muted hover:text-foreground hover:underline underline-offset-4">Already have a world or server? Bring it in</button>}
      </div>
    </Frame>
  );
}

/* ---------- O4 Building ---------- */

interface Task { t: string; done: string; ms: number }
const TASKS: Task[] = [
  { t: 'Checking this PC', done: '16 GB memory · 210 GB free', ms: 1200 },
  { t: 'Getting Java', done: 'Java 25', ms: 1800 },
  { t: 'Downloading Minecraft 26.3', done: 'Fabric 0.18 · 6 speed mods', ms: 2200 },
  { t: 'Making your world', done: 'Spawn area ready', ms: 4200 },
  { t: 'Opening it to friends', done: 'Address ready', ms: 1500 },
];
export const TIPS = [
  'Friends only need Minecraft. Nothing else to install',
  'Backups run twice a day. You can rewind to any of them',
  'McManager tests mod updates on a copy before using them',
];

export function HelloBuild() {
  if (isReal) return <RealBuild />;
  return <MockBuild />;
}

function MockBuild() {
  const { go, route } = useNav();
  const name = route.q.get('name') ?? 'Maple Valley';
  const at = route.q.get('at');               // screenshot hook: fixed progress 0..100
  const askAt = 4;                            // "Opening it to friends" needs one approval
  const [i, setI] = useState(at ? Math.min(4, Math.floor(Number(at) / 20)) : 0);
  const [p, setP] = useState(at ? (Number(at) % 20) / 20 : 0);  // progress inside current task
  const [ask, setAsk] = useState<'need' | 'waiting' | 'ok'>(route.q.get('ask') === 'ok' ? 'ok' : 'need');
  const [tip, setTip] = useState(0);
  const finished = i >= TASKS.length;

  useEffect(() => {
    if (at || finished) return;
    if (i === askAt && ask !== 'ok') return;
    const step = 60, total = TASKS[i].ms;
    const t = setInterval(() => setP((v) => {
      const n = v + step / total;
      if (n >= 1) { clearInterval(t); setTimeout(() => { setI((x) => x + 1); setP(0); }, 120); return 1; }
      return n;
    }), step);
    return () => clearInterval(t);
  }, [i, ask, at, finished]);
  useEffect(() => { const t = setInterval(() => setTip((x) => (x + 1) % TIPS.length), 4000); return () => clearInterval(t); }, []);
  useEffect(() => { if (ask === 'waiting') { const t = setTimeout(() => setAsk('ok'), 1800); return () => clearTimeout(t); } }, [ask]);
  useEffect(() => { if (finished) { const t = setTimeout(() => go(`/hello/live?name=${encodeURIComponent(name)}&icon=${route.q.get('icon') ?? 'grass'}`), 900); return () => clearTimeout(t); } }, [finished]);

  const worldIdx = 3;
  const reveal = i < worldIdx ? 0 : i === worldIdx ? 0.08 + p * 0.92 : 1;
  const overall = Math.round(((Math.min(i, TASKS.length) + (finished ? 0 : p)) / TASKS.length) * 100);

  return (
    <Frame step={2} stage={
      <World seed={23} reveal={reveal}>
        {reveal === 0 && <div className="absolute inset-0 grid place-items-center text-white/50 text-sm font-mono">Your world appears here</div>}
        {reveal > 0 && <div className="absolute left-1/2 top-1/2 -translate-x-1/2 -translate-y-full flex flex-col items-center gap-1 pb-1"><Nameplate name="Spawn" /><span className="size-3 rounded-full bg-white ring-4 ring-white/30" /></div>}
      </World>
    }>
      <Title sub={<span className="tabular-nums">{finished ? 'Done' : `${overall}% · about ${Math.max(1, Math.ceil((100 - overall) / 40))} min left`}</span>}>Building {name}</Title>
      <ol className="space-y-1">
        {TASKS.map((tk, k) => {
          const state = k < i ? 'done' : k === i ? 'now' : 'todo';
          return (
            <li key={tk.t}>
              <div className={cx('flex items-center gap-3 h-11 px-3 rounded-xl transition-colors', state === 'now' && 'bg-default/60')}>
                <span className="size-5 grid place-items-center shrink-0">
                  {state === 'done' ? <span className="size-5 rounded-full bg-accent text-accent-foreground grid place-items-center hello-pop"><Check className="size-3" strokeWidth={3} /></span>
                    : state === 'now' ? <Loader2 className="size-4 animate-spin" />
                    : <span className="size-2 rounded-full bg-border" />}
                </span>
                <span className={cx('text-[15px] flex-1', state === 'todo' && 'text-muted')}>{tk.t}</span>
                {state === 'done' && <span className="text-xs text-muted">{tk.done}</span>}
                {state === 'now' && k === worldIdx && <span className="text-xs text-muted tabular-nums">{Math.round(p * 100)}%</span>}
              </div>
              {state === 'now' && k === askAt && ask !== 'ok' && (
                <div className="mx-3 mt-2 mb-3 rounded-xl border border-border bg-surface p-4 hello-in">
                  <div className="text-sm font-medium">One click needed</div>
                  <p className="text-sm text-muted mt-1">playit.gg gives your server a free address friends can reach. Approve it in your browser.</p>
                  <div className="flex items-center gap-3 mt-3">
                    {ask === 'waiting'
                      ? <span className="inline-flex items-center gap-2 text-sm"><Loader2 className="size-4 animate-spin" /> Waiting for your browser</span>
                      : <Button variant="primary" onPress={() => setAsk('waiting')}>Approve in browser <ExternalLink className="size-3.5" /></Button>}
                    <button type="button" className="text-sm text-muted hover:text-foreground" onClick={() => go('/create?step=6')}>Other ways</button>
                  </div>
                </div>
              )}
            </li>
          );
        })}
      </ol>
      <p className="text-sm text-muted mt-8 min-h-[20px]" aria-live="polite"><span key={tip} className="hello-in inline-block">{TIPS[tip]}</span></p>
    </Frame>
  );
}

/* ---------- O5 Live ---------- */

export function HelloLive() {
  if (isReal) return <RealLive />;
  return <MockLive />;
}

function MockLive() {
  const { go, route } = useNav();
  const name = route.q.get('name') ?? 'Maple Valley';
  const icon = (route.q.get('icon') as IconKind) ?? 'grass';
  const addr = 'maple-valley.joinmc.link';
  const [friends, setFriends] = useState<string[]>(route.q.get('friends')?.split(',').filter(Boolean) ?? []);
  const [draft, setDraft] = useState('');
  const add = () => {
    const n = draft.trim();
    if (!/^[A-Za-z0-9_]{3,16}$/.test(n) || friends.includes(n)) return;
    setFriends([...friends, n]); setDraft('');
    toast.success(`${n} can join now`);
  };
  return (
    <Frame stage={<LiveStage3D name={name} icon={icon} you="Jordan_Builds" friends={friends} />}>
      <Title sub="Friends type this address in Minecraft → Multiplayer → Add Server">{name} is live</Title>
      <div className="flex items-center gap-2 h-14 pl-4 pr-2 rounded-xl border border-border bg-surface">
        <span className="font-mono text-[17px] flex-1 truncate">{addr}</span>
        <Button variant="secondary" onPress={() => toast.success('Address copied')}><Copy className="size-4" /> Copy</Button>
      </div>

      <div className="mt-8">
        <label htmlFor="friend" className="text-sm font-medium block mb-2">Who can join?</label>
        <div className="flex gap-2">
          <input id="friend" value={draft} onChange={(e) => setDraft(e.target.value)} onKeyDown={(e) => e.key === 'Enter' && add()} placeholder="A friend’s Minecraft name" autoComplete="off" spellCheck={false}
            className="flex-1 h-10 rounded-xl border border-[var(--field-border)] bg-surface px-3 font-mono text-sm outline-none focus-visible:ring-2 focus-visible:ring-focus" />
          <Button variant="secondary" onPress={add} isDisabled={!draft.trim()}><Plus className="size-4" /> Add</Button>
        </div>
        <ul className="mt-3 flex flex-wrap gap-2">
          <li className="inline-flex items-center gap-2 h-8 pl-1 pr-3 rounded-full bg-default text-sm"><Head name="Jordan_Builds" color="#f7a400" size={24} /> You</li>
          {friends.map((f) => (
            <li key={f} className="inline-flex items-center gap-2 h-8 pl-1 pr-1.5 rounded-full bg-default text-sm hello-pop">
              <Head name={f} size={24} /> <span className="font-mono text-[13px]">{f}</span>
              <button type="button" aria-label={`Remove ${f}`} className="size-5 grid place-items-center rounded-full hover:bg-background" onClick={() => setFriends(friends.filter((x) => x !== f))}><X className="size-3" /></button>
            </li>
          ))}
        </ul>
        <p className="text-xs text-muted mt-3">Only people on this list can join. Add more any time</p>
      </div>

      <div className="flex flex-wrap gap-2 mt-10">
        <Button variant="primary" size="lg" onPress={() => go('/s/maple/overview')}>Open my server</Button>
        <Button variant="secondary" size="lg" onPress={() => toast.success('Message copied', { description: `Join ${name}: ${addr}` })}>Copy message for friends</Button>
      </div>
    </Frame>
  );
}

/* ---------- Pairing: servers on another computer ---------- */

/** On this PC: type the code the other computer shows. */
export function HelloPair() {
  const { go, route } = useNav();
  const [code, setCode] = useState('');
  const [addr, setAddr] = useState('');
  const [manual, setManual] = useState(false);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const keep = ['name', 'icon', 'size'].map((k) => route.q.get(k) ? `&${k}=${encodeURIComponent(route.q.get(k)!)}` : '').join('');
  const pair = async () => {
    setBusy(true); setErr('');
    try {
      const m = await host.pair(code, manual ? addr : undefined);
      toast.success(`Paired with ${m.name}`);
      if (!keep && servers.length) { await refreshNow(); go(`/machines/${m.id}`); }
      else go(`/hello/server?on=${m.id}${keep}`);
    } catch (e) { setErr(String(e).replace(/^Error: /, '')); }
    setBusy(false);
  };
  const digits = code.replace(/\D/g, '').slice(0, 6);
  const [way, setWay] = useState<'code' | 'ssh'>(route.q.get('way') === 'ssh' ? 'ssh' : 'code');
  const [job, setJob] = useState<SshJob | null>(null);
  const draft = useRef({ where: '', user: '', pw: '' });
  const linked = async (mid: string, name: string) => {
    toast.success(`Linked with ${name}`);
    await refreshNow();
    if (!keep && servers.length) go(`/machines/${mid}`);
    else go(`/hello/server?on=${mid}${keep}`);
  };
  if (job) return <SshProgress job={job} onJob={setJob} onBack={() => setJob(null)} onNext={linked} />;
  return (
    <Frame step={keep || !servers.length ? 1 : undefined} back={!keep && servers.length ? '/' : `/hello/server?${keep.slice(1)}`} stage={<WelcomeStage3D />}>
      <Title sub="Good for a PC that stays on, like a spare desktop or a home server">Run it on another computer</Title>
      <Tabs selectedKey={way} onSelectionChange={(k) => setWay(k as 'code' | 'ssh')} className="mb-6 self-start">
        <Tabs.ListContainer><Tabs.List aria-label="How to add it"><Tabs.Tab id="code">With a pairing code<Tabs.Indicator /></Tabs.Tab><Tabs.Tab id="ssh">Install over SSH<Tabs.Indicator /></Tabs.Tab></Tabs.List></Tabs.ListContainer>
      </Tabs>
      {way === 'ssh' ? <SshForm draft={draft.current} onStarted={setJob} /> : <>
      <ol className="space-y-3 text-[15px] mb-6">
        <li className="flex gap-3"><span className="size-6 rounded-full bg-default grid place-items-center text-xs font-medium shrink-0">1</span><span>On that computer, install McManager and open it</span></li>
        <li className="flex gap-3"><span className="size-6 rounded-full bg-default grid place-items-center text-xs font-medium shrink-0">2</span><span>Choose <span className="font-medium">Show a pairing code</span> at the bottom of the first screen. On Linux without a screen, run <span className="font-mono text-sm">mcmanager-host pair</span></span></li>
        <li className="flex gap-3"><span className="size-6 rounded-full bg-default grid place-items-center text-xs font-medium shrink-0">3</span><span>Type the code here</span></li>
      </ol>
      <Form className="flex flex-col gap-4" onSubmit={(e) => { e.preventDefault(); if (digits.length === 6) pair(); }}>
        <label htmlFor="pcode" className="sr-only">Pairing code</label>
        <input id="pcode" value={digits.length > 3 ? `${digits.slice(0, 3)} ${digits.slice(3)}` : digits} onChange={(e) => { setCode(e.target.value); setErr(''); }} inputMode="numeric" autoComplete="one-time-code" placeholder="123 456" autoFocus
          className={cx('w-56 h-14 rounded-xl border bg-surface px-4 text-[28px] font-mono tracking-[0.2em] tabular-nums outline-none focus-visible:ring-2', err ? 'border-danger focus-visible:ring-danger' : 'border-[var(--field-border)] focus-visible:ring-focus')} />
        {manual && (
          <TextField value={addr} onChange={setAddr} className="max-w-sm">
            <Label>Its address</Label>
            <InputGroup><InputGroup.Input placeholder="e.g. 192.168.1.20 or its Tailscale name" spellCheck={false} /></InputGroup>
            <Description>Needed when it's not on this network. With Tailscale, use its Tailscale name</Description>
          </TextField>
        )}
        {err && <p className="text-sm text-danger" role="alert">{err}</p>}
        <div className="flex items-center gap-3">
          <Button type="submit" variant="primary" size="lg" isPending={busy} isDisabled={digits.length !== 6 || (manual && !addr.trim())}>Pair</Button>
          {!manual && <button type="button" onClick={() => setManual(true)} className="text-sm text-muted hover:text-foreground underline underline-offset-4 decoration-border">Not on the same network?</button>}
        </div>
      </Form>
      </>}
    </Frame>
  );
}

/** Install over SSH: where it is and how to log in. McManager does the rest. */
function SshForm({ draft, onStarted }: { draft: { where: string; user: string; pw: string }; onStarted: (j: SshJob) => void }) {
  // Kept in the parent, so "Try again" comes back with what was typed.
  const [where, setWhere0] = useState(draft.where);
  const [user, setUser0] = useState(draft.user);
  const [pw, setPw0] = useState(draft.pw);
  const setWhere = (v: string) => { draft.where = v; setWhere0(v); };
  const setUser = (v: string) => { draft.user = v; setUser0(v); };
  const setPw = (v: string) => { draft.pw = v; setPw0(v); };
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const start = async () => {
    setBusy(true); setErr('');
    try { onStarted(await host.sshInstall({ host: where.trim(), user: user.trim(), password: pw || undefined })); }
    catch (e) { setErr(String(e).replace(/^Error: /, '')); }
    setBusy(false);
  };
  const ready = where.trim() && (user.trim() || where.includes('@'));
  return (
    <Form className="flex flex-col gap-4" onSubmit={(e) => { e.preventDefault(); if (ready) start(); }}>
      <div className="flex gap-3 max-w-lg">
        <TextField value={where} onChange={(v) => { setWhere(v); setErr(''); }} className="flex-1" autoFocus>
          <Label>Computer</Label>
          <InputGroup><InputGroup.Input placeholder="192.168.1.20" spellCheck={false} className="font-mono" /></InputGroup>
        </TextField>
        <TextField value={user} onChange={(v) => { setUser(v); setErr(''); }} className="w-44">
          <Label>User</Label>
          <InputGroup><InputGroup.Input placeholder="steve" spellCheck={false} autoCapitalize="off" className="font-mono" /></InputGroup>
        </TextField>
      </div>
      <TextField value={pw} onChange={(v) => { setPw(v); setErr(''); }} type="password" className="max-w-sm">
        <Label>Password</Label>
        <InputGroup><InputGroup.Input autoComplete="off" /></InputGroup>
        <Description>Used once to install, never saved. Leave it empty if this PC already has an SSH key for it</Description>
      </TextField>
      {err && <p className="text-sm text-danger" role="alert">{err}</p>}
      <p className="text-sm text-muted">Linux only for now. It downloads McManager from GitHub, so that computer needs internet</p>
      <Button type="submit" variant="primary" size="lg" className="self-start" isPending={busy} isDisabled={!ready}>Install</Button>
    </Form>
  );
}

function SshProgress({ job, onJob, onBack, onNext }: { job: SshJob; onJob: (j: SshJob) => void; onBack: () => void; onNext: (mid: string, name: string) => void }) {
  useEffect(() => {
    if (job.finished) return;
    const t = setTimeout(() => host.sshJob(job.id).then(onJob).catch(() => {}), 1000);
    return () => clearTimeout(t);
  }, [job, onJob]);
  const ok = job.finished && !job.error && job.machineId;
  return (
    <Frame stage={<WelcomeStage3D />}>
      <Title sub={job.os ? `${job.os} · ${job.host}` : undefined}>{ok ? `Linked with ${job.name}` : job.error ? `Couldn't install on ${job.name ?? job.host}` : `Installing on ${job.name ?? job.host}`}</Title>
      <ul className="flex flex-col gap-3.5 mb-6 max-w-md">
        {job.steps.map((s) => (
          <li key={s.id} className="flex items-center gap-2.5 text-[15px]">
            <span className="size-5 grid place-items-center shrink-0">
              {s.state === 'done' ? <span className="size-[18px] rounded-full bg-accent text-accent-foreground grid place-items-center"><Check className="size-3" strokeWidth={3} /></span>
                : s.state === 'now' ? <Spinner size="sm" />
                : s.state === 'failed' ? <span className="size-[18px] rounded-full bg-danger text-danger-foreground grid place-items-center"><X className="size-3" strokeWidth={3} /></span>
                : <span className="size-[18px] rounded-full border-2 border-border" />}
            </span>
            <span className={s.state === 'todo' ? 'text-muted' : undefined}>{s.label}</span>
            {s.detail && <span className="ml-auto text-sm text-muted tabular-nums">{s.detail}</span>}
          </li>
        ))}
      </ul>
      {job.error && <Alert status="danger" className="mb-6 max-w-lg"><Alert.Indicator /><Alert.Content><Alert.Title>{job.error}</Alert.Title>{job.help && <Alert.Description>{job.help}</Alert.Description>}</Alert.Content></Alert>}
      {job.warning && <Alert status="warning" className="mb-6 max-w-lg"><Alert.Indicator /><Alert.Content><Alert.Title>One more thing</Alert.Title><Alert.Description>{job.warning}</Alert.Description></Alert.Content></Alert>}
      {ok && !job.warning && <Alert status="success" className="mb-6 max-w-lg"><Alert.Indicator /><Alert.Content><Alert.Title>Starts by itself when that computer restarts</Alert.Title><Alert.Description>Keep it on so friends can always join</Alert.Description></Alert.Content></Alert>}
      <div className="flex gap-2">
        {ok && <Button variant="primary" size="lg" onPress={() => onNext(job.machineId!, job.name ?? job.host)}>Next</Button>}
        {job.error && <Button variant="secondary" size="lg" onPress={onBack}>Try again</Button>}
      </div>
    </Frame>
  );
}

/** On the other computer: show a code and wait until a PC pairs. */
export function HelloHost() {
  const { go } = useNav();
  const [st, setSt] = useState<PairStatus | null>(null);
  const [err, setErr] = useState('');
  const [installing, setInstalling] = useState(true);
  useEffect(() => {
    let alive = true;
    (async () => {
      try {
        const s = await host.status();
        if (!s.running || !s.tokenReadable || s.outdated) await host.install();
        if (!alive) return;
        setInstalling(false);
        setSt(await host.pairOpen());
      } catch (e) { if (alive) { setInstalling(false); setErr(String(e).replace(/^Error: /, '')); } }
    })();
    const t = setInterval(() => host.pairStatus().then((s) => alive && setSt((old) => (old ? s : old))).catch(() => {}), 1500);
    return () => { alive = false; clearInterval(t); };
  }, []);
  const again = () => host.pairOpen().then(setSt).catch((e) => setErr(String(e)));
  const paired = st?.claimedBy && !st.open;
  const code = st?.code ?? '';
  return (
    <Frame back="/hello" stage={<WelcomeStage3D />}>
      {paired ? (
        <>
          <Title sub="Servers made there run on this computer. You can close this window; McManager keeps running in the background, also after a restart">Paired with {st!.claimedBy}</Title>
          <Alert status="success" className="mb-6"><Alert.Indicator /><Alert.Content><Alert.Title>Keep this computer on and connected</Alert.Title><Alert.Description>Turn off sleep in Windows settings so friends can always join</Alert.Description></Alert.Content></Alert>
          <Button variant="secondary" size="lg" className="self-start" onPress={() => go('/hello')}>Done</Button>
        </>
      ) : (
        <>
          <Title sub="On the PC you play on, open McManager, start a server and choose Another computer. Type this code there">Pair with your PC</Title>
          {installing ? <div className="flex items-center gap-3 text-muted"><Spinner size="sm" /> Getting this computer ready…</div>
            : err ? <Alert status="danger"><Alert.Indicator /><Alert.Content><Alert.Title>Couldn't show a code</Alert.Title><Alert.Description>{err}</Alert.Description></Alert.Content></Alert>
            : st?.open ? (
              <div>
                <div className="font-mono text-[56px] leading-none tracking-[0.18em] tabular-nums font-semibold" aria-label={`Pairing code ${code.split('').join(' ')}`}>{code.slice(0, 3)} {code.slice(3)}</div>
                <p className="text-sm text-muted mt-4 flex items-center gap-2"><Spinner size="sm" /> Waiting for your PC · works for 10 minutes</p>
                <p className="text-xs text-muted mt-6">Not on the same network? Use this computer's address: <span className="font-mono">{st.addresses[0]}</span>{st.addresses.find((a) => a.startsWith('100.')) && <> or Tailscale <span className="font-mono">{st.addresses.find((a) => a.startsWith('100.'))}</span></>}</p>
              </div>
            ) : (
              <div><p className="text-sm text-muted mb-4">The code ran out</p><Button variant="primary" onPress={again}>Show a new code</Button></div>
            )}
        </>
      )}
    </Frame>
  );
}
