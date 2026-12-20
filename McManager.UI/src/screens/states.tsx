import { Button } from '@heroui/react';
import { Ban, Bell, Lock, Moon, Trash2, UserX, RotateCw, ArrowUpCircle } from 'lucide-react';
import type { ReactNode } from 'react';
import { useNav } from '../lib/router';
import { Callout, PageHeader, Panel } from '../components/ui';
import { PixelIcon } from '../components/art';
import type { Server } from '../data/mock';
import { Shell } from '../components/Shell';
import { toast } from '@heroui/react';

function Big({ icon, title, body, actions }: { icon: ReactNode; title: ReactNode; body: ReactNode; actions?: ReactNode }) {
  return (
    <Panel className="max-w-[640px] mx-auto w-full">
      <div className="flex flex-col items-center text-center py-10 px-6">
        <div className="size-12 rounded-2xl bg-default grid place-items-center mb-4 text-foreground [&>svg]:size-6" aria-hidden>{icon}</div>
        <h2 className="text-lg font-semibold">{title}</h2>
        <p className="text-sm text-muted mt-1.5 max-w-md">{body}</p>
        {actions && <div className="flex gap-2 mt-5">{actions}</div>}
      </div>
    </Panel>
  );
}

/** E-HOST-ASLEEP */
export function HostAsleep({ owner, machine, hours, server, lastSeen = '9:42 pm' }: { owner: string; machine: string; hours?: string; server: string; lastSeen?: string }) {
  return (
    <Big icon={<Moon />} title={`${machine} is off or asleep`}
      body={<>Last seen {lastSeen}. {hours ? <>{owner} usually has it on {hours}. </> : null}Nothing on {server} is lost.</>}
      actions={<Button variant="primary" onPress={() => toast('We’ll tell you when it’s up', { description: 'This device checks every few minutes.' })}><Bell className="size-4" /> Tell me when it’s up</Button>} />
  );
}

const TAB_NEEDS: Record<string, string> = {
  console: 'Moderators and above', world: 'Admins and the owner', mods: 'Admins and the owner', backups: 'Admins and the owner',
  performance: 'Admins and the owner', activity: 'Moderators and above', settings: 'Admins and the owner', map: 'Players, if the owner allows it',
};

/** E-DENIED */
export function Denied({ tab }: { tab: string }) {
  const { go, route } = useNav();
  const name = tab.charAt(0).toUpperCase() + tab.slice(1);
  return (
    <Big icon={<Lock />} title={`You don’t have access to ${name} here`} body={`${TAB_NEEDS[tab] ?? 'Staff'} can use it. Ask Jordan if you need it.`}
      actions={<Button variant="secondary" onPress={() => go(`/s/${route.path[1]}/overview`)}>Go to Overview</Button>} />
  );
}

export function StatesScreen() {
  const { route, go } = useNav();
  const k = route.q.get('k') ?? 'all';
  const show = (id: string) => k === 'all' || k === id;
  return (
    <Shell>
      <PageHeader title="Shared states" sub="Banners and full-page states used across the app" />
      <div className="space-y-6 max-w-3xl mx-auto">
        {show('asleep') && <section><h2 className="text-xs text-muted mb-2">E-HOST-ASLEEP</h2><HostAsleep owner="Sam" machine="Sam’s PC" hours="4 pm – 11 pm" server="Sam’s Survival" lastSeen="4:48 pm" /></section>}
        {show('version') && <section><h2 className="text-xs text-muted mb-2">E-VERSION</h2>
          <Callout tone="info" title="Oracle Cloud runs an older McManager">Map rewind and some notifications are off until Jordan updates it.</Callout>
          <Callout tone="warning" className="mt-3" title="McManager on Oracle Cloud is out of date (5.9.2)" action={<Button size="sm" variant="secondary"><ArrowUpCircle className="size-4" /> Update</Button>}>Updating takes about 2 minutes; servers restart.</Callout></section>}
        {show('denied') && <section><h2 className="text-xs text-muted mb-2">E-DENIED</h2><Denied tab="console" /></section>}
        {show('removed') && <section><h2 className="text-xs text-muted mb-2">E-REMOVED</h2><Big icon={<UserX />} title="You were removed from Creative Lab" body="Jordan removed you on Dec 18. Think it’s a mistake? Ask Jordan." actions={<Button variant="secondary" onPress={() => go('/home')}>Go home</Button>} /></section>}
        {show('banned') && <section><h2 className="text-xs text-muted mb-2">E-BANNED</h2><Big icon={<Ban />} title="You’re banned from Maple Valley SMP until Dec 22" body="“Griefing near spawn” · banned by Steve_K. Questions? Ask Jordan." actions={<Button variant="secondary" onPress={() => go('/home')}>Go home</Button>} /></section>}
        {show('deleted') && <section><h2 className="text-xs text-muted mb-2">E-DELETED</h2><Big icon={<Trash2 />} title="Creative Lab was deleted by Jordan" body="Gone for everyone, stats included." actions={<Button variant="secondary" onPress={() => go('/home')}>Remove from my list</Button>} /></section>}
        {show('banners') && <section className="space-y-3"><h2 className="text-xs text-muted mb-2">Connection banners</h2>
          <Callout tone="warning" title="Tailscale is off on this device" action={<Button size="sm" variant="secondary">Turn on</Button>}>McManager can’t reach your servers until it’s on.</Callout>
          <Callout tone="warning" title="You’re offline">Check your internet. McManager reconnects by itself.</Callout>
          <Callout tone="info" title="Jordan’s PC is off or asleep (last seen 9:42 pm)">Servers on it can’t be reached right now.</Callout>
          <Callout tone="info" title="The server is stopped">Stopped by Pi_Crafter at 5:15 pm.</Callout>
          <Callout tone="danger" title="Couldn’t reach McManager on Oracle Cloud" action={<Button size="sm" variant="secondary"><RotateCw className="size-4" /> Try again</Button>}>Last contact 3 minutes ago. Retrying.</Callout>
        </section>}
      </div>
    </Shell>
  );
}

/** E-REMOVED / E-BANNED / E-DELETED, shown in place of the server page. */
export function ServerGone({ s, k }: { s: Server; k: 'removed' | 'banned' | 'deleted' }) {
  const { go } = useNav();
  const home = <Button variant="secondary" onPress={() => go('/home')}>{k === 'deleted' ? 'Remove from my list' : 'Go home'}</Button>;
  return (
    <Shell>
      <div className="flex items-center gap-4 mb-6 opacity-60">
        <PixelIcon kind={s.icon} size={48} className="grayscale" />
        <h1 className="text-2xl font-semibold tracking-tight">{s.name}</h1>
      </div>
      {k === 'removed' && <Big icon={<UserX />} title={`You were removed from ${s.name}`} body={`${s.owner} removed you on Dec 18. Think it’s a mistake? Ask ${s.owner}.`} actions={home} />}
      {k === 'banned' && <Big icon={<Ban />} title={`You’re banned from ${s.name} until Dec 22`} body={`“Griefing near spawn” · banned by Steve_K. Questions? Ask ${s.owner}.`} actions={home} />}
      {k === 'deleted' && <Big icon={<Trash2 />} title={`${s.name} was deleted by ${s.owner}`} body="Gone for everyone, stats included." actions={home} />}
    </Shell>
  );
}
