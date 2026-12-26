'use client';

import { useState } from 'react';
import Link from 'next/link';
import { PhoneCall } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { useAccess } from '@/lib/crm/access';
import { Empty, ErrorBox, friendlyError, PageHead, Skeleton, useLoader, useToast } from '@/components/crm/ui';

import { t as tx, useLang } from '@/lib/i18n';
interface Answer {
  leadId: string; name?: string | null; phone?: string | null; answer: 'good' | 'okay' | 'bad'; label: string;
  at: string; said?: string | null; callbackOpen: boolean;
}
interface FeedbackRes {
  days: number; asked: number; answered: number; good: number; okay: number; bad: number;
  on: boolean; templateReady: boolean; callFirst: Answer[]; answers: Answer[];
}

const PERIODS = [{ d: 7, l: 'This week' }, { d: 30, l: '30 days' }, { d: 90, l: '3 months' }];
const when = (iso: string) => new Date(iso).toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' });
const named = (a: Answer) => (a.name && !a.name.startsWith('+') ? a.name : a.phone ?? tx("Patient"));

/**
 * Leads › Feedback. Everyone who came gets one WhatsApp question that evening: how was your visit? The unhappy
 * answers come first, to be called; below them, what the others said.
 */
export default function FeedbackPage() {
  useLang();
  const { access } = useAccess();
  const [days, setDays] = useState(7);
  const [toast, showToast] = useToast();
  const [saving, setSaving] = useState(false);
  const { data, error, loading, reload, setData } = useLoader(() => crm.get<FeedbackRes>(`/api/v1/leads/feedback?days=${days}`), [days]);

  const toggle = async () => {
    if (!data) return;
    setSaving(true);
    try {
      const r = await crm.post<{ on: boolean }>('/api/v1/leads/feedback/settings', { on: !data.on });
      setData({ ...data, on: r.on });
      showToast(r.on ? tx("Feedback question switched on.") : tx("Feedback question switched off."));
    } catch (e) { showToast(friendlyError(e)); } finally { setSaving(false); }
  };

  return (
    <main className="crm-page fb-page">
      {toast}
      <PageHead title={tx("Feedback")} sub={tx("Every patient who came gets one WhatsApp question that evening: how was your visit? Unhappy answers reach you first, privately.")} />

      <div className="fb-bar">
        <div className="fb-periods" role="group" aria-label={tx("Period")}>
          {PERIODS.map((p) => (
            <button key={p.d} type="button" className="crm-chip is-soft" aria-pressed={days === p.d} onClick={() => setDays(p.d)}>{tx(p.l)}</button>
          ))}
        </div>
        {data && (
          <div className="fb-switch">
            <span className={data.on && data.templateReady ? 'fb-state is-on' : 'fb-state'}>
              {!data.templateReady ? tx("Waiting for the WhatsApp template") : data.on ? tx("Asked every evening, 7 to 9 pm") : tx("Switched off")}
            </span>
            {access?.isAdmin && (
              <button type="button" className="crm-btn is-secondary is-sm" disabled={saving} onClick={toggle}>{data.on ? tx("Switch off") : tx("Switch on")}</button>
            )}
          </div>
        )}
      </div>

      {data && !data.templateReady && (
        <div className="fb-note">
          {tx("The question needs the template")}{" "}<b>nx_visit_feedback</b>. An admin adds it once in <Link href="/admin/whatsapp?tab=templates">{tx("WhatsApp › Templates")}</Link> with
          the “NexEagle templates” button; WhatsApp usually approves it within a day.
        </div>
      )}

      {error ? <ErrorBox message={error} onRetry={reload} /> : loading && !data ? <Skeleton h={320} /> : data && (
        <>
          <div className="crm-kpis">
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">{tx("Asked")}</span><span className="crm-kpi-value">{data.asked}</span></div>
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">{tx("Answered")}</span><span className="crm-kpi-value">{data.answered}</span></div>
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">{tx("Good")}</span><span className="crm-kpi-value fb-good">{data.good}</span></div>
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">{tx("Okay")}</span><span className="crm-kpi-value">{data.okay}</span></div>
            <div className={data.bad > 0 ? 'crm-card crm-kpi fb-bad-card' : 'crm-card crm-kpi'}><span className="crm-kpi-label">{tx("Not good")}</span><span className="crm-kpi-value fb-bad">{data.bad}</span></div>
          </div>

          <div className="fb-cols">
            <section className="crm-card fb-call" aria-labelledby="fb-call-h">
              <h2 id="fb-call-h">{tx("Call these first")}</h2>
              {data.callFirst.length === 0 ? <p className="fb-muted">{tx("Nobody said “not good” in this period.")}</p> : (
                <ul className="fb-list">
                  {data.callFirst.map((a) => (
                    <li key={a.leadId + a.at}>
                      <div className="fb-who"><Link href={`/admin/leads?id=${a.leadId}`}>{named(a)}</Link><span>{when(a.at)}</span></div>
                      <p className="fb-said">{a.said ? `“${a.said}”` : tx("Didn’t write more yet")}</p>
                      <span className={a.callbackOpen ? 'fb-pill is-open' : 'fb-pill'}>{a.callbackOpen ? tx("Call-back open") : tx("Call-back done")}</span>
                      {a.phone && <a className="crm-btn is-sm" href={`tel:+${a.phone}`}><PhoneCall size={15} aria-hidden="true" />{" "}{tx("Call")}</a>}
                    </li>
                  ))}
                </ul>
              )}
              <p className="fb-muted">{tx("Each one is on the call-back list, and the doctor got a complaint alert.")}</p>
            </section>

            <section className="crm-card fb-said-box" aria-labelledby="fb-said-h">
              <h2 id="fb-said-h">{tx("What people said")}</h2>
              {data.answers.length === 0 ? <Empty title={tx("No answers yet")}>{tx("They show here as patients tap a button.")}</Empty> : (
                <ul className="fb-list">
                  {data.answers.map((a) => (
                    <li key={a.leadId + a.at}>
                      <div className="fb-who"><Link href={`/admin/leads?id=${a.leadId}`}>{named(a)}</Link><span>{tx(a.label)} · {when(a.at)}</span></div>
                      {a.said && <p className="fb-said">“{a.said}”</p>}
                    </li>
                  ))}
                </ul>
              )}
              <p className="fb-info">{tx("The Google review link goes to everyone who answers. Google doesn’t allow sending it only to happy patients, and nobody is offered anything for a review.")}</p>
            </section>
          </div>
        </>
      )}
    </main>
  );
}
