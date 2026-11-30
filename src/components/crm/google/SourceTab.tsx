'use client';

import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react';
import { Search } from 'lucide-react';
import { CartesianGrid, Line, LineChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, friendlyError, Skeleton } from '@/components/crm/ui';
import { addRange, type DateRangeValue } from '@/components/crm/DateRange';
import { change, dayLabel, money, n0, n1, SOURCE_COLOR, when, type GoogleStatus } from './shared';

export type SourceKey = 'gbp' | 'gsc' | 'ga4' | 'youtube' | 'google_ads';
type Fmt = 'n' | 'money' | 'pos' | 'pct' | 'mins';

/** A number shown for one Google account: read straight from a stored metric, or worked out from several. */
export interface Kpi { key: string; label: string; fmt?: Fmt; lowerIsBetter?: boolean; of: (t: Record<string, number>) => number | null; chart?: boolean }

interface Daily {
  range: { from: string; to: string; prevFrom: string; prevTo: string };
  status: GoogleStatus;
  totals: Record<string, number>;
  prev: Record<string, number> | null;
  firstDate?: string | null;
  days: Record<string, number | string | null>[];
}

const SETUP_KEY: Record<SourceKey, keyof GoogleStatus['sources']> = { gbp: 'gbp', gsc: 'gsc', ga4: 'ga4', youtube: 'youtube', google_ads: 'ads' };

export function useQs(range: DateRangeValue, extra?: Record<string, string>) {
  return useMemo(() => {
    const sp = new URLSearchParams(extra);
    addRange(sp, range);
    return sp.toString();
  }, [range, extra]);
}

export function fmtValue(v: number | null | undefined, fmt: Fmt = 'n', currency = 'INR') {
  if (v == null || Number.isNaN(v)) return '—';
  switch (fmt) {
    case 'money': return money(currency).format(v);
    case 'pos': return n1.format(v);
    case 'pct': return `${n1.format(v)}%`;
    case 'mins': return v >= 600 ? `${n0.format(v / 60)} h` : `${n0.format(v)} min`;
    default: return n0.format(v);
  }
}

/**
 * One Google account's own tab: what it is and when it was fetched, its headline numbers against the same length of time
 * before, a day-by-day chart of any of them, and the breakdowns passed in as children.
 */
export function SourceTab({ source, title, kpis, range, lateNote, setupHint, onTab, children }: {
  source: SourceKey; title: string; kpis: Kpi[]; range: DateRangeValue; lateNote?: string; setupHint: string;
  onTab: (t: string) => void; children?: ReactNode;
}) {
  const extra = useMemo(() => ({ source }), [source]);
  const qs = useQs(range, extra);
  const [data, setData] = useState<Daily | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [metric, setMetric] = useState<string | null>(null);
  const load = useCallback(async () => {
    try { setData(await crm.get<Daily>(`/api/v1/google/daily?${qs}`)); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, [qs]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  const color = SOURCE_COLOR[source];
  if (error && !data) return <ErrorBox message={error} onRetry={load} />;
  if (!data) return <Skeleton h={480} />;

  const picked = data.status.sources[SETUP_KEY[source]];
  const accountName = data.status.names[SETUP_KEY[source]];
  const run = data.status.lastSync?.find((s) => s.source === source);
  if (!picked && Object.keys(data.totals).length === 0) {
    return (
      <section className="crm-card">
        <Empty title={`${title} isn’t set up yet`}>
          <span className="crm-sub">{setupHint}</span>
          {data.status.isAdmin && <button type="button" className="crm-btn is-sm" onClick={() => onTab('setup')}>Open Setup</button>}
        </Empty>
      </section>
    );
  }

  const chartable = kpis.filter((k) => k.chart !== false);
  const active = chartable.find((k) => k.key === metric) ?? chartable[0];
  const series = data.days.map((d) => {
    const nums = Object.fromEntries(Object.entries(d).filter(([k]) => k !== 'date').map(([k, v]) => [k, v == null ? NaN : Number(v)]));
    const any = Object.values(nums).some((v) => !Number.isNaN(v));
    return { date: d.date as string, value: any ? active?.of(Object.fromEntries(Object.entries(nums).map(([k, v]) => [k, Number.isNaN(v) ? 0 : v]))) ?? null : null };
  });
  const cur = data.status.currency;

  return (
    <div className="gg-overview" style={{ ['--gg' as string]: color }}>
      <div className="gs-head">
        <span className="gg-dot" aria-hidden />
        <span><strong>{accountName ?? title}</strong>
          <span className="crm-sub"> · fetched {when(data.status.syncedAt)}{lateNote ? ` · ${lateNote}` : ''} · compared with {dayLabel(data.range.prevFrom)} – {dayLabel(data.range.prevTo)}</span></span>
      </div>
      {run && !run.ok && <div className="ld-banner"><span><strong>The last fetch couldn&apos;t read this account:</strong> {run.error ?? 'unknown problem'}.{data.status.isAdmin && <> <button type="button" className="wa-link" style={{ lineHeight: 'inherit' }} onClick={() => onTab('setup')}>Open Setup →</button></>}</span></div>}

      <section className="crm-card gs-kpis" style={{ ['--gg' as string]: color }} aria-label={`${title} in these dates`}>
        {kpis.map((k) => {
          const v = k.of(data.totals);
          const p = data.prev ? k.of(data.prev) : null;
          const ch = k.fmt === 'pos'
            ? (v != null && p != null && Math.abs(p - v) >= 0.1 ? { text: `${p > v ? '↑' : '↓'} ${n1.format(Math.abs(p - v))} places`, good: p > v } : null)
            : change(v, p, k.lowerIsBetter);
          const canChart = k.chart !== false;
          const on = active?.key === k.key;
          const body = (
            <>
              <span className="gg-metric-v">{fmtValue(v, k.fmt, cur)}</span>
              <span className="gg-metric-l">{k.label}</span>
              {ch && <span className={`gg-ch${ch.good === true ? ' is-up' : ch.good === false ? ' is-down' : ''}`}>{ch.text}</span>}
            </>
          );
          return canChart
            ? <button key={k.key} type="button" className={`gs-kpi${on ? ' is-on' : ''}`} aria-pressed={on} onClick={() => setMetric(k.key)} title="Show day by day">{body}</button>
            : <div key={k.key} className="gs-kpi">{body}</div>;
        })}
      </section>

      {active && (
        <section className="crm-card so-card">
          <div className="sp-bar">
            <h2 className="crm-h2" style={{ margin: 0 }}>{active.label}, day by day</h2>
            <span className="crm-sub">Pick a number above to chart it.</span>
          </div>
          <div className="gg-chart">
            <ResponsiveContainer width="100%" height="100%">
              <LineChart data={series} margin={{ top: 8, right: 12, bottom: 0, left: 0 }}>
                <CartesianGrid stroke="var(--line)" vertical={false} />
                <XAxis dataKey="date" tickFormatter={dayLabel} tick={{ fontSize: 11, fill: 'var(--text-2)' }} axisLine={false} tickLine={false} minTickGap={24} />
                <YAxis tick={{ fontSize: 11, fill: 'var(--text-2)' }} axisLine={false} tickLine={false} width={48} allowDecimals={active.fmt === 'pos' || active.fmt === 'pct'}
                  reversed={active.fmt === 'pos'} tickFormatter={(v: number) => fmtValue(v, active.fmt, cur)} />
                <Tooltip labelFormatter={(l) => dayLabel(String(l))} formatter={(v) => [fmtValue(Number(v), active.fmt, cur), active.label]} />
                <Line type="monotone" dataKey="value" stroke={color} strokeWidth={2} dot={false} connectNulls={false} isAnimationActive={false} />
              </LineChart>
            </ResponsiveContainer>
          </div>
        </section>
      )}

      {children}
    </div>
  );
}

export interface Col { key: string; label: string; fmt?: Fmt }
interface BreakdownRes { rows: { key: string; label: string; metrics: Record<string, number> }[]; total: number }

/**
 * One breakdown of an account's numbers for the dates (pages, devices, cities, search terms…), as a table with a share bar
 * on the first column, an optional search box, and "show more".
 */
export function Breakdown({ source, dim, range, title, sub, cols, keyLabel, nameOf, search, take = 15, currency = 'INR', foot }: {
  source: SourceKey; dim: string; range: DateRangeValue; title: string; sub?: string; cols: Col[]; keyLabel: string;
  nameOf?: (key: string, label: string) => string; search?: string; take?: number; currency?: string; foot?: ReactNode;
}) {
  const extra = useMemo(() => ({ source, dim, take: '500' }), [source, dim]);
  const qs = useQs(range, extra);
  const [data, setData] = useState<BreakdownRes | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [q, setQ] = useState('');
  const [all, setAll] = useState(false);
  const load = useCallback(async () => {
    try { setData(await crm.get<BreakdownRes>(`/api/v1/google/breakdown?${qs}`)); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, [qs]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  const name = (r: { key: string; label: string }) => nameOf ? nameOf(r.key, r.label) : r.label;
  const term = q.trim().toLowerCase();
  const rows = (data?.rows ?? []).filter((r) => !term || name(r).toLowerCase().includes(term));
  const shown = all ? rows : rows.slice(0, take);
  const first = cols[0];
  const max = Math.max(1, ...rows.map((r) => r.metrics[first.key] ?? 0));
  const id = `gs-${source}-${dim}`;

  return (
    <section className="crm-card so-card" aria-labelledby={id}>
      <div className="sp-bar">
        <div>
          <h2 id={id} className="crm-h2" style={{ margin: 0 }}>{title}</h2>
          {sub && <p className="crm-sub" style={{ margin: '4px 0 0' }}>{sub}</p>}
        </div>
        {search && (
          <label className="crm-search gs-find">
            <Search size={15} aria-hidden />
            <span className="crm-sr">{search}</span>
            <input className="crm-input" value={q} onChange={(e) => setQ(e.target.value)} placeholder={search} />
          </label>
        )}
      </div>
      {error ? <ErrorBox message={error} onRetry={load} /> : !data ? <Skeleton h={160} /> : rows.length === 0 ? <Empty title={term ? 'Nothing matches' : 'Nothing in these dates yet'} /> : (
        <div className="crm-table-wrap">
          <table className="crm-table gs-table">
            <thead><tr><th scope="col">{keyLabel}</th>{cols.map((c) => <th key={c.key} scope="col" className="wb-num">{c.label}</th>)}</tr></thead>
            <tbody>
              {shown.map((r) => (
                <tr key={r.key}>
                  <td>
                    <span className="gs-name">{name(r)}</span>
                    <span className="gs-share" aria-hidden><span style={{ width: `${((r.metrics[first.key] ?? 0) / max) * 100}%` }} /></span>
                  </td>
                  {cols.map((c) => (
                    <td key={c.key} className="wb-num">
                      <span className={c.fmt === 'pos' && (r.metrics[c.key] ?? 0) > 10 ? 'gg-low' : undefined}>{fmtValue(r.metrics[c.key], c.fmt, currency)}</span>
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {rows.length > take && <button type="button" className="crm-btn is-ghost is-sm" style={{ alignSelf: 'flex-start' }} onClick={() => setAll((a) => !a)}>{all ? 'Show fewer' : `Show all ${n0.format(rows.length)}`}</button>}
      {foot}
    </section>
  );
}
