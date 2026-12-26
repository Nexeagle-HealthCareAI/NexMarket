'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { ChevronLeft, ChevronRight, Download, ExternalLink, FileText, X } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';

import { t as tx, useLang } from '@/lib/i18n';
/** One photo, PDF, video or voice note from a chat, opened through NexMarket. */
export interface ViewItem { id: string; mime?: string | null; name?: string | null; caption?: string | null; at?: string | null; from?: string | null; src?: string }

const kindOf = (mime: string) => (mime.startsWith('image/') ? 'image' : mime === 'application/pdf' ? 'pdf' : mime.startsWith('video/') ? 'video' : mime.startsWith('audio/') ? 'audio' : 'file');

/**
 * A popup over the chat that shows an attachment where it is: photos and PDFs open inside the page, with the chat's
 * other attachments one tap away. Nothing is saved on the computer unless "Download" is pressed.
 */
export function MediaViewer({ items, start, onClose }: { items: ViewItem[]; start: number; onClose: () => void }) {
  useLang();
  const [i, setI] = useState(Math.min(Math.max(0, start), items.length - 1));
  const [url, setUrl] = useState<string | null>(null);
  const [mime, setMime] = useState<string>('');
  const [err, setErr] = useState<string | null>(null);
  const cache = useRef(new Map<string, { url: string; mime: string }>());
  const closeRef = useRef(onClose);
  useEffect(() => { closeRef.current = onClose; });
  const item = items[i];

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') closeRef.current();
      if (e.key === 'ArrowRight') setI((n) => Math.min(items.length - 1, n + 1));
      if (e.key === 'ArrowLeft') setI((n) => Math.max(0, n - 1));
    };
    document.addEventListener('keydown', onKey);
    const made = cache.current;
    return () => { document.removeEventListener('keydown', onKey); made.forEach((v) => URL.revokeObjectURL(v.url)); made.clear(); };
  }, [items.length]);

  const load = useCallback(async (it: ViewItem) => {
    const hit = cache.current.get(it.id);
    if (hit) { setUrl(hit.url); setMime(hit.mime); setErr(null); return; }
    setUrl(null); setErr(null);
    try {
      const b = await crm.blob(it.src ?? `/api/v1/whatsapp/messages/${it.id}/media`);
      const m = (b.type || it.mime || '').split(';')[0].trim();
      const u = URL.createObjectURL(b);
      cache.current.set(it.id, { url: u, mime: m });
      setUrl(u); setMime(m);
    } catch (e) {
      setErr(e instanceof Error && /→ 410/.test(e.message) ? tx("WhatsApp no longer has this file (kept about 30 days). See it on the phone.") : tx("Couldn’t open it. Try again, or see it on the phone."));
    }
  }, []);
  useEffect(() => { if (item) { const t = setTimeout(() => void load(item), 0); return () => clearTimeout(t); } }, [item, load]);

  if (!item) return null;
  const kind = kindOf(mime || item.mime || '');
  const name = item.name || (kind === 'image' ? tx("Photo") : kind === 'pdf' ? tx("Document.pdf") : tx("File"));
  const save = () => {
    if (!url) return;
    const a = document.createElement('a');
    a.href = url; a.download = name; a.click();
  };

  return (
    <div className="crm-backdrop wa-viewer-back" onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }}>
      <div className="wa-viewer" role="dialog" aria-modal="true" aria-label={name}>
        <header className="wa-viewer-head">
          <span style={{ minWidth: 0, flex: 1 }}>
            <strong className="wa-viewer-name">{name}</strong>
            <span className="crm-sub" style={{ display: 'block' }}>{[item.from, item.at, items.length > 1 ? `${i + 1} of ${items.length}` : null].filter(Boolean).join(' · ')}</span>
          </span>
          <button type="button" className="crm-btn is-secondary is-sm" disabled={!url} onClick={save}><Download size={14} aria-hidden />{" "}{tx("Download")}</button>
          {url && <a className="crm-btn is-secondary is-sm" href={url} target="_blank" rel="noopener noreferrer"><ExternalLink size={14} aria-hidden />{" "}{tx("New tab")}</a>}
          <button type="button" className="crm-btn is-secondary is-sm" aria-label={tx("Close")} onClick={onClose} style={{ width: 40, padding: 0 }}><X size={18} /></button>
        </header>
        <div className="wa-viewer-body">
          {items.length > 1 && <button type="button" className="wa-viewer-nav is-prev" aria-label={tx("Previous attachment")} disabled={i === 0} onClick={() => setI(i - 1)}><ChevronLeft size={22} /></button>}
          {err ? <p className="crm-sub" style={{ padding: 24 }}>{err}</p>
            : !url ? <span className="wa-viewer-loading" aria-label={tx("Opening")} />
              : kind === 'image' ? (
                // eslint-disable-next-line @next/next/no-img-element -- a private blob, not a page image
                <img src={url} alt={item.caption || name} />
              ) : kind === 'pdf' ? <iframe title={name} src={url} />
                : kind === 'video' ? <video src={url} controls autoPlay />
                  : kind === 'audio' ? <audio src={url} controls autoPlay />
                    : <div className="wa-viewer-file"><FileText size={40} aria-hidden /><span>{tx("This file can’t be shown here.")}</span><button type="button" className="crm-btn" onClick={save}><Download size={15} aria-hidden />{" "}{tx("Download")}</button></div>}
          {items.length > 1 && <button type="button" className="wa-viewer-nav is-next" aria-label={tx("Next attachment")} disabled={i === items.length - 1} onClick={() => setI(i + 1)}><ChevronRight size={22} /></button>}
        </div>
        {item.caption && <p className="wa-viewer-caption">{item.caption}</p>}
      </div>
    </div>
  );
}
