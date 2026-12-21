import { Toast, toast } from '@heroui/react';
import { toggleFullscreen } from './real/fullscreen';
import { useEffect, type ComponentType } from 'react';
import { useNav, useHref } from './lib/router';
import { MANIFEST } from './manifest';
import { Shell } from './components/Shell';
import { PageHeader } from './components/ui';
import { GlobalPlayersScreen, HomeScreen, NotificationsScreen, ServersScreen } from './screens/home';
import { ActivityScreen, ConsoleScreen, FilesScreen, OverviewScreen, PerformanceScreen, StatsScreen } from './screens/server';
import { BackupsScreen, DestinationsScreen, MapScreen, ModsScreen, PlayersScreen, PruneDoneScreen, PruneScreen, WorldScreen } from './screens/server2';
import { AppSettingsScreen, ConsolePlayersScreen, MachineScreen, MoveScreen, RestoreFromBackupScreen, ServerSettingsScreen } from './screens/settings';
import { HelloBuild, HelloHost, HelloLive, HelloPair, HelloServer, HelloWelcome, HelloYou } from './screens/hello';
import { HelloAsk, asking, useHostLinks } from './real/RealHosting';
import { RealBoot, RealServer } from './screens/hello-real';
import { HelloImport } from './screens/hello-import';
import { AskParentScreen, CheckPcScreen, FirstServerScreen, InstallScreen, InviteLinksScreen, MachineAddedScreen, NoMinecraftScreen, SetupScreen, StartScreen, WelcomeScreen, WhereScreen } from './screens/onboarding';
import { CreateWizard, CreatingScreen, ImportFolderScreen, ImportPlayersScreen, ReadyScreen } from './screens/create';
import { ConnectScreen, ConsoleJoinScreen, EnterCodeScreen, InvitePageScreen, InvitedScreen, IphoneScreen, JoinedScreen } from './screens/join';
import { StatesScreen } from './screens/states';
import { liveReady, refreshNow, useLive } from './real/live';
import { isReal } from './real/api';
import { servers } from './data/mock';
import { Spinner } from '@heroui/react';
import * as A from './dialogs/a';
import * as B from './dialogs/b';

declare global { interface Window { __MANIFEST__?: typeof MANIFEST } }

const DIALOGS: Record<string, ComponentType> = {
  'D-01': A.D01, 'D-10': A.D10, 'D-12': A.D12, 'D-13': A.D13, 'D-20x': A.D20x, 'D-30': A.D30, 'D-31': A.D31, 'D-41': A.D41,
  'D-50': A.D50, 'D-51': A.D51, 'D-52': A.D52, 'D-70': A.D70, 'D-71': A.D71, 'D-72': A.D72, 'D-152': A.D152,
  'D-80': A.D80, 'D-81': A.D81, 'D-82': A.D82, 'D-91': A.D91, 'D-92': A.D92, 'D-100': A.D100, 'D-101': A.D101,
  'D-110': B.D110, 'D-111': B.D111, 'D-112': B.D112, 'D-113': B.D113, 'D-114': B.D114, 'D-120': B.D120, 'D-121': B.D121, 'D-122': B.D122,
  'D-131': B.D131, 'D-132': B.D132, 'D-150': B.D150, 'D-151': B.D151, 'D-160': B.D160, 'D-161': B.D161, 'D-162': B.D162, 'D-172': B.D172,
  'D-180': B.D180, 'D-181': B.D181, 'D-182': B.D182, 'D-190': B.D190, 'D-201': B.D201, 'D-202': B.D202, 'D-203': B.D203, 'D-02': B.D02, 'D-03': B.D03,
};

function serverScreen(tab: string, sub?: string): ComponentType {
  if (tab === 'backups' && sub === 'destinations') return DestinationsScreen;
  if (tab === 'world' && sub === 'prune') return PruneScreen;
  if (tab === 'world' && sub === 'prune-done') return PruneDoneScreen;
  if (tab === 'settings' && sub === 'console-players') return ConsolePlayersScreen;
  return ({ overview: OverviewScreen, console: ConsoleScreen, performance: PerformanceScreen, activity: ActivityScreen, stats: StatsScreen,
    players: PlayersScreen, mods: ModsScreen, backups: BackupsScreen, map: MapScreen, world: WorldScreen, files: FilesScreen, settings: ServerSettingsScreen } as Record<string, ComponentType>)[tab] ?? OverviewScreen;
}

function resolve(path: string[]): ComponentType {
  const [a, b, c, d] = path;
  switch (a) {
    case 'home': return HomeScreen;
    case 'servers': return ServersScreen;
    case 'players': return GlobalPlayersScreen;
    case 'notifications': return NotificationsScreen;
    case 's': return serverScreen(c ?? 'overview', d);
    case 'machines': return MachineScreen;
    case 'settings': return AppSettingsScreen;
    case 'real': return b === 'server' ? RealServer : RealBoot;
    case 'hello': return ({ you: HelloYou, server: HelloServer, build: HelloBuild, live: HelloLive, pair: HelloPair, host: HelloHost, import: HelloImport, ask: HelloAsk } as Record<string, ComponentType>)[b] ?? HelloWelcome;
    case 'welcome': return WelcomeScreen;
    case 'no-minecraft': return NoMinecraftScreen;
    case 'ask-parent': return AskParentScreen;
    case 'start': return StartScreen;
    case 'host': return ({ check: CheckPcScreen, install: InstallScreen, 'invite-links': InviteLinksScreen, first: FirstServerScreen } as Record<string, ComponentType>)[b] ?? CheckPcScreen;
    case 'connect': return ({ where: WhereScreen, setup: SetupScreen, added: MachineAddedScreen } as Record<string, ComponentType>)[b] ?? WhereScreen;
    case 'create': if (isReal) return HelloServer; return b === 'progress' ? CreatingScreen : b === 'ready' ? ReadyScreen : CreateWizard;
    case 'import': if (isReal) return HelloImport; return b === 'players' ? ImportPlayersScreen : ImportFolderScreen;
    case 'join': return ({ code: EnterCodeScreen, invited: InvitedScreen, connect: ConnectScreen, welcome: JoinedScreen } as Record<string, ComponentType>)[b] ?? EnterCodeScreen;
    case 'invite-page': return InvitePageScreen;
    case 'iphone': return IphoneScreen;
    case 'console-join': return ConsoleJoinScreen;
    case 'move': return MoveScreen;
    case 'restore-backup': return RestoreFromBackupScreen;
    case 'states': return StatesScreen;
    case 'toasts': return ToastsScreen;
    case 'gallery': return Gallery;
    default: return HomeScreen;
  }
}

function ToastsScreen() {
  useEffect(() => {
    toast.success('Ender_Wren joined with invite 8KD-W3P', { description: 'Maple Valley SMP · they can play now' });
    toast('Updating Maple Valley SMP…', { description: 'Backup done · installing 3 mods · restart next', timeout: 0, isLoading: true } as Parameters<typeof toast>[1]);
    toast('MossyMiner was muted for 10 minutes', { actionProps: { children: 'Undo', variant: 'tertiary' } });
  }, []);
  return <Shell><PageHeader title="Toasts" sub="T-30 member joined · T-80 update progress (stays until done) · undo toast after kick, mute or role change. Bottom right, at most 3." /></Shell>;
}

function Gallery() {
  const href = useHref();
  window.__MANIFEST__ = MANIFEST;
  const groups = [...new Set(MANIFEST.map((m) => m.group))];
  return (
    <Shell>
      <PageHeader title="All screens" sub={`${MANIFEST.length} screens, dialogs and states from UX-FLOWS.md. Use the bar at the bottom right to switch role and theme.`} />
      <div className="columns-1 md:columns-2 xl:columns-3 gap-6">
        {groups.map((g) => (
          <section key={g} className="break-inside-avoid mb-6">
            <h2 className="text-sm font-semibold mb-2">{g}</h2>
            <ul className="rounded-2xl border border-border bg-surface divide-y divide-border">
              {MANIFEST.filter((m) => m.group === g).map((m) => (
                <li key={m.id}><a href={href(m.url)} className="flex items-center gap-3 px-4 py-2 text-sm hover:bg-default/50"><span className="font-mono text-xs text-muted w-24 shrink-0">{m.id}</span><span className="truncate">{m.name}</span></a></li>
              ))}
            </ul>
          </section>
        ))}
      </div>
    </Shell>
  );
}

export function App() {
  const { route } = useNav();
  useLive(); // desktop app: re-render when real data arrives
  useHostLinks(); // a friend's host link clicked in the browser
  const Screen = resolve(route.path);
  const d = route.q.get('d');
  const Dialog = d ? DIALOGS[d] : null;
  useEffect(() => { window.__MANIFEST__ = MANIFEST; }, []);
  useEffect(() => {
    const on = (e: KeyboardEvent) => {
      // F5 / Ctrl+R: fetch fresh data instead of reloading the whole app.
      if (isReal && e.key === 'F11') { e.preventDefault(); void toggleFullscreen(); return; }
      if (isReal && (e.key === 'F5' || ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'r'))) { e.preventDefault(); refreshNow().then(() => toast('Up to date', { timeout: 1500 })); return; }
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); window.location.hash = window.location.hash.replace(/[?&]d=[^&]*/, '') + (window.location.hash.includes('?') ? '&' : '?') + 'd=D-02'; } };
    window.addEventListener('keydown', on);
    return () => window.removeEventListener('keydown', on);
  }, []);
  // Desktop app: dashboard pages wait for the first real data; with no servers yet, go make one.
  const setup = ['real', 'hello', 'gallery'].includes(route.path[0]);
  useEffect(() => { if (isReal && !setup && liveReady() && servers.length === 0 && !asking.get()) window.location.hash = '#/hello/server'; });
  if (isReal && !setup && (!liveReady() || servers.length === 0)) return <div className="h-full grid place-items-center"><Spinner /></div>;
  return (
    <>
      <Screen key={route.path.join('/')} />
      {Dialog && <Dialog key={d + (route.q.get('dx') ?? '') + (route.q.get('ds') ?? '')} />}
      <Toast.Provider placement="bottom end" maxVisibleToasts={3} isExpanded={route.path[0] === 'toasts'} />
    </>
  );
}
