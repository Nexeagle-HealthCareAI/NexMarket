'use client';

import { useState } from 'react';
import { Bot, FlaskConical, Lightbulb, Wrench } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Pill, Skeleton, useLoader } from '@/components/crm/ui';
import { AREA_LABEL, day, type Entry } from './shared';

const KIND = { lesson: { icon: Lightbulb, label: 'Lesson' }, change: { icon: Wrench, label: 'Change' }, experiment: { icon: FlaskConical, label: 'Experiment' } } as const;
const STATUS: Record<string, ['ok' | 'warn' | 'bad' | 'neutral' | 'info', string]> = { open: ['info', 'Being tested'], kept: ['ok', 'Kept'], reverted: ['bad', 'Reverted'], noted: ['neutral', 'Noted'] };

const todayIst = () => new Date(Date.now() + 5.5 * 3600 * 1000).toISOString().slice(0, 10);

export function LessonsView() {
  const [filter, setFilter] = useState<'all' | 'open' | 'due' | 'lesson'>('all');
  const { data, error, loading, reload } = useLoader(() => crm.get<Entry[]>('/api/v1/improve/ledger'), []);
  if (loading && !data) return <Skeleton h={320} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  const today = todayIst();
  const isDue = (e: Entry) => e.status === 'open' && !!e.checkOn && e.checkOn <= today;
  const counts = { all: data.length, open: data.filter((e) => e.status === 'open').length, due: data.filter(isDue).length, lesson: data.filter((e) => e.kind === 'lesson').length };
  const rows = data.filter((e) => filter === 'all' || (filter === 'open' ? e.status === 'open' : filter === 'due' ? isDue(e) : e.kind === 'lesson'));
  const labels = { all: 'All', open: 'Being tested', due: 'Due for a check', lesson: 'Lessons' };
  return (
    <section className="crm-card im-card">
      <div className="im-card-head"><h2 className="im-h2">Lessons and changes</h2></div>
      <p className="crm-sub" style={{ margin: 0 }}>Each change names the figure it should move and the day to look again. On that day it is kept or reverted on the result.</p>
      <div className="crm-chips" role="group" aria-label="Show">
        {(Object.keys(labels) as (keyof typeof labels)[]).map((f) => (
          <button key={f} type="button" className="crm-chip" aria-pressed={filter === f} onClick={() => setFilter(f)}>{labels[f]} ({counts[f]})</button>
        ))}
      </div>
      {rows.length === 0 ? <div className="crm-empty">{data.length === 0 ? 'Nothing yet. Claude adds what it learns from chats and results, and each change it proposes.' : 'Nothing here.'}</div> : (
        <ol className="im-log">
          {rows.map((e) => {
            const k = KIND[e.kind as keyof typeof KIND] ?? KIND.lesson;
            const [tone, label] = STATUS[e.status] ?? ['neutral', e.status];
            const due = isDue(e);
            return (
              <li key={e.id} className={`im-log-item kind-${e.kind}${due ? ' is-due' : ''}`}>
                <span className="im-log-ic" aria-hidden="true"><k.icon size={15} /></span>
                <div className="im-log-body">
                  <div className="im-log-top">
                    <strong>{e.title}</strong>
                    <Pill tone={due ? 'warn' : tone}>{due ? 'Check now' : label}</Pill>
                  </div>
                  <div className="crm-sub">{k.label} · {AREA_LABEL[e.area] ?? e.area} · {day(e.at)}{e.via === 'claude' ? <> · <Bot size={12} aria-hidden="true" /> Claude</> : ''}{e.source ? ` · from ${e.source}` : ''}</div>
                  {e.detail && <p className="im-log-text">{e.detail}</p>}
                  {e.metric && (
                    <div className="im-metric">
                      <span>{e.metric}</span>
                      <strong>{e.before ?? '?'}</strong>
                      {e.after ? <><span aria-hidden="true">→</span><strong>{e.after}</strong></> : e.checkOn ? <span className="crm-sub">check on {day(e.checkOn)}</span> : null}
                    </div>
                  )}
                  {e.result && <p className="im-log-text"><strong>Result:</strong> {e.result}</p>}
                </div>
              </li>
            );
          })}
        </ol>
      )}
    </section>
  );
}
