'use client';

import { useState } from 'react';
import { ChevronDown, ChevronUp, PenLine } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Skeleton, friendlyError, useLoader } from '@/components/crm/ui';
import { SOURCE_LABEL } from './shared';

interface Topic { topic: string; people: number; messages: number; before: number; came: number; words: string[]; sources: Record<string, number> }
interface Place { place: string; people: number; topTopic?: string | null }
interface Question { id: string; text: string; topic: string; times: number; sources: string[]; status: string; lastSeenAt: string }
interface AskedRes { days: number; people: number; messages: number; before: number; topics: Topic[]; places: Place[]; questions: Question[]; bankEmpty: boolean; from: string }

const TOPIC_LABEL: Record<string, string> = { 'First visit': 'Booking a visit', Other: 'Other messages' };

/**
 * What people wrote to the hospital this week on WhatsApp, Instagram and Messenger, by topic and town, with the words
 * they used and the questions asked most, so the week's two posts and his video answer them in their own words.
 */
export function BrandAsked({ canEdit, toast, onWrite }: { canEdit: boolean; toast: (m: string) => void; onWrite: (topic: string, words: string[]) => void }) {
  const [days, setDays] = useState(7);
  const [open, setOpen] = useState(true);
  const [busy, setBusy] = useState(false);
  const { data, error, loading, reload } = useLoader(() => crm.get<AskedRes>(`/api/v1/brand/asked?days=${days}`), [days]);

  const collect = async () => {
    setBusy(true);
    try { await crm.post('/api/v1/brand/collect'); toast('Questions collected from the last days.'); await reload(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  if (error && !data) return <ErrorBox message={error} onRetry={reload} />;
  if (loading && !data) return <Skeleton h={220} />;
  if (!data) return null;
  const topics = data.topics.filter((t) => t.topic !== 'Other');
  const other = data.topics.find((t) => t.topic === 'Other');
  const max = Math.max(1, ...topics.map((t) => t.people));
  const diff = data.people - data.before;

  return (
    <section className="crm-card bs-asked">
      <div className="crm-card-head">
        <h2 className="crm-h" style={{ margin: 0 }}>What people asked</h2>
        <span className="crm-sub">
          {data.people} {data.people === 1 ? 'person' : 'people'} wrote on WhatsApp, Instagram and Messenger
          {data.before > 0 && <> · {diff >= 0 ? `${diff} more` : `${-diff} fewer`} than the {days} days before</>}
        </span>
        <span style={{ flex: 1 }} />
        <select className="crm-select bs-topic" value={days} onChange={(e) => setDays(Number(e.target.value))} aria-label="Period">
          <option value={7}>Last 7 days</option><option value={30}>Last 30 days</option><option value={90}>Last 90 days</option>
        </select>
        <button type="button" className="crm-btn is-ghost is-sm" onClick={() => setOpen(!open)} aria-expanded={open}>
          {open ? <ChevronUp size={15} aria-hidden /> : <ChevronDown size={15} aria-hidden />} {open ? 'Hide' : 'Show'}
        </button>
      </div>

      {open && (
        <div className="bs-asked-grid">
          <div>
            <h3 className="bs-asked-h">By topic</h3>
            {topics.length === 0 && <p className="crm-sub">No health topics in messages from this period yet.</p>}
            <ul className="bs-asked-topics">
              {topics.map((t) => {
                const change = t.people - t.before;
                return (
                  <li key={t.topic}>
                    <div className="bs-asked-row">
                      <strong>{TOPIC_LABEL[t.topic] ?? t.topic}</strong>
                      <span className="crm-sub">
                        {t.people} {t.people === 1 ? 'person' : 'people'}
                        {t.before > 0 || change > 0 ? ` · ${change > 0 ? '+' : ''}${change}` : ''}
                        {t.came > 0 ? ` · ${t.came} came` : ''}
                      </span>
                      <span style={{ flex: 1 }} />
                      {canEdit && t.topic !== 'First visit' && (
                        <button type="button" className="crm-btn is-ghost is-sm" onClick={() => onWrite(t.topic, t.words)}><PenLine size={13} aria-hidden /> Write a post</button>
                      )}
                    </div>
                    <span className="bs-bar" aria-hidden><span style={{ width: `${(t.people / max) * 100}%` }} /></span>
                    {t.words.length > 0 && <span className="crm-sub">Words they used: {t.words.join(', ')}</span>}
                  </li>
                );
              })}
            </ul>
            {other && other.people > 0 && <p className="crm-sub">{other.people} more wrote about something else (greetings, directions, calls).</p>}
          </div>

          <div className="bs-stack" style={{ gap: 14 }}>
            <div>
              <h3 className="bs-asked-h">Towns they named</h3>
              {data.places.length === 0 ? <p className="crm-sub">No town names in messages from this period.</p> : (
                <div className="bs-plat-row">
                  {data.places.map((p) => <span key={p.place} className="bs-plat" title={p.topTopic ? `Mostly ${p.topTopic}` : undefined}>{p.place} · {p.people}{p.topTopic ? ` · ${p.topTopic}` : ''}</span>)}
                </div>
              )}
            </div>
            <div>
              <h3 className="bs-asked-h">Asked most</h3>
              {data.bankEmpty ? (
                <>
                  <p className="crm-sub">Questions haven&apos;t been collected yet. After the first collection it runs every morning by itself.</p>
                  {canEdit && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void collect()}>{busy ? 'Collecting…' : 'Collect questions now'}</button>}
                </>
              ) : data.questions.length === 0 ? <p className="crm-sub">No questions in this period.</p> : (
                <ol className="bs-asked-qs">
                  {data.questions.map((q) => (
                    <li key={q.id}>
                      <span>{q.text}</span>
                      <span className="crm-sub">{q.times} {q.times === 1 ? 'time' : 'times'} · {q.topic} · {q.sources.map((s) => SOURCE_LABEL[s] ?? s).join(', ')}{q.status === 'published' ? ' · answered' : ''}</span>
                    </li>
                  ))}
                </ol>
              )}
            </div>
          </div>
        </div>
      )}
    </section>
  );
}
