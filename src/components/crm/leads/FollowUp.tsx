'use client';

import { useEffect, useState } from 'react';
import { crm } from '@/lib/sync/api-client';
import { friendlyError } from '@/components/crm/ui';

export interface FollowUpLead {
  id: string; name: string; phone: string; status: string;
  visitOn?: string | null; ownerName?: string | null;
  followUpOn?: string | null; followUpReason?: string | null; recallSentAt?: string | null; followUpBooked?: boolean;
  surgeryStage?: string | null; surgeryWhat?: string | null; surgeryStageAt?: string | null;
}

export const STAGES = [
  { key: 'advised', label: 'Advised' },
  { key: 'estimate', label: 'Estimate given' },
  { key: 'thinking', label: 'Thinking it over' },
  { key: 'fixed', label: 'Date fixed' },
  { key: 'done', label: 'Done' },
  { key: 'declined', label: 'Not going ahead' },
];
export const stageLabel = (k?: string | null) => STAGES.find((s) => s.key === k)?.label ?? '';

const QUICK = [{ d: 7, l: 'In 1 week' }, { d: 14, l: 'In 2 weeks' }, { d: 30, l: 'In 1 month' }, { d: 90, l: 'In 3 months' }];
const istToday = () => new Date(Date.now() + 5.5 * 3600e3).toISOString().slice(0, 10);
export const niceDay = (day: string) => new Date(`${day}T00:00:00`).toLocaleDateString('en-IN', { weekday: 'short', day: 'numeric', month: 'short' });

/** "Come back" and "Operation" in a lead's panel: one tap after the visit. */
export function FollowUpCard({ lead, editable, onSaved, toast }: {
  lead: FollowUpLead; editable: boolean; onSaved: () => void; toast: (m: string) => void;
}) {
  const [reason, setReason] = useState(lead.followUpReason ?? '');
  const [day, setDay] = useState('');
  const [what, setWhat] = useState(lead.surgeryWhat ?? '');
  const [busy, setBusy] = useState(false);
  useEffect(() => { const t = setTimeout(() => { setReason(lead.followUpReason ?? ''); setWhat(lead.surgeryWhat ?? ''); }, 0); return () => clearTimeout(t); }, [lead.followUpReason, lead.surgeryWhat]);

  const setFollow = async (body: { days?: number; date?: string }) => {
    setBusy(true);
    try {
      const r = await crm.put<FollowUpLead>(`/api/v1/leads/${lead.id}/followup`, { ...body, reason: reason || null });
      toast(r.followUpOn ? `Follow-up due ${niceDay(r.followUpOn)}. The recall goes two days before.` : 'Follow-up cleared.');
      setDay('');
      onSaved();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const setStage = async (stage: string) => {
    setBusy(true);
    try {
      await crm.put(`/api/v1/leads/${lead.id}/surgery`, { stage, what: what || null });
      toast(stage ? `Operation: ${stageLabel(stage)}.` : 'Operation step cleared.');
      onSaved();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  return (
    <div className="ld-fact fu-fact">
      <span>Come back</span>
      {lead.followUpOn ? (
        <span className="fu-due">
          Due {niceDay(lead.followUpOn)}
          {lead.followUpBooked ? ' · booked' : lead.recallSentAt ? ' · recall sent' : ' · recall goes two days before'}
          {editable && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void setFollow({ date: '' })}>Clear</button>}
        </span>
      ) : <span className="crm-sub">Not set</span>}
      {editable && (
        <>
          <span className="fu-quick" role="group" aria-label="Come back in">
            {QUICK.map((q) => <button key={q.d} type="button" className="crm-chip is-soft" disabled={busy} onClick={() => void setFollow({ days: q.d })}>{q.l}</button>)}
            <input type="date" className="crm-input fu-date" min={istToday()} value={day} disabled={busy} onChange={(e) => setDay(e.target.value)} aria-label="Or pick a day" />
            {day && <button type="button" className="crm-btn is-sm" disabled={busy} onClick={() => void setFollow({ date: day })}>Save</button>}
          </span>
          <input className="crm-input" placeholder="Reason the team sees, e.g. Review after stone treatment" value={reason} maxLength={200} disabled={busy}
            onChange={(e) => setReason(e.target.value)} aria-label="Reason the team sees" />
          <span className="crm-sub">The patient&apos;s message never names the problem, only &quot;follow-up visit&quot;.</span>
        </>
      )}

      <span className="fu-op-h">Operation</span>
      <span className="fu-quick" role="group" aria-label="Operation step">
        {STAGES.map((s) => (
          <button key={s.key} type="button" className="crm-chip is-soft" aria-pressed={lead.surgeryStage === s.key} disabled={!editable || busy}
            onClick={() => void setStage(lead.surgeryStage === s.key ? '' : s.key)}>{s.label}</button>
        ))}
      </span>
      {editable && (lead.surgeryStage || what) && (
        <input className="crm-input" placeholder="Which operation, e.g. Stone removal" value={what} maxLength={120} disabled={busy}
          onChange={(e) => setWhat(e.target.value)} onBlur={() => { if (lead.surgeryStage && what !== (lead.surgeryWhat ?? '')) void setStage(lead.surgeryStage); }} aria-label="Which operation" />
      )}
    </div>
  );
}
