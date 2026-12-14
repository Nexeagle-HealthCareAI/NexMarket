'use client';

import { useState } from 'react';
import { Pencil } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Modal, friendlyError } from '@/components/crm/ui';
import { avgPlace, weekText, type RankTarget, type RanksData } from './shared';

function Line({ t }: { t: RankTarget }) {
  const pts = t.weeks.map((w, i) => ({ i, p: w.position ?? null }));
  const known = pts.filter((x) => x.p != null) as { i: number; p: number }[];
  if (known.length < 2) return <span className="crm-sub">–</span>;
  const max = Math.max(20, ...known.map((x) => x.p));
  const w = (t.weeks.length - 1) * 10;
  const y = (p: number) => ((p - 1) / (max - 1)) * 30 + 2;
  return (
    <svg viewBox={`0 0 ${w} 34`} className="seo-line" role="img" aria-label={`Place over ${t.weeks.length} weeks`}>
      <line x1={0} x2={w} y1={y(10)} y2={y(10)} className="seo-line-p1"><title>Bottom of page one (place 10)</title></line>
      <polyline points={known.map((x) => `${x.i * 10},${y(x.p)}`).join(' ')} />
      {known.map((x) => <circle key={x.i} cx={x.i * 10} cy={y(x.p)} r={1.8}><title>{`Week of ${weekText(t.weeks[x.i].week)}: place ${x.p}`}</title></circle>)}
    </svg>
  );
}

/** Ranks: target searches by town, week by week. A lower place is better; 1 to 10 is Google's first page. */
export function SeoRanks({ data, editable, onChanged, toast }: { data: RanksData; editable: boolean; onChanged: () => void; toast: (m: string) => void }) {
  const [town, setTown] = useState('All');
  const [editing, setEditing] = useState(false);
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const rows = data.targets.filter((t) => town === 'All' || t.town === town);
  const openEdit = () => { setText(data.targets.map((t) => `${t.label} ; ${t.match} ; ${t.town}`).join('\n')); setEditing(true); };
  const save = async () => {
    const targets = text.split('\n').map((l) => l.split(';').map((x) => x.trim())).filter((x) => x[0] && x[1]).map(([label, match, t]) => ({ label, match, town: t || 'Any' }));
    setBusy(true);
    try { await crm.put('/api/v1/seo/ranks/targets', { targets }); toast(`Saved ${targets.length} target searches.`); setEditing(false); onChanged(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <section className="crm-card ws-card">
      <div className="ws-card-head">
        <h2 className="ws-h2">Target searches by town</h2>
        {editable && <button type="button" className="crm-btn is-secondary is-sm" onClick={openEdit}><Pencil size={14} aria-hidden /> Edit targets</button>}
      </div>
      <p className="crm-sub" style={{ margin: 0 }}>
        Each target counts every Google search that contains its words (Purnea and Purnia count the same, pathar and pathri too). Place is the average position when shown, weighted by showings; 1 to 10 is page one. Map position by town comes in phase 4.
      </p>
      <div className="crm-chips" role="group" aria-label="Town">
        {['All', ...data.towns].map((t) => <button key={t} type="button" className="crm-chip" aria-pressed={town === t} onClick={() => setTown(t)}>{t}</button>)}
      </div>
      <div className="crm-table-wrap"><table className="crm-table seo-ranks">
        <thead><tr><th>Search</th><th>Town</th><th>Place, last 4 weeks</th><th>Change</th><th>Trend</th><th>Shown (4 wk)</th><th>Visits (4 wk)</th><th>Searches behind it</th></tr></thead>
        <tbody>{rows.map((t) => {
          const now = avgPlace(t.weeks, 4); const before = avgPlace(t.weeks, 4, 4);
          const shown = t.weeks.slice(-4).reduce((s, w) => s + w.impressions, 0);
          const clicks = t.weeks.slice(-4).reduce((s, w) => s + w.clicks, 0);
          const diff = now != null && before != null ? before - now : null;
          return (
            <tr key={t.label} className={shown === 0 ? 'is-muted' : ''}>
              <td><strong>{t.label}</strong></td>
              <td>{t.town}</td>
              <td className="ws-num">{now != null ? <span className={now <= 10 ? 'seo-p1' : now <= 20 ? 'seo-p2' : 'seo-p3'}>{now.toFixed(1)}</span> : <span className="crm-sub">not shown</span>}</td>
              <td className="ws-num">{diff == null || Math.abs(diff) < 0.5 ? <span className="crm-sub">same</span> : diff > 0 ? <span className="ws-up">▲ {diff.toFixed(1)}</span> : <span className="ws-down">▼ {(-diff).toFixed(1)}</span>}</td>
              <td><Line t={t} /></td>
              <td className="ws-num">{Math.round(shown)}</td>
              <td className="ws-num">{Math.round(clicks)}</td>
              <td className="crm-sub seo-searches">{t.topSearches.join(' · ') || '–'}</td>
            </tr>
          );
        })}</tbody>
      </table></div>
      {editing && (
        <Modal title="Edit target searches" onClose={() => setEditing(false)}>
          <p className="crm-sub">One per line: <code>label ; words to match ; town</code>. Words match the start of a word, so <code>urolog</code> covers urologist and urology. Put <code>|</code> between alternatives, for example <code>pathri|stone</code>.</p>
          <textarea className="crm-textarea" rows={16} value={text} onChange={(e) => setText(e.target.value)} aria-label="Target searches" />
          <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 10 }}>
            <button type="button" className="crm-btn is-secondary" onClick={() => setEditing(false)}>Cancel</button>
            <button type="button" className="crm-btn" disabled={busy} onClick={() => void save()}>{busy ? 'Saving…' : 'Save'}</button>
          </div>
        </Modal>
      )}
    </section>
  );
}
