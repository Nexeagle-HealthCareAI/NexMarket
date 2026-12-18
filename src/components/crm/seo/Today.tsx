'use client';

import { useMemo, useState } from 'react';
import Link from 'next/link';
import { AlertTriangle, Check, ExternalLink } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Pill, friendlyError } from '@/components/crm/ui';
import { weekText, when, type TodayData, type TrendWeek } from './shared';

function Bars({ data, pick, label }: { data: TrendWeek[]; pick: (w: TrendWeek) => number; label: string }) {
  const vals = data.map(pick);
  const max = Math.max(1, ...vals);
  const last = vals.length >= 2 ? vals[vals.length - 2] : 0;
  const before = vals.length >= 3 ? vals[vals.length - 3] : 0;
  return (
    <div className="seo-trend">
      <div className="seo-trend-head"><span>{label}</span><strong>{Math.round(last)}</strong>{before > 0 && <span className={last >= before ? 'ws-up' : 'ws-down'}>{last >= before ? '▲' : '▼'} {Math.abs(Math.round(((last - before) / before) * 100))}%</span>}</div>
      <svg viewBox={`0 0 ${data.length * 10} 40`} className="seo-bars" role="img" aria-label={`${label}, last ${data.length} weeks`} preserveAspectRatio="none">
        {vals.map((v, i) => (
          <rect key={i} x={i * 10 + 1} y={40 - (v / max) * 38} width={8} height={Math.max(1, (v / max) * 38)} rx={2}
            className={i === vals.length - 1 ? 'is-partial' : ''}><title>{`Week of ${weekText(data[i].week)}: ${Math.round(v)}`}</title></rect>
        ))}
      </svg>
    </div>
  );
}

/** Today: the score, what to do first, and what changed. */
export function SeoToday({ data, onChanged, toast }: { data: TodayData; onChanged: () => void; toast: (m: string) => void }) {
  const [area, setArea] = useState('All');
  const [busy, setBusy] = useState<string | null>(null);
  const areas = useMemo(() => ['All', ...Object.keys(data.counts)], [data.counts]);
  const todos = data.todos.filter((t) => area === 'All' || t.area === area);
  const done = async (key: string) => {
    setBusy(key);
    try { await crm.post('/api/v1/seo/todo/done', { key }); toast('Marked done. It comes back in 7 days if the problem is still there.'); onChanged(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };
  const tone = data.score >= 75 ? 'is-good' : data.score >= 50 ? 'is-mid' : 'is-low';
  return (
    <div className="seo-today">
      <section className="crm-card ws-card seo-score-card">
        <div className={`seo-score ${tone}`} aria-label={`SEO score ${data.score} out of 100`}><strong>{data.score}</strong><span>/ 100</span></div>
        <ul className="seo-parts">
          {data.parts.map((p) => (
            <li key={p.key} title={p.note}>
              <div className="seo-part-head"><span>{p.label}</span><span className="crm-sub">{p.measured ? `${Math.round(p.score)} / ${p.max}` : 'not measured yet'}</span></div>
              <div className="seo-meter"><span style={{ width: `${p.measured ? (p.score / p.max) * 100 : 0}%` }} /></div>
              <p className="crm-sub">{p.note}</p>
            </li>
          ))}
        </ul>
        <p className="crm-sub" style={{ margin: 0, gridColumn: '1 / -1' }}>
          The score counts only what is measured so far. Website last checked {data.crawledAt ? when(data.crawledAt) : 'not yet'}; indexing {data.indexedAt ? when(data.indexedAt) : 'not yet'}.
        </p>
      </section>

      {data.alerts.length > 0 && (
        <section className="crm-card ws-card" aria-label="Alerts">
          <h2 className="ws-h2"><AlertTriangle size={17} aria-hidden /> What changed</h2>
          <ul className="seo-alerts">{data.alerts.map((a, i) => <li key={i}><Pill tone={a.tone}>{a.kind === 'rank' ? 'Rank' : a.kind === 'review' ? 'Review' : a.kind === 'hide' ? 'Hidden page' : a.kind === 'bots' ? 'Check figures' : 'Drop'}</Pill> {a.text}</li>)}</ul>
        </section>
      )}

      <section className="crm-card ws-card" aria-label="Last 12 weeks">
        <h2 className="ws-h2">Last 12 weeks</h2>
        <div className="seo-trends">
          <Bars data={data.trend} pick={(w) => w.searchClicks} label="Visits from Google search" />
          {data.trend.some((w) => w.organicVisits != null) && (
            <Bars data={data.trend} pick={(w) => w.organicVisits ?? 0} label="Visits from search in Analytics" />
          )}
          <Bars data={data.trend} pick={(w) => w.searchShown} label="Times shown in Google" />
          <Bars data={data.trend} pick={(w) => w.calls} label="Calls from the Google listing" />
          <Bars data={data.trend} pick={(w) => w.directions} label="Direction requests" />
        </div>
        <p className="crm-sub" style={{ margin: 0 }}>The big number is the last full week; the faded bar is the week still being counted (Google shows figures 2 to 5 days late). Search Console clicks should be close to the visits Analytics saw from search; if clicks run well above them for two weeks, some may be bots.</p>
      </section>

      <section className="crm-card ws-card" aria-label="To do">
        <div className="ws-card-head">
          <h2 className="ws-h2">To do, most important first <span className="crm-sub">({data.todos.length})</span></h2>
        </div>
        <div className="crm-chips" role="group" aria-label="Area">
          {areas.map((a) => <button key={a} type="button" className="crm-chip" aria-pressed={area === a} onClick={() => setArea(a)}>{a}{a !== 'All' ? ` · ${data.counts[a]}` : ''}</button>)}
        </div>
        {todos.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>Nothing to do here right now.</p> : (
          <ol className="seo-todos">
            {todos.map((t) => (
              <li key={t.key}>
                <div className="seo-todo-head">
                  <strong>{t.title}</strong>
                  <span className="seo-todo-tags"><Pill tone="info">{t.area}</Pill><Pill tone="neutral">{t.who}</Pill>{t.card && <Pill tone="accent">{t.card}</Pill>}</span>
                </div>
                <p>{t.why}</p>
                <div className="seo-todo-actions">
                  {t.itemId && <Link className="ws-link" href={`/admin/website?id=${encodeURIComponent(t.itemId)}`}>Open in Manage website</Link>}
                  {t.path && data.site && <a className="ws-link" href={`${data.site}${t.path}`} target="_blank" rel="noreferrer">Open page <ExternalLink size={12} aria-hidden /></a>}
                  <button type="button" className="ws-link" disabled={busy === t.key} onClick={() => void done(t.key)}><Check size={13} aria-hidden /> {busy === t.key ? 'Saving…' : 'Done'}</button>
                </div>
              </li>
            ))}
          </ol>
        )}
      </section>
    </div>
  );
}
