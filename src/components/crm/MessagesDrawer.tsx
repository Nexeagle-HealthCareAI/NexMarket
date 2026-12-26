'use client';

import { useEffect, useState } from 'react';
import { useRouter } from 'next/navigation';
import { MessagesSquare, Users, X } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { canView, useAccess } from '@/lib/crm/access';
import { friendlyError } from '@/components/crm/ui';

/** Opens the Messages drawer from anywhere (the top bar's Messages button). */
export const MESSAGES_EVENT = 'messages-open';
export function openMessages() {
  window.dispatchEvent(new CustomEvent(MESSAGES_EVENT));
}

interface ThreadLite { id: string; kind: string; title: string; sub?: string | null; lastPreview?: string | null; lastMessageAt?: string | null; unread: number; photoUrl?: string | null }

/** A quick look at the latest team chats, in a side drawer opened from the top bar. */
export default function MessagesDrawer() {
  const { access } = useAccess();
  const [open, setOpen] = useState(false);

  useEffect(() => {
    const on = () => setOpen(true);
    window.addEventListener(MESSAGES_EVENT, on);
    return () => window.removeEventListener(MESSAGES_EVENT, on);
  }, []);
  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpen(false); };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [open]);

  const chatAllowed = !!access && (access.isAdmin || access.role === 'MarketingManager' || canView(access, 'field'));
  if (!chatAllowed || !open) return null;
  return (
    <>
      <div className="vita-backdrop" onClick={() => setOpen(false)} aria-hidden />
      <section className="vita-panel is-drawer" role="dialog" aria-label="Messages">
        <QuickMessages onClose={() => setOpen(false)} />
      </section>
    </>
  );
}

function ago(iso?: string | null): string {
  if (!iso) return '';
  const m = Math.max(0, (Date.now() - new Date(iso).getTime()) / 60000);
  if (m < 1) return 'now';
  if (m < 60) return `${Math.round(m)} min`;
  if (m < 1440) return `${Math.round(m / 60)} h`;
  return new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', timeZone: 'Asia/Kolkata' }).format(new Date(iso));
}

/** The latest chats, unread first: one click opens the conversation on the Chat page. */
function QuickMessages({ onClose }: { onClose: () => void }) {
  const router = useRouter();
  const [threads, setThreads] = useState<ThreadLite[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    let alive = true;
    const load = () => crm.get<{ threads: ThreadLite[] }>('/api/v1/chat/threads')
      .then((r) => { if (alive) setThreads(r.threads); }).catch((e) => { if (alive) setError(friendlyError(e)); });
    void load();
    const t = setInterval(() => { if (!document.hidden) void load(); }, 15000);
    return () => { alive = false; clearInterval(t); };
  }, []);
  const go = (href: string) => { onClose(); router.push(href); };
  const list = (threads ?? []).filter((t) => t.lastPreview || t.kind === 'team')
    .sort((a, b) => (b.unread > 0 ? 1 : 0) - (a.unread > 0 ? 1 : 0) || (b.lastMessageAt ?? '').localeCompare(a.lastMessageAt ?? ''))
    .slice(0, 12);
  return (
    <div className="vq">
      <header className="vita-head">
        <div className="vq-ic" aria-hidden><MessagesSquare size={24} /></div>
        <div style={{ flex: 1, minWidth: 0 }}>
          <strong>Messages</strong>
          <span>Latest chats with agents, the field team and one-to-one.</span>
        </div>
        <button type="button" className="vita-icon" onClick={onClose} aria-label="Close"><X size={18} /></button>
      </header>
      {error && <div className="crm-error" role="alert" style={{ margin: 12 }}>{error}</div>}
      <ul className="vq-list">
        {!threads ? <li className="vq-empty">Loading…</li> : list.length === 0 ? <li className="vq-empty">No messages yet.</li> : list.map((t) => (
          <li key={t.id}>
            <button type="button" className={`vq-item${t.unread ? ' is-unread' : ''}`} onClick={() => go(`/admin/chat?t=${t.id}`)}>
              {t.kind === 'team' ? <span className="ch-avatar is-team" aria-hidden><Users size={17} /></span>
                // eslint-disable-next-line @next/next/no-img-element
                : t.photoUrl ? <img className="ch-avatar" src={t.photoUrl} alt="" />
                  : <span className="ch-avatar is-direct" aria-hidden>{t.title.split(/\s+/).slice(0, 2).map((w) => w[0]?.toUpperCase()).join('')}</span>}
              <span className="vq-main">
                <span className="vq-top"><strong>{t.title}</strong><span>{ago(t.lastMessageAt)}</span></span>
                <span className="vq-bottom"><span className="vq-prev">{t.lastPreview ?? t.sub ?? ''}</span>{t.unread > 0 && <span className="ch-badge">{t.unread}</span>}</span>
              </span>
            </button>
          </li>
        ))}
      </ul>
      <div className="vq-foot">
        <button type="button" className="crm-btn" onClick={() => go('/admin/chat')}><MessagesSquare size={16} aria-hidden /> Open Chat</button>
      </div>
    </div>
  );
}
