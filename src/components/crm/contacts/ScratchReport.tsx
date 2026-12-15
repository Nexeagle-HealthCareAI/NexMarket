'use client';

import { useEffect, useState, type ReactNode } from 'react';
import { Camera, Download, ExternalLink, FileSpreadsheet, Info, PhoneCall, Search, TriangleAlert, Upload, X } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, friendlyError, PageHead, Pill, Skeleton, useLoader, useToast, type Tone } from '@/components/crm/ui';

interface Rec {
  id: string; name: string; person?: string | null; type: string; typeLabel: string; phone: string; phoneShow: string; phone2?: string | null;
  address?: string | null; town?: string | null; district: string; state?: string | null; hours?: string | null; source: string; sourceUrl?: string | null;
  status: string; statusLabel: string; waConsent: boolean; note?: string | null; ownerId?: string | null; ownerName?: string | null; nextOn?: string | null;
  calledAt?: string | null; createdAt: string;
}
interface ListRes {
  total: number; page: number; size: number; rows: Rec[];
  counts: { total: number; fresh: number; spoke: number; interested: number; partners: number; dead: number; review: number };
  districts: { name: string; n: number; called: number }[];
  types: { key: string; label: string }[]; statuses: { key: string; label: string }[]; people: { agentId: string; name: string }[];
}
interface Detail { record: Rec; sources: { label: string; url?: string | null; at: string }[]; history: { at: string; by: string; text: string }[] }
interface Run {
  id: string; districts: string[]; kinds: string[]; sources: string[]; status: string; searched: number; total: number; found: number; added: number;
  progress: Record<string, number>; note?: string | null; createdBy: string; createdAt: string; updatedAt: string;
}
interface RunsRes { runs: Run[]; districts: string[]; kinds: { key: string; label: string }[]; sources: { key: string; label: string }[] }

const TONE: Record<string, Tone> = { review: 'warn', new: 'neutral', interested: 'ok', callback: 'warn', not_interested: 'neutral', wrong: 'bad', closed: 'bad', partner: 'accent' };
const SIZE = 50;
const n = (x: number) => x.toLocaleString('en-IN');
const when = (iso: string) => new Date(iso).toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' });
const tel = (p: string) => (p.startsWith('91') && p.length === 12 ? `+${p}` : p);

/**
 * All contacts → Scratch report: clinics, nursing homes, medical stores, labs, RMP clinics, ambulances and shops whose
 * numbers are listed publicly across the seven districts, each with where it was found, for the field team to call or
 * visit. Nobody here gets WhatsApp until they agree on a call.
 */
export function ScratchReport({ tabs, find, onFind }: { tabs: ReactNode; find: boolean; onFind: (on: boolean) => void }) {
  const [toast, showToast] = useToast();
  if (find) return <main className="crm-page"><FindMore toast={showToast} onBack={() => onFind(false)} />{toast}</main>;
  return <ScratchList tabs={tabs} onFind={() => onFind(true)} toast={showToast} toastEl={toast} />;
}

function ScratchList({ tabs, onFind, toast, toastEl }: { tabs: ReactNode; onFind: () => void; toast: (m: string) => void; toastEl: ReactNode }) {
  const [q, setQ] = useState('');
  const [query, setQuery] = useState('');
  const [district, setDistrict] = useState('');
  const [type, setType] = useState('');
  const [status, setStatus] = useState('');
  const [page, setPage] = useState(1);
  const [open, setOpen] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [ping, setPing] = useState(0);

  useEffect(() => { const t = setTimeout(() => { setQuery(q.trim()); setPage(1); }, 300); return () => clearTimeout(t); }, [q]);
  const filters = () => {
    const sp = new URLSearchParams();
    if (query) sp.set('q', query);
    if (district) sp.set('district', district);
    if (type) sp.set('type', type);
    if (status) sp.set('status', status);
    return sp;
  };
  const data = useLoader(() => {
    const sp = filters(); sp.set('page', String(page)); sp.set('size', String(SIZE));
    return crm.get<ListRes>(`/api/v1/contact-book/scratch?${sp}`);
  }, [query, district, type, status, page, ping]);
  const d = data.data;
  const pages = d ? Math.max(1, Math.ceil(d.total / SIZE)) : 1;
  const max = Math.max(1, ...(d?.districts ?? []).map((x) => x.n));
  const reload = () => setPing((x) => x + 1);

  const exportCsv = async () => {
    setBusy(true);
    try { await crm.download(`/api/v1/contact-book/scratch/export?${filters()}`, `scratch-report-${new Date().toISOString().slice(0, 10)}.csv`); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const pickDistrict = (x: string) => { setDistrict((cur) => (cur === x ? '' : x)); setPage(1); };

  return (
    <main className="crm-page">
      <PageHead title="All contacts" sub="Clinics, nursing homes, medical stores, labs and shops whose numbers are listed publicly, for the team to call or visit.">
        <button type="button" className="crm-btn is-secondary" disabled={busy || !d?.counts.total} onClick={() => void exportCsv()}><Download size={16} aria-hidden /> {busy ? 'Preparing…' : 'Export to Excel'}</button>
        <button type="button" className="crm-btn" onClick={onFind}><Search size={16} aria-hidden /> Find more contacts</button>
      </PageHead>
      {tabs}

      <div className="sr-note"><Info size={17} aria-hidden /><span>Only numbers that a clinic, shop or centre lists publicly, each with where it was found. Call or visit first: these numbers get no WhatsApp until the person says yes, so the hospital number stays safe.</span></div>

      {data.error && !d && <ErrorBox message={data.error} onRetry={data.reload} />}
      {!d && !data.error && <Skeleton h={420} />}
      {d && (
        <>
          {d.counts.review > 0 && <ReviewBox count={d.counts.review} toast={toast} onDone={reload} />}

          <section className="crm-kpis" aria-label="Totals">
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">Records</span><span className="crm-kpi-value">{n(d.counts.total)}</span><span className="crm-sub">across {d.districts.filter((x) => x.n > 0).length} districts</span></div>
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">Not called yet</span><span className="crm-kpi-value">{n(d.counts.fresh)}</span><span className="crm-sub">waiting for the field team</span></div>
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">Spoke to</span><span className="crm-kpi-value">{n(d.counts.spoke)}</span><span className="crm-sub">{n(d.counts.interested)} interested</span></div>
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">Became partners</span><span className="crm-kpi-value">{n(d.counts.partners)}</span><span className="crm-sub">add them in Partners</span></div>
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">Wrong or closed</span><span className="crm-kpi-value">{n(d.counts.dead)}</span><span className="crm-sub">kept, so they aren&apos;t added again</span></div>
          </section>

          <section className="crm-card" aria-label="By district">
            <div className="crm-card-head"><strong>By district</strong><span className="crm-sub">Tap a district to show only its contacts.</span></div>
            <div className="sr-districts">
              {d.districts.map((x) => (
                <button key={x.name} type="button" className="sr-district" aria-pressed={district === x.name} onClick={() => pickDistrict(x.name)}>
                  <strong>{x.name}</strong>
                  <span className="sr-district-n">{n(x.n)}</span>
                  <span className="sr-bar"><span style={{ width: `${Math.round((x.n / max) * 100)}%` }} /></span>
                  <span className="crm-sub">{n(x.called)} called</span>
                </button>
              ))}
            </div>
          </section>

          <section className="crm-card ab-filters" aria-label="Narrow the list">
            <label className="ab-search">
              <Search size={16} aria-hidden />
              <span className="crm-sr">Search</span>
              <input className="crm-input" type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Name, number, town or block" />
            </label>
            <div className="ab-selects">
              <label className="crm-field">District
                <select className="crm-select" value={district} onChange={(e) => { setDistrict(e.target.value); setPage(1); }}>
                  <option value="">All districts</option>
                  {d.districts.map((x) => <option key={x.name} value={x.name}>{x.name} ({x.n})</option>)}
                </select>
              </label>
              <label className="crm-field">Type
                <select className="crm-select" value={type} onChange={(e) => { setType(e.target.value); setPage(1); }}>
                  <option value="">All types</option>
                  {d.types.map((x) => <option key={x.key} value={x.key}>{x.label}</option>)}
                </select>
              </label>
              <label className="crm-field">Status
                <select className="crm-select" value={status} onChange={(e) => { setStatus(e.target.value); setPage(1); }}>
                  <option value="">Any status</option>
                  {d.statuses.map((x) => <option key={x.key} value={x.key}>{x.label}</option>)}
                </select>
              </label>
            </div>
          </section>

          <section className="crm-card is-flush">
            {d.rows.length === 0 ? (
              <div style={{ padding: 16 }}>
                <Empty title={d.counts.total ? 'Nothing matches' : 'No contacts yet'}>
                  {d.counts.total ? 'Try another district, type or status.' : 'Press Find more contacts to ask Claude to search the public listings for your districts.'}
                </Empty>
              </div>
            ) : (
              <div className="crm-table-wrap">
                <table className="crm-table sr-table">
                  <thead><tr><th>Name</th><th>Type</th><th>Phone (as listed)</th><th>Address</th><th>District</th><th>Found on</th><th>Status</th><th>With</th><th><span className="crm-sr">Call</span></th></tr></thead>
                  <tbody>
                    {d.rows.map((r) => (
                      <tr key={r.id}>
                        <td><button type="button" className="sr-name" onClick={() => setOpen(r.id)}>{r.name}</button>{r.person && <div className="crm-sub">{r.person}</div>}</td>
                        <td>{r.typeLabel}</td>
                        <td className="sr-num">{r.phoneShow}</td>
                        <td className="sr-addr"><div>{r.address ?? '—'}</div>{r.town && <div className="crm-sub">{r.town}</div>}</td>
                        <td>{r.district}</td>
                        <td className="crm-sub">{r.sourceUrl ? <a href={r.sourceUrl} target="_blank" rel="noreferrer noopener">{r.source}</a> : r.source}</td>
                        <td><Pill tone={TONE[r.status] ?? 'neutral'}>{r.statusLabel}</Pill>{r.nextOn && <div className="crm-sub">next {new Date(`${r.nextOn}T00:00:00`).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' })}</div>}</td>
                        <td className="crm-sub">{r.ownerName ?? '—'}</td>
                        <td><a className="crm-btn is-secondary is-sm" href={`tel:${tel(r.phone)}`} aria-label={`Call ${r.name}`}><PhoneCall size={14} aria-hidden /> Call</a></td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            {d.total > SIZE && (
              <div className="sr-pager">
                <span className="crm-sub">Showing {(page - 1) * SIZE + 1}–{Math.min(page * SIZE, d.total)} of {n(d.total)}</span>
                <span style={{ display: 'flex', gap: 6 }}>
                  <button type="button" className="crm-btn is-secondary is-sm" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous</button>
                  <button type="button" className="crm-btn is-secondary is-sm" disabled={page >= pages} onClick={() => setPage(page + 1)}>Next</button>
                </span>
              </div>
            )}
          </section>
        </>
      )}
      {open && d && <RecordPanel id={open} people={d.people} statuses={d.statuses} toast={toast} onClose={() => setOpen(null)} onSaved={reload} />}
      {toastEl}
    </main>
  );
}

/** Claude's finds, waiting for someone to check them before they join the report. */
function ReviewBox({ count, toast, onDone }: { count: number; toast: (m: string) => void; onDone: () => void }) {
  const [rows, setRows] = useState<Rec[] | null>(null);
  const [picked, setPicked] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [show, setShow] = useState(false);
  useEffect(() => { if (show) crm.get<{ rows: Rec[] }>('/api/v1/contact-book/scratch/review').then((r) => setRows(r.rows)).catch(() => setRows([])); }, [show, count]);

  const act = async (path: string, body: unknown, msg: (x: number) => string) => {
    setBusy(true);
    try { const r = await crm.post<{ added?: number; removed?: number }>(`/api/v1/contact-book/scratch/review/${path}`, body); toast(msg(r.added ?? r.removed ?? 0)); setPicked([]); onDone(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <section className="crm-card sr-review" aria-label="Check before adding">
      <div className="crm-card-head">
        <TriangleAlert size={17} aria-hidden />
        <strong>Check before adding</strong>
        <span className="crm-sub">{n(count)} found by Claude, not in the report yet</span>
        <span style={{ flex: 1 }} />
        <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setShow(!show)}>{show ? 'Hide' : 'Look at them'}</button>
        {show && picked.length > 0 && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void act('remove', { ids: picked }, (x) => `${x} removed.`)}>Remove {picked.length} ticked</button>}
        <button type="button" className="crm-btn is-sm" disabled={busy} onClick={() => void act('accept', { all: true }, (x) => `${n(x)} added to the Scratch report.`)}>Add all {n(count)}</button>
      </div>
      {show && (rows === null ? <Skeleton h={120} /> : (
        <div className="crm-table-wrap">
          <table className="crm-table sr-table">
            <thead><tr><th><span className="crm-sr">Pick</span></th><th>Name</th><th>Type</th><th>Phone</th><th>Town</th><th>District</th><th>Found on</th></tr></thead>
            <tbody>
              {rows.map((r) => (
                <tr key={r.id}>
                  <td><input type="checkbox" aria-label={`Pick ${r.name}`} checked={picked.includes(r.id)} onChange={(e) => setPicked((p) => (e.target.checked ? [...p, r.id] : p.filter((x) => x !== r.id)))} /></td>
                  <td><strong>{r.name}</strong>{r.person && <div className="crm-sub">{r.person}</div>}</td>
                  <td>{r.typeLabel}</td>
                  <td className="sr-num">{r.phoneShow}</td>
                  <td>{r.town ?? '—'}</td>
                  <td>{r.district}</td>
                  <td className="crm-sub">{r.sourceUrl ? <a href={r.sourceUrl} target="_blank" rel="noreferrer noopener">{r.source}</a> : r.source}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {count > rows.length && <p className="crm-sub" style={{ padding: '8px 12px' }}>Showing the first {rows.length}. Add all adds every one of the {n(count)}.</p>}
        </div>
      ))}
    </section>
  );
}

/** One record, in a panel on the right: call it, note what happened, and who follows up. */
function RecordPanel({ id, people, statuses, toast, onClose, onSaved }: {
  id: string; people: { agentId: string; name: string }[]; statuses: { key: string; label: string }[]; toast: (m: string) => void; onClose: () => void; onSaved: () => void;
}) {
  const [d, setD] = useState<Detail | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [f, setF] = useState({ status: '', note: '', ownerId: '', nextOn: '', waConsent: false });
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    let live = true;
    setD(null);
    crm.get<Detail>(`/api/v1/contact-book/scratch/${id}`).then((r) => {
      if (!live) return;
      setD(r);
      setF({ status: r.record.status, note: r.record.note ?? '', ownerId: r.record.ownerId ?? '', nextOn: r.record.nextOn ?? '', waConsent: r.record.waConsent });
    }).catch((e) => setErr(friendlyError(e)));
    return () => { live = false; };
  }, [id]);
  useEffect(() => { const k = (e: KeyboardEvent) => { if (e.key === 'Escape') onClose(); }; document.addEventListener('keydown', k); return () => document.removeEventListener('keydown', k); }, [onClose]);

  const save = async (patch?: Partial<typeof f>) => {
    const body = { ...f, ...patch };
    setBusy(true);
    try {
      await crm.patch(`/api/v1/contact-book/scratch/${id}`, body);
      const r = await crm.get<Detail>(`/api/v1/contact-book/scratch/${id}`);
      setD(r); setF({ status: r.record.status, note: r.record.note ?? '', ownerId: r.record.ownerId ?? '', nextOn: r.record.nextOn ?? '', waConsent: r.record.waConsent });
      toast('Saved.'); onSaved();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const r = d?.record;
  return (
    <div className="sr-backdrop" onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }}>
      <aside className="sr-panel" role="dialog" aria-modal="true" aria-label={r?.name ?? 'Record'}>
        <div className="sr-panel-head">
          <div style={{ flex: 1, minWidth: 0 }}>
            <div className="crm-sub">Scratch report{r ? ` · ${r.district}` : ''}</div>
            <h2 className="crm-h2" style={{ margin: '2px 0 0' }}>{r?.name ?? 'Loading…'}</h2>
            {r && <div className="crm-sub">{r.typeLabel}</div>}
          </div>
          <button type="button" className="crm-btn is-secondary is-sm" aria-label="Close" onClick={onClose} style={{ width: 36, padding: 0 }}><X size={16} /></button>
        </div>
        {err && <ErrorBox message={err} />}
        {!r && !err && <Skeleton h={300} />}
        {r && d && (
          <>
            <div className="sr-actions">
              <a className="crm-btn" href={`tel:${tel(r.phone)}`}><PhoneCall size={15} aria-hidden /> Call {r.phoneShow}</a>
              <button type="button" className="crm-btn is-secondary" disabled={busy || r.status === 'partner'} onClick={() => void save({ status: 'partner' })}>{r.status === 'partner' ? 'Partner' : 'Mark as partner'}</button>
            </div>
            <dl className="sr-facts">
              <dt>Person</dt><dd>{r.person ?? <span className="crm-sub">Not listed</span>}</dd>
              <dt>Phone</dt><dd>{r.phoneShow} <span className="crm-sub">(listed)</span></dd>
              {r.phone2 && <><dt>Other phone</dt><dd>{r.phone2}</dd></>}
              <dt>Address</dt><dd>{r.address ?? '—'}</dd>
              <dt>Town / block</dt><dd>{r.town ?? '—'}</dd>
              <dt>District</dt><dd>{r.district}{r.state ? `, ${r.state}` : ''}</dd>
              {r.hours && <><dt>Hours</dt><dd>{r.hours} <span className="crm-sub">(as listed)</span></dd></>}
            </dl>
            <section className="sr-block">
              <strong>Where we found it</strong>
              {d.sources.map((s, k) => (
                <div key={k} className="sr-src">
                  <ExternalLink size={15} aria-hidden />
                  <span>{s.url ? <a href={s.url} target="_blank" rel="noreferrer noopener">{s.label}</a> : s.label} <span className="crm-sub">· {when(s.at)}</span></span>
                </div>
              ))}
              {d.sources.length > 1 && <span className="crm-sub">The same number on {d.sources.length} pages, kept as one record.</span>}
            </section>
            <section className="sr-block">
              <strong>After the call</strong>
              <div className="crm-chips" role="group" aria-label="Outcome">
                {statuses.map((s) => <button key={s.key} type="button" className="crm-chip" aria-pressed={f.status === s.key} onClick={() => setF({ ...f, status: s.key })}>{s.label}</button>)}
              </div>
              <label className="sr-consent"><input type="checkbox" checked={f.waConsent} onChange={(e) => setF({ ...f, waConsent: e.target.checked })} /> <span>Agreed to get WhatsApp updates from the hospital <span className="crm-sub">(only if they said yes on the call)</span></span></label>
              <label className="crm-field">Note<textarea className="crm-textarea" rows={3} value={f.note} onChange={(e) => setF({ ...f, note: e.target.value })} maxLength={2000} /></label>
              <div className="sr-two">
                <label className="crm-field">Handled by
                  <select className="crm-select" value={f.ownerId} onChange={(e) => setF({ ...f, ownerId: e.target.value })}>
                    <option value="">Nobody yet</option>
                    {people.map((p) => <option key={p.agentId} value={p.agentId}>{p.name}</option>)}
                  </select>
                </label>
                <label className="crm-field">Next step on<input className="crm-input" type="date" value={f.nextOn} onChange={(e) => setF({ ...f, nextOn: e.target.value })} /></label>
              </div>
              <button type="button" className="crm-btn" disabled={busy} onClick={() => void save()}>{busy ? 'Saving…' : 'Save'}</button>
              {f.status === 'partner' && <span className="crm-sub">Add them in <a href="/admin/partners">Partners</a> too, so their referrals are credited.</span>}
            </section>
            <section className="sr-block">
              <strong>History</strong>
              <ol className="sr-hist">
                {d.history.map((h, k) => <li key={k}><span className="crm-sub">{when(h.at)}</span><span>{h.by}: {h.text}</span></li>)}
              </ol>
            </section>
          </>
        )}
      </aside>
    </div>
  );
}

/** Find more contacts: the team picks districts, kinds of places and where to look; Claude runs the search. */
function FindMore({ toast, onBack }: { toast: (m: string) => void; onBack: () => void }) {
  const data = useLoader(() => crm.get<RunsRes>('/api/v1/contact-book/scratch/runs'), []);
  const d = data.data;
  const [ds, setDs] = useState<string[] | null>(null);
  const [ks, setKs] = useState<string[]>(['doctor', 'nursing_home', 'pharmacy', 'lab', 'rmp']);
  const [ss, setSs] = useState<string[]>(['listings', 'government', 'websites']);
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const districts = ds ?? d?.districts ?? [];
  const tog = (list: string[], set: (x: string[]) => void, k: string) => set(list.includes(k) ? list.filter((x) => x !== k) : [...list, k]);
  const live = d?.runs.find((r) => r.status === 'requested' || r.status === 'running');

  const start = async () => {
    setBusy(true);
    try { await crm.post('/api/v1/contact-book/scratch/runs', { districts, kinds: ks, sources: ss, note }); toast('Asked. Claude picks it up in its next round and the progress shows here.'); await data.reload(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const cancel = async (id: string) => {
    try { await crm.patch(`/api/v1/contact-book/scratch/runs/${id}`, { status: 'cancelled' }); await data.reload(); } catch (e) { toast(friendlyError(e)); }
  };

  return (
    <>
      <PageHead title="Find more contacts" sub="Claude searches public listings, merges repeats by phone number, and puts what it finds in Check before adding, so nothing joins the report until someone looks.">
        <button type="button" className="crm-btn is-secondary" onClick={onBack}>← Scratch report</button>
      </PageHead>
      {data.error && !d && <ErrorBox message={data.error} onRetry={data.reload} />}
      {!d && !data.error && <Skeleton h={420} />}
      {d && (
        <>
          <div className="sr-grid2">
            <section className="crm-card sr-block">
              <strong>1. Where</strong>
              <div className="sr-ticks">
                {d.districts.map((x) => <label key={x} className="sr-tick"><input type="checkbox" checked={districts.includes(x)} onChange={() => tog(districts, setDs, x)} />{x}</label>)}
              </div>
            </section>
            <section className="crm-card sr-block">
              <strong>2. What kind of places</strong>
              <div className="sr-ticks">
                {d.kinds.map((x) => <label key={x.key} className="sr-tick"><input type="checkbox" checked={ks.includes(x.key)} onChange={() => tog(ks, setKs, x.key)} />{x.label}</label>)}
              </div>
            </section>
          </div>
          <section className="crm-card sr-block">
            <strong>3. Where to look</strong>
            <div className="sr-ticks is-3">
              {d.sources.map((x) => <label key={x.key} className="sr-tick"><input type="checkbox" checked={ss.includes(x.key)} onChange={() => tog(ss, setSs, x.key)} />{x.label}</label>)}
            </div>
            <div className="sr-warn"><TriangleAlert size={17} aria-hidden /><span>Kept out every time: personal mobiles from social media, WhatsApp groups or people-finder sites, anyone not offering a service to the public, and Google Maps data (its terms don&apos;t allow copying it out). Each record keeps the page it came from.</span></div>
            <label className="crm-field">Anything Claude should know (optional)<input className="crm-input" value={note} maxLength={500} onChange={(e) => setNote(e.target.value)} placeholder="e.g. start with Purnia medical stores near Line Bazar" /></label>
            <div style={{ display: 'flex', gap: 10, alignItems: 'center', flexWrap: 'wrap' }}>
              <button type="button" className="crm-btn" disabled={busy || !!live || !districts.length || !ks.length || !ss.length} onClick={() => void start()}><Search size={15} aria-hidden /> Start searching</button>
              <span className="crm-sub">{live ? 'A search is already waiting or running.' : `${districts.length} districts × ${ks.length} kinds = ${districts.length * ks.length} searches. You can leave this page.`}</span>
            </div>
          </section>
          <UploadBox districts={d.districts} toast={toast} />
          {d.runs.length > 0 && (
            <section className="crm-card sr-block">
              <strong>Searches</strong>
              {d.runs.map((r) => <RunRow key={r.id} r={r} kinds={d.kinds} onCancel={() => void cancel(r.id)} />)}
            </section>
          )}
        </>
      )}
    </>
  );
}

const RUN: Record<string, { l: string; tone: Tone }> = { requested: { l: 'Waiting for Claude', tone: 'warn' }, running: { l: 'Searching', tone: 'info' }, done: { l: 'Done', tone: 'ok' }, cancelled: { l: 'Cancelled', tone: 'neutral' } };

function RunRow({ r, kinds, onCancel }: { r: Run; kinds: { key: string; label: string }[]; onCancel: () => void }) {
  const st = RUN[r.status] ?? RUN.requested;
  const label = (k: string) => kinds.find((x) => x.key === k)?.label ?? k;
  const pct = r.total ? Math.round((r.searched / r.total) * 100) : 0;
  const live = r.status === 'requested' || r.status === 'running';
  return (
    <div className="sr-run">
      <div className="sr-run-head">
        <Pill tone={st.tone}>{st.l}</Pill>
        <span className="crm-sub">{r.createdBy} · {when(r.createdAt)}</span>
        <span style={{ flex: 1 }} />
        <span className="crm-sub">{r.searched} of {r.total} searches · {n(r.found)} found · {n(r.added)} added</span>
        {live && <button type="button" className="crm-btn is-ghost is-sm" onClick={onCancel}>Cancel</button>}
      </div>
      {live && <div className="sr-bar is-big"><span style={{ width: `${pct}%` }} /></div>}
      <div className="crm-table-wrap">
        <table className="crm-table sr-table">
          <thead><tr><th>District</th>{r.kinds.map((k) => <th key={k}>{label(k)}</th>)}</tr></thead>
          <tbody>
            {r.districts.map((dn) => (
              <tr key={dn}>
                <td><strong>{dn}</strong></td>
                {r.kinds.map((k) => {
                  const v = r.progress[`${dn}|${k}`];
                  return <td key={k} className="crm-sub">{v === undefined ? (live ? 'Waiting' : '—') : v < 0 ? 'Searching…' : `✓ ${v}`}</td>;
                })}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {r.note && <p className="crm-sub" style={{ margin: 0 }}>{r.note}</p>}
    </div>
  );
}

interface Up { id: string; kind: string; fileName: string; mime: string; size: number; district?: string | null; town?: string | null; note?: string | null; status: string; records: number; readNote?: string | null; byName?: string | null; createdAt: string; readAt?: string | null }

const UP: Record<string, { l: string; tone: Tone }> = { waiting: { l: 'Waiting for Claude', tone: 'warn' }, read: { l: 'Read', tone: 'ok' }, skipped: { l: 'Skipped', tone: 'neutral' } };

/** Signboard photos and lists the team uploads; Claude reads each and puts what it shows in Check before adding. */
function UploadBox({ districts, toast }: { districts: string[]; toast: (m: string) => void }) {
  const list = useLoader(() => crm.get<{ waiting: number; uploads: Up[] }>('/api/v1/contact-book/scratch/uploads'), []);
  const [kind, setKind] = useState<'photo' | 'list'>('photo');
  const [district, setDistrict] = useState('');
  const [town, setTown] = useState('');
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState<string | null>(null);

  const send = async (files: FileList | null) => {
    if (!files?.length) return;
    let ok = 0;
    const fails: string[] = [];
    for (const [i, f] of Array.from(files).entries()) {
      setBusy(`Uploading ${i + 1} of ${files.length}…`);
      const fd = new FormData();
      fd.append('file', f); fd.append('kind', kind);
      if (district) fd.append('district', district);
      if (town.trim()) fd.append('town', town.trim());
      if (note.trim()) fd.append('note', note.trim());
      try { await crm.upload('/api/v1/contact-book/scratch/uploads', fd); ok++; }
      catch (e) { fails.push(`${f.name}: ${friendlyError(e)}`); }
    }
    setBusy(null);
    toast(fails.length ? `${ok} uploaded. Not uploaded: ${fails.join('; ')}` : `${ok} uploaded. Claude reads them in its next round.`);
    await list.reload();
  };

  const ups = list.data?.uploads ?? [];
  return (
    <section className="crm-card sr-block" aria-label="Signboard photos and lists">
      <strong>Add from signboard photos or a list</strong>
      <span className="crm-sub">Photos of clinic, medical store and lab boards from the field, or a list someone gives (chemist association, IMA, distributor, old camp sheet). Claude reads each one and puts what it shows in Check before adding.</span>
      <div className="crm-chips" role="group" aria-label="What you are adding">
        <button type="button" className="crm-chip" aria-pressed={kind === 'photo'} onClick={() => setKind('photo')}><Camera size={14} aria-hidden /> Signboard photos</button>
        <button type="button" className="crm-chip" aria-pressed={kind === 'list'} onClick={() => setKind('list')}><FileSpreadsheet size={14} aria-hidden /> A list</button>
      </div>
      <div className="sr-two">
        <label className="crm-field">District
          <select className="crm-select" value={district} onChange={(e) => setDistrict(e.target.value)}>
            <option value="">Not sure / mixed</option>
            {districts.map((x) => <option key={x} value={x}>{x}</option>)}
          </select>
        </label>
        <label className="crm-field">Town or block<input className="crm-input" value={town} maxLength={80} onChange={(e) => setTown(e.target.value)} placeholder="e.g. Kasba" /></label>
      </div>
      <label className="crm-field">{kind === 'list' ? 'Who gave the list' : 'Note (optional)'}<input className="crm-input" value={note} maxLength={300} onChange={(e) => setNote(e.target.value)} placeholder={kind === 'list' ? 'e.g. Purnia Chemist & Druggist Association' : 'e.g. Line Bazar main road, left side'} /></label>
      <label className={`sr-drop ${busy ? 'is-busy' : ''}`}>
        <Upload size={18} aria-hidden />
        <span>{busy ?? (kind === 'photo' ? 'Choose photos (JPG or PNG, several at once)' : 'Choose a file: Excel, CSV, PDF, Word or a photo of a printed list')}</span>
        <input type="file" multiple disabled={!!busy} accept={kind === 'photo' ? 'image/jpeg,image/png,image/webp' : '.xlsx,.xls,.csv,.pdf,.docx,.txt,image/jpeg,image/png'}
          onChange={(e) => { void send(e.target.files); e.target.value = ''; }} />
      </label>
      {ups.length > 0 && (
        <div className="crm-table-wrap">
          <table className="crm-table sr-table">
            <thead><tr><th>File</th><th>Place</th><th>By</th><th>Status</th><th>Records</th></tr></thead>
            <tbody>
              {ups.map((u) => {
                const st = UP[u.status] ?? UP.waiting;
                return (
                  <tr key={u.id}>
                    <td>{u.kind === 'photo' ? <Camera size={14} aria-hidden /> : <FileSpreadsheet size={14} aria-hidden />} {u.fileName}{u.note && <div className="crm-sub">{u.note}</div>}</td>
                    <td>{[u.town, u.district].filter(Boolean).join(', ') || '—'}</td>
                    <td className="crm-sub">{u.byName ?? '—'}<div>{when(u.createdAt)}</div></td>
                    <td><Pill tone={st.tone}>{st.l}</Pill>{u.readNote && <div className="crm-sub">{u.readNote}</div>}</td>
                    <td>{u.status === 'read' ? u.records : '—'}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
