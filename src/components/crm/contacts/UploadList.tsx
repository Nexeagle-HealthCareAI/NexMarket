'use client';

import { useRef, useState } from 'react';
import { FileSpreadsheet, Trash2, Upload, X } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, friendlyError, useLoader } from '@/components/crm/ui';

interface ListRow { name: string; people: number; agreed: number; updatedAt: string }
interface Check { list: string; people: number; bad: number; repeats: number; sample: { name: string; phone: string }[] }
interface Saved { list: string; added: number; updated: number; bad: number; repeats: number; total: number }

/**
 * Upload a list of names and numbers (a CSV, e.g. the radiology register) into All contacts. It is checked first
 * (how many people, how many bad numbers), then added. The lists show here with how many people each has.
 */
export function UploadList({ onClose, onDone }: { onClose: () => void; onDone: (msg: string) => void }) {
  const lists = useLoader(() => crm.get<ListRow[]>('/api/v1/contact-book/lists'));
  const [name, setName] = useState('');
  const [text, setText] = useState('');
  const [file, setFile] = useState('');
  const [consent, setConsent] = useState(false);
  const [check, setCheck] = useState<Check | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const fileRef = useRef<HTMLInputElement>(null);

  const pick = async (f: File | undefined) => {
    setCheck(null); setError(null);
    if (!f) return;
    if (!/\.(csv|txt)$/i.test(f.name)) { setError('Save the sheet as CSV first (in Excel: File → Save As → CSV), then upload that.'); return; }
    if (f.size > 6_000_000) { setError('That file is too big. Split it into parts of up to 20,000 people.'); return; }
    setFile(f.name);
    setText(await f.text());
    if (!name) setName(f.name.replace(/\.(csv|txt)$/i, '').replace(/[-_]+/g, ' ').trim().slice(0, 80));
  };

  const run = async (dryRun: boolean) => {
    setBusy(true); setError(null);
    try {
      if (dryRun) setCheck(await crm.post<Check>('/api/v1/contact-book/upload', { list: name, text, consent, dryRun: true }));
      else {
        const r = await crm.post<Saved>('/api/v1/contact-book/upload', { list: name, text, consent });
        onDone(`${r.list}: ${r.added.toLocaleString('en-IN')} added${r.updated ? `, ${r.updated.toLocaleString('en-IN')} already there` : ''}. The list has ${r.total.toLocaleString('en-IN')} people.`);
        setCheck(null); setText(''); setFile(''); lists.reload();
      }
    } catch (e) { setError(friendlyError(e)); }
    finally { setBusy(false); }
  };

  const remove = async (l: ListRow) => {
    if (!window.confirm(`Remove the list "${l.name}" (${l.people} people)? Leads and chats stay.`)) return;
    try { await crm.del(`/api/v1/contact-book/lists/${encodeURIComponent(l.name)}`); lists.reload(); onDone(`Removed ${l.name}.`); }
    catch (e) { setError(friendlyError(e)); }
  };

  return (
    <section className="crm-card" aria-label="Upload a list">
      <div className="crm-row" style={{ justifyContent: 'space-between', alignItems: 'center' }}>
        <h2 className="crm-h2" style={{ margin: 0 }}><FileSpreadsheet size={18} aria-hidden /> Upload a list</h2>
        <button type="button" className="crm-btn is-ghost" onClick={onClose} aria-label="Close"><X size={16} aria-hidden /></button>
      </div>
      <p className="crm-sub">A CSV with a first row of column names. A <strong>Phone</strong> (or Mobile / Contact) column is needed; <strong>Name</strong>, <strong>Referred by</strong> and <strong>Last visit</strong> are used when there. Each number is kept once per list; uploading the same list again adds the new numbers.</p>

      <div className="crm-row" style={{ gap: 12, flexWrap: 'wrap', alignItems: 'flex-end' }}>
        <label className="crm-field">List name
          <input className="crm-input" value={name} onChange={(e) => { setName(e.target.value); setCheck(null); }} maxLength={80} placeholder="Radiology patients" />
        </label>
        <div className="crm-field">
          <span>File</span>
          <input ref={fileRef} type="file" accept=".csv,text/csv,.txt" hidden onChange={(e) => void pick(e.target.files?.[0])} />
          <button type="button" className="crm-btn is-secondary" onClick={() => fileRef.current?.click()}><Upload size={16} aria-hidden /> {file || 'Choose CSV'}</button>
        </div>
      </div>
      <label className="crm-field" style={{ marginTop: 8 }}>Or paste the rows
        <textarea className="crm-input" rows={4} value={file ? '' : text} disabled={!!file} placeholder={'Name,Phone\nRahul Kumar,9876543210'}
          onChange={(e) => { setText(e.target.value); setCheck(null); setError(null); }} aria-label="Paste the rows" />
      </label>
      <label className="wb-check" style={{ marginTop: 8 }}>
        <input type="checkbox" checked={consent} onChange={(e) => setConsent(e.target.checked)} /> These people agreed to get WhatsApp messages from the hospital
      </label>
      <p className="crm-sub">Leave it unticked if you are not sure. A broadcast then leaves them out unless you tick “also people who didn&apos;t agree”: messages to people who never asked can get the number blocked or reported.</p>

      {error && <ErrorBox message={error} />}
      {check && (
        <div className="crm-note">
          <strong>{check.people.toLocaleString('en-IN')} people</strong> ready for “{check.list}”.
          {check.bad ? ` ${check.bad} bad numbers left out.` : ''}{check.repeats ? ` ${check.repeats} repeated numbers kept once.` : ''}
          {check.sample.length > 0 && <span className="crm-sub"> e.g. {check.sample.slice(0, 3).map((s) => s.name || s.phone).join(', ')}</span>}
        </div>
      )}
      <div className="crm-row" style={{ gap: 8, marginTop: 8 }}>
        {!check
          ? <button type="button" className="crm-btn" disabled={busy || !text || name.trim().length < 2} onClick={() => void run(true)}>{busy ? 'Checking…' : 'Check the file'}</button>
          : <button type="button" className="crm-btn" disabled={busy} onClick={() => void run(false)}>{busy ? 'Adding…' : `Add ${check.people.toLocaleString('en-IN')} people`}</button>}
      </div>

      {(lists.data?.length ?? 0) > 0 && (
        <div style={{ marginTop: 16 }}>
          <span className="wb-sub-h">Uploaded lists</span>
          <ul className="crm-list">
            {lists.data!.map((l) => (
              <li key={l.name} className="crm-row" style={{ justifyContent: 'space-between', alignItems: 'center' }}>
                <span><strong>{l.name}</strong> <span className="crm-sub">{l.people.toLocaleString('en-IN')} people · {l.agreed.toLocaleString('en-IN')} agreed to messages</span></span>
                <button type="button" className="crm-btn is-ghost" onClick={() => void remove(l)} aria-label={`Remove ${l.name}`}><Trash2 size={16} aria-hidden /></button>
              </li>
            ))}
          </ul>
        </div>
      )}
    </section>
  );
}
