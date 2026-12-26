'use client';

import { useState } from 'react';
import { crm } from '@/lib/sync/api-client';
import { useAccess } from '@/lib/crm/access';
import { ErrorBox, friendlyError, PageHead, Pill, Skeleton, useLoader, useToast } from '@/components/crm/ui';

interface FunnelRow { source: string; label: string; leads: number; replied: number; booked: number; arrived: number; admitted: number }
interface Period {
  from: string; to: string; leads: number; replied: number; booked: number; arrived: number; admitted: number;
  medianReplyMinutes: number | null; repliedIn15Share: number | null; visitsDue: number; visitsCame: number; bySource: FunnelRow[];
}
interface Scorecard {
  now: Period; before: Period;
  callbacks: { open: number; late: number; doneInPeriod: number; medianHoursLate: number | null; lateByOwner: { who: string; late: number }[] };
  spend: { googleAds: number | null; meta: number | null; adPatients: number; costPerAdPatient: number | null; note: string | null };
  chatsUnanswered: number;
  leaks: { area: string; text: string; count: number; weight: number }[];
  note: string;
}
interface Version { n: number; text: string; why: string; status: string; by: string; via: string; at: string; decidedBy?: string | null; decidedAt?: string | null }
interface BookRow { key: string; title: string; area: string; active: { n: number; at: string } | null; proposed: { n: number; why: string; by: string; via: string; at: string } | null; versions: number }
interface Book { key: string; title: string; area: string; active: Version | null; proposed: Version | null; versions: Version[] }
interface Entry {
  id: string; at: string; area: string; kind: string; title: string; detail?: string | null; source?: string | null;
  metric?: string | null; before?: string | null; after?: string | null; checkOn?: string | null; status: string; result?: string | null; by: string; via: string;
}

const day = (s: string) => new Date(s).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', timeZone: 'Asia/Kolkata' });
const pct = (a: number, b: number) => (b > 0 ? `${Math.round((100 * a) / b)}%` : '–');

/** Change against the period before; `lowerIsBetter` for times. */
function Delta({ now, before, lowerIsBetter }: { now: number | null; before: number | null; lowerIsBetter?: boolean }) {
  if (now == null || before == null || now === before) return null;
  const better = lowerIsBetter ? now < before : now > before;
  return <span className={better ? 'ws-up' : 'ws-down'}> {now > before ? '▲' : '▼'}{Math.abs(now - before)}</span>;
}

function Stat({ label, now, before, lowerIsBetter, suffix }: { label: string; now: number | null; before: number | null; lowerIsBetter?: boolean; suffix?: string }) {
  return (
    <div>
      <strong className="ws-num">{now ?? '–'}{now != null ? suffix : ''}</strong>
      <Delta now={now} before={before} lowerIsBetter={lowerIsBetter} />
      <div className="crm-sub">{label}</div>
    </div>
  );
}

function ScorecardCard() {
  const [days, setDays] = useState(7);
  const { data, error, loading, reload } = useLoader(() => crm.get<Scorecard>(`/api/v1/improve/scorecard?days=${days}`), [days]);
  if (loading && !data) return <Skeleton h={360} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  const { now, before, callbacks: cb, spend } = data;
  return (
    <section className="crm-card ws-card">
      <div className="ws-card-head">
        <h2 className="ws-h2">Scorecard</h2>
        <select className="crm-input" value={days} onChange={(e) => setDays(Number(e.target.value))} aria-label="Days" style={{ width: 'auto' }}>
          {[1, 7, 14, 28].map((d) => <option key={d} value={d}>{d === 1 ? 'Yesterday' : `Last ${d} days`}</option>)}
        </select>
      </div>
      <p className="crm-sub" style={{ margin: 0 }}>{day(now.from)} to {day(now.to)}, against the {days === 1 ? 'day' : `${days} days`} before. Measured on patients who came, not on leads.</p>
      <div className="seo-filters" style={{ gap: 22, flexWrap: 'wrap' }}>
        <Stat label="new leads" now={now.leads} before={before.leads} />
        <Stat label="booked" now={now.booked} before={before.booked} />
        <Stat label="came" now={now.arrived} before={before.arrived} />
        <Stat label="admitted" now={now.admitted} before={before.admitted} />
        <Stat label="median first reply" now={now.medianReplyMinutes} before={before.medianReplyMinutes} lowerIsBetter suffix=" min" />
        <Stat label="late call backs now" now={cb.late} before={null} />
        <Stat label="chats waiting" now={data.chatsUnanswered} before={null} />
      </div>

      <h3 className="ws-h2" style={{ fontSize: 15 }}>Where patients are lost</h3>
      {data.leaks.length === 0 ? <p className="crm-sub">Nothing stands out in these days.</p> : (
        <ol style={{ margin: 0, paddingLeft: 20, display: 'grid', gap: 6 }}>
          {data.leaks.map((l, i) => <li key={i}><Pill tone={l.weight >= 75 ? 'bad' : l.weight >= 55 ? 'warn' : 'neutral'}>{l.area}</Pill> {l.text}</li>)}
        </ol>
      )}

      <div className="crm-table-wrap">
        <table className="crm-table">
          <thead><tr><th>Source</th><th>Leads</th><th>Replied</th><th>Booked</th><th>Came</th><th>Admitted</th><th>Came / leads</th></tr></thead>
          <tbody>
            {now.bySource.map((s) => (
              <tr key={s.source}><td>{s.label}</td><td>{s.leads}</td><td>{s.replied}</td><td>{s.booked}</td><td>{s.arrived}</td><td>{s.admitted}</td><td>{pct(s.arrived, s.leads)}</td></tr>
            ))}
          </tbody>
        </table>
      </div>
      <p className="crm-sub" style={{ margin: 0 }}>
        Visits booked in these days: {now.visitsDue}, came {now.visitsCame}. Call backs: {cb.open} open, {cb.late} late
        {cb.lateByOwner.length > 0 && ` (${cb.lateByOwner.map((o) => `${o.who} ${o.late}`).join(', ')})`}, {cb.doneInPeriod} done
        {cb.medianHoursLate != null && `, typically ${cb.medianHoursLate} h after the time promised`}.
        {' '}Ads: Google ₹{spend.googleAds ?? '–'}, Meta ₹{spend.meta ?? '–'}, {spend.adPatients} came from ads
        {spend.costPerAdPatient != null && ` (₹${spend.costPerAdPatient} each)`}.{spend.note ? ` ${spend.note}` : ''}
      </p>
      <p className="crm-sub" style={{ margin: 0 }}>{data.note}</p>
    </section>
  );
}

function PlaybookView({ k, canDecide, toast, onChanged }: { k: string; canDecide: boolean; toast: (m: string) => void; onChanged: () => void }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<Book>(`/api/v1/improve/playbooks/${encodeURIComponent(k)}`), [k]);
  const [busy, setBusy] = useState(false);
  if (loading && !data) return <Skeleton h={160} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  const decide = async (n: number, action: 'approve' | 'reject' | 'rollback') => {
    setBusy(true);
    try {
      await crm.post(`/api/v1/improve/playbooks/${encodeURIComponent(k)}/decide`, { n, action });
      toast(action === 'approve' ? `Version ${n} is now in use.` : action === 'reject' ? `Version ${n} turned down.` : `Back to version ${n}.`);
      void reload(); onChanged();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <div style={{ display: 'grid', gap: 10 }}>
      {data.proposed && (
        <div className="crm-card" style={{ padding: 12 }}>
          <strong>Waiting for approval: version {data.proposed.n}</strong>
          <div className="crm-sub">By {data.proposed.via === 'claude' ? 'Claude' : data.proposed.by}, {day(data.proposed.at)}. Why: {data.proposed.why}</div>
          <pre style={{ whiteSpace: 'pre-wrap', fontSize: 13, margin: '8px 0' }}>{data.proposed.text}</pre>
          {canDecide && (
            <div style={{ display: 'flex', gap: 8 }}>
              <button type="button" className="crm-btn is-sm" disabled={busy} onClick={() => void decide(data.proposed!.n, 'approve')}>Approve</button>
              <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void decide(data.proposed!.n, 'reject')}>Turn down</button>
            </div>
          )}
        </div>
      )}
      {data.active ? (
        <div>
          <strong>In use: version {data.active.n}</strong>
          <span className="crm-sub"> since {day(data.active.decidedAt ?? data.active.at)}{data.active.decidedBy ? `, approved by ${data.active.decidedBy}` : ''}</span>
          <pre style={{ whiteSpace: 'pre-wrap', fontSize: 13, margin: '6px 0' }}>{data.active.text}</pre>
        </div>
      ) : <p className="crm-sub">No version in use yet.</p>}
      {data.versions.filter((v) => v.status === 'retired' || v.status === 'rejected').length > 0 && (
        <details>
          <summary className="crm-sub">Earlier versions</summary>
          {data.versions.filter((v) => v.status === 'retired' || v.status === 'rejected').map((v) => (
            <div key={v.n} style={{ borderTop: '1px solid var(--crm-line, #e5e7eb)', padding: '8px 0' }}>
              <strong>Version {v.n}</strong> <Pill tone="neutral">{v.status === 'retired' ? 'was in use' : 'turned down'}</Pill>
              <span className="crm-sub"> {day(v.at)}. {v.why}</span>
              {canDecide && <button type="button" className="crm-btn is-secondary is-sm" style={{ marginLeft: 8 }} disabled={busy} onClick={() => void decide(v.n, 'rollback')}>Use this again</button>}
              <pre style={{ whiteSpace: 'pre-wrap', fontSize: 12, margin: '6px 0' }}>{v.text}</pre>
            </div>
          ))}
        </details>
      )}
    </div>
  );
}

function PlaybooksCard({ canDecide, toast }: { canDecide: boolean; toast: (m: string) => void }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<BookRow[]>('/api/v1/improve/playbooks'), []);
  const [open, setOpen] = useState<string | null>(null);
  if (loading && !data) return <Skeleton h={200} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  const waiting = data.filter((b) => b.proposed).length;
  return (
    <section className="crm-card ws-card">
      <div className="ws-card-head"><h2 className="ws-h2">Playbooks</h2>{waiting > 0 && <Pill tone="warn">{waiting} waiting for approval</Pill>}</div>
      <p className="crm-sub" style={{ margin: 0 }}>
        The written rules the automated jobs follow. Claude proposes changes with the evidence; nothing changes until an admin or the marketing manager approves it here, and any earlier version can be put back.
      </p>
      {data.length === 0 ? <p className="crm-sub">No playbooks yet. Claude will propose the first ones from the current rules.</p> : (
        <div style={{ display: 'grid', gap: 8 }}>
          {data.map((b) => (
            <div key={b.key} className="crm-card" style={{ padding: 12 }}>
              <button type="button" className="crm-link" style={{ background: 'none', border: 0, padding: 0, cursor: 'pointer', textAlign: 'left', width: '100%' }} onClick={() => setOpen(open === b.key ? null : b.key)} aria-expanded={open === b.key}>
                <strong>{b.title}</strong> <Pill tone="neutral">{b.area}</Pill>{' '}
                {b.active ? <span className="crm-sub">version {b.active.n} in use</span> : <span className="crm-sub">not in use yet</span>}
                {b.proposed && <> <Pill tone="warn">change proposed</Pill></>}
              </button>
              {open === b.key && <div style={{ marginTop: 10 }}><PlaybookView k={b.key} canDecide={canDecide} toast={toast} onChanged={() => void reload()} /></div>}
            </div>
          ))}
        </div>
      )}
    </section>
  );
}

const STATUS_TONE: Record<string, 'ok' | 'warn' | 'bad' | 'neutral' | 'info'> = { open: 'info', kept: 'ok', reverted: 'bad', noted: 'neutral' };

function LedgerCard() {
  const [filter, setFilter] = useState<'all' | 'open' | 'due'>('all');
  const q = filter === 'due' ? '?due=true' : filter === 'open' ? '?status=open' : '';
  const { data, error, loading, reload } = useLoader(() => crm.get<Entry[]>(`/api/v1/improve/ledger${q}`), [q]);
  return (
    <section className="crm-card ws-card">
      <div className="ws-card-head"><h2 className="ws-h2">Lessons and changes</h2></div>
      <p className="crm-sub" style={{ margin: 0 }}>Each change names the figure it should move and the day to look again; then it is kept or reverted on the result.</p>
      <div className="crm-chips" role="group" aria-label="Show">
        {(['all', 'open', 'due'] as const).map((f) => <button key={f} type="button" className="crm-chip" aria-pressed={filter === f} onClick={() => setFilter(f)}>{f === 'all' ? 'All' : f === 'open' ? 'Being tested' : 'Due for a check'}</button>)}
      </div>
      {loading && !data ? <Skeleton h={160} /> : error || !data ? <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} /> : data.length === 0 ? <p className="crm-sub">Nothing here yet.</p> : (
        <div className="crm-table-wrap">
          <table className="crm-table">
            <thead><tr><th>Day</th><th>Area</th><th>What</th><th>Figure</th><th>Status</th></tr></thead>
            <tbody>
              {data.map((e) => (
                <tr key={e.id}>
                  <td>{day(e.at)}</td>
                  <td>{e.area}</td>
                  <td><strong>{e.title}</strong>{e.detail && <div className="crm-sub">{e.detail}</div>}{e.result && <div className="crm-sub">Result: {e.result}</div>}<div className="crm-sub">{e.kind}{e.via === 'claude' ? ', by Claude' : ''}{e.source ? `, from ${e.source}` : ''}</div></td>
                  <td>{e.metric ? <>{e.metric}: {e.before ?? '?'}{e.after ? ` → ${e.after}` : ''}{e.checkOn && e.status === 'open' && <div className="crm-sub">check {day(e.checkOn)}</div>}</> : '–'}</td>
                  <td><Pill tone={STATUS_TONE[e.status] ?? 'neutral'}>{e.status}</Pill></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}

/** Improve: the daily scorecard, the playbooks the automated jobs follow, and what was learnt and changed. */
export default function ImprovePage() {
  const { access } = useAccess();
  const [toast, showToast] = useToast();
  const canDecide = !!access && (access.isAdmin || access.role.replace(/[\s_]/g, '').toLowerCase() === 'marketingmanager');
  return (
    <main className="crm-page">
      <PageHead title="Improve" sub="Every day: measure, find where patients are lost, change one rule, check it." />
      <div className="seo-today">
        <ScorecardCard />
        <PlaybooksCard canDecide={canDecide} toast={showToast} />
        <LedgerCard />
      </div>
      {toast}
    </main>
  );
}
