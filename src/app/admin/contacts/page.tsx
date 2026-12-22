'use client';

import { Suspense, useEffect, useState, type ReactNode } from 'react';
import { useRouter, useSearchParams } from 'next/navigation';
import { ScratchReport } from '@/components/crm/contacts/ScratchReport';
import { UploadList } from '@/components/crm/contacts/UploadList';
import Link from 'next/link';
import { Download, Phone, Search, Send, Upload } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { contactTypeLabel, Empty, ErrorBox, friendlyError, PageHead, Pill, Skeleton, useLoader, useToast, type Tone } from '@/components/crm/ui';

interface Row {
  phone: string; name: string; groups: string[]; types: string[]; panchayat?: string | null; block?: string | null; district?: string | null;
  leadId?: string | null; leadStatus?: string | null; leadSource?: string | null; partnerId?: string | null; lastAt?: string | null;
  stopped: boolean; noConsent: boolean;
}
interface Res {
  total: number; everyone: number; canMessage: number; stopped: number; page: number; size: number; rows: Row[];
  groupCounts: { code: string; label: string; count: number }[];
  districts: { name: string; count: number; blocks: { name: string; count: number }[] }[];
  noPlace: number;
}

const GROUP_SHORT: Record<string, string> = { partners: 'Partner', camp: 'Camp', referred: 'Referred', cards: 'Health card', enquiries: 'Enquiry', uploaded: 'Uploaded list' };
const LEAD: Record<string, { label: string; tone: Tone }> = {
  new: { label: 'New lead', tone: 'warn' }, contacted: { label: 'Contacted', tone: 'info' }, appointment: { label: 'Appointment', tone: 'accent' },
  arrived: { label: 'Came', tone: 'ok' }, admitted: { label: 'Admitted', tone: 'ok' }, lost: { label: 'Lost', tone: 'neutral' },
};
const STATUSES = [{ key: '', label: 'Anyone' }, { key: 'open', label: 'Open leads' }, { key: 'came', label: 'Came to the hospital' }, { key: 'lost', label: 'Lost leads' }, { key: 'none', label: 'Not a lead' }];
const SIZE = 50;

/** +91 98765 43210 */
const showPhone = (p: string) => { const d = p.slice(-10); return `+91 ${d.slice(0, 5)} ${d.slice(5)}`; };

/**
 * All contacts: every phone number NexMarket has, from partners, health camps, referrals, health cards and every
 * enquiry, once each. Search and narrow it, call from it, download it as a calling sheet, or send the same people a
 * WhatsApp broadcast.
 */
export default function ContactsWrap() {
  return (
    <Suspense fallback={<main className="crm-page"><Skeleton h={520} /></main>}>
      <Contacts />
    </Suspense>
  );
}

/** All contacts has two tabs: the people NexMarket already knows, and the Scratch report of publicly listed contacts. */
function Contacts() {
  const params = useSearchParams();
  const router = useRouter();
  const tab = params.get('tab') === 'scratch' ? 'scratch' : 'people';
  const go = (t: 'people' | 'scratch', extra?: Record<string, string>) => {
    const sp = new URLSearchParams(t === 'scratch' ? { tab: 'scratch', ...extra } : {});
    router.replace(`/admin/contacts${sp.size ? `?${sp}` : ''}`, { scroll: false });
  };
  const tabs = (
    <nav className="crm-tabs" role="tablist" aria-label="All contacts">
      <button type="button" role="tab" className="crm-tab" aria-selected={tab === 'people'} onClick={() => go('people')}>People we know</button>
      <button type="button" role="tab" className="crm-tab" aria-selected={tab === 'scratch'} onClick={() => go('scratch')}>Scratch report</button>
    </nav>
  );
  if (tab === 'scratch') return <ScratchReport tabs={tabs} find={params.get('find') === '1'} onFind={(on) => go('scratch', on ? { find: '1' } : {})} />;
  return <ContactsPage tabs={tabs} />;
}

function ContactsPage({ tabs }: { tabs: ReactNode }) {
  const [q, setQ] = useState('');
  const [query, setQuery] = useState('');
  const [groups, setGroups] = useState<string[]>([]);
  const [district, setDistrict] = useState('');
  const [block, setBlock] = useState('');
  const [status, setStatus] = useState('');
  const [hideStopped, setHideStopped] = useState(false);
  const [page, setPage] = useState(1);
  const [toast, showToast] = useToast();
  const [busy, setBusy] = useState(false);
  const [upload, setUpload] = useState(false);

  // Search as they type, after a short pause.
  useEffect(() => {
    const t = setTimeout(() => { setQuery(q.trim()); setPage(1); }, 300);
    return () => clearTimeout(t);
  }, [q]);

  const filters = () => {
    const sp = new URLSearchParams();
    if (query) sp.set('q', query);
    if (groups.length) sp.set('groups', groups.join(','));
    if (district) sp.set('district', district);
    if (block) sp.set('block', block);
    if (status) sp.set('status', status);
    if (hideStopped) sp.set('hideStopped', 'true');
    return sp;
  };
  const data = useLoader(() => {
    const sp = filters();
    sp.set('page', String(page));
    sp.set('size', String(SIZE));
    return crm.get<Res>(`/api/v1/contact-book?${sp}`);
  }, [query, groups.join(','), district, block, status, hideStopped, page]);
  const d = data.data;
  const pages = d ? Math.max(1, Math.ceil(d.total / SIZE)) : 1;
  const blocks = d?.districts.find((x) => x.name === district)?.blocks ?? [];

  const toggle = (g: string) => { setGroups((x) => (x.includes(g) ? x.filter((y) => y !== g) : [...x, g])); setPage(1); };
  const broadcastHref = () => {
    const sp = new URLSearchParams({ tab: 'broadcasts' });
    sp.set('groups', (groups.length ? groups : (d?.groupCounts ?? []).map((g) => g.code)).join(','));
    if (block) sp.set('blocks', block); else if (district) sp.set('districts', district);
    return `/admin/whatsapp?${sp}`;
  };
  const exportCsv = async () => {
    setBusy(true);
    try { await crm.download(`/api/v1/contact-book/export?${filters()}`, `contacts-${new Date().toISOString().slice(0, 10)}.csv`); }
    catch (e) { showToast(friendlyError(e)); }
    finally { setBusy(false); }
  };
  const narrowed = !!(query || status || block);

  return (
    <main className="crm-page">
      <PageHead title="All contacts" sub="Everyone with a phone number, from every list, once each. Call them, download a calling sheet, or send them a WhatsApp broadcast.">
        <button type="button" className="crm-btn is-secondary" onClick={() => setUpload((x) => !x)} aria-expanded={upload}><Upload size={16} aria-hidden /> Upload a list</button>
        <button type="button" className="crm-btn is-secondary" disabled={busy || !d?.total} onClick={() => void exportCsv()}><Download size={16} aria-hidden /> {busy ? 'Preparing…' : 'Download'}</button>
        <Link className="crm-btn" href={broadcastHref()} aria-disabled={!d?.canMessage}><Send size={16} aria-hidden /> Broadcast to these</Link>
      </PageHead>
      {tabs}

      {upload && <UploadList onClose={() => setUpload(false)} onDone={(m) => { showToast(m); data.reload(); }} />}

      <section className="crm-card ab-filters" aria-label="Narrow the list">
        <label className="ab-search">
          <Search size={16} aria-hidden />
          <span className="crm-sr">Search</span>
          <input className="crm-input" type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Name, number or panchayat" />
        </label>
        <div className="crm-chips" role="group" aria-label="Lists">
          {(d?.groupCounts ?? []).map((g) => (
            <button key={g.code} type="button" className="crm-chip" aria-pressed={groups.includes(g.code)} onClick={() => toggle(g.code)}>{g.label} <span className="crm-sub">{g.count.toLocaleString('en-IN')}</span></button>
          ))}
        </div>
        <div className="ab-selects">
          <label className="crm-field">District
            <select className="crm-select" value={district} onChange={(e) => { setDistrict(e.target.value); setBlock(''); setPage(1); }}>
              <option value="">All districts</option>
              {(d?.districts ?? []).map((x) => <option key={x.name} value={x.name}>{x.name} ({x.count})</option>)}
            </select>
          </label>
          <label className="crm-field">Block
            <select className="crm-select" value={block} disabled={!district} onChange={(e) => { setBlock(e.target.value); setPage(1); }}>
              <option value="">{district ? 'All blocks' : 'Pick a district first'}</option>
              {blocks.map((x) => <option key={x.name} value={x.name}>{x.name} ({x.count})</option>)}
            </select>
          </label>
          <label className="crm-field">Lead
            <select className="crm-select" value={status} onChange={(e) => { setStatus(e.target.value); setPage(1); }}>
              {STATUSES.map((s) => <option key={s.key} value={s.key}>{s.label}</option>)}
            </select>
          </label>
          <label className="ab-check"><input type="checkbox" checked={hideStopped} onChange={(e) => { setHideStopped(e.target.checked); setPage(1); }} /> Hide people who said STOP</label>
        </div>
      </section>

      {d && (
        <p className="crm-sub ab-count" aria-live="polite">
          <strong>{d.total.toLocaleString('en-IN')}</strong> {d.total === 1 ? 'person' : 'people'}{d.total !== d.everyone ? ` of ${d.everyone.toLocaleString('en-IN')}` : ''} · {d.canMessage.toLocaleString('en-IN')} can get WhatsApp broadcasts
          {d.stopped > 0 ? ` · ${d.stopped} said STOP (call only)` : ''}
          {district && d.noPlace > 0 ? ` · ${d.noPlace.toLocaleString('en-IN')} people with no place known are left out when a district is picked` : ''}
        </p>
      )}
      {narrowed && <p className="crm-sub" style={{ margin: 0 }}>A broadcast goes to lists and places; the search and lead filters only narrow this page.</p>}

      <section className="crm-card is-flush">
        {data.error && <div style={{ padding: 16 }}><ErrorBox message={data.error} onRetry={data.reload} /></div>}
        {!d ? <div style={{ padding: 16 }}><Skeleton h={320} /></div> : d.rows.length === 0 ? (
          <Empty title={d.everyone === 0 ? 'No contacts yet' : 'Nobody matches'}>
            <span className="crm-sub">{d.everyone === 0 ? 'Partners, camp bookings, referrals, health cards and enquiries all appear here.' : 'Try fewer filters, or a different spelling.'}</span>
          </Empty>
        ) : (
          <div className="crm-table-wrap">
            <table className="crm-table ab-table">
              <thead><tr><th scope="col">Name</th><th scope="col">Phone</th><th scope="col">Lists</th><th scope="col">Place</th><th scope="col">Lead</th><th scope="col"><span className="crm-sr">Actions</span></th></tr></thead>
              <tbody>
                {d.rows.map((r) => (
                  <tr key={r.phone}>
                    <td>
                      <div className="crm-cell-main">{r.name}</div>
                      {r.types.length > 0 && <div className="crm-cell-sub">{r.types.map(contactTypeLabel).join(', ')}</div>}
                    </td>
                    <td><span className="ab-phone">{showPhone(r.phone)}</span>{r.stopped && <div className="crm-cell-sub ab-stop">Said STOP: call only</div>}{!r.stopped && r.noConsent && <div className="crm-cell-sub">No message consent at camp</div>}</td>
                    <td><span className="ab-groups">{r.groups.map((g) => <span key={g} className={`ab-group is-${g}`}>{GROUP_SHORT[g] ?? g}</span>)}</span></td>
                    <td>{[r.panchayat, r.block, r.district].filter(Boolean).join(', ') || <span className="crm-sub">Not known</span>}</td>
                    <td>{r.leadStatus ? <Pill tone={LEAD[r.leadStatus]?.tone ?? 'neutral'}>{LEAD[r.leadStatus]?.label ?? r.leadStatus}</Pill> : <span className="crm-sub">–</span>}</td>
                    <td>
                      <span className="ab-acts">
                        <a className="crm-btn is-secondary is-sm" href={`tel:+${r.phone}`} aria-label={`Call ${r.name}`}><Phone size={14} aria-hidden /> Call</a>
                        {r.leadId ? <Link className="wa-link" href={`/admin/leads?id=${r.leadId}`}>Open lead</Link>
                          : r.partnerId ? <Link className="wa-link" href={`/admin/partners?id=${encodeURIComponent(r.partnerId)}`}>Open partner</Link> : null}
                      </span>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {d && pages > 1 && (
          <nav className="ab-pager" aria-label="Pages">
            <button type="button" className="crm-btn is-secondary is-sm" disabled={page <= 1} onClick={() => setPage((p) => p - 1)}>Previous</button>
            <span className="crm-sub">Page {page} of {pages}</span>
            <button type="button" className="crm-btn is-secondary is-sm" disabled={page >= pages} onClick={() => setPage((p) => p + 1)}>Next</button>
          </nav>
        )}
      </section>
      {toast}
    </main>
  );
}
