import { useState } from 'react';
import { useNav, useHref } from '../lib/router';
import { useMe } from '../lib/me';
import { players, type Server } from '../data/mock';
import { WEEK_LABELS, WEEK_DAYS, boardFor, busiestDay, fmt, ordinal, rankOf, statsOf } from '../data/stats';
import { Bars, Head, PixelIcon } from '../components/art';
import { Panel, Seg, cx } from '../components/ui';

/** Short server names for switchers and tight lists. */
export const SHORT: Record<string, string> = { maple: 'Maple Valley', sky: 'Skyblock', lab: 'Creative Lab', sam: 'Sam’s Survival' };

/** Home › Your stats, with a switch between the persona's servers. `compact` drops the week chart (staff Home). */
export function HomeStats({ list, compact = false, className }: { list: Server[]; compact?: boolean; className?: string }) {
  const { route } = useNav();
  const href = useHref();
  const me = useMe();
  const worlds = list.filter((s) => SHORT[s.id] && statsOf(s.id, me.java));
  const [pick, setSid] = useState(route.q.get('world') ?? worlds[0]?.id ?? 'maple');
  if (!worlds.length) return null;
  const sid = worlds.some((w) => w.id === pick) ? pick : worlds[0].id;
  const st = statsOf(sid, me.java)!;
  const rank = rankOf(sid, me.java);
  const board = boardFor(sid);
  const busiest = busiestDay(st.week);
  const tiles: [string, string][] = [['Time played', `${st.hours} h`], ['Blocks mined', fmt(st.mined)], ['Deaths', String(st.deaths)], ['Distance', `${st.km} km`]];
  const top = board.slice(0, compact ? 3 : 4);
  const shown = top.some(([n]) => n === me.java) ? top : [...top.slice(0, -1), board[rank - 1]];
  const pos = (n: string) => board.findIndex(([x]) => x === n) + 1;
  return (
    <Panel className={cx('mb-6', className)} title="Your stats" sub={`${ordinal(rank)} in time played on ${SHORT[sid]}`}>
      <div className="-mt-1 mb-4 flex items-center gap-3 overflow-x-auto">
        <Seg label="Server" value={sid} onChange={setSid}
          items={worlds.map((s) => ({ id: s.id, label: <span className="inline-flex items-center gap-1.5 whitespace-nowrap"><PixelIcon kind={s.icon} size={14} />{SHORT[s.id]}</span> }))} />
        <a href={href(`/s/${sid}/stats`)} className="ml-auto text-xs text-muted hover:text-foreground whitespace-nowrap">All stats</a>
      </div>
      <div className={cx('grid gap-3', compact ? 'grid-cols-2 md:grid-cols-4' : 'grid-cols-2 xl:grid-cols-4')}>
        {tiles.map(([k, v]) => (
          <div key={k} className="rounded-xl bg-default/50 px-4 py-3">
            <div className="text-xs text-muted">{k}</div>
            <div className="text-lg font-semibold mt-0.5 tabular">{v}</div>
          </div>
        ))}
      </div>
      <div className={cx('grid gap-6 mt-5', !compact && 'xl:grid-cols-[1fr_1fr]')}>
        {!compact && (
          <div>
            <div className="flex items-baseline justify-between mb-2"><span className="text-xs text-muted">This week, hours</span><span className="text-xs text-muted">{busiest >= 0 ? `Most on ${WEEK_LABELS[busiest]}` : 'Not played'}</span></div>
            <Bars data={st.week} labels={WEEK_LABELS} highlight={busiest >= 0 ? busiest : undefined} height={88}
              ariaLabel={busiest >= 0 ? `Hours played each day this week on ${SHORT[sid]}, most on ${WEEK_DAYS[busiest]}` : `Not played this week on ${SHORT[sid]}`} />
          </div>
        )}
        <div>
          <div className="text-xs text-muted mb-2">Leaderboard</div>
          <ol className={cx(compact ? 'grid sm:grid-cols-3 gap-1' : 'space-y-0.5')}>
            {shown.map(([n, h]) => {
              const p = players.find((x) => x.name === n);
              return (
                <li key={n} className={cx('flex items-center gap-2.5 px-2 h-8 rounded-lg text-sm min-w-0', n === me.java && 'bg-default/70')}>
                  <span className="w-4 text-xs text-muted text-right tabular">{pos(n)}</span>
                  <Head name={n} color={p?.color ?? (n === me.java ? me.color : '#8a8378')} size={20} ring />
                  <span className="flex-1 truncate">{n}{n === me.java && <span className="text-muted"> (you)</span>}</span>
                  <span className="tabular text-muted">{h} h</span>
                </li>
              );
            })}
          </ol>
        </div>
      </div>
    </Panel>
  );
}
