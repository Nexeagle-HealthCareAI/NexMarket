'use client';

import { useCallback, useEffect, useState } from 'react';
import { FileText, Image as ImageIcon, Send, Sparkles, Stethoscope } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { istTime, when } from './shared';

import { t as tx, useLang } from '@/lib/i18n';
/** A photo or document a patient sent, and what Claude read from it. */
export interface Report {
  id: string; phone: string; name: string; at: string; type: string; mime?: string | null; file?: string | null; caption?: string | null;
  read: boolean; data?: string | null; note?: string | null; readBy?: string | null; readAt?: string | null; toDoctorAt?: string | null;
}

/** A saved text as points: one per line, a short "Label:" at the start shown in bold. */
function Points({ text, className }: { text: string; className: string }) {
  useLang();
  const lines = text.split('\n').map((l) => l.replace(/^\s*[•\-*]\s*/, '').trim()).filter(Boolean);
  return (
    <ul className={className}>
      {lines.map((l, i) => {
        const m = /^([^:]{1,28}):\s*(.+)$/.exec(l);
        return <li key={i}>{m ? <><strong>{m[1]}:</strong> {m[2]}</> : l}</li>;
      })}
    </ul>
  );
}

/** Loads one person's reports (last 30 days); the panel shows only when there are some. */
export function useReports(phone: string, ping: number) {
  const [items, setItems] = useState<Report[] | null>(null);
  const load = useCallback(async () => {
    try {
      const r = await crm.get<{ items: Report[] }>(`/api/v1/whatsapp/reports?phone=${encodeURIComponent(phone)}&days=30`);
      setItems(r.items);
    } catch { setItems((v) => v ?? []); }
  }, [phone]);
  useEffect(() => {
    const first = setTimeout(() => void load(), 0);
    const t = setInterval(() => { if (!document.hidden) void load(); }, 30000);
    return () => { clearTimeout(first); clearInterval(t); };
  }, [load]);
  useEffect(() => { if (ping) { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); } }, [ping, load]);
  return items;
}

/**
 * Beside the chat: each report the patient sent, the values in it and a short observation in plain words, so the desk
 * understands it without opening the file. Claude reads new reports in its WhatsApp rounds (about every 30 minutes).
 * The observation explains; the doctor decides.
 */
export function WaReports({ items, onOpen }: { items: Report[]; onOpen: (id: string) => void }) {
  useLang();
  const unread = items.filter((r) => !r.read).length;
  return (
    <aside className="lj wa-reports" aria-label={tx("Reports the patient sent")}>
      <div className="lj-head">
        <strong><FileText size={15} aria-hidden /> Reports ({items.length})</strong>
        {unread > 0 && <span className="wa-rep-pill">{unread}{tx(" not read yet")}</span>}
      </div>
      <p className="wa-rep-hint">Claude ne report padh kar zaroori baatein likhi hain. Yeh samajhne ke liye hai, diagnosis nahi; faisla doctor karenge.</p>
      <ol className="wa-rep-list">
        {items.map((r) => {
          const isImg = r.type === 'image' || (r.mime ?? '').startsWith('image/');
          return (
            <li key={r.id} className={r.read ? 'is-read' : undefined}>
              <div className="wa-rep-top">
                <button type="button" className="wa-rep-open" onClick={() => onOpen(r.id)}>
                  {isImg ? <ImageIcon size={14} aria-hidden /> : <FileText size={14} aria-hidden />}
                  <span>{r.file || (isImg ? tx("Photo") : tx("Document"))}</span>
                </button>
                <span className="lj-at">{when(r.at)}, {istTime.format(new Date(r.at))}</span>
              </div>
              {r.caption && <span className="lj-said">“{r.caption}”</span>}
              {r.read ? (
                <>
                  {r.note && <div className="wa-rep-note"><Sparkles size={13} aria-hidden /><Points text={r.note} className="wa-rep-points" /></div>}
                  {r.data && (
                    <details className="wa-rep-more">
                      <summary>{tx("Report mein kya likha hai")}</summary>
                      <Points text={r.data} className="wa-rep-data" />
                    </details>
                  )}
                  <span className="lj-at">{tx("Read")} {r.readAt ? when(r.readAt) : ''}{r.readBy ? ` · ${r.readBy}` : ''}</span>
                </>
              ) : <span className="lj-at">{tx("Not read yet. Claude reads new reports in its next WhatsApp round.")}</span>}
              {r.toDoctorAt && <span className="wa-rep-doc"><Stethoscope size={13} aria-hidden />{' '}{tx("Sent to the doctor {a}", { a: when(r.toDoctorAt) ?? '' })}</span>}
            </li>
          );
        })}
      </ol>
      <span className="lj-at"><Send size={12} aria-hidden />{" "}{tx("When a patient needs the doctor, Claude sends him their name, number, a summary and these reports on WhatsApp.")}</span>
    </aside>
  );
}
