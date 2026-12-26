'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { Camera, Eye, FileText, FolderOpen, Image as ImageIcon, Plus, Send, Upload, X } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { friendlyError, Modal, Skeleton } from '@/components/crm/ui';
import { MediaViewer, type ViewItem } from './MediaViewer';
import './wa-leads.css';

import { t as tx, useLang } from '@/lib/i18n';
interface Doc { id: string; name: string; mime: string; fileName: string; size: number; at: string }

const kb = (n: number) => (n > 1024 * 1024 ? `${(n / 1024 / 1024).toFixed(1)} MB` : `${Math.max(1, Math.round(n / 1024))} KB`);
const ACCEPT = 'application/pdf,image/jpeg,image/png,image/webp';

/**
 * The + in the chat: send a file from the computer, a photo, or one of the saved documents (OPD timings, map, camp
 * poster, leaflets) in two taps. Saved documents are shared by the whole desk.
 */
export function DocPicker({ phone, name, onClose, onSent }: { phone: string; name: string; onClose: () => void; onSent: () => void }) {
  useLang();
  const [tab, setTab] = useState<'saved' | 'new'>('saved');
  const [docs, setDocs] = useState<Doc[] | null>(null);
  const [q, setQ] = useState('');
  const [file, setFile] = useState<File | null>(null);
  const [caption, setCaption] = useState('');
  const [busy, setBusy] = useState<string | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [adding, setAdding] = useState(false);
  const [view, setView] = useState<ViewItem | null>(null);
  const fileRef = useRef<HTMLInputElement>(null);
  const camRef = useRef<HTMLInputElement>(null);

  const load = useCallback(async () => {
    try { setDocs(await crm.get<Doc[]>('/api/v1/whatsapp/documents')); } catch (e) { setErr(friendlyError(e)); }
  }, []);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  const send = async (form: FormData, key: string) => {
    setBusy(key); setErr(null);
    try {
      if (caption.trim()) form.append('caption', caption.trim());
      await crm.upload(`/api/v1/whatsapp/conversations/${encodeURIComponent(phone)}/document`, form);
      onSent();
    } catch (e) { setErr(friendlyError(e)); } finally { setBusy(null); }
  };
  const sendDoc = (d: Doc) => { const f = new FormData(); f.append('docId', d.id); void send(f, d.id); };
  const sendFile = () => { if (!file) return; const f = new FormData(); f.append('file', file); void send(f, 'file'); };
  const pick = (f: File | undefined) => { if (f) { setFile(f); setTab('new'); setErr(null); } };

  const shown = (docs ?? []).filter((d) => !q.trim() || d.name.toLowerCase().includes(q.trim().toLowerCase()));

  return (
    <Modal title={tx("Send to {a}", { a: name })} onClose={onClose} wide>
      <input ref={fileRef} type="file" accept={ACCEPT} hidden onChange={(e) => pick(e.target.files?.[0])} />
      <input ref={camRef} type="file" accept="image/*" capture="environment" hidden onChange={(e) => pick(e.target.files?.[0])} />
      <div className="wa-doc-sources">
        <button type="button" className="crm-btn is-secondary" onClick={() => fileRef.current?.click()}><Upload size={15} aria-hidden />{" "}{tx("From computer")}</button>
        <button type="button" className="crm-btn is-secondary" onClick={() => camRef.current?.click()}><Camera size={15} aria-hidden />{" "}{tx("Photo / camera")}</button>
        <button type="button" className={`crm-btn ${tab === 'saved' ? '' : 'is-secondary'}`} onClick={() => setTab('saved')}><FolderOpen size={15} aria-hidden />{" "}{tx("Saved documents")}</button>
      </div>

      {tab === 'new' && file ? (
        <div className="wa-doc-new">
          <div className="wa-doc-row">
            <span className={`wa-doc-ic ${file.type === 'application/pdf' ? 'is-pdf' : 'is-img'}`} aria-hidden>{file.type === 'application/pdf' ? tx("PDF") : <ImageIcon size={16} />}</span>
            <span className="wa-doc-main"><strong>{file.name}</strong><span>{kb(file.size)}</span></span>
            <button type="button" className="crm-btn is-secondary is-sm" aria-label={tx("Choose another file")} onClick={() => { setFile(null); setTab('saved'); }}><X size={14} /></button>
          </div>
          <label className="crm-field">Caption (optional)
            <input className="crm-input" value={caption} maxLength={1000} onChange={(e) => setCaption(e.target.value)} placeholder={tx("e.g. डॉ. नूरी की OPD का समय")} />
          </label>
          <button type="button" className="crm-btn" disabled={!!busy} onClick={sendFile}><Send size={15} aria-hidden /> {busy === 'file' ? tx("Sending…") : tx("Send")}</button>
        </div>
      ) : (
        <>
          <div style={{ display: 'flex', gap: 8, alignItems: 'flex-end' }}>
            <label className="crm-field" style={{ flex: 1 }}>{tx("Find a document")}
              <input className="crm-input" value={q} onChange={(e) => setQ(e.target.value)} placeholder={tx("OPD timings, map, camp poster…")} />
            </label>
            <button type="button" className="crm-btn is-secondary" onClick={() => setAdding(true)}><Plus size={15} aria-hidden />{" "}{tx("Add")}</button>
          </div>
          <label className="crm-field">Caption (optional)
            <input className="crm-input" value={caption} maxLength={1000} onChange={(e) => setCaption(e.target.value)} placeholder={tx("A line to go with it")} />
          </label>
          {!docs ? <Skeleton h={160} /> : shown.length === 0 ? (
            <p className="crm-sub">{docs.length === 0 ? tx("No saved documents yet. Add the ones the desk sends often: OPD timings, the map, camp posters, leaflets.") : tx("Nothing matches.")}</p>
          ) : (
            <ul className="wa-doc-list">
              {shown.map((d) => (
                <li key={d.id} className="wa-doc-row">
                  <span className={`wa-doc-ic ${d.mime === 'application/pdf' ? 'is-pdf' : 'is-img'}`} aria-hidden>{d.mime === 'application/pdf' ? tx("PDF") : <ImageIcon size={16} />}</span>
                  <span className="wa-doc-main"><strong>{d.name}</strong><span>{d.fileName} · {kb(d.size)}</span></span>
                  <button type="button" className="crm-btn is-secondary is-sm" aria-label={tx("Look at {a}", { a: d.name })} onClick={() => setView({ id: `doc-${d.id}`, mime: d.mime, name: d.fileName, src: `/api/v1/whatsapp/documents/${d.id}/file` })}><Eye size={14} /></button>
                  <button type="button" className="crm-btn is-sm wa-doc-send" disabled={!!busy} onClick={() => sendDoc(d)}><Send size={14} aria-hidden /> {busy === d.id ? tx("Sending…") : tx("Send")}</button>
                </li>
              ))}
            </ul>
          )}
        </>
      )}
      {err && <p className="crm-error" role="alert">{err}</p>}
      <p className="crm-sub" style={{ margin: 0 }}><FileText size={12} aria-hidden />{" "}{tx("PDFs up to 16 MB and photos up to 5 MB. WhatsApp allows files only within 24 hours of their last message.")}</p>
      {adding && <AddDoc onClose={() => setAdding(false)} onAdded={() => { setAdding(false); void load(); }} />}
      {view && <MediaViewer items={[view]} start={0} onClose={() => setView(null)} />}
    </Modal>
  );
}

function AddDoc({ onClose, onAdded }: { onClose: () => void; onAdded: () => void }) {
  useLang();
  const [file, setFile] = useState<File | null>(null);
  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const save = async () => {
    if (!file) return;
    setBusy(true); setErr(null);
    try {
      const f = new FormData(); f.append('file', file); f.append('name', name.trim());
      await crm.upload('/api/v1/whatsapp/documents', f);
      onAdded();
    } catch (e) { setErr(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <Modal title={tx("Add a saved document")} onClose={onClose}
      actions={<><button type="button" className="crm-btn is-secondary" onClick={onClose}>{tx("Cancel")}</button><button type="button" className="crm-btn" disabled={!file || busy} onClick={() => void save()}>{busy ? tx("Saving…") : tx("Save")}</button></>}>
      <label className="crm-field">File (PDF or photo)
        <input className="crm-input" type="file" accept={ACCEPT} onChange={(e) => { const f = e.target.files?.[0] ?? null; setFile(f); if (f && !name) setName(f.name.replace(/\.[^.]+$/, '')); }} />
      </label>
      <label className="crm-field">{tx("Name the desk will see")}
        <input className="crm-input" value={name} maxLength={80} onChange={(e) => setName(e.target.value)} placeholder={tx("OPD timings")} />
      </label>
      {err && <p className="crm-error" role="alert">{err}</p>}
    </Modal>
  );
}
