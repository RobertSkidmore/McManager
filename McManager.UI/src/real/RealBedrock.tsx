/* Settings > Connection: let Bedrock players (phones, consoles, Windows Bedrock) join through Geyser + Floodgate. */
import { Button, Input, toast } from '@heroui/react';
import { useEffect, useState } from 'react';
import { CopyField, Panel, SettingRow, Toggle } from '../components/ui';
import { host, type Bedrock } from './api';

export function BedrockPanel({ id, running }: { id: string; running: boolean }) {
  const [b, setB] = useState<Bedrock | null>(null);
  const [busy, setBusy] = useState(false);
  const [tag, setTag] = useState('');
  const [adding, setAdding] = useState(false);
  useEffect(() => { host.bedrock(id).then(setB).catch(() => setB(null)); }, [id]);
  if (!b) return null;
  const set = async (on: boolean) => {
    setBusy(true);
    try { setB(await host.setBedrock(id, on)); toast.success(on ? 'Bedrock players can join' : 'Bedrock turned off', { description: running ? 'The server restarts to apply it' : undefined }); }
    catch (e) { toast.danger('Couldn’t change it', { description: String(e) }); }
    setBusy(false);
  };
  const allow = async () => {
    if (!tag.trim()) return;
    setAdding(true);
    try { await host.allowBedrock(id, tag.trim()); toast.success(`${tag.trim()} can join`); setTag(''); }
    catch (e) { toast.danger(`Couldn’t add ${tag.trim()}`, { description: String(e) }); }
    setAdding(false);
  };
  return (
    <Panel title="Bedrock players" sub="Phones, tablets, consoles and Minecraft for Windows">
      <SettingRow title="Let Bedrock players join" desc={b.available ? 'They sign in with Xbox and play alongside Java players' : `Not ready for Minecraft ${b.minecraft} yet. It usually follows within a few weeks`}>
        <Toggle label="Let Bedrock players join" isSelected={b.enabled} isDisabled={busy || (!b.available && !b.enabled)} onChange={set} />
      </SettingRow>
      {b.enabled && b.port && (
        <div className="py-4 space-y-3">
          <p className="text-sm text-muted">In Bedrock: Play › Servers › Add server. Enter the address and port</p>
          {b.publicAddress && <CopyField label="For friends (anywhere)" value={b.publicAddress} />}
          <div className="grid grid-cols-[1fr_170px] gap-2">
            <CopyField label="On your home network" value={b.lanAddress ?? ''} />
            <CopyField label="Port" value={String(b.port)} />
          </div>
          <form className="flex items-end gap-2 pt-2" onSubmit={(e) => { e.preventDefault(); allow(); }}>
            <div className="flex-1 max-w-xs">
              <label className="text-sm font-medium" htmlFor="bedrock-tag">Add a Bedrock player</label>
              <Input id="bedrock-tag" className="mt-1 w-full" placeholder="Xbox gamertag" value={tag} onChange={(e) => setTag(e.target.value)} />
            </div>
            <Button type="submit" variant="secondary" isPending={adding} isDisabled={!running || !tag.trim()}>Add</Button>
          </form>
          {!running && <p className="text-xs text-muted">Start the server to add Bedrock players</p>}
        </div>
      )}
    </Panel>
  );
}
