/* The app's own Settings in the desktop app: only things that are real on this PC. */
import { getVersion } from '@tauri-apps/api/app';
import { Button } from '@heroui/react';
import { Laptop, Moon, Sun } from 'lucide-react';
import { useEffect, useState, type ReactNode } from 'react';
import { Face } from '../components/art';
import { Choice, CopyField, KV, Panel, SettingRow, Toggle, cx } from '../components/ui';
import { setFullscreen, useFullscreen } from './fullscreen';
import { servers } from '../data/mock';
import { useNav, useHref } from '../lib/router';
import { me as meStore } from './api';
import { check, raw } from './live';
import { Confirm, RealAlerts } from './RealTabs';

function Section({ title, children }: { title: string; children: ReactNode }) {
  return <section className="mb-8"><h2 className="text-base font-semibold mb-3">{title}</h2><Panel pad={false}><div className="px-5">{children}</div></Panel></section>;
}

export function RealAppSettings() {
  const { route, theme, setTheme, go } = useNav();
  const href = useHref();
  const cur = route.path[1] ?? 'account';
  const me = meStore.get();
  const [version, setVersion] = useState('');
  const [out, setOut] = useState(false);
  const full = useFullscreen();
  useEffect(() => { getVersion().then(setVersion).catch(() => {}); }, []);
  const items = [{ id: 'account', label: 'Account' }, { id: 'appearance', label: 'Appearance' }, { id: 'notifications', label: 'Notifications' }, { id: 'host', label: 'This PC as host' }, { id: 'about', label: 'About' }];
  const page = items.some((i) => i.id === cur) ? cur : 'account';
  const agentVersion = Object.values(raw).map((r) => r.status?.agentVersion).find(Boolean);
  const signOut = () => { localStorage.removeItem('mcm-me'); setOut(false); go('/hello'); };
  return (
    <div className="flex flex-col md:flex-row gap-8">
      <nav aria-label="Settings sections" className="md:w-48 shrink-0 flex md:flex-col gap-0.5 overflow-x-auto">
        {items.map((i) => (
          <a key={i.id} href={href(`/settings/${i.id}`)} aria-current={page === i.id ? 'page' : undefined}
            className={cx('px-3 h-8 rounded-lg text-sm flex items-center whitespace-nowrap', page === i.id ? 'bg-default font-medium text-foreground' : 'text-foreground/75 hover:bg-default/60')}>{i.label}</a>
        ))}
      </nav>
      <div className="flex-1 min-w-0 max-w-[760px]">
        {page === 'account' && <Section title="Account">
          <div className="flex items-center gap-4 py-4 border-b border-border">
            <Face src={me.face} name={me.mcName ?? 'You'} size={48} ring />
            <div className="flex-1 min-w-0"><div className="font-semibold">{me.mcName ?? 'You'}</div><div className="text-sm text-muted">{me.email ? `Microsoft account · ${me.email}` : 'Minecraft Java name'}</div></div>
            <Button size="sm" variant="secondary" onPress={() => go('/hello/you?next=settings')}>Change</Button>
          </div>
          <SettingRow title="Sign out" desc="Servers on this PC keep running"><Button size="sm" variant="secondary" onPress={() => setOut(true)}>Sign out…</Button></SettingRow>
        </Section>}
        {page === 'appearance' && <Section title="Appearance">
          <div className="py-4 grid grid-cols-3 gap-3">
            {([['system', 'System', <Laptop key="s" className="size-4" />], ['light', 'Light', <Sun key="l" className="size-4" />], ['dark', 'Dark', <Moon key="d" className="size-4" />]] as const).map(([id, l, ic]) => (
              <Choice key={id} title={<span className="inline-flex items-center gap-2">{ic}{l}</span>} selected={id === theme} onPress={() => setTheme(id === 'system' ? (matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light') : id)} />
            ))}
          </div>
          <SettingRow title="Full screen" desc="No window border or taskbar. F11 switches it too"><Toggle label="Full screen" isSelected={full} onChange={(v) => void setFullscreen(v)} /></SettingRow>
        </Section>}
        {page === 'notifications' && <div className="max-w-md"><RealAlerts ids={servers.map((s) => s.id)} /></div>}
        {page === 'host' && <Section title="This PC as host">
          <SettingRow title="Servers keep running in the background" desc="McManager’s host service starts with the computer, even when this window is closed"><span className="text-sm text-muted">On</span></SettingRow>
          <SettingRow title="Where servers are kept" desc={check ? `${check.dataDir} · ${Math.round(check.diskFreeMb / 1024)} GB free` : '…'}><span /></SettingRow>
          <SettingRow title="Memory on this PC" desc={check ? `${Math.round(check.memoryTotalMb / 1024)} GB in all · ${check.cores} processor cores` : '…'}><span /></SettingRow>
        </Section>}
        {page === 'about' && <Section title="About McManager">
          <SettingRow title="App"><span className="text-sm tabular-nums">{version || '…'}</span></SettingRow>
          {agentVersion && <SettingRow title="Server manager (agent)"><span className="text-sm tabular-nums">{agentVersion}</span></SettingRow>}
          <SettingRow title="System"><span className="text-sm">{check?.os ?? '…'}</span></SettingRow>
          {check?.dataDir && <SettingRow title="Log files" desc="Send these if something goes wrong"><div className="w-80 max-w-full"><CopyField value={`${check.dataDir}${check.dataDir.includes('\\') ? '\\' : '/'}logs`} label="Log folder" /></div></SettingRow>}
        </Section>}
        {page === 'about' && <Section title="Keyboard shortcuts">
          {KEYS.map(([k, what]) => (
            <SettingRow key={what} title={what}><span className="inline-flex gap-1">{k.map((x) => <kbd key={x} className="font-sans text-xs px-1.5 py-0.5 rounded-md border border-border bg-default">{x}</kbd>)}</span></SettingRow>
          ))}
        </Section>}
      </div>
      <aside className="hidden 2xl:block w-[340px] shrink-0 space-y-4">
        <Panel title="McManager"><KV k="Version" v={version || '…'} /><KV k="Servers here" v={String(servers.length)} /></Panel>
      </aside>
      {out && <Confirm title="Sign out?" body="Your servers keep running. Sign in again to manage them." action="Sign out" onCancel={() => setOut(false)} onConfirm={signOut} />}
    </div>
  );
}

const KEYS: [string[], string][] = [
  [['Ctrl', 'K'], 'Search and jump anywhere'],
  [['Ctrl', '1–9'], 'Open a server tab'],
  [['F5'], 'Get the latest numbers'],
  [['F11'], 'Full screen on or off'],
  [['Tab'], 'Finish a console command'],
  [['↑', '↓'], 'Earlier console commands'],
];
