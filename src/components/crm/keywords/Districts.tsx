'use client';

import { useState } from 'react';
import Link from 'next/link';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, Skeleton, useLoader } from '@/components/crm/ui';
import { num } from './shared';

interface Row { district: string; searches: number; enquiries: number; came: number; per100?: number | null; cells: number[]; topTopics: { id: string; name: string; searches: number }[] }
interface AreasRes { departments: string[]; fromPlanner: boolean; rows: Row[] }

/** Shades from light to dark blue; text colour flips on the dark ones so it stays readable. */
function shade(v: number, max: number): { background: string; color: string } {
  const t = max > 0 ? v / max : 0;
  if (v === 0) return { background: 'var(--grey-soft)', color: 'var(--text-2)' };
  if (t > 0.66) return { background: '#0a4e94', color: '#fff' };
  if (t > 0.4) return { background: '#0a72d6', color: '#fff' };
  if (t > 0.2) return { background: '#8cc0f0', color: '#0e1525' };
  if (t > 0.08) return { background: '#c3dcf6', color: '#0e1525' };
  return { background: '#e4effb', color: '#0e1525' };
}

/**
 * Keywords → Districts: how many of the people searching in each district reach the hospital, weakest first; the chosen
 * district's searches and ways to reach them; and searches by department and district.
 */
export function Districts({ onOpen, onPlanCamp }: { onOpen: (id: string) => void; onPlanCamp: (district: string) => void }) {
  const data = useLoader(() => crm.get<AreasRes>('/api/v1/keywords/areas'));
  const [picked, setPicked] = useState<string | null>(null);
  const d = data.data;
  if (data.error) return <ErrorBox message={data.error} onRetry={data.reload} />;
  if (!d) return <Skeleton h={420} />;
  if (d.rows.length === 0) return <Empty title="No district figures yet">Press Refresh volumes once Google Ads is connected: Keyword Planner gives searches per district. Until then, only keywords that name a district are counted.</Empty>;

  const rated = d.rows.filter((r) => r.searches >= 50 && r.per100 != null);
  const rows = [...rated].sort((a, b) => (a.per100 ?? 0) - (b.per100 ?? 0)).concat(d.rows.filter((r) => !rated.includes(r)));
  const best = Math.max(0.1, ...rated.map((r) => r.per100 ?? 0));
  const sel = rows.find((r) => r.district === picked) ?? rows[0];
  const tmax = Math.max(1, ...sel.topTopics.map((t) => t.searches));
  const max = Math.max(1, ...d.rows.flatMap((r) => r.cells));

  return (
    <div className="kwx">
      <div className="kwx-split">
        <section className="crm-card kwd-list" aria-labelledby="kwd-h">
          <h2 id="kwd-h" className="crm-h2">How many searchers reach us</h2>
          <p className="crm-sub" style={{ margin: 0 }}>Enquiries in 90 days for every 100 searches a month. Lowest first, because that is where the work is. A district is known from the partner who sent the lead, the camp they came from, or the place in their message.</p>
          {rows.map((r) => {
            const weak = r.per100 != null && r.per100 < best / 3;
            return (
              <button key={r.district} type="button" aria-pressed={r === sel} className={`kwd-row${r === sel ? ' is-on' : ''}`} onClick={() => setPicked(r.district)}>
                <span className="kwd-top"><strong>{r.district}</strong><span>{r.per100 != null ? <><b>{r.per100}</b> per 100</> : 'too few searches'}</span></span>
                <span className="kwx-meter" aria-hidden><span className={weak ? 'is-weak' : undefined} style={{ width: `${r.per100 != null ? Math.min(100, (r.per100 / best) * 100) : 0}%` }} /></span>
                <span className="crm-sub">{num(r.searches)} searches · {r.enquiries} enquiries · {r.came} came</span>
              </button>
            );
          })}
        </section>

        <section className="crm-card kwd-detail" aria-labelledby="kwd-sel">
          <div>
            {sel === rows[0] && sel.per100 != null && <span className="crm-sub">Fewest enquiries for its searches</span>}
            <h2 id="kwd-sel" className="kwt-panel-title">{sel.district}</h2>
          </div>
          <div className="kwt-facts is-three">
            <div><strong>{num(sel.searches)}</strong><span>searches a month</span></div>
            <div><strong>{sel.enquiries}</strong><span>enquiries, 90 days</span></div>
            <div><strong>{sel.came}</strong><span>came to the hospital</span></div>
          </div>
          {sel.topTopics.length > 0 && (
            <div className="kwt-block">
              <h3 className="kwd-h3">What people there search for</h3>
              {sel.topTopics.map((t) => (
                <div key={t.id} className="kwt-area is-wide">
                  <button type="button" className="kwx-link is-small" onClick={() => onOpen(t.id)}>{t.name}</button>
                  <span className="kwx-meter" aria-hidden><span style={{ width: `${(t.searches / tmax) * 100}%` }} /></span>
                  <strong>{num(t.searches)}</strong>
                </div>
              ))}
            </div>
          )}
          <div className="kwt-block">
            <h3 className="kwd-h3">Ways to reach them</h3>
            <div className="kwd-ways">
              <div>
                <strong>A health camp</strong>
                <span>{sel.topTopics.length ? `${sel.topTopics.slice(0, 2).map((t) => t.name).join(' and ')} lead the searches here.` : 'Screen for what people there search about.'}</span>
                <button type="button" className="crm-btn is-sm" onClick={() => onPlanCamp(sel.district)}>Plan a camp</button>
              </div>
              <div>
                <strong>Ads only in {sel.district}</strong>
                <span>An ad group limited to the district, for its top topics.</span>
                <Link className="crm-btn is-secondary is-sm" href="/admin/google?tab=planner">Forecast it</Link>
              </div>
              <div>
                <strong>Partner visits</strong>
                <span>Field agents share a tracked WhatsApp link with partners there.</span>
                <Link className="crm-btn is-secondary is-sm" href="/admin/lead-sources?tab=links">Make a link</Link>
              </div>
            </div>
          </div>
        </section>
      </div>

      <section className="crm-card kwd-heat" aria-labelledby="kwd-hm">
        <div className="kwx-head">
          <h2 id="kwd-hm" className="crm-h2">Searches by department and district</h2>
          <span className="crm-sub">Searches a month. Darker means more.{d.fromPlanner ? '' : ' Only keywords that name a district are counted until Keyword Planner runs.'}</span>
        </div>
        <div className="crm-table-wrap">
          <table className="kw-heat">
            <thead><tr><th scope="col">District</th>{d.departments.map((x) => <th key={x} scope="col">{x}</th>)}</tr></thead>
            <tbody>
              {d.rows.map((r) => (
                <tr key={r.district}>
                  <th scope="row">{r.district}</th>
                  {r.cells.map((v, i) => <td key={d.departments[i]} style={shade(v, max)}>{v ? num(v) : '—'}</td>)}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>
    </div>
  );
}
