import { Button } from '@heroui/react';
import type { ReactNode } from 'react';
import { Bell, ChevronLeft, Home, LayoutGrid, MoreHorizontal, Plus, Search, Server as ServerIcon, Settings, UserPlus, Users, Moon, Sun, Rows3 } from 'lucide-react';
import { useNav, useHref } from '../lib/router';
import { machines, notifications, servers } from '../data/mock';
import { useMe } from '../lib/me';
import { can } from '../lib/perm';
import { Head, Logo } from './art';
import { cx } from './ui';
import { isReal } from '../real/api';
import { conn, useLive } from '../real/live';

function NavItem({ to, icon, label, active, badge }: { to: string; icon: ReactNode; label: string; active: boolean; badge?: number }) {
  const href = useHref();
  return (
    <a href={href(to)} aria-current={active ? 'page' : undefined}
      className={cx('flex items-center gap-2.5 rounded-lg px-2.5 h-8 text-sm transition-colors outline-none focus-visible:ring-2 focus-visible:ring-focus',
        active ? 'bg-default text-foreground font-medium' : 'text-foreground/75 hover:bg-default/60 hover:text-foreground')}>
      <span className="size-4 grid place-items-center shrink-0 [&>svg]:size-4" aria-hidden>{icon}</span>
      <span className="flex-1 truncate">{label}</span>
      {!!badge && (
        <span className="min-w-5 h-5 px-1.5 rounded-full text-[11px] font-semibold grid place-items-center text-white" style={{ background: 'var(--notif)' }}>
          {badge}<span className="sr-only"> unread</span>
        </span>
      )}
    </a>
  );
}

export function useUnread() {
  const { role, route } = useNav();
  if ((route.q.get('empty') && route.path[0] === 'notifications') || route.q.get('who') === 'new') return 0;
  return notifications.filter((n) => n.unread && (role === 'owner' || !['update', 'host'].includes(n.kind))).length;
}

export function useEffectiveRole(serverId?: string) {
  const { role } = useNav();
  const s = servers.find((x) => x.id === serverId);
  if (s?.id === 'sam') return 'player' as const;
  return role;
}

export function Sidebar() {
  const { route, role, openDialog } = useNav();
  const href = useHref();
  const p0 = route.path[0] ?? 'home';
  const me = useMe();
  const unread = useUnread();
  const ownsMachines = role === 'owner' && !me.isNew;
  const canInvite = can(role, 'invite') && !me.isNew;
  return (
    <aside className="hidden md:flex w-60 shrink-0 flex-col border-r border-border bg-surface-secondary/40 h-full">
      <div className="flex items-center gap-2.5 px-4 h-14">
        <Logo size={26} />
        <span className="text-[15px] font-semibold tracking-tight text-foreground">McManager</span>
      </div>
      <div className="px-3">
        <button type="button" onClick={() => openDialog('D-02')}
          className="w-full flex items-center gap-2 h-8 px-2.5 rounded-lg border border-border bg-surface text-sm text-muted hover:text-foreground outline-none focus-visible:ring-2 focus-visible:ring-focus">
          <Search className="size-4" aria-hidden /> Search
        </button>
      </div>
      <nav className="px-3 mt-3 space-y-0.5" aria-label="Main">
        <NavItem to="/home" icon={<Home />} label="Home" active={p0 === 'home'} />
        <NavItem to="/servers" icon={<LayoutGrid />} label="Servers" active={p0 === 'servers' || p0 === 's'} />
        {can(role, 'kick') && role !== 'moderator' && <NavItem to="/players" icon={<Users />} label="Players" active={p0 === 'players'} />}
        <NavItem to="/notifications" icon={<Bell />} label="Notifications" active={p0 === 'notifications'} badge={unread} />
      </nav>
      {ownsMachines && (
        <div className="px-3 mt-6">
          <div className="flex items-center justify-between px-2.5 mb-1">
            <span className="text-xs font-medium text-muted">Machines</span>
            <a href={href(isReal ? '/hello/pair' : '/connect/where')} aria-label="Add a computer" title="Add a computer" className="size-6 grid place-items-center rounded-md text-muted hover:bg-default hover:text-foreground">
              <Plus className="size-3.5" />
            </a>
          </div>
          <div className="space-y-0.5">
            {machines.filter((m) => m.mine).map((m) => ({ ...m, online: m.online && route.q.get('empty') !== 'off', unknown: route.q.get('state') === 'disconnected' && m.id === 'jordan-pc' })).map((m) => (
              <a key={m.id} href={href(`/machines/${m.id}`)} aria-current={route.path[1] === m.id ? 'page' : undefined}
                className={cx('flex items-center gap-2.5 rounded-lg px-2.5 h-8 text-sm', route.path[0] === 'machines' && route.path[1] === m.id ? 'bg-default text-foreground font-medium' : 'text-foreground/75 hover:bg-default/60')}>
                <ServerIcon className="size-4 text-muted" aria-hidden />
                <span className="flex-1 truncate">{m.name}</span>
                <span className={cx('size-2 rounded-full', m.unknown ? 'border border-dashed border-muted' : m.online ? 'bg-success' : 'border border-muted')} aria-hidden title={m.unknown ? 'Unknown, reconnecting' : undefined} /><span className="sr-only">{m.unknown ? 'unknown, reconnecting' : m.online ? 'online' : 'offline'}</span>
              </a>
            ))}
          </div>
        </div>
      )}
      <div className="flex-1" />
      {canInvite && (
        <div className="mx-3 mb-3 rounded-xl border border-border bg-surface p-3">
          <div className="text-sm font-medium text-foreground">Play with friends</div>
          <p className="text-xs text-muted mt-0.5 mb-2.5">{isReal ? 'Add friends by their Java name' : 'Invite links work for 48 hours'}</p>
          <Button size="sm" variant="secondary" fullWidth onPress={() => openDialog('D-30')}>
            <UserPlus className="size-4" /> Invite people
          </Button>
        </div>
      )}
      {isReal && <ConnLine />}
      <div className="px-3 pb-3 space-y-0.5">
        <NavItem to="/settings/account" icon={<Settings />} label="Settings" active={p0 === 'settings'} />
        <button type="button" onClick={() => openDialog('D-201')}
          className="w-full flex items-center gap-2.5 rounded-lg px-2 h-10 hover:bg-default/60 text-left outline-none focus-visible:ring-2 focus-visible:ring-focus">
          <Head name={me.java} color={me.color} size={24} ring />
          <span className="min-w-0 flex-1">
            <span className="block text-sm text-foreground truncate">{me.name}</span>
            <span className="block text-[11px] text-muted truncate">{me.java}</span>
          </span>
        </button>
      </div>
    </aside>
  );
}

function BottomBar() {
  const { route, openDialog } = useNav();
  const href = useHref();
  const unread = useUnread();
  const p0 = route.path[0] ?? 'home';
  const items = [
    { to: '/home', icon: <Home />, label: 'Home', on: p0 === 'home' },
    { to: '/servers', icon: <LayoutGrid />, label: 'Servers', on: p0 === 'servers' || p0 === 's' },
    { to: '/notifications', icon: <Bell />, label: 'Notifications', on: p0 === 'notifications', badge: unread },
  ];
  return (
    <nav aria-label="Main (phone)" className="md:hidden fixed bottom-0 inset-x-0 z-30 h-16 border-t border-border bg-surface flex pb-[env(safe-area-inset-bottom)]">
      {items.map((it) => (
        <a key={it.to} href={href(it.to)} aria-current={it.on ? 'page' : undefined} className={cx('relative flex-1 flex flex-col items-center justify-center gap-0.5 text-[11px] [&>svg]:size-5', it.on ? 'text-foreground font-medium' : 'text-muted')}>
          {it.icon}{it.label}
          {!!it.badge && <span className="absolute top-2 left-1/2 ml-1.5 min-w-4 h-4 px-1 rounded-full text-[10px] font-semibold grid place-items-center text-white" style={{ background: 'var(--notif)' }}>{it.badge}<span className="sr-only"> unread</span></span>}
        </a>
      ))}
      <button type="button" onClick={() => openDialog('D-03')} className={cx('flex-1 flex flex-col items-center justify-center gap-0.5 text-[11px] [&>svg]:size-5', ['settings', 'players', 'machines'].includes(p0) ? 'text-foreground font-medium' : 'text-muted')}>
        <MoreHorizontal />More
      </button>
    </nav>
  );
}

function TopBar() {
  const { route, openDialog } = useNav();
  const p0 = route.path[0] ?? 'home';
  const title = p0 === 's' ? 'Server' : p0 === 'notifications' ? 'Notifications' : p0 === 'servers' ? 'Servers' : p0 === 'settings' ? 'Settings' : p0 === 'machines' ? 'Machine' : p0 === 'players' ? 'Players' : 'Home';
  return (
    <header className="md:hidden sticky top-0 z-20 h-12 flex items-center gap-2 px-4 border-b border-border bg-surface/95 backdrop-blur">
      <Logo size={22} />
      <span className="flex-1 text-[15px] font-semibold">{title}</span>
      <button type="button" aria-label="Search" onClick={() => openDialog('D-02')} className="size-9 grid place-items-center rounded-lg hover:bg-default"><Search className="size-5" /></button>
    </header>
  );
}

/** Prototype-only controls (hidden in screenshots with ?shot=1). */
function ProtoBar() {
  const { route, role, setRole, theme, setTheme } = useNav();
  const href = useHref();
  if (route.q.get('shot') || isReal) return null;
  return (
    <div className="fixed bottom-3 right-3 z-50 flex items-center gap-1 rounded-full border border-border bg-surface/95 backdrop-blur px-1.5 py-1 shadow-lg text-xs">
      <span className="px-2 text-muted">Prototype · view as</span>
      {(['owner', 'admin', 'moderator', 'player'] as const).map((r) => (
        <button key={r} type="button" onClick={() => setRole(r)}
          className={cx('px-2.5 h-7 rounded-full capitalize', role === r ? 'bg-foreground text-background' : 'hover:bg-default')}>{r}</button>
      ))}
      <button type="button" aria-label="Toggle dark mode" onClick={() => setTheme(theme === 'dark' ? 'light' : 'dark')} className="size-7 grid place-items-center rounded-full hover:bg-default">
        {theme === 'dark' ? <Sun className="size-3.5" /> : <Moon className="size-3.5" />}
      </button>
      <a href={href('/gallery')} aria-label="All screens" className="size-7 grid place-items-center rounded-full hover:bg-default"><Rows3 className="size-3.5" /></a>
    </div>
  );
}

export function Shell({ children, wide }: { children: ReactNode; wide?: boolean }) {
  return (
    <div className="flex h-full bg-background">
      <Sidebar />
      <main className="flex-1 min-w-0 overflow-y-auto pb-20 md:pb-0" id="main">
        <TopBar />
        <div className={cx('mx-auto px-4 md:px-8 py-5 md:py-8', wide ? 'max-w-none' : 'max-w-[1600px]')}>{children}</div>
      </main>
      <BottomBar />
      <ProtoBar />
    </div>
  );
}

export function Bare({ children }: { children: ReactNode }) {
  return <div className="h-full bg-background">{children}<ProtoBar /></div>;
}

/** Centered layout for onboarding / join / setup flows. */
export function Onboard({ children, step, total, back, width = 'max-w-[640px]', aside }: {
  children: ReactNode; step?: number; total?: number; back?: string; width?: string; aside?: ReactNode;
}) {
  const href = useHref();
  return (
    <div className="min-h-full bg-background flex flex-col">
      <header className="flex items-center justify-between px-6 h-16">
        <div className="flex items-center gap-2.5">
          <Logo size={26} />
          <span className="text-[15px] font-semibold tracking-tight">McManager</span>
        </div>
        {step && total ? (
          <div className="flex items-center gap-3 text-xs text-muted">
            <span>Step {step} of {total}</span>
            <div className="flex gap-1" aria-hidden>
              {Array.from({ length: total }, (_, i) => <span key={i} className={cx('h-1 w-6 rounded-full', i < step ? 'bg-accent' : 'bg-default')} />)}
            </div>
          </div>
        ) : <span />}
      </header>
      <div className="flex-1 flex items-start justify-center px-6 pb-16 pt-6 md:pt-12">
        <div className={cx('w-full', width)}>
          {back && <a href={href(back)} className="inline-flex items-center text-sm text-muted hover:text-foreground mb-6 gap-1"><ChevronLeft className="size-4" aria-hidden />Back</a>}
          {children}
        </div>
        {aside}
      </div>
      <ProtoBar />
    </div>
  );
}

/* SH-STATUS: one quiet line about the connection to the background service. */
function ConnLine() {
  useLive();
  const t = conn.at ? new Date(conn.at).toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' }) : null;
  return (
    <div className="px-5 pb-2 flex items-center gap-1.5 text-[11px] text-muted" title={conn.why ?? 'McManager’s background service on this PC'}>
      <span className={cx('size-1.5 rounded-full', conn.ok ? 'bg-success' : 'bg-danger')} aria-hidden />
      <span className="truncate">{conn.ok ? `Connected · updated ${t}` : t ? `Not connected since ${t}` : 'Connecting…'}</span>
    </div>
  );
}
