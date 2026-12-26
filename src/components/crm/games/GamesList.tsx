'use client';

import { useState } from 'react';
import { BarChart3, Copy, Gamepad2, Pencil, Plus, Sparkles } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, friendlyError, Modal, Pill, Skeleton, copyText, useLoader, useToast } from '@/components/crm/ui';
import { STATUS, TEMPLATES, gameLink, pct, type GameRow } from './shared';
import { OrgFirst, practice } from '@/lib/crm/access';

interface ListRes { items: GameRow[]; canReview: boolean; hasSehat: boolean; hasNayaSaal: boolean }

export function GamesList({ editable, onOpen }: { editable: boolean; onOpen: (id: string, v?: 'edit' | 'results') => void }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<ListRes>('/api/v1/games'));
  const [making, setMaking] = useState(false);
  const [toast, showToast] = useToast();
  const [busy, setBusy] = useState(false);

  const addStarter = async (key: 'sehat' | 'naya-saal') => {
    setBusy(true);
    try { const r = await crm.post<{ id: string }>(`/api/v1/games/starter?key=${key}`); onOpen(r.id, key === 'sehat' ? 'results' : 'edit'); }
    catch (e) { showToast(friendlyError(e)); } finally { setBusy(false); }
  };

  if (loading && !data) return <Skeleton h={320} />;
  if (error) return <ErrorBox message={error} onRetry={reload} />;
  const items = data?.items ?? [];
  return (
    <>
      {toast}
      <div className="gm-bar">
        <span className="crm-sub">{items.length} game{items.length === 1 ? '' : 's'} · last 30 days</span>
        <span style={{ flex: 1 }} />
        {editable && data && !data.hasSehat && (
          <button type="button" className="crm-btn is-secondary" disabled={busy} onClick={() => addStarter('sehat')}><Sparkles size={16} aria-hidden /> Add the poster game (/g/sehat)</button>
        )}
        {editable && data && !data.hasNayaSaal && (
          <button type="button" className="crm-btn is-secondary" disabled={busy} onClick={() => addStarter('naya-saal')}><Sparkles size={16} aria-hidden /> Add the New Year 2027 game</button>
        )}
        {editable && <button type="button" className="crm-btn" onClick={() => setMaking(true)}><Plus size={16} aria-hidden /> New game</button>}
      </div>
      {items.length === 0 ? (
        <Empty title="No games yet">
          <span>The urology quiz already on the football poster (/g/sehat) still works. Add it here to see who played, where and what they knew.</span>
        </Empty>
      ) : (
        <div className="gm-grid">
          {items.map((g) => (
            <article key={g.id} className="crm-card gm-card">
              <div className="gm-card-top">
                <span className="gm-icon" aria-hidden><Gamepad2 size={20} /></span>
                <div style={{ minWidth: 0, flex: 1 }}>
                  <h2 className="gm-title">{g.title}</h2>
                  <span className="crm-sub">/g/{g.slug} · {g.template === 'newyear' ? 'New Year' : 'Penalty'} · {g.questions} questions</span>
                </div>
                <Pill tone={STATUS[g.status].tone} dot>{STATUS[g.status].label}</Pill>
              </div>
              <dl className="gm-nums">
                <div><dt>Opened</dt><dd>{g.opened}</dd></div>
                <div><dt>Played</dt><dd>{g.played}</dd></div>
                <div><dt>Finished</dt><dd>{g.finished}<small>{g.opened ? ` ${pct(g.finished, g.opened)}%` : ''}</small></dd></div>
                <div><dt>WhatsApp</dt><dd>{g.whatsapp}</dd></div>
              </dl>
              <div className="gm-actions">
                <button type="button" className="crm-btn is-sm" onClick={() => onOpen(g.id, 'results')}><BarChart3 size={14} aria-hidden /> Results</button>
                <button type="button" className="crm-btn is-secondary is-sm" onClick={() => onOpen(g.id, 'edit')}><Pencil size={14} aria-hidden /> {editable ? 'Edit, QR codes' : 'Open'}</button>
                <button type="button" className="crm-btn is-ghost is-sm" onClick={() => { copyText(gameLink(g.slug)); showToast('Link copied'); }}><Copy size={14} aria-hidden /> Copy link</button>
              </div>
            </article>
          ))}
        </div>
      )}
      {making && <NewGame onClose={() => setMaking(false)} onMade={(id) => onOpen(id, 'edit')} />}
    </>
  );
}

function NewGame({ onClose, onMade }: { onClose: () => void; onMade: (id: string) => void }) {
  const [title, setTitle] = useState('');
  const [slug, setSlug] = useState('');
  const [template, setTemplate] = useState('penalty');
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const make = async () => {
    setBusy(true); setErr(null);
    try {
      const r = await crm.post<{ id: string }>('/api/v1/games', {
        title, slug, template, specialty: 'Urology', language: 'hi', askVillage: true, questions: [],
        ...(OrgFirst() ? { doctorName: 'Dr Md Taquedis Noori', whatsApp: '9234606330', whatsAppText: 'नमस्ते, मुझे डॉ. नूरी से अपॉइंटमेंट चाहिए' }
          : { doctorName: practice().doctor, whatsApp: '', whatsAppText: 'नमस्ते, मुझे अपॉइंटमेंट चाहिए' }),
      });
      onMade(r.id);
    } catch (e) { setErr(friendlyError(e)); setBusy(false); }
  };
  return (
    <Modal title="New QR health game" onClose={onClose} actions={<>
      <button type="button" className="crm-btn is-secondary" onClick={onClose}>Cancel</button>
      <button type="button" className="crm-btn" disabled={busy || !title.trim() || !slug.trim()} onClick={make}>Make the game</button>
    </>}>
      <div className="gm-form">
        <label className="crm-field">Name people see<input className="crm-input" value={title} onChange={(e) => setTitle(e.target.value)} placeholder="पथरी से बचाव का खेल" /></label>
        <label className="crm-field">Link (English letters, digits, dashes)
          <input className="crm-input" value={slug} onChange={(e) => setSlug(e.target.value.toLowerCase().replace(/[^a-z0-9-]/g, '-'))} placeholder="stone-quiz" />
          <span className="crm-sub">The QR code opens {gameLink(slug || 'stone-quiz')}. It can&apos;t change after the game goes live.</span>
        </label>
        <label className="crm-field">Style
          <select className="crm-select" value={template} onChange={(e) => setTemplate(e.target.value)}>
            {Object.entries(TEMPLATES).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
          </select>
        </label>
        {err && <ErrorBox message={err} />}
      </div>
    </Modal>
  );
}
