'use client';

import { useState } from 'react';
import { Pill } from '@/components/crm/ui';

export interface QuestionRow {
  query: string; words: number; language: string; topic: string; kind: 'question' | 'long';
  shown: number; clicks: number; place?: number | null; shownBefore: number; placeBefore?: number | null;
  page?: string | null; otherPages: string[]; answeredBy?: string | null;
  status: 'answered' | 'answered-low' | 'not-answered' | 'competing' | 'no-page'; advice: string;
}
export interface QuestionsData {
  from: string; to: string; total: number; questionShown: number; allShown: number; namedShown: number; hiddenShare: number;
  byLanguage: Record<string, number>; byStatus: Record<string, number>; byTopic: Record<string, number>; items: QuestionRow[]; note: string;
}

const STATUS: Record<QuestionRow['status'], ['ok' | 'warn' | 'bad' | 'neutral' | 'info', string]> = {
  answered: ['ok', 'Answered'], 'answered-low': ['warn', 'Answered, low place'], 'not-answered': ['bad', 'Not answered'],
  competing: ['warn', 'Two pages compete'], 'no-page': ['neutral', 'Page unknown'],
};

function Place({ now, before }: { now?: number | null; before?: number | null }) {
  if (now == null) return <span className="crm-sub">not shown</span>;
  const diff = before != null ? before - now : null;
  return (
    <>
      <span className={now <= 10 ? 'seo-p1' : now <= 20 ? 'seo-p2' : 'seo-p3'}>{now.toFixed(1)}</span>
      {diff != null && Math.abs(diff) >= 0.5 && (diff > 0 ? <span className="ws-up"> ▲{diff.toFixed(1)}</span> : <span className="ws-down"> ▼{(-diff).toFixed(1)}</span>)}
    </>
  );
}

/** Questions: the long, question-style searches people type (English, Hindi, Hinglish, Bengali), the page Google shows, and whether it answers them. */
export function SeoQuestionsTab({ data }: { data: QuestionsData }) {
  const [lang, setLang] = useState('All');
  const [status, setStatus] = useState('All');
  const [topic, setTopic] = useState('All');
  const rows = data.items.filter((q) => (lang === 'All' || q.language === lang) && (status === 'All' || q.status === status) && (topic === 'All' || q.topic === topic));
  const share = data.allShown > 0 ? Math.round((100 * data.questionShown) / data.allShown) : 0;
  const open = (data.byStatus['not-answered'] ?? 0) + (data.byStatus['answered-low'] ?? 0) + (data.byStatus.competing ?? 0);
  return (
    <div className="seo-today">
      <section className="crm-card ws-card">
        <div className="ws-card-head"><h2 className="ws-h2">Question searches</h2></div>
        <p className="crm-sub" style={{ margin: 0 }}>
          The long searches people type to reach the website: five words or more, or a question (what, how, kya, kaise, kyu, क्या, कैसे, কি…). The short town searches are on the Ranks tab.
        </p>
        <div className="seo-filters" style={{ gap: 18, flexWrap: 'wrap' }}>
          <div><strong className="ws-num">{data.total}</strong> <span className="crm-sub">searches</span></div>
          <div><strong className="ws-num">{Math.round(data.questionShown)}</strong> <span className="crm-sub">showings in 28 days ({share}% of all)</span></div>
          <div><strong className="ws-num">{open}</strong> <span className="crm-sub">need a better answer</span></div>
          <div><strong className="ws-num">{Math.round(data.hiddenShare * 100)}%</strong> <span className="crm-sub">of showings hidden by Google</span></div>
        </div>
        <p className="crm-sub" style={{ margin: 0 }}>{data.note}</p>
        <div className="crm-chips" role="group" aria-label="Language">
          {['All', ...Object.keys(data.byLanguage)].map((l) => <button key={l} type="button" className="crm-chip" aria-pressed={lang === l} onClick={() => setLang(l)}>{l}{l !== 'All' ? ` (${data.byLanguage[l]})` : ''}</button>)}
        </div>
        <div className="crm-chips" role="group" aria-label="Answer">
          {['All', ...Object.keys(STATUS).filter((s) => data.byStatus[s])].map((s) => <button key={s} type="button" className="crm-chip" aria-pressed={status === s} onClick={() => setStatus(s)}>{s === 'All' ? 'All' : `${STATUS[s as QuestionRow['status']][1]} (${data.byStatus[s]})`}</button>)}
        </div>
        <div className="crm-chips" role="group" aria-label="Topic">
          {['All', ...Object.keys(data.byTopic)].map((t) => <button key={t} type="button" className="crm-chip" aria-pressed={topic === t} onClick={() => setTopic(t)}>{t}{t !== 'All' ? ` (${data.byTopic[t]})` : ''}</button>)}
        </div>
        {rows.length === 0 ? <p className="crm-sub">No searches here yet.</p> : (
          <div className="crm-table-wrap"><table className="crm-table seo-ranks">
            <thead><tr><th>Search</th><th>Language</th><th>Place (28 days)</th><th>Shown</th><th>Visits</th><th>Page Google shows</th><th>Answer</th></tr></thead>
            <tbody>{rows.map((q) => {
              const [tone, label] = STATUS[q.status];
              return (
                <tr key={q.query} className={q.shown === 0 ? 'is-muted' : ''}>
                  <td><strong>{q.query}</strong><div className="crm-sub">{q.topic}</div></td>
                  <td>{q.language}</td>
                  <td className="ws-num"><Place now={q.place} before={q.placeBefore} /></td>
                  <td className="ws-num">{Math.round(q.shown)}{q.shownBefore > 0 && <div className="crm-sub">was {Math.round(q.shownBefore)}</div>}</td>
                  <td className="ws-num">{Math.round(q.clicks)}</td>
                  <td>{q.page ?? <span className="crm-sub">–</span>}{q.otherPages.length > 0 && <div className="crm-sub">also {q.otherPages.join(', ')}</div>}</td>
                  <td><Pill tone={tone}>{label}</Pill><div className="crm-sub seo-searches">{q.advice}</div></td>
                </tr>
              );
            })}</tbody>
          </table></div>
        )}
      </section>
    </div>
  );
}
