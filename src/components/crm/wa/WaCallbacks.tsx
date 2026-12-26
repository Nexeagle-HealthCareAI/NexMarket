'use client';

import { useCallback, useEffect, useState } from 'react';
import { CalendarPlus, CheckCircle2, MessageCircle, NotebookPen, PhoneCall, Plus, Tag, X } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, friendlyError, Modal, Pill, Skeleton } from '@/components/crm/ui';
import { showPhone, when } from './shared';
import { doc, Doc } from '@/lib/crm/access';

import { t as tx, useLang } from '@/lib/i18n';
export interface LabelOption { key: string; label: string; hint: string }
export interface OpenCallBack { id: string; dueAt: string; reason: string; late: boolean; assignedTo?: string | null; createdBy?: string | null }

const ist = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit', timeZone: 'Asia/Kolkata' });
const istHour = new Intl.DateTimeFormat('en-IN', { hour: 'numeric', minute: '2-digit', timeZone: 'Asia/Kolkata' });
const sameIstDay = (a: Date, b: Date) => a.toLocaleDateString('en-IN', { timeZone: 'Asia/Kolkata' }) === b.toLocaleDateString('en-IN', { timeZone: 'Asia/Kolkata' });
/** "by 5:00 pm" today, "by 22 Dec, 10:00 am" on another day. */
export const byWhen = (iso: string) => { const d = new Date(iso); return `by ${sameIstDay(d, new Date()) ? istHour.format(d) : ist.format(d)}`; };

const TONE: Record<string, 'bad' | 'warn' | 'info' | 'ok' | 'neutral' | 'accent'> = {
  'red-flag': 'bad', complaint: 'bad', discreet: 'warn', 'team-only': 'warn', booked: 'ok', missed: 'warn', 'waiting-day': 'info',
};
export const labelTone = (k: string) => TONE[k] ?? 'neutral';
export const labelText = (k: string, options?: LabelOption[]) => options?.find((o) => o.key === k)?.label ?? k.replace(/-/g, ' ');

/** A datetime-local value (India time) a few hours from now, for the call-back form. */
function localIn(hours: number) {
  const d = new Date(Date.now() + hours * 3600e3 + 5.5 * 3600e3);
  return d.toISOString().slice(0, 16);
}

/** Puts someone on the call-back list from a chat. */
export function CallBackForm({ phone, name, onClose, onDone }: { phone: string; name: string; onClose: () => void; onDone: (msg: string) => void }) {
  useLang();
  const [reason, setReason] = useState('');
  const [due, setDue] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const save = async () => {
    setBusy(true); setErr(null);
    try {
      const r = await crm.post<{ dueAt: string; merged: boolean }>('/api/v1/callbacks', { phone, name, reason: reason.trim(), dueAt: due ? `${due}:00+05:30` : undefined });
      onDone(r.merged ? tx("Added to the call back already open ({a}).", { a: byWhen(r.dueAt) }) : tx("On the call-back list, {a}.", { a: byWhen(r.dueAt) }));
    } catch (e) { setErr(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <Modal title={tx("Call back {a}", { a: name })} onClose={onClose}
      actions={<>
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>{tx("Cancel")}</button>
        <button type="button" className="crm-btn" disabled={busy || !reason.trim()} onClick={() => void save()}><PhoneCall size={15} aria-hidden />{" "}{tx("Add")}</button>
      </>}>
      <div className="wa-cb-form">
        <label className="crm-field"><span>{tx("Why to call")}</span>
          <input className="crm-input" value={reason} maxLength={300} autoFocus placeholder={tx("e.g. Wants to know about the stone operation cost")} onChange={(e) => setReason(e.target.value)} />
        </label>
        <label className="crm-field"><span>Call by (leave empty for 2 hours from now, or 10 am tomorrow after 5 pm)</span>
          <input className="crm-input" type="datetime-local" value={due} min={localIn(0)} onChange={(e) => setDue(e.target.value)} />
        </label>
        <p className="crm-sub">{tx("Never write a test result or condition here: the reason shows on the Today page and in notifications.")}</p>
        {err && <ErrorBox message={err} />}
      </div>
    </Modal>
  );
}

interface BookStep { step: string; status: 'done' | 'skipped' | 'failed'; detail: string }
interface BookRes { outcome: 'booked' | 'needs_confirm' | 'failed'; message?: string | null; steps: BookStep[] }
const STEP_LABEL: Record<string, string> = { lead: 'Lead', booking: 'Booking', confirmation: 'WhatsApp confirmation', location: 'Map pin', labels: 'Labels', doctor: 'Doctor' };
const istToday = () => new Date(Date.now() + 5.5 * 3600e3).toISOString().slice(0, 10);

/**
 * Books the visit in one go: the lead, the booking (1HMS for Purnia, NexMarket for Kishanganj), the WhatsApp
 * confirmation with the map pin, the chat's labels and the doctor's alert. Shows what each step did.
 */
export function BookVisitForm({ phone, name, onClose, onDone }: { phone: string; name: string; onClose: () => void; onDone: (msg: string) => void }) {
  useLang();
  const [f, setF] = useState({ name: name.startsWith('+') ? '' : name, age: '', sex: '', date: '', time: '', place: 'purnia', reason: '', confirm: true, alertDoctor: true });
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const [res, setRes] = useState<BookRes | null>(null);
  const set = (k: keyof typeof f, v: string | boolean) => setF((x) => ({ ...x, [k]: v }));
  const friday = f.place !== 'kishanganj' || !f.date || new Date(`${f.date}T12:00:00+05:30`).getUTCDay() === 5;
  const book = async (force = false) => {
    setBusy(true); setErr(null);
    try {
      const r = await crm.post<BookRes>('/api/v1/visits/book', {
        phone, name: f.name.trim(), age: f.age ? Number(f.age) : undefined, sex: f.sex || undefined, date: f.date, time: f.time || undefined,
        place: f.place, reason: f.reason.trim() || undefined, confirm: f.confirm, alertDoctor: f.alertDoctor, force,
      });
      setRes(r);
      if (r.outcome === 'booked' && !r.steps.some((s) => s.status === 'failed')) onDone('Booked. ' + (r.steps.find((s) => s.step === 'confirmation')?.status === 'done' ? tx("Confirmation sent.") : ''));
    } catch (e) { setErr(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <Modal title={tx("Book a visit for {a}", { a: name })} onClose={onClose}
      actions={res ? <button type="button" className="crm-btn" onClick={() => onDone(res.outcome === 'booked' ? tx("Booked.") : res.message ?? tx("Not booked."))}>{tx("Close")}</button> : <>
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>{tx("Cancel")}</button>
        <button type="button" className="crm-btn" disabled={busy || f.name.trim().length < 2 || !f.date || !friday} onClick={() => void book()}><CalendarPlus size={15} aria-hidden />{" "}{tx("Book")}</button>
      </>}>
      {res ? (
        <div className="wa-cb-form">
          {res.message && <p className={res.outcome === 'booked' ? 'crm-sub' : 'wa-book-warn'}>{res.message}</p>}
          <ul className="wa-book-steps">
            {res.steps.map((s) => (
              <li key={s.step} className={`is-${s.status}`}><Pill tone={s.status === 'done' ? 'ok' : s.status === 'failed' ? 'bad' : 'neutral'}>{tx(STEP_LABEL[s.step] ?? s.step)}</Pill> <span>{s.detail}</span></li>
            ))}
          </ul>
          {res.outcome === 'needs_confirm' && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => { setRes(null); void book(true); }}>{tx("Book anyway")}</button>}
        </div>
      ) : (
        <div className="wa-cb-form">
          <div className="wa-book-grid">
            <label className="crm-field"><span>{tx("Patient's name")}</span><input className="crm-input" value={f.name} maxLength={80} autoFocus onChange={(e) => set('name', e.target.value)} /></label>
            <label className="crm-field"><span>{tx("Age")}</span><input className="crm-input" inputMode="numeric" value={f.age} maxLength={3} onChange={(e) => set('age', e.target.value.replace(/\D/g, ''))} /></label>
            <label className="crm-field"><span>{tx("Male or female")}</span>
              <select className="crm-select" value={f.sex} onChange={(e) => set('sex', e.target.value)}><option value="">{tx("Not given")}</option><option value="M">{tx("Male")}</option><option value="F">{tx("Female")}</option><option value="O">{tx("Other")}</option></select></label>
            <label className="crm-field"><span>{tx("Where")}</span>
              <select className="crm-select" value={f.place} onChange={(e) => set('place', e.target.value)}><option value="purnia">Purnia OPD (1HMS)</option><option value="kishanganj">{tx("Kishanganj, Fridays 2–6 pm")}</option></select></label>
            <label className="crm-field"><span>{tx("Day")}</span><input className="crm-input" type="date" value={f.date} min={istToday()} onChange={(e) => set('date', e.target.value)} /></label>
            <label className="crm-field"><span>Time (optional)</span><input className="crm-input" type="time" value={f.time} onChange={(e) => set('time', e.target.value)} /></label>
          </div>
          {!friday && <p className="wa-book-warn">{Doc()}{tx(" is in Kishanganj only on Fridays.")}</p>}
          <label className="crm-field"><span>Problem, in plain words (for the doctor)</span><input className="crm-input" value={f.reason} maxLength={200} onChange={(e) => set('reason', e.target.value)} placeholder={tx("e.g. Pathri, dard 2 hafte se")} /></label>
          <label className="wa-book-check"><input type="checkbox" checked={f.confirm} onChange={(e) => set('confirm', e.target.checked)} /> Send the confirmation on WhatsApp (with the address and map pin for Purnia)</label>
          <label className="wa-book-check"><input type="checkbox" checked={f.alertDoctor} onChange={(e) => set('alertDoctor', e.target.checked)} />{' '}{tx("Tell {a} about the visit", { a: doc() })}</label>
          {err && <ErrorBox message={err} />}
        </div>
      )}
    </Modal>
  );
}

/**
 * The chat's labels, notes and call back, under the chat's details. Staff and Claude both read and write them, so
 * whoever opens the chat next knows what was agreed.
 */
export function ChatNotes({ phone, name, labels, notes, options, callBack, onChanged, toast }: {
  phone: string; name: string; labels: string[]; notes?: string | null; options: LabelOption[]; callBack?: OpenCallBack | null;
  onChanged: () => void; toast: (m: string) => void;
}) {
  useLang();
  const enc = encodeURIComponent(phone);
  const [open, setOpen] = useState(false);
  const [line, setLine] = useState('');
  const [adding, setAdding] = useState(false);
  const [calling, setCalling] = useState(false);
  const [booking, setBooking] = useState(false);
  const [busy, setBusy] = useState(false);
  const run = async (fn: () => Promise<unknown>, ok?: string) => {
    setBusy(true);
    try { await fn(); onChanged(); if (ok) toast(ok); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const patch = (body: Record<string, unknown>, ok?: string) => run(() => crm.patch(`/api/v1/whatsapp/conversations/${enc}`, body), ok);
  const spare = options.filter((o) => !labels.includes(o.key));
  const lines = (notes ?? '').split('\n').filter(Boolean);

  return (
    <div className="wa-notes">
      <div className="wa-notes-row">
        <Tag size={14} aria-hidden className="wa-notes-ic" />
        {labels.length === 0 && <span className="crm-sub">{tx("No labels")}</span>}
        {labels.map((l) => (
          <span key={l} className="wa-label" title={options.find((o) => o.key === l)?.hint}>
            <Pill tone={labelTone(l)}>{labelText(l, options)}</Pill>
            <button type="button" aria-label={tx("Take off {a}", { a: labelText(l, options) })} disabled={busy} onClick={() => void patch({ removeLabels: [l] })}><X size={12} /></button>
          </span>
        ))}
        {adding ? (
          <select className="crm-select wa-label-pick" autoFocus value="" disabled={busy}
            onBlur={() => setAdding(false)}
            onChange={(e) => { const v = e.target.value; setAdding(false); if (v) void patch({ addLabels: [v] }); }}>
            <option value="">{tx("Add a label…")}</option>
            {spare.map((o) => <option key={o.key} value={o.key}>{tx(o.label)}: {o.hint}</option>)}
          </select>
        ) : <button type="button" className="nt-link" disabled={busy} onClick={() => setAdding(true)}><Plus size={13} aria-hidden />{" "}{tx("Label")}</button>}
        <span className="wa-notes-sp" />
        {callBack ? (
          <span className={`wa-cb-chip${callBack.late ? ' is-late' : ''}`} title={callBack.reason}>
            <PhoneCall size={13} aria-hidden /> {callBack.late ? tx("Late: call back") : tx("Call back")} {byWhen(callBack.dueAt)}
            <button type="button" className="nt-link" disabled={busy} onClick={() => {
              const outcome = window.prompt('Called them? Write what happened in a line (optional).');
              if (outcome === null) return;
              void run(() => crm.post(`/api/v1/callbacks/${callBack.id}/done`, { outcome }), 'Call back done.');
            }}><CheckCircle2 size={13} aria-hidden />{" "}{tx("Done")}</button>
          </span>
        ) : <button type="button" className="nt-link" disabled={busy} onClick={() => setCalling(true)}><PhoneCall size={13} aria-hidden />{" "}{tx("Call back")}</button>}
        <button type="button" className="nt-link" disabled={busy} onClick={() => setBooking(true)}><CalendarPlus size={13} aria-hidden />{" "}{tx("Book visit")}</button>
        <button type="button" className="nt-link" onClick={() => setOpen((v) => !v)} aria-expanded={open}>
          <NotebookPen size={13} aria-hidden />{tx(" Notes")}{lines.length ? ` (${lines.length})` : ''}
        </button>
      </div>
      {open && (
        <div className="wa-notes-body">
          {lines.length === 0 ? <p className="crm-sub">{tx("No notes yet. Add what the next person should know: what they want, a day they mentioned, who the patient is.")}</p>
            : <ul>{lines.map((l, i) => <li key={i}>{l}</li>)}</ul>}
          <div className="wa-notes-add">
            <input className="crm-input" value={line} maxLength={300} placeholder={tx("Add a line, e.g. Father is the patient, wants Friday")} onChange={(e) => setLine(e.target.value)}
              onKeyDown={(e) => { if (e.key === 'Enter' && line.trim()) { e.preventDefault(); void patch({ addNote: line.trim() }, 'Note added.').then(() => setLine('')); } }} />
            <button type="button" className="crm-btn is-sm" disabled={busy || !line.trim()} onClick={() => void patch({ addNote: line.trim() }, 'Note added.').then(() => setLine(''))}>{tx("Add")}</button>
          </div>
        </div>
      )}
      {booking && <BookVisitForm phone={phone} name={name} onClose={() => setBooking(false)} onDone={(m) => { setBooking(false); toast(m); onChanged(); }} />}
      {calling && <CallBackForm phone={phone} name={name} onClose={() => setCalling(false)} onDone={(m) => { setCalling(false); toast(m); onChanged(); }} />}
    </div>
  );
}

interface Cb {
  id: string; phone: string; name: string; reason: string; dueAt: string; status: string; late: boolean; outcome?: string | null;
  createdAt: string; doneAt?: string | null; assignedName?: string | null; createdBy?: string | null; doneBy?: string | null; lastMessage?: string | null; windowOpen: boolean;
}
interface CbRes { items: Cb[]; total: number; counts: { open: number; late: number; today: number } }

const CB_FILTERS = [
  { key: 'open', label: 'To call' }, { key: 'late', label: 'Late' }, { key: 'today', label: 'Done today' }, { key: 'done', label: 'Done' },
] as const;

/** The call-back list: everyone the team promised to phone, soonest first. */
export function WaCallbacks({ onOpen, toast }: { onOpen: (phone: string) => void; toast: (m: string) => void }) {
  useLang();
  const [filter, setFilter] = useState<string>('open');
  const [res, setRes] = useState<CbRes | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const load = useCallback(async () => {
    try { setRes(await crm.get<CbRes>(`/api/v1/callbacks?status=${filter}&pageSize=100`)); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, [filter]);
  useEffect(() => {
    const first = setTimeout(() => void load(), 0);
    const t = setInterval(() => { if (!document.hidden) void load(); }, 30000);
    return () => { clearTimeout(first); clearInterval(t); };
  }, [load]);

  const close = async (c: Cb, how: 'done' | 'cancel') => {
    const outcome = window.prompt(how === 'done' ? `Called ${c.name}? Write what happened in a line (optional).` : `Why is the call to ${c.name} not needed? (optional)`);
    if (outcome === null) return;
    setBusy(c.id);
    try { await crm.post(`/api/v1/callbacks/${c.id}/${how}`, { outcome }); toast(how === 'done' ? tx("Done.") : tx("Taken off the list.")); await load(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  return (
    <section className="crm-card wa-cb">
      <div className="wa-cb-head">
        <div>
          <h2 className="crm-h">{tx("Call back")}</h2>
          <p className="crm-sub">{tx("People the team promised to phone, from the WhatsApp desk or Claude's replies. Late ones are flagged to the desk.")}</p>
        </div>
        <div className="crm-chips" role="tablist">
          {CB_FILTERS.map((f) => (
            <button key={f.key} type="button" role="tab" className="crm-chip" aria-selected={filter === f.key} onClick={() => setFilter(f.key)}>
              {tx(f.label)}{f.key !== 'done' && res?.counts[f.key as keyof CbRes['counts']] ? <span className="ld-chip-n">{res.counts[f.key as keyof CbRes['counts']]}</span> : null}
            </button>
          ))}
        </div>
      </div>
      {error && <ErrorBox message={error} onRetry={load} />}
      {!res ? <Skeleton h={240} /> : res.items.length === 0 ? (
        <Empty title={filter === 'open' ? tx("Nobody to call back") : tx("Nothing here")}><span className="crm-sub">{tx("When someone is told the team will call, they appear here until a call is made.")}</span></Empty>
      ) : (
        <ul className="wa-cb-list">
          {res.items.map((c) => (
            <li key={c.id} className={c.late ? 'is-late' : undefined}>
              <div className="wa-cb-main">
                <strong>{c.name || showPhone(c.phone)}</strong>
                <span className="crm-cell-sub">{showPhone(c.phone)}{c.assignedName ? ` · ${c.assignedName}` : ''}{c.createdBy ? tx(" · added by {a}", { a: c.createdBy }) : ''}</span>
                <span className="wa-cb-reason">{c.reason}</span>
                {c.status !== 'open' && c.outcome && <span className="crm-sub">Outcome: {c.outcome}{c.doneBy ? ` (${c.doneBy})` : ''}</span>}
              </div>
              <div className="wa-cb-when">
                {c.status === 'open'
                  ? <Pill tone={c.late ? 'bad' : 'warn'}>{c.late ? tx("Late, was due ") : tx("Due ")}{byWhen(c.dueAt).replace('by ', '')}</Pill>
                  : <Pill tone={c.status === 'done' ? 'ok' : 'neutral'}>{c.status === 'done' ? tx("Called") : tx("Dropped")} {c.doneAt ? when(c.doneAt) : ''}</Pill>}
              </div>
              <div className="wa-cb-acts">
                <a className="crm-btn is-sm" href={`tel:+${c.phone}`}><PhoneCall size={14} aria-hidden />{" "}{tx("Call")}</a>
                <button type="button" className="crm-btn is-secondary is-sm" onClick={() => onOpen(c.phone)}><MessageCircle size={14} aria-hidden />{" "}{tx("Chat")}</button>
                {c.status === 'open' && <>
                  <button type="button" className="crm-btn is-secondary is-sm" disabled={busy === c.id} onClick={() => void close(c, 'done')}><CheckCircle2 size={14} aria-hidden />{" "}{tx("Done")}</button>
                  <button type="button" className="nt-link" disabled={busy === c.id} onClick={() => void close(c, 'cancel')}>{tx("Not needed")}</button>
                </>}
              </div>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
