'use client';

import { useState } from 'react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, friendlyError, Modal, rupees, Skeleton, useLoader } from '@/components/crm/ui';
import { ActionModal, type ActionDraft } from './ActionModal';
import {
  BOARD, columnOf, daysLate, isLate, KIND_SHORT, monthName, monthsText, STAGE_LABEL, STAGES, thisMonth, todayYmd,
  type ActionKind, type KwActionRow, type Person, type PlanItem, type PlanRes, type SeasonRes, type Stage,
} from './shared';

type Edit = KwActionRow & { topicName?: string };
type Show = 'all' | 'mine' | 'late' | ActionKind;

/**
 * Keywords → Plan: every page, ad group, camp, post and broadcast made from a topic. The calendar puts each in the month
 * it is due against how busy searches are for its department; the board shows them in four steps.
 */
export function Plan({ view, onView, people, me, editable, topics, onOpen, toast }: {
  view: 'calendar' | 'board'; onView: (v: 'calendar' | 'board') => void; people: Person[]; me?: string | null; editable: boolean;
  topics: { id: string; name: string }[]; onOpen: (id: string) => void; toast: (m: string) => void;
}) {
  const data = useLoader(() => crm.get<PlanRes>('/api/v1/keywords/plan'));
  const [district, setDistrict] = useState('');
  const season = useLoader(() => crm.get<SeasonRes>(`/api/v1/keywords/seasonality${district ? `?district=${encodeURIComponent(district)}` : ''}`), [district]);
  const [show, setShow] = useState<Show>('all');
  const [owner, setOwner] = useState('');
  const [edit, setEdit] = useState<Edit | null>(null);
  const [pick, setPick] = useState(false);
  const [draft, setDraft] = useState<ActionDraft | null>(null);

  const saved = (m: string) => { setEdit(null); setDraft(null); toast(m); void data.reload(); };
  if (data.error) return <ErrorBox message={data.error} onRetry={data.reload} />;
  if (!data.data) return <Skeleton h={480} />;

  const items = data.data.items.filter((i) => {
    const a = i.action;
    if (owner && a.ownerId !== owner) return false;
    if (show === 'mine') return a.ownerId === me;
    if (show === 'late') return isLate(a);
    if (show !== 'all') return a.kind === show;
    return true;
  });

  return (
    <div className="kwx">
      <div className="kwp-bar">
        <div className="kp-seg" role="tablist" aria-label="Plan view">
          <button type="button" role="tab" aria-selected={view === 'calendar'} className={view === 'calendar' ? 'is-on' : ''} onClick={() => onView('calendar')}>Calendar</button>
          <button type="button" role="tab" aria-selected={view === 'board'} className={view === 'board' ? 'is-on' : ''} onClick={() => onView('board')}>Board</button>
        </div>
        <div className="kwp-tools">
          {view === 'board' ? (
            <div className="kp-chips" role="group" aria-label="Show">
              {([['all', 'Everything'], ['mine', 'Mine'], ['late', 'Late'], ['page', 'Pages'], ['ad', 'Ads'], ['camp', 'Camps'], ['post', 'Posts'], ['broadcast', 'Broadcasts']] as [Show, string][]).map(([k, l]) => (
                <button key={k} type="button" aria-pressed={show === k} className={`kp-chip is-sm${show === k ? ' is-on' : ''}`} onClick={() => setShow(k)}>{l}</button>
              ))}
            </div>
          ) : (
            <>
              <label className="kwt-sort">District
                <select className="crm-select" value={district} onChange={(e) => setDistrict(e.target.value)}>
                  <option value="">All of Bihar</option>
                  {season.data?.districts.map((x) => <option key={x} value={x}>{x}</option>)}
                </select>
              </label>
              <label className="kwt-sort">Owner
                <select className="crm-select" value={owner} onChange={(e) => setOwner(e.target.value)}>
                  <option value="">Everyone</option>
                  {people.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
                </select>
              </label>
            </>
          )}
          {editable && <button type="button" className="crm-btn" onClick={() => setPick(true)}>Add to the plan</button>}
        </div>
      </div>

      {data.data.items.length === 0 ? (
        <Empty title="Nothing planned yet">Open a topic and press Write a brief or Add to plan. Everything planned shows here.</Empty>
      ) : view === 'calendar' ? (
        <Calendar items={items} season={season.data} onEdit={(i) => setEdit({ ...i.action, topicName: i.topic?.name })} />
      ) : (
        <Board items={items} editable={editable} onEdit={(i) => setEdit({ ...i.action, topicName: i.topic?.name })} onOpen={onOpen}
          onMove={async (a, stage) => {
            try { await crm.put(`/api/v1/keywords/actions/${a.id}`, { stage }); toast(`Moved to ${STAGE_LABEL[stage]}.`); void data.reload(); }
            catch (e) { toast(friendlyError(e)); }
          }} />
      )}

      {edit && <ActionModal action={edit} people={people} onClose={() => setEdit(null)} onSaved={saved} />}
      {draft && <ActionModal draft={draft} people={people} onClose={() => setDraft(null)} onSaved={saved} />}
      {pick && <PickTopic topics={topics} onClose={() => setPick(false)} onPick={(t) => { setPick(false); setDraft({ topicId: t.id, topicName: t.name, kind: 'page', title: t.name }); }} />}
    </div>
  );
}

function PickTopic({ topics, onClose, onPick }: { topics: { id: string; name: string }[]; onClose: () => void; onPick: (t: { id: string; name: string }) => void }) {
  const [id, setId] = useState('');
  const t = topics.find((x) => x.id === id);
  return (
    <Modal title="Add to the plan" onClose={onClose}
      actions={<><button type="button" className="crm-btn is-secondary" onClick={onClose}>Cancel</button><button type="button" className="crm-btn" disabled={!t} onClick={() => t && onPick(t)}>Next</button></>}>
      <label className="kwt-field">Which topic is it for?
        <select className="crm-select" value={id} onChange={(e) => setId(e.target.value)}>
          <option value="">Pick a topic</option>
          {topics.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}
        </select>
      </label>
    </Modal>
  );
}

// ─── Calendar ───────────────────────────────────────────────────────────────────────────────────────────

/** Which of the next six months (0 = this one) a piece of work belongs in, or null when it has no date or is finished. */
function slotOf(a: KwActionRow): number | null {
  if (a.stage === 'done') return null;
  if (a.stage === 'live') return 0;
  if (!a.dueOn) return null;
  const now = todayYmd();
  const diff = (Number(a.dueOn.slice(0, 4)) - Number(now.slice(0, 4))) * 12 + Number(a.dueOn.slice(5, 7)) - Number(now.slice(5, 7));
  if (diff < 0) return 0;                       // overdue: shown this month, marked late
  return diff < 6 ? diff : null;
}

function Calendar({ items, season, onEdit }: { items: PlanItem[]; season: SeasonRes | null; onEdit: (i: PlanItem) => void }) {
  const month = thisMonth();
  const six = Array.from({ length: 6 }, (_, k) => ((month - 1 + k) % 12) + 1);
  const depts = new Map<string, { levels: number[]; peaks: number[]; searches: number; items: PlanItem[][] }>();
  const row = (name: string) => {
    if (!depts.has(name)) depts.set(name, { levels: [], peaks: [], searches: 0, items: six.map(() => []) });
    return depts.get(name)!;
  };
  season?.departments.forEach((d) => { const r = row(d.department); r.levels = d.levels; r.peaks = d.peaks; r.searches = d.searches; });
  const later: PlanItem[] = [];
  const undated: PlanItem[] = [];
  items.forEach((i) => {
    const s = slotOf(i.action);
    if (s == null) { if (i.action.stage !== 'done') (i.action.dueOn ? later : undated).push(i); return; }
    row(i.topic?.department || 'Other').items[s].push(i);
  });
  const rows = [...depts.entries()]
    .filter(([, r]) => r.items.some((x) => x.length) || r.peaks.some((p) => six.includes(p)))
    .sort((a, b) => (b[1].items.flat().length > 0 ? 1 : 0) - (a[1].items.flat().length > 0 ? 1 : 0) || b[1].searches - a[1].searches);

  return (
    <>
      <section className="crm-card kwc" aria-labelledby="kwc-h">
        <div className="kwx-head">
          <h2 id="kwc-h" className="crm-h2">Next six months</h2>
          <span className="crm-sub">The shaded band is how busy searches are for that department. Work sits in the month it is due.</span>
        </div>
        {rows.length === 0 ? <p className="crm-sub">Nothing is due in the next six months{season?.hasData ? ' and no department gets busy.' : '. Seasons show once Keyword Planner has given monthly searches.'}</p> : (
          <div className="kwc-scroll">
            <div className="kwc-grid">
              <div className="kwc-row is-head"><span />{six.map((m, k) => <span key={m} className={k === 0 ? 'is-now' : undefined}>{monthName(m)}{k === 0 ? ' · now' : ''}</span>)}</div>
              {rows.map(([name, r]) => (
                <div key={name} className="kwc-row">
                  <div className="kwc-dept"><strong>{name}</strong><span>{r.peaks.length ? `Busy ${monthsText(r.peaks)}` : r.levels.length ? 'Steady all year' : ' '}</span></div>
                  {six.map((m, k) => (
                    <div key={m} className="kwc-cell">
                      <span className={`kwc-band ks-cell is-l${r.levels[m - 1] ?? 0}`} aria-hidden />
                      {r.items[k].map((i) => {
                        const a = i.action;
                        const late = isLate(a);
                        return (
                          <button key={a.id} type="button" className={`kwc-item${late ? ' is-late' : a.stage === 'live' ? ' is-live' : ''}`} onClick={() => onEdit(i)}>
                            <em>{KIND_SHORT[a.kind]}</em>{a.title}
                            <span>{a.stage === 'live' ? (a.came != null ? `Live · ${a.came} ${a.came === 1 ? 'patient' : 'patients'}` : 'Live') : [a.ownerName ?? 'No owner', late ? `${daysLate(a)} days late` : STAGE_LABEL[a.stage]].join(' · ')}</span>
                          </button>
                        );
                      })}
                    </div>
                  ))}
                </div>
              ))}
            </div>
          </div>
        )}
        <div className="ks-legend">
          <span>Quieter</span>{[1, 2, 3, 4, 5].map((l) => <span key={l} className={`ks-key is-l${l}`} aria-hidden />)}<span>Busier</span>
          <span className="kwc-key is-late" aria-hidden />Late<span className="kwc-key is-live" aria-hidden />Live
        </div>
      </section>
      {(undated.length > 0 || later.length > 0) && (
        <section className="crm-card kwc-more" aria-labelledby="kwc-u">
          <h2 id="kwc-u" className="crm-h2">{undated.length > 0 ? 'No due date yet' : 'Later'}{undated.length > 0 && <span className="crm-sub"> · give each a month so it shows above</span>}</h2>
          <div className="kp-chips">
            {[...undated, ...later].map((i) => (
              <button key={i.action.id} type="button" className="kwc-chip" onClick={() => onEdit(i)}>{KIND_SHORT[i.action.kind]}: {i.action.title}{i.action.dueOn ? ` · ${i.action.dueOn}` : ''}</button>
            ))}
          </div>
        </section>
      )}
    </>
  );
}

// ─── Board ──────────────────────────────────────────────────────────────────────────────────────────────

function Board({ items, editable, onEdit, onOpen, onMove }: {
  items: PlanItem[]; editable: boolean; onEdit: (i: PlanItem) => void; onOpen: (id: string) => void; onMove: (a: KwActionRow, s: Stage) => void;
}) {
  const [oldDone, setOldDone] = useState(false);
  const monthAgo = Date.parse(todayYmd()) - 30 * 864e5;
  return (
    <>
      <div className="kwb">
        {BOARD.map((c) => {
          let list = items.filter((i) => columnOf(i.action.stage) === c.key);
          const hidden = c.key === 'done' && !oldDone ? list.filter((i) => Date.parse(i.action.updatedAt) < monthAgo).length : 0;
          if (c.key === 'done' && !oldDone) list = list.filter((i) => Date.parse(i.action.updatedAt) >= monthAgo);
          list.sort((a, b) => Number(isLate(b.action)) - Number(isLate(a.action)) || (a.action.dueOn ?? '9999').localeCompare(b.action.dueOn ?? '9999'));
          return (
            <section key={c.key} className="kwb-col" aria-labelledby={`kwb-${c.key}`}>
              <div className="kwb-head"><h2 id={`kwb-${c.key}`}>{c.label} <span>{list.length}</span></h2><small>{c.sub}</small></div>
              {list.map((i) => {
                const a = i.action;
                const late = isLate(a);
                const step = c.stages.length > 1 ? STAGE_LABEL[a.stage] : null;
                return (
                  <article key={a.id} className="kwb-card">
                    <div className="kwb-top">
                      <span className={`kw-kind is-${a.kind}`}>{KIND_SHORT[a.kind]}</span>
                      {late ? <span className="kwx-tag is-late">{daysLate(a)} {daysLate(a) === 1 ? 'day' : 'days'} late</span> : step && <span className="kwx-tag is-grey">{step}</span>}
                    </div>
                    <button type="button" className="kwb-title" onClick={() => onEdit(i)}>{a.title}</button>
                    {i.topic && <button type="button" className="kwb-topic" onClick={() => onOpen(i.topic!.id)}>{i.topic.name}</button>}
                    <div className="kwb-foot">
                      <span className="kwb-who"><span className={`kwb-av${a.ownerName ? '' : ' is-none'}`} aria-hidden>{(a.ownerName ?? '?')[0]}</span>{a.ownerName ?? 'No owner'}</span>
                      <strong>{a.came != null && (a.stage === 'live' || a.stage === 'done')
                        ? `${a.came} ${a.came === 1 ? 'patient' : 'patients'}${a.costPerPatient != null ? ` · ${rupees(a.costPerPatient)} each` : ''}`
                        : a.dueOn ? `Due ${new Date(`${a.dueOn}T00:00:00`).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' })}` : ''}</strong>
                    </div>
                    {editable && c.key !== 'done' && (
                      <div className="kwb-move">
                        <button type="button" className="crm-btn is-secondary is-sm" onClick={() => onMove(a, c.key === 'todo' && a.stage === 'idea' ? 'brief' : c.key === 'making' && a.stage === 'writing' ? 'review' : c.next)}>
                          {c.key === 'todo' && a.stage === 'idea' ? 'Brief ready' : c.key === 'todo' ? 'Start writing' : c.key === 'making' && a.stage === 'writing' ? 'To doctor review' : c.key === 'making' ? 'It’s live' : 'Mark done'}
                        </button>
                        <label><span className="crm-sr">Move “{a.title}” to</span>
                          <select className="crm-select kw-mini" value={a.stage} onChange={(e) => onMove(a, e.target.value as Stage)}>
                            {STAGES.map((s) => <option key={s} value={s}>{STAGE_LABEL[s]}</option>)}
                          </select>
                        </label>
                      </div>
                    )}
                  </article>
                );
              })}
              {list.length === 0 && <p className="kwb-empty">Nothing here.</p>}
              {hidden > 0 && <button type="button" className="wa-link" onClick={() => setOldDone(true)}>Show {hidden} older</button>}
            </section>
          );
        })}
      </div>
      <p className="crm-sub" style={{ margin: 0 }}>Medical pages go through doctor review in Manage website before they are published.</p>
    </>
  );
}
