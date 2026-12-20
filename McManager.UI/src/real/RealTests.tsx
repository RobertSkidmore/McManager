/* Performance › Tests: the agent's test lab (S-77). Pick a test, watch it run, read the report (D-77) and act on it. */
import { Button, Chip, Input, ProgressBar, toast } from '@heroui/react';
import { ChevronLeft, Play } from 'lucide-react';
import { useEffect, useState } from 'react';
import { Callout, Empty, Panel, Sw, cx } from '../components/ui';
import { type Server } from '../data/mock';
import { useNav } from '../lib/router';
import { agent, refreshNow } from './live';
import { Confirm } from './RealTabs';

type J = Record<string, any>;
const TONE: Record<string, string> = { good: 'text-success', warn: 'text-warning', bad: 'text-danger', failed: 'text-danger', info: 'text-muted', cancelled: 'text-muted', skip: 'text-muted' };
const OUTCOME: Record<string, string> = { good: 'All good', warn: 'Worth a look', bad: 'Needs fixing', failed: 'Didn’t finish', cancelled: 'Stopped' };
const when = (d: string) => new Date(d).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' });

export function RealTests({ s }: { s: Server }) {
  const { route, setQ } = useNav();
  const reportId = route.q.get('report');
  const [lab, setLab] = useState<J | null>(null);
  const [pick, setPick] = useState<J | null>(null);
  const load = () => agent<J>(s.id, 'GET', 'lab').then(setLab).catch(() => setLab({ tests: [], history: [] }));
  useEffect(() => { load(); }, [s.id]);
  const runId = route.q.get('run');
  useEffect(() => {
    if (!runId || !lab) return;
    const t = (lab.tests ?? []).find((x: J) => x.id === runId);
    if (t && !(lab.current?.state === 'running')) setPick(t);
    setQ('run', null);
  }, [runId, lab]);
  const running = lab?.current && lab.current.state === 'running';
  useEffect(() => {
    if (!running) return;
    const t = setInterval(async () => {
      const st = await agent<J>(s.id, 'GET', 'lab/status').catch(() => null);
      if (!st || st.state !== 'running') { load(); if (st?.runId) toast.success(`${st.name} finished`); }
      else setLab((l) => l && { ...l, current: st });
    }, 2000);
    return () => clearInterval(t);
  }, [running, s.id]);
  if (reportId) return <Report s={s} id={reportId} onBack={() => setQ('report', null)} />;
  if (!lab) return null;
  const groups = [...new Set((lab.tests as J[]).map((t) => t.group))];
  return (
    <div className="space-y-6">
      {running && (
        <Panel title={lab.current.name} sub={lab.current.phase} action={<Button size="sm" variant="tertiary" onPress={async () => { await agent(s.id, 'POST', 'lab/cancel', {}).catch(() => {}); load(); }}>Stop</Button>}>
          <ProgressBar aria-label="Test progress" value={Math.round((lab.current.progress ?? 0) * 100)} className="w-full"><ProgressBar.Track><ProgressBar.Fill /></ProgressBar.Track></ProgressBar>
          {lab.current.eta && <p className="text-xs text-muted mt-2">Done around {new Date(lab.current.eta).toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' })}</p>}
        </Panel>
      )}
      {groups.map((g) => (
        <div key={g}>
          <h2 className="text-sm font-semibold mb-2">{g}</h2>
          <div className="grid md:grid-cols-2 gap-3">
            {(lab.tests as J[]).filter((t) => t.group === g).map((t) => (
              <div key={t.id} className="rounded-2xl border border-border bg-surface p-4 flex flex-col gap-2">
                <div className="flex items-start gap-3">
                  <div className="flex-1 min-w-0"><div className="text-sm font-semibold">{t.name}</div><div className="text-xs text-muted mt-0.5 line-clamp-3">{t.description}</div></div>
                </div>
                <div className="flex items-center gap-2 mt-auto pt-1">
                  <span className="text-xs text-muted flex-1">{t.duration}{t.usesSandbox ? ' · runs on a copy' : ''}</span>
                  <Button size="sm" variant="secondary" isDisabled={!!running} onPress={() => setPick(t)}><Play className="size-4" /> Run</Button>
                </div>
              </div>
            ))}
          </div>
        </div>
      ))}
      <div>
        <h2 className="text-sm font-semibold mb-2">Past results</h2>
        {(lab.history ?? []).length === 0 ? <Panel><Empty title="No tests run yet" /></Panel> : (
          <Panel pad={false}>
            <ul className="divide-y divide-border">
              {(lab.history as J[]).slice(0, 20).map((r) => (
                <li key={r.id}><button className="w-full text-left px-5 py-3 hover:bg-default/40 flex items-center gap-3" onClick={() => setQ('report', r.id)}>
                  <div className="min-w-0 flex-1"><div className="text-sm font-medium">{r.name}</div><div className="text-xs text-muted truncate">{r.headline}</div></div>
                  <span className={cx('text-xs font-medium', TONE[r.outcome])}>{OUTCOME[r.outcome] ?? r.outcome}</span>
                  <span className="text-xs text-muted w-28 text-right">{when(r.finishedAt)}</span>
                </button></li>
              ))}
            </ul>
          </Panel>
        )}
      </div>
      {pick && <RunDialog s={s} t={pick} onClose={() => setPick(null)} onStarted={() => { setPick(null); load(); }} />}
    </div>
  );
}

function RunDialog({ s, t, onClose, onStarted }: { s: Server; t: J; onClose: () => void; onStarted: () => void }) {
  const opts: J[] = (t.options ?? []).filter((o: J) => o.kind !== 'hidden');
  const [vals, setVals] = useState<Record<string, string>>(() => Object.fromEntries((t.options ?? []).map((o: J) => [o.key, t.id === 'connectivity' && o.key === 'address' && s.address && !/^(\d+\.){3}\d+:/.test(s.address) ? s.address : o.default ?? ''])));
  const busy = s.players > 0 && (t.usesSandbox || t.heavy);
  const run = async () => {
    try { await agent(s.id, 'POST', 'lab/run', { testId: t.id, options: vals, force: true }); toast.success(`${t.name} started`); refreshNow(); onStarted(); }
    catch (e) { toast.danger('Couldn’t start it', { description: String(e) }); }
  };
  return (
    <Confirm title={`Run ${t.name}?`} body={`${t.description} Takes ${t.duration}.`} action="Run it" onCancel={onClose} onConfirm={run}
      extra={<div className="space-y-3">
        {busy && <Callout tone="warning" title="People are playing">This test puts load on the machine. They may notice some lag</Callout>}
        {opts.map((o) => (
          <div key={o.key}>
            {o.kind === 'bool' ? (
              <Sw label={o.label} isSelected={vals[o.key] === 'true'} onChange={(v: boolean) => setVals({ ...vals, [o.key]: String(v) })} />
            ) : o.kind === 'choice' && o.choices ? (
              <label className="block text-sm"><span className="font-medium">{o.label}</span>
                <select className="mt-1 block w-full h-9 rounded-lg border border-border bg-field px-2" value={vals[o.key]} onChange={(e) => setVals({ ...vals, [o.key]: e.target.value })}>
                  {o.choices.map((c: string, i: number) => <option key={c} value={c}>{o.choiceLabels?.[i] ?? c}</option>)}
                </select></label>
            ) : (
              <label className="block text-sm"><span className="font-medium">{o.label}</span>
                <Input className="mt-1 w-full" type={o.kind === 'number' ? 'number' : 'text'} value={vals[o.key] ?? ''} onChange={(e) => setVals({ ...vals, [o.key]: e.target.value })} /></label>
            )}
            {o.help && <p className="text-xs text-muted mt-1">{o.help}</p>}
          </div>
        ))}
      </div>} />
  );
}

function Report({ s, id, onBack }: { s: Server; id: string; onBack: () => void }) {
  const [r, setR] = useState<J | null>(null);
  const [ask, setAsk] = useState<J | null>(null);
  useEffect(() => { agent<J>(s.id, 'GET', `lab/reports/${encodeURIComponent(id)}`).then(setR).catch(() => setR({ name: 'Report', headline: 'This report is gone', findings: [], tables: [], actions: [] })); }, [s.id, id]);
  const act = async (a: J) => {
    try {
      if (a.kind === 'copy') { await navigator.clipboard.writeText(a.args?.text ?? ''); toast.success('Copied'); return; }
      if (a.kind === 'command') await agent(s.id, 'POST', 'console', { command: a.args?.command });
      else if (a.kind === 'properties') await agent(s.id, 'PUT', 'config/properties', { values: a.args });
      else if (a.kind === 'chunky') await agent(s.id, 'POST', 'world/chunky', a.args);
      toast.success('Done', { description: a.kind === 'properties' ? 'Restart the server to use it' : undefined });
    } catch (e) { toast.danger('That didn’t work', { description: String(e) }); }
  };
  if (!r) return null;
  return (
    <div className="space-y-4">
      <div className="flex items-center gap-3">
        <Button isIconOnly size="sm" variant="ghost" aria-label="Back to tests" onPress={onBack}><ChevronLeft className="size-4" /></Button>
        <div className="flex-1 min-w-0"><div className="text-base font-semibold">{r.name}</div>{r.finishedAt && <div className="text-xs text-muted">{when(r.finishedAt)}</div>}</div>
        {r.outcome && <Chip size="sm" variant="soft" className={TONE[r.outcome]}>{OUTCOME[r.outcome] ?? r.outcome}</Chip>}
      </div>
      <Panel><p className="text-sm">{r.headline}</p>
        {(r.actions ?? []).length > 0 && <div className="flex flex-wrap gap-2 mt-3">{(r.actions as J[]).map((a, i) => <Button key={i} size="sm" variant={i === 0 ? 'primary' : 'secondary'} onPress={() => a.confirm ? setAsk(a) : act(a)}>{a.label}</Button>)}</div>}
      </Panel>
      {(r.findings ?? []).length > 0 && (
        <Panel title="What it found">
          <ul className="space-y-2">{(r.findings as J[]).map((f, i) => (
            <li key={i} className="flex gap-2 text-sm"><span className={cx('mt-1.5 size-2 rounded-full shrink-0', f.severity === 'good' ? 'bg-success' : f.severity === 'warn' ? 'bg-warning' : f.severity === 'bad' ? 'bg-danger' : 'bg-default-foreground/30')} aria-label={f.severity} />
              <div><div>{f.text}</div>{f.detail && <div className="text-xs text-muted mt-0.5">{f.detail}</div>}</div></li>
          ))}</ul>
        </Panel>
      )}
      {(r.tables as J[] ?? []).map((t, ti) => (
        <Panel key={ti} title={t.title} sub={t.subtitle}>
          <div className="overflow-x-auto -mx-1">
            <table className="w-full text-sm">
              <thead><tr>{(t.columns as string[]).map((c, i) => <th key={i} className="text-left text-xs font-medium text-muted px-2 py-1.5">{c}</th>)}</tr></thead>
              <tbody>{(t.rows as J[][]).map((row, ri) => <tr key={ri} className="border-t border-border">{row.map((c, ci) => <td key={ci} title={c.tooltip} className={cx('px-2 py-1.5 tabular-nums', c.severity && TONE[c.severity])}>{c.text}</td>)}</tr>)}</tbody>
            </table>
          </div>
          {t.note && <p className="text-xs text-muted mt-2">{t.note}</p>}
        </Panel>
      ))}
      {ask && <Confirm title={`${ask.label}?`} body={ask.confirm} action="Do it" onCancel={() => setAsk(null)} onConfirm={() => { act(ask); setAsk(null); }} />}
    </div>
  );
}
