'use client';

import { useCallback, useEffect, useState } from 'react';
import { BellRing, CalendarClock, CalendarDays, Check, ChevronDown, UserX } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { friendlyError } from '@/components/crm/ui';

import { t as tx, useLang } from '@/lib/i18n';
export interface VisitLead {
  id: string; name: string; phone: string; status: string; ownerName?: string | null;
  visitOn?: string | null; visitTime?: string | null; visitDoctor?: string | null;
  remindedEveAt?: string | null; remindedMorningAt?: string | null;
}
export interface ReminderReply { at: string; status: string; reply?: string | null; repliedAt?: string | null; answer: 'yes' | 'no' | 'other' | 'none' }
interface VisitsRes {
  today: string; remindersOn: boolean; cameToday: number; reminders?: Record<string, ReminderReply>;
  comingToday: VisitLead[]; comingTomorrow: VisitLead[]; later: VisitLead[]; missed: VisitLead[];
}

const nice = (day: string) => new Date(`${day}T00:00:00`).toLocaleDateString('en-IN', { weekday: 'short', day: 'numeric', month: 'short' });
const niceTime = (t?: string | null) => {
  if (!t) return '';
  const [h, m] = t.split(':').map(Number);
  return `${((h + 11) % 12) + 1}:${String(m).padStart(2, '0')} ${h < 12 ? 'am' : 'pm'}`;
};
const istToday = () => new Date(Date.now() + 5.5 * 3600e3).toISOString().slice(0, 10);
const came = (s: string) => s === 'arrived' || s === 'admitted';

/** Reminder state, in a few words: what went out for this visit. */
export function reminderNote(l: VisitLead): string {
  const sent = [l.remindedEveAt && 'evening before', l.remindedMorningAt && 'that morning'].filter(Boolean);
  return sent.length ? tx("Reminded {a}", { a: sent.join(' and ') }) : 'Reminders: evening before and that morning';
}

/** What the person did with the last reminder: confirmed, asked for another day, wrote something, read it, or nothing yet. */
function ReplyChip({ r }: { r?: ReminderReply }) {
  useLang();
  if (!r) return null;
  if (r.answer === 'yes') return <span className="vs-reply is-yes" title={r.reply ?? ''}>{tx("Said they’re coming")}</span>;
  if (r.answer === 'no') return <span className="vs-reply is-no" title={r.reply ?? ''}>{tx("Can’t come: “")}{r.reply}”</span>;
  if (r.answer === 'other') return <span className="vs-reply is-ask" title={r.reply ?? ''}>{tx("Replied: “")}{r.reply}”</span>;
  if (r.status === 'read') return <span className="vs-reply">{tx("Read the reminder, no reply")}</span>;
  if (r.status === 'failed') return <span className="vs-reply is-no">{tx("Reminder didn’t go")}</span>;
  return <span className="vs-reply">{tx(r.status === 'delivered' ? tx("Reminder delivered, not read yet") : tx("Reminder sent, not read yet"))}</span>;
}

type Box = 'today' | 'tomorrow' | 'missed' | 'later';

/** Who is coming today and tomorrow, and who had a day that passed without coming. Above the leads list. */
export function VisitsStrip({ ping, editable, onOpen, onChanged, toast }: {
  ping: number; editable: boolean; onOpen: (id: string) => void; onChanged: () => void; toast: (m: string) => void;
}) {
  useLang();
  const [v, setV] = useState<VisitsRes | null>(null);
  const [openBox, setOpenBox] = useState<Box | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [moving, setMoving] = useState<string | null>(null);
  const [moveTo, setMoveTo] = useState('');

  const load = useCallback(async () => {
    try { setV(await crm.get<VisitsRes>('/api/v1/leads/visits')); } catch { /* the strip just stays hidden */ }
  }, []);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load, ping]);

  if (!v) return null;
  const total = v.comingToday.length + v.comingTomorrow.length + v.missed.length + v.later.length;
  if (total === 0) return null;

  const mark = async (l: VisitLead, status: string, msg: string) => {
    setBusy(l.id);
    try { await crm.patch(`/api/v1/leads/${l.id}`, { status }); toast(msg); await load(); onChanged(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };
  const move = async (l: VisitLead) => {
    if (!moveTo) return;
    setBusy(l.id);
    try { await crm.put(`/api/v1/leads/${l.id}/visit`, { date: moveTo }); toast(`${l.name}: moved to ${nice(moveTo)}.`); setMoving(null); setMoveTo(''); await load(); onChanged(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  const boxes: { key: Box; label: string; icon: React.ReactNode; rows: VisitLead[]; sub: string; tone?: string }[] = [
    { key: 'today', label: 'Coming today', icon: <CalendarClock size={16} aria-hidden />, rows: v.comingToday, sub: v.comingToday.length ? tx("{a} came so far", { a: v.cameToday }) : tx("Nobody booked") },
    { key: 'tomorrow', label: 'Tomorrow', icon: <CalendarDays size={16} aria-hidden />, rows: v.comingTomorrow, sub: v.remindersOn ? tx("Reminder goes 6–9 pm today") : tx("Reminders are off") },
    { key: 'missed', label: "Didn't come", icon: <UserX size={16} aria-hidden />, rows: v.missed, sub: 'Day passed, still Appointment', tone: v.missed.length ? 'warn' : undefined },
    { key: 'later', label: 'Next 7 days', icon: <CalendarDays size={16} aria-hidden />, rows: v.later, sub: 'After tomorrow' },
  ];
  const shown = boxes.find((b) => b.key === openBox);

  return (
    <section className="vs-strip" aria-label={tx("Visits")}>
      <div className="vs-boxes">
        {boxes.map((b) => (
          <button key={b.key} type="button" className={`vs-box${b.tone ? ` is-${b.tone}` : ''}`} aria-expanded={openBox === b.key} disabled={b.rows.length === 0}
            onClick={() => setOpenBox(openBox === b.key ? null : b.key)}>
            <span className="vs-box-top">{b.icon}{tx(b.label)}<ChevronDown size={14} aria-hidden className="vs-chev" /></span>
            <strong>{b.rows.length}</strong>
            <span className="vs-box-sub">{b.sub}</span>
          </button>
        ))}
      </div>
      {!v.remindersOn && <p className="vs-off"><BellRing size={14} aria-hidden />{" "}{tx("WhatsApp visit reminders are off: no approved template is chosen for “Visit reminder” in WhatsApp → Account setup.")}</p>}
      {shown && shown.rows.length > 0 && (
        <ul className="vs-rows">
          {shown.rows.map((l) => (
            <li key={l.id} className="vs-row">
              <button type="button" className="vs-name" onClick={() => onOpen(l.id)}>
                <strong>{l.name}</strong>
                <span className="crm-sub">{nice(l.visitOn!)}{l.visitTime ? `, ${niceTime(l.visitTime)}` : ''}{l.ownerName ? ` · ${l.ownerName}` : ''}</span>
                <span className="crm-sub">{came(l.status) ? (l.status === 'admitted' ? tx("Admitted") : tx("Came")) : shown.key === 'missed' ? tx("Call to ask what happened") : reminderNote(l)}</span>
                {!came(l.status) && <ReplyChip r={v.reminders?.[l.id]} />}
              </button>
              {editable && !came(l.status) && (
                <span className="vs-acts">
                  {shown.key !== 'later' && shown.key !== 'tomorrow' && (
                    <button type="button" className="crm-btn is-ok is-sm" disabled={busy === l.id} onClick={() => void mark(l, 'arrived', `${l.name}: marked as came.`)}><Check size={14} aria-hidden />{" "}{tx("Came")}</button>
                  )}
                  {moving === l.id ? (
                    <>
                      <input type="date" className="crm-input vs-date" min={istToday()} value={moveTo} onChange={(e) => setMoveTo(e.target.value)} aria-label={tx("New day for {a}", { a: l.name })} />
                      <button type="button" className="crm-btn is-sm" disabled={!moveTo || busy === l.id} onClick={() => void move(l)}>{tx("Save")}</button>
                      <button type="button" className="crm-btn is-secondary is-sm" onClick={() => { setMoving(null); setMoveTo(''); }}>{tx("Cancel")}</button>
                    </>
                  ) : (
                    <button type="button" className="crm-btn is-secondary is-sm" onClick={() => { setMoving(l.id); setMoveTo(''); }}>{tx("Move day")}</button>
                  )}
                </span>
              )}
              {came(l.status) && <span className="vs-came"><Check size={14} aria-hidden /> {l.status === 'admitted' ? tx("Admitted") : tx("Came")}</span>}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/** "Coming on" in a lead's panel: the visit day, an optional time, and which reminders went out. */
export function VisitDay({ lead, editable, onSaved, toast }: {
  lead: VisitLead; editable: boolean; onSaved: () => void; toast: (m: string) => void;
}) {
  useLang();
  const [day, setDay] = useState(lead.visitOn ?? '');
  const [time, setTime] = useState(lead.visitTime ?? '');
  const [busy, setBusy] = useState(false);
  useEffect(() => { const t = setTimeout(() => { setDay(lead.visitOn ?? ''); setTime(lead.visitTime ?? ''); }, 0); return () => clearTimeout(t); }, [lead.visitOn, lead.visitTime]);
  const dirty = day !== (lead.visitOn ?? '') || time !== (lead.visitTime ?? '');
  const save = async (clear = false) => {
    setBusy(true);
    try {
      await crm.put(`/api/v1/leads/${lead.id}/visit`, clear ? { date: '' } : { date: day, time: time || null });
      toast(clear ? tx("Visit day cleared.") : tx("Coming on {a}. Reminders go the evening before and that morning.", { a: nice(day) }));
      onSaved();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <div className="ld-fact vs-fact">
      <span>{tx("Coming on")}</span>
      <span className="vs-fact-row">
        <input type="date" className="crm-input" min={istToday()} value={day} disabled={!editable || busy} onChange={(e) => setDay(e.target.value)} aria-label={tx("Visit day")} />
        <input type="time" className="crm-input vs-time" value={time} disabled={!editable || busy || !day} onChange={(e) => setTime(e.target.value)} aria-label="Time (optional)" />
        {editable && dirty && day && <button type="button" className="crm-btn is-sm" disabled={busy} onClick={() => void save()}>{tx("Save")}</button>}
        {editable && !dirty && lead.visitOn && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void save(true)}>{tx("Clear")}</button>}
      </span>
      {lead.visitOn && <span className="crm-sub">{came(lead.status) ? tx("They came.") : reminderNote(lead)}</span>}
    </div>
  );
}
