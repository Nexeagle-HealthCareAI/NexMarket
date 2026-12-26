'use client';

import { useState } from 'react';
import { Check } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, friendlyError, Modal, PageHead, Skeleton, useCopy, useLoader, useToast } from '@/components/crm/ui';
import { useT } from '@/lib/i18n';

interface BreachCase {
  id: string; title: string; foundAt: string; what?: string | null; dataInvolved?: string | null; peopleAffected?: number | null; likelyHarm?: string | null;
  where?: string | null; cause?: string | null; measures?: string | null; responsible?: string | null; prevention?: string | null; peopleToldHow?: string | null; lessons?: string | null;
  containedAt?: string | null; boardFirstAt?: string | null; peopleToldAt?: string | null; boardFullAt?: string | null; closedAt?: string | null;
  due: string; hoursLeft?: number | null; next?: string | null;
  drafts?: { boardFirst: string; people: string; boardFull: string } | null;
}
interface DpRes { contact?: string | null; cases: BreachCase[] }

const when = (iso?: string | null) => (iso ? new Date(iso).toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' }) : '');
const STEPS: { key: string; at: keyof BreachCase; name: string; what: string; draft?: 'boardFirst' | 'people' | 'boardFull' }[] = [
  { key: 'contain', at: 'containedAt', name: 'Contain it', what: 'Stop it going further: end the lost device’s sign-in, change passwords, take the file down.' },
  { key: 'board_first', at: 'boardFirstAt', name: 'Tell the Data Protection Board now', what: 'A short notice without delay: what happened, when and where, how much data, the likely impact.', draft: 'boardFirst' },
  { key: 'people', at: 'peopleToldAt', name: 'Tell the people affected', what: 'Plain words in Hindi and English: what happened, what it means for them, what you did, what they can do, and whom to ask.', draft: 'people' },
  { key: 'board_full', at: 'boardFullAt', name: 'Full report to the Board within 72 hours', what: 'The facts and cause, what was done, who was responsible if known, how it is stopped from happening again, and who was told.', draft: 'boardFull' },
  { key: 'close', at: 'closedAt', name: 'Close the case', what: 'Write down what changes. The case stays in the register.' },
];
const FIELDS: { k: keyof BreachCase; label: string; long?: boolean; num?: boolean }[] = [
  { k: 'what', label: 'What happened', long: true }, { k: 'dataInvolved', label: 'Personal data involved' }, { k: 'peopleAffected', label: 'People affected (about)', num: true },
  { k: 'likelyHarm', label: 'Likely harm to them' }, { k: 'where', label: 'Where' }, { k: 'cause', label: 'Facts and cause', long: true },
  { k: 'measures', label: 'What was done to limit the risk', long: true }, { k: 'responsible', label: 'Who caused it, if known' },
  { k: 'prevention', label: 'Steps so it doesn’t happen again', long: true }, { k: 'peopleToldHow', label: 'How people were told' }, { k: 'lessons', label: 'Lessons', long: true },
];

/** Settings › Data protection: the grievance contact, and the steps the DPDP Rules ask for after a personal-data breach. */
export default function DataProtectionPage() {
  const { t } = useT();
  const [toast, showToast] = useToast();
  const [copyToast, copy] = useCopy(showToast);
  const { data, error, loading, reload } = useLoader(() => crm.get<DpRes>('/api/v1/data-protection'), []);
  const [openId, setOpenId] = useState<string | null>(null);
  const [c, setC] = useState<BreachCase | null>(null);
  const [newOpen, setNewOpen] = useState(false);
  const [title, setTitle] = useState('');
  const [found, setFound] = useState('');
  const [contact, setContact] = useState<string | null>(null);
  const [edit, setEdit] = useState<Partial<BreachCase>>({});
  const [draft, setDraft] = useState<{ title: string; text: string } | null>(null);

  const open = async (id: string) => {
    setOpenId(id); setEdit({});
    try { setC(await crm.get<BreachCase>(`/api/v1/data-protection/cases/${id}`)); } catch (e) { showToast(friendlyError(e)); }
  };
  const create = async () => {
    try {
      const r = await crm.post<BreachCase>('/api/v1/data-protection/cases', { title, foundAt: found ? new Date(found).toISOString() : null });
      setNewOpen(false); setTitle(''); setFound(''); setOpenId(r.id); setC(r); await reload();
    } catch (e) { showToast(friendlyError(e)); }
  };
  const save = async () => {
    if (!c) return;
    try { setC(await crm.put<BreachCase>(`/api/v1/data-protection/cases/${c.id}`, edit)); setEdit({}); showToast(t('Saved.')); await reload(); }
    catch (e) { showToast(friendlyError(e)); }
  };
  const mark = async (step: string, done: boolean) => {
    if (!c) return;
    try { setC(await crm.post<BreachCase>(`/api/v1/data-protection/cases/${c.id}/step`, { step, done })); await reload(); }
    catch (e) { showToast(friendlyError(e)); }
  };
  const saveContact = async () => {
    try { await crm.put('/api/v1/data-protection/contact', { contact }); setContact(null); showToast(t('Saved.')); await reload(); }
    catch (e) { showToast(friendlyError(e)); }
  };

  return (
    <main className="crm-page dp-page">
      {toast}{copyToast}
      <PageHead title={t('Data protection')} sub={t('Under the DPDP Rules, a personal-data breach must be told to the people affected without delay, and to the Data Protection Board at once, with a full report within 72 hours.')}>
        <button type="button" className="crm-btn" onClick={() => setNewOpen(true)}>{t('Report a breach')}</button>
      </PageHead>
      {error && <ErrorBox message={error} onRetry={reload} />}
      {loading && !data && <Skeleton h={220} />}
      {data && (
        <>
          <section className="crm-card dp-contact">
            <div>
              <h2 className="crm-h2">{t('Who answers people’s questions about their data')}</h2>
              <p className="crm-sub">{t('The grievance officer’s name with a phone or email. It goes into every breach message.')}</p>
            </div>
            {contact === null ? (
              <div className="dp-contact-row"><strong>{data.contact || t('Not set yet')}</strong><button type="button" className="crm-btn is-secondary is-sm" onClick={() => setContact(data.contact ?? '')}>{t('Change')}</button></div>
            ) : (
              <div className="dp-contact-row">
                <input className="crm-input" value={contact} maxLength={200} onChange={(e) => setContact(e.target.value)} aria-label={t('Grievance contact')} />
                <button type="button" className="crm-btn is-sm" onClick={() => void saveContact()}>{t('Save')}</button>
              </div>
            )}
          </section>

          <section className="crm-card" aria-labelledby="dp-reg">
            <h2 id="dp-reg" className="crm-h2">{t('Breach register')}</h2>
            {data.cases.length === 0 ? <Empty title={t('No breaches recorded')}>{t('If personal data is lost, stolen or seen by someone who shouldn’t, press Report a breach straight away: the clock starts when you find out.')}</Empty> : (
              <ul className="dp-list">
                {data.cases.map((b) => (
                  <li key={b.id}>
                    <button type="button" className="dp-row" onClick={() => void open(b.id)}>
                      <strong>{b.title}</strong>
                      <span className="crm-sub">{t('Found {when}', { when: when(b.foundAt) })}</span>
                      <span className={`dp-chip${b.closedAt ? ' is-done' : b.hoursLeft != null && b.hoursLeft < 24 ? ' is-late' : ''}`}>
                        {b.closedAt ? t('Closed') : b.boardFullAt ? t('Report sent') : b.hoursLeft != null && b.hoursLeft <= 0 ? t('72 hours passed') : t('{h} h left', { h: Math.max(0, Math.floor(b.hoursLeft ?? 0)) })}
                      </span>
                    </button>
                  </li>
                ))}
              </ul>
            )}
          </section>
        </>
      )}

      {newOpen && (
        <Modal title={t('Report a breach')} onClose={() => setNewOpen(false)}
          actions={<><button type="button" className="crm-btn is-secondary" onClick={() => setNewOpen(false)}>{t('Cancel')}</button><button type="button" className="crm-btn" disabled={!title.trim()} onClick={() => void create()}>{t('Open the case')}</button></>}>
          <label className="crm-label">{t('A short name')}<input className="crm-input" value={title} maxLength={160} placeholder={t('Lost phone with the field app')} onChange={(e) => setTitle(e.target.value)} /></label>
          <label className="crm-label">{t('When you found out')}<input className="crm-input" type="datetime-local" value={found} onChange={(e) => setFound(e.target.value)} /><small className="crm-sub">{t('Leave empty for now. The 72 hours count from this moment.')}</small></label>
        </Modal>
      )}

      {openId && c && (
        <Modal wide title={c.title} onClose={() => { setOpenId(null); setC(null); }}
          actions={<button type="button" className="crm-btn" onClick={() => { setOpenId(null); setC(null); }}>{t('Done')}</button>}>
          <div className={`dp-clock${c.boardFullAt ? ' is-done' : c.hoursLeft != null && c.hoursLeft < 24 ? ' is-late' : ''}`} role="timer">
            {c.boardFullAt ? t('Full report sent {when}', { when: when(c.boardFullAt) })
              : c.hoursLeft != null && c.hoursLeft <= 0 ? t('The 72 hours ended {when}. Send the full report now, or ask the Board for more time in writing.', { when: when(c.due) })
              : t('Full report to the Board due by {when} ({h} h left)', { when: when(c.due), h: Math.floor(c.hoursLeft ?? 0) })}
          </div>
          <ol className="dp-steps">
            {STEPS.map((s, i) => {
              const done = !!c[s.at];
              return (
                <li key={s.key} className={done ? 'is-done' : c.next === s.key ? 'is-now' : ''}>
                  <span className="dp-dot">{done ? <Check size={14} aria-hidden /> : i + 1}</span>
                  <div className="dp-step-body">
                    <strong>{t(s.name)}</strong>
                    <span className="crm-sub">{done ? t('Done {when}', { when: when(c[s.at] as string) }) : t(s.what)}</span>
                    <span className="dp-step-acts">
                      {s.draft && c.drafts && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setDraft({ title: t(s.name), text: c.drafts![s.draft!] })}>{t('See the draft')}</button>}
                      <button type="button" className={`crm-btn is-sm${done ? ' is-secondary' : ''}`} onClick={() => void mark(s.key, !done)}>{done ? t('Undo') : s.key === 'contain' || s.key === 'close' ? t('Mark as done') : t('Mark as sent')}</button>
                    </span>
                  </div>
                </li>
              );
            })}
          </ol>
          <h3 className="dp-h3">{t('Details (they fill the drafts)')}</h3>
          <div className="dp-fields">
            {FIELDS.map((f) => {
              const v = (edit[f.k] ?? c[f.k] ?? '') as string | number;
              return (
                <label key={f.k} className={`crm-label${f.long ? ' is-wide' : ''}`}>{t(f.label)}
                  {f.long
                    ? <textarea className="crm-input" rows={3} value={String(v)} onChange={(e) => setEdit({ ...edit, [f.k]: e.target.value })} />
                    : <input className="crm-input" inputMode={f.num ? 'numeric' : undefined} value={String(v)} onChange={(e) => setEdit({ ...edit, [f.k]: f.num ? (e.target.value.replace(/\D/g, '') ? Number(e.target.value.replace(/\D/g, '')) : null) : e.target.value })} />}
                </label>
              );
            })}
          </div>
          {Object.keys(edit).length > 0 && <button type="button" className="crm-btn" onClick={() => void save()}>{t('Save details')}</button>}
        </Modal>
      )}

      {draft && (
        <Modal wide title={draft.title} onClose={() => setDraft(null)}
          actions={<><button type="button" className="crm-btn is-secondary" onClick={() => setDraft(null)}>{t('Close')}</button><button type="button" className="crm-btn" onClick={() => void copy(draft.text, t('The draft'))}>{t('Copy')}</button></>}>
          <p className="crm-sub">{t('Check every line before sending. Send the Board’s notices through the Board’s own online form or address; send people’s messages from your WhatsApp or SMS.')}</p>
          <pre className="dp-draft">{draft.text}</pre>
        </Modal>
      )}
    </main>
  );
}
