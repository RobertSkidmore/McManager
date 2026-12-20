import { Button, Checkbox, Chip, Label, SearchField, Slider, toast } from '@heroui/react';
import { useEffect, useState } from 'react';
import type { ReactNode } from 'react';
import { AlertTriangle, Check, Folder, Globe, Home as HomeIcon, Loader2, Pencil, Play, Plus, Router, Server as ServerIcon, Upload, UserPlus, Wifi, X } from 'lucide-react';
import { useNav } from '../lib/router';
import { machines, type IconKind } from '../data/mock';
import { Head, MapView, PixelIcon, Logo } from '../components/art';
import { Callout, Choice, CopyField, Field, KV, Panel, Sel, Seg, SettingRow, Steps, Sw, Toggle, cx } from '../components/ui';
import { Onboard } from '../components/Shell';

const STEPS = ['Basics', 'Game', 'World', 'Size', 'Mods', 'How friends connect', 'Review'];

function Rail({ step }: { step: number }) {
  const { go } = useNav();
  return (
    <ol className="space-y-1" aria-label="Steps">
      {STEPS.map((s, i) => {
        const n = i + 1, done = n < step, cur = n === step;
        return (
          <li key={s}>
            <button type="button" disabled={n > step} onClick={() => go(`/create?step=${n}`)} aria-current={cur ? 'step' : undefined}
              className={cx('w-full flex items-center gap-3 h-9 px-2 rounded-lg text-sm text-left', cur ? 'bg-default font-medium text-foreground' : done ? 'text-foreground hover:bg-default/60' : 'text-muted')}>
              <span className={cx('size-5 rounded-full grid place-items-center text-[11px] font-semibold shrink-0', done ? 'bg-success text-white' : cur ? 'border-2 border-accent text-accent' : 'border border-border')} aria-hidden>{done ? <Check className="size-3" strokeWidth={3} /> : n}</span>
              {s}
            </button>
          </li>
        );
      })}
    </ol>
  );
}

const ICONS: IconKind[] = ['grass', 'island', 'creative', 'stone', 'nether', 'snow'];

export function CreateWizard() {
  const { route, go, openDialog, role } = useNav();
  const step = Math.min(7, Math.max(1, Number(route.q.get('step') ?? 1)));
  const v = route.q.get('v');
  const [icon, setIcon] = useState<IconKind>('snow');
  const [machine, setMachine] = useState(v === 'direct' ? 'oracle' : 'jordan-pc');
  const [type, setType] = useState('fabric');
  const [world, setWorld] = useState(v === 'import' || v === 'uploaded' || v === 'refused' || v === 'bedrock' ? 'import' : 'new');
  const [mods, setMods] = useState(v === 'pick' ? 'pick' : 'perf');
  const [conn, setConn] = useState(v === 'port' ? 'port' : v === 'direct' ? 'direct' : 'playit');
  const linking = step === 6 && conn === 'playit' && v !== 'linked';
  const uploading = step === 3 && world === 'import' && v === 'import';
  const [players, setPlayers] = useState(10);
  const [eula, setEula] = useState(false);
  useEffect(() => {
    const on = (e: KeyboardEvent) => { if (e.key === 'Escape' && !route.q.get('d')) openDialog('D-20x'); };
    window.addEventListener('keydown', on);
    return () => window.removeEventListener('keydown', on);
  }, [route, openDialog]);

  const body: Record<number, ReactNode> = {
    1: (
      <div className="space-y-6">
        <Field label="Server name" defaultValue="Winter SMP" desc="3 to 32 characters. Friends see this." />
        <div>
          <Label className="text-sm font-medium">Icon</Label>
          <div className="grid grid-cols-4 sm:flex sm:flex-wrap gap-2 mt-2 w-fit" role="radiogroup" aria-label="Icon">
            {ICONS.map((k) => (
              <button key={k} type="button" role="radio" aria-checked={icon === k} aria-label={k} onClick={() => setIcon(k)} className={cx('rounded-xl p-1 border-2', icon === k ? 'border-accent' : 'border-transparent hover:border-border')}><PixelIcon kind={k} size={40} /></button>
            ))}
            <button type="button" className="size-12 rounded-xl border border-dashed border-border grid place-items-center text-muted hover:text-foreground" aria-label="Upload a 64 by 64 picture"><Upload className="size-4" /></button>
          </div>
        </div>
        <div>
          <Label className="text-sm font-medium">Machine</Label>
          <div className="space-y-2 mt-2">
            {machines.filter((m) => (role === 'owner' ? m.mine : m.id === 'jordan-pc')).map((m) => (
              <Choice key={m.id} title={m.name} selected={machine === m.id} onPress={() => setMachine(m.id)} disabled={!m.online}
                desc={m.online ? (role === 'owner' ? `${(m.memTotal - m.memUsed).toFixed(1)} GB memory free · ${m.diskTotal - m.diskUsed} GB disk free` : 'Jordan lets you use up to 8 GB of memory here') : undefined}
                disabledReason={!m.online ? `Off since ${m.lastSeen}` : undefined} />
            ))}
          </div>
        </div>
      </div>
    ),
    2: (
      <div className="space-y-6">
        <div>
          <Sel label="Minecraft version" defaultKey={v === 'snap' ? '26.4-pre2' : '26.3'} items={[...(v === 'snap' ? [{ id: '26.4-pre2', label: '26.4 Pre-release 2 (test version)' }] : []), { id: '26.3', label: '26.3 (latest)' }, { id: '26.2', label: '26.2' }, { id: '26.1', label: '26.1' }]} />
          <SettingRow title="Show test versions" desc="Snapshots and pre-releases. Worlds can break."><Toggle label="Show test versions" defaultOn={v === 'snap'} /></SettingRow>
          {v === 'snap' && <Callout tone="warning" title="Test versions can damage worlds">Backed up before every start. Only the performance pack is checked.</Callout>}
        </div>
        <div className="space-y-2">
          <Choice title="Fabric" badge={<Chip size="sm" color="success" variant="soft">Recommended</Chip>} desc="Mods and the fastest server" selected={type === 'fabric'} onPress={() => setType('fabric')} />
          <Choice title="Paper" desc="Plugins like EssentialsX, WorldGuard and LuckPerms." selected={type === 'paper'} onPress={() => setType('paper')} />
          <Choice title="Vanilla" desc="Plain Minecraft, as Mojang makes it" selected={type === 'vanilla'} onPress={() => setType('vanilla')} />
        </div>
        <Panel><Sw label="Let Bedrock players join" desc="Phones, consoles and Windows Bedrock join too" defaultOn /></Panel>
      </div>
    ),
    3: (
      <div className="space-y-5">
        <Seg label="World" value={world} onChange={setWorld} items={[{ id: 'new', label: 'New world' }, { id: 'import', label: 'Import a world' }]} />
        {world === 'new' ? (
          <div className="grid sm:grid-cols-2 gap-4">
            <Field label="World seed (optional)" placeholder="Random" desc="Same seed, same world." />
            <Sel label="World type" items={[{ id: 'default', label: 'Normal' }, { id: 'large', label: 'Large biomes' }, { id: 'amp', label: 'Amplified' }, { id: 'flat', label: 'Flat' }]} />
            <Sel label="Difficulty" defaultKey="normal" items={[{ id: 'peaceful', label: 'Peaceful' }, { id: 'easy', label: 'Easy' }, { id: 'normal', label: 'Normal' }, { id: 'hard', label: 'Hard' }]} />
            <Sel label="Game mode" items={[{ id: 's', label: 'Survival' }, { id: 'c', label: 'Creative' }, { id: 'a', label: 'Adventure' }]} />
            <div className="sm:col-span-2 space-y-3"><Sw label="Hardcore" desc="One life. When you die, you can only watch." /><Sw label="Generate structures" desc="Villages, temples, strongholds…" defaultOn /></div>
          </div>
        ) : (
          <div className="space-y-3">
            <div className="rounded-2xl border-2 border-dashed border-border p-8 text-center">
              <Folder className="size-6 mx-auto text-muted" aria-hidden />
              <div className="text-sm font-medium mt-2">Drop a world folder or .zip here</div>
              <Button size="sm" variant="secondary" className="mt-3">Choose…</Button>
            </div>
            {v === 'refused' ? (
              <Callout tone="danger" title="This world is from 26.4">26.3 can’t open a newer world. Pick 26.4 in Game or another world.</Callout>
            ) : v === 'bedrock' ? (
              <Callout tone="danger" title="This is a Bedrock world">Pick a Java world folder. Bedrock players can still join.</Callout>
            ) : (
              <>
                <div className="rounded-2xl border border-border bg-surface px-4 py-3">
                  <div className="flex items-center justify-between text-sm"><span>Survival 2024.zip</span><span className="text-muted">{uploading ? '2.1 of 3.4 GB' : '3.4 GB · uploaded'}</span></div>
                  <div className="h-1.5 rounded-full bg-default mt-2 overflow-hidden"><div className={cx('h-full bg-accent rounded-full', uploading ? 'w-[62%]' : 'w-full')} /></div>
                  <div className="text-xs text-muted mt-1.5">If the upload stops, it picks up where it left off.</div>
                </div>
                <Callout tone="warning" title="This world is from 26.1">It’s upgraded to 26.3 for good. The original is kept.</Callout>
              </>
            )}
          </div>
        )}
      </div>
    ),
    4: (
      <div className="space-y-6">
        <div>
          <Slider value={players} onChange={(v) => setPlayers(v as number)} minValue={2} maxValue={40} className="w-full">
            <div className="flex justify-between"><Label>Players online at once</Label><Slider.Output /></div>
            <Slider.Track><Slider.Fill /><Slider.Thumb /></Slider.Track>
          </Slider>
          <p className="text-xs text-muted mt-1.5">Members can be more than this</p>
        </div>
        <div>
          <Slider defaultValue={Math.min(12, 2 + Math.ceil(players / 3))} minValue={2} maxValue={20} className="w-full">
            <div className="flex justify-between"><Label>Memory (GB)</Label><Slider.Output /></div>
            <Slider.Track><Slider.Fill /><Slider.Thumb /></Slider.Track>
          </Slider>
          <div className="relative h-4 mt-1" aria-hidden><span className="absolute text-[11px] text-muted -translate-x-full whitespace-nowrap border-r border-muted pr-1" style={{ left: `${((16 - 2) / 18) * 100}%` }}>Leaves enough for your PC</span></div>
          <p className="text-xs text-muted mt-1.5">{2 + Math.ceil(players / 3)} GB suits {players} players. Up to 16 GB is safe on Jordan’s PC</p>
        </div>
        <div>
          <Slider defaultValue={12} minValue={4} maxValue={32} className="w-full">
            <div className="flex justify-between"><Label>How far players can see</Label><Slider.Output>{({ state }) => `${state.values[0]} areas`}</Slider.Output></div>
            <Slider.Track><Slider.Fill /><Slider.Thumb /></Slider.Track>
          </Slider>
          <p className="text-xs text-muted mt-1.5">12 recommended (about 190 blocks). Higher needs more memory.</p>
        </div>
      </div>
    ),
    5: (
      <div className="space-y-3">
        <Choice title="Performance pack" badge={<Chip size="sm" color="success" variant="soft">Recommended</Chip>} desc="4 server-only mods for speed" selected={mods === 'perf'} onPress={() => setMods('perf')} />
        <Choice title="Nothing extra" desc="Just Fabric. You can add mods later." selected={mods === 'none'} onPress={() => setMods('none')} />
        <Choice title="Pick myself" desc="Each checked against 26.3" selected={mods === 'pick'} onPress={() => setMods('pick')} />
        {mods === 'pick' && (
          <div className="ml-4 pl-4 border-l-2 border-border py-1 space-y-2">
            <SearchField aria-label="Search mods" defaultValue="map"><SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Search mods for Fabric 26.3" /><SearchField.ClearButton /></SearchField.Group></SearchField>
            {[['Xaero’s Minimap', 'Players need it too', true], ['BlueMap', 'Only the server', true], ['JourneyMap', 'Not ready for 26.3 yet', false]].map(([n, d, ok]) => (
              <div key={n as string} className="flex items-center gap-3 rounded-xl border border-border px-3 py-2">
                <div className="flex-1 min-w-0"><div className="text-sm font-medium">{n}</div><div className="text-xs text-muted">{d}</div></div>
                <Button size="sm" variant="secondary" isDisabled={!ok}><Plus className="size-4" /> Add</Button>
              </div>
            ))}
          </div>
        )}
        <p className="text-sm text-muted pt-2">Players need: <span className="text-foreground">{mods === 'pick' ? 'Xaero’s Minimap, installed by Play' : 'nothing extra'}</span>.</p>
      </div>
    ),
    6: (
      <div className="space-y-3">
        <Choice icon={<Globe className="size-5 text-muted" />} title="playit.gg" badge={<Chip size="sm" color="success" variant="soft">Recommended</Chip>} desc={<>Free, no router changes. Addresses look like <span className="font-mono whitespace-nowrap">odd-name.joinmc.link</span>.</>} selected={conn === 'playit'} onPress={() => setConn('playit')} />
        {conn === 'playit' && (
          <div className="ml-4 pl-4 border-l-2 border-border py-1">
            {v === 'expired' ? (
              <Callout tone="warning" title="The browser approval timed out" action={<Button size="sm" variant="secondary">Try again</Button>}>Nothing changed. Approve within 10 minutes.</Callout>
            ) : v === 'elsewhere' ? (
              <Callout tone="info" title="This playit.gg account is already linked" action={<Button size="sm" variant="secondary">Use that account</Button>}>Also linked to Oracle Cloud. One account covers all machines.</Callout>
            ) : (
              <Steps items={[
                { label: 'Create a free account or continue as guest', state: 'done' },
                { label: 'Approve McManager in the browser', state: 'done' },
                v === 'linked' ? { label: 'Linked', state: 'done', detail: <span>Address: <span className="font-mono whitespace-nowrap">frosty-pine.joinmc.link</span></span> } : { label: 'Linking…', state: 'active', detail: 'Getting your addresses' },
              ]} />
            )}
          </div>
        )}
        <Choice icon={<Router className="size-5 text-muted" />} title="Port forwarding" desc="Your own address. Needs a router change." selected={conn === 'port'} onPress={() => setConn('port')} />
        {conn === 'port' && (
          <div className="ml-4 pl-4 border-l-2 border-border py-1 space-y-2 text-sm">
            <p>On your router, forward these to <span className="font-mono whitespace-nowrap">192.168.1.20</span>:</p>
            <ul className="text-sm space-y-1"><li className="font-mono">25565 TCP · Java</li><li className="font-mono">19132 UDP · Bedrock</li></ul>
            <div className="flex gap-2"><Button size="sm" variant="secondary" onPress={() => toast('Router guide', { description: 'Opens a step-by-step guide for common routers.' })}>Router guide…</Button><Button size="sm" variant="secondary" onPress={() => toast.success('Reachable from outside', { description: 'Java answered in 31 ms.' })}>Test now</Button></div>
          </div>
        )}
        {machine === 'oracle' && <Choice icon={<ServerIcon className="size-5 text-muted" />} title="Direct" desc="Oracle Cloud’s own address, 141.147.22.9. Fastest." selected={conn === 'direct'} onPress={() => setConn('direct')} />}
        <Choice icon={<Wifi className="size-5 text-muted" />} title="Only people on my Wi-Fi" desc="Nobody outside your home can join." selected={conn === 'lan'} onPress={() => setConn('lan')} />
        {machine !== 'oracle' && <p className="text-xs text-muted">Cloud machines with their own address can also use Direct</p>}
      </div>
    ),
    7: (
      <div className="space-y-4">
        <Panel title="Basics" action={<Button size="sm" variant="ghost" onPress={() => go('/create?step=1')}><Pencil className="size-3.5" /> Edit</Button>}><KV k="Name" v={<span className="inline-flex items-center gap-2"><PixelIcon kind={icon} size={20} />Winter SMP</span>} /><KV k="Machine" v="Jordan’s PC" /></Panel>
        <Panel title="Game and world" action={<Button size="sm" variant="ghost" onPress={() => go('/create?step=2')}><Pencil className="size-3.5" /> Edit</Button>}><KV k="Version" v="Fabric 26.3 · Bedrock players can join" /><KV k="World" v="New · Normal · Survival" /><KV k="Size" v={`${players} players · 6 GB`} /><KV k="Mods" v="Performance pack" /></Panel>
        <Panel title="Connection" action={<Button size="sm" variant="ghost" onPress={() => go('/create?step=6')}><Pencil className="size-3.5" /> Edit</Button>}><KV k="Friends connect with" v="playit.gg" /></Panel>
        <div ref={(el) => { if (el && v === 'records') setTimeout(() => el.scrollIntoView({ block: 'start' }), 50); }}>
        <Panel title="What this server records" sub="Shown to players before they join" action={<Button size="sm" variant="ghost" onPress={() => go(`/create?step=7&v=${v === 'records' ? '' : 'records'}`)}>{v === 'records' ? 'Done' : 'Change'}</Button>}>
          {v === 'records' ? (
            <div>
              <SettingRow title="Keep history for"><Seg label="Keep history for" value="30" items={[{ id: '7', label: '7 days' }, { id: '30', label: '30 days' }, { id: '90', label: '90 days' }]} /></SettingRow>
              <SettingRow title="Record private messages" desc="Off: private messages are never stored."><Toggle label="Record private messages" /></SettingRow>
              <SettingRow title="Players can see the live map"><Toggle label="Players can see the live map" defaultOn /></SettingRow>
            </div>
          ) : <ul className="text-sm space-y-1"><li>Public chat, blocks and items changed, where players go</li><li>Private messages: not recorded</li><li>Kept 30 days</li></ul>}
        </Panel></div>
      </div>
    ),
  };

  return (
    <div className="h-full flex flex-col bg-background">
      <header className="flex items-center gap-3 px-6 h-14 border-b border-border shrink-0">
        <Logo size={22} />
        <span className="font-semibold">New server</span>
        <div className="flex-1" />
        <Button variant="ghost" size="sm" onPress={() => openDialog('D-20x')}><X className="size-4" /> Close</Button>
      </header>
      <div className="flex-1 flex min-h-0">
        <aside className="hidden md:block w-64 border-r border-border p-4 shrink-0"><Rail step={step} /></aside>
        <main className="flex-1 overflow-y-auto">
          <div className="max-w-[620px] mx-auto px-6 py-10">
            <div className="md:hidden mb-4"><div className="text-xs text-muted mb-1.5">Step {step} of 7</div><div className="h-1 rounded-full bg-default overflow-hidden" role="progressbar" aria-valuemin={1} aria-valuemax={7} aria-valuenow={step} aria-label="Progress"><div className="h-full bg-accent rounded-full" style={{ width: `${(step / 7) * 100}%` }} /></div></div>
            <h1 className="text-2xl font-semibold tracking-tight mb-1">{STEPS[step - 1]}</h1>
            <p className="text-sm text-muted mb-6">{['Name it and pick where it runs', 'Which Minecraft, and who can join', 'Start fresh or bring a world', 'How busy it gets', 'Extras for the server', 'You can change this later', 'Check everything, then create'][step - 1]}</p>
            {body[step]}
          </div>
        </main>
      </div>
      <footer className="border-t border-border shrink-0 md:pl-64">
        <div className="max-w-[620px] mx-auto px-6 min-h-16 py-3 flex flex-wrap items-center gap-3">
        {step > 1 ? <Button variant="tertiary" onPress={() => go(`/create?step=${step - 1}`)}>Back</Button> : <span />}
        <div className="flex-1" />
        {step === 7 && (
          <Checkbox isSelected={eula} onChange={setEula}>
            <Checkbox.Content className="flex items-center gap-2.5"><Checkbox.Control><Checkbox.Indicator /></Checkbox.Control><span className="text-sm">I accept the <a href="https://aka.ms/MinecraftEULA" className="underline">Minecraft EULA</a></span></Checkbox.Content>
          </Checkbox>
        )}
        {(linking || uploading) && <span className="text-xs text-muted">{uploading ? 'Continue when the upload finishes' : 'Continue when linking finishes'}</span>}
        {step < 7 ? <Button variant="primary" isDisabled={linking || uploading || v === 'refused' || v === 'bedrock'} onPress={() => go(`/create?step=${step + 1}`)}>Continue</Button>
          : <Button variant="primary" isDisabled={!eula} onPress={() => go('/create/progress')}>Create server</Button>}
        </div>
      </footer>
    </div>
  );
}

/* S-21 Creating… */
export function CreatingScreen() {
  const { route, go, openDialog } = useNav();
  const fail = route.q.get('v') === 'fail';
  const restore = route.q.get('restore');
  return (
    <Onboard width="max-w-[880px]">
      <div className="grid md:grid-cols-[1fr_320px] gap-8 items-start">
        <div>
          <h1 className="text-[28px] font-semibold tracking-tight">{restore ? 'Bringing back Maple Valley SMP' : 'Creating Winter SMP'}</h1>
          <p className="text-[15px] text-muted mt-2 mb-6">{fail ? 'Nothing was left behind on Jordan’s PC' : 'About 3 minutes. You can leave this screen.'}</p>
          {!fail && <Button size="sm" variant="secondary" className="-mt-3 mb-6" onPress={() => go('/home')}>Go to Home</Button>}
          <Panel>
            <Steps items={fail ? [
              { label: 'Download Minecraft 26.3', state: 'done' }, { label: 'Add the performance pack', state: 'done' },
              { label: 'Make the world', state: 'done' }, { label: 'First start', state: 'error', detail: 'Not enough free memory for 6 GB.' }, { label: 'Connection test', state: 'todo' },
            ] : [
              { label: restore ? 'Unpack the backup' : 'Download Minecraft 26.3', state: 'done', detail: restore ? '6.8 GB' : '52 MB' },
              { label: restore ? 'Restore members and roles' : 'Add the performance pack', state: 'done' },
              { label: restore ? 'Check the world' : 'Make the world', state: 'active', detail: 'Drawing spawn… 64%' },
              { label: 'First start', state: 'todo' }, { label: 'Connection test', state: 'todo' },
            ]} />
          </Panel>
          {fail && (
            <>
              <Callout tone="danger" className="mt-4" title="The first start failed">
                Jordan’s PC has less free memory than when you started.
              </Callout>
              <div className="flex gap-2 mt-3"><Button variant="primary" onPress={() => go('/create/progress')}>Retry with 4 GB</Button><Button variant="secondary" onPress={() => openDialog('D-71', { dx: 'new', ds: 'crash' })}>Show details</Button></div>
            </>
          )}
        </div>
        <div className="rounded-2xl overflow-hidden border border-border aspect-square relative">
          <MapView w={32} h={32} seed={5} ariaLabel="Spawn area being drawn, about two thirds done" overlay={(x, y) => (x + y * 1.3 > 44 ? 'undrawn' : null)} />
          <div className="absolute left-3 bottom-3 rounded-md bg-black/70 text-white text-xs px-2 py-1">Spawn preview</div>
        </div>
      </div>
    </Onboard>
  );
}

/* S-22 Server ready */
export function ReadyScreen() {
  const { go, openDialog } = useNav();
  return (
    <Onboard width="max-w-[640px]">
      <div className="flex items-center gap-4 mb-6"><PixelIcon kind="snow" size={56} className="shrink-0" /><div className="flex items-center gap-2.5 flex-wrap"><h1 className="text-[28px] leading-tight font-semibold tracking-tight">Winter SMP is running</h1></div></div>
      <p className="text-[15px] text-muted mb-4">Connection test passed. Friends can join.</p>
      <div className="space-y-2"><CopyField label="Java" value="frosty-pine.joinmc.link" /><CopyField label="Bedrock address" value="frosty-br.playit.gg" /><CopyField label="Bedrock port" value="42611" /></div>
      <div className="flex flex-wrap gap-2 mt-8">
        <Button variant="primary" onPress={() => openDialog('D-30', { dx: 'maple' })}><UserPlus className="size-4" /> Invite people</Button>
        <Button variant="secondary" onPress={() => openDialog('D-50', { dx: 'maple' })}><Play className="size-4" /> Play now</Button>
        <Button variant="tertiary" onPress={() => go('/s/maple/overview')}>Go to server</Button>
      </div>
    </Onboard>
  );
}

/* S-23 Pick the server folder */
export function ImportFolderScreen() {
  const { go, route } = useNav();
  const nf = route.q.get('v') === 'notfound';
  return (
    <Onboard step={1} total={4} width="max-w-[640px]" back="/servers">
      <h1 className="text-[28px] font-semibold tracking-tight">Bring in a server you already have</h1>
      <p className="text-[15px] text-muted mt-2 mb-6">Pick its folder. Nothing is copied until you confirm.</p>
      <div className="grid sm:grid-cols-[1fr_auto] gap-3 items-end mb-4">
        <Sel label="On machine" items={[{ id: 'rs', label: 'Jordan’s PC' }, { id: 'oc', label: 'Oracle Cloud' }]} />
        <Button variant="secondary"><Folder className="size-4" /> Choose folder…</Button>
      </div>
      <div className="rounded-xl border border-border bg-default/40 px-4 py-2.5 font-mono text-[13px] mb-6 break-all">{nf ? 'D:\\Downloads' : 'D:\\Minecraft\\survival'}</div>
      {nf ? (
        <Callout tone="warning" title="No Minecraft server in this folder">Pick the folder that holds server.properties and the world.</Callout>
      ) : (
        <Panel title="What we found" sub="Folder: survival">
          <KV k="Version" v="Fabric 26.3" /><KV k="Mods" v="10 mods (all known)" /><KV k="Worlds" v="world · 6.8 GB" /><KV k="Allowed players" v="6 names" /><KV k="Operators" v="2" /><KV k="Bans" v="1" />
        </Panel>
      )}
      <div className="flex justify-end mt-6"><Button variant="primary" isDisabled={nf} onPress={() => go('/import/players')}>Continue</Button></div>
    </Onboard>
  );
}

/* S-24 Existing players */
export function ImportPlayersScreen() {
  const { go } = useNav();
  const list = [
    { n: 'Pi_Crafter', op: true, c: '#d75f27' }, { n: 'MossyMiner', c: '#7851b4' }, { n: 'TorchBearer', c: '#6ea93c' },
    { n: 'old_friend_99', c: '#9a958c' }, { n: 'Steve_K', op: true, c: '#4291a9' }, { n: 'LunaBlocks', c: '#ee864a' },
  ];
  return (
    <Onboard step={2} total={4} width="max-w-[640px]" back="/import/folder">
      <h1 className="text-[28px] font-semibold tracking-tight">People already on this server</h1>
      <p className="text-[15px] text-muted mt-2 mb-6">Kept names become <span className="text-foreground font-medium">pending members</span>: they can still play. Send each an invite to add them to McManager.</p>
      <Panel pad={false}>
        <ul className="divide-y divide-border">
          {list.map((p) => (
            <li key={p.n} className="flex items-center gap-3 px-5 py-3">
              <Head name={p.n} color={p.c} size={28} ring />
              <div className="flex-1 min-w-0"><div className="text-sm font-medium truncate">{p.n}</div><div className="text-xs text-muted">{p.op ? 'Operator on the old server' : 'Allowed player'}</div></div>
              <div className="w-36 max-sm:hidden">{p.op ? <Sel label={`Role for ${p.n}`} ariaOnly items={[{ id: 'admin', label: 'Admin' }, { id: 'mod', label: 'Moderator' }]} defaultKey={p.n === 'Steve_K' ? 'mod' : 'admin'} /> : <span className="text-sm text-muted pl-3">Player</span>}</div>
              <Seg label={`Keep ${p.n}`} items={[{ id: 'keep', label: 'Keep' }, { id: 'remove', label: 'Remove' }]} />
            </li>
          ))}
        </ul>
      </Panel>
      <p className="text-xs text-muted mt-3">1 ban carries over (GrieferGary).</p>
      <div className="flex justify-between mt-6">
        <Button variant="secondary" onPress={() => toast.success('6 invite links copied', { description: 'One per person, each works once.' })}>Copy invite links</Button>
        <Button variant="primary" onPress={() => go('/create?step=6&import=1')}>Continue</Button>
      </div>
    </Onboard>
  );
}


