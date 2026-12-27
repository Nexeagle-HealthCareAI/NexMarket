'use client';

import { useMemo, useState } from 'react';
import Link from 'next/link';
import { Check, ChevronLeft, ChevronRight, Plus } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, friendlyError, Modal, Skeleton, useLoader } from '@/components/crm/ui';
import { t as tx, useLang } from '@/lib/i18n';

type State = 'posted' | 'scheduled' | 'due' | 'late' | 'ready' | 'writing' | 'failed' | 'none';
interface Part { platform: string; label: string; state: State; url?: string | null; by?: string | null; via?: string | null; at?: string | null; markable: boolean }
interface Cell { column: string; state: State; note?: string | null; parts: Part[] }
interface Step { key: string; label: string; done: boolean; late: boolean; at?: string | null }
interface Row {
  source: 'post' | 'script' | 'video' | 'broadcast' | 'gpost' | 'task'; id: string; kind: string; title: string; day: string; time?: string | null;
  owner?: string | null; ownerName?: string | null; state: string; href: string; steps: Step[]; cells: Cell[];
}
interface WeekRes {
  week: string; to: string; thisWeek: string; columns: { key: string; label: string; platforms: { key: string; label: string }[] }[];
  rows: Row[]; counts: Record<string, number>; late: string[]; kinds: string[]; people: { id: string; name: string }[]; canEdit: boolean;
}

const LOOK: Record<State, { label: string; cls: string }> = {
  posted: { label: 'Posted', cls: 'is-posted' }, scheduled: { label: 'Scheduled', cls: 'is-sched' }, due: { label: 'Due today', cls: 'is-due' },
  late: { label: 'Late', cls: 'is-late' }, failed: { label: 'Failed', cls: 'is-late' }, ready: { label: 'Ready', cls: 'is-ready' },
  writing: { label: 'Being written', cls: 'is-ready' }, none: { label: '—', cls: 'is-none' },
};
const TILES: [string, string, string][] = [['posted', 'Posted', 'this week'], ['scheduled', 'Scheduled', 'goes out by itself'], ['due', 'Due today', 'post today'], ['late', 'Late', 'needs someone now'], ['ready', 'Not out yet', 'ready or being written']];
const ROWSTATE: Record<string, string> = { done: 'Done', late: 'Late', due: 'Due today', upcoming: 'Coming up', writing: 'Being written', skipped: 'Taken off' };

const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
const addDays = (day: string, n: number) => { const d = new Date(`${day}T00:00:00`); d.setDate(d.getDate() + n); return iso(d); };
const nice = (day: string) => new Date(`${day}T00:00:00`).toLocaleDateString('en-IN', { weekday: 'short', day: 'numeric', month: 'short' });
const span = (a: string, b: string) => `${new Date(`${a}T00:00:00`).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' })} – ${new Date(`${b}T00:00:00`).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' })}`;
const cellMatches = (c: Cell, tile: string) => tile === 'late' ? c.state === 'late' || c.state === 'failed' : tile === 'ready' ? c.state === 'ready' || c.state === 'writing' : c.state === tile;

/**
 * Today › Content this week: every post, video, broadcast, Google post and hand task of the week in one grid of eight
 * platforms. A cell opens Mark posted (with the link). What Claude marks says "by Claude".
 */
export function ContentWeek({ toast }: { toast: (m: string) => void }) {
  useLang();
  const [start, setStart] = useState('');
  const { data, error, loading, reload, setData } = useLoader(() => crm.get<WeekRes>(`/api/v1/content/week${start ? `?start=${start}` : ''}`), [start]);
  const [kind, setKind] = useState('All');
  const [tile, setTile] = useState<string | null>(null);
  const [owner, setOwner] = useState('');
  const [marking, setMarking] = useState<{ row: Row; cell: Cell } | null>(null);
  const [task, setTask] = useState<Row | 'new' | null>(null);

  const kinds = useMemo(() => ['All', ...Array.from(new Set((data?.rows ?? []).map((r) => r.kind)))], [data]);
  const rows = (data?.rows ?? []).filter((r) => (kind === 'All' || r.kind === kind) && (!owner || r.owner === owner)
    && (!tile || r.cells.some((c) => cellMatches(c, tile)) || (r.cells.every((c) => c.state === 'none') && (tile === 'late' ? r.state === 'late' : tile === 'due' ? r.state === 'due' : tile === 'posted' ? r.state === 'done' : false))));

  const done = async (r: Row, undo = false) => {
    try { await crm.post(`/api/v1/content/tasks/${r.id}/done`, { undo }); toast(undo ? tx('Marked not done.') : tx('Marked done.')); await reload(); }
    catch (e) { toast(friendlyError(e)); }
  };

  return (
    <section id="content" className="crm-card ct" aria-labelledby="ct-h">
      <header className="ct-head">
        <div>
          <h2 id="ct-h" className="crm-h">{tx('Content this week')}</h2>
          {data && <p className="ct-sub">{span(data.week, data.to)}</p>}
        </div>
        <div className="ct-acts">
          <button type="button" className="crm-btn is-secondary is-sm" aria-label={tx('Last week')} onClick={() => data && setStart(addDays(data.week, -7))}><ChevronLeft size={16} aria-hidden /></button>
          {data && data.week !== data.thisWeek && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setStart('')}>{tx('This week')}</button>}
          <button type="button" className="crm-btn is-secondary is-sm" onClick={() => data && setStart(addDays(data.week, 7))}>{tx('Next week')} <ChevronRight size={16} aria-hidden /></button>
          {data?.canEdit && <button type="button" className="crm-btn is-sm" onClick={() => setTask('new')}><Plus size={16} aria-hidden /> {tx('Add a task')}</button>}
        </div>
      </header>

      {error && !data && <ErrorBox message={error} onRetry={reload} />}
      {loading && !data && <Skeleton h={260} />}
      {data && (
        <>
          <div className="ct-tiles" role="group" aria-label={tx('How the week stands')}>
            {TILES.map(([k, label, sub]) => (
              <button key={k} type="button" className={`ct-tile ct-t-${k}`} aria-pressed={tile === k} onClick={() => setTile(tile === k ? null : k)}>
                <span>{tx(label)}</span><strong>{data.counts[k] ?? 0}</strong><em>{tx(sub)}</em>
              </button>
            ))}
          </div>

          {data.late.length > 0 && (
            <div className="ct-late" role="status">
              <strong>{tx('{n} late:', { n: data.late.length })}</strong>
              <ul>{data.late.slice(0, 4).map((l) => <li key={l}>{l}</li>)}</ul>
            </div>
          )}

          <div className="ct-filters">
            <div className="crm-chips" role="group" aria-label={tx('Show')}>
              {kinds.map((k) => <button key={k} type="button" className="crm-chip" aria-pressed={kind === k} onClick={() => setKind(k)}>{tx(k)}</button>)}
            </div>
            <label className="ct-owner">{tx('Owner')}
              <select className="crm-select" value={owner} onChange={(e) => setOwner(e.target.value)}>
                <option value="">{tx('Everyone')}</option>
                {data.people.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
              </select>
            </label>
          </div>

          {rows.length === 0 ? <p className="ct-empty">{tx('Nothing here for this week. Posts, videos and broadcasts show up as Brand Studio and WhatsApp plan them; add a task for anything else.')}</p> : (
            <>
              <div className="crm-table-wrap ct-wrap">
                <table className="crm-table ct-table">
                  <caption className="crm-sr">{tx('Every piece this week, by platform')}</caption>
                  <thead><tr><th scope="col">{tx('Piece')}</th>{data.columns.map((c) => <th key={c.key} scope="col">{tx(c.label)}</th>)}</tr></thead>
                  <tbody>
                    {rows.map((r) => (
                      <tr key={`${r.source}${r.id}`}>
                        <th scope="row">
                          <span className="ct-when">{nice(r.day)}{r.time ? ` · ${r.time}` : ''} · {tx(r.kind)}</span>
                          {r.source === 'task' && data.canEdit
                            ? <button type="button" className="ct-title-btn" onClick={() => setTask(r)}>{r.title}</button>
                            : <Link className="ct-title" href={r.href}>{r.title}</Link>}
                          <span className="ct-when">{r.ownerName ?? ''}{r.cells.every((c) => c.state === 'none') ? ` · ${tx(ROWSTATE[r.state] ?? r.state)}` : ''}</span>
                          {r.steps.some((s) => s.late) && <span className="ct-steplate">{r.steps.filter((s) => s.late).map((s) => tx(s.label)).join(', ')}: {tx('late')}</span>}
                          {r.source === 'task' && r.cells.every((c) => c.state === 'none') && data.canEdit && (
                            r.state === 'done'
                              ? <button type="button" className="ct-link" onClick={() => void done(r, true)}>{tx('Not done')}</button>
                              : <button type="button" className="crm-btn is-secondary is-sm ct-done" onClick={() => void done(r)}><Check size={14} aria-hidden /> {tx('Done')}</button>
                          )}
                        </th>
                        {r.cells.map((c) => {
                          const look = LOOK[c.state];
                          const can = data.canEdit && c.parts.some((p) => p.markable);
                          const inner = <><span className={`ct-pill ${look.cls}`}>{tx(look.label)}</span>{c.note && <span className="ct-note">{c.note}</span>}</>;
                          return (
                            <td key={c.column}>
                              {can ? <button type="button" className="ct-cell" aria-label={`${r.title}: ${c.column}, ${tx(look.label)}`} onClick={() => setMarking({ row: r, cell: c })}>{inner}</button>
                                : <span className="ct-cell">{inner}</span>}
                            </td>
                          );
                        })}
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>

              <ul className="ct-cards" aria-label={tx('Every piece this week')}>
                {rows.map((r) => (
                  <li key={`${r.source}${r.id}`} className="ct-card">
                    <span className="ct-when">{nice(r.day)}{r.time ? ` · ${r.time}` : ''} · {tx(r.kind)}{r.ownerName ? ` · ${r.ownerName}` : ''}</span>
                    {r.source === 'task' && data.canEdit
                      ? <button type="button" className="ct-title-btn" onClick={() => setTask(r)}>{r.title}</button>
                      : <Link className="ct-title" href={r.href}>{r.title}</Link>}
                    <div className="ct-card-cells">
                      {r.cells.filter((c) => c.state !== 'none').map((c) => {
                        const col = data.columns.find((x) => x.key === c.column);
                        const can = data.canEdit && c.parts.some((p) => p.markable);
                        const pill = <span className={`ct-pill ${LOOK[c.state].cls}`}>{tx(col?.label ?? c.column)}: {tx(LOOK[c.state].label)}</span>;
                        return can ? <button key={c.column} type="button" className="ct-chipbtn" onClick={() => setMarking({ row: r, cell: c })}>{pill}</button> : <span key={c.column}>{pill}</span>;
                      })}
                      {r.cells.every((c) => c.state === 'none') && <span className={`ct-pill ${r.state === 'late' ? 'is-late' : r.state === 'done' ? 'is-posted' : r.state === 'due' ? 'is-due' : 'is-ready'}`}>{tx(ROWSTATE[r.state] ?? r.state)}</span>}
                    </div>
                    {r.source === 'task' && r.cells.every((c) => c.state === 'none') && data.canEdit && r.state !== 'done' && (
                      <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void done(r)}><Check size={14} aria-hidden /> {tx('Done')}</button>
                    )}
                  </li>
                ))}
              </ul>
            </>
          )}
          <p className="ct-foot">{tx('Tap a platform to mark it posted and paste the link. When Claude posts something, it says “by Claude”.')}</p>
        </>
      )}

      {marking && data && <MarkModal row={marking.row} cell={marking.cell} onClose={() => setMarking(null)}
        onDone={(w, msg) => { setData(w); setMarking(null); toast(msg); }} />}
      {task && data && <TaskModal row={task === 'new' ? null : task} data={data} onClose={() => setTask(null)}
        onDone={(msg) => { setTask(null); toast(msg); void reload(); }} />}
    </section>
  );
}

function MarkModal({ row, cell, onClose, onDone }: { row: Row; cell: Cell; onClose: () => void; onDone: (w: WeekRes, msg: string) => void }) {
  useLang();
  const [links, setLinks] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const send = async (p: Part, remove = false) => {
    setBusy(true); setErr(null);
    try {
      const w = await crm.post<WeekRes>('/api/v1/content/mark', { source: row.source, id: row.id, platform: p.platform, url: remove ? null : (links[p.platform] || null), remove });
      onDone(w, remove ? tx('Mark taken off.') : tx('Marked posted on {p}.', { p: p.label }));
    } catch (e) { setErr(friendlyError(e)); setBusy(false); }
  };
  return (
    <Modal title={tx('Mark posted')} onClose={onClose} actions={<button type="button" className="crm-btn is-secondary" onClick={onClose}>{tx('Close')}</button>}>
      <p className="ct-modal-sub">{row.title}</p>
      <ul className="ct-parts">
        {cell.parts.map((p) => (
          <li key={p.platform}>
            <div className="ct-part-head"><strong>{p.label}</strong><span className={`ct-pill ${LOOK[p.state].cls}`}>{tx(LOOK[p.state].label)}</span></div>
            {p.state === 'posted' ? (
              <div className="ct-part-done">
                {p.url ? <a href={p.url} target="_blank" rel="noreferrer">{tx('Open the post')}</a> : <span>{tx('Marked without a link')}</span>}
                <span className="ct-note">{p.via === 'claude' ? tx('by Claude') : p.via === 'system' ? tx('by NexMarket') : p.by ?? ''}</span>
                {p.markable && p.via !== 'system' && <button type="button" className="ct-link" disabled={busy} onClick={() => void send(p, true)}>{tx('Take the mark off')}</button>}
              </div>
            ) : p.markable ? (
              <div className="ct-part-form">
                <label className="crm-field">{tx('Link to the post (optional)')}
                  <input className="crm-input" type="url" inputMode="url" placeholder="https://" value={links[p.platform] ?? ''} onChange={(e) => setLinks({ ...links, [p.platform]: e.target.value })} />
                </label>
                <button type="button" className="crm-btn" disabled={busy} onClick={() => void send(p)}>{tx('Mark posted')}</button>
              </div>
            ) : <p className="ct-note">{p.state === 'writing' ? tx('The doctor approves it first.') : tx('NexMarket marks this one when it goes out.')}</p>}
          </li>
        ))}
      </ul>
      <p className="ct-note">{tx('Views and leads are counted only for posts marked with their link.')}</p>
      {err && <p className="crm-error" role="alert">{err}</p>}
    </Modal>
  );
}

function TaskModal({ row, data, onClose, onDone }: { row: Row | null; data: WeekRes; onClose: () => void; onDone: (msg: string) => void }) {
  useLang();
  const platforms = data.columns.flatMap((c) => c.platforms).filter((p) => p.key !== 'whatsapp');
  const marked = row ? row.cells.flatMap((c) => c.parts.map((p) => p.platform)) : [];
  const [kind, setKind] = useState(row ? row.kind.toLowerCase() : 'shoot');
  const [title, setTitle] = useState(row?.title ?? '');
  const [due, setDue] = useState(row ? `${row.day}T${row.time ?? '18:00'}` : `${iso(new Date())}T17:00`);
  const [owner, setOwner] = useState(row?.owner ?? '');
  const [chosen, setChosen] = useState<string[]>(marked);
  const [remind, setRemind] = useState(true);
  const [repeat, setRepeat] = useState(false);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const save = async () => {
    setBusy(true); setErr(null);
    const body = { kind, title, due, owner: owner || null, platforms: chosen, remind, ...(row ? {} : { repeatWeekly: repeat }) };
    try {
      if (row) await crm.put(`/api/v1/content/tasks/${row.id}`, body); else await crm.post('/api/v1/content/tasks', body);
      onDone(row ? tx('Task saved.') : tx('Task added to the week.'));
    } catch (e) { setErr(friendlyError(e)); setBusy(false); }
  };
  const skip = async () => {
    if (!row || !window.confirm(tx('Take this task off the tracker?'))) return;
    setBusy(true);
    try { await crm.post(`/api/v1/content/tasks/${row.id}/skip`); onDone(tx('Task taken off.')); } catch (e) { setErr(friendlyError(e)); setBusy(false); }
  };
  return (
    <Modal title={row ? tx('Change the task') : tx('Add a task')} onClose={onClose} actions={<>
      {row && <button type="button" className="crm-btn is-danger" disabled={busy} onClick={() => void skip()}>{tx('Take off')}</button>}
      <button type="button" className="crm-btn is-secondary" onClick={onClose}>{tx('Cancel')}</button>
      <button type="button" className="crm-btn" disabled={busy || !title.trim() || !due} onClick={() => void save()}>{row ? tx('Save') : tx('Add to the week')}</button>
    </>}>
      {!row && <p className="ct-note">{tx('For work no screen makes by itself: a shoot, a camp post, a print, a reel made on a phone.')}</p>}
      <div className="crm-chips" role="group" aria-label={tx('What kind')}>
        {data.kinds.map((k) => <button key={k} type="button" className="crm-chip" aria-pressed={kind === k} onClick={() => setKind(k)}>{tx(k.charAt(0).toUpperCase() + k.slice(1))}</button>)}
      </div>
      <label className="crm-field">{tx('What needs doing')}<input className="crm-input" maxLength={200} value={title} onChange={(e) => setTitle(e.target.value)} placeholder={tx('e.g. Record 2 clips with Dr Noori')} /></label>
      <div className="ct-two">
        <label className="crm-field">{tx('Day and time')}<input className="crm-input" type="datetime-local" value={due} onChange={(e) => setDue(e.target.value)} /></label>
        <label className="crm-field">{tx('Owner')}
          <select className="crm-select" value={owner} onChange={(e) => setOwner(e.target.value)}>
            <option value="">{tx('Me')}</option>
            {data.people.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
          </select>
        </label>
      </div>
      <fieldset className="ct-fs">
        <legend>{tx('Platforms it must reach (none for a shoot)')}</legend>
        <div className="ct-checks">
          {platforms.map((p) => (
            <label key={p.key} className="hl-check"><input type="checkbox" checked={chosen.includes(p.key)} onChange={(e) => setChosen(e.target.checked ? [...chosen, p.key] : chosen.filter((x) => x !== p.key))} /> {tx(p.label)}</label>
          ))}
        </div>
      </fieldset>
      <label className="hl-check"><input type="checkbox" checked={remind} onChange={(e) => setRemind(e.target.checked)} /> {tx('Remind the owner at 7 pm the evening before, and while it is late')}</label>
      {!row && <label className="hl-check"><input type="checkbox" checked={repeat} onChange={(e) => setRepeat(e.target.checked)} /> {tx('Repeat every week')}</label>}
      {err && <p className="crm-error" role="alert">{err}</p>}
    </Modal>
  );
}
