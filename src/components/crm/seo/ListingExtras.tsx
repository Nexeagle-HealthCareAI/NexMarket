'use client';

import { useState } from 'react';
import { Check, Plus, X } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Modal, Pill, friendlyError } from '@/components/crm/ui';
import { when } from './shared';

export interface ListingEditRow {
  id: string; field: 'description' | 'website' | 'phone' | 'hours' | 'services' | 'holidays'; text?: string | null; otherPhones: string[]; days: string[]; open?: string | null; close?: string | null; dates?: string[]; closed?: boolean;
  services: { name: string; description?: string | null }[]; current?: string | null; why: string; status: string;
  proposedBy: string; proposedAt: string; decidedBy?: string | null; decidedAt?: string | null; error?: string | null;
}
export interface TopicRow { topic: string; count: number; low: number; stars?: number | null; examples: { stars: number; text: string }[] }
export interface CompareRow { what: string; listing?: string | null; website?: string | null; same?: boolean | null; fix: string }
export interface ListingExtrasData {
  edits: ListingEditRow[]; topics: { reviewsWithText: number; topics: TopicRow[] }; compare: CompareRow[];
  /** Google's pendingMask: fields with an edit waiting for Google's review (phoneNumbers, regularHours, websiteUri, profile…). */
  snapshot?: { pendingFields?: string[] | null } | null;
}

/** Which Google field mask an edit's field belongs to. */
const MASK: Record<ListingEditRow['field'], string> = { description: 'profile', website: 'websiteUri', phone: 'phoneNumbers', hours: 'regularHours', services: 'serviceItems', holidays: 'specialHours' };

const FIELD: Record<string, string> = { description: 'Description', website: 'Website link', phone: 'Phone numbers', hours: 'Opening hours', services: 'Services', holidays: 'Holiday hours' };
const DAYS = ['MONDAY', 'TUESDAY', 'WEDNESDAY', 'THURSDAY', 'FRIDAY', 'SATURDAY', 'SUNDAY'];
const STATUS: Record<string, ['ok' | 'warn' | 'bad' | 'neutral' | 'info', string]> = {
  proposed: ['info', 'Waiting'], applied: ['ok', 'Applied on Google'], rejected: ['neutral', 'Rejected'], failed: ['bad', 'Google refused'],
};

const dateText = (d: string) => new Date(`${d}T00:00:00`).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' });

function proposed(e: ListingEditRow) {
  if (e.field === 'hours') return `${e.days.map((d) => d.slice(0, 3)).join(', ')} ${e.open}–${e.close}`;
  if (e.field === 'holidays') return `${(e.dates ?? []).map(dateText).join(', ')}: ${e.closed ? 'closed' : `open ${e.open}–${e.close}`}`;
  if (e.field === 'phone') return [e.text, ...(e.otherPhones ?? [])].filter(Boolean).join(', ');
  if (e.field === 'services') return e.services.map((s) => s.name + (s.description ? `: ${s.description}` : '')).join('; ');
  return e.text ?? '';
}

/** Google listing → proposed changes (applied only on a person's say-so), listing against the website, and review topics. */
export function SeoListingExtras({ data, editable, canPublish, onChanged, toast }: {
  data: ListingExtrasData; editable: boolean; canPublish: boolean; onChanged: () => void; toast: (m: string) => void;
}) {
  const [busy, setBusy] = useState<string | null>(null);
  const [form, setForm] = useState<{ field: ListingEditRow['field']; text: string; otherPhones: string; days: string[]; open: string; close: string; services: string; dates: string; closed: boolean; why: string } | null>(null);
  const open = data.edits.filter((e) => e.status === 'proposed');
  const done = data.edits.filter((e) => e.status !== 'proposed').slice(0, 8);
  const pendingMask = data.snapshot?.pendingFields ?? [];
  // An applied edit whose field Google still holds for review isn't public yet; the newest applied edit per field carries the note.
  const latestApplied = new Set<string>();
  const reviewing = (e: ListingEditRow) => {
    if (e.status !== 'applied' || latestApplied.has(e.field)) return false;
    latestApplied.add(e.field);
    return pendingMask.some((m) => m === MASK[e.field] || m.startsWith(MASK[e.field] + '.'));
  };

  const act = async (id: string, what: 'apply' | 'reject') => {
    if (what === 'apply' && !window.confirm('Send this change to Google now? It shows on the listing once Google accepts it.')) return;
    setBusy(id);
    try { await crm.post(`/api/v1/seo/listing/edits/${id}/${what}`); toast(what === 'apply' ? 'Sent to Google.' : 'Rejected.'); onChanged(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };
  const propose = async () => {
    if (!form) return;
    setBusy('new');
    try {
      await crm.post('/api/v1/seo/listing/edits', {
        field: form.field, text: form.text, otherPhones: form.otherPhones.split(/[\n,]/).map((x) => x.trim()).filter(Boolean), days: form.days, open: form.open, close: form.close, why: form.why,
        dates: form.dates.split(/[\n,\s]+/).map((x) => x.trim()).filter(Boolean), closed: form.closed,
        services: form.services.split('\n').map((l) => l.split(':')).filter((x) => x[0].trim()).map(([n, ...d]) => ({ name: n.trim(), description: d.join(':').trim() })),
      });
      toast('Proposed. It changes on Google only when someone presses Apply.'); setForm(null); onChanged();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  return (
    <>
      <section className="crm-card ws-card" aria-label="Proposed changes">
        <div className="ws-card-head">
          <h2 className="ws-h2">Changes to the listing <span className="crm-sub">({open.length} waiting)</span></h2>
          {editable && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setForm({ field: 'description', text: '', otherPhones: '', days: DAYS.slice(0, 6), open: '10:00', close: '16:00', services: '', dates: '', closed: false, why: '' })}><Plus size={14} aria-hidden /> Propose a change</button>}
        </div>
        <p className="crm-sub" style={{ margin: 0 }}>Claude and the team propose; nothing changes on Google until the doctor or an admin presses Apply. Google may take a while to show it, or ask to review it.</p>
        {open.length === 0 && done.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>No changes proposed yet.</p> : (
          <ul className="seo-checks">
            {[...open, ...done].map((e) => {
              const [tone, label] = reviewing(e) ? (['warn', 'Sent; Google is reviewing'] as const) : STATUS[e.status] ?? STATUS.proposed;
              return (
                <li key={e.id}>
                  <span />
                  <div>
                    <div className="seo-todo-head"><strong>{FIELD[e.field]}</strong><Pill tone={tone}>{label}</Pill></div>
                    <p>{proposed(e)}</p>
                    {e.current && <p className="crm-sub">Now: {e.current}</p>}
                    <p className="crm-sub">Why: {e.why} · proposed by {e.proposedBy} {when(e.proposedAt)}{e.decidedAt ? ` · ${e.status} by ${e.decidedBy} ${when(e.decidedAt)}` : ''}</p>
                    {e.error && <p className="ws-warn">{e.error}</p>}
                    {e.status === 'proposed' && canPublish && (
                      <div className="seo-todo-actions">
                        <button type="button" className="crm-btn is-sm" disabled={busy === e.id} onClick={() => void act(e.id, 'apply')}><Check size={14} aria-hidden /> Apply on Google</button>
                        <button type="button" className="ws-link" disabled={busy === e.id} onClick={() => void act(e.id, 'reject')}><X size={13} aria-hidden /> Reject</button>
                      </div>
                    )}
                  </div>
                </li>
              );
            })}
          </ul>
        )}
      </section>

      <section className="crm-card ws-card" aria-label="Listing and website">
        <h2 className="ws-h2">Listing and website side by side</h2>
        <div className="crm-table-wrap"><table className="crm-table">
          <thead><tr><th>What</th><th>Google listing</th><th>Website</th><th>Same?</th></tr></thead>
          <tbody>{data.compare.map((r) => (
            <tr key={r.what}>
              <td><strong>{r.what}</strong></td><td className="crm-sub">{r.listing || '–'}</td><td className="crm-sub">{r.website || '–'}</td>
              <td>{r.same == null ? <span className="crm-sub" title={r.fix}>check by eye</span> : r.same ? <Pill tone="ok">Same</Pill> : <span title={r.fix}><Pill tone="warn">Differs</Pill></span>}</td>
            </tr>
          ))}</tbody>
        </table></div>
        {data.compare.some((r) => r.same === false) && <ul className="seo-alerts">{data.compare.filter((r) => r.same === false).map((r) => <li key={r.what}><Pill tone="warn">{r.what}</Pill> {r.fix}</li>)}</ul>}
      </section>

      <section className="crm-card ws-card" aria-label="Review topics">
        <h2 className="ws-h2">What reviewers talk about <span className="crm-sub">(last 12 months, {data.topics.reviewsWithText} reviews with text)</span></h2>
        <p className="crm-sub" style={{ margin: 0 }}>For the team only. Public replies never mention a condition or treatment, and never quote a reviewer.</p>
        {data.topics.topics.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>Not enough review text yet.</p> : (
          <div className="crm-table-wrap"><table className="crm-table">
            <thead><tr><th>Topic</th><th>Reviews</th><th>Average stars</th><th>3 stars or less</th><th>What people said</th></tr></thead>
            <tbody>{data.topics.topics.map((t) => (
              <tr key={t.topic}>
                <td><strong>{t.topic}</strong></td><td className="ws-num">{t.count}</td><td className="ws-num">{t.stars?.toFixed(1) ?? '–'}</td>
                <td className="ws-num">{t.low > 0 ? <span className="seo-bad-text">{t.low}</span> : 0}</td>
                <td className="crm-sub seo-searches">{t.examples.map((x, i) => <div key={i}>{x.stars}★ {x.text}</div>)}</td>
              </tr>
            ))}</tbody>
          </table></div>
        )}
      </section>

      {form && (
        <Modal title="Propose a change to the listing" onClose={() => setForm(null)}>
          <div className="seo-form">
            <label className="seo-field"><span>What to change</span>
              <select className="crm-input" value={form.field} onChange={(e) => setForm({ ...form, field: e.target.value as ListingEditRow['field'] })}>
                {Object.entries(FIELD).map(([k, l]) => <option key={k} value={k}>{l}</option>)}
              </select>
            </label>
            {(form.field === 'description' || form.field === 'website') && (
              <label className="seo-field"><span>{form.field === 'description' ? `New description (${form.text.length} of 750 letters; no links, no superlatives)` : 'New website link (https://…)'}</span>
                {form.field === 'description'
                  ? <textarea className="crm-textarea" rows={6} value={form.text} onChange={(e) => setForm({ ...form, text: e.target.value })} />
                  : <input className="crm-input" value={form.text} onChange={(e) => setForm({ ...form, text: e.target.value })} placeholder="https://…/services/urologist-in-purnia?utm_source=google&utm_medium=organic&utm_campaign=gbp" />}
              </label>
            )}
            {form.field === 'phone' && <>
              <label className="seo-field"><span>Main number (the one the OPD desk answers)</span>
                <input className="crm-input" inputMode="tel" value={form.text} onChange={(e) => setForm({ ...form, text: e.target.value })} placeholder="+91 …" /></label>
              <label className="seo-field"><span>Other numbers, up to two (one per line; leave empty to remove them)</span>
                <textarea className="crm-textarea" rows={2} value={form.otherPhones} onChange={(e) => setForm({ ...form, otherPhones: e.target.value })} /></label>
              <p className="crm-sub" style={{ margin: 0 }}>Google may ask to verify the listing again after a number change, and the same number should then go on the website and every directory.</p>
            </>}
            {form.field === 'hours' && <>
              <div className="crm-chips" role="group" aria-label="Days">
                {DAYS.map((d) => <button key={d} type="button" className="crm-chip" aria-pressed={form.days.includes(d)} onClick={() => setForm({ ...form, days: form.days.includes(d) ? form.days.filter((x) => x !== d) : [...form.days, d] })}>{d.slice(0, 3)}</button>)}
              </div>
              <div className="seo-filters">
                <label className="seo-field"><span>Opens</span><input className="crm-input" type="time" value={form.open} onChange={(e) => setForm({ ...form, open: e.target.value })} /></label>
                <label className="seo-field"><span>Closes</span><input className="crm-input" type="time" value={form.close} onChange={(e) => setForm({ ...form, close: e.target.value })} /></label>
              </div>
            </>}
            {form.field === 'holidays' && <>
              <label className="seo-field"><span>Days (yyyy-mm-dd, one per line), for example 2027-01-26 for Republic Day</span>
                <textarea className="crm-textarea" rows={3} value={form.dates} onChange={(e) => setForm({ ...form, dates: e.target.value })} /></label>
              <label className="seo-check"><input type="checkbox" checked={form.closed} onChange={(e) => setForm({ ...form, closed: e.target.checked })} /> The OPD is closed on these days</label>
              {!form.closed && <div className="seo-filters">
                <label className="seo-field"><span>Opens</span><input className="crm-input" type="time" value={form.open} onChange={(e) => setForm({ ...form, open: e.target.value })} /></label>
                <label className="seo-field"><span>Closes</span><input className="crm-input" type="time" value={form.close} onChange={(e) => setForm({ ...form, close: e.target.value })} /></label>
              </div>}
              <p className="crm-sub" style={{ margin: 0 }}>Medical services stay open on national holidays, so mark them open. Holiday hours already set for other days are kept.</p>
            </>}
            {form.field === 'services' && (
              <label className="seo-field"><span>Services to add, one per line: name: short description</span>
                <textarea className="crm-textarea" rows={6} value={form.services} onChange={(e) => setForm({ ...form, services: e.target.value })} placeholder="Kidney stone (pathri) treatment: assessment and treatment options for kidney stones" /></label>
            )}
            <label className="seo-field"><span>Why it helps</span><input className="crm-input" value={form.why} onChange={(e) => setForm({ ...form, why: e.target.value })} /></label>
          </div>
          <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 12 }}>
            <button type="button" className="crm-btn is-secondary" onClick={() => setForm(null)}>Cancel</button>
            <button type="button" className="crm-btn" disabled={busy === 'new'} onClick={() => void propose()}>{busy === 'new' ? 'Saving…' : 'Propose'}</button>
          </div>
        </Modal>
      )}
    </>
  );
}
