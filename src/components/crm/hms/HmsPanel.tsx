'use client';

import { useCallback, useEffect, useState } from 'react';
import { BedDouble, ChevronDown, ChevronRight, Eye, FileText, Send } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { friendlyError, Modal, Pill, type Tone } from '@/components/crm/ui';
import { t as tx, useLang } from '@/lib/i18n';

interface Doc { id: string; kind: 'prescription' | 'discharge_letter'; label: string; doctor?: string | null; date?: string | null; fileName?: string | null; source?: string | null }
interface Req { id: string; doctorName?: string | null; plannedDate?: string | null; reason: string; status: string; declineReason?: string | null; requestedBy: string; createdAt: string }
interface PanelRes {
  connected: boolean; state?: string | null; phone?: string;
  may?: { admission: boolean; documents: boolean; records: boolean };
  doctors?: { id: string; name?: string | null }[];
  visits?: { day: string; status?: string | null; doctor?: string | null; problem?: string | null }[];
  admissions?: { admittedAt: string; dischargedAt?: string | null; status?: string | null; doctor?: string | null; procedure?: string | null }[];
  requests?: Req[]; documents?: Doc[]; documentsError?: string | null; windowOpen?: boolean;
}

const day = (iso?: string | null) => iso ? new Date(iso.length === 10 ? `${iso}T00:00:00` : /[zZ]|[+-]\d\d:?\d\d$/.test(iso) ? iso : `${iso}Z`)
  .toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' }) : '';
const came = (s?: string | null) => /CHECK|ARRIV|SEEN|COMPLET|CONSULT|VISIT|BILL|DONE/i.test(s ?? '') && !/NO_?SHOW|MISS|CANCEL/i.test(s ?? '');
const REQ: Record<string, { label: string; tone: Tone }> = {
  pending: { label: 'Waiting for the 1HMS desk', tone: 'warn' }, admitted: { label: 'Admitted', tone: 'ok' },
  declined: { label: 'Not admitted', tone: 'bad' }, follow_up: { label: 'Follow up later', tone: 'info' }, failed: { label: 'Not sent', tone: 'bad' },
};

/**
 * The 1HMS panel on a lead or chat: visits and admissions brought in from 1HMS, admission requests, and the patient's
 * prescriptions and discharge letters with View and Send on WhatsApp. Shows only what the 1HMS admin allowed.
 */
export function HmsPanel({ phone, leadId, name, editable, toast, onChanged }: {
  phone: string; leadId?: string; name?: string; editable: boolean; toast: (m: string) => void; onChanged?: () => void;
}) {
  useLang();
  const [data, setData] = useState<PanelRes | null>(null);
  const [open, setOpen] = useState(false);
  const [sending, setSending] = useState<Doc | null>(null);
  const [asking, setAsking] = useState(false);
  const load = useCallback(() => {
    crm.get<PanelRes>(`/api/v1/hms-link/patient/${encodeURIComponent(phone)}`).then(setData).catch(() => setData(null));
  }, [phone]);
  useEffect(load, [load]);
  if (!data?.connected) return null;

  const docs = data.documents ?? [];
  const visits = data.visits ?? [];
  const admissions = data.admissions ?? [];
  const requests = data.requests ?? [];
  const summary = [
    visits.length ? tx('{n} OPD visits', { n: visits.length }) : null,
    admissions.length ? tx('{n} admissions', { n: admissions.length }) : null,
    docs.length ? tx('{n} documents', { n: docs.length }) : null,
  ].filter(Boolean).join(' · ') || tx('Nothing in 1HMS for this number yet');

  const view = async (d: Doc) => {
    try {
      const b = await crm.blob(`/api/v1/hms-link/documents/${encodeURIComponent(d.id)}`);
      const url = URL.createObjectURL(b);
      window.open(url, '_blank', 'noopener');
      setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch (e) { toast(friendlyError(e)); }
  };

  return (
    <section className="hp" aria-label="1HMS">
      <button type="button" className="hp-head" aria-expanded={open} onClick={() => setOpen(!open)}>
        {open ? <ChevronDown size={15} aria-hidden /> : <ChevronRight size={15} aria-hidden />}
        <strong>1HMS</strong>
        <span className="crm-cell-sub">{summary}</span>
        {data.state === 'paused' && <Pill tone="warn">{tx('Paused by 1HMS')}</Pill>}
      </button>
      {open && (
        <div className="hp-body">
          {data.may?.records && (
            <div className="hp-block">
              <p className="hp-label">{tx('Visits')}</p>
              {visits.length === 0 && admissions.length === 0 && <p className="crm-sub">{tx('No visits or admissions brought in yet.')}</p>}
              <ul className="hp-list">
                {admissions.map((a, i) => (
                  <li key={`a${i}`}><BedDouble size={14} aria-hidden /> <strong>{tx('Admitted')} {day(a.admittedAt)}</strong>
                    {a.dischargedAt ? ` · ${tx('discharged')} ${day(a.dischargedAt)}` : ''}{a.doctor ? ` · ${a.doctor}` : ''}{a.procedure ? ` · ${a.procedure}` : ''}</li>
                ))}
                {visits.slice(0, 6).map((v, i) => (
                  <li key={`v${i}`}><span className={`hp-dot${came(v.status) ? ' is-ok' : ''}`} aria-hidden /> OPD {day(v.day)} · {came(v.status) ? tx('came') : tx('booked')}{v.doctor ? ` · ${v.doctor}` : ''}</li>
                ))}
              </ul>
            </div>
          )}

          {data.may?.documents && (
            <div className="hp-block">
              <p className="hp-label">{tx('Documents')}</p>
              {data.documentsError && <p className="crm-sub">{data.documentsError}</p>}
              {!data.documentsError && docs.length === 0 && <p className="crm-sub">{tx('No prescriptions or signed discharge letters in 1HMS for this number.')}</p>}
              <ul className="hp-list">
                {docs.map((d) => (
                  <li key={d.id} className="hp-doc">
                    <FileText size={15} aria-hidden />
                    <span className="hp-doc-t"><strong>{tx(d.label)}</strong><span className="crm-cell-sub">{[day(d.date), d.doctor, d.source].filter(Boolean).join(' · ')}</span></span>
                    <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void view(d)}><Eye size={13} aria-hidden /> {tx('View')}</button>
                    {editable && <button type="button" className="crm-btn is-sm" onClick={() => setSending(d)}><Send size={13} aria-hidden /> {tx('Send on WhatsApp')}</button>}
                  </li>
                ))}
              </ul>
            </div>
          )}

          {data.may?.admission && (
            <div className="hp-block">
              <p className="hp-label">{tx('Admission')}</p>
              <ul className="hp-list">
                {requests.map((r) => {
                  const s = REQ[r.status] ?? REQ.pending;
                  return <li key={r.id}><Pill tone={s.tone}>{tx(s.label)}</Pill> {r.reason}{r.plannedDate ? ` · ${day(r.plannedDate)}` : ''}{r.declineReason ? ` · ${r.declineReason}` : ''} <span className="crm-cell-sub">· {r.requestedBy}</span></li>;
                })}
              </ul>
              {editable && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setAsking(true)}><BedDouble size={13} aria-hidden /> {tx('Request admission')}</button>}
            </div>
          )}
        </div>
      )}
      {sending && <SendModal doc={sending} phone={phone} name={name} windowOpen={!!data.windowOpen} onClose={() => setSending(null)}
        onSent={(via) => { setSending(null); toast(via === 'template' ? tx('Sent with the share template (their chat was closed).') : tx('Sent on WhatsApp.')); onChanged?.(); }} />}
      {asking && <AdmissionModal leadId={leadId} phone={phone} name={name} doctors={data.doctors ?? []} onClose={() => setAsking(false)}
        onDone={() => { setAsking(false); toast(tx('Admission requested. The 1HMS desk confirms the date and bed.')); load(); onChanged?.(); }} />}
    </section>
  );
}

function SendModal({ doc, phone, name, windowOpen, onClose, onSent }: {
  doc: Doc; phone: string; name?: string; windowOpen: boolean; onClose: () => void; onSent: (via: string) => void;
}) {
  useLang();
  const [other, setOther] = useState(false);
  const [to, setTo] = useState('');
  const [checked, setChecked] = useState(false);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const send = async () => {
    setBusy(true); setErr(null);
    try {
      const r = await crm.post<{ via: string }>('/api/v1/hms-link/documents/send', { phone, documentId: doc.id, to: other ? to : null, checked: other && checked, patientName: name });
      onSent(r.via);
    } catch (e) { setErr(friendlyError(e)); setBusy(false); }
  };
  const ok = !other || (to.replace(/\D/g, '').length >= 10 && checked);
  return (
    <Modal title={tx('Send the {d} on WhatsApp?', { d: tx(doc.label).toLowerCase() })} onClose={onClose}
      actions={<>
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>{tx('Cancel')}</button>
        <button type="button" className="crm-btn" disabled={busy || !ok} onClick={() => void send()}>{busy ? tx('Sending…') : tx('Send')}</button>
      </>}>
      <p style={{ margin: 0 }}>{tx('To the patient’s number in 1HMS')}: <strong>+{phone}</strong></p>
      <p className="crm-sub" style={{ margin: 0 }}>{windowOpen ? tx('Their chat is open, so it goes as a PDF.') : tx('Their chat is closed, so it goes with the share template, headed by the doctor’s name.')}</p>
      <label className="hl-check"><input type="checkbox" checked={other} onChange={(e) => setOther(e.target.checked)} /> {tx('Send to another number (family)')}</label>
      {other && (
        <>
          <label className="crm-field">{tx('Number')}<input className="crm-input" inputMode="tel" value={to} onChange={(e) => setTo(e.target.value)} placeholder="98765 43210" /></label>
          <label className="hl-check"><input type="checkbox" checked={checked} onChange={(e) => setChecked(e.target.checked)} /> {tx('I checked this is the patient’s or their family’s number')}</label>
        </>
      )}
      {err && <p className="crm-error" role="alert" style={{ margin: 0 }}>{err}</p>}
    </Modal>
  );
}

function AdmissionModal({ leadId, phone, name, doctors, onClose, onDone }: {
  leadId?: string; phone: string; name?: string; doctors: { id: string; name?: string | null }[]; onClose: () => void; onDone: () => void;
}) {
  useLang();
  const [doctorId, setDoctorId] = useState(doctors.length === 1 ? doctors[0].id : '');
  const [date, setDate] = useState('');
  const [reason, setReason] = useState('');
  const [notes, setNotes] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const today = new Date().toISOString().slice(0, 10);
  const save = async () => {
    setBusy(true); setErr(null);
    try { await crm.post('/api/v1/hms-link/admission-requests', { leadId, phone, name, doctorId: doctorId || null, plannedDate: date || null, reason, notes: notes || null }); onDone(); }
    catch (e) { setErr(friendlyError(e)); setBusy(false); }
  };
  return (
    <Modal title={tx('Request admission in 1HMS')} onClose={onClose}
      actions={<>
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>{tx('Cancel')}</button>
        <button type="button" className="crm-btn" disabled={busy || !reason.trim() || (doctors.length > 1 && !doctorId)} onClick={() => void save()}>{busy ? tx('Sending…') : tx('Send request')}</button>
      </>}>
      <p className="crm-sub" style={{ margin: 0 }}>{tx('{n} · the 1HMS desk confirms the date and bed, and the answer shows here.', { n: name ?? `+${phone}` })}</p>
      {doctors.length > 1 && (
        <label className="crm-field">{tx('Doctor')}
          <select className="crm-select" value={doctorId} onChange={(e) => setDoctorId(e.target.value)}>
            <option value="">{tx('Choose')}</option>
            {doctors.map((d) => <option key={d.id} value={d.id}>{d.name ?? d.id}</option>)}
          </select>
        </label>
      )}
      <label className="crm-field">{tx('Planned date (optional)')}<input className="crm-input" type="date" min={today} value={date} onChange={(e) => setDate(e.target.value)} /></label>
      <label className="crm-field">{tx('Reason')}<input className="crm-input" maxLength={200} value={reason} onChange={(e) => setReason(e.target.value)} placeholder={tx('e.g. Kidney stone operation')} /></label>
      <label className="crm-field">{tx('Notes for the desk (optional)')}<textarea className="crm-textarea" maxLength={500} value={notes} onChange={(e) => setNotes(e.target.value)} /></label>
      {err && <p className="crm-error" role="alert" style={{ margin: 0 }}>{err}</p>}
    </Modal>
  );
}
