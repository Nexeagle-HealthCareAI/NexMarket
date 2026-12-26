'use client';

import { useState } from 'react';
import { ExternalLink, Pencil, Plus, Trash2 } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Modal, Pill, friendlyError } from '@/components/crm/ui';
import { when } from './shared';
import { doc } from '@/lib/crm/access';

export interface DirRow {
  site: string; status: string; url?: string | null; name?: string | null; address?: string | null; phone?: string | null; hours?: string | null;
  specialty?: string | null; note?: string | null; checkedAt?: string | null; checkedBy?: string | null; home?: string | null;
}
export interface MentionRow { id: string; url: string; title: string; kind: string; links: boolean; namesDoctor: boolean; note?: string | null; foundAt: string }
export interface AuthorityData {
  reference: { name?: string | null; address?: string | null; phone?: string | null; hours: string[]; category?: string | null; website?: string | null; readAt?: string | null };
  directories: DirRow[]; mentions: MentionRow[]; score: number; measured: boolean; note: string;
}

const STATUS: Record<string, ['ok' | 'warn' | 'bad' | 'neutral', string]> = {
  correct: ['ok', 'Correct'], wrong: ['warn', 'Wrong details'], missing: ['bad', 'Missing'], unchecked: ['neutral', 'Not checked'],
  unavailable: ['neutral', 'Not open in India yet'],
};
const KINDS = ['news', 'directory', 'social', 'partner', 'college', 'association', 'other'];

/** Authority: the doctor's entries on the directories (and the official HPR record), and pages elsewhere that name him or link to the website. */
export function SeoAuthorityTab({ data, editable, onChanged, toast }: { data: AuthorityData; editable: boolean; onChanged: () => void; toast: (m: string) => void }) {
  const [edit, setEdit] = useState<DirRow | null>(null);
  const [adding, setAdding] = useState(false);
  const [m, setM] = useState({ url: '', title: '', kind: 'news', links: false, namesDoctor: true, note: '' });
  const [busy, setBusy] = useState(false);
  const ref = data.reference;

  const saveDir = async () => {
    if (!edit) return;
    setBusy(true);
    try { await crm.put('/api/v1/seo/authority/directory', edit); toast(`${edit.site} saved.`); setEdit(null); onChanged(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const addMention = async () => {
    setBusy(true);
    try { await crm.post('/api/v1/seo/authority/mention', m); toast('Saved.'); setAdding(false); setM({ url: '', title: '', kind: 'news', links: false, namesDoctor: true, note: '' }); onChanged(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const remove = async (id: string) => {
    try { await crm.del(`/api/v1/seo/authority/mention/${id}`); onChanged(); } catch (e) { toast(friendlyError(e)); }
  };
  const field = (k: keyof DirRow, label: string, long = false) => (
    <label className="seo-field"><span>{label}</span>
      {long ? <textarea className="crm-textarea" rows={2} value={(edit?.[k] as string) ?? ''} onChange={(e) => setEdit((d) => (d ? { ...d, [k]: e.target.value } : d))} />
        : <input className="crm-input" value={(edit?.[k] as string) ?? ''} onChange={(e) => setEdit((d) => (d ? { ...d, [k]: e.target.value } : d))} />}
    </label>
  );

  return (
    <div className="seo-today">
      <section className="crm-card ws-card">
        <div className="seo-figs">
          <div><strong>{data.measured ? data.score.toFixed(1) : '–'}</strong><span>of 10 for authority</span></div>
          <div><strong>{data.directories.filter((d) => d.status === 'correct').length} / {data.directories.length}</strong><span>directories correct</span></div>
          <div><strong>{data.mentions.filter((x) => x.links).length}</strong><span>pages linking to the website</span></div>
          <div><strong>{data.mentions.length}</strong><span>pages naming {doc()} or the hospital</span></div>
        </div>
        <p className="crm-sub" style={{ margin: 0 }}>{data.note} Claude checks every directory and looks for new mentions on the 1st of each month; anyone can correct an entry here.</p>
      </section>

      <section className="crm-card ws-card" aria-label="Directories">
        <h2 className="ws-h2">Directories</h2>
        <p className="crm-sub" style={{ margin: 0 }}>
          Every entry must match the Google listing word for word: <strong>{ref.name || 'name not read yet'}</strong>{ref.address ? `, ${ref.address}` : ''}{ref.phone ? `, ${ref.phone}` : ''}{ref.category ? ` (${ref.category})` : ''}.
        </p>
        <div className="crm-table-wrap"><table className="crm-table">
          <thead><tr><th>Directory</th><th>Status</th><th>What it shows</th><th>Checked</th><th aria-label="Actions" /></tr></thead>
          <tbody>{data.directories.map((d) => {
            const [tone, label] = STATUS[d.status] ?? STATUS.unchecked;
            return (
              <tr key={d.site}>
                <td><strong>{d.site}</strong>{d.url ? <div><a className="ws-link" href={d.url} target="_blank" rel="noreferrer">Open entry <ExternalLink size={11} aria-hidden /></a></div> : null}</td>
                <td><Pill tone={tone}>{label}</Pill></td>
                <td className="crm-sub">{[d.name, d.address, d.phone, d.hours].filter(Boolean).join(' · ') || '–'}{d.note ? <div className="seo-note">{d.note}</div> : null}</td>
                <td className="crm-sub">{d.checkedAt ? when(d.checkedAt) : '–'}</td>
                <td>{editable && <button type="button" className="ws-link" onClick={() => setEdit({ ...d })}><Pencil size={13} aria-hidden /> Edit</button>}</td>
              </tr>
            );
          })}</tbody>
        </table></div>
      </section>

      <section className="crm-card ws-card" aria-label="Mentions">
        <div className="ws-card-head">
          <h2 className="ws-h2">Pages that name {doc()} or the hospital</h2>
          {editable && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setAdding(true)}><Plus size={14} aria-hidden /> Add a page</button>}
        </div>
        <p className="crm-sub" style={{ margin: 0 }}>News, camp coverage, IMA, partner clinics, colleges. A page that links to the website counts most; ask the publisher for a link when it only names him.</p>
        {data.mentions.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>None found yet.</p> : (
          <ul className="seo-checks">
            {data.mentions.map((x) => (
              <li key={x.id}>
                <span />
                <div>
                  <div className="seo-todo-head">
                    <a className="ws-link" href={x.url} target="_blank" rel="noreferrer">{x.title}</a>
                    <span className="seo-todo-tags"><Pill tone="info">{x.kind}</Pill>{x.links ? <Pill tone="ok">Links to the website</Pill> : <Pill tone="warn">No link</Pill>}{x.namesDoctor && <Pill tone="neutral">Names {doc()}</Pill>}
                      {editable && <button type="button" className="ws-link" aria-label="Remove" onClick={() => void remove(x.id)}><Trash2 size={13} /></button>}</span>
                  </div>
                  <p className="crm-sub">Found {new Date(x.foundAt).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' })}{x.note ? ` · ${x.note}` : ''}</p>
                </div>
              </li>
            ))}
          </ul>
        )}
      </section>

      {edit && (
        <Modal title={`${edit.site}: ${doc()}'s entry`} onClose={() => setEdit(null)}>
          <div className="seo-form">
            <label className="seo-field"><span>Status</span>
              <select className="crm-input" value={edit.status} onChange={(e) => setEdit({ ...edit, status: e.target.value })}>
                {Object.entries(STATUS).map(([k, [, l]]) => <option key={k} value={k}>{l}</option>)}
              </select>
            </label>
            {field('url', 'Address of the entry')}{field('name', 'Name shown')}{field('address', 'Address shown')}{field('phone', 'Phone shown')}
            {field('hours', 'Hours shown')}{field('specialty', 'Specialty shown')}{field('note', 'What is wrong or missing', true)}
          </div>
          <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 12 }}>
            <button type="button" className="crm-btn is-secondary" onClick={() => setEdit(null)}>Cancel</button>
            <button type="button" className="crm-btn" disabled={busy} onClick={() => void saveDir()}>{busy ? 'Saving…' : 'Save'}</button>
          </div>
        </Modal>
      )}
      {adding && (
        <Modal title={`Add a page that names ${doc()}`} onClose={() => setAdding(false)}>
          <div className="seo-form">
            <label className="seo-field"><span>Address (https://…)</span><input className="crm-input" value={m.url} onChange={(e) => setM({ ...m, url: e.target.value })} /></label>
            <label className="seo-field"><span>Title</span><input className="crm-input" value={m.title} onChange={(e) => setM({ ...m, title: e.target.value })} /></label>
            <label className="seo-field"><span>Kind</span><select className="crm-input" value={m.kind} onChange={(e) => setM({ ...m, kind: e.target.value })}>{KINDS.map((k) => <option key={k}>{k}</option>)}</select></label>
            <label className="seo-check"><input type="checkbox" checked={m.links} onChange={(e) => setM({ ...m, links: e.target.checked })} /> Links to the hospital&apos;s website</label>
            <label className="seo-check"><input type="checkbox" checked={m.namesDoctor} onChange={(e) => setM({ ...m, namesDoctor: e.target.checked })} /> Names {doc()}</label>
            <label className="seo-field"><span>Note</span><input className="crm-input" value={m.note} onChange={(e) => setM({ ...m, note: e.target.value })} /></label>
          </div>
          <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 12 }}>
            <button type="button" className="crm-btn is-secondary" onClick={() => setAdding(false)}>Cancel</button>
            <button type="button" className="crm-btn" disabled={busy} onClick={() => void addMention()}>{busy ? 'Saving…' : 'Save'}</button>
          </div>
        </Modal>
      )}
    </div>
  );
}
