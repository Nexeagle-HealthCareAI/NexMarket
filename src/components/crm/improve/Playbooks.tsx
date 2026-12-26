'use client';

import { useState } from 'react';
import { BookOpenCheck, Bot, History, TriangleAlert } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, friendlyError, Pill, Skeleton, useLoader } from '@/components/crm/ui';
import { AREA_LABEL, DESK_KEY, day, diffLines, type Book, type BookRow } from './shared';

function Diff({ from, to }: { from: string; to: string }) {
  const lines = diffLines(from, to);
  const added = lines.filter((l) => l.kind === 'add').length, removed = lines.filter((l) => l.kind === 'del').length;
  // Show changed lines with two lines of context; fold long unchanged runs.
  const keep = lines.map((l, i) => l.kind !== 'same' || lines.slice(Math.max(0, i - 2), i + 3).some((x) => x.kind !== 'same'));
  const out: React.ReactNode[] = [];
  let skipped = 0;
  lines.forEach((l, i) => {
    if (!keep[i]) { skipped++; return; }
    if (skipped) { out.push(<div key={`s${i}`} className="im-diff-fold">… {skipped} unchanged line{skipped > 1 ? 's' : ''}</div>); skipped = 0; }
    out.push(<div key={i} className={`im-diff-line is-${l.kind}`}><span aria-hidden="true">{l.kind === 'add' ? '+' : l.kind === 'del' ? '−' : ' '}</span>{l.text || ' '}</div>);
  });
  if (skipped) out.push(<div key="end" className="im-diff-fold">… {skipped} unchanged line{skipped > 1 ? 's' : ''}</div>);
  return (
    <div>
      <div className="im-diff-sum"><span className="is-add">+{added} added</span> <span className="is-del">−{removed} removed</span></div>
      <div className="im-diff" role="region" aria-label="Changes against the version in use">{out}</div>
    </div>
  );
}

function Detail({ k, canDecide, toast, onChanged }: { k: string; canDecide: boolean; toast: (m: string) => void; onChanged: () => void }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<Book>(`/api/v1/improve/playbooks/${encodeURIComponent(k)}`), [k]);
  const [busy, setBusy] = useState(false);
  const [view, setView] = useState<'changes' | 'full'>('changes');
  if (loading && !data) return <Skeleton h={320} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  const act = async (path: string, body: unknown, done: string) => {
    setBusy(true);
    try { await crm.post(path, body); toast(done); void reload(); onChanged(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const decide = (n: number, action: 'approve' | 'reject' | 'rollback') =>
    act(`/api/v1/improve/playbooks/${encodeURIComponent(k)}/decide`, { n, action },
      action === 'approve' ? `Version ${n} is now in use.` : action === 'reject' ? `Version ${n} turned down.` : `Back to version ${n}.`);
  const p = data.proposed, a = data.active;
  const earlier = data.versions.filter((v) => v.status === 'retired' || v.status === 'rejected');
  return (
    <div className="im-detail">
      <div className="im-detail-head">
        <h3 className="im-h2">{data.title}</h3>
        <Pill tone="neutral">{AREA_LABEL[data.area] ?? data.area}</Pill>
        {data.key === DESK_KEY && <span className="crm-sub">The WhatsApp assistant answers with this.</span>}
      </div>

      {data.drifted && (
        <div className="im-alert" role="status">
          <TriangleAlert size={16} aria-hidden="true" />
          <span>The WhatsApp desk rules were edited directly since this version was approved, so the assistant is not using it word for word.</span>
          {canDecide && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void act(`/api/v1/improve/playbooks/${k}/import`, {}, 'Desk rules brought in as the version in use.')}>Bring the desk rules in</button>}
        </div>
      )}

      {p && (
        <section className="im-proposal" aria-label={`Proposed version ${p.n}`}>
          <div className="im-proposal-head">
            <strong>Proposed: version {p.n}</strong>
            <span className="crm-sub">{p.via === 'claude' ? <><Bot size={13} aria-hidden="true" /> Claude</> : p.by} · {day(p.at)}</span>
          </div>
          <div className="im-why"><span>Why</span>{p.why}</div>
          {a && (
            <div className="crm-chips" role="group" aria-label="Show">
              <button type="button" className="crm-chip" aria-pressed={view === 'changes'} onClick={() => setView('changes')}>Changes</button>
              <button type="button" className="crm-chip" aria-pressed={view === 'full'} onClick={() => setView('full')}>Full text</button>
            </div>
          )}
          {a && view === 'changes' ? <Diff from={a.text} to={p.text} /> : <pre className="im-text">{p.text}</pre>}
          <div className="im-decide">
            {canDecide ? (
              <>
                <button type="button" className="crm-btn" disabled={busy} onClick={() => void decide(p.n, 'approve')}>Approve and use</button>
                <button type="button" className="crm-btn is-secondary" disabled={busy} onClick={() => void decide(p.n, 'reject')}>Turn down</button>
                <span className="crm-sub">{data.key === DESK_KEY ? 'The assistant uses it from the next reply.' : 'The job uses it from its next run.'}</span>
              </>
            ) : <span className="crm-sub">An admin or the marketing manager decides.</span>}
          </div>
        </section>
      )}

      <section aria-label="Version in use">
        {a ? (
          <>
            <div className="im-inuse"><BookOpenCheck size={16} aria-hidden="true" /> <strong>In use: version {a.n}</strong>
              <span className="crm-sub">since {day(a.decidedAt ?? a.at)}{a.decidedBy ? `, approved by ${a.decidedBy}` : ''}</span></div>
            {(!p || view === 'full' || !a) && <pre className="im-text is-muted">{a.text}</pre>}
            {p && view === 'changes' && <details><summary className="crm-sub">Show the text in use</summary><pre className="im-text is-muted">{a.text}</pre></details>}
          </>
        ) : <p className="crm-sub">No version in use yet.</p>}
      </section>

      {earlier.length > 0 && (
        <details className="im-earlier">
          <summary><History size={14} aria-hidden="true" /> Earlier versions ({earlier.length})</summary>
          <ol>
            {earlier.map((v) => (
              <li key={v.n}>
                <div className="im-earlier-head">
                  <strong>Version {v.n}</strong> <Pill tone="neutral">{v.status === 'retired' ? 'was in use' : 'turned down'}</Pill>
                  <span className="crm-sub">{day(v.at)}</span>
                  {canDecide && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void decide(v.n, 'rollback')}>Use this again</button>}
                </div>
                <div className="crm-sub">{v.why}</div>
                {a && <details><summary className="crm-sub">Changes against the version in use</summary><Diff from={a.text} to={v.text} /></details>}
              </li>
            ))}
          </ol>
        </details>
      )}
    </div>
  );
}

export function PlaybooksView({ canDecide, toast, onChanged }: { canDecide: boolean; toast: (m: string) => void; onChanged: () => void }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<BookRow[]>('/api/v1/improve/playbooks'), []);
  const [sel, setSel] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  if (loading && !data) return <Skeleton h={360} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  const changed = () => { void reload(); onChanged(); };
  const importDesk = async () => {
    setBusy(true);
    try { await crm.post(`/api/v1/improve/playbooks/${DESK_KEY}/import`); toast('The WhatsApp rules are now playbook version 1.'); changed(); setSel(DESK_KEY); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const sorted = [...data].sort((x, y) => Number(!!y.proposed) - Number(!!x.proposed) || x.title.localeCompare(y.title));
  const current = sel ?? sorted.find((b) => b.proposed)?.key ?? sorted[0]?.key ?? null;
  const hasDesk = data.some((b) => b.key === DESK_KEY);
  return (
    <div className="im-books">
      <aside className="crm-card im-book-list" aria-label="Playbooks">
        <p className="crm-sub im-book-intro">The rules the automated jobs follow. Claude proposes one change at a time with the evidence; nothing changes until a person approves, and any earlier version can be put back.</p>
        {sorted.length === 0 && <p className="crm-sub">No playbooks yet.</p>}
        <ul>
          {sorted.map((b) => (
            <li key={b.key}>
              <button type="button" className="im-book-item" aria-current={current === b.key} onClick={() => setSel(b.key)}>
                <span className="im-book-title">{b.title}</span>
                <span className="im-book-meta">
                  {b.proposed ? <Pill tone="warn" dot>Waiting for you</Pill> : b.active ? <span className="crm-sub">version {b.active.n} in use</span> : <span className="crm-sub">not in use</span>}
                  {b.drifted && <Pill tone="bad">edited outside</Pill>}
                </span>
              </button>
            </li>
          ))}
        </ul>
        {!hasDesk && canDecide && (
          <button type="button" className="crm-btn is-secondary im-import" disabled={busy} onClick={() => void importDesk()}>Bring in the WhatsApp rules</button>
        )}
      </aside>
      <section className="crm-card im-book-detail">
        {current ? <Detail key={current} k={current} canDecide={canDecide} toast={toast} onChanged={changed} />
          : <div className="crm-empty">Bring in the WhatsApp rules to start. Claude then proposes changes here for you to approve.</div>}
      </section>
    </div>
  );
}
