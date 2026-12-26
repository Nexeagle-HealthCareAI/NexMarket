'use client';

import { useState } from 'react';
import Link from 'next/link';
import { PhoneCall } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { canEdit, useAccess } from '@/lib/crm/access';
import { Empty, ErrorBox, friendlyError, PageHead, Skeleton, useLoader, useToast } from '@/components/crm/ui';
import { niceDay, STAGES, stageLabel, type FollowUpLead } from '@/components/crm/leads/FollowUp';

interface FollowUpsRes {
  today: string; recallOn: boolean; templateReady: boolean;
  overdue: FollowUpLead[]; thisWeek: FollowUpLead[]; later: FollowUpLead[]; booked: FollowUpLead[];
  stages: { key: string; label: string; leads: FollowUpLead[] }[];
}
type Box = 'overdue' | 'thisWeek' | 'later' | 'booked';
const BOXES: { key: Box; label: string }[] = [
  { key: 'overdue', label: 'Overdue' }, { key: 'thisWeek', label: 'This week' }, { key: 'later', label: 'Later' }, { key: 'booked', label: 'Booked' },
];
const named = (l: FollowUpLead) => (l.name && !l.name.startsWith('+') ? l.name : `+${l.phone}`);
const daysSince = (iso?: string | null) => (iso ? Math.floor((Date.now() - new Date(iso).getTime()) / 86400e3) : 0);
const daysLate = (day: string, today: string) => Math.round((new Date(`${today}T00:00:00`).getTime() - new Date(`${day}T00:00:00`).getTime()) / 86400e3);

/**
 * Leads › Follow-ups. Patients the doctor wants back, by when they are due, and patients deciding on an operation,
 * by step. NexMarket sends the recall message two days before the date; this list says who to ring.
 */
export default function FollowUpsPage() {
  const { access } = useAccess();
  const editable = canEdit(access, 'desk') || canEdit(access, 'whatsapp');
  const [box, setBox] = useState<Box>('overdue');
  const [busy, setBusy] = useState<string | null>(null);
  const [toast, showToast] = useToast();
  const { data, error, loading, reload, setData } = useLoader(() => crm.get<FollowUpsRes>('/api/v1/leads/followups'), []);

  const move = async (l: FollowUpLead, stage: string) => {
    setBusy(l.id);
    try { await crm.put(`/api/v1/leads/${l.id}/surgery`, { stage }); showToast(`${named(l)}: ${stageLabel(stage)}.`); await reload(); }
    catch (e) { showToast(friendlyError(e)); } finally { setBusy(null); }
  };
  const toggle = async () => {
    if (!data) return;
    try { const r = await crm.post<{ on: boolean }>('/api/v1/leads/followups/settings', { on: !data.recallOn }); setData({ ...data, recallOn: r.on }); }
    catch (e) { showToast(friendlyError(e)); }
  };
  const shown = data && !data[box].length && box === 'overdue' && data.thisWeek.length ? 'thisWeek' : box;

  return (
    <main className="crm-page fu-page">
      {toast}
      <PageHead title="Follow-ups" sub="Patients who should come back, and patients deciding on an operation. The recall message goes two days before the date; this list tells you who to ring." />

      {data && (
        <div className="fb-bar">
          <span />
          <div className="fb-switch">
            <span className={data.recallOn && data.templateReady ? 'fb-state is-on' : 'fb-state'}>
              {!data.templateReady ? 'Waiting for the WhatsApp template' : data.recallOn ? 'Recall goes two days before, 6 to 9 pm' : 'Recall switched off'}
            </span>
            {access?.isAdmin && <button type="button" className="crm-btn is-secondary is-sm" onClick={toggle}>{data.recallOn ? 'Switch off' : 'Switch on'}</button>}
          </div>
        </div>
      )}
      {data && !data.templateReady && (
        <div className="fb-note">The recall needs the template <b>nx_follow_up</b>. An admin adds it once in <Link href="/admin/whatsapp?tab=templates">WhatsApp › Templates</Link> with the “NexEagle templates” button.</div>
      )}

      {error ? <ErrorBox message={error} onRetry={reload} /> : loading && !data ? <Skeleton h={360} /> : data && (
        <>
          <section className="crm-card fu-list" aria-labelledby="fu-back-h">
            <div className="fu-list-head">
              <h2 id="fu-back-h">Come back</h2>
              <div className="fb-periods" role="tablist" aria-label="When">
                {BOXES.map((b) => (
                  <button key={b.key} type="button" role="tab" className={`crm-chip is-soft${b.key === 'overdue' && data.overdue.length ? ' fu-late-chip' : ''}`}
                    aria-selected={shown === b.key} onClick={() => setBox(b.key)}>{b.label} · {data[b.key].length}</button>
                ))}
              </div>
            </div>
            {data[shown].length === 0 ? (
              <Empty title="Nobody here">Set a follow-up from a lead&apos;s panel after the visit: In 2 weeks, In 1 month, or a day.</Empty>
            ) : (
              <ul className="fb-list">
                {data[shown].map((l) => {
                  const late = l.followUpOn ? daysLate(l.followUpOn, data.today) : 0;
                  return (
                    <li key={l.id}>
                      <div className="fb-who"><Link href={`/admin/leads?id=${l.id}`}>{named(l)}</Link><span>{l.ownerName ? `Owner: ${l.ownerName}` : 'No owner yet'}</span></div>
                      <div className="fb-who">
                        <span className="fu-reason">{l.followUpReason || 'Follow-up visit'}</span>
                        <span className={late > 0 && shown !== 'booked' ? 'fu-late' : 'fu-soon'}>
                          {shown === 'booked' && l.visitOn ? `Booked for ${niceDay(l.visitOn)}` : late > 0 ? `${late} day${late === 1 ? '' : 's'} overdue` : late === 0 ? 'Due today' : `Due ${niceDay(l.followUpOn!)}`}
                        </span>
                      </div>
                      <span className="fu-msg">{l.recallSentAt ? 'Recall sent' : shown === 'booked' ? '' : 'Recall not sent yet'}</span>
                      <span className="fu-acts">
                        <a className="crm-btn is-secondary is-sm" href={`tel:+${l.phone}`}><PhoneCall size={15} aria-hidden="true" /> Call</a>
                        <Link className="crm-btn is-sm" href={`/admin/leads?id=${l.id}`}>Book</Link>
                      </span>
                    </li>
                  );
                })}
              </ul>
            )}
          </section>

          <section className="crm-card" aria-labelledby="fu-op-h">
            <h2 id="fu-op-h" className="fu-h">Deciding on an operation</h2>
            <p className="fb-muted">Move a patient along with the step menu. A card waiting more than 7 days turns orange so someone calls.</p>
            <div className="fu-board">
              {data.stages.map((s) => (
                <div key={s.key} className="fu-col">
                  <div className="fu-col-head"><span>{s.label}</span><span>{s.leads.length}</span></div>
                  {s.leads.length === 0 && <span className="fu-none">Nobody</span>}
                  {s.leads.map((l) => {
                    const waited = daysSince(l.surgeryStageAt);
                    return (
                      <div key={l.id} className={waited > 7 ? 'fu-card is-late' : 'fu-card'}>
                        <Link href={`/admin/leads?id=${l.id}`} className="fu-card-name">{named(l)}</Link>
                        {l.surgeryWhat && <span className="fu-card-what">{l.surgeryWhat}</span>}
                        <span className="fu-card-age">{waited === 0 ? 'Today' : `${waited} day${waited === 1 ? '' : 's'}`}{waited > 7 ? ', call' : ''}</span>
                        {editable && (
                          <select className="crm-select fu-step" value={s.key} disabled={busy === l.id} onChange={(e) => void move(l, e.target.value)} aria-label={`Step for ${named(l)}`}>
                            {STAGES.map((st) => <option key={st.key} value={st.key}>{st.label}</option>)}
                          </select>
                        )}
                      </div>
                    );
                  })}
                </div>
              ))}
            </div>
          </section>
        </>
      )}
    </main>
  );
}
