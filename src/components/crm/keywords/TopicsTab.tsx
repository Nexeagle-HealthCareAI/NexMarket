'use client';

import { useMemo, useState } from 'react';
import { X } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, friendlyError, rupees, Skeleton, useLoader } from '@/components/crm/ui';
import { ActionModal, type ActionDraft } from './ActionModal';
import { TopicModal, type TopicRes } from './TopicView';
import {
  columnOf, INTENT_LABEL, isLate, KIND_SHORT, LANG_LABEL, monthName, monthsText, num, peaksOf, positionText, STAND_LABEL, standOf, thisMonth,
  whyOf, type OppRes, type OppRow, type Person, type Stand,
} from './shared';

type Sort = 'best' | 'searches' | 'peak';

/**
 * Keywords → Topics: every topic in one list, filtered by department, where the hospital stands, district and language,
 * with the chosen topic open beside it (its next step, numbers, season, words, districts and plan).
 */
export function TopicsTab({ people, editable, picked, onPick, onOpen, toast }: {
  people: Person[]; editable: boolean; picked: string | null; onPick: (id: string | null) => void; onOpen: (id: string) => void; toast: (m: string) => void;
}) {
  const [district, setDistrict] = useState('');
  const [lang, setLang] = useState('');
  const [dept, setDept] = useState('');
  const [q, setQ] = useState('');
  const [stand, setStand] = useState<Record<Stand, boolean>>({ none: true, two: true, one: true });
  const [dismissed, setDismissed] = useState(false);
  const [sort, setSort] = useState<Sort>('best');
  const [adding, setAdding] = useState(false);
  const qs = new URLSearchParams({ all: 'true' });
  if (district) qs.set('district', district);
  if (lang) qs.set('lang', lang);
  const data = useLoader(() => crm.get<OppRes>(`/api/v1/keywords/opportunities?${qs}`), [district, lang]);
  const d = data.data;
  const month = thisMonth();

  const base = useMemo(() => (d?.topics ?? []).filter((t) => dismissed || t.status !== 'dismissed'), [d, dismissed]);
  const counts = useMemo(() => {
    const c = new Map<string, number>();
    base.forEach((t) => c.set(t.department || 'Other', (c.get(t.department || 'Other') ?? 0) + 1));
    return [...c.entries()].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0]));
  }, [base]);
  const rows = useMemo(() => {
    const term = q.trim().toLowerCase();
    const peakIn = (t: OppRow) => {
      const p = peaksOf(t.peakMonths);
      for (let k = 0; k < 12; k++) if (p.includes(((month - 1 + k) % 12) + 1)) return k;
      return 99;
    };
    const list = base.filter((t) => (!dept || (t.department || 'Other') === dept) && stand[standOf(t.bestPosition)]
      && (!term || t.name.toLowerCase().includes(term) || (t.example ?? '').toLowerCase().includes(term)));
    if (sort === 'searches') list.sort((a, b) => b.demand - a.demand);
    else if (sort === 'peak') list.sort((a, b) => peakIn(a) - peakIn(b) || b.demand - a.demand);
    else list.sort((a, b) => b.score - a.score);
    return list;
  }, [base, dept, stand, q, sort, month]);

  if (data.error) return <ErrorBox message={data.error} onRetry={data.reload} />;
  if (!d) return <Skeleton h={520} />;
  const total = rows.reduce((a, t) => a + t.demand, 0);

  return (
    <div className="kwt">
      <aside className="kwt-rail" aria-label="Filter topics">
        <label className="kwt-field">Find a topic
          <input className="crm-input" type="search" value={q} placeholder="kidney, delivery…" onChange={(e) => setQ(e.target.value)} />
        </label>
        <fieldset className="kwt-group">
          <legend>Department</legend>
          <button type="button" aria-pressed={!dept} className={`kwt-dept${!dept ? ' is-on' : ''}`} onClick={() => setDept('')}><span>All</span><span>{base.length}</span></button>
          {counts.map(([name, n]) => (
            <button key={name} type="button" aria-pressed={dept === name} className={`kwt-dept${dept === name ? ' is-on' : ''}`} onClick={() => setDept(name)}><span>{name}</span><span>{n}</span></button>
          ))}
        </fieldset>
        <fieldset className="kwt-group">
          <legend>Where we stand</legend>
          {(['none', 'two', 'one'] as Stand[]).map((s) => (
            <label key={s} className="kwt-check"><input type="checkbox" checked={stand[s]} onChange={() => setStand((x) => ({ ...x, [s]: !x[s] }))} />{STAND_LABEL[s]}</label>
          ))}
          <label className="kwt-check"><input type="checkbox" checked={dismissed} onChange={() => setDismissed((x) => !x)} />Not for us</label>
        </fieldset>
        <label className="kwt-field">District
          <select className="crm-select" value={district} onChange={(e) => setDistrict(e.target.value)}>
            <option value="">All districts</option>
            {d.districts.map((x) => <option key={x} value={x}>{x}</option>)}
          </select>
        </label>
        <label className="kwt-field">Language
          <select className="crm-select" value={lang} onChange={(e) => setLang(e.target.value)}>
            <option value="">All</option>
            {Object.entries(LANG_LABEL).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
          </select>
        </label>
        {editable && <button type="button" className="kwt-new" onClick={() => setAdding(true)}>New topic</button>}
      </aside>

      <section className="crm-card kwt-list" aria-labelledby="kwt-h">
        <div className="kwt-list-head">
          <h2 id="kwt-h" className="crm-h2">{rows.length} {rows.length === 1 ? 'topic' : 'topics'} · {num(total)} searches a month</h2>
          <label className="kwt-sort">Sort
            <select className="crm-select" value={sort} onChange={(e) => setSort(e.target.value as Sort)}>
              <option value="best">Best opportunity</option><option value="searches">Most searched</option><option value="peak">Season coming</option>
            </select>
          </label>
        </div>
        {rows.length === 0 ? <Empty title="No topics match">Change the filters on the left.</Empty> : rows.map((t) => {
          const s = standOf(t.bestPosition);
          return (
            <div key={t.id} className={`kwt-row${picked === t.id ? ' is-on' : ''}${t.status === 'dismissed' ? ' is-off' : ''}`}>
              <div className="kwt-row-main">
                <button type="button" className="kwx-link" aria-expanded={picked === t.id} onClick={() => onPick(picked === t.id ? null : t.id)}>{t.name}</button>
                <span className="crm-sub">{[t.department, t.status === 'dismissed' ? 'Not for us' : t.suggest].filter(Boolean).join(' · ')}</span>
              </div>
              <div className="kwt-num"><strong>{num(t.demand)}</strong><span>a month</span></div>
              <span className={`kwx-tag is-${s === 'none' ? 'gap' : s === 'two' ? 'grey' : 'win'}`}>{STAND_LABEL[s]}</span>
              <span className="kwt-score" title="Opportunity score"><span className="kwx-meter" aria-hidden><span style={{ width: `${t.score}%` }} /></span><strong>{t.score}</strong></span>
            </div>
          );
        })}
      </section>

      {picked && <TopicPanel key={picked} id={picked} row={d.topics.find((t) => t.id === picked)} people={people} editable={editable} onClose={() => onPick(null)} onOpen={onOpen} onChanged={() => void data.reload()} toast={toast} />}
      {adding && <TopicModal people={people} onClose={() => setAdding(false)} onSaved={(m, id) => { setAdding(false); toast(m); void data.reload(); if (id) onPick(id); }} />}
    </div>
  );
}

/** One topic beside the list: enough to decide and act, with the full page a click away. */
function TopicPanel({ id, row, people, editable, onClose, onOpen, onChanged, toast }: {
  id: string; row?: OppRow; people: Person[]; editable: boolean; onClose: () => void; onOpen: (id: string) => void; onChanged: () => void; toast: (m: string) => void;
}) {
  const data = useLoader(() => crm.get<TopicRes>(`/api/v1/keywords/topics/${id}`), [id]);
  const [draft, setDraft] = useState<ActionDraft | null>(null);
  const [busy, setBusy] = useState(false);
  const d = data.data;
  const brief = async () => {
    setBusy(true);
    try { await crm.post(`/api/v1/keywords/topics/${id}/brief`); toast('Brief written. It’s in the plan, under To do.'); void data.reload(); onChanged(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  const body = () => {
    if (data.error) return <ErrorBox message={data.error} onRetry={data.reload} />;
    if (!d) return <Skeleton h={420} />;
    const t = d.topic;
    const byMonth = new Array(12).fill(0) as number[];
    d.monthly.forEach((m) => { byMonth[Number(m.month.slice(5, 7)) - 1] += m.searches; });
    const avg = byMonth.reduce((a, v) => a + v, 0) / 12;
    const level = (v: number) => (avg <= 0 ? 0 : v / avg < 0.75 ? 1 : v / avg < 0.92 ? 2 : v / avg < 1.08 ? 3 : v / avg < 1.25 ? 4 : 5);
    const peaks = peaksOf(t.peakMonths);
    const words = [...d.keywords].sort((a, b) => b.demand - a.demand).slice(0, 5);
    const areas = d.areas.slice(0, 4);
    const amax = Math.max(1, ...areas.map((a) => a.searches));
    const why = row ? whyOf(row) : null;
    return (
      <>
        <div className="kwt-panel-head">
          <div>
            <span className="crm-sub">{[t.department, INTENT_LABEL[t.intent]].filter(Boolean).join(' · ')}</span>
            <h2 id="kwt-p" className="kwt-panel-title">{t.name}</h2>
            {why && <span className={`kwx-tag is-${why.tone}`}>{why.text}</span>}
          </div>
          <button type="button" className="crm-btn is-secondary is-sm kwt-x" aria-label="Close" onClick={onClose}><X size={16} aria-hidden /></button>
        </div>
        {d.suggest && <p className="kwt-next"><strong>Next step:</strong> {d.suggest.text}</p>}
        <div className="kwt-facts">
          <div><strong>{num(t.demand)}</strong><span>searches a month</span></div>
          <div><strong>{t.bestPosition == null ? 'Not ranking' : `Position ${t.bestPosition.toFixed(0)}`}</strong><span>{t.bestPosition == null ? 'on Google' : positionText(t.bestPosition).split(' (')[0]}</span></div>
          <div><strong>{d.bid ? `${rupees(d.bid.low)} – ${rupees(d.bid.high)}` : '—'}</strong><span>an ad click</span></div>
          <div><strong>{d.outcome.came} came</strong><span>of {d.outcome.enquiries} enquiries, 90 days</span></div>
        </div>
        {d.monthly.length > 0 && (
          <div className="kwt-block">
            <span className="kwt-label">{peaks.length ? `Busy ${monthsText(peaks)}` : 'Searches by month'}</span>
            <div className="kwx-strip" role="img" aria-label={peaks.length ? `Busy ${monthsText(peaks)}` : 'Steady through the year'}>
              {byMonth.map((v, i) => <span key={i} className={`ks-cell is-l${level(v)}${i + 1 === thisMonth() ? ' is-now' : ''}`} title={`${monthName(i + 1)}: ${num(v)}`} />)}
            </div>
            <div className="kwx-strip kwx-months" aria-hidden>{byMonth.map((_, i) => <span key={i}>{monthName(i + 1)[0]}</span>)}</div>
          </div>
        )}
        {words.length > 0 && (
          <div className="kwt-block">
            <span className="kwt-label">Words people use</span>
            <div className="kwt-words">
              {words.map((w) => <span key={w.id}>{w.text}{w.demand > 0 ? ` · ${num(w.demand)}` : ''}</span>)}
              {d.keywords.length > words.length && <button type="button" className="wa-link" onClick={() => onOpen(id)}>All {d.keywords.length} words</button>}
            </div>
          </div>
        )}
        {areas.length > 0 && (
          <div className="kwt-block">
            <span className="kwt-label">Where</span>
            {areas.map((a) => (
              <div key={a.district} className="kwt-area"><span>{a.district}</span><span className="kwx-meter" aria-hidden><span style={{ width: `${(a.searches / amax) * 100}%` }} /></span><strong>{num(a.searches)}</strong></div>
            ))}
          </div>
        )}
        <div className="kwt-block">
          <span className="kwt-label">In the plan</span>
          {d.actions.length === 0 ? <span className="crm-sub">Nothing yet.</span> : d.actions.slice(0, 4).map((a) => (
            <div key={a.id} className="kwt-plan">
              <span>{KIND_SHORT[a.kind]}: {a.title}</span>
              <span className={`kwx-tag is-${isLate(a) ? 'late' : a.stage === 'live' ? 'live' : 'grey'}`}>
                {{ todo: 'To do', making: 'Making', live: 'Live', done: 'Done' }[columnOf(a.stage)]}{isLate(a) ? ' · late' : ''}
              </span>
            </div>
          ))}
        </div>
        <div className="kwt-actions">
          {editable && <button type="button" className="crm-btn" disabled={busy} onClick={() => void brief()}>{busy ? 'Writing…' : 'Write a brief'}</button>}
          {editable && <button type="button" className="crm-btn is-secondary" onClick={() => setDraft({ topicId: t.id, topicName: t.name, kind: d.suggest?.kind ?? 'post', title: t.name })}>Add to plan</button>}
          <button type="button" className="wa-link" onClick={() => onOpen(id)}>Open full page</button>
        </div>
      </>
    );
  };

  return (
    <aside className="crm-card kwt-panel" aria-labelledby="kwt-p">
      {body()}
      {draft && <ActionModal draft={draft} people={people} onClose={() => setDraft(null)} onSaved={(m) => { setDraft(null); toast(m); void data.reload(); onChanged(); }} />}
    </aside>
  );
}
