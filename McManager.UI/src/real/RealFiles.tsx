/* Files tab (owner and admins): browse the server folder, edit text files, upload, download, rename, delete (to the trash). */
import { Breadcrumbs, Button, Input, TextArea, toast } from '@heroui/react';
import { ChevronLeft, Download, File as FileIcon, Folder, FolderPlus, Pencil, RotateCcw, Trash2, Upload } from 'lucide-react';
import { useEffect, useState } from 'react';
import { Empty, Panel, cx } from '../components/ui';
import { type Server } from '../data/mock';
import { useNav } from '../lib/router';
import { host } from './api';
import { agent } from './live';
import { Confirm, size } from './RealTabs';

type Entry = { name: string; path: string; isDir: boolean; size: number; modified: string };
const TEXT = /\.(txt|json|json5|properties|ya?ml|toml|cfg|conf|ini|log|md|mcmeta|csv|js|sh|bat|xml|snbt)$/i;
const when = (d: string) => new Date(d).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' });

export function RealFiles({ s }: { s: Server }) {
  const { route, setQ } = useNav();
  const dir = route.q.get('path') ?? '';
  const editing = route.q.get('edit');
  const [list, setList] = useState<Entry[] | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [del, setDel] = useState<Entry | null>(null);
  const [ren, setRen] = useState<{ e: Entry; name: string } | null>(null);
  const [mk, setMk] = useState<string | null>(null);
  const load = () => { setErr(null); agent<{ entries: Entry[] }>(s.id, 'GET', `files?path=${encodeURIComponent(dir)}`).then((r) => setList(r.entries)).catch((e) => { setList([]); setErr(String(e)); }); };
  useEffect(() => { setList(null); load(); }, [s.id, dir]);
  if (editing) return <Editor s={s} path={editing} onClose={() => setQ('edit', null)} />;
  if (route.q.get('trash')) return <TrashView s={s} onClose={() => { setQ('trash', null); load(); }} />;
  const parts = dir ? dir.split('/') : [];
  const open = (e: Entry) => e.isDir ? setQ('path', e.path) : TEXT.test(e.name) || e.size < 512 * 1024 ? setQ('edit', e.path) : download(e);
  const download = async (e: Entry) => {
    try {
      const r = await host.fetchFile(s.id, e.path);
      const bin = Uint8Array.from(atob(r.data), (c) => c.charCodeAt(0));
      const a = document.createElement('a'); a.href = URL.createObjectURL(new Blob([bin])); a.download = r.name; a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 10000);
    } catch (x) { toast.danger(`Couldn’t download ${e.name}`, { description: String(x) }); }
  };
  const upload = async (f: File) => {
    setBusy(true);
    try {
      const data = await new Promise<string>((res, rej) => { const r = new FileReader(); r.onload = () => res(String(r.result).split(',')[1] ?? ''); r.onerror = () => rej(r.error); r.readAsDataURL(f); });
      await host.uploadFile(s.id, dir, f.name, data); toast.success(`${f.name} uploaded`); load();
    } catch (x) { toast.danger(`Couldn’t upload ${f.name}`, { description: String(x) }); }
    setBusy(false);
  };
  const op = async (what: 'delete' | 'rename' | 'mkdir', body: object, done: string) => {
    try { await agent(s.id, 'POST', `files/${what}`, body); toast.success(done); load(); }
    catch (x) { toast.danger('That didn’t work', { description: String(x) }); }
  };
  return (
    <div>
      <div className="flex flex-wrap items-center gap-3 mb-4">
        {dir && <Button isIconOnly size="sm" variant="ghost" aria-label="Up one folder" onPress={() => setQ('path', parts.slice(0, -1).join('/') || null)}><ChevronLeft className="size-4" /></Button>}
        <Breadcrumbs>
          <Breadcrumbs.Item onPress={() => setQ('path', null)}>Server folder</Breadcrumbs.Item>
          {parts.map((p, i) => <Breadcrumbs.Item key={i} onPress={() => setQ('path', parts.slice(0, i + 1).join('/'))}>{p}</Breadcrumbs.Item>)}
        </Breadcrumbs>
        <div className="flex-1" />
        <Button size="sm" variant="ghost" onPress={() => setMk('')}><FolderPlus className="size-4" /> New folder</Button>
        <label className={cx('inline-flex items-center gap-2 h-8 px-3 rounded-full text-sm font-medium cursor-pointer bg-default hover:bg-default-hover', busy && 'opacity-60 pointer-events-none')}>
          <Upload className="size-4" aria-hidden />{busy ? 'Uploading…' : 'Upload'}
          <input type="file" className="sr-only" onChange={(e) => { const f = e.target.files?.[0]; e.target.value = ''; if (f) upload(f); }} />
        </label>
      </div>
      {err ? <Panel><Empty title="Couldn’t open this folder" body={err} /></Panel> : !list ? null : list.length === 0 ? <Panel><Empty title="This folder is empty" /></Panel> : (
        <Panel>
          <ul className="divide-y divide-border -my-2">
            {list.map((e) => (
              <li key={e.path} className="flex items-center gap-3 py-2 group">
                <button className="flex flex-1 min-w-0 items-center gap-3 text-left rounded-lg py-1 hover:text-accent focus-visible:outline-2" onClick={() => open(e)}>
                  {e.isDir ? <Folder className="size-4 text-muted shrink-0" aria-hidden /> : <FileIcon className="size-4 text-muted shrink-0" aria-hidden />}
                  <span className="truncate text-sm">{e.name}</span>
                </button>
                <span className="text-xs text-muted tabular-nums w-20 text-right">{e.isDir ? '' : size(e.size)}</span>
                <span className="text-xs text-muted w-32 text-right hidden md:inline">{when(e.modified)}</span>
                <div className="flex gap-1">
                  {!e.isDir && <Button isIconOnly size="sm" variant="ghost" aria-label={`Download ${e.name}`} onPress={() => download(e)}><Download className="size-4" /></Button>}
                  <Button isIconOnly size="sm" variant="ghost" aria-label={`Rename ${e.name}`} onPress={() => setRen({ e, name: e.name })}><Pencil className="size-4" /></Button>
                  <Button isIconOnly size="sm" variant="ghost" aria-label={`Delete ${e.name}`} onPress={() => setDel(e)}><Trash2 className="size-4" /></Button>
                </div>
              </li>
            ))}
          </ul>
        </Panel>
      )}
      <p className="text-xs text-muted mt-3">Deleted and overwritten files are kept for 7 days · <button className="text-accent hover:underline" onClick={() => setQ('trash', '1')}>Open the trash</button></p>
      {del && <Confirm danger title={`Delete ${del.name}?`} body="It goes to the trash and is kept for 7 days." action="Delete" onCancel={() => setDel(null)} onConfirm={() => { op('delete', { path: del.path }, `${del.name} deleted`); setDel(null); }} />}
      {ren && <Confirm title={`Rename ${ren.e.name}?`} body="" action="Rename" disabled={!ren.name.trim() || ren.name === ren.e.name} onCancel={() => setRen(null)}
        extra={<Input aria-label="New name" className="w-full" autoFocus value={ren.name} onChange={(x) => setRen({ ...ren, name: x.target.value })} />}
        onConfirm={() => { op('rename', { path: ren.e.path, newName: ren.name.trim() }, 'Renamed'); setRen(null); }} />}
      {mk !== null && <Confirm title="New folder?" body="" action="Make it" disabled={!mk.trim()} onCancel={() => setMk(null)}
        extra={<Input aria-label="Folder name" className="w-full" autoFocus placeholder="Folder name" value={mk} onChange={(x) => setMk(x.target.value)} />}
        onConfirm={() => { op('mkdir', { path: dir, newName: mk.trim() }, 'Folder made'); setMk(null); }} />}
    </div>
  );
}

function Editor({ s, path, onClose }: { s: Server; path: string; onClose: () => void }) {
  const [text, setText] = useState<string | null>(null);
  const [orig, setOrig] = useState('');
  const [err, setErr] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  useEffect(() => { agent<{ content: string }>(s.id, 'GET', `files/read?path=${encodeURIComponent(path)}`).then((r) => { setText(r.content); setOrig(r.content); }).catch((e) => setErr(String(e))); }, [s.id, path]);
  const save = async () => {
    setSaving(true);
    try { await agent(s.id, 'PUT', 'files/write', { path, content: text ?? '' }); setOrig(text ?? ''); toast.success('Saved', { description: 'The old version is in the trash. Restart the server if it reads this file at start' }); }
    catch (e) { toast.danger('Couldn’t save', { description: String(e) }); }
    setSaving(false);
  };
  return (
    <div>
      <div className="flex items-center gap-3 mb-4">
        <Button isIconOnly size="sm" variant="ghost" aria-label="Back to the folder" onPress={onClose}><ChevronLeft className="size-4" /></Button>
        <span className="font-mono text-sm truncate flex-1">{path}</span>
        {text !== null && <><Button size="sm" variant="tertiary" isDisabled={text === orig} onPress={() => setText(orig)}>Undo changes</Button><Button size="sm" variant="primary" isPending={saving} isDisabled={text === orig} onPress={save}>Save</Button></>}
      </div>
      {err ? <Panel><Empty title="Can’t open this file here" body={err} /></Panel> : text === null ? null : (
        <TextArea aria-label={`Contents of ${path}`} spellCheck={false} value={text} onChange={(e) => setText(e.target.value)} className="w-full min-h-[60vh] font-mono text-[12.5px] leading-5" />
      )}
    </div>
  );
}

type TrashItem = { id: string; path: string; why: 'deleted' | 'edited'; isDir: boolean; size: number; at: string; expires: string };
function TrashView({ s, onClose }: { s: Server; onClose: () => void }) {
  const [list, setList] = useState<TrashItem[] | null>(null);
  const [gone, setGone] = useState<TrashItem | null>(null);
  const load = () => agent<TrashItem[]>(s.id, 'GET', 'files/trash').then(setList).catch(() => setList([]));
  useEffect(() => { load(); }, [s.id]);
  const days = (t: string) => Math.max(0, Math.ceil((new Date(t).getTime() - Date.now()) / 86400000));
  const restore = async (t: TrashItem) => {
    try { await agent(s.id, 'POST', 'files/trash/restore', { path: t.id }); toast.success(t.why === 'edited' ? `Older ${name(t.path)} put back` : `${name(t.path)} restored`, { description: t.path }); load(); }
    catch (x) { toast.danger('Couldn’t put it back', { description: String(x) }); }
  };
  const forget = async (t: TrashItem) => {
    setGone(null);
    try { await agent(s.id, 'POST', 'files/trash/delete', { path: t.id }); toast.success(`${name(t.path)} deleted for good`); load(); }
    catch (x) { toast.danger('Couldn’t delete it', { description: String(x) }); }
  };
  return (
    <div>
      <div className="flex items-center gap-3 mb-4">
        <Button isIconOnly size="sm" variant="ghost" aria-label="Back to files" onPress={onClose}><ChevronLeft className="size-4" /></Button>
        <h2 className="text-sm font-semibold">Trash</h2>
        <span className="text-xs text-muted">Kept for 7 days, then removed</span>
      </div>
      {!list ? null : list.length === 0 ? <Panel><Empty title="The trash is empty" /></Panel> : (
        <Panel>
          <ul className="divide-y divide-border -my-2">
            {list.map((t) => (
              <li key={t.id} className="flex items-center gap-3 py-2.5">
                {t.isDir ? <Folder className="size-4 text-muted shrink-0" aria-hidden /> : <FileIcon className="size-4 text-muted shrink-0" aria-hidden />}
                <div className="min-w-0 flex-1">
                  <div className="truncate text-sm">{t.path}</div>
                  <div className="text-xs text-muted">{t.why === 'edited' ? 'Copy from before an edit' : 'Deleted'} · {when(t.at)}</div>
                </div>
                <span className="text-xs text-muted tabular-nums w-20 text-right">{t.isDir ? '' : size(t.size)}</span>
                <span className="text-xs text-muted w-24 text-right hidden md:inline">{days(t.expires) <= 1 ? 'Goes today' : `${days(t.expires)} days left`}</span>
                <div className="flex gap-1">
                  <Button size="sm" variant="secondary" onPress={() => restore(t)}><RotateCcw className="size-4" /> {t.why === 'edited' ? 'Put back' : 'Restore'}</Button>
                  <Button isIconOnly size="sm" variant="ghost" aria-label={`Delete ${t.path} for good`} onPress={() => setGone(t)}><Trash2 className="size-4" /></Button>
                </div>
              </li>
            ))}
          </ul>
        </Panel>
      )}
      {list?.some((t) => t.why === 'edited') && <p className="text-xs text-muted mt-3">Putting back an older copy keeps the current one in the trash</p>}
      {gone && <Confirm danger title={`Delete ${name(gone.path)} for good?`} body="It can’t be brought back." action="Delete for good" onCancel={() => setGone(null)} onConfirm={() => forget(gone)} />}
    </div>
  );
}
const name = (p: string) => p.split('/').pop() ?? p;
