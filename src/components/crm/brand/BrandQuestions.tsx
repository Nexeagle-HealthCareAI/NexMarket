'use client';

import { useMemo, useState } from 'react';
import { EyeOff, Plus, RefreshCw, Search, Undo2 } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, Modal, Pill, Skeleton, friendlyError, useLoader } from '@/components/crm/ui';
import { LANG_LABEL, SOURCE_LABEL, STATUS_LABEL, STATUS_TONE, type Question, type QStatus, type QuestionsRes } from './shared';

const FILTERS: { key: QStatus | 'all'; label: string }[] = [
  { key: 'all', label: 'All' }, { key: 'new', label: 'New' }, { key: 'writing', label: 'Writing' },
  { key: 'waiting', label: 'Waiting for approval' }, { key: 'published', label: 'Published' }, { key: 'dismissed', label: 'Set aside' },
];

const ACTION: Record<QStatus, string> = { new: 'Answer', writing: 'Continue', waiting: 'Open', published: 'View', dismissed: 'Answer' };

/** The Question Bank: what patients ask, merged and ranked by how often it comes up. */
export function BrandQuestions({ toast, onOpen }: { toast: (m: string) => void; onOpen: (answerId: string) => void }) {
  const [filter, setFilter] = useState<QStatus | 'all'>('all');
  const [topic, setTopic] = useState('');
  const [q, setQ] = useState('');
  const [busy, setBusy] = useState<string | null>(null);
  const [adding, setAdding] = useState(false);
  const qs = useMemo(() => {
    const sp = new URLSearchParams();
    if (filter !== 'all') sp.set('status', filter);
    if (topic) sp.set('topic', topic);
    if (q.trim()) sp.set('q', q.trim());
    return sp.toString();
  }, [filter, topic, q]);
  const { data, error, loading, reload } = useLoader(() => crm.get<QuestionsRes>(`/api/v1/brand/questions${qs ? `?${qs}` : ''}`), [qs]);

  const collect = async () => {
    setBusy('collect');
    try {
      const r = await crm.post<{ added: number; counted: number }>('/api/v1/brand/collect');
      toast(r.added + r.counted === 0 ? 'No new questions found.' : `${r.added} new ${r.added === 1 ? 'question' : 'questions'}; ${r.counted} counted on ones already here.`);
      await reload();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  const answer = async (row: Question) => {
    setBusy(row.id);
    try { const r = await crm.post<{ id: string }>(`/api/v1/brand/questions/${row.id}/answer`); onOpen(r.id); }
    catch (e) { toast(friendlyError(e)); setBusy(null); }
  };

  const setStatus = async (row: Question, status: 'dismissed' | 'new') => {
    setBusy(row.id);
    try { await crm.put(`/api/v1/brand/questions/${row.id}`, { status }); toast(status === 'dismissed' ? 'Set aside.' : 'Back in the bank.'); await reload(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  if (error && !data) return <ErrorBox message={error} onRetry={reload} />;
  const total = data ? Object.entries(data.counts).filter(([k]) => k !== 'dismissed').reduce((n, [, v]) => n + (v ?? 0), 0) : 0;
  const goal = 3;
  const done = data?.week.published ?? 0;

  return (
    <div className="bs-split">
      <section className="crm-card bs-main">
        <div className="crm-card-head">
          <h2 className="crm-h" style={{ margin: 0 }}>Question Bank</h2>
          <span className="crm-sub">Questions that read the same are merged · ranked by how often they come up</span>
          <span style={{ flex: 1 }} />
          <label className="crm-search bs-search">
            <Search size={15} aria-hidden />
            <span className="crm-sr">Search questions</span>
            <input type="search" placeholder="Search questions" value={q} onChange={(e) => setQ(e.target.value)} />
          </label>
          {data?.canEdit && <button type="button" className="crm-btn is-sm" onClick={() => setAdding(true)}><Plus size={15} aria-hidden /> Add question</button>}
        </div>

        <div className="crm-chips" role="group" aria-label="Show">
          {FILTERS.map((f) => {
            const n = f.key === 'all' ? total : data?.counts[f.key] ?? 0;
            return <button key={f.key} type="button" className="crm-chip" aria-pressed={filter === f.key} onClick={() => setFilter(f.key)}>{f.label} {n}</button>;
          })}
          {data && data.topics.length > 1 && (
            <select className="crm-select bs-topic" aria-label="Topic" value={topic} onChange={(e) => setTopic(e.target.value)}>
              <option value="">All topics</option>
              {data.topics.map((t) => <option key={t.topic} value={t.topic}>{t.topic} ({t.n})</option>)}
            </select>
          )}
        </div>

        {loading && !data ? <Skeleton h={420} /> : data && data.items.length === 0 ? (
          <Empty title={total === 0 ? 'No questions yet' : 'Nothing here'}>
            {total === 0 ? <>Press <strong>Find questions</strong> to look through the last 90 days of searches, WhatsApp and Instagram messages, field agents&apos; notes and reviews, or add one by hand.</> : 'Try another filter.'}
          </Empty>
        ) : (
          <div className="crm-table-wrap">
            <table className="crm-table">
              <thead><tr><th scope="col">Question</th><th scope="col">Topic</th><th scope="col">Heard from</th><th scope="col" className="is-num">Times asked</th><th scope="col">Status</th><th scope="col"><span className="crm-sr">Actions</span></th></tr></thead>
              <tbody>
                {data?.items.map((r) => (
                  <tr key={r.id}>
                    <td className="bs-q">
                      <span className="crm-cell-main" lang={r.language === 'hinglish' ? 'en' : r.language}>{r.text}</span>
                      <span className="crm-cell-sub">{LANG_LABEL[r.language] ?? r.language}{r.others.length > 0 && <> · also asked as “{r.others[0]}”{r.others.length > 1 ? ` and ${r.others.length - 1} more` : ''}</>}</span>
                    </td>
                    <td>{r.topic}</td>
                    <td className="crm-cell-sub">{r.sources.map((s) => SOURCE_LABEL[s] ?? s).join(', ')}</td>
                    <td className="is-num"><strong>{r.times}</strong></td>
                    <td><Pill tone={STATUS_TONE[r.status]}>{STATUS_LABEL[r.status]}</Pill></td>
                    <td className="bs-actions">
                      {data.canEdit && r.status !== 'dismissed' && (
                        <button type="button" className="crm-btn is-secondary is-sm" disabled={busy === r.id} onClick={() => void answer(r)}>{ACTION[r.status]}</button>
                      )}
                      {data.canEdit && (r.status === 'new' || r.status === 'dismissed') && (
                        <button type="button" className="crm-icon-btn" disabled={busy === r.id} aria-label={r.status === 'dismissed' ? 'Put back' : 'Set aside'} title={r.status === 'dismissed' ? 'Put back' : 'Set aside'}
                          onClick={() => void setStatus(r, r.status === 'dismissed' ? 'new' : 'dismissed')}>
                          {r.status === 'dismissed' ? <Undo2 size={16} aria-hidden /> : <EyeOff size={16} aria-hidden />}
                        </button>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <aside className="bs-side">
        <section className="crm-card">
          <h2 className="crm-h" style={{ marginTop: 0 }}>Where questions come from</h2>
          <ul className="bs-sources">
            {['search', 'whatsapp', 'instagram', 'agents', 'reviews'].map((s) => <li key={s}><span className="bs-dot is-auto" aria-hidden />{SOURCE_LABEL[s]}<span className="crm-sub">automatic</span></li>)}
            {['quora', 'reddit', 'youtube'].map((s) => <li key={s}><span className="bs-dot" aria-hidden />{SOURCE_LABEL[s]}<span className="crm-sub">added by hand</span></li>)}
          </ul>
          {data?.canEdit && (
            <button type="button" className="crm-btn is-secondary is-sm" disabled={busy === 'collect'} onClick={() => void collect()}>
              <RefreshCw size={15} aria-hidden className={busy === 'collect' ? 'is-spinning' : undefined} /> Find questions
            </button>
          )}
          <p className="crm-sub" style={{ marginBottom: 0 }}>
            {data?.collectedOn ? `Last looked on ${data.collectedOn}; it looks again every morning. ` : ''}Phone numbers, emails and known patient names are taken out before a question is kept.
          </p>
        </section>
        {data && (
          <section className="crm-card">
            <h2 className="crm-h" style={{ marginTop: 0 }}>This week</h2>
            <div className="bs-goal"><span>Answers published</span><strong>{done} of {goal}</strong></div>
            <div className="bs-bar" role="progressbar" aria-label="Answers published this week" aria-valuemin={0} aria-valuemax={goal} aria-valuenow={Math.min(done, goal)}><span style={{ width: `${Math.min(100, (done / goal) * 100)}%` }} /></div>
            <p className="crm-sub" style={{ marginBottom: 0 }}>{data.week.waiting} waiting for {data.doctor.name || 'approval'} · {data.week.writing} being written</p>
          </section>
        )}
        <section className="crm-card bs-rules">
          <strong>NMC guidelines:</strong> answers teach. They never say “best”, promise results or tell a patient&apos;s story, and nothing goes out until {data?.doctor.name || 'the doctor'} approves it.
        </section>
      </aside>

      {adding && <AddQuestion onClose={() => setAdding(false)} onAdded={(m) => { toast(m); setAdding(false); void reload(); }} />}
    </div>
  );
}

function AddQuestion({ onClose, onAdded }: { onClose: () => void; onAdded: (m: string) => void }) {
  const [text, setText] = useState('');
  const [source, setSource] = useState('person');
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const save = async () => {
    setBusy(true); setErr(null);
    try { const r = await crm.post<{ message: string }>('/api/v1/brand/questions', { text, source }); onAdded(r.message); }
    catch (e) { setErr(friendlyError(e)); setBusy(false); }
  };
  return (
    <Modal title="Add a question" onClose={onClose}
      actions={<><button type="button" className="crm-btn is-secondary" onClick={onClose}>Cancel</button><button type="button" className="crm-btn" disabled={busy || text.trim().length < 12} onClick={() => void save()}>Add</button></>}>
      <label className="crm-field">
        <span>The question, as a patient asked it</span>
        <textarea className="crm-textarea" rows={3} value={text} onChange={(e) => setText(e.target.value)} placeholder="e.g. पथरी कितनी बड़ी हो तो ऑपरेशन करना पड़ता है?" />
      </label>
      <label className="crm-field">
        <span>Where it was asked</span>
        <select className="crm-select" value={source} onChange={(e) => setSource(e.target.value)}>
          {['person', 'quora', 'reddit', 'youtube', 'whatsapp', 'agents'].map((s) => <option key={s} value={s}>{SOURCE_LABEL[s]}</option>)}
        </select>
      </label>
      {err && <p className="crm-error" role="alert">{err}</p>}
    </Modal>
  );
}
