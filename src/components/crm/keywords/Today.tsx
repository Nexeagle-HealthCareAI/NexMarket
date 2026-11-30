'use client';

import { useState } from 'react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, friendlyError, rupees, Skeleton, useLoader } from '@/components/crm/ui';
import { ActionModal, type ActionDraft } from './ActionModal';
import {
  daysLate, isLate, KIND_SHORT, monthName, monthsText, num, positionText, SUGGEST_BUTTON, thisMonth, todayYmd, whyOf,
  type KwActionRow, type OppRes, type OppRow, type Person, type PlanRes, type SeasonRes,
} from './shared';

const TITLES: Record<string, string> = { ad: 'Ad group', camp: 'Camp', post: 'Post', broadcast: 'Broadcast' };

/**
 * Keywords → Today: the month in four numbers, the five things most worth doing next and why, the seasons about to
 * start, and planned work that is late, has no owner, or has been live long enough to judge.
 */
export function Today({ people, editable, onPick, onTab, onEdit, toast }: {
  people: Person[]; editable: boolean; onPick: (id: string) => void; onTab: (t: string, view?: string) => void;
  onEdit: (a: KwActionRow & { topicName?: string }) => void; toast: (m: string) => void;
}) {
  const opp = useLoader(() => crm.get<OppRes>('/api/v1/keywords/opportunities'));
  const plan = useLoader(() => crm.get<PlanRes>('/api/v1/keywords/plan'));
  const season = useLoader(() => crm.get<SeasonRes>('/api/v1/keywords/seasonality'));
  const [draft, setDraft] = useState<ActionDraft | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const o = opp.data;
  const month = thisMonth();

  const act = async (r: OppRow) => {
    if (r.suggestKind === 'page') {
      setBusy(r.id);
      try { await crm.post(`/api/v1/keywords/topics/${r.id}/brief`); toast('Brief written. It’s in the plan, under To do.'); void opp.reload(); void plan.reload(); }
      catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
      return;
    }
    setDraft({ topicId: r.id, topicName: r.name, kind: r.suggestKind, title: `${TITLES[r.suggestKind] ?? ''}: ${r.name}`.replace(/^: /, '') });
  };

  if (opp.error) return <ErrorBox message={opp.error} onRetry={opp.reload} />;
  if (!o) return <Skeleton h={520} />;

  const items = plan.data?.items ?? [];
  const open = items.filter((i) => i.action.stage !== 'done');
  const late = open.filter((i) => isLate(i.action));
  const todo = o.topics.filter((t) => t.demand > 0).slice(0, 5);

  // Needs attention: late first, then work in progress with nobody on it, then things live for 30 days or more.
  const liveLong = items.filter((i) => i.action.stage === 'live' && i.action.liveAt && Date.parse(todayYmd()) - Date.parse(i.action.liveAt) >= 30 * 864e5);
  const noOwner = open.filter((i) => !i.action.ownerId && i.action.stage !== 'live' && !isLate(i.action));
  const attention = [
    ...late.sort((a, b) => daysLate(b.action) - daysLate(a.action)).map((i) => ({ i, tag: `${daysLate(i.action)} ${daysLate(i.action) === 1 ? 'day' : 'days'} late`, tone: 'late' })),
    ...noOwner.map((i) => ({ i, tag: 'No owner', tone: 'late' })),
    ...liveLong.map((i) => ({ i, tag: 'Live 30 days', tone: 'live' })),
  ].slice(0, 5);

  // Seasons: departments with a busy month in the next six, soonest first.
  const ahead = (d: { peaks: number[] }) => {
    for (let k = 0; k < 6; k++) if (d.peaks.includes(((month - 1 + k) % 12) + 1)) return k;
    return 99;
  };
  const seasons = (season.data?.departments ?? []).filter((d) => ahead(d) < 6).sort((a, b) => ahead(a) - ahead(b)).slice(0, 4);
  const six = Array.from({ length: 6 }, (_, k) => ((month - 1 + k) % 12) + 1);

  return (
    <div className="kwx">
      <section className="kwx-kpis" aria-label="This month in numbers">
        <div className="crm-card kwx-kpi"><span>People searching each month</span><strong>{num(o.kpis.demand)}</strong><small>across {o.kpis.topics} topics</small></div>
        <div className="crm-card kwx-kpi"><span>Searches where we are on page one</span><strong>{o.kpis.foundPct == null ? '—' : `${o.kpis.foundPct}%`}</strong>
          <span className="kwx-meter" aria-hidden><span style={{ width: `${o.kpis.foundPct ?? 0}%` }} /></span></div>
        <div className="crm-card kwx-kpi"><span>Patients from this work, 90 days</span><strong>{num(o.kpis.came)}</strong><small>{o.kpis.admitted} admitted</small></div>
        <div className="crm-card kwx-kpi"><span>Plan</span><strong>{plan.data ? `${open.length} in progress` : '—'}</strong>
          <small className={late.length ? 'kwx-warn' : undefined}>{plan.data ? (late.length ? `${late.length} past ${late.length === 1 ? 'its' : 'their'} due date` : 'Nothing late') : ' '}</small></div>
      </section>

      <div className="kwx-split">
        <section className="crm-card kwx-main" aria-labelledby="kwx-do">
          <div className="kwx-head">
            <h2 id="kwx-do" className="crm-h2">Do these next</h2>
            <span className="crm-sub">Ranked by searches, how often they become patients, and what we are missing</span>
          </div>
          {todo.length === 0 ? (
            <Empty title="No topics with searches yet">Connect Search Console, Business Profile or Google Ads in Google → Setup, then press Refresh.</Empty>
          ) : todo.map((r, n) => {
            const why = whyOf(r, month);
            return (
              <article key={r.id} className="kwx-todo">
                <span className="kwx-n" aria-hidden>{n + 1}</span>
                <div className="kwx-todo-body">
                  <div className="kwx-todo-top">
                    <button type="button" className="kwx-link" onClick={() => onPick(r.id)}>{r.name}</button>
                    <span className={`kwx-tag is-${why.tone}`}>{why.text}</span>
                  </div>
                  <span className="kwx-step">{r.suggest}</span>
                  <span className="crm-sub">{num(r.demand)} searches a month · {positionText(r.bestPosition)}{r.came > 0 ? ` · ${r.came} ${r.came === 1 ? 'patient' : 'patients'} in 90 days` : ''}</span>
                </div>
                {editable && <button type="button" className="crm-btn" disabled={busy === r.id} onClick={() => void act(r)}>{busy === r.id ? 'Writing…' : SUGGEST_BUTTON[r.suggestKind]}</button>}
              </article>
            );
          })}
          <button type="button" className="wa-link" style={{ alignSelf: 'flex-start' }} onClick={() => onTab('topics')}>See all {o.kpis.topics} topics</button>
        </section>

        <div className="kwx-side">
          <section className="crm-card kwx-box" aria-labelledby="kwx-season">
            <div className="kwx-head"><h2 id="kwx-season" className="crm-h2">Seasons coming up</h2><button type="button" className="wa-link" onClick={() => onTab('plan')}>Calendar</button></div>
            {!season.data ? <Skeleton h={120} /> : seasons.length === 0 ? (
              <p className="crm-sub" style={{ margin: 0 }}>{season.data.hasData ? 'No department gets busy in the next six months.' : 'Seasons show once Keyword Planner has given monthly searches (Refresh volumes).'}</p>
            ) : (
              <>
                {seasons.map((d) => (
                  <div key={d.department} className="kwx-season">
                    <div className="kwx-season-top"><strong>{d.department}</strong><span>Busy {monthsText(d.peaks)}</span></div>
                    <div className="kwx-strip is-six" role="img" aria-label={`${d.department}: busy ${monthsText(d.peaks)}`}>
                      {six.map((m, k) => <span key={m} className={`ks-cell is-l${d.levels[m - 1] ?? 0}${k === 0 ? ' is-now' : ''}`} />)}
                    </div>
                  </div>
                ))}
                <div className="kwx-strip is-six kwx-months" aria-hidden>{six.map((m, k) => <span key={m} className={k === 0 ? 'is-now' : undefined}>{monthName(m)}</span>)}</div>
              </>
            )}
          </section>

          <section className="crm-card kwx-box" aria-labelledby="kwx-att">
            <div className="kwx-head"><h2 id="kwx-att" className="crm-h2">Needs attention</h2><button type="button" className="wa-link" onClick={() => onTab('plan', 'board')}>Board</button></div>
            {!plan.data ? <Skeleton h={100} /> : attention.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>Nothing late, and every piece of work has an owner.</p> : attention.map(({ i, tag, tone }) => (
              <div key={i.action.id} className="kwx-att">
                <span className={`kwx-tag is-${tone}`}>{tag}</span>
                <span>
                  <button type="button" className="kwx-link is-small" onClick={() => onEdit({ ...i.action, topicName: i.topic?.name })}>{KIND_SHORT[i.action.kind]}: {i.action.title}</button>
                  <span className="crm-sub"> · {i.action.stage === 'live'
                    ? (i.action.came != null ? `${i.action.came} ${i.action.came === 1 ? 'patient' : 'patients'}${i.action.costPerPatient != null ? `, ${rupees(i.action.costPerPatient)} each` : ''}. Check if it stays.` : 'Add its link code to see what it brings.')
                    : (i.action.ownerName ?? 'no owner')}</span>
                </span>
              </div>
            ))}
          </section>
        </div>
      </div>
      {draft && <ActionModal draft={draft} people={people} onClose={() => setDraft(null)} onSaved={(m) => { setDraft(null); toast(m); void opp.reload(); void plan.reload(); }} />}
    </div>
  );
}
