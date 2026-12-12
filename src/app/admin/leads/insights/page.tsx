'use client';

import { useCallback, useEffect, useState } from 'react';
import Link from 'next/link';
import { ClipboardPlus, RefreshCw, Sparkles } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { useNow } from '@/lib/crm/live';
import { Empty, ErrorBox, friendlyError, PageHead, Skeleton, useToast } from '@/components/crm/ui';
import '@/components/crm/wa/wa-leads.css';

interface Point { point: string; chats: { leadId: string; phone: string }[] }
interface Learnings { at: string; days: number; leads: number; worked: Point[]; lost: Point[]; change: Point[] }
interface Insights {
  days: number;
  funnel: { stage: string; n: number }[];
  bySource: { source: string; label: string; leads: number; contacted: number; booked: number; came: number; admitted: number; lost: number }[];
  byOwner: { owner: string; name: string; leads: number; firstReplyMins: number | null; booked: number; came: number; lost: number }[];
  lostReasons: { reason: string; n: number }[];
  firstReplyMedianMins: number | null; fastBookRate: number; slowBookRate: number;
  learnings: Learnings | null;
}

const PERIODS = [{ d: 7, l: 'This week' }, { d: 30, l: 'Last 30 days' }, { d: 90, l: 'Last 3 months' }];
const SOURCES = [
  { v: '', l: 'All sources' }, { v: 'ad', l: 'Facebook / Instagram ads' }, { v: 'whatsapp', l: 'WhatsApp' }, { v: 'camp', l: 'Camps' },
  { v: 'partner', l: 'Partners' }, { v: 'google_listing', l: 'Google listing' }, { v: 'google_ads', l: 'Google ads' }, { v: 'web', l: 'Website' },
];
const mins = (m: number | null) => (m == null ? '–' : m < 60 ? `${Math.max(1, Math.round(m))} min` : `${Math.floor(m / 60)} h ${Math.round(m % 60)} min`);
const pct = (a: number, b: number) => (b > 0 ? `${Math.round((a / b) * 100)}%` : '–');
const fmt = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit', timeZone: 'Asia/Kolkata' });

/** Leads → Conversion & learnings: what happened to every lead, by source and by person, and what to change next week. */
export default function LeadInsightsPage() {
  const [days, setDays] = useState(30);
  const [source, setSource] = useState('');
  const [d, setD] = useState<Insights | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [writing, setWriting] = useState(false);
  const [toast, showToast] = useToast();
  const now = useNow(60000);

  const load = useCallback(async () => {
    try { setD(await crm.get<Insights>(`/api/v1/leads/insights?days=${days}${source ? `&source=${source}` : ''}`)); setErr(null); }
    catch (e) { setErr(friendlyError(e)); }
  }, [days, source]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  const write = async () => {
    setWriting(true);
    try { const l = await crm.post<Learnings>(`/api/v1/leads/insights/learnings?days=${Math.max(days, 14)}`); setD((x) => (x ? { ...x, learnings: l } : x)); showToast('Vita has written this week’s learnings.'); }
    catch (e) { showToast(friendlyError(e)); } finally { setWriting(false); }
  };
  const toBoard = async (l: Learnings) => {
    try {
      const description = l.change.map((p) => `• ${p.point}`).join('\n');
      await crm.post('/api/v1/work/cards', { title: 'Lead desk: changes from this week’s learnings', description, priority: 'high' });
      showToast('Added to the team board.');
    } catch (e) { showToast(friendlyError(e)); }
  };

  const top = d?.funnel[0]?.n ?? 0;
  const stale = d?.learnings ? now - new Date(d.learnings.at).getTime() > 7 * 86400000 : true;

  return (
    <main className="crm-page">
      <PageHead title="Leads · Conversion & learnings" sub="What happened to every lead, how fast the team replied, and what to change.">
        <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'flex-end' }}>
          <label className="crm-field">Period
            <select className="crm-select" value={days} onChange={(e) => setDays(Number(e.target.value))}>{PERIODS.map((p) => <option key={p.d} value={p.d}>{p.l}</option>)}</select>
          </label>
          <label className="crm-field">Source
            <select className="crm-select" value={source} onChange={(e) => setSource(e.target.value)}>{SOURCES.map((s) => <option key={s.v} value={s.v}>{s.l}</option>)}</select>
          </label>
        </div>
      </PageHead>
      {err && <ErrorBox message={err} onRetry={load} />}
      {!d ? <Skeleton h={520} /> : (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
          <section className="crm-card" aria-label="From lead to patient">
            <div className="crm-card-head"><h2 className="crm-h2">From lead to patient</h2></div>
            {top === 0 ? <Empty title="No leads in this period" /> : (
              <>
                <div className="li-funnel">
                  {d.funnel.map((f, i) => (
                    <div key={f.stage} className="li-stage">
                      <span>{f.stage}</span>
                      <div className="li-bar" aria-hidden><i style={{ width: `${top ? Math.max(2, (f.n / top) * 100) : 0}%` }} /></div>
                      <div className="li-stage-n"><strong>{f.n}</strong><span>{i === 0 ? '' : pct(f.n, d.funnel[i - 1].n)}</span></div>
                    </div>
                  ))}
                </div>
                <p className="crm-sub" style={{ margin: '12px 0 0' }}>
                  Median first reply: <strong>{mins(d.firstReplyMedianMins)}</strong>. Leads answered within 15 minutes booked {Math.round(d.fastBookRate * 100)}% of the time; later replies {Math.round(d.slowBookRate * 100)}%.
                </p>
              </>
            )}
          </section>

          <div className="li-two">
            <section className="crm-card" aria-label="By source">
              <div className="crm-card-head"><h2 className="crm-h2">By source</h2></div>
              <div className="crm-table-wrap"><table className="crm-table">
                <thead><tr><th>Source</th><th>Leads</th><th>Contacted</th><th>Booked</th><th>Came</th><th>Lost</th></tr></thead>
                <tbody>{d.bySource.map((s) => <tr key={s.source}><td><strong>{s.label}</strong></td><td>{s.leads}</td><td>{s.contacted}</td><td>{s.booked} <span className="crm-sub">{pct(s.booked, s.leads)}</span></td><td>{s.came}</td><td>{s.lost}</td></tr>)}</tbody>
              </table></div>
            </section>
            <section className="crm-card" aria-label="By team member">
              <div className="crm-card-head"><h2 className="crm-h2">By team member</h2></div>
              <div className="crm-table-wrap"><table className="crm-table">
                <thead><tr><th>Person</th><th>Leads</th><th>First reply</th><th>Booked</th><th>Came</th><th>Lost</th></tr></thead>
                <tbody>{d.byOwner.map((o) => <tr key={o.owner}><td><strong>{o.name}</strong></td><td>{o.leads}</td><td>{mins(o.firstReplyMins)}</td><td>{o.booked}</td><td>{o.came}</td><td>{o.lost}</td></tr>)}</tbody>
              </table></div>
            </section>
          </div>

          {d.lostReasons.length > 0 && (
            <section className="crm-card" aria-label="Why leads were lost">
              <div className="crm-card-head"><h2 className="crm-h2">Why leads were lost</h2><span className="crm-sub">From the “Why” box on each lead’s journey</span></div>
              <div className="crm-table-wrap"><table className="crm-table">
                <thead><tr><th>Reason</th><th>Leads</th></tr></thead>
                <tbody>{d.lostReasons.map((r) => <tr key={r.reason}><td>{r.reason}</td><td>{r.n}</td></tr>)}</tbody>
              </table></div>
            </section>
          )}

          <section className="crm-card" aria-label="Learnings">
            <div className="crm-card-head">
              <h2 className="crm-h2"><Sparkles size={16} aria-hidden /> Learnings</h2>
              <span className="crm-sub">{d.learnings ? `Written by Vita on ${fmt.format(new Date(d.learnings.at))} from ${d.learnings.leads} leads` : 'Vita reads the chats of booked, came and lost leads and writes what to change.'}</span>
              <button type="button" className={`crm-btn is-sm ${stale ? '' : 'is-secondary'}`} style={{ marginLeft: 'auto' }} disabled={writing} onClick={() => void write()}>
                <RefreshCw size={14} aria-hidden /> {writing ? 'Vita is reading the chats…' : d.learnings ? 'Write again' : 'Write this week’s learnings'}
              </button>
            </div>
            {!d.learnings ? <p className="crm-sub" style={{ margin: 0 }}>Nothing written yet. Names and numbers are taken out before Vita reads the chats.</p> : (
              <>
                <div className="li-learn">
                  <LearnCol title="What worked" tone="ok" points={d.learnings.worked} />
                  <LearnCol title="Why leads were lost" tone="bad" points={d.learnings.lost} />
                  <LearnCol title="Change next week" tone="do" points={d.learnings.change} />
                </div>
                <div style={{ display: 'flex', gap: 8, marginTop: 12, flexWrap: 'wrap', alignItems: 'center' }}>
                  <button type="button" className="crm-btn is-sm" disabled={!d.learnings.change.length} onClick={() => void toBoard(d.learnings!)}><ClipboardPlus size={14} aria-hidden /> Add the changes to the team board</button>
                  {stale && <span className="crm-sub">More than a week old: write again for this week.</span>}
                </div>
              </>
            )}
          </section>
        </div>
      )}
      {toast}
    </main>
  );
}

function LearnCol({ title, tone, points }: { title: string; tone: 'ok' | 'bad' | 'do'; points: Point[] }) {
  return (
    <div className={`li-col is-${tone}`}>
      <h3>{title}</h3>
      {points.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>Nothing stood out.</p> : (
        <ul>
          {points.map((p, i) => (
            <li key={i}>
              {p.point}
              {p.chats.length > 0 && (
                <span className="li-chats">
                  {p.chats.slice(0, 4).map((c, j) => <Link key={c.leadId} className="wa-link" href={`/admin/whatsapp?tab=leads&c=${c.phone}`}>chat {j + 1}</Link>)}
                </span>
              )}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
