'use client';

import { useState } from 'react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, friendlyError, Skeleton, useLoader } from '@/components/crm/ui';
import { peakText } from '@/components/crm/google/KeywordPlanner';

interface Dept {
  department: string; searches: number; months: number[]; levels: number[]; peaks: number[]; dueSoon: boolean;
  topWords: string[]; topic: { id: string; name: string } | null;
}
interface Res { district: string | null; districts: string[]; month: number; departments: Dept[]; hasData: boolean }

const MONTH = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
const WORD = ['no data', 'much quieter', 'quieter', 'usual', 'busier', 'busiest'];
const n0 = new Intl.NumberFormat('en-IN');

/**
 * Keywords → Plan: when each department is searched most, month by month, for all of Bihar or one district, read
 * against each department's own average; and the departments whose busy season starts soon enough to act on now.
 */
export function Seasonality({ editable, onOpen, onBrief, toast }: { editable: boolean; onOpen: (id: string) => void; onBrief: () => void; toast: (m: string) => void }) {
  const [district, setDistrict] = useState('');
  const data = useLoader(() => crm.get<Res>(`/api/v1/keywords/seasonality${district ? `?district=${encodeURIComponent(district)}` : ''}`), [district]);
  const [table, setTable] = useState(false);
  const [busy, setBusy] = useState('');
  const d = data.data;

  const brief = async (topicId: string) => {
    setBusy(topicId);
    try { await crm.post(`/api/v1/keywords/topics/${topicId}/brief`); toast('Brief written. It is on the board below.'); onBrief(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(''); }
  };

  if (data.error) return <ErrorBox message={data.error} onRetry={data.reload} />;
  if (!d) return <Skeleton h={320} />;
  if (!d.hasData && !district) {
    return (
      <section className="crm-card ks-empty">
        <h2 className="crm-h2">Seasons</h2>
        <p className="crm-sub" style={{ margin: 0 }}>When each department is searched most shows here once Keyword Planner has given monthly searches. Press <strong>Refresh volumes</strong> above (it needs Google Ads in Google → Setup).</p>
      </section>
    );
  }
  const now = d.month - 1;
  const due = d.departments.filter((x) => x.dueSoon);

  return (
    <div className="ks">
      <section className="crm-card ks-cal" aria-labelledby="ks-h">
        <div className="ks-head">
          <div>
            <h2 id="ks-h" className="crm-h2" style={{ margin: 0 }}>When each department is searched most</h2>
            <p className="crm-sub" style={{ margin: '4px 0 0' }}>Darker means more searches than that department&apos;s own average. From Keyword Planner, last 12 months.</p>
          </div>
          <label className="ks-pick">District
            <select className="crm-select" value={district} onChange={(e) => setDistrict(e.target.value)}>
              <option value="">All of Bihar</option>
              {d.districts.map((x) => <option key={x} value={x}>{x}</option>)}
            </select>
          </label>
        </div>

        {d.departments.length === 0 ? <p className="crm-sub">No monthly numbers for {district} yet. They come with the next Refresh volumes.</p> : table ? (
          <div className="crm-table-wrap">
            <table className="crm-table ks-table">
              <thead><tr><th scope="col">Department</th>{MONTH.map((m) => <th key={m} scope="col" className="wb-num">{m}</th>)}</tr></thead>
              <tbody>
                {d.departments.map((x) => (
                  <tr key={x.department}><th scope="row">{x.department}</th>{x.months.map((v, i) => <td key={i} className="wb-num">{n0.format(v)}</td>)}</tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : (
          <div className="ks-scroll">
            <div className="ks-grid" role="table" aria-label="Searches by department and month">
              <div role="row" className="ks-row">
                <span role="columnheader" className="ks-dept" />
                {MONTH.map((m, i) => <span key={m} role="columnheader" className={`ks-m${i === now ? ' is-now' : ''}`}>{m}</span>)}
              </div>
              {d.departments.map((x) => (
                <div key={x.department} role="row" className="ks-row">
                  <span role="rowheader" className="ks-dept">{x.topic ? <button type="button" className="ks-link" onClick={() => onOpen(x.topic!.id)}>{x.department}</button> : x.department}</span>
                  {x.levels.map((l, i) => (
                    <span key={i} role="cell" className={`ks-cell is-l${l}${i === now ? ' is-now' : ''}`} title={`${x.department}, ${MONTH[i]}: ${n0.format(x.months[i])} searches (${WORD[l]})`}>
                      <span className="crm-sr">{MONTH[i]}: {WORD[l]}</span>
                    </span>
                  ))}
                </div>
              ))}
            </div>
          </div>
        )}

        <div className="ks-legend">
          <span>Quieter</span>
          {[1, 2, 3, 4, 5].map((l) => <span key={l} className={`ks-key is-l${l}`} aria-hidden />)}
          <span>Busier</span>
          <span className="ks-nowkey"><span aria-hidden /> This month</span>
          <button type="button" className="wa-link" onClick={() => setTable((t) => !t)}>{table ? 'See it as a calendar' : 'See it as a table'}</button>
        </div>
      </section>

      <section className="crm-card ks-due" aria-labelledby="ks-due">
        <h2 id="ks-due" className="crm-h2" style={{ margin: 0 }}>Start now for what&apos;s coming</h2>
        <p className="crm-sub" style={{ margin: 0 }}>Pages take 6–10 weeks to show in Google, so these are due now.</p>
        {due.length === 0 ? <p className="crm-sub">No department&apos;s busy season starts in the next three months{district ? ` in ${district}` : ''}.</p> : due.map((x) => (
          <article key={x.department} className="ks-card">
            <div className="ks-card-top"><h3>{x.department}</h3><span className="kp-flag is-rank">Busy {peakText(x.peaks)}</span></div>
            <p>People search {x.topWords.map((w) => `“${w}”`).join(', ')}.{x.topic ? ` Biggest topic: ${x.topic.name}.` : ''}</p>
            {editable && x.topic && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy === x.topic.id} onClick={() => void brief(x.topic!.id)}>{busy === x.topic.id ? 'Writing…' : 'Write a content brief'}</button>}
          </article>
        ))}
      </section>
    </div>
  );
}
