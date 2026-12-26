'use client';

import { useState } from 'react';
import Link from 'next/link';
import { CheckCircle2, Copy, ExternalLink, Send, XCircle } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Pill, friendlyError, useCopy } from '@/components/crm/ui';
import { when } from './shared';
import { doc } from '@/lib/crm/access';

export interface ListingCheck { key: string; label: string; ok: boolean; weight: number; detail: string; fix: string; who: string }
export interface ListingSnap {
  at?: string | null; error?: string | null; partErrors: Record<string, string>; title?: string | null; primaryCategory?: string | null;
  mapsUri?: string | null; reviewUri?: string | null; photos: number; posts: number; lastPostAt?: string | null; lastPhotoAt?: string | null;
}
export interface ReviewStats {
  count: number; rating?: number; stars?: { stars: number; count: number }[]; unanswered?: number; withText?: number;
  medianReplyHours?: number | null; last30?: number; months?: { month: string; count: number; stars?: number | null }[];
}
export interface ReviewCandidate { id: string; name: string; phone: string; status: string; department?: string | null; visitAt: string; askedAt?: string | null }
export interface ListingData {
  snapshot: ListingSnap; checks: ListingCheck[]; score: number; measured: boolean; reviews: ReviewStats;
  reviewTemplate?: string | null; whatsappReady: boolean; requests: ReviewCandidate[];
}

const PART: Record<string, string> = { info: 'Name, categories, hours and services', attributes: 'Attributes', photos: 'Photos', posts: 'Posts' };

function Months({ months }: { months: NonNullable<ReviewStats['months']> }) {
  const max = Math.max(1, ...months.map((m) => m.count));
  return (
    <svg viewBox={`0 0 ${months.length * 10} 40`} className="seo-bars" role="img" aria-label="New reviews by month, last 12 months" preserveAspectRatio="none">
      {months.map((m, i) => (
        <rect key={m.month} x={i * 10 + 1} y={40 - (m.count / max) * 38} width={8} height={Math.max(1, (m.count / max) * 38)} rx={2}>
          <title>{`${new Date(`${m.month}-01T00:00:00`).toLocaleDateString('en-IN', { month: 'short', year: 'numeric' })}: ${m.count} reviews${m.stars ? `, ${m.stars.toFixed(1)} stars` : ''}`}</title>
        </rect>
      ))}
    </svg>
  );
}

/** Google listing: the doctor's Business Profile item by item, review figures, and review requests after a visit. */
export function SeoListingTab({ data, canSend, onChanged, toast }: { data: ListingData; canSend: boolean; onChanged: () => void; toast: (m: string) => void }) {
  const [copyEl, copy] = useCopy(toast);
  const [busy, setBusy] = useState<string | null>(null);
  const [showAll, setShowAll] = useState(false);
  const s = data.snapshot;
  const r = data.reviews;
  const failing = data.checks.filter((c) => !c.ok);
  const shown = showAll ? data.checks : failing;
  const people = data.requests.filter((p) => !p.askedAt);

  const ask = async (p: ReviewCandidate) => {
    setBusy(p.id);
    try { await crm.post('/api/v1/seo/listing/review-request', { leadId: p.id }); toast(`Review request sent to ${p.name}.`); onChanged(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  if (!s.at) return <section className="crm-card ws-card"><p style={{ margin: 0 }}>The listing has not been read yet. Press “Read the listing now” above.</p></section>;
  return (
    <div className="seo-today">
      <section className="crm-card ws-card">
        <div className="ws-card-head">
          <h2 className="ws-h2">{s.title || 'Google listing'} <span className="crm-sub">{s.primaryCategory ? `· ${s.primaryCategory}` : ''}</span></h2>
          {s.mapsUri && <a className="ws-link" href={s.mapsUri} target="_blank" rel="noreferrer">Open on Google Maps <ExternalLink size={12} aria-hidden /></a>}
        </div>
        <div className="seo-figs">
          <div><strong>{data.measured ? data.score.toFixed(1) : '–'}</strong><span>of 15 for the listing</span></div>
          <div><strong>{data.checks.filter((c) => c.ok).length} / {data.checks.length}</strong><span>items in order</span></div>
          <div><strong>{s.photos}</strong><span>photos</span></div>
          <div><strong>{s.posts}</strong><span>live posts{s.lastPostAt ? `, last ${new Date(s.lastPostAt).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' })}` : ''}</span></div>
        </div>
        <p className="crm-sub" style={{ margin: 0 }}>Read from Google {when(s.at)}. Changes are made in the Business Profile itself; NexMarket only reads it.</p>
        {Object.entries(s.partErrors).map(([k, v]) => <p key={k} className="ws-warn">{PART[k] ?? k}: {v}</p>)}
      </section>

      <section className="crm-card ws-card" aria-label="Listing checklist">
        <div className="ws-card-head">
          <h2 className="ws-h2">{showAll ? 'Every item' : `To fix (${failing.length})`}</h2>
          <button type="button" className="ws-link" onClick={() => setShowAll((v) => !v)}>{showAll ? 'Show only what to fix' : 'Show every item'}</button>
        </div>
        {shown.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>Every item is in order.</p> : (
          <ul className="seo-checks">
            {shown.map((c) => (
              <li key={c.key} className={c.ok ? 'is-ok' : ''}>
                {c.ok ? <CheckCircle2 size={18} className="seo-ok" aria-label="In order" /> : <XCircle size={18} className="seo-bad" aria-label="To fix" />}
                <div>
                  <div className="seo-todo-head"><strong>{c.label}</strong>{!c.ok && <Pill tone="neutral">{c.who}</Pill>}</div>
                  <p className="crm-sub">{c.detail}</p>
                  {!c.ok && <p>{c.fix}</p>}
                </div>
              </li>
            ))}
          </ul>
        )}
      </section>

      {r.count > 0 && (
        <section className="crm-card ws-card" aria-label="Reviews">
          <h2 className="ws-h2">Reviews</h2>
          <div className="seo-figs">
            <div><strong>{r.rating?.toFixed(1)}</strong><span>stars from {r.count}</span></div>
            <div><strong>{r.last30}</strong><span>new in 30 days</span></div>
            <div><strong>{r.unanswered}</strong><span>without a reply</span></div>
            <div><strong>{r.medianReplyHours != null ? (r.medianReplyHours < 48 ? `${Math.round(r.medianReplyHours)} h` : `${Math.round(r.medianReplyHours / 24)} days`) : '–'}</strong><span>typical time to reply</span></div>
          </div>
          <div className="seo-review-split">
            <ul className="seo-stars" aria-label="Reviews by stars">
              {r.stars?.map((x) => (
                <li key={x.stars}><span>{x.stars}★</span><div className="seo-meter"><span style={{ width: `${(x.count / r.count) * 100}%` }} /></div><span className="ws-num">{x.count}</span></li>
              ))}
            </ul>
            {r.months && <div><p className="crm-sub" style={{ margin: 0 }}>New reviews by month</p><Months months={r.months} /></div>}
          </div>
        </section>
      )}

      <section className="crm-card ws-card" aria-label="Review requests">
        <div className="ws-card-head">
          <h2 className="ws-h2">Ask for a review after a visit <span className="crm-sub">({people.length} not asked yet)</span></h2>
          {s.reviewUri && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void copy(s.reviewUri!, 'Review link')}><Copy size={14} aria-hidden /> Copy review link</button>}
        </div>
        <p className="crm-sub" style={{ margin: 0 }}>
          People marked Arrived or Admitted in the last 30 days. Ask everyone who came, not only those who seemed happy, and never offer anything in return: Google removes reviews gathered that way. Each person is asked once.
        </p>
        {!data.reviewTemplate && (
          <p className="ws-warn">The review-request template is not approved and chosen yet. Create nx_review_request in <Link className="ws-link" href="/admin/whatsapp?tab=templates">WhatsApp → Templates</Link>, then choose it for “Google review request after a visit” in Account setup. Until then, copy the review link and send it by hand.</p>
        )}
        {data.requests.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>Nobody was marked Arrived or Admitted in the last 30 days.</p> : (
          <div className="crm-table-wrap"><table className="crm-table">
            <thead><tr><th>Name</th><th>Status</th><th>Department</th><th>Last activity</th><th aria-label="Action" /></tr></thead>
            <tbody>{data.requests.map((p) => (
              <tr key={p.id}>
                <td><Link className="ws-link" href={`/admin/leads?id=${p.id}`}>{p.name}</Link><div className="crm-sub">{p.phone}</div></td>
                <td>{p.status === 'admitted' ? 'Admitted' : 'Arrived'}</td>
                <td>{p.department || <span className="crm-sub">not set</span>}</td>
                <td>{new Date(p.visitAt).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' })}</td>
                <td>{p.askedAt ? <span className="crm-sub">Asked {new Date(p.askedAt).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' })}</span>
                  : canSend && data.reviewTemplate && s.reviewUri
                    ? <button type="button" className="crm-btn is-secondary is-sm" disabled={busy === p.id} onClick={() => void ask(p)}><Send size={14} aria-hidden /> {busy === p.id ? 'Sending…' : 'Send request'}</button>
                    : <span className="crm-sub">–</span>}
                </td>
              </tr>
            ))}</tbody>
          </table></div>
        )}
        <p className="crm-sub" style={{ margin: 0 }}>Only patients {doc()} saw should get the review link; check the department before sending.</p>
      </section>
      {copyEl}
    </div>
  );
}
