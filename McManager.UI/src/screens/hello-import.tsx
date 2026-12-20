/* Bring in a world or server you already have (desktop app). Same look as setup: form left, Minecraft scene right. */
import { Button, Spinner } from '@heroui/react';
import { AlertTriangle, Check, Folder } from 'lucide-react';
import { useEffect, useState } from 'react';
import { PixelIcon } from '../components/art';
import { cx } from '../components/ui';
import { servers, type IconKind } from '../data/mock';
import { useNav } from '../lib/router';
import { host, localWorlds, pickFolder, type ImportScan, type LocalWorld, type Machine } from '../real/api';
import { MultiplayerStageMC } from './hello-scenes';
import { Frame, ICONS, Title } from './hello';

const ago = (ms: number) => {
  const d = (Date.now() - ms) / 86400000;
  return d < 1 ? 'Played today' : d < 2 ? 'Played yesterday' : d < 30 ? `Played ${Math.floor(d)} days ago` : `Played ${new Date(ms).toLocaleDateString(undefined, { month: 'short', year: 'numeric' })}`;
};
const LOADER: Record<string, string> = { singleplayer: 'Single-player world', fabric: 'Fabric server', vanilla: 'Minecraft server', paper: 'Paper server', forge: 'Forge server', neoforge: 'NeoForge server', quilt: 'Quilt server' };

export function HelloImport() {
  const { go } = useNav();
  const [worlds, setWorlds] = useState<LocalWorld[] | null>(null);
  const [path, setPath] = useState('');
  const [scan, setScan] = useState<ImportScan | null>(null);
  const [scanning, setScanning] = useState(false);
  const [name, setName] = useState('');
  const [icon, setIcon] = useState<IconKind>('grass');
  const [on, setOn] = useState('this-pc');
  const [others, setOthers] = useState<Machine[]>([]);
  const [typed, setTyped] = useState('');

  useEffect(() => { localWorlds().then(setWorlds).catch(() => setWorlds([])); host.machines().then((m) => setOthers(m.filter((x) => x.online))).catch(() => {}); }, []);

  const choose = async (p: string, label?: string) => {
    setPath(p); setScan(null); setScanning(true);
    try {
      const s = await host.scan(p, on === 'this-pc' ? null : on);
      setScan(s);
      if (!name || name === label) setName((label ?? p.split(/[\\/]/).filter(Boolean).pop() ?? 'My server').slice(0, 32));
    } catch (e) { setScan({ kind: 'none', loader: '', levelName: '', mods: 0, sizeMb: 0, notes: [], problem: String(e).replace(/^Error: /, '') }); }
    setScanning(false);
  };

  const ok = scan && scan.kind !== 'none' && !scan.problem && name.trim().length >= 3;
  const remote = on !== 'this-pc';
  const tile = 'rounded-xl border px-3 py-2.5 text-left transition-colors outline-none focus-visible:ring-2 focus-visible:ring-focus';

  return (
    <Frame step={1} back={servers.length ? "/servers" : "/hello/server"} stage={<MultiplayerStageMC name={name || 'Your world'} icon={icon} max={10} />}>
      <Title sub="Your world, players and settings come along. The original folder isn't changed">Bring in a world</Title>
      <div className="space-y-6">
        {others.length > 0 && (
          <div>
            <div className="text-sm font-medium mb-2" id="imp-where">Where should it run?</div>
            <div className="grid grid-cols-2 sm:grid-cols-3 gap-2" role="radiogroup" aria-labelledby="imp-where">
              {[{ id: 'this-pc', name: 'This PC' }, ...others].map((m) => (
                <button key={m.id} type="button" role="radio" aria-checked={on === m.id} onClick={() => { setOn(m.id); setPath(''); setScan(null); }}
                  className={cx(tile, on === m.id ? 'border-foreground bg-surface' : 'border-border hover:bg-default/40')}>
                  <div className="text-sm font-medium truncate">{m.name}</div>
                </button>
              ))}
            </div>
          </div>
        )}

        {!remote ? (
          <div>
            <div className="flex items-center justify-between mb-2">
              <div className="text-sm font-medium" id="imp-list">Your single-player worlds</div>
              <Button size="sm" variant="secondary" onPress={async () => { const p = await pickFolder(); if (p) choose(p); }}><Folder className="size-3.5" />Choose a folder</Button>
            </div>
            {worlds === null ? <div className="h-24 grid place-items-center"><Spinner size="sm" /></div>
              : worlds.length === 0 ? <p className="text-sm text-muted">No worlds found in the usual places. Choose the folder of a world or a server instead</p>
              : (
                <ul className="max-h-[232px] overflow-auto rounded-xl border border-border divide-y divide-border" role="radiogroup" aria-labelledby="imp-list">
                  {worlds.map((w) => (
                    <li key={w.path}>
                      <button type="button" role="radio" aria-checked={path === w.path} onClick={() => choose(w.path, w.name)}
                        className={cx('w-full flex items-center gap-3 px-3 py-2.5 text-left transition-colors outline-none focus-visible:bg-default/60', path === w.path ? 'bg-default/70' : 'hover:bg-default/40')}>
                        <div className="flex-1 min-w-0">
                          <div className="text-sm font-medium truncate">{w.name}</div>
                          <div className="text-xs text-muted truncate">{w.launcher} · {ago(w.modified)}</div>
                        </div>
                        {path === w.path && <Check className="size-4 shrink-0" aria-hidden />}
                      </button>
                    </li>
                  ))}
                </ul>
              )}
            {path && !worlds?.some((w) => w.path === path) && <div className="mt-2 rounded-lg bg-default/60 px-3 py-2 font-mono text-xs break-all">{path}</div>}
          </div>
        ) : (
          <form className="flex gap-2 items-end" onSubmit={(e) => { e.preventDefault(); if (typed.trim()) choose(typed.trim()); }}>
            <label className="flex-1 text-sm">
              <span className="block font-medium mb-1.5">Folder on that computer</span>
              <input value={typed} onChange={(e) => setTyped(e.target.value)} placeholder="D:\Minecraft\survival"
                className="w-full h-10 rounded-lg border border-[var(--field-border)] bg-surface px-2.5 text-sm font-mono outline-none focus-visible:ring-2 focus-visible:ring-focus" />
            </label>
            <Button type="submit" variant="secondary" isDisabled={!typed.trim()}>Look</Button>
          </form>
        )}

        {scanning && <div className="flex items-center gap-2 text-sm text-muted"><Spinner size="sm" />Looking inside…</div>}
        {scan && (scan.problem || scan.kind === 'none'
          ? <div className="flex gap-2.5 rounded-xl bg-default/60 px-3.5 py-3 text-sm"><AlertTriangle className="size-4 mt-0.5 shrink-0 text-warning" aria-hidden /><span>{scan.problem ?? 'Nothing to bring in here'}</span></div>
          : (
            <div className="rounded-xl bg-default/60 px-3.5 py-3 text-sm space-y-1">
              <div><span className="font-medium">{LOADER[scan.loader] ?? 'Minecraft server'}</span><span className="text-muted"> · Minecraft {scan.minecraft} · {scan.sizeMb >= 1024 ? `${(scan.sizeMb / 1024).toFixed(1)} GB` : `${scan.sizeMb} MB`}</span></div>
              {scan.notes.map((n) => <div key={n} className="text-muted">{n}</div>)}
              <div className="text-muted">Runs on Fabric with speed mods. Close Minecraft first if this world is open</div>
            </div>
          ))}

        {scan && !scan.problem && scan.kind !== 'none' && (
          <>
            <div>
              <label htmlFor="iname" className="text-sm font-medium mb-2 block">Server name</label>
              <input id="iname" value={name} maxLength={32} onChange={(e) => setName(e.target.value)}
                className="w-full h-12 rounded-xl border border-[var(--field-border)] bg-surface px-3 text-[17px] outline-none focus-visible:ring-2 focus-visible:ring-focus" />
            </div>
            <div>
              <div className="text-sm font-medium mb-2" id="iicon">Icon</div>
              <div className="flex gap-2" role="radiogroup" aria-labelledby="iicon">
                {ICONS.map((k) => (
                  <button key={k} type="button" role="radio" aria-checked={icon === k} aria-label={k} onClick={() => setIcon(k)}
                    className={cx('rounded-xl p-1 transition-[box-shadow,transform] active:scale-95 outline-none focus-visible:ring-2 focus-visible:ring-focus', icon === k ? 'ring-2 ring-foreground' : 'ring-1 ring-transparent hover:ring-border')}>
                    <PixelIcon kind={k} size={40} />
                  </button>
                ))}
              </div>
            </div>
          </>
        )}
      </div>
      <Button variant="primary" size="lg" className="mt-8 self-start" isDisabled={!ok}
        onPress={() => go(`/hello/build?from=${encodeURIComponent(path)}&name=${encodeURIComponent(name.trim())}&icon=${icon}${remote ? `&on=${on}` : ''}`)}>Bring it in</Button>
    </Frame>
  );
}
