'use client';

import { Suspense, useState } from 'react';
import Link from 'next/link';
import { ArrowRightLeft, LayoutGrid, Plus, Users } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { kindLabel, switchCentre, useChain } from '@/lib/crm/chain';
import { PageTabs, usePageTab } from '@/components/crm/PageTabs';
import { Empty, ErrorBox, friendlyError, Modal, PageHead, Pill, Skeleton, useLoader, useToast } from '@/components/crm/ui';

interface Row {
  key: string; name: string; kinds?: string | null; town?: string | null; headOffice: boolean; status: string;
  leads: number; booked: number; came: number; medianReplyMinutes?: number | null; spend?: number | null; spendPerPatient?: number | null;
  lateCallbacks: number; chatsWaiting: number; sentOut: number; receivedIn: number; error?: string | null;
}
interface Board { chain: { id: string; name: string } | null; days: number; rows: Row[] }
interface PersonCentre { key: string; name: string; agentId: string; role?: string | null; active: boolean; chainAdmin: boolean }
interface People {
  people: { personId: string; name: string; centres: PersonCentre[] }[];
  others: { agentId: string; name: string; role: string }[];
  centres: { key: string; name: string }[];
  roles: string[];
}
interface Transfer { id: string; from: string; fromName: string; to: string; toName: string; name?: string | null; note?: string | null; at: string; status?: string | null; outgoing: boolean }

const ROLE: Record<string, string> = { Admin: 'Admin', MarketingManager: 'Marketing manager', HospitalRep: 'Desk', DigitalMarketing: 'Digital marketing' };
const STATUS: Record<string, string> = { new: 'New', contacted: 'Contacted', appointment: 'Booked', arrived: 'Came', admitted: 'Admitted', lost: 'Not interested' };
const PERIODS = [{ d: 1, l: 'Today' }, { d: 7, l: 'Last 7 days' }, { d: 30, l: '30 days' }];
const rupees = (n?: number | null) => (n == null ? '–' : `₹${Math.round(n).toLocaleString('en-IN')}`);
const mins = (m?: number | null) => (m == null ? '–' : m < 60 ? `${Math.max(1, Math.round(m))} min` : `${Math.floor(m / 60)} h ${Math.round(m % 60)} min`);
const day = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', timeZone: 'Asia/Kolkata' });

export default function ChainPageWrap() {
  return <Suspense fallback={<main className="crm-page"><Skeleton h={400} /></main>}><ChainPage /></Suspense>;
}

/** All centres: every centre of the chain on one board, who works where, and patients sent between centres. */
function ChainPage() {
  const chain = useChain();
  const [tab, setTab] = usePageTab(['board', 'people', 'sent'] as const, 'board');
  const [toast, showToast] = useToast();

  if (!chain) return <main className="crm-page"><Skeleton h={400} /></main>;
  if (!chain.chain || chain.centres.length < 2) {
    return (
      <main className="crm-page">
        <PageHead title="All centres" sub="Run a hospital, its clinics, labs and other centres from one sign-in." />
        <Empty title="This is your only centre so far">
          {chain.canAddCentre ? <>Add a clinic, lab or another centre. It gets its own data and sign-in name, and you can copy settings from this centre. <Link href="/admin/chain/new" className="crm-btn" style={{ marginTop: 12 }}><Plus size={16} aria-hidden /> New centre</Link></>
            : 'Your admin can add centres to the chain.'}
        </Empty>
      </main>
    );
  }
  if (!chain.chainAdmin) {
    return <main className="crm-page"><PageHead title="All centres" /><Empty title="For chain admins">Use the centre switcher at the top to move between your centres.</Empty></main>;
  }

  return (
    <main className="crm-page">
      <PageHead title={`${chain.chain.name}: every centre`} sub="The same numbers as Improve, for each centre side by side. Open a centre to work in it.">
        <Link href="/admin/chain/new" className="crm-btn"><Plus size={16} aria-hidden /> New centre</Link>
      </PageHead>
      <PageTabs label="All centres" value={tab} onChange={setTab} tabs={[
        { key: 'board', label: 'Board', icon: LayoutGrid },
        { key: 'people', label: 'Who works where', icon: Users },
        { key: 'sent', label: 'Patients sent', icon: ArrowRightLeft },
      ]} />
      {tab === 'board' && <BoardTab />}
      {tab === 'people' && <PeopleTab toast={showToast} />}
      {tab === 'sent' && <SentTab />}
      {toast}
    </main>
  );
}

function BoardTab() {
  const [days, setDays] = useState(7);
  const { data, error, reload } = useLoader(() => crm.get<Board>(`/api/v1/chain/board?days=${days}`), [days]);
  const [opening, setOpening] = useState<string | null>(null);
  if (error) return <ErrorBox message={error} onRetry={reload} />;
  const rows = data?.rows ?? [];
  const live = rows.filter((r) => r.status === 'active' && !r.error);
  const sum = (f: (r: Row) => number) => live.reduce((n, r) => n + f(r), 0);
  const spend = live.some((r) => r.spend != null) ? sum((r) => r.spend ?? 0) : null;
  const came = sum((r) => r.came);
  const open = async (key: string, path = '/admin/today') => { setOpening(key); try { await switchCentre(key, path); } catch { setOpening(null); } };

  return (
    <div className="ch-board">
      <div className="crm-chips" role="group" aria-label="Period">
        {PERIODS.map((p) => <button key={p.d} type="button" className="crm-chip" aria-pressed={days === p.d} onClick={() => setDays(p.d)}>{p.l}</button>)}
      </div>
      {!data ? <Skeleton h={360} /> : <>
        <section className="ch-kpis" aria-label="All centres together">
          <div><span>Leads</span><strong>{sum((r) => r.leads)}</strong><small>all centres</small></div>
          <div><span>Booked</span><strong>{sum((r) => r.booked)}</strong><small>{sum((r) => r.leads) ? `${Math.round((100 * sum((r) => r.booked)) / sum((r) => r.leads))}% of leads` : '–'}</small></div>
          <div><span>Came</span><strong>{came}</strong><small>patients who visited</small></div>
          <div><span>Ads spend</span><strong>{rupees(spend)}</strong><small>{spend != null && came ? `${rupees(spend / came)} per patient who came` : 'Google and Meta ads'}</small></div>
          <div className={sum((r) => r.lateCallbacks) ? 'is-warn' : ''}><span>Late call backs</span><strong>{sum((r) => r.lateCallbacks)}</strong><small>{sum((r) => r.chatsWaiting)} chats waiting</small></div>
        </section>
        <section className="crm-card is-flush" aria-labelledby="by-centre">
          <div className="crm-card-head"><h2 className="crm-h2" id="by-centre">By centre</h2></div>
          <div className="crm-table-wrap">
            <table className="crm-table ch-table">
              <thead><tr><th>Centre</th><th>Leads</th><th>First reply</th><th>Booked</th><th>Came</th><th>Ads spend</th><th title="Ads spend per patient who came">Per patient</th><th>Late call backs</th><th title="Patients sent to / received from other centres">Sent / in</th><th><span className="sr-only">Open</span></th></tr></thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={r.key}>
                    <td><strong>{r.name}</strong><span className="crm-cell-sub">{[kindLabel(r.kinds), r.town, r.headOffice ? 'head office' : null].filter(Boolean).join(' · ')}</span></td>
                    {r.status !== 'active' ? <td colSpan={8} className="crm-sub">Setting up</td>
                      : r.error ? <td colSpan={8} className="crm-sub">{r.error}</td> : <>
                        <td>{r.leads}</td><td>{mins(r.medianReplyMinutes)}</td><td>{r.booked}</td><td>{r.came}</td><td>{rupees(r.spend)}</td><td>{rupees(r.spendPerPatient)}</td>
                        <td>{r.lateCallbacks ? <Pill tone="bad">{r.lateCallbacks}</Pill> : 0}</td><td>{r.sentOut} / {r.receivedIn}</td>
                      </>}
                    <td><button type="button" className="crm-btn is-secondary is-sm" disabled={!!opening || r.status !== 'active'} onClick={() => void open(r.key)}>{opening === r.key ? 'Opening…' : 'Open'}</button></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
        <p className="crm-sub">Leads, first reply, booked and came are counted the way Improve counts them in each centre; ads spend is Google and Meta ads for the period.</p>
      </>}
    </div>
  );
}

function PeopleTab({ toast }: { toast: (m: string) => void }) {
  const current = useChain()?.current ?? '';
  const { data, error, reload } = useLoader(() => crm.get<People>('/api/v1/chain/people'));
  const [give, setGive] = useState<{ personId?: string; agentId?: string; name: string; has: string[] } | null>(null);
  const [busy, setBusy] = useState(false);
  if (error) return <ErrorBox message={error} onRetry={reload} />;
  if (!data) return <Skeleton h={320} />;

  const revoke = async (personId: string, c: PersonCentre, name: string) => {
    if (!window.confirm(`Take ${name} out of ${c.name}? Their account there is switched off; nothing they did is removed.`)) return;
    setBusy(true);
    try { await crm.post('/api/v1/chain/people/revoke', { personId, from: c.key }); reload(); toast(`${name} no longer works in ${c.name}.`); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  return (
    <div className="ch-people">
      <p className="crm-sub" style={{ margin: 0 }}>One person, one sign-in. Give them one centre or several, with a role in each. People see the centre switcher only when they have more than one centre.</p>
      <div className="ch-people-grid">
        {data.people.map((p) => (
          <section key={p.personId} className="crm-card ch-person">
            <div className="ch-person-head">
              <strong>{p.name}</strong>
              <span className="crm-sub">{p.centres.length} centre{p.centres.length === 1 ? '' : 's'}</span>
              <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => setGive({ personId: p.personId, name: p.name, has: p.centres.filter((c) => c.active).map((c) => c.key) })}>Give a centre</button>
            </div>
            <ul className="ch-person-list">
              {p.centres.map((c) => (
                <li key={c.key}>
                  <span>{c.name}</span>
                  <Pill tone={c.active ? 'info' : 'neutral'}>{c.active ? ROLE[c.role ?? ''] ?? c.role : 'Switched off'}</Pill>
                  {c.chainAdmin && <Pill tone="accent">Chain admin</Pill>}
                  {!c.chainAdmin && <button type="button" className="nt-link" disabled={busy} onClick={() => void revoke(p.personId, c, p.name)}>Remove</button>}
                </li>
              ))}
            </ul>
          </section>
        ))}
      </div>
      {data.others.length > 0 && (
        <section className="crm-card" aria-labelledby="only-here">
          <h2 className="crm-h2" id="only-here">Only in this centre</h2>
          <ul className="ch-person-list">
            {data.others.map((o) => (
              <li key={o.agentId}>
                <span>{o.name}</span><Pill tone="neutral">{ROLE[o.role] ?? o.role}</Pill>
                <button type="button" className="nt-link" onClick={() => setGive({ agentId: o.agentId, name: o.name, has: [current] })}>Give another centre</button>
              </li>
            ))}
          </ul>
        </section>
      )}
      {give && <GiveCentre who={give} centres={data.centres.filter((c) => !give.has.includes(c.key))} roles={data.roles} onClose={() => setGive(null)}
        onDone={(m) => { setGive(null); reload(); toast(m); }} />}
    </div>
  );
}

function GiveCentre({ who, centres, roles, onClose, onDone }: {
  who: { personId?: string; agentId?: string; name: string }; centres: { key: string; name: string }[]; roles: string[];
  onClose: () => void; onDone: (m: string) => void;
}) {
  const [to, setTo] = useState(centres[0]?.key ?? '');
  const [role, setRole] = useState('HospitalRep');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const save = async () => {
    setBusy(true); setErr(null);
    try {
      await crm.post('/api/v1/chain/people/grant', { personId: who.personId, agentId: who.agentId, to, role });
      onDone(`${who.name} now works in ${centres.find((c) => c.key === to)?.name ?? to} as ${ROLE[role] ?? role}.`);
    } catch (e) { setErr(friendlyError(e)); setBusy(false); }
  };
  return (
    <Modal title={`Give ${who.name} a centre`} onClose={onClose}
      actions={<><button type="button" className="crm-btn is-secondary" onClick={onClose}>Cancel</button>
        <button type="button" className="crm-btn" disabled={busy || !to} onClick={() => void save()}>{busy ? 'Saving…' : 'Give access'}</button></>}>
      <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
        {centres.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>{who.name} already works in every centre of the chain.</p> : <label className="crm-field">Centre
          <select className="crm-select" value={to} onChange={(e) => setTo(e.target.value)}>{centres.map((c) => <option key={c.key} value={c.key}>{c.name}</option>)}</select>
        </label>}
        <label className="crm-field">Role there
          <select className="crm-select" value={role} onChange={(e) => setRole(e.target.value)}>{roles.map((r) => <option key={r} value={r}>{ROLE[r] ?? r}</option>)}</select>
        </label>
        <p className="crm-sub" style={{ margin: 0 }}>They sign in with the same password and move there with the centre switcher. Their role in that centre decides what they can open there.</p>
        {err && <p className="crm-error" role="alert">{err}</p>}
      </div>
    </Modal>
  );
}

function SentTab() {
  const { data, error, reload } = useLoader(() => crm.get<{ items: Transfer[] }>('/api/v1/chain/transfers?days=90'));
  if (error) return <ErrorBox message={error} onRetry={reload} />;
  if (!data) return <Skeleton h={240} />;
  if (data.items.length === 0) return <Empty title="No patients sent yet">On a lead, press &quot;Send to another centre&quot; to send a patient from one centre to another. They show here with what happened at the other end.</Empty>;
  return (
    <section className="crm-card is-flush">
      <div className="crm-table-wrap">
        <table className="crm-table">
          <thead><tr><th>Day</th><th>Patient</th><th>From</th><th>To</th><th>Why</th><th>At the other centre</th></tr></thead>
          <tbody>
            {data.items.map((t) => (
              <tr key={t.id}>
                <td>{day.format(new Date(t.at))}</td><td>{t.name ?? '–'}</td><td>{t.fromName}</td><td>{t.toName}</td>
                <td className="crm-sub">{t.note ?? '–'}</td>
                <td>{t.status ? <Pill tone={t.status === 'arrived' || t.status === 'admitted' ? 'ok' : t.status === 'lost' ? 'bad' : 'info'}>{STATUS[t.status] ?? t.status}</Pill> : '–'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  );
}
