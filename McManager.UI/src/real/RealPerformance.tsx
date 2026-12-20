/* Performance in the desktop app, from the agent's metrics history (1-minute averages, up to 7 days). */
import { Button, toast } from '@heroui/react';
import { ChevronDown, ChevronUp, Gauge, Zap } from 'lucide-react';
import { useEffect, useMemo, useState } from 'react';
import { AreaChart, Bars, Meter2 } from '../components/art';
import { Panel, Seg, cx } from '../components/ui';
import { machines, type Server } from '../data/mock';
import { useNav } from '../lib/router';
import { agent, raw, refreshNow } from './live';

type M = { t: string; p99?: number | null; sysCpu?: number | null; load1?: number | null; mspt?: number | null; tps?: number | null; paused?: boolean; heapUsedMb?: number | null; heapMaxMb?: number | null; procCpu?: number | null; players?: number | null; entities?: number | null };
const speedOf = (m: M) => (m.paused ? 20 : m.tps ?? (m.mspt ? Math.min(20, 1000 / m.mspt) : 20));
const hm = (d: Date) => d.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
const gb = (mb: number) => (mb >= 1024 ? `${(mb / 1024).toFixed(1)} GB` : `${Math.round(mb)} MB`);

function bucket(samples: M[], from: number, to: number, n: number, f: (m: M) => number | null | undefined, agg: 'avg' | 'max' | 'min' = 'avg') {
  const out: (number | null)[] = Array(n).fill(null);
  const acc: number[][] = Array.from({ length: n }, () => []);
  for (const m of samples) {
    const t = new Date(m.t).getTime(); if (t < from || t > to) continue;
    const v = f(m); if (v == null || Number.isNaN(v)) continue;
    acc[Math.min(n - 1, Math.floor(((t - from) / (to - from)) * n))].push(v);
  }
  acc.forEach((a, i) => { if (a.length) out[i] = agg === 'max' ? Math.max(...a) : agg === 'min' ? Math.min(...a) : a.reduce((x, y) => x + y, 0) / a.length; });
  // fill gaps (agent was off) with the previous value so the line stays readable
  let last = out.find((v) => v != null) ?? 0; return out.map((v) => (v == null ? last : (last = v)));
}

type Range = 'h' | 'h6' | 'd' | 'w' | 'm';
const RANGE_MIN: Record<Range, number> = { h: 60, h6: 360, d: 1440, w: 10080, m: 43200 };
const RANGE_WORDS: Record<Range, string> = { h: 'Last hour', h6: 'Last 6 hours', d: 'Last 24 hours', w: 'Last 7 days', m: 'Last 30 days' };

export function RealPerformance({ s }: { s: Server }) {
  const { openDialog } = useNav();
  const [range, setRange] = useState<Range>('d');
  const [hist, setHist] = useState<M[]>([]);
  const [adv, setAdv] = useState(false);
  const [world, setWorld] = useState<{ dimensions?: { id: string; sizeBytes: number }[] } | null>(null);
  const [props, setProps] = useState<Record<string, string>>({});
  useEffect(() => {
    let on = true;
    const load = async () => {
      const [h, w, p] = await Promise.all([
        agent<M[]>(s.id, 'GET', `metrics?minutes=${RANGE_MIN[range]}`).catch(() => []),
        agent(s.id, 'GET', 'world').catch(() => null),
        agent<{ raw: string }>(s.id, 'GET', 'config/properties').catch(() => null),
      ]);
      if (!on) return;
      setHist(h); setWorld(w);
      setProps(Object.fromEntries((p?.raw ?? '').split('\n').filter((l) => l.includes('=') && !l.startsWith('#')).map((l) => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1).trim()])));
    };
    load(); const t = setInterval(load, 30000);
    return () => { on = false; clearInterval(t); };
  }, [s.id, range]);

  const st = raw[s.id]?.status ?? {};
  const now = Date.now();
  const full = RANGE_MIN[range] * 60000;
  // Charts start when McManager started watching this server (a new server has less than a day).
  const first = hist.length ? new Date(hist[0].t).getTime() : now - 3600000;
  const from = Math.max(now - full, first);
  const span = Math.max(600000, now - from);
  const N = Math.max(2, Math.min({ h: 60, h6: 72, d: 48, w: 7 * 24, m: 30 * 12 }[range], Math.round(span / 60000)));
  const labels = span < full * 0.9 ? [range !== 'w' && range !== 'm' ? hm(new Date(from)) : new Date(from).toLocaleDateString(undefined, { month: 'short', day: 'numeric' }), 'Now']
    : range === 'm' ? ['30 days ago', '15 days ago', 'Now'] : range !== 'w' ? [hm(new Date(from)), hm(new Date(from + span / 2)), 'Now'] : ['7 days ago', '3 days ago', 'Now'];
  const at = labels.length === 2 ? [0, N - 1] : [0, Math.floor(N / 2), N - 1];

  const d = useMemo(() => {
    const speed = bucket(hist, from, now, N, speedOf, 'min');
    const mem = bucket(hist, from, now, N, (m) => (m.heapUsedMb ?? 0) / 1024, 'max');
    const cpu = bucket(hist, from, now, N, (m) => m.procCpu ?? null, 'avg');
    // slow moments: runs of minutes under 18 TPS (90% speed)
    const slow: { t: Date; len: number; low: number }[] = [];
    let run: { t: Date; len: number; low: number } | null = null;
    for (const m of hist) {
      const v = speedOf(m);
      if (v < 18) { if (!run) run = { t: new Date(m.t), len: 0, low: 100 }; run.len = Math.round((new Date(m.t).getTime() - run.t.getTime()) / 60000) + 1; run.low = Math.min(run.low, Math.round((v / 20) * 100)); }
      else if (run) { slow.push(run); run = null; }
    }
    if (run) slow.push(run);
    const memPeak = hist.reduce((b, m) => ((m.heapUsedMb ?? 0) > (b?.heapUsedMb ?? -1) ? m : b), undefined as M | undefined);
    const cpuPeak = hist.reduce((b, m) => ((m.procCpu ?? 0) > (b?.procCpu ?? -1) ? m : b), undefined as M | undefined);
    return { speed, mem, cpu, slow: slow.reverse(), memPeak, cpuPeak };
  }, [hist, range]);

  const speedNow = st.mspt == null ? 20 : st.mspt > 0 ? Math.min(20, 1000 / st.mspt) : 20;
  const smooth = speedNow >= 18;
  const today = new Date(); today.setHours(0, 0, 0, 0);
  const slowToday = d.slow.filter((x) => x.t >= today).length;
  const heapMax = (st.heapMaxMb ?? s.memGb * 1024) / 1024;
  const pc = machines.find((m) => m.id === s.machine) ?? machines[0];

  // players per hour, last 7 hours
  const hours = Array.from({ length: 7 }, (_, i) => { const t = new Date(); t.setMinutes(0, 0, 0); t.setHours(t.getHours() - 6 + i); return t; });
  const perHour = hours.map((h) => Math.max(0, ...((raw[s.id]?.day ?? []) as M[]).filter((m) => { const t = new Date(m.t); return t >= h && t.getTime() < h.getTime() + 3600000; }).map((m) => m.players ?? 0)));
  const busiest = perHour.indexOf(Math.max(...perHour));

  const dims = (world?.dimensions ?? []).map((x) => ({ k: x.id.replace('minecraft:', '').replace('overworld', 'Overworld').replace('the_nether', 'Nether').replace('the_end', 'The End'), v: x.sizeBytes / 1073741824 }));
  const backupGb = ((raw[s.id]?.backups ?? []) as { sizeBytes: number }[]).reduce((t, b) => t + b.sizeBytes, 0) / 1073741824;
  const disk = [{ k: 'Backups', v: backupGb, c: '#9a958c' }, ...dims.map((x, i) => ({ ...x, c: ['#5b9a32', '#c0577a', '#7851b4', '#3a7fa3'][i % 4] }))].filter((x) => x.v > 0.0005);
  const diskTotal = disk.reduce((t, x) => t + x.v, 0);

  const acts = (raw[s.id]?.activity ?? []) as { at: string; kind: string; title: string }[];
  const week = acts.filter((a) => now - new Date(a.at).getTime() < 7 * 86400000);
  const starts = week.filter((a) => /^Server online in/.test(a.title));
  const crashes = week.filter((a) => a.kind === 'crash' || /crash/i.test(a.title)).length;
  const lastStart = starts[0]?.title.match(/in (\d+) s/)?.[1];
  const upShare = Math.min(100, (hist.length / Math.max(1, (now - first) / 60000)) * 100);

  const view = parseInt(props['view-distance'] ?? '0', 10);
  const suggestions: { icon: typeof Zap; t: string; d: string; a: string; on: () => void }[] = [];
  if (!smooth || d.slow.length > 2) suggestions.push({ icon: Zap, t: 'Pre-generate the world', d: 'Most lag comes from new land. Build it overnight instead.', a: 'Set up…', on: () => openDialog('D-152', { dx: s.id }) });
  if (view > 10 && (!smooth || d.slow.length > 0)) suggestions.push({
    icon: Gauge, t: 'See a little less far', d: `${view} → 10 areas. Barely noticeable, less work.`, a: 'Apply',
    on: async () => {
      try {
        await agent(s.id, 'PUT', 'config/properties', { values: { 'view-distance': '10' } });
        toast.success('How far players can see is now 10', { description: 'Takes effect after the next restart.' });
        refreshNow();
      } catch (e) { toast.danger('Couldn’t change it', { description: String(e) }); }
    },
  });

  return (
    <>
      <div className="grid grid-cols-2 md:grid-cols-3 2xl:grid-cols-5 gap-3 mb-6">
        {[
          ['Speed now', s.state !== 'running' ? 'Stopped' : st.paused || (st.onlinePlayers ?? []).length === 0 ? 'Resting' : smooth ? 'Smooth' : speedNow >= 15 ? 'Slow' : 'Struggling', s.state !== 'running' ? 'Start it to measure' : (st.onlinePlayers ?? []).length === 0 ? 'Nobody on, so it saves power' : `${Math.round((speedNow / 20) * 100)}% speed`],
          ['Slow moments', `${slowToday} today`, slowToday ? `Longest ${Math.max(...d.slow.filter((x) => x.t >= today).map((x) => x.len))} min` : 'None so far'],
          ['Memory', `${gb(st.heapUsedMb ?? 0)}`, `of ${heapMax} GB for this server`],
          ['Players now', String((st.onlinePlayers ?? []).length), `of ${s.max}`],
          ['Mobs and animals', st.entities != null ? String(st.entities) : (hist.at(-1)?.entities != null ? String(hist.at(-1)!.entities) : '—'), 'Loaded right now'],
        ].map(([k, v, dd], i) => (
          <div key={k} className={cx('rounded-2xl border border-border bg-surface px-5 py-4', i > 2 && 'max-2xl:hidden')}>
            <div className="text-xs text-muted">{k}</div>
            <div className="text-xl font-semibold mt-1 flex items-center gap-2">{i === 0 && s.state === 'running' && <span className={cx('size-2.5 rounded-full', smooth ? 'bg-success' : 'bg-warning')} aria-hidden />}{v}</div>
            <div className="text-xs text-muted mt-1">{dd}</div>
          </div>
        ))}
      </div>
      <div className="grid lg:grid-cols-[1fr_340px] 2xl:grid-cols-[1fr_380px] gap-6">
        <div className="space-y-6 min-w-0">
          <Panel title="Server speed" sub={d.slow.length ? `${d.slow.length} slow ${d.slow.length === 1 ? 'moment' : 'moments'}` : 'Smooth the whole time'} action={<Seg label="Range" value={range} onChange={(v) => setRange(v as Range)} items={[{ id: 'h', label: '1 h' }, { id: 'h6', label: '6 h' }, { id: 'd', label: '24 h' }, { id: 'w', label: '7 days' }, { id: 'm', label: '30 days' }]} />}>
            <AreaChart data={d.speed} min={10} max={20.6} height={160} labels={labels} labelAt={at} ariaLabel="Server speed over time" threshold={{ v: 18, label: 'Slow below here' }} />
            <div className="flex flex-wrap gap-x-4 gap-y-1 mt-3 text-xs text-muted">
              <span className="inline-flex items-center gap-1.5"><span className="w-3 h-0.5 bg-accent" aria-hidden />Server speed</span>
              <span className="inline-flex items-center gap-1.5"><span className="w-3 border-t border-dashed" style={{ borderColor: 'var(--warning)' }} aria-hidden />Lag line</span>
            </div>
          </Panel>
          <div className="grid sm:grid-cols-2 gap-6">
            <Panel title="Memory" sub={RANGE_WORDS[range]}><AreaChart data={d.mem} max={heapMax} height={110} labels={labels} labelAt={at} ariaLabel="Memory use over time" /><p className="text-xs text-muted mt-2">{gb(st.heapUsedMb ?? 0)} of {heapMax} GB now{d.memPeak ? ` · peak ${gb(d.memPeak.heapUsedMb ?? 0)} at ${hm(new Date(d.memPeak.t))}` : ''}</p></Panel>
            <Panel title="Processor" sub={RANGE_WORDS[range]}><AreaChart data={d.cpu} max={100} height={110} labels={labels} labelAt={at} ariaLabel="Processor use over time" /><p className="text-xs text-muted mt-2">{Math.round(hist.at(-1)?.procCpu ?? 0)}% now{d.cpuPeak?.procCpu ? ` · peak ${Math.round(d.cpuPeak.procCpu)}% at ${hm(new Date(d.cpuPeak.t))}` : ''}</p></Panel>
            <Panel title="Players online" sub="Last 7 hours, each hour"><Bars data={perHour} labels={hours.map((h) => h.toLocaleTimeString(undefined, { hour: 'numeric' }))} highlight={busiest} ariaLabel="Players online each hour" height={110} /><p className="text-xs text-muted mt-2">{Math.max(...perHour) ? `Busiest at ${hours[busiest].toLocaleTimeString(undefined, { hour: 'numeric' })} with ${perHour[busiest]}` : 'Nobody played in the last 7 hours'}</p></Panel>
            <Panel title="Last 7 days" pad={false}>
              <ul className="px-5 pb-4 space-y-2 text-sm">
                <li className="flex justify-between"><span>Starts</span><span className="tabular text-muted">{starts.length}</span></li>
                <li className="flex justify-between"><span>Crashes</span><span className="tabular text-muted">{crashes}</span></li>
                <li className="flex justify-between"><span>Start time</span><span className="tabular text-muted">{lastStart ? `${lastStart} s` : '—'}</span></li>
                <li className="flex justify-between"><span>McManager watching</span><span className="tabular text-muted">{upShare.toFixed(upShare > 99 ? 1 : 0)}% of the time</span></li>
              </ul>
            </Panel>
          </div>
          <Panel title="Slow moments" sub={RANGE_WORDS[range]} pad={false}>
            {d.slow.length === 0 ? <p className="px-5 pb-5 text-sm text-muted">None. The server kept full speed.</p> : (
              <ul className="divide-y divide-border">
                {d.slow.slice(0, 8).map((x) => (
                  <li key={x.t.toISOString()} className="flex items-center gap-4 px-5 py-3 text-sm">
                    <span className="w-28 text-muted tabular">{range !== 'w' && range !== 'm' ? hm(x.t) : x.t.toLocaleString(undefined, { weekday: 'short', hour: 'numeric', minute: '2-digit' })}</span>
                    <span className="flex-1 min-w-0">Slowed down<span className="text-muted"> · {x.len} min</span></span>
                    <span className="text-xs text-muted tabular whitespace-nowrap">Lowest {x.low}% speed</span>
                  </li>
                ))}
              </ul>
            )}
          </Panel>
          <div>
            <Button size="sm" variant="ghost" onPress={() => setAdv((v) => !v)} aria-expanded={adv}>{adv ? <ChevronUp className="size-4" /> : <ChevronDown className="size-4" />} Advanced charts</Button>
            {adv && <Advanced hist={hist} from={from} now={now} N={N} labels={labels} at={at} />}
          </div>
        </div>
        <div className="space-y-4">
          <Panel title="Suggestions">
            {suggestions.length === 0 ? <p className="text-sm text-muted">Nothing to change. It’s running well.</p> : (
              <div className="space-y-4">
                {suggestions.map((x, i) => (
                  <div key={x.t} className={cx(i > 0 && 'border-t border-border pt-4')}>
                    <div className="text-sm font-medium flex items-center gap-2"><x.icon className="size-4 text-accent" aria-hidden />{x.t}</div>
                    <p className="text-xs text-muted mt-1">{x.d}</p>
                    <Button size="sm" variant="secondary" className="mt-2" onPress={x.on}>{x.a}</Button>
                  </div>
                ))}
              </div>
            )}
          </Panel>
          {pc && <Panel title={pc.name} sub="Runs this server"><div className="space-y-3"><Meter2 value={pc.cpu} max={100} label="Processor" detail={`${pc.cpu}%`} /><Meter2 value={pc.memUsed} max={pc.memTotal} label="Memory" detail={`${pc.memUsed} of ${pc.memTotal} GB`} /><div className="flex justify-between text-sm"><span className="text-muted">Disk</span><span className="tabular">{st.diskFreeGb ?? pc.diskTotal} GB free</span></div></div></Panel>}
          <Panel title="Disk space" sub={`${diskTotal >= 1 ? diskTotal.toFixed(1) + ' GB' : Math.round(diskTotal * 1024) + ' MB'} for this server`}>
            {diskTotal > 0 && (
              <div className="flex h-2.5 rounded-full overflow-hidden" role="img" aria-label={disk.map((x) => `${x.k} ${x.v.toFixed(2)} GB`).join(', ')}>
                {disk.map((x) => <span key={x.k} style={{ width: `${(x.v / diskTotal) * 100}%`, background: x.c }} />)}
              </div>
            )}
            <ul className="mt-3 space-y-1.5 text-sm">
              {disk.map((x) => <li key={x.k} className="flex items-center gap-2"><span className="size-2 rounded-full" style={{ background: x.c }} aria-hidden /><span className="flex-1">{x.k}</span><span className="tabular text-muted">{x.v >= 1 ? `${x.v.toFixed(1)} GB` : `${Math.max(1, Math.round(x.v * 1024))} MB`}</span></li>)}
            </ul>
          </Panel>
        </div>
      </div>
    </>
  );
}

/** PERF-ADV: the raw numbers behind "speed", for people who want them. */
function Advanced({ hist, from, now, N, labels, at }: { hist: M[]; from: number; now: number; N: number; labels: string[]; at: number[] }) {
  const tick = bucket(hist, from, now, N, (m) => (m.paused ? null : m.mspt), 'avg');
  const worst = bucket(hist, from, now, N, (m) => (m.paused ? null : m.p99), 'max');
  const sys = bucket(hist, from, now, N, (m) => m.sysCpu, 'avg');
  const ents = bucket(hist, from, now, N, (m) => m.entities, 'max');
  // the newest sample that has the number (a resting server leaves some out)
  const lastOf = (k: keyof M) => [...hist].reverse().find((m) => m[k] != null)?.[k] as number | undefined;
  const last = { mspt: lastOf('mspt'), p99: lastOf('p99'), sysCpu: lastOf('sysCpu'), load1: lastOf('load1'), entities: lastOf('entities') };
  const n = (v: number | null | undefined, d = 1) => (v == null ? '—' : v.toFixed(d));
  const charts: [string, string, number[], number | undefined, { v: number; label: string } | undefined, string][] = [
    ['Tick time', 'Average milliseconds per tick', tick, Math.max(60, ...tick), { v: 50, label: '50 ms' }, `${n(last.mspt)} ms lately · under 50 ms keeps full speed`],
    ['Slowest ticks', 'The worst 1% of ticks', worst, Math.max(60, ...worst), { v: 50, label: '50 ms' }, `${n(last.p99)} ms lately`],
    ['Whole computer', 'Processor use, everything running', sys, 100, undefined, `${n(last.sysCpu, 0)}% now · load ${n(last.load1)}`],
    ['Mobs, items and other things', 'Loaded at once', ents, undefined, undefined, `${n(last.entities, 0)} lately`],
  ];
  return (
    <div className="grid md:grid-cols-2 gap-4 mt-3">
      {charts.map(([t, sub, data, max, th, foot]) => (
        <Panel key={t} title={t} sub={sub}>
          <AreaChart data={data} max={max} height={100} labels={labels} labelAt={at} threshold={th} ariaLabel={`${t} over time`} />
          <p className="text-xs text-muted mt-2 tabular-nums">{foot}</p>
        </Panel>
      ))}
    </div>
  );
}
