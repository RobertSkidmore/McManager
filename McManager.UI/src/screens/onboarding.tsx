import { Button, Tabs, toast } from '@heroui/react';
import { AlertTriangle, Battery, Check, Cloud, Copy, Cpu, HardDrive, Home as HomeIcon, Laptop, Loader2, LogIn, MemoryStick, Monitor, Server as ServerIcon, ShieldCheck, Moon, Download, Link2, ArchiveRestore } from 'lucide-react';
import type { ReactNode } from 'react';
import { useState } from 'react';
import { useNav, useHref } from '../lib/router';
import { Head, Logo, MapView } from '../components/art';
import { Callout, Choice, CopyField, Panel, Steps, Sw, cx } from '../components/ui';
import { useMe } from '../lib/me';
import { Onboard } from '../components/Shell';

function H({ title, sub }: { title: ReactNode; sub?: ReactNode }) {
  return <div className="mb-6"><h1 className="text-[28px] leading-tight font-semibold tracking-tight">{title}</h1>{sub && <p className="text-[15px] text-muted mt-2">{sub}</p>}</div>;
}

function MsLogo() {
  return <svg viewBox="0 0 21 21" width="16" height="16" aria-hidden><rect width="10" height="10" fill="#f25022" /><rect x="11" width="10" height="10" fill="#7fba00" /><rect y="11" width="10" height="10" fill="#00a4ef" /><rect x="11" y="11" width="10" height="10" fill="#ffb900" /></svg>;
}

/* S-01 Welcome */
export function WelcomeScreen() {
  const { route, openDialog, go } = useNav();
  const err = route.q.get('v') === 'error';
  return (
    <div className="min-h-full grid md:grid-cols-2 bg-background">
      <div className="flex flex-col px-8 md:px-14 py-10">
        <div className="flex items-center gap-2.5"><Logo size={28} /><span className="text-[15px] font-semibold tracking-tight">McManager</span></div>
        <div className="flex-1 flex flex-col justify-center max-w-md py-12">
          <h1 className="text-4xl font-semibold tracking-tight leading-[1.1]">Minecraft servers with friends, minus the tech</h1>
          <p className="text-[15px] text-muted mt-4">Host, invite with a link, press Play. Updates, backups and connections are handled.</p>
          {err && <Callout tone="danger" className="mt-6" title="Sign-in didn’t finish">The browser window closed. Try again.</Callout>}
          <div className="flex flex-col sm:flex-row gap-2 mt-8">
            <Button variant="primary" size="lg" onPress={() => openDialog('D-01')}><MsLogo /> Sign in with Microsoft</Button>
            <Button variant="secondary" size="lg" onPress={() => go('/join/code')}>I have an invite</Button>
          </div>
          <p className="text-xs text-muted mt-4">Use your Minecraft Microsoft account. We never see your password.</p>
        </div>
      </div>
      <div className="hidden md:block relative bg-default overflow-hidden">
        <MapView w={48} h={60} seed={11} players={[{ name: 'MossyMiner', x: 20, y: 26, color: '#7851b4' }, { name: 'Steve_K', x: 30, y: 36, color: '#4291a9' }, { name: 'LunaBlocks', x: 14, y: 40, color: '#ee864a' }]} ariaLabel="Illustration: a Minecraft map with three friends" />
      </div>
    </div>
  );
}

/* S-02 No Minecraft found (+ lookup down) */
export function NoMinecraftScreen() {
  const { route, go, openDialog } = useNav();
  const down = route.q.get('v') === 'down';
  return (
    <Onboard>
      <div className="size-12 rounded-2xl bg-warning-soft text-warning-soft-foreground grid place-items-center mb-5"><AlertTriangle className="size-6" /></div>
      {down ? (
        <>
          <H title="Couldn’t check your Minecraft right now" sub="Microsoft isn’t answering. Usually fixed in a few minutes." />
          <div className="flex gap-2"><Button variant="primary" onPress={() => toast('Checking again…')}>Try again</Button><Button variant="secondary" onPress={() => go('/start')}>Continue</Button></div>
          <p className="text-xs text-muted mt-4">We’ll check again before you play.</p>
        </>
      ) : (
        <>
          <H title="No Minecraft on this account" sub={<>jordan@example.com doesn’t own Minecraft. Bought it on another account? Sign in with that.</>} />
          <div className="flex gap-2"><Button variant="primary" onPress={() => openDialog('D-01')}>Use another account</Button><Button variant="secondary" onPress={() => go('/start')}>Continue without</Button></div>
          <p className="text-xs text-muted mt-4">You can still host and manage, just not play.</p>
        </>
      )}
    </Onboard>
  );
}

/* S-04 Ask a parent */
export function AskParentScreen() {
  return (
    <Onboard>
      <div className="size-12 rounded-2xl bg-default grid place-items-center mb-5"><ShieldCheck className="size-6" /></div>
      <H title="Ask a parent to allow online play" sub="Child account: Xbox family settings block servers." />
      <Panel title="What a parent needs to do">
        <ol className="list-decimal pl-5 space-y-1.5 text-sm">
          <li>Open Xbox family settings (link below) and sign in.</li>
          <li>Pick your account, then Privacy &amp; online safety.</li>
          <li>Turn on “You can join multiplayer games”.</li>
        </ol>
      </Panel>
      <div className="flex flex-wrap gap-2 mt-6">
        <Button variant="secondary" onPress={() => toast.success('Link copied', { description: 'Send it to a parent, or hand them this device.' })}><Copy className="size-4" /> Copy link for a parent</Button>
        <Button variant="primary" onPress={() => toast('Checking again…')}>Check again</Button>
      </div>
      <p className="text-xs text-muted mt-3">The link opens account.xbox.com/settings.</p>
    </Onboard>
  );
}

/* S-03 What would you like to do? */
export function StartScreen() {
  const { go, route } = useNav();
  const iphone = route.q.get('v') === 'iphone';
  const phone = iphone || window.matchMedia('(max-width: 639px)').matches;
  const me = useMe();
  const cards = [
    { i: <Laptop className="size-5" />, t: 'Host a server on this PC', d: 'Friends join from anywhere. No router setup.', to: '/host/check', hidden: phone },
    { i: <LogIn className="size-5" />, t: 'Join a friend’s server', d: 'You got an invite link or code', to: '/join/code' },
    { i: <ServerIcon className="size-5" />, t: 'Connect a machine I already run', d: 'A spare PC or a cloud machine that stays on', to: '/connect/where' },
    { i: <ArchiveRestore className="size-5" />, t: 'Bring back a server from a backup', d: 'New PC, or the old one broke', to: '/restore-backup' },
  ];
  return (
    <Onboard width="max-w-[640px]">
      <div className="flex items-center gap-3 mb-6"><Head name={me.java} color={me.color} size={40} ring /><div><div className="text-sm text-muted">Signed in as</div><div className="font-semibold">{me.java}</div></div></div>
      <H title="What would you like to do?" />
      {phone && <Callout className="mb-4" title="Hosting needs a Windows or Linux PC, or a cloud machine">On {iphone ? 'iPhone' : 'a phone'} you can join servers and manage ones you run elsewhere.</Callout>}
      <div className={cx('grid gap-3', phone ? 'grid-cols-1' : 'sm:grid-cols-2')}>
        {cards.filter((c) => !c.hidden).map((c) => (
          <button key={c.t} type="button" onClick={() => go(c.to)} className="text-left flex flex-col items-start justify-start h-full rounded-2xl border border-border bg-surface p-5 hover:bg-default/40 outline-none focus-visible:ring-2 focus-visible:ring-focus">
            <div className="size-10 rounded-xl grid place-items-center mb-4 bg-default text-foreground">{c.i}</div>
            <div className="font-semibold">{c.t}</div>
            <div className="text-sm text-muted mt-1">{c.d}</div>
          </button>
        ))}
      </div>
      <div className="mt-6 flex justify-center"><Button variant="ghost" onPress={() => go('/home?empty=new')}>Just look around</Button></div>
    </Onboard>
  );
}

/* S-10 Check this PC */
export function CheckPcScreen() {
  const { go, route, openDialog } = useNav();
  const v0 = route.q.get('v');
  const all = v0 === 'problems';
  const v = (k: string) => all ? k !== 'disk' : v0 === k;
  const rows: { i: ReactNode; t: string; d: string; s: 'ok' | 'warn' | 'bad' | 'wait' }[] = [
    { i: <Monitor className="size-4" />, t: 'System', d: 'Windows 11 · 8 cores', s: 'ok' },
    { i: <MemoryStick className="size-4" />, t: 'Memory', d: v('small') ? '8 GB. Small servers only (about 5 players).' : 'Up to 16 GB for servers, about 12 GB if you also play here', s: v('small') ? 'warn' : 'ok' },
    { i: <HardDrive className="size-4" />, t: 'Free disk', d: v('disk') ? 'Too full: 6 GB free on C, 10 GB needed' : '588 GB free on D:', s: v('disk') ? 'bad' : 'ok' },
    { i: <Battery className="size-4" />, t: 'Power', d: v('battery') ? 'On battery. Plug in to keep the server running.' : 'Plugged in', s: v('battery') ? 'warn' : 'ok' },
    { i: <ShieldCheck className="size-4" />, t: 'Tailscale', d: v('tail') ? 'Not installed. Lets friends reach McManager and nothing else.' : 'Connected', s: v('tail') ? 'bad' : 'ok' },
  ];
  const blocked = rows.some((r) => r.s === 'bad');
  return (
    <Onboard step={1} total={4} back="/start">
      <H title="Checking this PC" sub="Checking that it can run a server" />
      <Panel pad={false}>
        <ul className="divide-y divide-border">
          {rows.map((r) => (
            <li key={r.t} className="flex items-start gap-3 px-5 py-3.5">
              <span className="mt-0.5 text-muted" aria-hidden>{r.i}</span>
              <div className="flex-1 min-w-0"><div className="text-sm font-medium">{r.t}</div><div className="text-xs text-muted mt-0.5">{r.d}</div></div>
              {r.s === 'ok' ? <span className="inline-flex items-center gap-1 text-xs text-success"><Check className="size-4" />OK</span>
                : r.s === 'warn' ? <span className="inline-flex items-center gap-1 text-xs text-warning"><AlertTriangle className="size-4" />Heads up</span>
                : r.s === 'wait' ? <Loader2 className="size-4 animate-spin text-muted" aria-label="Checking" />
                : r.t === 'Tailscale' ? <Button size="sm" variant="secondary" onPress={() => openDialog('D-10')}>Set up</Button>
                : <Button size="sm" variant="secondary">Choose another drive</Button>}
            </li>
          ))}
        </ul>
      </Panel>
      <div className="flex items-center justify-end gap-3 mt-6">
        {blocked && <span className="text-xs text-muted">{rows.find((r) => r.s === 'bad')?.t === 'Tailscale' ? 'Set up Tailscale to continue.' : 'Choose a drive with more space to continue.'}</span>}
        <Button variant="primary" isDisabled={blocked} onPress={() => go('/host/install')}>Continue</Button>
      </div>
    </Onboard>
  );
}

/* S-11 Install McManager on this PC */
export function InstallScreen() {
  const { go, route } = useNav();
  const installing = route.q.get('v') === 'installing';
  return (
    <Onboard step={2} total={4} back="/host/check">
      <H title="Install McManager on this PC" sub="Runs in the background, even when signed out" />
      {installing ? (
        <Panel>
          <Steps items={[
            { label: 'Background service that starts with Windows', state: 'done' },
            { label: 'Keep Tailscale connected when nobody is signed in', state: 'done' },
            { label: 'Access rules: friends reach only McManager', state: 'active' },
            { label: 'Finish', state: 'todo' },
          ]} />
        </Panel>
      ) : (
        <div className="space-y-3">
          <div className="rounded-2xl border border-border bg-surface p-5 flex gap-4">
            <Moon className="size-5 text-muted shrink-0 mt-0.5" aria-hidden />
            <div className="flex-1"><div className="text-sm font-semibold">Your PC runs the server</div><p className="text-sm text-muted mt-1">When it sleeps, nobody can play. Tell friends your usual hours.</p><Button size="sm" variant="secondary" className="mt-3" onPress={() => toast.success('Usual hours: 4 pm – 11 pm', { description: 'Shown to friends. Change it any time in Settings.' })}>Set usual hours…</Button></div>
          </div>
          <div className="rounded-2xl border border-border bg-surface p-5 flex gap-4">
            <ShieldCheck className="size-5 text-muted shrink-0 mt-0.5" aria-hidden />
            <div><div className="text-sm font-semibold">Friends can only reach McManager on this PC</div><p className="text-sm text-muted mt-1">Not your files or other devices.</p></div>
          </div>
          <Panel>
            <div className="space-y-4">
              <Sw label="Keep PC awake while people play" defaultOn desc="It can still sleep when nobody is on." />
              <Sw label="Restart for Windows updates only 4–6 am" defaultOn />
            </div>
          </Panel>
        </div>
      )}
      <div className="flex justify-end gap-2 mt-6">
        {installing ? <Button variant="primary" isPending>Installing…</Button> : <Button variant="primary" onPress={() => go('/host/invite-links')}>Install</Button>}
      </div>
      <p className="text-xs text-muted mt-3 text-right">Windows will ask for permission. Choose Yes.</p>
    </Onboard>
  );
}

/* S-15 Let McManager make invite links */
export function InviteLinksScreen() {
  const { go, route } = useNav();
  const v = route.q.get('v');
  return (
    <Onboard step={3} total={4}>
      <H title="Let McManager make invite links" sub="One browser approval lets McManager share this PC with friends you invite" />
      <Panel>
        {v === 'waiting' ? (
          <div className="flex items-center gap-3 text-sm"><Loader2 className="size-4 animate-spin text-accent" />Waiting for you to approve in the browser…</div>
        ) : v === 'done' ? (
          <div className="flex items-center gap-3 text-sm"><Check className="size-4 text-success" />Done. McManager can now invite people.</div>
        ) : (
          <ul className="text-sm space-y-2">
            <li className="flex gap-2"><Check className="size-4 text-success shrink-0 mt-0.5" />Creates a share for each person you invite</li>
            <li className="flex gap-2"><Check className="size-4 text-success shrink-0 mt-0.5" />Removes it when you ban or remove someone</li>
            <li className="flex gap-2"><Check className="size-4 text-success shrink-0 mt-0.5" />Can’t see or change anything else in your Tailscale</li>
          </ul>
        )}
      </Panel>
      <div className="flex justify-between items-center mt-6">
        {v === 'done' ? <span /> : <Button variant="ghost" onPress={() => go('/host/first')}>Skip for now</Button>}
        {v === 'done' ? <Button variant="primary" onPress={() => go('/host/first')}>Continue</Button> : <Button variant="primary" isPending={v === 'waiting'} onPress={() => go('/host/invite-links?v=waiting')}><Link2 className="size-4" /> Connect Tailscale</Button>}
      </div>
      {v !== 'done' && <p className="text-xs text-muted mt-3">Skip it and you share this PC by hand for each invite.</p>}
    </Onboard>
  );
}

/* S-16 First server */
export function FirstServerScreen() {
  const { go } = useNav();
  return (
    <Onboard step={4} total={4}>
      <div className="size-12 rounded-2xl bg-success-soft text-success grid place-items-center mb-5"><Check className="size-6" /></div>
      <H title="This PC is ready to host" sub="Make a server or bring one in" />
      <div className="grid sm:grid-cols-2 gap-3">
        <button type="button" onClick={() => go('/create?step=1')} className="text-left flex flex-col items-start h-full rounded-2xl border border-border bg-surface p-5 hover:bg-default/40">
          <div className="size-10 rounded-xl bg-default grid place-items-center mb-4"><ServerIcon className="size-5" /></div>
          <div className="font-semibold">Create a new server</div><div className="text-sm text-muted mt-1">A fresh world, or one you upload.</div>
        </button>
        <button type="button" onClick={() => go('/import/folder')} className="text-left flex flex-col items-start h-full rounded-2xl border border-border bg-surface p-5 hover:bg-default/40">
          <div className="size-10 rounded-xl bg-default grid place-items-center mb-4"><Download className="size-5" /></div>
          <div className="font-semibold">Bring in a server I have</div><div className="text-sm text-muted mt-1">Keeps its world, mods and players.</div>
        </button>
      </div>
    </Onboard>
  );
}

/* S-12 Where is it? */
export function WhereScreen() {
  const { go } = useNav();
  const [k, setK] = useState('linux');
  return (
    <Onboard step={1} total={3} back="/start">
      <H title="Where is the machine?" sub="It should stay on so friends can play any time" />
      <div className="space-y-3">
        <Choice icon={<HomeIcon className="size-5 text-muted" />} title="A spare PC that stays on (Linux)" desc="Ubuntu, Debian or similar." selected={k === 'linux'} onPress={() => setK('linux')} />
        <Choice icon={<Cloud className="size-5 text-muted" />} title="Cloud machine" desc="Oracle Cloud free tier, Hetzner, or any Ubuntu host." badge={<span className="text-xs text-muted">No terminal needed</span>} selected={k === 'cloud'} onPress={() => setK('cloud')} />
        <Choice icon={<Monitor className="size-5 text-muted" />} title="Another Windows PC" desc="Install McManager there and sign in with this account." selected={k === 'win'} onPress={() => setK('win')} />
      </div>
      {k === 'win' && <div className="mt-4"><CopyField label="Download link" value="https://mcmanager.app/get" mono={false} /></div>}
      <div className="flex justify-end mt-6"><Button variant="primary" onPress={() => go(`/connect/setup?k=${k}`)} isDisabled={k === 'win'}>Continue</Button></div>
    </Onboard>
  );
}

/* S-13 Set it up */
export function SetupScreen() {
  const { route, setQ, openDialog } = useNav();
  const tab = route.q.get('t') ?? (route.q.get('k') === 'linux' ? 'cmd' : 'paste');
  const stuck = route.q.get('v') === 'stuck';
  return (
    <Onboard step={2} total={3} back="/connect/where" width="max-w-[640px]">
      <H title="Set it up" sub="This moves on when the machine checks in" />
      <Tabs selectedKey={tab} onSelectionChange={(k) => setQ('t', String(k))}>
        <Tabs.ListContainer><Tabs.List aria-label="Setup method">
          <Tabs.Tab id="paste">Paste when creating the machine<Tabs.Indicator /></Tabs.Tab>
          <Tabs.Tab id="cmd">Run one command<Tabs.Indicator /></Tabs.Tab>
        </Tabs.List></Tabs.ListContainer>
        <Tabs.Panel id="paste" className="pt-5">
          <p className="text-sm text-muted mb-3">When you create the cloud machine, find the box called <span className="text-foreground font-medium">User data</span> or <span className="text-foreground font-medium">Cloud-init</span> and paste this in. The pairing key works for 1 hour.</p>
          <div className="rounded-xl bg-[#101114] text-[#d9dbe1] font-mono text-xs p-4 leading-5 relative">
            <div>#cloud-config</div><div>runcmd:</div><div>&nbsp;&nbsp;- curl -fsSL https://mcmanager.app/setup | sh -s -- --key K7Q2-M9XD-4HRT</div>
            <Button size="sm" variant="secondary" className="absolute top-2 right-2" onPress={() => toast.success('Copied')}><Copy className="size-4" /> Copy</Button>
          </div>
          <div className="flex flex-wrap gap-2 mt-4">
            {['Oracle Cloud (free)', 'Hetzner', 'Any Ubuntu host'].map((p) => <Button key={p} size="sm" variant="secondary" onPress={() => openDialog('D-12', { dx: p })}>Guide: {p}</Button>)}
          </div>
        </Tabs.Panel>
        <Tabs.Panel id="cmd" className="pt-5">
          <p className="text-sm text-muted mb-3">Run this in a terminal there. It prints a 6-digit code.</p>
          <CopyField value="curl -fsSL https://mcmanager.app/setup | sh" />
        </Tabs.Panel>
      </Tabs>
      <div className="mt-6 rounded-2xl border border-dashed border-border px-5 py-4 flex items-center gap-3 text-sm">
        <Loader2 className="size-4 animate-spin text-accent" aria-hidden /><span className="flex-1">{stuck ? 'Still waiting (10 min)…' : 'Waiting for the machine…'}</span>
        <Button size="sm" variant="ghost" onPress={() => openDialog('D-13')}>My machine shows a code →</Button>
      </div>
      {stuck && (
        <Callout tone="warning" className="mt-3" title="Things to check">
          <ul className="list-disc pl-4 space-y-0.5 mt-1"><li>Is Tailscale signed in on that machine with the same account?</li><li>Was the whole text pasted, including the first line?</li><li>First start can take 5 minutes.</li></ul>
        </Callout>
      )}
    </Onboard>
  );
}

/* S-14 Machine added */
export function MachineAddedScreen() {
  const { go } = useNav();
  return (
    <Onboard step={3} total={3}>
      <div className="size-12 rounded-2xl bg-success-soft text-success grid place-items-center mb-5"><Check className="size-6" /></div>
      <H title="Oracle Cloud is connected" sub="Ubuntu 24.04 · 4 cores · 24 GB memory · 200 GB disk" />
      <div className="flex flex-wrap gap-2">
        <Button variant="primary" onPress={() => go('/create?step=1')}>Create a server on it</Button>
        <Button variant="secondary" onPress={() => go('/import/folder')}>Bring in a server</Button>
        <Button variant="tertiary" onPress={() => go('/machines/oracle')}>Done</Button>
      </div>
    </Onboard>
  );
}

