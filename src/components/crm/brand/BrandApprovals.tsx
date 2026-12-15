'use client';

import { useState } from 'react';
import { CheckCircle2 } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, Skeleton, friendlyError, useLoader } from '@/components/crm/ui';
import type { Answer, Flag } from './shared';

interface ApprovalsRes { items: { answer: Answer; flags: Flag[] }[]; canApprove: boolean }

const LANG_NAME: Record<string, string> = { hi: 'Hindi', bn: 'Bengali', ur: 'Urdu' };

/**
 * What waits for the doctor, one card at a time, built for his phone: the question, his answer, anything to confirm,
 * and where it will go. Approve, or send back with a note. Nothing goes out in his name before he approves it.
 */
export function BrandApprovals({ toast, onOpen }: { toast: (m: string) => void; onOpen?: (answerId: string) => void }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<ApprovalsRes>('/api/v1/brand/approvals'), []);
  const [i, setI] = useState(0);
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [showAll, setShowAll] = useState(false);

  if (error && !data) return <ErrorBox message={error} onRetry={reload} />;
  if (loading && !data) return <Skeleton h={480} />;
  if (!data || data.items.length === 0) return <Empty title="Nothing to approve">Answers sent for approval show up here, one at a time.</Empty>;

  const item = data.items[Math.min(i, data.items.length - 1)];
  const a = item.answer;
  const on = a.channels.filter((c) => c.on);

  const decide = async (approve: boolean) => {
    if (!approve && note.trim().length === 0) { toast('Write what to change, so the writer knows.'); return; }
    setBusy(true);
    try {
      if (approve) {
        const r = await crm.post<{ articleReady: boolean; articleProblems: string[] }>(`/api/v1/brand/answers/${a.id}/approve?version=${a.version}`);
        toast(r.articleReady ? 'Approved. The article is ready to publish and the posts are in Social → Publish.' : `Approved. The article needs: ${r.articleProblems.join(' ')}`);
      } else {
        await crm.post(`/api/v1/brand/answers/${a.id}/send-back`, { note });
        toast('Sent back with your note.');
      }
      setNote(''); setShowAll(false); setI(0);
      await reload();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  return (
    <div className="bs-approve">
      <div className="bs-approve-head">
        <span className="crm-sub">{data.items.length} to approve{data.items.length > 1 ? ` · ${Math.min(i, data.items.length - 1) + 1} of ${data.items.length}` : ''}</span>
        {data.items.length > 1 && (
          <span className="bs-approve-nav">
            <button type="button" className="crm-btn is-ghost is-sm" disabled={i === 0} onClick={() => { setI(i - 1); setShowAll(false); }}>Previous</button>
            <button type="button" className="crm-btn is-ghost is-sm" disabled={i >= data.items.length - 1} onClick={() => { setI(i + 1); setShowAll(false); }}>Next</button>
          </span>
        )}
      </div>

      <article className="crm-card bs-approve-card">
        <span className="crm-sub">{a.topic}{a.times ? ` · asked ${a.times} ${a.times === 1 ? 'time' : 'times'}` : ''}</span>
        <h2 className="bs-question">{a.question}</h2>
        <h3 className="bs-title">{a.title}</h3>
        <div className="bs-answer">{a.body.split(/\n\s*\n/).map((p, k) => <p key={k}>{p}</p>)}</div>

        {(item.flags.length > 0 || a.claims.length > 0) && (
          <ul className="bs-flags">
            {item.flags.map((f, k) => <li key={`f${k}`}><strong>Change:</strong> “{f.text}” <span className="crm-sub">{f.why}</span></li>)}
            {a.claims.map((c, k) => <li key={`c${k}`} className="is-claim"><strong>Please confirm:</strong> “{c.text}”</li>)}
          </ul>
        )}

        <button type="button" className="crm-btn is-ghost is-sm" onClick={() => setShowAll(!showAll)} aria-expanded={showAll}>
          {showAll ? 'Hide' : 'Read'} the translations and each channel&apos;s version
        </button>
        {showAll && (
          <div className="bs-versions">
            {Object.entries(a.bodies).filter(([, t]) => t && t.trim()).map(([k, t]) => (
              <section key={k}><h4>{LANG_NAME[k] ?? k}</h4><p dir={k === 'ur' ? 'rtl' : undefined} lang={k} style={{ whiteSpace: 'pre-line' }}>{t}</p></section>
            ))}
            {on.map((c) => <section key={c.platform}><h4>{c.platform === 'gbp' ? 'Google Business Profile' : c.platform === 'youtube' ? 'YouTube Short script' : ({ wastatus: 'WhatsApp Status', yttitle: 'YouTube title', ytdesc: 'YouTube description', yttags: 'YouTube tags', wachannel: 'WhatsApp Channel' } as Record<string, string>)[c.platform] ?? c.platform[0].toUpperCase() + c.platform.slice(1)}</h4><p style={{ whiteSpace: 'pre-line' }}>{c.text}</p></section>)}
          </div>
        )}
        <span className="crm-sub">Goes to: his website{on.length ? ', ' + on.map((c) => (c.platform === 'gbp' ? 'Google' : c.platform === 'youtube' ? 'YouTube (he records it)' : c.platform)).join(', ') : ''}</span>
        {onOpen && <button type="button" className="crm-btn is-ghost is-sm" onClick={() => onOpen(a.id)}>Open in Write</button>}
      </article>

      {data.canApprove ? (
        <>
          <label className="crm-field">Change something (needed to send back)
            <textarea className="crm-textarea" rows={3} value={note} onChange={(e) => setNote(e.target.value)} placeholder="Type what to change" />
          </label>
          <div className="bs-approve-actions">
            <button type="button" className="crm-btn is-secondary is-lg" disabled={busy} onClick={() => void decide(false)}>Send back</button>
            <button type="button" className="crm-btn is-lg" disabled={busy} onClick={() => void decide(true)}><CheckCircle2 size={18} aria-hidden /> Approve</button>
          </div>
        </>
      ) : (
        <p className="crm-sub">Only someone with “Website: review” can approve. An admin can give it in Users &amp; roles.</p>
      )}
    </div>
  );
}
