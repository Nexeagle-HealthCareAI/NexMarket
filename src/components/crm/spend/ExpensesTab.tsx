'use client';

import { useMemo, useState } from 'react';
import { Check, Pencil, Receipt, Search, Trash2, X } from 'lucide-react';
import { Empty } from '@/components/crm/ui';
import { dayText, monthText, NATURE, rs, type Data, type Expense } from './shared';

/**
 * Marketing spend → Expenses: what the team sent from the app waiting for approval, as cards; then every expense in the
 * dates, grouped by day, with search and filters; the one picked opens beside the list.
 */
export function ExpensesTab({ data, editable, busyId, noBillStart, onApprove, onReject, onCorrect, onRemove, onBill, onProject, onPerson, onMember }: {
  data: Data; editable: boolean; busyId: string | null; noBillStart?: boolean;
  onApprove: (e: Expense) => void; onReject: (e: Expense) => void; onCorrect: (e: Expense) => void; onRemove: (e: Expense) => void; onBill: (e: Expense) => void;
  onProject: (id: string) => void; onPerson: (id: string) => void; onMember: (id: string) => void;
}) {
  const [q, setQ] = useState('');
  const [nature, setNature] = useState<'' | 'constant' | 'variable'>('');
  const [cat, setCat] = useState('');
  const [proj, setProj] = useState('');
  const [who, setWho] = useState('');
  const [noBill, setNoBill] = useState(!!noBillStart);
  const [pickedId, setPickedId] = useState<string | null>(null);
  const kind = useMemo(() => Object.fromEntries(data.categories.map((c) => [c.key, c])) as Record<string, Data['categories'][number]>, [data]);
  const projName = useMemo(() => Object.fromEntries(data.projects.map((p) => [p.id, p])) as Record<string, Data['projects'][number]>, [data]);
  const payers = useMemo(() => {
    const m = new Map<string, string>();
    data.items.forEach((e) => { if (e.paidBy === 'person' && e.agentId) m.set(e.agentId, e.agentName ?? e.agentId); });
    return [...m.entries()].sort((a, b) => a[1].localeCompare(b[1]));
  }, [data]);
  const cats = data.categories.filter((c) => (!c.archived || data.byCategory[c.key]) && (!nature || c.nature === nature));

  const term = q.trim().toLowerCase();
  const list = data.items.filter((e) => {
    if (nature && (kind[e.category]?.nature ?? 'variable') !== nature) return false;
    if (cat && e.category !== cat) return false;
    if (proj && (proj === '-' ? !!e.projectId : e.projectId !== proj)) return false;
    if (who && (who === 'office' ? e.paidBy !== 'office' : e.agentId !== who)) return false;
    if (noBill && (e.hasBill || e.salaryMonth || e.recurringId)) return false;
    if (!term) return true;
    const text = `${kind[e.category]?.label ?? e.category} ${e.note ?? ''} ${e.agentName ?? ''} ${e.forAgentName ?? ''} ${e.projectId ? projName[e.projectId]?.name ?? '' : ''} ${e.amount}`;
    return text.toLowerCase().includes(term);
  });
  const sum = list.filter((e) => e.status === 'approved').reduce((s, e) => s + e.amount, 0);
  const byDay = new Map<string, Expense[]>();
  list.forEach((e) => byDay.set(e.spentOn, [...(byDay.get(e.spentOn) ?? []), e]));
  const days = [...byDay.entries()].sort((a, b) => b[0].localeCompare(a[0]));
  const picked = list.find((e) => e.id === pickedId) ?? null;
  const filtered = !!(q || nature || cat || proj || who || noBill);
  const waitSum = data.waiting.reduce((s, e) => s + e.amount, 0);

  const whoPaid = (e: Expense) => (e.paidBy === 'person' ? e.agentName ?? 'Someone' : 'Organisation');
  const forText = (e: Expense) => e.salaryMonth ? `Salary · ${monthText(e.salaryMonth)}${e.forAgentName ? ` · ${e.forAgentName}` : ''}` : e.note || '';

  return (
    <div className="sp2">
      {data.waiting.length > 0 ? (
        <section className="crm-card sp2-box" aria-labelledby="sp2-wait">
          <div className="sp2-head"><h2 id="sp2-wait" className="crm-h2">Waiting for approval · {rs(waitSum)}</h2><span className="crm-sub">Sent from the field app. They count once approved.</span></div>
          <div className="sp2-wait">
            {data.waiting.map((e) => (
              <article key={e.id} className="sp2-wcard">
                <strong className="sp2-amt">{rs(e.amount)}</strong>
                <span>{kind[e.category]?.label ?? e.category} · {e.agentName}</span>
                <span className="crm-sub">{dayText(e.spentOn)}{e.projectId && projName[e.projectId] ? ` · ${projName[e.projectId].name}` : ''}{e.note ? ` · ${e.note}` : ''}</span>
                {e.hasBill ? <button type="button" className="wa-link" style={{ alignSelf: 'flex-start' }} onClick={() => onBill(e)}><Receipt size={13} aria-hidden /> See the bill</button> : <span className="sp2-tag is-owe" style={{ alignSelf: 'flex-start' }}>No bill</span>}
                {editable && (
                  <div className="sp2-wact">
                    <button type="button" className="crm-btn is-sm" disabled={busyId === e.id} onClick={() => onApprove(e)}><Check size={14} aria-hidden /> Approve</button>
                    <button type="button" className="crm-btn is-secondary is-sm" onClick={() => onCorrect(e)}><Pencil size={14} aria-hidden /> Correct</button>
                    <button type="button" className="crm-btn is-secondary is-sm sp2-bad" disabled={busyId === e.id} onClick={() => onReject(e)}><X size={14} aria-hidden /> Reject</button>
                  </div>
                )}
              </article>
            ))}
          </div>
        </section>
      ) : (
        <p className="ms-allclear" style={{ margin: 0 }}><Check size={16} aria-hidden /> Nothing is waiting for approval.</p>
      )}

      <div className="sp2-split-row">
        <section className="crm-card sp2-list" aria-labelledby="sp2-ex">
          <div className="sp2-tools">
            <h2 id="sp2-ex" className="crm-h2">{list.length} {list.length === 1 ? 'expense' : 'expenses'} · {rs(sum)}</h2>
            <label className="crm-search sp2-find"><Search size={15} aria-hidden /><span className="crm-sr">Search</span>
              <input className="crm-input" type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Search notes, people, projects" />
            </label>
            <div className="crm-chips" role="group" aria-label="Fixed or changing">
              <button type="button" className="crm-chip" aria-pressed={!nature} onClick={() => setNature('')}>All</button>
              <button type="button" className="crm-chip" aria-pressed={nature === 'constant'} onClick={() => { setNature('constant'); setCat(''); }}><i className="ms-dot" style={{ background: NATURE.constant.color }} aria-hidden />Fixed</button>
              <button type="button" className="crm-chip" aria-pressed={nature === 'variable'} onClick={() => { setNature('variable'); setCat(''); }}><i className="ms-dot" style={{ background: NATURE.variable.color }} aria-hidden />Changing</button>
            </div>
            <label><span className="crm-sr">Kind</span>
              <select className="crm-input ms-sel" value={cat} onChange={(e) => setCat(e.target.value)}><option value="">Every kind</option>{cats.map((c) => <option key={c.key} value={c.key}>{c.label}</option>)}</select>
            </label>
            {data.projects.length > 0 && (
              <label><span className="crm-sr">Project</span>
                <select className="crm-input ms-sel" value={proj} onChange={(e) => setProj(e.target.value)}>
                  <option value="">Every project</option><option value="-">Not in a project</option>
                  {data.projects.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
                </select>
              </label>
            )}
            <label><span className="crm-sr">Paid by</span>
              <select className="crm-input ms-sel" value={who} onChange={(e) => setWho(e.target.value)}>
                <option value="">Everyone</option><option value="office">The organisation</option>
                {payers.map(([id, name]) => <option key={id} value={id}>{name}</option>)}
              </select>
            </label>
            <button type="button" className="crm-chip" aria-pressed={noBill} onClick={() => setNoBill((x) => !x)}>No bill</button>
            {filtered && <button type="button" className="wa-link" onClick={() => { setQ(''); setNature(''); setCat(''); setProj(''); setWho(''); setNoBill(false); }}>Clear</button>}
          </div>
          {days.length === 0 ? <div style={{ padding: 16 }}><Empty title={filtered ? 'Nothing matches' : 'No expenses in these dates'} /></div> : days.map(([day, rows]) => (
            <div key={day}>
              <div className="sp2-day"><span>{dayText(day, true)}</span><span>{rs(rows.filter((e) => e.status === 'approved').reduce((s, e) => s + e.amount, 0))}</span></div>
              {rows.map((e) => {
                const k = kind[e.category];
                return (
                  <button key={e.id} type="button" aria-pressed={pickedId === e.id} className={`sp2-row${pickedId === e.id ? ' is-on' : ''}${e.status === 'rejected' ? ' is-off' : ''}`} onClick={() => setPickedId(pickedId === e.id ? null : e.id)}>
                    <i style={{ background: k?.color ?? '#6b7280' }} aria-hidden />
                    <span className="sp2-row-main"><strong>{k?.label ?? e.category}</strong><span>{[forText(e), e.projectId ? projName[e.projectId]?.name : null].filter(Boolean).join(' · ') || '—'}</span></span>
                    <span className="sp2-row-who">{whoPaid(e)}</span>
                    <span className={e.hasBill || e.salaryMonth || e.recurringId ? 'sp2-row-bill' : 'sp2-tag is-owe'}>{e.hasBill ? 'Bill' : e.salaryMonth || e.recurringId ? '' : 'No bill'}</span>
                    <strong className="sp2-row-amt">{e.status === 'rejected' ? <s>{rs(e.amount)}</s> : rs(e.amount)}</strong>
                  </button>
                );
              })}
            </div>
          ))}
        </section>

        {picked && (
          <aside className="crm-card sp2-panel" aria-labelledby="sp2-ex-h">
            <div className="sp2-panel-head">
              <div>
                <span className="crm-sub">{kind[picked.category]?.label ?? picked.category} · {kind[picked.category]?.nature === 'constant' ? 'fixed' : 'changing'}</span>
                <h2 id="sp2-ex-h" className="sp2-panel-amt">{rs(picked.amount)}</h2>
              </div>
              <button type="button" className="crm-btn is-secondary is-sm sp2-x" aria-label="Close" onClick={() => setPickedId(null)}><X size={16} aria-hidden /></button>
            </div>
            <dl className="sp2-dl">
              <dt>Day</dt><dd>{dayText(picked.spentOn, true)}</dd>
              <dt>For</dt><dd>{forText(picked) || '—'}</dd>
              {picked.projectId && projName[picked.projectId] && <><dt>Project</dt><dd><button type="button" className="wa-link" onClick={() => onProject(picked.projectId!)}>{projName[picked.projectId].name}</button></dd></>}
              <dt>Paid by</dt><dd>{picked.paidBy === 'person' && picked.agentId ? <button type="button" className="wa-link" onClick={() => onPerson(picked.agentId!)}>{picked.agentName}</button> : 'The organisation'}{picked.paidBy === 'person' ? ', from money they hold' : ''}</dd>
              {picked.forAgentId && picked.paidBy === 'office' && <><dt>For</dt><dd><button type="button" className="wa-link" onClick={() => onMember(picked.forAgentId!)}>{picked.forAgentName}</button></dd></>}
              <dt>Added</dt><dd>by {picked.createdByName}{picked.fromApp ? ' from the app' : ''}</dd>
              <dt>Status</dt><dd>{picked.status === 'approved' ? 'Approved' : picked.status === 'pending' ? 'Waiting for approval' : `Not approved: ${picked.rejectReason ?? ''}`}</dd>
            </dl>
            {picked.hasBill ? <button type="button" className="crm-btn is-secondary" onClick={() => onBill(picked)}><Receipt size={15} aria-hidden /> See the bill</button> : !picked.salaryMonth && !picked.recurringId && <p className="sp2-tag is-owe" style={{ margin: 0, alignSelf: 'flex-start' }}>No bill yet: add a photo with Correct</p>}
            {editable && (
              <div className="sp2-panel-act">
                <button type="button" className="crm-btn is-secondary" onClick={() => onCorrect(picked)}><Pencil size={15} aria-hidden /> Correct</button>
                <button type="button" className="crm-btn is-secondary" disabled={busyId === picked.id} onClick={() => onRemove(picked)}><Trash2 size={15} aria-hidden /> Take out of totals</button>
              </div>
            )}
          </aside>
        )}
      </div>
    </div>
  );
}
