'use client';

import { useCallback, useEffect, useState } from 'react';
import { AlertTriangle, ArrowLeft, Check, PenLine, Phone, X } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Pill, Skeleton, friendlyError } from '@/components/crm/ui';
import { moneyFmt } from '@/components/crm/social/shared';
import { DRAFT_STATUS, GOAL_TEXT, gDay, type GDraft, type GMeta } from './types';

const dayIst = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit', timeZone: 'Asia/Kolkata' });

/** The ad as Google may show it: the first headlines joined with "|", the first description, the call button. */
export function GAdPreview({ d, mix = 0 }: { d: GDraft; mix?: number }) {
  const heads = d.headlines.map((h) => h.trim()).filter(Boolean);
  const descs = d.descriptions.map((h) => h.trim()).filter(Boolean);
  const pick = <T,>(xs: T[], n: number, from: number) => xs.length === 0 ? [] : Array.from({ length: Math.min(n, xs.length) }, (_, i) => xs[(from + i) % xs.length]);
  let host = 'your website';
  try { if (d.siteUrl) host = new URL(d.siteUrl).host.replace(/^www\./, ''); } catch { /* keep the words */ }
  const path = (d.pagePath ?? '').split('/').filter(Boolean).slice(0, 2).join(' › ');
  return (
    <div className="gads-serp">
      <span className="gads-serp-top"><strong>Sponsored</strong></span>
      <span className="gads-serp-url">{host}{path ? ` › ${path}` : ''}</span>
      <span className="gads-serp-title">{heads.length ? pick(heads, 3, mix * 2).join(' | ') : 'Your headlines show here'}</span>
      <span className="gads-serp-desc">{descs.length ? pick(descs, 1, mix)[0] : 'Your description shows here.'}</span>
      {(d.callButton || d.goal === 'calls') && d.phone && <span className="gads-serp-call"><Phone size={13} aria-hidden /> Call {d.phone}</span>}
    </div>
  );
}

/**
 * The doctor's approval: the ad as people will see it, everything it targets, the most it can spend, the checks, and when it
 * starts. Approving sends it to Google; sending it back asks for changes with a note.
 */
export function GAdsApprove({ id, meta, toast, onBack, onEdit, onCampaign }: {
  id: string; meta: GMeta; toast: (m: string) => void; onBack: () => void; onEdit: (id: string) => void; onCampaign: (id: string) => void;
}) {
  const [d, setD] = useState<GDraft | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [start, setStart] = useState<'on_approval' | 'paused'>('on_approval');
  const [sure, setSure] = useState(false);
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState<string | null>(null);
  const load = useCallback(async () => {
    try { setD(await crm.get<GDraft>(`/api/v1/google/ads/drafts/${id}`)); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, [id]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  if (error && !d) return <ErrorBox message={error} onRetry={load} />;
  if (!d) return <Skeleton h={600} />;
  const money = moneyFmt(meta.currency, 0);
  const st = DRAFT_STATUS[d.status] ?? DRAFT_STATUS.draft;
  const check = d.check;
  const max = check?.maxSpend ?? 0;
  const waiting = d.status === 'review' || d.status === 'failed';

  const approve = async () => {
    setBusy('approve');
    try {
      const r = await crm.post<GDraft>(`/api/v1/google/ads/drafts/${id}/approve`, { start, confirm: sure });
      setD(r);
      toast('Approved and sent to Google. Google reviews the ad, usually within a working day.');
    } catch (e) { toast(friendlyError(e)); await load(); } finally { setBusy(null); }
  };
  const sendBack = async () => {
    setBusy('back');
    try { const r = await crm.post<GDraft>(`/api/v1/google/ads/drafts/${id}/send-back`, { note }); setD(r); setNote(''); toast('Sent back with your note.'); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  const steps = [
    { l: 'Draft checked', done: true },
    { l: 'Doctor approves', done: d.status === 'published' || d.status === 'failed' },
    { l: 'Sent to Google', done: d.status === 'published' },
    { l: 'Google reviews the ad (up to 1 working day)', done: false },
    { l: 'Running', done: false },
  ];
  const current = steps.findIndex((s) => !s.done);

  return (
    <div className="mad-page">
      <div className="mad-head">
        <button type="button" className="wa-link" onClick={onBack}><ArrowLeft size={15} aria-hidden /> Google Ads</button>
        <h2 className="crm-h1" style={{ margin: 0, fontSize: 24 }}>{d.name}</h2>
        <Pill tone={st.tone} dot>{st.label}</Pill>
        <span style={{ flex: 1 }} />
        {meta.canEdit && d.status !== 'published' && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => onEdit(id)}><PenLine size={14} aria-hidden /> Edit</button>}
        {d.status === 'published' && d.campaignId && <button type="button" className="crm-btn is-sm" onClick={() => onCampaign(d.campaignId!)}>Open the campaign</button>}
      </div>
      {d.submittedAt && <span className="crm-sub">Sent for approval {dayIst.format(new Date(d.submittedAt))}{d.approvedByName ? ` · approved by ${d.approvedByName}${d.approvedAt ? ` on ${dayIst.format(new Date(d.approvedAt))}` : ''}` : ''}</span>}

      <ol className="gads-steps" aria-label="Where it is">
        {steps.map((s, i) => (
          <li key={s.l} className={s.done ? 'is-done' : i === current ? 'is-now' : ''}>
            <span aria-hidden>{s.done ? <Check size={13} /> : i + 1}</span>{s.l}
          </li>
        ))}
      </ol>
      {d.status === 'failed' && d.error && <div className="mad-banner"><AlertTriangle size={18} aria-hidden /><span><strong>Google refused it:</strong> {d.error} Fix it with Edit, or approve again once the account is ready.</span></div>}
      {d.status === 'changes' && d.reviewNote && <div className="mad-banner"><AlertTriangle size={18} aria-hidden /><span><strong>Sent back:</strong> {d.reviewNote}</span></div>}

      <div className="mad-split">
        <div className="mad-main">
          <section className="crm-card mad-sec">
            <h2 className="crm-h2">The ad people will see</h2>
            <div className="gads-two"><GAdPreview d={d} /><GAdPreview d={d} mix={1} /></div>
            <dl className="mad-dl gads-dl">
              <div><dt>All headlines</dt><dd>{d.headlines.filter(Boolean).join(' · ')}</dd></div>
              <div><dt>Descriptions</dt><dd>{d.descriptions.filter(Boolean).join(' · ')}</dd></div>
              <div><dt>Keywords</dt><dd>{d.keywords.map((k) => k.text).join(' · ') || '—'}</dd></div>
              <div><dt>Never for</dt><dd>{d.negatives || '—'}</dd></div>
              <div><dt>Places</dt><dd>{d.places.map((p) => `${p.name} ${p.km} km`).join(', ')} · {d.languages.map((l) => meta.languages.find((x) => x.code === l)?.label ?? l).join(' and ')}</dd></div>
              <div><dt>What people do</dt><dd>{GOAL_TEXT[d.goal]}{d.goal !== 'calls' && d.pagePath ? ` · opens ${d.pagePath}` : ''}{(d.callButton || d.goal === 'calls') && d.phone ? ` · call button ${d.phone}` : ''}</dd></div>
            </dl>
          </section>
        </div>

        <aside className="mad-side">
          <section className="mad-spend">
            <div><span>At most in total</span><strong>{money.format(max)}</strong></div>
            <div className="mad-spend-note">
              <span>{money.format(d.dailyBudget)} a day for {check?.days ?? 0} days, {gDay(d.startOn)} to {gDay(d.endOn)}.</span>
              <span>Most per click {money.format(d.maxCpc ?? 30)}. Paid from the Google Ads account&apos;s own billing.</span>
            </div>
          </section>
          <section className="crm-card mad-sec">
            <h2 className="crm-h2">Checks</h2>
            {check && (
              <ul className="mad-checks">
                {check.problems.map((p) => <li key={p} className="is-bad"><X size={15} aria-hidden /> {p}</li>)}
                {check.passed.map((p) => <li key={p} className="is-ok"><Check size={15} aria-hidden /> {p}</li>)}
                {check.warnings.map((p) => <li key={p} className="is-warn"><AlertTriangle size={15} aria-hidden /> {p}</li>)}
              </ul>
            )}
          </section>
          {waiting && meta.canApprove && (
            <section className="crm-card mad-sec">
              <h2 className="crm-h2">When it starts</h2>
              <div className="mad-start" role="radiogroup" aria-label="When it starts">
                <label className="mad-radio"><input type="radio" name="gstart" checked={start === 'on_approval'} onChange={() => setStart('on_approval')} />
                  <span><strong>On {gDay(d.startOn)}, once Google approves the ad</strong><span className="crm-sub">No one has to switch it on.</span></span></label>
                <label className="mad-radio"><input type="radio" name="gstart" checked={start === 'paused'} onChange={() => setStart('paused')} />
                  <span><strong>Send it to Google paused</strong><span className="crm-sub">Someone switches it on later from the campaign list.</span></span></label>
              </div>
              <label className="mad-check gads-sure"><input type="checkbox" checked={sure} onChange={(e) => setSure(e.target.checked)} /> I understand this campaign can spend up to <strong>{money.format(max)}</strong>.</label>
              <button type="button" className="crm-btn" disabled={!sure || busy != null || (check?.problems.length ?? 0) > 0} onClick={() => void approve()}>Approve and send to Google</button>
              {d.status === 'review' && (
                <>
                  <label className="crm-field"><span className="wa-label">Or ask for changes</span>
                    <textarea className="crm-input" rows={3} value={note} placeholder="What should change?" onChange={(e) => setNote(e.target.value)} /></label>
                  <button type="button" className="crm-btn is-secondary" disabled={!note.trim() || busy != null} onClick={() => void sendBack()}>Send back with this note</button>
                </>
              )}
            </section>
          )}
          {waiting && !meta.canApprove && <section className="crm-card mad-sec"><span className="crm-sub">Waiting for the doctor (or another approver) to approve it. Nothing goes to Google before that.</span></section>}
        </aside>
      </div>
    </div>
  );
}
