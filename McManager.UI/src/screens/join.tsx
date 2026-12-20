import { Button, InputOTP, Label, toast } from '@heroui/react';
import { Check, Clipboard, Download, Gamepad2, Loader2, Moon, Share, Smartphone, SquarePlus, Monitor, Apple } from 'lucide-react';
import type { ReactNode } from 'react';
import { useState } from 'react';
import { useNav } from '../lib/router';
import { Head, Logo, PixelIcon } from '../components/art';
import { Callout, CopyField, KV, Panel, Seg, Steps, cx } from '../components/ui';
import { Onboard } from '../components/Shell';
import { RoleChip } from './server2';
import { membersOf } from '../data/mock';

function H({ title, sub }: { title: ReactNode; sub?: ReactNode }) {
  return <div className="mb-6"><h1 className="text-[28px] leading-tight font-semibold tracking-tight">{title}</h1>{sub && <p className="text-[15px] text-muted mt-2">{sub}</p>}</div>;
}

/* S-40 Enter code */
export function EnterCodeScreen() {
  const { route, go } = useNav();
  const notConnected = route.q.get('v') === 'unknown';
  const [code, setCode] = useState(notConnected ? 'K2PX7R' : route.q.get('v') === 'filled' ? '4F7Q2K' : '');
  return (
    <Onboard back="/start">
      <H title="Join with a code" sub="Type the 6 characters your friend sent" />
      <div className="flex flex-col gap-2">
        <Label>Invite code</Label>
        <InputOTP maxLength={6} value={code} onChange={(v: string) => setCode(v.toUpperCase())} aria-label="Invite code">
          <InputOTP.Group>{[0, 1, 2].map((i) => <InputOTP.Slot key={i} index={i} className="font-mono uppercase size-11 text-lg" />)}</InputOTP.Group>
          <InputOTP.Separator />
          <InputOTP.Group>{[3, 4, 5].map((i) => <InputOTP.Slot key={i} index={i} className="font-mono uppercase size-11 text-lg" />)}</InputOTP.Group>
        </InputOTP>
      </div>
      {notConnected && (
        <Callout tone="warning" className="mt-5" title="This device isn’t connected to that server’s owner yet"
          action={<Button size="sm" variant="primary" onPress={() => go('/join/invited')}><Clipboard className="size-4" /> Paste a link</Button>}>
          Codes work once you’re connected to the owner. Ask them for the invite link instead.
        </Callout>
      )}
      <div className="flex justify-between items-center mt-8">
        {notConnected ? <span /> : <Button variant="ghost" onPress={() => go('/join/invited')}><Clipboard className="size-4" /> I have a link</Button>}
        <Button variant={notConnected ? 'secondary' : 'primary'} isDisabled={code.length < 6 || notConnected} onPress={() => go('/join/invited')}>Continue</Button>
      </div>
    </Onboard>
  );
}

/* S-41 You're invited */
export function InvitedScreen() {
  const { go, route } = useNav();
  const sky = route.q.get('ds') === 'edition';
  return (
    <Onboard width="max-w-[640px]">
      <p className="text-sm text-muted mb-3">From Jordan’s invite · {route.q.get('ds') === 'expired' ? 'expired' : 'expires in 31 hours'}</p>
      <Panel pad={false}>
        <div className="flex items-center gap-4 p-5 border-b border-border">
          <PixelIcon kind={sky ? 'island' : 'grass'} size={56} />
          <div className="min-w-0 flex-1">
            <h1 className="text-xl font-semibold tracking-tight">{sky ? 'Skyblock with friends' : 'Maple Valley SMP'}</h1>
            <div className="text-sm text-muted mt-0.5">{sky ? 'Runs on Oracle Cloud · Minecraft 26.3 · Java only' : 'Runs on Jordan’s PC · Minecraft 26.3 with mods · Java and Bedrock'}</div>
            <div className="text-sm text-muted">Always on · {membersOf(sky ? 'sky' : 'maple').filter((p) => p.role !== 'pending').length} members</div>
          </div>
        </div>
        <div className="p-5 border-b border-border">
          <div className="flex items-center gap-2 mb-2"><span className="text-sm font-semibold">You’ll join as</span><RoleChip role="player" /></div>
          <p className="text-sm text-muted">Play, see stats, members and the live map.</p>
        </div>
        <div className="p-5">
          <div className="text-sm font-semibold mb-2">What this server records</div>
          <ul className="text-sm space-y-1.5">
            {[['Public chat', true], ['Private messages', false], ['Where you go, every 5 seconds', true], ['Blocks and items you change', true]].map(([t, on]) => (
              <li key={t as string} className="flex items-center gap-2">{on ? <Check className="size-4 text-foreground" aria-label="Recorded" /> : <span className="size-4 grid place-items-center text-muted" aria-label="Not recorded">–</span>}<span className={cx(!on && 'text-muted')}>{t as string}{!on && ': not recorded'}</span></li>
            ))}
          </ul>
          <p className="text-xs text-muted mt-3">Kept 30 days. Seen by staff.</p>
        </div>
      </Panel>
      <div className="flex justify-end gap-2 mt-6"><Button variant="tertiary" onPress={() => go('/home')}>Cancel</Button><Button variant="primary" onPress={() => go('/join/connect')}>Join</Button></div>
    </Onboard>
  );
}

/* S-42 Connect to Jordan's server */
export function ConnectScreen() {
  const { route, go } = useNav();
  const v = route.q.get('v');
  if (v === 'asleep') {
    return (
      <Onboard>
        <div className="size-12 rounded-2xl bg-default grid place-items-center mb-5"><Moon className="size-6" /></div>
        <H title="Jordan’s PC is off or asleep" sub="Last seen 9:42 pm. Your invite is saved; we’ll finish when it’s back." />
        <div className="flex gap-2"><Button variant="primary" onPress={() => { toast('We’ll finish when Jordan’s PC is back', { description: 'You’ll get a reminder on this device.' }); go('/home'); }}>Finish later</Button></div>
        <p className="text-xs text-muted mt-3">We’ll remind you on this device when it’s back.</p>
      </Onboard>
    );
  }
  const phone = v === 'phone';
  const second = v === 'second';
  return (
    <Onboard>
      <H title="Connect to Jordan’s PC" sub="One-time setup. Reaches McManager on Jordan’s PC, nothing else." />
      <Panel>
        {second ? (
          <Steps items={[
            { label: 'Tailscale is already set up on your PC', state: 'done' },
            { label: 'Sign in to Tailscale here', state: 'current', detail: 'Use the same account as on your PC.' },
            { label: 'Jordan’s share', state: 'todo', detail: 'Comes along automatically.' },
          ]} />
        ) : (
          <Steps items={[
            { label: 'Install Tailscale', state: 'done', detail: 'Free app McManager uses to connect' },
            { label: 'Sign in', state: 'current', detail: phone ? 'Your phone asks to allow a VPN. Tap Allow.' : 'Use the same account on every device.' },
            { label: 'Accept Jordan’s share', state: 'todo', detail: 'One click in Tailscale.' },
          ]} />
        )}
        <div className="flex gap-2 mt-5 pl-8">
          <Button variant="primary" onPress={() => go('/join/welcome')}>{second ? 'Sign in' : 'Open Tailscale to sign in'}</Button>
        </div>
      </Panel>
      <p className="text-xs text-muted mt-4 flex items-center gap-1.5"><Loader2 className="size-3.5 animate-spin" />This moves on by itself when each step is done</p>
    </Onboard>
  );
}

/* S-43 Welcome to server */
export function JoinedScreen() {
  const { go, openDialog } = useNav();
  return (
    <Onboard width="max-w-[640px]">
      <PixelIcon kind="grass" size={56} className="mb-5" />
      <H title="Welcome to Maple Valley SMP" sub="You’re on the list. You can join from Minecraft now." />
      <Panel title="From Jordan">
        <p className="text-sm leading-relaxed">Our survival world since November. Build anywhere outside spawn town, keep farms running, no griefing.</p>
        <h3 className="text-sm font-semibold mt-4 mb-1.5">Rules</h3>
        <ol className="list-decimal pl-5 text-sm space-y-1 text-foreground/90"><li>Be kind. No griefing or stealing.</li><li>Ask before building next to someone.</li><li>Keep redstone clocks off when you log out.</li></ol>
      </Panel>
      <p className="text-xs text-muted mt-3">Chat, movement and changes are kept 30 days.</p>
      <div className="flex gap-2 mt-6"><Button variant="primary" onPress={() => openDialog('D-50', { dx: 'maple' })}>Set up Play</Button><Button variant="tertiary" onPress={() => go('/home?role=player')}>Later</Button></div>
    </Onboard>
  );
}

/* S-44 Invite web page (public, static) */
export function InvitePageScreen() {
  const { route, setQ } = useNav();
  const dev = route.q.get('dev') ?? 'pc';
  return (
    <div className="min-h-full bg-default/50 flex flex-col items-center px-5 py-10">
      <div className="flex items-center gap-2 mb-8"><Logo size={24} /><span className="font-semibold">McManager</span></div>
      <div className="w-full max-w-[460px] rounded-3xl bg-surface border border-border shadow-sm p-6">
        <div className="flex items-center gap-4">
          <PixelIcon kind="grass" size={56} />
          <div><div className="text-sm text-muted">Jordan invited you to</div><h1 className="text-xl font-semibold tracking-tight">Maple Valley SMP</h1></div>
        </div>
        <div className="mt-5"><Seg label="Your device" value={dev} onChange={(v) => setQ('dev', v)} full items={[{ id: 'pc', label: 'PC' }, { id: 'phone', label: 'Phone' }, { id: 'console', label: 'Console' }]} /></div>
        {dev === 'pc' && <>
          <Button variant="primary" fullWidth size="lg" className="mt-5"><Download className="size-4" /> Get McManager for Windows</Button>
          <p className="text-xs text-muted mt-2 text-center">Free. Sets up your game and keeps it in sync.</p>
          <div className="border-t border-border mt-5 pt-5">
            <div className="text-sm font-semibold mb-2">Or just play: Java Edition</div>
            <ol className="text-sm space-y-1 list-decimal pl-5 text-foreground/90"><li>Open Minecraft (Java 26.3) → Multiplayer → Add Server</li><li>Paste this address:</li></ol>
            <div className="mt-2"><CopyField value="maple-valley.joinmc.link" /></div>
            <p className="text-xs text-muted mt-2">This server has mods. McManager installs them for you.</p>
            <div className="text-sm font-semibold mt-5 mb-2">Bedrock on Windows</div>
            <ol className="text-sm space-y-1 list-decimal pl-5 text-foreground/90"><li>Minecraft → Play → Servers → Add Server</li><li>Address and port (Minecraft asks for both):</li></ol>
            <div className="mt-2 space-y-2"><CopyField label="Address" value="maple-valley-br.playit.gg" /><CopyField label="Port" value="31337" /></div>
          </div>
        </>}
        {dev === 'phone' && <>
          <Button variant="primary" fullWidth size="lg" className="mt-5"><Smartphone className="size-4" /> Get McManager for Android</Button>
          <Button variant="secondary" fullWidth size="lg" className="mt-2"><Apple className="size-4" /> On iPhone: add to Home Screen</Button>
          <div className="border-t border-border mt-5 pt-5">
            <div className="text-sm font-semibold mb-2">Or play Bedrock on your phone</div>
            <ol className="text-sm space-y-1 list-decimal pl-5"><li>Minecraft → Play → Servers → Add Server</li><li>Address and port (Minecraft asks for both):</li></ol>
            <div className="mt-2 space-y-2"><CopyField label="Address" value="maple-valley-br.playit.gg" /><CopyField label="Port" value="31337" /></div>
          </div>
        </>}
        {dev === 'console' && <ConsoleSteps />}
        <p className="text-xs text-muted mt-6 text-center">Jordan’s invite expires in 31 hours.</p>
      </div>
    </div>
  );
}

function ConsoleSteps() {
  return (
    <div className="mt-5 space-y-3">
      <Steps items={[
        { label: 'Add HFTServer as a friend', state: 'current', detail: <><div className="mt-1.5 mb-2 max-w-[240px]"><CopyField value="HFTServer" /></div>Xbox: Friends → Find someone. Switch/PlayStation: sign in to Microsoft in Minecraft first.</> },
        { label: 'Open Minecraft → Play → Friends', state: 'todo', detail: 'Maple Valley SMP shows under Joinable friends.' },
        { label: 'Join', state: 'todo' },
      ]} />
    </div>
  );
}

/* S-45 Add to Home Screen (iPhone) */
export function IphoneScreen() {
  return (
    <div className="min-h-full bg-background flex justify-center px-5 py-10">
      <div className="w-full max-w-[390px]">
        <div className="flex items-center gap-2 mb-6"><Logo size={24} /><span className="font-semibold">McManager</span></div>
        <h1 className="text-2xl font-semibold tracking-tight">Add McManager to your Home Screen</h1>
        <p className="text-sm text-muted mt-2 mb-6">Add it from Safari to open it like an app.</p>
        <Panel>
          <Steps items={[
            { label: <span className="inline-flex items-center gap-1.5">Tap Share <Share className="size-4" aria-label="Share icon" /> at the bottom of Safari</span>, state: 'current' },
            { label: <span className="inline-flex items-center gap-1.5">Choose Add to Home Screen <SquarePlus className="size-4" aria-hidden /></span>, state: 'todo' },
            { label: 'Tap Add, then open McManager from your Home Screen', state: 'todo' },
          ]} />
        </Panel>
        <Callout className="mt-4" tone="info" title="Notifications on iPhone aren’t available yet">Everything else works.</Callout>
        <p className="text-xs text-muted mt-4">Opens only when you’re connected. Turn on Tailscale if it doesn’t</p>
      </div>
    </div>
  );
}

/* S-46 Join on console */
export function ConsoleJoinScreen() {
  const { route } = useNav();
  const off = route.q.get('v') === 'off';
  return (
    <Onboard>
      <div className="size-12 rounded-2xl bg-default grid place-items-center mb-5"><Gamepad2 className="size-6" /></div>
      <H title="Play on Xbox, PlayStation or Switch" sub="Consoles join through a friend account" />
      {off ? <Callout tone="info" title="Console joining is off here">Play on a phone, tablet or PC.</Callout> : <Panel><ConsoleSteps /></Panel>}
      <p className="text-xs text-muted mt-3 flex items-center gap-1.5"><Monitor className="size-3.5" />A Microsoft account is needed on every console.</p>
    </Onboard>
  );
}


