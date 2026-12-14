'use client';

import { useMemo, useState } from 'react';
import { Pencil } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Modal, Pill, friendlyError } from '@/components/crm/ui';

export interface AiQuestion { id: string; text: string; lang: string }
export interface AiAnswer {
  id: string; questionId: string; month: string; engine: string; namesDoctor: boolean; namesHospital: boolean; firstNamed?: string | null;
  summary: string; sources: string[]; wrong?: string | null; checkedAt: string; checkedBy?: string | null;
}
export interface AiData { questions: AiQuestion[]; months: string[]; answers: AiAnswer[]; thisMonth: string }

const LANG: Record<string, string> = { en: 'English', hi: 'Hindi', hinglish: 'Hinglish', bn: 'Bengali', ur: 'Urdu' };
const monthText = (m: string) => new Date(`${m}-01T00:00:00`).toLocaleDateString('en-IN', { month: 'long', year: 'numeric' });
const host = (u: string) => { try { return new URL(u).hostname.replace(/^www\./, ''); } catch { return u; } };

/** AI answers: the set questions asked each month, whether the answer names Dr Noori, and the sources it cites. */
export function SeoAiTab({ data, editable, onChanged, toast }: { data: AiData; editable: boolean; onChanged: () => void; toast: (m: string) => void }) {
  const [month, setMonth] = useState(data.months[0] ?? data.thisMonth);
  const [editing, setEditing] = useState(false);
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const answers = useMemo(() => data.answers.filter((a) => a.month === month), [data.answers, month]);
  const named = answers.filter((a) => a.namesDoctor).length;
  // The sources AI tools cite most this month: where to make sure Dr Noori's facts are right.
  const sources = useMemo(() => {
    const c = new Map<string, number>();
    answers.forEach((a) => a.sources.forEach((s) => c.set(host(s), (c.get(host(s)) ?? 0) + 1)));
    return [...c.entries()].sort((a, b) => b[1] - a[1]).slice(0, 8);
  }, [answers]);

  const save = async () => {
    const questions = text.split('\n').map((l) => l.split(';').map((x) => x.trim())).filter((x) => x[0]).map(([t, lang, id]) => ({ text: t, lang: lang || 'en', id: id || '' }));
    setBusy(true);
    try { await crm.put('/api/v1/seo/ai/questions', { questions }); toast(`Saved ${questions.length} questions.`); setEditing(false); onChanged(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  return (
    <div className="seo-today">
      <section className="crm-card ws-card">
        <div className="ws-card-head">
          <h2 className="ws-h2">Do AI tools name Dr Noori?</h2>
          <div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
            {data.months.length > 0 && <select className="crm-input" value={month} onChange={(e) => setMonth(e.target.value)} aria-label="Month">{data.months.map((m) => <option key={m} value={m}>{monthText(m)}</option>)}</select>}
            {editable && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => { setText(data.questions.map((q) => `${q.text} ; ${q.lang} ; ${q.id}`).join('\n')); setEditing(true); }}><Pencil size={14} aria-hidden /> Edit questions</button>}
          </div>
        </div>
        <div className="seo-figs">
          <div><strong>{answers.length ? `${named} / ${answers.length}` : '–'}</strong><span>answers that name Dr Noori</span></div>
          <div><strong>{answers.filter((a) => a.namesHospital).length}</strong><span>name the hospital</span></div>
          <div><strong>{answers.filter((a) => a.wrong).length}</strong><span>with a wrong fact</span></div>
          <div><strong>{data.questions.length}</strong><span>set questions</span></div>
        </div>
        <p className="crm-sub" style={{ margin: 0 }}>
          Claude asks each question on the 1st of the month with its own web search and saves a short summary. Answers from Google&apos;s AI Overview or ChatGPT can be added by the team; they vary by person and day, so read them as a sign, not a rank.
        </p>
        {sources.length > 0 && <p className="crm-sub" style={{ margin: 0 }}>Most cited sources: {sources.map(([h, n]) => `${h} (${n})`).join(' · ')}. Dr Noori&apos;s facts on these sites matter most.</p>}
      </section>

      <section className="crm-card ws-card" aria-label="Answers">
        {data.months.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>No answers yet. The first check runs on the 1st of the month.</p> : (
          <ul className="seo-checks">
            {data.questions.map((q) => {
              const as = answers.filter((a) => a.questionId === q.id);
              return (
                <li key={q.id}>
                  <span />
                  <div>
                    <div className="seo-todo-head"><strong>{q.text}</strong><Pill tone="neutral">{LANG[q.lang] ?? q.lang}</Pill></div>
                    {as.length === 0 ? <p className="crm-sub">Not asked this month.</p> : as.map((a) => (
                      <div key={a.id} className="seo-answer">
                        <div className="seo-todo-tags">
                          <Pill tone="info">{a.engine}</Pill>
                          {a.namesDoctor ? <Pill tone="ok">Names Dr Noori</Pill> : <Pill tone="warn">Doesn&apos;t name Dr Noori</Pill>}
                          {a.namesHospital && <Pill tone="neutral">Names the hospital</Pill>}
                          {a.firstNamed && !a.namesDoctor && <span className="crm-sub">Named first: {a.firstNamed}</span>}
                        </div>
                        <p>{a.summary}</p>
                        {a.wrong && <p className="ws-warn">Wrong fact: {a.wrong}</p>}
                        {a.sources.length > 0 && <p className="crm-sub">Sources: {a.sources.map((s, i) => <span key={s}>{i > 0 ? ' · ' : ''}<a className="ws-link" href={s} target="_blank" rel="noreferrer">{host(s)}</a></span>)}</p>}
                      </div>
                    ))}
                  </div>
                </li>
              );
            })}
          </ul>
        )}
      </section>

      {editing && (
        <Modal title="Set questions" onClose={() => setEditing(false)}>
          <p className="crm-sub">One per line: <code>question ; language ; id</code>. Language is en, hi, hinglish, bn or ur. Keep the id of a question to keep its history; leave it empty for a new one.</p>
          <textarea className="crm-textarea" rows={14} value={text} onChange={(e) => setText(e.target.value)} aria-label="Questions" />
          <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 10 }}>
            <button type="button" className="crm-btn is-secondary" onClick={() => setEditing(false)}>Cancel</button>
            <button type="button" className="crm-btn" disabled={busy} onClick={() => void save()}>{busy ? 'Saving…' : 'Save'}</button>
          </div>
        </Modal>
      )}
    </div>
  );
}
