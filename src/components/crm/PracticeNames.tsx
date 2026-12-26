'use client';

import { useState } from 'react';
import { crm } from '@/lib/sync/api-client';
import { loadAccess } from '@/lib/crm/access';
import { ErrorBox, friendlyError, Skeleton, useLoader } from '@/components/crm/ui';

interface Names {
  doctorName: string; doctorShort: string; doctorTitle: string; hospitalName: string; hospitalShort: string;
  city: string; address: string; assistantName: string;
}
interface Res { names: Names; defaults: Names; canEdit: boolean }

const FIELDS: { k: keyof Names; l: string; hint: string; max: number; wide?: boolean }[] = [
  { k: 'doctorName', l: 'Doctor’s full name', hint: 'As patients and Google know it, e.g. Dr Asha Verma.', max: 120 },
  { k: 'doctorShort', l: 'Short name', hint: 'For everyday sentences, e.g. Dr Verma.', max: 60 },
  { k: 'doctorTitle', l: 'Degree and specialty', hint: 'e.g. MS Orthopaedics, or MCh Urologist.', max: 120 },
  { k: 'hospitalName', l: 'Hospital name', hint: 'The full name on the board and the Google listing.', max: 160 },
  { k: 'hospitalShort', l: 'Short hospital name', hint: 'For headings and short messages.', max: 80 },
  { k: 'city', l: 'Town', hint: 'The town the hospital is in.', max: 80 },
  { k: 'address', l: 'Address', hint: 'Written the same way as on the website and the Google listing.', max: 300, wide: true },
  { k: 'assistantName', l: 'WhatsApp assistant’s name', hint: 'The name Claude uses on WhatsApp, and the mascot in videos.', max: 40 },
];

/**
 * Departments & doctors → Names: the doctor, hospital and assistant names NexMarket uses on its screens, in patient
 * messages and in Claude's work. An empty box keeps the starting value shown in it.
 */
export function PracticeNames({ toast }: { toast: (m: string) => void }) {
  const { data, error, reload } = useLoader(() => crm.get<Res>('/api/v1/practice'));
  // What the admin is typing; null shows the saved names.
  const [edit, setF] = useState<Names | null>(null);
  const [busy, setBusy] = useState(false);

  if (error) return <ErrorBox message={error} onRetry={reload} />;
  if (!data) return <Skeleton h={320} />;
  const f = edit ?? data.names;
  const ro = !data.canEdit;
  const dirty = JSON.stringify(f) !== JSON.stringify(data.names);

  const save = async () => {
    setBusy(true);
    try {
      await crm.put('/api/v1/practice', f);
      await loadAccess(true);
      await reload();
      setF(null);
      toast('Names saved. The screens, patient messages and Claude use them from now on.');
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  return (
    <section className="crm-card" aria-labelledby="names-h">
      <div className="crm-card-head">
        <h2 className="crm-h2" id="names-h">Doctor, hospital and assistant</h2>
        <span className="crm-sub">Used on every screen, in WhatsApp booking messages and in what Claude writes. {ro ? 'Only an admin can change them.' : 'An empty box keeps the starting value.'}</span>
      </div>
      <div className="crm-form-grid pn-grid">
        {FIELDS.map((x) => (
          <label key={x.k} className={`crm-field${x.wide ? ' pn-wide' : ''}`}>
            {x.l}
            <input className="crm-input" value={f[x.k]} maxLength={x.max} disabled={ro || busy}
              placeholder={data.defaults[x.k] || undefined} onChange={(e) => setF({ ...f, [x.k]: e.target.value })} />
            <span className="crm-sub pn-hint">{x.hint}</span>
          </label>
        ))}
      </div>
      {!ro && (
        <div className="pn-actions">
          <button type="button" className="crm-btn" disabled={busy || !dirty} onClick={() => void save()}>{busy ? 'Saving…' : 'Save names'}</button>
          {dirty && <button type="button" className="crm-btn is-ghost" disabled={busy} onClick={() => setF(null)}>Undo changes</button>}
          <span className="crm-sub">WhatsApp reply rules that were already written keep their own wording; change those in WhatsApp → Automation.</span>
        </div>
      )}
    </section>
  );
}
