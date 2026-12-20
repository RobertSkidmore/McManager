/* The real server console: live lines from the agent, filters, search, pause, and commands sent over RCON. */
import { Button, Input, SearchField, toast } from '@heroui/react';
import { Copy, Eraser, Pause, Play, Send } from 'lucide-react';
import { useEffect, useMemo, useRef, useState } from 'react';
import { Seg, cx } from '../components/ui';
import { agent } from './live';

interface Line { seq: number; time: string; text: string; kind: string }
const RX = /^\[(\d\d:\d\d:\d\d)\] \[[^\]]*?\/(INFO|WARN|ERROR|DEBUG)\]: (.*)$/s;
const CHAT = /^(?:\[Not Secure\] )?<[^>]+> /;

function parse(l: Line): { t: string; lvl: string; msg: string } {
  const m = RX.exec(l.text);
  const t = m?.[1] ?? new Date(l.time).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false });
  if (l.kind === 'command') return { t, lvl: 'YOU', msg: l.text.replace(/^> /, '/') };
  if (l.kind === 'response') return { t, lvl: 'REPLY', msg: l.text };
  if (l.kind === 'agent') return { t, lvl: 'MCM', msg: l.text };
  if (l.kind === 'error') return { t, lvl: 'ERROR', msg: l.text };
  if (!m) return { t, lvl: 'INFO', msg: l.text };
  return { t, lvl: CHAT.test(m[3]) ? 'CHAT' : m[2], msg: m[3] };
}

export function RealConsole({ id, readOnly = false }: { id: string; readOnly?: boolean }) {
  const [lines, setLines] = useState<Line[]>([]);
  const [show, setShow] = useState('all');
  const [q, setQ] = useState('');
  const [paused, setPaused] = useState(false);
  const [cmd, setCmd] = useState('');
  const [busy, setBusy] = useState(false);
  const next = useRef(0);
  const box = useRef<HTMLDivElement>(null);
  const pinned = useRef(true);
  // CON-INPUT: commands the server knows (Tab completes), and ↑/↓ through what you sent before.
  const [known, setKnown] = useState<string[]>([]);
  const hist = useRef<string[]>([]);
  const hpos = useRef(-1);
  useEffect(() => { if (!readOnly) agent<string[]>(id, 'GET', 'console/commands').then((c) => setKnown(c ?? [])).catch(() => {}); }, [id, readOnly]);
  const hint = useMemo(() => { const w = cmd.trimStart(); if (!w || w.includes(' ')) return ''; const m = known.find((k) => k.startsWith(w.replace(/^\//, '')) && k !== w.replace(/^\//, '')); return m ?? ''; }, [cmd, known]);
  const onKey = (e: React.KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'Tab' && hint) { e.preventDefault(); setCmd(hint + ' '); }
    else if (e.key === 'ArrowUp' && hist.current.length) { e.preventDefault(); hpos.current = Math.min(hpos.current + 1, hist.current.length - 1); setCmd(hist.current[hpos.current]); }
    else if (e.key === 'ArrowDown') { e.preventDefault(); hpos.current = Math.max(hpos.current - 1, -1); setCmd(hpos.current < 0 ? '' : hist.current[hpos.current]); }
  };

  useEffect(() => {
    let on = true;
    const load = async () => {
      if (paused) return;
      const r = await agent<{ next: number; lines: Line[] }>(id, 'GET', `console?after=${next.current}`).catch(() => null);
      if (!on || !r) return;
      next.current = r.next ?? (r.lines.at(-1)?.seq ?? next.current);
      if (r.lines.length) setLines((old) => [...old, ...r.lines].slice(-2000));
    };
    load();
    const t = setInterval(load, 1000);
    return () => { on = false; clearInterval(t); };
  }, [id, paused]);

  const rows = useMemo(() => lines.map(parse).filter((l) =>
    (show === 'all' || (show === 'warn' && (l.lvl === 'WARN' || l.lvl === 'ERROR')) || (show === 'error' && l.lvl === 'ERROR') || (show === 'chat' && l.lvl === 'CHAT') || (show === 'cmd' && (l.lvl === 'YOU' || l.lvl === 'REPLY')) || (show === 'mcm' && l.lvl === 'MCM'))
    && (!q || l.msg.toLowerCase().includes(q.toLowerCase()))), [lines, show, q]);

  useEffect(() => { const el = box.current; if (el && pinned.current) el.scrollTop = el.scrollHeight; }, [rows]);

  const send = async () => {
    const c = cmd.trim(); if (!c) return;
    setBusy(true);
    try {
      const r = await agent<{ ok: boolean; error?: string }>(id, 'POST', 'console', { command: c });
      if (!r.ok) toast.danger('Command didn’t run', { description: r.error });
      else { hist.current = [c, ...hist.current.filter((x) => x !== c)].slice(0, 50); hpos.current = -1; setCmd(''); }
    } catch (e) { toast.danger('Command didn’t run', { description: String(e) }); }
    setBusy(false);
  };

  return (
    <>
      <div className="flex flex-wrap items-center gap-3 mb-3">
        <Seg label="Show" value={show} onChange={setShow} items={[{ id: 'all', label: 'All' }, { id: 'warn', label: 'Warnings' }, { id: 'error', label: 'Errors' }, { id: 'chat', label: 'Chat' }, { id: 'cmd', label: 'Commands' }, { id: 'mcm', label: 'McManager' }]} />
        <SearchField aria-label="Search the console" className="w-64 max-md:w-full" value={q} onChange={setQ}>
          <SearchField.Group><SearchField.SearchIcon /><SearchField.Input placeholder="Search the console" /><SearchField.ClearButton /></SearchField.Group>
        </SearchField>
        <div className="flex-1" />
        <Button variant="ghost" size="sm" isDisabled={!rows.length} onPress={() => { navigator.clipboard?.writeText(rows.map((l) => `${l.t} ${l.lvl} ${l.msg}`).join('\n')); toast.success(`Copied ${rows.length} ${rows.length === 1 ? 'line' : 'lines'}`); }}><Copy className="size-4" /> Copy</Button>
        <Button variant="ghost" size="sm" isDisabled={!lines.length} onPress={() => setLines([])}><Eraser className="size-4" /> Clear</Button>
        <Button variant="secondary" size="sm" onPress={() => setPaused((p) => !p)}>{paused ? <><Play className="size-4" /> Resume</> : <><Pause className="size-4" /> Pause</>}</Button>
      </div>
      <div className="rounded-2xl border border-border bg-[#101114] text-[#d9dbe1] font-mono text-[12.5px] leading-6 overflow-hidden">
        <div ref={box} onScroll={(e) => { const el = e.currentTarget; pinned.current = el.scrollHeight - el.scrollTop - el.clientHeight < 30; }}
          className="h-[420px] overflow-y-auto px-4 py-3" role="log" aria-label="Server console" aria-live="polite">
          {rows.length === 0 && <div className="text-[#8a8f9c]">{lines.length ? 'Nothing matches' : 'Waiting for the server…'}</div>}
          {rows.map((l, i) => (
            <div key={i} className="flex gap-3 whitespace-pre-wrap">
              <span className="text-[#8a8f9c] shrink-0">{l.t}</span>
              <span className={cx('shrink-0 w-12', l.lvl === 'WARN' ? 'text-[#f5c451]' : l.lvl === 'ERROR' ? 'text-[#ff8a8a]' : l.lvl === 'CHAT' || l.lvl === 'YOU' ? 'text-[#e8e6e1]' : 'text-[#8a8f9c]')}>{l.lvl}</span>
              <span className={cx('min-w-0 break-words', l.lvl === 'ERROR' && 'text-[#ffc0c0]')}>{l.msg}</span>
            </div>
          ))}
        </div>
        {!readOnly && (
          <form className="border-t border-white/10 flex items-center gap-2 px-3 py-2" onSubmit={(e) => { e.preventDefault(); send(); }}>
            <span className="text-[#8a8f9c]" aria-hidden>›</span>
            <Input aria-label="Command" value={cmd} onChange={(e) => { setCmd(e.target.value); hpos.current = -1; }} onKeyDown={onKey} placeholder="Type a command, like say Restarting in 5 minutes" className="flex-1 bg-transparent border-0 text-[#eceef2] font-mono shadow-none" />
            {hint && <span className="text-[#8a8f9c] text-xs font-mono hidden sm:inline">Tab: {hint}</span>}
            <Button type="submit" size="sm" variant="secondary" isPending={busy}><Send className="size-4" /> Send</Button>
          </form>
        )}
      </div>
      {!readOnly && (
        <div className="mt-2 flex flex-wrap items-center gap-1.5 text-xs">
          <span className="text-muted mr-1">↑ ↓ for earlier commands · Common:</span>
          {['say ', 'whitelist add ', 'tp ', 'time set day', 'weather clear', 'gamerule '].map((c) => (
            <button key={c} type="button" onClick={() => setCmd(c)} className="font-mono px-2 h-6 rounded-md bg-default text-foreground/90 hover:bg-default/70">{c.trim()}</button>
          ))}
        </div>
      )}
    </>
  );
}
