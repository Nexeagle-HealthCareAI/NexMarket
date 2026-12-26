'use client';

import { useCallback, useEffect, useState } from 'react';
import { CalendarCheck, CalendarClock, RefreshCw, Search, X } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { friendlyError, Modal, Pill, Skeleton, type Tone } from '@/components/crm/ui';
import { practice } from '@/lib/crm/access';

import { t as tx, useLang } from '@/lib/i18n';
export interface HmsSetup {
  ready: boolean; apiUrl: string; hasKey: boolean; keyUnreadable: boolean;
  doctorId?: string | null; doctorName?: string | null; hospitalName?: string | null; isAdmin: boolean;
}
export interface HmsBooking {
  id: string; leadId?: string | null; phone: string; name: string; age?: number | null; sex?: string | null;
  doctorId: string; doctorName?: string | null; date: string; time?: string | null; reason?: string | null; language?: string | null;
  appointmentId?: string | null; patientId?: string | null; status: 'requested' | 'cancelled' | 'failed'; hmsStatus?: string | null; error?: string | null;
  bookedByName?: string | null; createdAt: string;
}
interface HmsDoctor { doctorId: string; name: string; qualification?: string | null; department?: string | null; hospital?: string | null; city?: string | null }
interface Avail { available: boolean | null; reason?: string | null; shifts: { name?: string | null; start?: string | null; end?: string | null }[] }

const REASONS = ['OPD consultation', 'Kidney stone', 'Prostate', 'Urine problem', 'Follow-up visit'];
const LANGS: [string, string][] = [['hinglish', 'Hinglish'], ['hi', 'Hindi'], ['en', 'English']];

const isoDay = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
const addDays = (n: number) => { const d = new Date(); d.setDate(d.getDate() + n); return isoDay(d); };
const nice = (day: string) => new Date(`${day}T00:00:00`).toLocaleDateString('en-IN', { weekday: 'short', day: 'numeric', month: 'short' });
const niceTime = (t?: string | null) => {
  if (!t) return '';
  const [h, m] = t.split(':').map(Number);
  return `${((h + 11) % 12) + 1}:${String(m).padStart(2, '0')} ${h < 12 ? 'am' : 'pm'}`;
};

function stateOf(b: HmsBooking): { label: string; tone: Tone } {
  if (b.status === 'failed') return { label: 'Not booked', tone: 'bad' };
  if (b.status === 'cancelled') return { label: 'Cancelled', tone: 'neutral' };
  const s = (b.hmsStatus ?? '').toUpperCase();
  if (s.includes('CHECK') || s.includes('ARRIV')) return { label: 'Came in', tone: 'ok' };
  if (s.includes('COMPLETE') || s.includes('SEEN') || s.includes('DONE')) return { label: 'Seen', tone: 'ok' };
  if (s && s !== 'PRE_APPOINTMENT') return { label: 'Confirmed', tone: 'info' };
  return { label: 'Requested', tone: 'warn' };
}

/** The lead's 1HMS bookings, shown on the lead (a line per booking). */
export function HmsBookings({ leadId, ping, editable, onChanged, toast }: {
  leadId: string; ping: number; editable: boolean; onChanged: () => void; toast: (m: string) => void;
}) {
  useLang();
  const [rows, setRows] = useState<HmsBooking[] | null>(null);
  const [moving, setMoving] = useState<HmsBooking | null>(null);
  const load = useCallback(() => {
    crm.get<HmsBooking[]>(`/api/v1/hms/bookings?leadId=${leadId}&all=true`).then(setRows).catch(() => setRows([]));
  }, [leadId]);
  useEffect(load, [load, ping]);
  if (!rows || rows.length === 0) return null;

  const cancel = async (b: HmsBooking) => {
    const reason = window.prompt(`Cancel ${b.name}'s 1HMS appointment on ${nice(b.date)}? Reason (optional):`, '');
    if (reason === null) return;
    try { await crm.post(`/api/v1/hms/bookings/${b.id}/cancel`, { reason }); toast(tx("Cancelled in 1HMS.")); load(); onChanged(); }
    catch (e) { toast(friendlyError(e)); }
  };
  const refresh = async (b: HmsBooking) => {
    try { await crm.post(`/api/v1/hms/bookings/${b.id}/refresh`); load(); }
    catch (e) { toast(friendlyError(e)); }
  };

  return (
    <div className="ld-hms" style={{ display: 'grid', gap: 6, padding: '8px 16px', borderBottom: '1px solid var(--border)' }}>
      {rows.slice(0, 4).map((b) => {
        const st = stateOf(b);
        const live = b.status === 'requested' && b.date >= isoDay(new Date());
        return (
          <div key={b.id} style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap', fontSize: 13 }}>
            <CalendarCheck size={15} aria-hidden />
            <strong>1HMS · {nice(b.date)}{b.time ? `, ${niceTime(b.time)}` : ''}</strong>
            <Pill tone={st.tone}>{tx(st.label)}</Pill>
            <span className="crm-cell-sub">{b.reason ?? tx("OPD consultation")}{b.bookedByName ? ` · by ${b.bookedByName}` : ''}{b.status === 'failed' && b.error ? ` · ${b.error}` : ''}</span>
            {live && editable && (
              <span style={{ marginLeft: 'auto', display: 'flex', gap: 6 }}>
                <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void refresh(b)} title={tx("Check its state in 1HMS")}><RefreshCw size={13} aria-hidden /></button>
                <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setMoving(b)}><CalendarClock size={13} aria-hidden />{" "}{tx("Move")}</button>
                <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void cancel(b)}><X size={13} aria-hidden />{" "}{tx("Cancel")}</button>
              </span>
            )}
          </div>
        );
      })}
      {moving && <MoveModal b={moving} onClose={() => setMoving(null)} onDone={() => { setMoving(null); toast(tx("Moved in 1HMS.")); load(); onChanged(); }} />}
    </div>
  );
}

function MoveModal({ b, onClose, onDone }: { b: HmsBooking; onClose: () => void; onDone: () => void }) {
  useLang();
  const [date, setDate] = useState(b.date);
  const [time, setTime] = useState(b.time ?? '');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const save = async () => {
    setBusy(true); setErr(null);
    try { await crm.post(`/api/v1/hms/bookings/${b.id}/move`, { date, time: time || null }); onDone(); }
    catch (e) { setErr(friendlyError(e)); setBusy(false); }
  };
  return (
    <Modal title={tx("Move {a}'s appointment", { a: b.name })} onClose={onClose}
      actions={<>
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>{tx("Close")}</button>
        <button type="button" className="crm-btn" disabled={busy || !date || (date === b.date && (time || null) === (b.time ?? null))} onClick={() => void save()}>{tx("Move in 1HMS")}</button>
      </>}>
      <div style={{ display: 'flex', gap: 10, flexWrap: 'wrap' }}>
        <label className="crm-field">{tx("New day")}<input className="crm-input" type="date" value={date} min={addDays(0)} max={addDays(60)} onChange={(e) => setDate(e.target.value)} /></label>
        <label className="crm-field">Time (optional)<input className="crm-input" type="time" value={time} onChange={(e) => setTime(e.target.value)} /></label>
      </div>
      {err && <p className="crm-error" role="alert" style={{ margin: 0 }}>{err}</p>}
    </Modal>
  );
}

/** Books an OPD appointment for the lead in 1HMS. Shows the 1HMS setup first when it isn't connected yet (admins only). */
export function HmsBookModal({ lead, onClose, onBooked }: {
  lead: { id: string; name: string; phone: string; department?: string | null };
  onClose: () => void; onBooked: (b: HmsBooking) => void;
}) {
  useLang();
  const [setup, setSetup] = useState<HmsSetup | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [editingSetup, setEditingSetup] = useState(false);

  useEffect(() => {
    crm.get<HmsSetup>('/api/v1/hms/setup').then(setSetup).catch((e) => setErr(friendlyError(e)));
  }, []);

  if (!setup) {
    return (
      <Modal title={tx("Book in 1HMS")} onClose={onClose}>
        {err ? <p className="crm-error" role="alert">{err}</p> : <Skeleton h={120} />}
      </Modal>
    );
  }
  if (!setup.ready || editingSetup) {
    if (!setup.isAdmin) {
      return (
        <Modal title={tx("Book in 1HMS")} onClose={onClose} actions={<button type="button" className="crm-btn" onClick={onClose}>{tx("OK")}</button>}>
          <p className="crm-sub" style={{ margin: 0 }}>{tx("1HMS isn't connected yet. Ask an admin to open this once and pick the doctor to book for.")}</p>
        </Modal>
      );
    }
    return <HmsSetupModal setup={setup} onClose={setup.ready ? () => setEditingSetup(false) : onClose} onSaved={(s) => { setSetup(s); setEditingSetup(false); }} />;
  }
  return <BookForm lead={lead} setup={setup} onClose={onClose} onBooked={onBooked} onSetup={() => setEditingSetup(true)} />;
}

function BookForm({ lead, setup, onClose, onBooked, onSetup }: {
  lead: { id: string; name: string; phone: string; department?: string | null }; setup: HmsSetup;
  onClose: () => void; onBooked: (b: HmsBooking) => void; onSetup: () => void;
}) {
  useLang();
  const [name, setName] = useState(lead.name.startsWith('+') ? '' : lead.name);
  const [age, setAge] = useState('');
  const [sex, setSex] = useState('');
  const [city, setCity] = useState('');
  const [date, setDate] = useState(() => (new Date().getHours() >= 14 ? addDays(1) : addDays(0)));
  const [time, setTime] = useState('');
  const [reason, setReason] = useState('OPD consultation');
  const [language, setLanguage] = useState('hinglish');
  const [avail, setAvail] = useState<Avail | null>(null);
  const [availErr, setAvailErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const [confirm, setConfirm] = useState<string | null>(null);

  useEffect(() => {
    if (!date) return;
    let live = true;
    setAvail(null); setAvailErr(null);
    crm.get<Avail>(`/api/v1/hms/availability?date=${date}`)
      .then((a) => { if (live) setAvail(a); })
      .catch((e) => { if (live) setAvailErr(friendlyError(e)); });
    return () => { live = false; };
  }, [date]);

  const book = async (force: boolean) => {
    setBusy(true); setErr(null);
    try {
      const b = await crm.post<HmsBooking>('/api/v1/hms/bookings', {
        leadId: lead.id, name: name.trim(), age: age ? Number(age) : null, sex: sex || null, city: city.trim() || null,
        date, time: time || null, reason: reason.trim() || null, language, force,
      });
      onBooked(b);
    } catch (e) {
      const msg = friendlyError(e);
      if (e instanceof Error && /→ 409/.test(e.message)) setConfirm(msg);
      else setErr(msg);
      setBusy(false);
    }
  };

  const shifts = avail?.shifts?.filter((s) => s.start) ?? [];
  return (
    <Modal title={tx("Book in 1HMS")} onClose={onClose} wide
      actions={<>
        {setup.isAdmin && <button type="button" className="crm-btn is-secondary" style={{ marginRight: 'auto' }} onClick={onSetup}>{tx("1HMS setup")}</button>}
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>{tx("Cancel")}</button>
        {confirm
          ? <button type="button" className="crm-btn" disabled={busy} onClick={() => void book(true)}>{tx("Book anyway")}</button>
          : <button type="button" className="crm-btn" disabled={busy || name.trim().length < 2 || !date} onClick={() => void book(false)}><CalendarCheck size={15} aria-hidden />{" "}{tx("Book appointment")}</button>}
      </>}>
      <p className="crm-sub" style={{ margin: 0 }}>
        With {setup.doctorName ?? tx("the doctor in setup")}. 1HMS keeps it as a request, sends {lead.name.startsWith('+') ? tx("the patient") : name.split(' ')[0] || tx("the patient")} its confirmation on SMS and WhatsApp, and the front desk confirms the slot.
      </p>
      <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(150px, 1fr))', gap: 10 }}>
        <label className="crm-field" style={{ gridColumn: 'span 2' }}>Patient&apos;s name (as in 1HMS)
          <input className="crm-input" value={name} onChange={(e) => setName(e.target.value)} maxLength={80} autoFocus />
        </label>
        <label className="crm-field">{tx("Mobile")}<input className="crm-input" value={`+${lead.phone}`} readOnly /></label>
        <label className="crm-field">{tx("Age")}<input className="crm-input" inputMode="numeric" value={age} onChange={(e) => setAge(e.target.value.replace(/\D/g, '').slice(0, 3))} placeholder={tx("Years")} /></label>
        <label className="crm-field">{tx("Sex")}
          <select className="crm-select" value={sex} onChange={(e) => setSex(e.target.value)}>
            <option value="">{tx("Not noted")}</option><option value="M">{tx("Male")}</option><option value="F">{tx("Female")}</option><option value="O">{tx("Other")}</option>
          </select>
        </label>
        <label className="crm-field">{tx("Town or village")}<input className="crm-input" value={city} onChange={(e) => setCity(e.target.value)} maxLength={60} placeholder={tx("e.g. Purnia")} /></label>
        <label className="crm-field">{tx("Day")}<input className="crm-input" type="date" value={date} min={addDays(0)} max={addDays(60)} onChange={(e) => { setDate(e.target.value); setConfirm(null); }} /></label>
        <label className="crm-field">Time (optional)<input className="crm-input" type="time" value={time} onChange={(e) => { setTime(e.target.value); setConfirm(null); }} /></label>
        <label className="crm-field">{tx("Messages in")}
          <select className="crm-select" value={language} onChange={(e) => setLanguage(e.target.value)}>
            {LANGS.map(([k, v]) => <option key={k} value={k}>{v}</option>)}
          </select>
        </label>
      </div>
      <div className="crm-sub" style={{ margin: 0 }} aria-live="polite">
        {availErr ? tx("Couldn't check the OPD days: {a}", { a: availErr })
          : !avail ? tx("Checking the OPD on that day…")
            : avail.available === false ? <span style={{ color: 'var(--bad)' }}>{tx("Not sitting on {a}. Pick another day.", { a: nice(date) + (avail.reason ? ` (${avail.reason})` : '') })}</span>
              : <>{tx("OPD on ")}{nice(date)}{shifts.length ? `: ${shifts.map((s) => `${niceTime(s.start)}–${niceTime(s.end)}`).join(', ')}` : ''}</>}
      </div>
      <div>
        <div className="crm-chips">
          {REASONS.map((r) => <button key={r} type="button" className="crm-chip" aria-pressed={reason === r} onClick={() => setReason(r)}>{r}</button>)}
        </div>
        <label className="crm-field">Reason for the visit (plain words, no medicines or tests)
          <input className="crm-input" value={reason} onChange={(e) => setReason(e.target.value)} maxLength={300} />
        </label>
      </div>
      {confirm && <p className="crm-error" role="alert" style={{ margin: 0 }}>{confirm}</p>}
      {err && <p className="crm-error" role="alert" style={{ margin: 0 }}>{err}</p>}
    </Modal>
  );
}

function HmsSetupModal({ setup, onClose, onSaved }: { setup: HmsSetup; onClose: () => void; onSaved: (s: HmsSetup) => void }) {
  useLang();
  const [apiUrl, setApiUrl] = useState(setup.apiUrl);
  const [key, setKey] = useState('');
  const [clearKey, setClearKey] = useState(false);
  const [q, setQ] = useState(() => practice().doctor.split(' ').pop() ?? '');
  const [docs, setDocs] = useState<HmsDoctor[] | null>(null);
  const [docErr, setDocErr] = useState<string | null>(null);
  const [pick, setPick] = useState<{ id: string; name: string } | null>(setup.doctorId ? { id: setup.doctorId, name: setup.doctorName ?? '' } : null);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);

  const find = useCallback(async () => {
    setDocs(null); setDocErr(null);
    try { setDocs(await crm.get<HmsDoctor[]>(`/api/v1/hms/doctors?q=${encodeURIComponent(q.trim())}&apiUrl=${encodeURIComponent(apiUrl.trim())}`)); }
    catch (e) { setDocErr(friendlyError(e)); setDocs([]); }
  }, [q, apiUrl]);
  useEffect(() => { void find(); }, []); // eslint-disable-line react-hooks/exhaustive-deps

  const save = async () => {
    if (!pick) return;
    setBusy(true); setErr(null);
    try {
      const s = await crm.put<HmsSetup>('/api/v1/hms/setup', {
        apiUrl: apiUrl.trim(), doctorId: pick.id, doctorName: pick.name,
        apiKey: clearKey ? '' : key.trim() ? key.trim() : undefined,
      });
      onSaved(s);
    } catch (e) { setErr(friendlyError(e)); setBusy(false); }
  };

  return (
    <Modal title={tx("Connect 1HMS")} onClose={onClose} wide
      actions={<>
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>{tx("Cancel")}</button>
        <button type="button" className="crm-btn" disabled={busy || !pick} onClick={() => void save()}>{tx("Save")}</button>
      </>}>
      <p className="crm-sub" style={{ margin: 0 }}>{tx("NexMarket books through the 1HMS public booking API, the one Doctor Dekho uses. Pick the doctor appointments go to.")}</p>
      <label className="crm-field">{tx("1HMS API address")}
        <input className="crm-input" value={apiUrl} onChange={(e) => setApiUrl(e.target.value)} placeholder="https://1hms-api.nexeagle.com" />
      </label>
      <label className="crm-field">API key (optional, from 1HMS)
        <input className="crm-input" type="password" autoComplete="off" value={key} onChange={(e) => { setKey(e.target.value); setClearKey(false); }}
          placeholder={setup.hasKey ? (setup.keyUnreadable ? 'Saved key can\'t be read; paste it again' : tx("Saved. Paste a new one to change it")) : tx("Leave empty if 1HMS doesn't ask for one")} />
      </label>
      {setup.hasKey && <label style={{ display: 'flex', gap: 6, alignItems: 'center', fontSize: 13 }}><input type="checkbox" checked={clearKey} onChange={(e) => setClearKey(e.target.checked)} />{" "}{tx("Remove the saved key")}</label>}
      <div style={{ display: 'flex', gap: 8, alignItems: 'end' }}>
        <label className="crm-field" style={{ flex: 1 }}>{tx("Find the doctor in 1HMS")}
          <input className="crm-input" value={q} onChange={(e) => setQ(e.target.value)} onKeyDown={(e) => { if (e.key === 'Enter') void find(); }} />
        </label>
        <button type="button" className="crm-btn is-secondary" onClick={() => void find()}><Search size={15} aria-hidden />{" "}{tx("Find")}</button>
      </div>
      {docErr && <p className="crm-error" role="alert" style={{ margin: 0 }}>{docErr}</p>}
      {!docs ? <Skeleton h={60} /> : docs.length === 0 && !docErr
        ? <p className="crm-sub" style={{ margin: 0 }}>{tx("No doctor by that name is listed publicly in 1HMS. List him there first (doctor profile, public listing on), then search again.")}</p>
        : (
          <div role="radiogroup" aria-label={tx("Doctor")} style={{ display: 'grid', gap: 6, maxHeight: 260, overflow: 'auto' }}>
            {docs.map((d) => (
              <label key={d.doctorId} className="crm-card" style={{ display: 'flex', gap: 10, alignItems: 'center', padding: '8px 10px', cursor: 'pointer' }}>
                <input type="radio" name="hms-doc" checked={pick?.id === d.doctorId} onChange={() => setPick({ id: d.doctorId, name: d.name })} />
                <span><strong>{d.name}</strong><span className="crm-cell-sub" style={{ display: 'block' }}>{[d.qualification, d.department, d.hospital, d.city].filter(Boolean).join(' · ')}</span></span>
              </label>
            ))}
          </div>
        )}
      {pick && <p className="crm-sub" style={{ margin: 0 }}>Booking for: <strong>{pick.name}</strong></p>}
      {err && <p className="crm-error" role="alert" style={{ margin: 0 }}>{err}</p>}
    </Modal>
  );
}
