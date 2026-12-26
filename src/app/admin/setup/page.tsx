'use client';

import { useEffect, useState } from 'react';
import Link from 'next/link';
import { Check } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, friendlyError, PageHead, Skeleton, useLoader, useToast } from '@/components/crm/ui';
import { LANGS, setLang, useT } from '@/lib/i18n';

interface Step { key: string; name: string; what: string; done: boolean; skipped: boolean; note: string }
interface Practice { doctorName: string; doctorShort: string; doctorTitle: string; hospitalName: string; hospitalShort: string; city: string; address: string; assistantName: string }
interface SetupRes { steps: Step[]; done: number; total: number; finished: boolean; canEdit: boolean; software?: string | null; practice: Practice }
interface Doctor { id: string; name: string; qualification?: string | null; opdDays?: string | null; opdTimings?: string | null }

const DAYS = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];
const SOFTWARE = [
  { key: '1hms', name: '1HMS', how: 'NexEagle’s own; bookings go straight in' },
  { key: 'mocdoc', name: 'MocDoc', how: 'Live, with keys from MocDoc support' },
  { key: 'insta', name: 'Insta (Practo)', how: 'Upload the day’s appointment list' },
  { key: 'none', name: 'None or other', how: 'Mark who came by hand' },
];

/**
 * Settings › Set up: the wizard a new clinic sees after signing up. Six steps, each worked out from what is really set;
 * any step can be skipped and finished later from Today.
 */
export default function SetupPage() {
  const { t, lang } = useT();
  const [toast, showToast] = useToast();
  const { data, error, loading, reload, setData } = useLoader(() => crm.get<SetupRes>('/api/v1/setup'), []);
  const [at, setAt] = useState<string | null>(null);
  const step = at ?? data?.steps.find((s) => !s.done && !s.skipped)?.key ?? 'clinic';
  const idx = data ? data.steps.findIndex((s) => s.key === step) : 0;

  const next = () => { if (data) setAt(data.steps[Math.min(idx + 1, data.steps.length - 1)].key); };
  const skip = async () => {
    try { setData(await crm.post<SetupRes>('/api/v1/setup/skip', { step, skip: true })); next(); }
    catch (e) { showToast(friendlyError(e)); }
  };

  return (
    <main className="crm-page su-page">
      {toast}
      <PageHead title={t('Set up your clinic')} sub={t('Six short steps. Skip any step and come back to it from Today; nothing is sent to patients until you switch it on.')}>
        <label className="su-lang">{t('Language')}
          <select className="crm-select" value={lang} onChange={(e) => { const l = e.target.value as 'en' | 'hi' | 'bn'; setLang(l); void crm.put('/api/v1/me/language', { language: l }).catch(() => undefined); }}>
            {LANGS.map((l) => <option key={l.key} value={l.key}>{l.label}</option>)}
          </select>
        </label>
      </PageHead>
      {error && <ErrorBox message={error} onRetry={reload} />}
      {loading && !data && <Skeleton h={420} />}
      {data && (
        <div className="su-wrap">
          <nav className="su-steps" aria-label={t('Steps')}>
            {data.steps.map((s, i) => (
              <button key={s.key} type="button" className={`su-step${s.key === step ? ' is-on' : ''}`} aria-current={s.key === step ? 'step' : undefined} onClick={() => setAt(s.key)}>
                <span className={`su-dot${s.done ? ' is-done' : s.key === step ? ' is-now' : ''}`}>{s.done ? <Check size={14} aria-hidden /> : i + 1}</span>
                <span className="su-step-text"><strong>{t(s.name)}</strong><small>{s.done ? t(s.note) : s.skipped ? t('Skipped for now') : t(s.what)}</small></span>
              </button>
            ))}
            <p className="crm-sub su-count">{t('{done} of {total} done', { done: data.done, total: data.total })}</p>
          </nav>

          <section className="crm-card su-body" aria-labelledby="su-h">
            <span className="su-kicker">{t('STEP {n} OF {total}', { n: idx + 1, total: data.total })}</span>
            <h2 id="su-h" className="crm-h2">{t(data.steps[idx].name)}</h2>
            {step === 'clinic' && <ClinicStep practice={data.practice} canEdit={data.canEdit} onSaved={() => { void reload(); next(); }} toast={showToast} />}
            {step === 'doctors' && <DoctorsStep onChanged={() => void reload()} toast={showToast} />}
            {step === 'whatsapp' && (
              <div className="su-link-step">
                <p>{data.steps[idx].done ? t('Your WhatsApp number is connected.') : t('Connect the hospital’s WhatsApp Business number, so reminders, replies and Memo work. You need the number and a Meta Business account.')}</p>
                <Link className="crm-btn" href="/admin/whatsapp?tab=setup">{data.steps[idx].done ? t('Open WhatsApp settings') : t('Connect WhatsApp')}</Link>
              </div>
            )}
            {step === 'software' && (
              <div className="su-soft">
                <p>{t('Which software does your front desk book patients in?')}</p>
                <div className="su-soft-grid">
                  {SOFTWARE.map((s) => (
                    <button key={s.key} type="button" aria-pressed={data.software === s.key} className={`su-soft-card${data.software === s.key ? ' is-on' : ''}`} disabled={!data.canEdit}
                      onClick={async () => { try { setData(await crm.put<SetupRes>('/api/v1/setup/software', { choice: s.key })); } catch (e) { showToast(friendlyError(e)); } }}>
                      <strong>{s.name}</strong><small>{t(s.how)}</small>
                    </button>
                  ))}
                </div>
                {(data.software === 'mocdoc' || data.software === 'insta') && <Link className="crm-btn is-secondary" href="/admin/software">{data.software === 'mocdoc' ? t('Paste MocDoc’s keys') : t('Upload an Insta list')}</Link>}
              </div>
            )}
            {step === 'team' && (
              <div className="su-link-step">
                <p>{t('Add the people who will use NexMarket: front desk, marketing, field agents. Each gets their own sign-in and only the screens their role needs.')}</p>
                <Link className="crm-btn" href="/admin/users">{t('Open Users & roles')}</Link>
              </div>
            )}
            {step === 'security' && (
              <div className="su-link-step">
                <p>{t('Every admin signs in with a 6-digit code from an authenticator app as well as the password, so a stolen password alone can’t open patients’ data.')}</p>
                <Link className="crm-btn" href="/admin/security">{t('Set up my sign-in code')}</Link>
              </div>
            )}

            <div className="su-foot">
              <button type="button" className="crm-btn is-secondary" disabled={idx === 0} onClick={() => setAt(data.steps[Math.max(0, idx - 1)].key)}>{t('Back')}</button>
              <span className="su-foot-right">
                {!data.steps[idx].done && data.canEdit && <button type="button" className="crm-btn is-ghost" onClick={() => void skip()}>{t('Skip for now')}</button>}
                {idx < data.total - 1
                  ? <button type="button" className="crm-btn" onClick={next}>{t('Next')}</button>
                  : <Link className="crm-btn" href="/admin/today">{t('Go to Today')}</Link>}
              </span>
            </div>
          </section>
        </div>
      )}
    </main>
  );
}

function ClinicStep({ practice, canEdit, onSaved, toast }: { practice: Practice; canEdit: boolean; onSaved: () => void; toast: (m: string) => void }) {
  const { t } = useT();
  const [p, setP] = useState<Practice>(practice);
  const [busy, setBusy] = useState(false);
  useEffect(() => { const id = setTimeout(() => setP(practice), 0); return () => clearTimeout(id); }, [practice]);
  const field = (k: keyof Practice, label: string, hint?: string) => (
    <label className="crm-label">{t(label)}
      <input className="crm-input" value={p[k] ?? ''} disabled={!canEdit} onChange={(e) => setP({ ...p, [k]: e.target.value })} />
      {hint && <small className="crm-sub">{t(hint)}</small>}
    </label>
  );
  const save = async () => {
    setBusy(true);
    try { await crm.put('/api/v1/practice', p); toast(t('Saved.')); onSaved(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <div className="su-form">
      <p className="crm-sub">{t('Patients see these names in messages, on the website and in Memo’s replies.')}</p>
      <div className="su-grid">
        {field('hospitalName', 'Clinic or hospital name')}
        {field('hospitalShort', 'Short name', 'Used where space is tight')}
        {field('city', 'Town or city')}
        {field('address', 'Address patients come to')}
        {field('doctorName', 'Main doctor’s name')}
        {field('doctorTitle', 'Their qualification', 'For example MCh Urology')}
        {field('assistantName', 'Name of the WhatsApp assistant', 'Memo, or a name you choose')}
      </div>
      {canEdit && <button type="button" className="crm-btn" disabled={busy} onClick={() => void save()}>{t('Save and continue')}</button>}
    </div>
  );
}

function DoctorsStep({ onChanged, toast }: { onChanged: () => void; toast: (m: string) => void }) {
  const { t } = useT();
  const { data, reload } = useLoader(() => crm.get<Doctor[]>('/api/v1/doctors'), []);
  const [name, setName] = useState('');
  const [qual, setQual] = useState('');
  const [days, setDays] = useState<string[]>(['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat']);
  const [hours, setHours] = useState('10 am – 4 pm');
  const [busy, setBusy] = useState(false);
  const add = async () => {
    if (!name.trim()) { toast(t('Type the doctor’s name.')); return; }
    setBusy(true);
    try {
      await crm.post('/api/v1/doctors', { name: name.trim(), qualification: qual.trim() || null, opdDays: DAYS.filter((d) => days.includes(d)).join(', '), opdTimings: hours.trim() || null, isActive: true });
      setName(''); setQual(''); toast(t('Doctor added.')); await reload(); onChanged();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <div className="su-form">
      <p className="crm-sub">{t('Who patients can book, and when. Memo and the booking chat use these days and hours.')}</p>
      {(data ?? []).length > 0 && (
        <ul className="su-doctors">
          {(data ?? []).map((d) => <li key={d.id}><strong>{d.name}</strong><span className="crm-sub">{[d.qualification, d.opdDays, d.opdTimings].filter(Boolean).join(' · ')}</span></li>)}
        </ul>
      )}
      <div className="su-grid">
        <label className="crm-label">{t('Doctor’s name')}<input className="crm-input" value={name} onChange={(e) => setName(e.target.value)} /></label>
        <label className="crm-label">{t('Speciality or qualification')}<input className="crm-input" value={qual} onChange={(e) => setQual(e.target.value)} /></label>
        <label className="crm-label">{t('OPD hours')}<input className="crm-input" value={hours} onChange={(e) => setHours(e.target.value)} /></label>
      </div>
      <div className="su-days" role="group" aria-label={t('OPD days')}>
        {DAYS.map((d) => (
          <button key={d} type="button" aria-pressed={days.includes(d)} className={`su-day${days.includes(d) ? ' is-on' : ''}`} onClick={() => setDays(days.includes(d) ? days.filter((x) => x !== d) : [...days, d])}>{t(d)}</button>
        ))}
      </div>
      <button type="button" className="crm-btn is-secondary" disabled={busy} onClick={() => void add()}>{t('+ Add this doctor')}</button>
      <p className="crm-sub">{t('More doctors, departments and changes later: Settings › Departments & doctors.')}</p>
    </div>
  );
}
